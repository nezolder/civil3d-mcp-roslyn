import assert from "node:assert/strict";
import test from "node:test";
import { Client } from "@modelcontextprotocol/client";
import { InMemoryTransport } from "@modelcontextprotocol/server";
import { McpServer } from "@modelcontextprotocol/server";
import { SERVER_BUILD, SERVER_VERSION, buildsDiffer, serverVersionLabel } from "../../build/buildInfo.js";
import { SKILLS_DIR, registerSkillsTool } from "../../build/tools/skillsTool.js";
import { readWriteStatus } from "../../build/utils/writeStatus.js";

const OTHER_COMMIT = "0123456789abcdef0123456789abcdef01234567";
const FIRST_INSTANCE = "11111111111141118111111111111111";
const SECOND_INSTANCE = "22222222222242228222222222222222";

function instance(overrides) {
  return {
    instanceId: FIRST_INSTANCE,
    processId: 41001,
    port: 8080,
    startedAtUtc: "2026-11-11T08:00:00Z",
    pluginBuild: { ...SERVER_BUILD },
    buildMatchesServer: SERVER_BUILD.commit === "unknown" ? null : true,
    activeDrawingKnown: true,
    activeDrawing: {
      databaseFilename: "C:\\Projects\\First.dwg",
      fingerprintGuid: "{AAAAAAAA-BBBB-4CCC-8DDD-EEEEEEEEEEEE}",
      observedAtUtc: "2026-11-11T09:00:00Z",
    },
    operationInProgress: false,
    queueDepth: 0,
    executionBackend: "modal",
    features: ["activeDrawing", "writeSafety"],
    ...overrides,
  };
}

async function readStatus(listInstances, view, lookup = {}) {
  const [clientTransport, serverTransport] = InMemoryTransport.createLinkedPair();
  const server = new McpServer({ name: "status-test", version: "1.0.0" });
  registerSkillsTool(server, { listInstances });
  const client = new Client({ name: "status-test-client", version: "1.0.0" });
  try {
    await server.connect(serverTransport);
    await client.connect(clientTransport);
    return await client.callTool({
      name: "civil3d_skills",
      arguments: { action: "status", ...(view ? { view } : {}), ...lookup },
    });
  } finally {
    await client.close();
    await server.close();
  }
}

test("write status preserves unknown commit and cannot present contradictory replies as success", () => {
  const pending = {
    state: "pending", writeId: FIRST_INSTANCE, drawing: {
      databaseFilename: "target.dwg", fingerprintGuid: "{AAAAAAAA-BBBB-4CCC-8DDD-EEEEEEEEEEEE}",
    }, saveRequested: true, committed: null, saved: null,
  };
  const uncertain = {
    ...pending, state: "uncertain", saved: false, dbmodAfter: null, settledClean: null,
    hadError: true, finishedAtUtc: "2026-12-10T09:00:00Z",
  };
  for (const item of [pending, uncertain, { state: "notRetained" }]) {
    assert.deepEqual(readWriteStatus({ ...item, unexpected: "other data" }), item);
  }
  for (const invalid of [null, {}, { ...pending, saved: true }, { ...uncertain, committed: true },
    { ...uncertain, state: "committed" }, { ...uncertain, committed: false }, { ...uncertain, writeId: "bad" }]) {
    assert.deepEqual(readWriteStatus(invalid), { state: "unavailable" });
  }
});

test("status checks an explicit key only with the original instance and preserves the reply", async () => {
  const lookup = { instanceId: FIRST_INSTANCE, idempotencyKey: "write:just-this-one" };
  const calls = [];
  const list = async (target) => {
    calls.push(target);
    return [instance({ writeStatus: { state: "notRetained" } })];
  };
  for (const args of [{ idempotencyKey: lookup.idempotencyKey }, { ...lookup, idempotencyKey: "invalid key" }]) {
    const invalid = await readStatus(list, undefined, args);
    assert.equal(invalid.isError, true);
  }
  assert.deepEqual(calls, []);
  for (const view of [undefined, "full"]) {
    const response = await readStatus(list, view, lookup);
    assert.notEqual(response.isError, true);
    const text = response.content[0].text;
    assert.equal(JSON.parse(text).instances[0].writeStatus.state, "notRetained");
    assert.ok(!text.includes(lookup.idempotencyKey));
  }
  assert.deepEqual(calls, [lookup, lookup]);
});

test("status names the server build, its skills folder and every running instance", async () => {
  const instances = [
    // Clean, so that only the commit comparison decides what is called out.
    instance({ pluginBuild: { ...SERVER_BUILD, dirty: false } }),
    instance({
      instanceId: SECOND_INSTANCE,
      processId: 41002,
      port: 49152,
      pluginBuild: { commit: OTHER_COMMIT, dirty: false, builtAtUtc: "2026-11-01T08:00:00Z" },
      buildMatchesServer: SERVER_BUILD.commit === "unknown" ? null : false,
    }),
  ];
  const result = await readStatus(async () => instances, "full");
  assert.notEqual(result.isError, true);
  const status = JSON.parse(result.content[0].text);

  assert.equal(status.server.name, "civil3d-mcp");
  assert.equal(status.server.version, SERVER_VERSION);
  assert.equal(status.server.commit, SERVER_BUILD.commit);
  assert.equal(status.server.builtAtUtc, SERVER_BUILD.builtAtUtc);
  assert.equal(status.server.skillsDirectory, SKILLS_DIR);
  assert.ok(status.server.skillCount > 0);
  assert.ok(status.server.runByNameCount > 0 && status.server.runByNameCount <= status.server.skillCount);
  assert.deepEqual(status.instances, instances);

  if (SERVER_BUILD.commit !== "unknown") {
    const mismatch = status.warnings.filter((warning) => warning.includes(SECOND_INSTANCE));
    assert.equal(mismatch.length, 1, "a plugin from another commit is called out once");
    assert.match(mismatch[0], /0123456/);
    assert.match(mismatch[0], new RegExp(SERVER_BUILD.commit.slice(0, 7)));
    assert.equal(status.warnings.some((warning) => warning.includes(FIRST_INSTANCE)), false,
      "a matching plugin is not mentioned");
  }
});

test("status says so when nothing runs or a plugin is too old to report its build", async () => {
  const none = JSON.parse((await readStatus(async () => [])).content[0].text);
  assert.deepEqual(none.instances, []);
  assert.ok(none.warnings.some((warning) => /No running Civil 3D.*Load once/.test(warning)),
    "a Civil 3D that waits with its load question is no reason to think that none runs");

  const older = JSON.parse(
    (
      await readStatus(async () => [
        instance({
          pluginBuild: null,
          buildMatchesServer: null,
          activeDrawingKnown: false,
          activeDrawing: null,
          features: [],
        }),
      ])
    ).content[0].text
  );
  assert.ok(older.warnings.some((warning) => /older plugin/.test(warning) && warning.includes(FIRST_INSTANCE)));

  const failed = await readStatus(async () => {
    throw new Error("discovery failed");
  });
  assert.equal(failed.isError, true);
  assert.match(failed.content[0].text, /discovery failed/);
});

test("status calls out an instance that refused the session token or asks for none", async () => {
  const status = JSON.parse(
    (
      await readStatus(async () => [
        instance({ pluginBuild: { ...SERVER_BUILD, dirty: false }, authorized: true, tokenRequired: true }),
        instance({
          instanceId: SECOND_INSTANCE,
          processId: 41002,
          pluginBuild: { ...SERVER_BUILD, dirty: false },
          authorized: false,
          tokenRequired: true,
          activeDrawingKnown: false,
          activeDrawing: null,
        }),
      ])
    ).content[0].text
  );
  const refused = status.warnings.filter((warning) => warning.includes(SECOND_INSTANCE));
  assert.equal(refused.length, 1);
  assert.match(refused[0], /session token/);
  assert.match(refused[0], /CIVIL3D\.UNAUTHORIZED/);
  assert.equal(status.warnings.some((warning) => warning.includes(FIRST_INSTANCE)), false,
    "an instance that accepted the token is not mentioned");
  assert.equal(status.instances[1].authorized, false);

  const open = JSON.parse(
    (
      await readStatus(async () => [
        instance({ pluginBuild: { ...SERVER_BUILD, dirty: false }, authorized: true, tokenRequired: false }),
      ])
    ).content[0].text
  );
  assert.ok(open.warnings.some((warning) => /CIVIL3D_MCP_REQUIRE_TOKEN=0/.test(warning)));

  // A plugin from before the token says nothing about it and gets no remark.
  const older = JSON.parse(
    (
      await readStatus(async () => [
        instance({ pluginBuild: { ...SERVER_BUILD, dirty: false }, authorized: true, tokenRequired: null }),
      ])
    ).content[0].text
  );
  assert.equal(older.warnings.some((warning) => /token/.test(warning)), false);
});

test("the version label carries the commit only when it is known", () => {
  const known = { commit: OTHER_COMMIT, dirty: false, builtAtUtc: null };
  const unknown = { commit: "unknown", dirty: null, builtAtUtc: null };
  assert.equal(serverVersionLabel(known), `${SERVER_VERSION}+0123456`);
  assert.equal(serverVersionLabel(unknown), SERVER_VERSION);
  assert.equal(buildsDiffer(known, { ...known }), false);
  assert.equal(buildsDiffer(known, { ...known, commit: OTHER_COMMIT.toUpperCase() }), false);
  assert.equal(buildsDiffer(known, { ...known, commit: "f".repeat(40) }), true);
  assert.equal(buildsDiffer(known, unknown), null, "an unknown side makes no claim either way");
});

test("compact and full status keep timings for a busy Civil session", async () => {
  const fields = {
    operationInProgress: true, currentOperation: "executeCode", operationStage: "SavingDrawing",
    operationElapsedMs: 2900, stageElapsedMs: 0,
  };
  for (const view of [undefined, "full"]) {
    const result = await readStatus(async () => [instance(fields)], view);
    const [busy] = JSON.parse(result.content[0].text).instances;
    for (const [field, value] of Object.entries(fields)) assert.equal(busy[field], value);
  }
});

test("status names the window Civil 3D waits in and the last write, and stays silent without them", async () => {
  const lastWrite = {
    writeId: "abcdef0123456789abcdef0123456789", description: "Add lines", finishedAtUtc: "2026-12-24T00:00:00Z",
    undoable: true, reason: null,
  };
  const window = { title: "Options", text: null, buttons: ["OK", "Cancel"], certain: true };
  const drawing = { databaseFilename: "C:\\Projects\\First.dwg", fingerprintGuid: "{A}", dbmod: 0, activeCommand: null, commandPrompt: null };
  const read = async (fields) =>
    JSON.parse((await readStatus(async () => [instance({ pluginBuild: { ...SERVER_BUILD, dirty: false }, ...fields })])).content[0].text);

  const blocked = await read({
    activeDrawing: { ...drawing, activeCommand: "OPTIONS", commandPrompt: "Command:" }, blockingWindow: window, notResponding: false, lastWrite,
  });
  const [shown] = blocked.instances;
  assert.deepEqual(shown.blockingWindow, window);
  assert.equal("notResponding" in shown, false);
  assert.equal(shown.activeDrawing.commandPrompt, "Command:");
  assert.deepEqual(shown.lastWrite, { writeId: lastWrite.writeId, description: "Add lines", undoable: true });
  const warning = blocked.warnings.find((text) => text.includes('"Options"'));
  assert.match(warning, /is stopped by "Options" \(buttons: OK, Cancel\)/);
  assert.match(warning, /do not press its buttons yourself/, "the answer to a dialog is the user's");

  const doubtful = await read({ activeDrawing: drawing, blockingWindow: { ...window, certain: false } });
  assert.ok(doubtful.warnings.some((text) => /may be waiting for an answer/.test(text)));
  const hung = await read({ activeDrawing: drawing, blockingWindow: null, notResponding: true, lastWrite: { ...lastWrite, undoable: false, reason: "the command LINE ran" } });
  assert.equal(hung.instances[0].notResponding, true);
  assert.equal(hung.instances[0].lastWrite.reason, "the command LINE ran");
  assert.ok(hung.warnings.some((text) => /computing or hung/.test(text)));

  const quiet = await read({ activeDrawing: drawing, blockingWindow: null, notResponding: false, lastWrite: null });
  for (const field of ["blockingWindow", "notResponding", "lastWrite"]) assert.equal(field in quiet.instances[0], false);
  assert.equal("commandPrompt" in quiet.instances[0].activeDrawing, false);
});

test("the default status is compact and keeps what a call is decided on", async () => {
  const active = {
    databaseFilename: "C:\\Projects\\First.dwg",
    fingerprintGuid: "{AAAAAAAA-BBBB-4CCC-8DDD-EEEEEEEEEEEE}",
    isActive: true,
    isReadOnly: true,
  };
  const other = {
    databaseFilename: "C:\\Projects\\Second.dwg",
    fingerprintGuid: "{BBBBBBBB-BBBB-4CCC-8DDD-EEEEEEEEEEEE}",
    isActive: false,
    isReadOnly: false,
  };
  const matching = instance({
    pluginBuild: { ...SERVER_BUILD, dirty: false },
    buildMatchesServer: true,
    openDrawings: [active, other],
    openDrawingsTruncated: false,
    authorized: true,
    tokenRequired: true,
    runtime: ".NET 8.0.21",
  });
  const differing = instance({
    instanceId: SECOND_INSTANCE,
    processId: 41002,
    port: 49152,
    pluginBuild: { commit: OTHER_COMMIT, dirty: false, builtAtUtc: "2026-11-01T08:00:00Z" },
    buildMatchesServer: false,
    openDrawings: null,
    openDrawingsTruncated: false,
    operationInProgress: true,
    queueDepth: 1,
    authorized: false,
    tokenRequired: false,
    runtime: ".NET 10.0.10",
  });
  const listInstances = async () => [matching, differing];
  const compactReply = await readStatus(listInstances);
  const fullReply = await readStatus(listInstances, "full");
  const compact = JSON.parse(compactReply.content[0].text);
  const full = JSON.parse(fullReply.content[0].text);

  assert.deepEqual(compact.warnings, full.warnings);
  assert.equal(compact.guide, full.guide);
  // dirty is named only when the server was built from uncommitted changes.
  assert.deepEqual(
    Object.keys(compact.server),
    SERVER_BUILD.dirty === true
      ? ["version", "commit", "dirty", "skillCount", "runByNameCount"]
      : ["version", "commit", "skillCount", "runByNameCount"]
  );
  assert.equal(compact.server.commit, SERVER_BUILD.commit);
  assert.ok(compactReply.content[0].text.length < fullReply.content[0].text.length * 0.75);

  const [first, second] = compact.instances;
  // A matching build needs no detail; the active drawing is not repeated.
  assert.deepEqual(first, {
    instanceId: FIRST_INSTANCE,
    buildMatchesServer: true,
    activeDrawingKnown: true,
    activeDrawing: { ...matching.activeDrawing, isReadOnly: true },
    otherOpenDrawings: [{ databaseFilename: other.databaseFilename, fingerprintGuid: other.fingerprintGuid }],
    operationInProgress: false,
    queueDepth: 0,
    features: matching.features,
  });
  for (const dropped of ["processId", "port", "startedAtUtc", "executionBackend", "openDrawings", "pluginBuild", "runtime"]) {
    assert.equal(Object.hasOwn(first, dropped), false, dropped);
  }
  // Anything unusual stays: another build, a refused token, a running operation.
  assert.deepEqual(second.pluginBuild, differing.pluginBuild);
  assert.equal(second.buildMatchesServer, false);
  assert.equal(second.runtime, ".NET 10.0.10", "a runtime other than the one the plugin is built for is named");
  assert.equal(second.authorized, false);
  assert.equal(second.tokenRequired, false);
  assert.equal(second.operationInProgress, true);
  assert.equal(second.queueDepth, 1);
  assert.equal(Object.hasOwn(second, "otherOpenDrawings"), false, "an older plugin that lists none gets no list");
});
