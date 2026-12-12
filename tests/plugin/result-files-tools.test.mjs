import assert from "node:assert/strict";
import net from "node:net";
import test from "node:test";
import { Client } from "@modelcontextprotocol/client";
import { InMemoryTransport } from "@modelcontextprotocol/server";
import { McpServer } from "@modelcontextprotocol/server";
import { resultFilesEnabled, usesSaveTable, RESULT_FILES_RULE } from "../../build/tools/resultFiles.js";
import { compactStatus } from "../../build/tools/compactReplies.js";
import { registerSkillsTool } from "../../build/tools/skillsTool.js";

const session = "abc123abc123abc123abc123abc123ab";
const resultRef = session + "." + "b".repeat(32);

const expectedDrawing = {
  databaseFilename: "C:\\Projects\\Plans\\Target.dwg",
  fingerprintGuid: "{11111111-2222-4333-8444-555555555555}",
};

async function startMockPlugin(features, requests) {
  const server = net.createServer((socket) => {
    let buffered = Buffer.alloc(0);
    socket.on("data", (chunk) => {
      buffered = Buffer.concat([buffered, chunk]);
      let delimiter;
      while ((delimiter = buffered.indexOf(0x0a)) >= 0) {
        const request = JSON.parse(buffered.subarray(0, delimiter).toString("utf8"));
        buffered = buffered.subarray(delimiter + 1);
        if (request.method !== "getCivil3DHealth") requests.push(request);
        const body =
          request.method === "getCivil3DHealth"
            ? { result: { connected: true, features, instanceId: session } }
            : request.method === "readResultPage"
              ? { result: { snapshot: { storage: "saved" }, rows: [[20, 90]], nextOffset: 3 } }
            : { result: { result: "ok", receipt: { committed: true } } };
        socket.write(JSON.stringify({ jsonrpc: "2.0", id: request.id, ...body }) + "\n");
      }
    });
  });
  await new Promise((resolve, reject) => {
    server.once("error", reject);
    server.listen(0, "127.0.0.1", resolve);
  });
  return {
    port: server.address().port,
    close: () => new Promise((resolve, reject) => server.close((error) => (error ? reject(error) : resolve()))),
  };
}

async function withTools({ features, resultFiles }, run) {
  const requests = [];
  const mockPlugin = await startMockPlugin(features, requests);
  const names = ["CIVIL3D_HOST", "CIVIL3D_PORT", "CIVIL3D_CONNECT_TIMEOUT", "LOG_LEVEL", "CIVIL3D_MCP_RESULT_FILES"];
  const saved = Object.fromEntries(names.map((name) => [name, process.env[name]]));
  process.env.CIVIL3D_HOST = "127.0.0.1";
  process.env.CIVIL3D_PORT = String(mockPlugin.port);
  process.env.CIVIL3D_CONNECT_TIMEOUT = "1000";
  process.env.LOG_LEVEL = "error";
  if (resultFiles === undefined) delete process.env.CIVIL3D_MCP_RESULT_FILES;
  else process.env.CIVIL3D_MCP_RESULT_FILES = resultFiles;

  const { registerExecuteTool } = await import("../../build/tools/executeTool.js");
  const { registerQueryTool } = await import("../../build/tools/queryTool.js");
  const [clientTransport, serverTransport] = InMemoryTransport.createLinkedPair();
  const server = new McpServer({ name: "result-files-test", version: "1.0.0" });
  registerExecuteTool(server);
  registerQueryTool(server);
  registerSkillsTool(server);
  const client = new Client({ name: "result-files-client", version: "1.0.0" });
  try {
    await server.connect(serverTransport);
    await client.connect(clientTransport);
    await run(client, requests);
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

const executeArguments = (code) => ({
  code,
  expectedDrawing,
  description: "test write",
});

test("result files are on unless the setting says off", () => {
  assert.equal(resultFilesEnabled({}), true);
  for (const value of ["on", "1", "true", "", " yes "]) assert.equal(resultFilesEnabled({ CIVIL3D_MCP_RESULT_FILES: value }), true);
  for (const value of ["off", "OFF", " 0 ", "false", "no"]) {
    assert.equal(resultFilesEnabled({ CIVIL3D_MCP_RESULT_FILES: value }), false, value);
  }
  assert.equal(usesSaveTable('return SaveTable("rows", rows);'), true);
  assert.equal(usesSaveTable("return SaveTable (\"rows\", rows);"), true);
  assert.equal(usesSaveTable("var mySaveTables = 1; return mySaveTables;"), false);
});

test("a section comparison uses distinct archives in one session and requires plugin support", async () => {
  const compareTo = session + "." + "a".repeat(32);
  const args = slice => ({ name: "civil3d_skills", arguments: { action: "result", resultRef, slice } });
  await withTools({ features: ["resultPages"] }, async (client, requests) => {
    const reply = await client.callTool(args({ compareTo }));
    assert.equal(reply.structuredContent.error.code, "CIVIL3D.PLUGIN_UPDATE_REQUIRED");
    assert.equal(requests.length, 0);
  });
  await withTools({ features: ["resultPages", "sectionComparison"] }, async (client, requests) => {
    for (const bad of [{ compareTo: resultRef }, { compareTo: "file.jsonl" },
      { compareTo: "c".repeat(32) + "." + "a".repeat(32) }, { distanceTolerance: 0.1 },
      { compareTo, slopeTolerancePoints: -1 }, { compareTo, collection: "rows" }]) {
      const reply = await client.callTool(args(bad));
      assert.equal(reply.structuredContent.error.code, "CIVIL3D.INVALID_INPUT");
    }
    const ok = { compareTo, distanceTolerance: 0.001, slopeTolerancePoints: 0.01,
      where: { changed: true }, select: ["stationKey", "side", "delta.slopePoints"] };
    const reply = await client.callTool(args(ok));
    assert.notEqual(reply.isError, true);
    assert.equal(requests.length, 1);
    assert.equal(requests[0].method, "readResultPage");
    assert.deepEqual(requests[0].params, { ...ok, resultRef, limit: 20 });
  });
});

test("a snapshot request routes to the source process, with a bounded slice and no script", async () => {
  const slice = {
    offset: 2, select: ["stationKey", "point.z"], where: { stationKey: { min: 20, max: 30 }, side: "right" },
  };
  await withTools({ features: ["resultPages"] }, async (client, requests) => {
    const read = (params) => client.callTool({
      name: "civil3d_skills", arguments: { action: "result", resultRef, ...params },
    });
    for (const invalid of [
      { resultRef: "/tmp/example.json" }, { instanceId: "a".repeat(32) }, { limit: 201 },
      { slice: { path: "example" } }, { slice: { select: ["x", "x"] } },
      { slice: { offset: 1.5 } }, { slice: { where: { z: { min: 90, max: 80 } } } },
      { slice: { where: { key: { other: true } } } },
    ]) {
      const bad = await read(invalid);
      assert.equal(bad.isError, true);
      assert.equal(bad.structuredContent.error.code, "CIVIL3D.INVALID_INPUT");
    }
    assert.equal(requests.length, 0);
    const response = await read({ slice, limit: 1 });
    assert.notEqual(response.isError, true, response.content[0].text);
    const data = JSON.parse(response.content[0].text);
    assert.equal(data.snapshot.storage, "saved");
    assert.deepEqual(data.rows, [[20, 90]]);
    assert.equal(data.nextOffset, 3);
    assert.equal(requests.length, 1);
    assert.equal(requests[0].method, "readResultPage");
    assert.deepEqual(requests[0].params, { ...slice, resultRef, limit: 1 });
    const stale = await read({ resultRef: "a".repeat(32) + "." + "b".repeat(32) });
    assert.equal(stale.isError, true);
    assert.equal(requests.length, 1);
  });
  await withTools({ features: ["resultFiles"] }, async (client, requests) => {
    const reply = await client.callTool({ name: "civil3d_skills", arguments: { action: "result", resultRef } });
    assert.equal(reply.structuredContent.error.code, "CIVIL3D.PLUGIN_UPDATE_REQUIRED");
    assert.equal(requests.length, 0);
  });
});

test("with result files on, both tools ask the plugin for them and state the rule", async () => {
  await withTools({ features: ["activeDrawing", "writeSafety", "resultFiles"] }, async (client, requests) => {
    const { tools } = await client.listTools();
    const query = tools.find((tool) => tool.name === "civil3d_query");
    assert.ok(query.description.includes(RESULT_FILES_RULE.trim()), "the query description states the rule");

    await client.callTool({ name: "civil3d_query", arguments: { code: 'return SaveTable("rows", new[] { 1 });' } });
    await client.callTool({ name: "civil3d_execute", arguments: executeArguments("return 1;") });
    const sent = requests.filter((request) => request.method === "executeCode");
    assert.equal(sent.length, 2);
    for (const request of sent) assert.equal(request.params.resultFiles, true);
  });
});

test("with result files off, nothing asks for them and the rule is not stated", async () => {
  await withTools({ features: ["activeDrawing", "writeSafety", "resultFiles"], resultFiles: "off" }, async (client, requests) => {
    const { tools } = await client.listTools();
    for (const tool of tools) assert.ok(!tool.description.includes("SaveTable"), `${tool.name} does not mention SaveTable`);

    await client.callTool({ name: "civil3d_query", arguments: { code: "return 1;" } });
    await client.callTool({ name: "civil3d_execute", arguments: executeArguments("return 1;") });
    const sent = requests.filter((request) => request.method === "executeCode");
    assert.equal(sent.length, 2);
    for (const request of sent) assert.equal("resultFiles" in request.params, false);
  });
});

test("a script that calls SaveTable is not sent to a plugin without it", async () => {
  await withTools({ features: ["activeDrawing", "writeSafety"] }, async (client, requests) => {
    for (const [name, args] of [
      ["civil3d_query", { code: 'return SaveTable("rows", new[] { 1 });' }],
      ["civil3d_execute", executeArguments('return SaveTable("rows", new[] { 1 });')],
    ]) {
      const reply = await client.callTool({ name, arguments: args });
      assert.equal(reply.isError, true, name);
      assert.equal(reply.structuredContent.error.code, "CIVIL3D.PLUGIN_UPDATE_REQUIRED", name);
      assert.equal(reply.structuredContent.error.outcome, "not_started", name);
    }
    assert.equal(requests.filter((request) => request.method === "executeCode").length, 0);

    // Without SaveTable an older plugin still runs the call (it ignores the flag).
    const plain = await client.callTool({ name: "civil3d_query", arguments: { code: "return 1;" } });
    assert.notEqual(plain.isError, true);
  });
});

test("archive-capable recipes need the compact overload even for inline views", async () => {
  for (const supported of [false, true]) {
    const features = ["resultFiles", "resultPages", "roadMath", "drawingFile", "corridorCodes"];
    if (supported) features.push("compactTables");
    await withTools({ features }, async (client, requests) => {
      for (const [skill, params] of [
        ["material_quantity_report", { groupHandle: "AC", materialListGuid: expectedDrawing.fingerprintGuid,
          startStation: 5, endStation: 10, view: "summary" }],
        ["road_samples", { alignmentHandle: "AC", stations: [1, 2] }],
        ["road_section", { corridorHandle: "AC", innerCode: "Origin", outerCode: "Edge" }],
        ["corridor_points_by_code", { corridorHandle: "AC", pointCodes: ["ETW"] }],
      ]) {
        const reply = await client.callTool({ name: "civil3d_query", arguments: { skill, params } });
        if (supported) assert.notEqual(reply.isError, true, JSON.stringify(reply.content));
        else {
          assert.equal(reply.isError, true, skill);
          assert.equal(reply.structuredContent.error.code, "CIVIL3D.PLUGIN_UPDATE_REQUIRED");
          assert.match(reply.content[0].text, /compactTables/);
        }
      }
      assert.equal(requests.filter(r => r.method === "executeCode").length, supported ? 4 : 0);
      const simple = await client.callTool({ name: "civil3d_query", arguments: { code: 'return SaveTable("rows", new[] { 1 });' } });
      assert.notEqual(simple.isError, true);
    });
  }
});

test("road context needs DrawingFile support on active and saved drawing calls", async () => {
  for (const supported of [false, true]) {
    const features = supported ? ["roadMath", "drawingFile"] : ["roadMath"];
    await withTools({ features }, async (client, requests) => {
      for (const drawingFile of [undefined, "/example/side.dwg"]) {
        const reply = await client.callTool({ name: "civil3d_query", arguments: {
          skill: "road_context", params: { corridorHandle: "AC", startStation: 5.25, endStation: 5.25 }, drawingFile,
        } });
        if (supported) assert.notEqual(reply.isError, true, JSON.stringify(reply.content));
        else assert.equal(reply.structuredContent.error.code, "CIVIL3D.PLUGIN_UPDATE_REQUIRED");
      }
      assert.equal(requests.filter((r) => r.method === "executeCode").length, supported ? 2 : 0);
    });
  }
});

test("status names the setting only when it is off", () => {
  const status = (resultFiles) => ({
    server: { version: "1", commit: "abc", dirty: false, skillCount: 1, runByNameCount: 1, resultFiles },
    instances: [],
    warnings: [],
    guide: "g",
  });
  assert.equal("resultFiles" in compactStatus(status(true)).server, false);
  assert.equal(compactStatus(status(false)).server.resultFiles, false);
});

test("only named reads suggest literal names, and a literal comparison run preserves the same source", async () => {
  const previous = process.env.CIVIL3D_MCP_QUERY_CACHE;
  try {
    delete process.env.CIVIL3D_MCP_QUERY_CACHE;
    await withTools({ features: [] }, async (client, requests) => {
      const args = { skill: "station_offset", params: { alignmentName: "Főút", station: 1.25 } };
      for (const [name, params] of [
        ["civil3d_query", args],
        ["civil3d_execute", { ...args, expectedDrawing }],
        ["civil3d_query", { code: "var station = 1.25d; return station;" }],
      ]) assert.notEqual((await client.callTool({ name, arguments: params })).isError, true);
      process.env.CIVIL3D_MCP_QUERY_CACHE = "literal";
      await client.callTool({ name: "civil3d_query", arguments: args });
      const sent = requests.filter(r => r.method === "executeCode").map(r => r.params);
      assert.equal(sent.length, 4);
      assert.deepEqual(sent[0].queryParameters.sort(), ["alignmentName", "station"]);
      assert.ok(sent.slice(1).every(p => !("queryParameters" in p)));
      assert.equal(sent[0].code, sent[1].code);
      assert.equal(sent[0].code, sent[3].code);
      assert.match(sent[0].code, /var station = 1\.25d;/);
    });
  } finally {
    if (previous === undefined) delete process.env.CIVIL3D_MCP_QUERY_CACHE;
    else process.env.CIVIL3D_MCP_QUERY_CACHE = previous;
  }
});

test("a station recipe checks for roadMath before dispatch, on either tool", async () => {
  for (const supported of [false, true]) {
    await withTools({ features: supported ? ["roadMath"] : [] }, async (client, requests) => {
      const params = {
        corridorHandle: "AC",
        stationPlan: [{ baselineGuid: expectedDrawing.fingerprintGuid, stationKey: "123.456789012345" }],
        requiredShapeCodes: ["SaveTable(", "ActivateDrawingAfterCall", "RejectWrite("],
      };
      for (const name of ["civil3d_query", "civil3d_execute"]) {
        const reply = await client.callTool({ name, arguments: { expectedDrawing, skill: "corridor_section_check", params } });
        if (supported) assert.notEqual(reply.isError, true, JSON.stringify(reply.content));
        else {
          assert.equal(reply.structuredContent.error.code, "CIVIL3D.PLUGIN_UPDATE_REQUIRED");
          assert.match(reply.content[0].text, /roadMath/);
        }
      }
      const sent = requests.filter((request) => request.method === "executeCode");
      assert.equal(sent.length, supported ? 2 : 0);
      for (const request of sent) assert.match(request.params.code, /"123\.456789012345"/);
      // Similar-looking strings or a local variable in free C# are the caller's choice.
      const plain = await client.callTool({ name: "civil3d_query", arguments: { code: 'return "Road.Stations(1)";' } });
      assert.notEqual(plain.isError, true);
    });
  }
});

test("older plugins report the missing corridor helpers before sending a named query", async () => {
  const features = ["roadMath", "resultFiles", "resultPages", "drawingFile", "compactTables"];
  await withTools({ features }, async (client, requests) => {
    const query = (skill, params) => client.callTool({ name: "civil3d_query", arguments: { skill, params } });
    for (const [skill, params] of [
      ["corridor_code_inventory", { corridorHandle: "AC" }],
      ["road_section", { corridorHandle: "AC", linkCode: "Lane" }],
      ["road_section", { corridorHandle: "AC", innerCode: "Origin", outerCode: "Edge" }],
    ]) {
      const reply = await query(skill, params);
      assert.equal(reply.structuredContent.error.code, "CIVIL3D.PLUGIN_UPDATE_REQUIRED");
      assert.equal(reply.structuredContent.error.outcome, "not_started");
      assert.match(reply.content[0].text, /corridorCodes/);
    }
    assert.equal(requests.filter(r => r.method === "executeCode").length, 0);
    const plain = await query("corridor_section_check", {
      corridorHandle: "AC", requiredShapeCodes: ["Road.Codes()", "part.CodedLink(", "geometry.MeasureLink("],
    });
    assert.notEqual(plain.isError, true);
    assert.notEqual((await query("code_set_style_inventory", {})).isError, true);
    assert.equal(requests.filter(r => r.method === "executeCode").length, 2);
  });
});
