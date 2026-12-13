// The tool side of reading a saved drawing file (civil3d_query drawingFile)
// and of the drawing switch a write asks for (ActivateDrawingAfterCall).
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
const sideFile = "C:\\Projects\\Other\\Saved.dwg";
const fileInfo = {
  path: sideFile,
  fingerprintGuid: "{22222222-2222-4333-8444-555555555555}",
  fileLastWriteUtc: "2026-11-30T10:00:00.0000000+00:00",
  fileBytes: 1300000,
  readMs: 120,
  openInThisCivil: false,
  state: "saved file as it is on disk",
};
const ALL_FEATURES = ["activeDrawing", "writeSafety", "preview", "changeList", "drawingFile", "drawingSwitch", "openDrawings", "rejectWrite"];
const OLD_FEATURES = ["activeDrawing", "writeSafety", "preview", "changeList"];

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
          ? { result: { connected: true, features } }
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
    scripts: () => requests.filter((request) => request.method === "executeCode"),
    close: () =>
      new Promise((resolve, reject) => server.close((error) => (error ? reject(error) : resolve()))),
  };
}

async function withTools(mockPlugin, run) {
  const names = ["CIVIL3D_HOST", "CIVIL3D_PORT", "CIVIL3D_CONNECT_TIMEOUT", "LOG_LEVEL"];
  const saved = Object.fromEntries(names.map((name) => [name, process.env[name]]));
  process.env.CIVIL3D_HOST = "127.0.0.1";
  process.env.CIVIL3D_PORT = String(mockPlugin.port);
  process.env.CIVIL3D_CONNECT_TIMEOUT = "1000";
  process.env.LOG_LEVEL = "error";

  const { registerExecuteTool } = await import("../../build/tools/executeTool.js");
  const { registerQueryTool } = await import("../../build/tools/queryTool.js");
  const [clientTransport, serverTransport] = InMemoryTransport.createLinkedPair();
  const server = new McpServer({ name: "drawing-targets-test", version: "1.0.0" });
  registerExecuteTool(server);
  registerQueryTool(server);
  const client = new Client({ name: "drawing-targets-client", version: "1.0.0" });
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

test("a query with drawingFile sends the path and returns the file block after the result", async () => {
  const mockPlugin = await startMockPlugin({
    features: ALL_FEATURES,
    reply: () => ({ result: { alignments: 2 }, drawingFile: fileInfo }),
  });
  await withTools(mockPlugin, async (client) => {
    const reply = await client.callTool({
      name: "civil3d_query",
      arguments: { code: "return 1;", drawingFile: sideFile },
    });
    assert.notEqual(reply.isError, true);
    assert.equal(mockPlugin.scripts().at(-1).params.drawingFile, sideFile);
    assert.equal(mockPlugin.scripts().at(-1).params.readOnly, true);
    assert.equal(reply.content.length, 2);
    assert.deepEqual(JSON.parse(reply.content[0].text), { alignments: 2 }, "the result keeps its own block");
    assert.deepEqual(JSON.parse(reply.content[1].text), { drawingFile: fileInfo });
  });
});

test("a read recipe run by name can read a saved file too", async () => {
  const mockPlugin = await startMockPlugin({
    features: ALL_FEATURES,
    reply: () => ({ result: { ok: true }, drawingFile: fileInfo }),
  });
  await withTools(mockPlugin, async (client) => {
    const reply = await client.callTool({
      name: "civil3d_query",
      arguments: { skill: "drawing_info", drawingFile: sideFile },
    });
    assert.notEqual(reply.isError, true);
    const sent = mockPlugin.scripts().at(-1).params;
    assert.equal(sent.drawingFile, sideFile);
    assert.match(sent.code, /fromFile = Document == null/);
    assert.doesNotMatch(sent.code, /\bDrawingFile\b/, "the recipe must compile on plugins without the DrawingFile global");
  });
});

test("a failed read of a saved file still names the file", async () => {
  const mockPlugin = await startMockPlugin({
    features: ALL_FEATURES,
    reply: () => ({ error: { code: "CIVIL3D.TRANSACTION_FAILED", message: "boom" }, drawingFile: fileInfo }),
  });
  await withTools(mockPlugin, async (client) => {
    const reply = await client.callTool({
      name: "civil3d_query",
      arguments: { code: "return 1;", drawingFile: sideFile },
    });
    assert.equal(reply.isError, true);
    assert.deepEqual(reply.structuredContent.drawingFile, fileInfo);
    assert.ok(reply.content.some((block) => block.text === JSON.stringify({ drawingFile: fileInfo })));
  });
});

test("an unreadable file is a refusal before the script ran", async () => {
  const mockPlugin = await startMockPlugin({
    features: ALL_FEATURES,
    reply: () => ({ error: { code: "CIVIL3D.DRAWING_FILE_UNREADABLE", message: "The drawing file could not be read" } }),
  });
  await withTools(mockPlugin, async (client) => {
    const reply = await client.callTool({
      name: "civil3d_query",
      arguments: { code: "return 1;", drawingFile: sideFile },
    });
    assert.equal(reply.isError, true);
    assert.equal(reply.structuredContent.error.code, "CIVIL3D.DRAWING_FILE_UNREADABLE");
    assert.equal(reply.structuredContent.error.outcome, "not_started");
    assert.equal(reply.structuredContent.error.category, "drawing");
  });
});

test("drawingFile is never sent to a plugin that would read the active drawing instead", async () => {
  const mockPlugin = await startMockPlugin({ features: OLD_FEATURES, reply: () => ({ result: { ok: true } }) });
  await withTools(mockPlugin, async (client) => {
    const refused = await client.callTool({
      name: "civil3d_query",
      arguments: { code: "return 1;", drawingFile: sideFile },
    });
    assert.equal(refused.isError, true);
    assert.equal(refused.structuredContent.error.code, "CIVIL3D.PLUGIN_UPDATE_REQUIRED");
    assert.equal(refused.structuredContent.error.outcome, "not_started");
    assert.equal(mockPlugin.scripts().length, 0);

    // Without the input the same plugin serves the query, with no file block.
    const plain = await client.callTool({ name: "civil3d_query", arguments: { code: "return 1;" } });
    assert.notEqual(plain.isError, true);
    assert.equal(plain.content.length, 1);
    assert.equal("drawingFile" in mockPlugin.scripts().at(-1).params, false);
  });
});

test("a write that switches drawings needs a plugin that can, and returns the switch in its receipt", async () => {
  const receipt = {
    drawing: expectedDrawing,
    committed: true,
    saved: false,
    drawingSwitch: {
      requested: sideFile,
      openReadOnly: true,
      done: true,
      finished: true,
      opened: true,
      alreadyActive: false,
      ms: 900,
      activeDrawing: { databaseFilename: sideFile, fingerprintGuid: fileInfo.fingerprintGuid, isReadOnly: true },
    },
  };
  let mockPlugin = await startMockPlugin({ features: ALL_FEATURES, reply: () => ({ result: { success: true }, receipt }) });
  await withTools(mockPlugin, async (client) => {
    const reply = await client.callTool({
      name: "civil3d_execute",
      arguments: { skill: "switch_drawing", params: { filePath: sideFile }, expectedDrawing },
    });
    assert.notEqual(reply.isError, true);
    assert.match(mockPlugin.scripts().at(-1).params.code, /ActivateDrawingAfterCall\(target, openReadOnly\)/);
    // The drawing that was written is the requested one, so only the switch names a drawing.
    const { drawing: _drawing, ...shown } = receipt;
    assert.deepEqual(JSON.parse(reply.content[1].text), { receipt: shown });
  });

  mockPlugin = await startMockPlugin({ features: OLD_FEATURES, reply: () => ({ result: { success: true } }) });
  await withTools(mockPlugin, async (client) => {
    const refused = await client.callTool({
      name: "civil3d_execute",
      arguments: { skill: "switch_drawing", params: { filePath: sideFile }, expectedDrawing },
    });
    assert.equal(refused.isError, true);
    assert.equal(refused.structuredContent.error.code, "CIVIL3D.PLUGIN_UPDATE_REQUIRED");
    assert.equal(mockPlugin.scripts().length, 0, "a plugin without the switch never gets the script");

    // An ordinary write is not held back by the missing switch.
    const plain = await client.callTool({
      name: "civil3d_execute",
      arguments: { code: "return 1;", expectedDrawing },
    });
    assert.notEqual(plain.isError, true);
  });
});
