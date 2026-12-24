import assert from "node:assert/strict";
import net from "node:net";
import test from "node:test";
import { Client } from "@modelcontextprotocol/client";
import { InMemoryTransport } from "@modelcontextprotocol/server";
import { McpServer } from "@modelcontextprotocol/server";

const expectedDrawing = {
  databaseFilename: "C:\\Projects\\Plans\\Target.dwg",
  fingerprintGuid: "{11111111-2222-4333-8444-555555555555}",
};

test("write recipes need explicit rejection support and retain the refusal details", async () => {
  for (const supported of [false, true]) {
    const data = { handle: "BAD" };
    const mock = await startMockPlugin({
      features: supported ? ["rejectWrite"] : [],
      reply: () => ({
        error: { code: "CIVIL3D.WRITE_REJECTED", message: "No such corridor.", data },
        receipt: { drawing: expectedDrawing, committed: false, saved: false },
      }),
    });
    await withTools(mock, async (client) => {
      const result = await client.callTool({
        name: "civil3d_execute",
        arguments: { skill: "rebuild_corridors", params: { corridorHandles: ["BAD"] }, expectedDrawing, saveDrawing: true },
      });
      assert.equal(result.isError, true);
      assert.equal(mock.scripts().length, supported ? 1 : 0);
      if (!supported) {
        assert.equal(result.structuredContent.error.code, "CIVIL3D.PLUGIN_UPDATE_REQUIRED");
        assert.match(result.content[0].text, /rejectWrite/);
        return;
      }
      assert.equal(result.structuredContent.error.code, "CIVIL3D.WRITE_REJECTED");
      assert.equal(result.structuredContent.error.outcome, "reported_error");
      assert.equal(result.structuredContent.error.category, "validation");
      assert.deepEqual(result.structuredContent.receipt, { committed: false, saved: false });
      assert.deepEqual(result.structuredContent.rejection, data);
      assert.deepEqual(JSON.parse(result.content[2].text), { rejection: data });
    });
  }
});
test("a failed boundary save preserves the committed receipt through MCP without replay", async () => {
  const changes = { added: { count: 1, byType: { Polyline: 1 } }, modified: { count: 0 }, erased: { count: 0 } };
  const failed = { committed: true, saved: false, dbmodBefore: 0, dbmodAfter: 1, changes };
  const mock = await startMockPlugin({
    features: ["activeDrawing", "writeSafety", "rejectWrite"],
    reply: () => ({
      error: { code: "CIVIL3D.SAVE_FAILED", message: "Committed in memory, save failed: eFileAccessErr" },
      receipt: { drawing: expectedDrawing, ...failed },
    }),
  });
  await withTools(mock, async client => {
    const result = await client.callTool({ name: "civil3d_execute", arguments: {
      skill: "create_polyline", params: { closed: true,
        vertices: [[1095, 2045, 0], [1105, 2045, 0], [1105, 2055, 0], [1095, 2055, 0]] },
      expectedDrawing, saveDrawing: true,
    } });
    assert.equal(result.isError, true);
    assert.equal(mock.scripts().length, 1);
    assert.equal(result.structuredContent.error.code, "CIVIL3D.SAVE_FAILED");
    assert.equal(result.structuredContent.error.retryable, false);
    assert.match(result.content[0].text, /do not close the drawing or repeat the change/i);
    assert.deepEqual(result.structuredContent.receipt, failed);
    assert.deepEqual(JSON.parse(result.content[1].text), { receipt: failed });
  });
});

const receipt = {
  drawing: expectedDrawing,
  dbmodBefore: 0,
  dbmodAfter: 1,
  committed: true,
  saved: true,
  fileLastWriteUtc: "2026-11-11T09:30:00.0000000+00:00",
  fileBytes: 123456,
  backupPath: "C:\\Backups\\Target.20261111-103000.dwg",
};
/**
 * The receipt as the assistant gets it: the drawing it asked for and the file
 * size are left out, everything it acts on stays.
 */
const { drawing: _drawing, fileBytes: _fileBytes, ...compactReceipt } = receipt;

/** features=null models a plugin from before the safety switches existed. */
async function startMockPlugin({ features, reply }) {
  const requests = [];
  const server = net.createServer((socket) => {
    let buffered = Buffer.alloc(0);
    socket.on("data", (chunk) => {
      buffered = Buffer.concat([buffered, chunk]);
      const delimiter = buffered.indexOf(0x0a);
      if (delimiter < 0) return;
      const request = JSON.parse(buffered.subarray(0, delimiter).toString("utf8"));
      requests.push(request);
      const body =
        request.method === "getCivil3DHealth"
          ? { result: { connected: true, ...(features ? { features } : {}) } }
          : reply(request);
      socket.write(JSON.stringify({ jsonrpc: "2.0", id: request.id, ...body }) + "\n");
    });
  });
  await new Promise((resolve, reject) => {
    server.once("error", reject);
    server.listen(0, "127.0.0.1", resolve);
  });
  return {
    port: server.address().port,
    requests,
    scripts: () => requests.filter((request) => request.method === "executeCode"),
    close: () =>
      new Promise((resolve, reject) => server.close((error) => (error ? reject(error) : resolve()))),
  };
}

async function withTools(mockPlugin, run) {
  const saved = {
    CIVIL3D_HOST: process.env.CIVIL3D_HOST,
    CIVIL3D_PORT: process.env.CIVIL3D_PORT,
    CIVIL3D_CONNECT_TIMEOUT: process.env.CIVIL3D_CONNECT_TIMEOUT,
    LOG_LEVEL: process.env.LOG_LEVEL,
  };
  process.env.CIVIL3D_HOST = "127.0.0.1";
  process.env.CIVIL3D_PORT = String(mockPlugin.port);
  process.env.CIVIL3D_CONNECT_TIMEOUT = "1000";
  process.env.LOG_LEVEL = "error";

  const { registerExecuteTool } = await import("../../build/tools/executeTool.js");
  const { registerQueryTool } = await import("../../build/tools/queryTool.js");
  const [clientTransport, serverTransport] = InMemoryTransport.createLinkedPair();
  const server = new McpServer({ name: "write-safety-test", version: "1.0.0" });
  registerExecuteTool(server);
  registerQueryTool(server);
  const client = new Client({ name: "write-safety-client", version: "1.0.0" });
  try {
    await server.connect(serverTransport);
    await client.connect(clientTransport);
    await run(client);
  } finally {
    await client.close();
    await server.close();
    await mockPlugin.close();
    for (const [name, value] of Object.entries(saved)) {
      if (value === undefined) delete process.env[name];
      else process.env[name] = value;
    }
  }
}

test("a write returns the plugin's receipt in a block of its own and forwards the safety switches", async () => {
  const mockPlugin = await startMockPlugin({
    features: ["activeDrawing", "writeSafety"],
    reply: () => ({ result: { created: 3 }, receipt }),
  });
  await withTools(mockPlugin, async (client) => {
    const { tools } = await client.listTools();
    const execute = tools.find((tool) => tool.name === "civil3d_execute");
    const query = tools.find((tool) => tool.name === "civil3d_query");
    for (const name of ["requireClean", "backup"]) {
      assert.equal(execute.inputSchema.properties[name].type, "boolean");
      assert.equal(execute.inputSchema.required.includes(name), false);
      assert.equal(query.inputSchema.properties[name], undefined, `${name} belongs to writes only`);
    }
    assert.equal(execute.inputSchema.properties.backupDirectory.type, "string");
    assert.equal(query.inputSchema.properties.backupDirectory, undefined);

    const result = await client.callTool({
      name: "civil3d_execute",
      arguments: {
        code: "return 1;",
        expectedDrawing,
        description: "Rename the alignments",
        requireClean: true,
        backup: true,
        backupDirectory: "C:\\Backups",
        saveDrawing: true,
      },
    });
    assert.notEqual(result.isError, true);
    assert.equal(result.content.length, 2);
    assert.deepEqual(JSON.parse(result.content[0].text), { created: 3 }, "the result keeps its own block and shape");
    assert.deepEqual(JSON.parse(result.content[1].text), { receipt: compactReceipt });

    const [sent] = mockPlugin.scripts();
    assert.equal(sent.params.requireClean, true);
    assert.equal(sent.params.backup, true);
    assert.equal(sent.params.backupDirectory, "C:\\Backups");
    assert.equal(sent.params.description, "Rename the alignments");
    assert.equal(mockPlugin.requests[0].method, "getCivil3DHealth",
      "the plugin is asked whether it knows the switches before they are relied on");

    // A plain write asks nothing extra and sends no switches.
    const before = mockPlugin.requests.length;
    await client.callTool({ name: "civil3d_execute", arguments: { code: "return 2;", expectedDrawing } });
    assert.equal(mockPlugin.requests.length, before + 1);
    const plain = mockPlugin.scripts()[1];
    for (const name of ["requireClean", "backup", "backupDirectory"]) {
      assert.equal(name in plain.params, false);
    }

    // A query has no receipt even if a plugin were to send one.
    const queried = await client.callTool({ name: "civil3d_query", arguments: { code: "return 3;" } });
    assert.equal(queried.content.length, 1);
  });
});

test("a refused or failed write still reports what the plugin found", async () => {
  const refusedReceipt = { ...receipt, dbmodBefore: 5, dbmodAfter: 5, committed: false, saved: false, backupPath: null };
  const mockPlugin = await startMockPlugin({
    features: ["activeDrawing", "writeSafety"],
    reply: () => ({
      error: { code: "CIVIL3D.DRAWING_NOT_CLEAN", message: "The active drawing has unsaved changes (DBMOD=5), so nothing was run." },
      receipt: refusedReceipt,
    }),
  });
  await withTools(mockPlugin, async (client) => {
    const result = await client.callTool({
      name: "civil3d_execute",
      arguments: { code: "return 1;", expectedDrawing, requireClean: true },
    });
    assert.equal(result.isError, true);
    assert.match(result.content[0].text, /unsaved changes/);
    const { drawing: _d, fileBytes: _f, backupPath: _b, ...refusedRest } = refusedReceipt;
    // 5 is more than the plain object mark, so its meaning is spelled out.
    const shownReceipt = {
      ...refusedRest,
      dbmodBeforeMeaning: "objects, variables",
      dbmodAfterMeaning: "objects, variables",
    };
    assert.deepEqual(JSON.parse(result.content[1].text), { receipt: shownReceipt });
    assert.equal(result.structuredContent.error.code, "CIVIL3D.DRAWING_NOT_CLEAN");
    assert.equal(result.structuredContent.error.category, "drawing");
    assert.equal(result.structuredContent.error.outcome, "not_started");
    assert.equal(result.structuredContent.error.retryable, false);
    assert.deepEqual(result.structuredContent.receipt, shownReceipt, "both forms carry the same receipt");
  });
});

test("the safety switches are never sent to a plugin that would ignore them", async () => {
  const mockPlugin = await startMockPlugin({ features: null, reply: () => ({ result: { ok: true } }) });
  await withTools(mockPlugin, async (client) => {
    for (const switches of [{ requireClean: true }, { backup: true }, { backup: true, backupDirectory: "C:\\Backups" }]) {
      const result = await client.callTool({
        name: "civil3d_execute",
        arguments: { code: "return 1;", expectedDrawing, ...switches },
      });
      assert.equal(result.isError, true);
      assert.equal(result.structuredContent.error.code, "CIVIL3D.PLUGIN_UPDATE_REQUIRED");
      assert.equal(result.structuredContent.error.outcome, "not_started");
    }
    assert.equal(mockPlugin.scripts().length, 0, "nothing may run when a safety switch would be ignored");

    // The same older plugin still serves writes that do not use the switches.
    const plain = await client.callTool({
      name: "civil3d_execute",
      arguments: { code: "return 2;", expectedDrawing, requireClean: false },
    });
    assert.notEqual(plain.isError, true);
    assert.equal(plain.content.length, 1, "an older plugin sends no receipt and the reply stays as it was");
    assert.equal(mockPlugin.scripts().length, 1);
  });
});

test("the receipt keeps what is unusual: another drawing, a reused backup, an extra save, a preview", async () => {
  const otherDrawing = {
    databaseFilename: "C:\\Projects\\Plans\\Other.dwg",
    fingerprintGuid: "{99999999-2222-4333-8444-555555555555}",
  };
  const replies = [
    // Same drawing written differently (case, braces): still the requested one.
    {
      ...receipt,
      drawing: { databaseFilename: "c:\\projects\\plans\\TARGET.dwg", fingerprintGuid: "11111111222243338444555555555555" },
      preview: false,
      backupReused: false,
      saveSettle: { clean: true, checks: 1, extraSaves: 0, dbmodAfterFirstSave: 0 },
    },
    {
      ...receipt,
      drawing: otherDrawing,
      backupReused: true,
      saveSettle: { clean: true, checks: 2, extraSaves: 1, dbmodAfterFirstSave: 1 },
    },
    {
      ...receipt,
      preview: true,
      committed: false,
      saved: false,
      backupPath: null,
      fileLastWriteUtc: null,
      saveSettle: { clean: false, checks: 1, extraSaves: 0, dbmodAfterFirstSave: 1, stopped: "activeDrawingChanged" },
    },
  ];
  let next = 0;
  const mockPlugin = await startMockPlugin({
    features: ["activeDrawing", "writeSafety"],
    reply: () => ({ result: null, receipt: replies[next++] }),
  });
  await withTools(mockPlugin, async (client) => {
    const write = async () =>
      JSON.parse(
        (await client.callTool({ name: "civil3d_execute", arguments: { code: "return null;", expectedDrawing } }))
          .content[1].text
      ).receipt;

    assert.deepEqual(await write(), compactReceipt, "a quiet receipt keeps only what is acted on");

    const unusual = await write();
    assert.deepEqual(unusual.drawing, otherDrawing, "a drawing other than the requested one is named");
    assert.equal(unusual.backupReused, true);
    assert.deepEqual(unusual.saveSettle, replies[1].saveSettle, "an extra save is reported");

    const preview = await write();
    assert.equal(preview.preview, true);
    assert.equal(preview.committed, false);
    assert.equal(Object.hasOwn(preview, "backupPath"), false, "no backup: the field is left out");
    assert.equal(preview.saveSettle.stopped, "activeDrawingChanged", "a stopped settle step is reported");
    assert.equal(Object.hasOwn(preview, "drawing"), false);
  });
});

test("DBMOD bits are spelled out where they are more than the object mark", async () => {
  const { describeDbmod, compactReceipt: compact } = await import("../../build/tools/compactReplies.js");
  assert.equal(describeDbmod(0), undefined);
  assert.equal(describeDbmod(1), "objects");
  assert.equal(describeDbmod(16), "view");
  assert.equal(describeDbmod(17), "objects, view");
  assert.equal(describeDbmod(61), "objects, variables, window, view, fields");
  assert.equal(describeDbmod(2), "bit 2");
  assert.equal(describeDbmod(-1), undefined);
  assert.equal(describeDbmod(1.5), undefined);
  assert.equal(describeDbmod(null), undefined);
  const plain = compact({ ...receipt, dbmodBefore: 0, dbmodAfter: 1 }, expectedDrawing);
  assert.equal(Object.hasOwn(plain, "dbmodAfterMeaning"), false, "the plain object mark needs no words");
  assert.equal(Object.hasOwn(plain, "dbmodBeforeMeaning"), false);
  const viewOnly = compact({ ...receipt, dbmodBefore: 16, dbmodAfter: 17 }, expectedDrawing);
  assert.equal(viewOnly.dbmodBeforeMeaning, "view");
  assert.equal(viewOnly.dbmodAfterMeaning, "objects, view");

  const { compactStatus } = await import("../../build/tools/compactReplies.js");
  const status = (dbmod) => compactStatus({
    server: { version: "1", commit: "abc", dirty: false, skillCount: 1, runByNameCount: 1 },
    instances: [{
      instanceId: "a", buildMatchesServer: true, activeDrawingKnown: true,
      activeDrawing: { ...expectedDrawing, observedAtUtc: null, dbmod, activeCommand: null },
      openDrawings: null, operationInProgress: false, queueDepth: 0, features: [],
    }],
    warnings: [], guide: "",
  }).instances[0].activeDrawing;
  assert.equal(status(16).dbmodMeaning, "view");
  assert.equal(Object.hasOwn(status(1), "dbmodMeaning"), false);
  assert.equal(Object.hasOwn(status(0), "dbmodMeaning"), false);
});

test("without expectedDrawing the receipt names the drawing it wrote", async () => {
  const { compactReceipt: compact } = await import("../../build/tools/compactReplies.js");
  assert.deepEqual(compact(receipt, undefined).drawing, expectedDrawing);
  // An unsaved drawing has an empty name on both sides.
  const unsaved = { databaseFilename: "", fingerprintGuid: expectedDrawing.fingerprintGuid };
  assert.equal(Object.hasOwn(compact({ ...receipt, drawing: unsaved }, unsaved), "drawing"), false);
  assert.deepEqual(compact({ ...receipt, drawing: unsaved }, expectedDrawing).drawing, unsaved);
});

test("undoWriteId sends no script, only the write to take back and the write inputs", async () => {
  const writeId = "abcdef0123456789abcdef0123456789";
  const undo = { writeId, complete: true, removed: 3, restored: 0, reverted: 1, steps: 1 };
  const mock = await startMockPlugin({
    features: ["writeSafety", "undoWrite"],
    reply: () => ({ result: { undone: true, writeId }, receipt: { drawing: expectedDrawing, committed: true, saved: true, dbmodAfter: 0, undo } }),
  });
  await withTools(mock, async (client) => {
    const call = (args) => client.callTool({ name: "civil3d_execute", arguments: { undoWriteId: writeId, expectedDrawing, ...args } });
    const result = await call({ saveDrawing: true, requireClean: true, description: "Take it back" });
    assert.notEqual(result.isError, true, result.content[0].text);
    assert.deepEqual(JSON.parse(result.content[1].text).receipt, { committed: true, saved: true, dbmodAfter: 0, undo });
    assert.equal(mock.scripts().length, 0, "no script is sent");
    const sent = mock.requests.filter((request) => request.method === "undoWrite");
    assert.equal(sent.length, 1);
    assert.deepEqual(sent[0].params, {
      writeId, description: "Take it back", expectedDrawing, saveDrawing: true, requireClean: true,
    });

    for (const [args, named] of [
      [{ code: "return 1;" }, /leave out code/],
      [{ skill: "rebuild_corridors", params: {} }, /leave out skill, params/],
      [{ preview: false }, /leave out preview/],
      [{ idempotencyKey: "again", timeoutSeconds: 5, changeItems: 0 }, /leave out changeItems, idempotencyKey, timeoutSeconds/],
      [{ expectedDrawing: undefined }, /expectedDrawing/],
    ]) {
      const refused = await call(args);
      assert.equal(refused.isError, true);
      assert.match(refused.content[0].text, named);
    }
    assert.equal(mock.requests.filter((request) => request.method === "undoWrite").length, 1);
  });
});

test("an older plugin is never asked to undo, and a refusal says that nothing was undone", async () => {
  const args = { undoWriteId: "abcdef0123456789abcdef0123456789", expectedDrawing };
  const older = await startMockPlugin({ features: ["writeSafety"], reply: () => ({ result: null }) });
  await withTools(older, async (client) => {
    const result = await client.callTool({ name: "civil3d_execute", arguments: args });
    assert.equal(result.structuredContent.error.code, "CIVIL3D.PLUGIN_UPDATE_REQUIRED");
    assert.ok(older.requests.every((request) => request.method === "getCivil3DHealth"));
  });
  for (const [code, outcome] of [["CIVIL3D.UNDO_REFUSED", "not_started"], ["CIVIL3D.UNDO_FAILED", "reported_error"], ["CIVIL3D.COMMIT_UNCERTAIN", "unknown"]]) {
    const plugin = await startMockPlugin({
      features: ["undoWrite"], reply: () => ({ error: { code, message: "the command LINE ran in the drawing after it" } }),
    });
    await withTools(plugin, async (client) => {
      const { error } = (await client.callTool({ name: "civil3d_execute", arguments: args })).structuredContent;
      assert.equal(error.code, code);
      assert.equal(error.outcome, outcome);
      assert.equal(/Hint: nothing was undone/.test(error.message), code === "CIVIL3D.UNDO_REFUSED");
    });
  }
  // After a change of a surface the hint must not send the user to Undo: it can end Civil 3D.
  const surface = await startMockPlugin({
    features: ["undoWrite"], reply: () => ({ error: { code: "CIVIL3D.UNDO_REFUSED", message: "Do not press Undo for it in Civil 3D either." } }),
  });
  await withTools(surface, async (client) => {
    const { error } = (await client.callTool({ name: "civil3d_execute", arguments: args })).structuredContent;
    assert.doesNotMatch(error.message, /who can use Undo/);
  });
});
