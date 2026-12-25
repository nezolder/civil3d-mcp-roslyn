import assert from "node:assert/strict";
import { mkdtemp, rm, writeFile } from "node:fs/promises";
import * as net from "node:net";
import * as os from "node:os";
import * as path from "node:path";
import test from "node:test";

import { Civil3dMcpError } from "../../build/errors/structuredError.js";
import { SERVER_BUILD } from "../../build/buildInfo.js";
import { listInstances, withApplicationConnection } from "../../build/utils/ConnectionManager.js";

const FIRST_INSTANCE = "11111111111141118111111111111111";
const SECOND_INSTANCE = "22222222222242228222222222222222";
const FIRST_DRAWING = {
  databaseFilename: String.raw`C:\Projects\First.dwg`,
  fingerprintGuid: "{AAAAAAAA-BBBB-4CCC-8DDD-EEEEEEEEEEEE}",
};
const SECOND_DRAWING = {
  databaseFilename: String.raw`C:\Projects\Second.dwg`,
  fingerprintGuid: "{BBBBBBBB-CCCC-4DDD-8EEE-FFFFFFFFFFFF}",
};
const OTHER_COMMIT = "0123456789abcdef0123456789abcdef01234567";
const ENVIRONMENT_NAMES = [
  "CIVIL3D_HOST",
  "CIVIL3D_PORT",
  "CIVIL3D_CONNECT_TIMEOUT",
  "CIVIL3D_DISCOVERY_TIMEOUT",
  "CIVIL3D_MCP_ENDPOINT_DIR",
  "CIVIL3D_MCP_DEFAULT_PORT_FALLBACK",
];

const identityCommands = (plugin) =>
  plugin.methods.filter((method) => method === "getActiveDrawingIdentity").length;
const scriptCalls = (plugin) => plugin.methods.filter((method) => method === "executeCode").length;
const query = (client) => client.sendCommand("executeCode", { code: "return 1;", readOnly: true });

test("instances that report their active drawing are chosen without running a command in any of them", async () => {
  await withInstances(
    [
      { instanceId: FIRST_INSTANCE, processId: 41001, drawing: FIRST_DRAWING, reportsDrawing: true },
      { instanceId: SECOND_INSTANCE, processId: 41002, drawing: SECOND_DRAWING, reportsDrawing: true },
    ],
    async ([first, second]) => {
      const routed = await withApplicationConnection(query, {
        expectedDrawing: {
          databaseFilename: String.raw`c:\projects\archive\..\SECOND.dwg`,
          fingerprintGuid: "bbbbbbbb-cccc-4ddd-8eee-ffffffffffff",
        },
      });
      assert.deepEqual(routed, { servedBy: SECOND_INSTANCE });
      assert.equal(scriptCalls(first), 0, "the other instance must not receive the script");

      const ambiguous = await captureError(withApplicationConnection(query));
      assert.equal(ambiguous.code, "CIVIL3D.INSTANCE_SELECTION_REQUIRED");
      assert.match(ambiguous.message, /First\.dwg/);
      assert.match(ambiguous.message, /Second\.dwg/);

      const mismatch = await captureError(
        withApplicationConnection(query, {
          expectedDrawing: { ...FIRST_DRAWING, databaseFilename: String.raw`C:\Projects\Missing.dwg` },
        })
      );
      assert.equal(mismatch.code, "CIVIL3D.DRAWING_MISMATCH");
      assert.equal(mismatch.outcome, "not_started");

      assert.equal(identityCommands(first) + identityCommands(second), 0,
        "choosing between instances must not enter a command in any instance");
      assert.equal(scriptCalls(first) + scriptCalls(second), 1);
    }
  );
});

test("only an instance that cannot say which drawing is active is still asked with a command", async () => {
  await withInstances(
    [
      { instanceId: FIRST_INSTANCE, processId: 41001, drawing: FIRST_DRAWING, reportsDrawing: true },
      // An older plugin: its health reply has no drawing fields at all.
      { instanceId: SECOND_INSTANCE, processId: 41002, drawing: SECOND_DRAWING, reportsDrawing: false },
    ],
    async ([current, older]) => {
      const routed = await withApplicationConnection(query, { expectedDrawing: SECOND_DRAWING });
      assert.deepEqual(routed, { servedBy: SECOND_INSTANCE });
      assert.equal(identityCommands(current), 0);
      assert.equal(identityCommands(older), 1);
    }
  );

  await withInstances(
    [
      { instanceId: FIRST_INSTANCE, processId: 41001, drawing: FIRST_DRAWING, reportsDrawing: true },
      // A current plugin that has not been idle since it started.
      { instanceId: SECOND_INSTANCE, processId: 41002, drawing: SECOND_DRAWING, reportsDrawing: true, drawingKnown: false },
    ],
    async ([known, notYetKnown]) => {
      const routed = await withApplicationConnection(query, { expectedDrawing: SECOND_DRAWING });
      assert.deepEqual(routed, { servedBy: SECOND_INSTANCE });
      assert.equal(identityCommands(known), 0);
      assert.equal(identityCommands(notYetKnown), 1);
    }
  );
});

test("an instance without an open drawing is listed as such and never matches", async () => {
  await withInstances(
    [
      { instanceId: FIRST_INSTANCE, processId: 41001, drawing: FIRST_DRAWING, reportsDrawing: true },
      { instanceId: SECOND_INSTANCE, processId: 41002, drawing: null, reportsDrawing: true },
    ],
    async ([withDrawing, empty]) => {
      const ambiguous = await captureError(withApplicationConnection(query));
      assert.equal(ambiguous.code, "CIVIL3D.INSTANCE_SELECTION_REQUIRED");
      assert.match(ambiguous.message, /no drawing open/);
      assert.match(ambiguous.message, /First\.dwg/);

      const routed = await withApplicationConnection(query, { expectedDrawing: FIRST_DRAWING });
      assert.deepEqual(routed, { servedBy: FIRST_INSTANCE });
      assert.equal(identityCommands(withDrawing) + identityCommands(empty), 0);
    }
  );
});

test("a call that needs a newer plugin is refused before anything is sent", async () => {
  await withInstances(
    [{ instanceId: FIRST_INSTANCE, processId: 41001, drawing: FIRST_DRAWING, reportsDrawing: false }],
    async ([older]) => {
      const refused = await captureError(
        withApplicationConnection(query, { requiredFeatures: ["writeSafety"] })
      );
      assert.ok(refused instanceof Civil3dMcpError);
      assert.equal(refused.code, "CIVIL3D.PLUGIN_UPDATE_REQUIRED");
      assert.equal(refused.outcome, "not_started");
      assert.match(refused.message, /writeSafety/);
      assert.equal(scriptCalls(older), 0);

      // Without the requirement the same plugin serves the call as before.
      assert.deepEqual(await withApplicationConnection(query), { servedBy: FIRST_INSTANCE });

      // A pinned port is used without a probe, so the plugin is asked first.
      process.env.CIVIL3D_PORT = String(older.port);
      const pinned = await captureError(
        withApplicationConnection(query, { requiredFeatures: ["writeSafety"] })
      );
      assert.equal(pinned.code, "CIVIL3D.PLUGIN_UPDATE_REQUIRED");
      assert.equal(scriptCalls(older), 1);
    }
  );

  await withInstances(
    [{ instanceId: FIRST_INSTANCE, processId: 41001, drawing: FIRST_DRAWING, reportsDrawing: true }],
    async ([current]) => {
      const served = await withApplicationConnection(query, { requiredFeatures: ["writeSafety"] });
      assert.deepEqual(served, { servedBy: FIRST_INSTANCE });

      process.env.CIVIL3D_PORT = String(current.port);
      const pinned = await withApplicationConnection(query, { requiredFeatures: ["writeSafety"] });
      assert.deepEqual(pinned, { servedBy: FIRST_INSTANCE });
    }
  );
});

test("status passes only active fixed progress markers without entering the Civil queue", async () => {
  const active = {
    currentOperation: "executeCode", operationStage: "SettlingSave",
    operationElapsedMs: 1329.6, stageElapsedMs: 0.02,
    completionDiagnostics: { callbackEnteredElapsedMs: 0.2 }, operationInProgress: true,
  };
  await withInstances([
    { instanceId: FIRST_INSTANCE, processId: 41001, health: active },
    { instanceId: SECOND_INSTANCE, processId: 41002, health: { ...active, operationInProgress: false } },
  ], async (plugins) => {
    const instances = await listInstances();
    const busy = instances.find((item) => item.instanceId === FIRST_INSTANCE);
    const idle = instances.find((item) => item.instanceId === SECOND_INSTANCE);
    assert.equal(busy.currentOperation, "executeCode");
    assert.equal(busy.operationStage, "SettlingSave");
    assert.equal(busy.operationElapsedMs, 1330);
    assert.equal(busy.stageElapsedMs, 0);
    assert.equal(busy.completionDiagnostics, undefined);
    assert.equal(idle.operationElapsedMs, undefined);
    assert.equal(idle.operationStage, undefined);
    for (const plugin of plugins) assert.deepEqual(plugin.methods, ["getCivil3DHealth"]);
  });
  await withInstances([
    { instanceId: FIRST_INSTANCE, processId: 41001, health: { ...active, authorized: false } },
    { instanceId: SECOND_INSTANCE, processId: 41002, health: {
      ...active, operationStage: "other data", currentOperation: "other", operationElapsedMs: -1, stageElapsedMs: "15",
    } },
  ], async () => {
    for (const item of await listInstances()) {
      for (const field of ["operationElapsedMs", "stageElapsedMs", "operationStage", "currentOperation"]) {
        assert.equal(Object.hasOwn(item, field), false);
      }
    }
  });
});

test("keyed status goes only to the original live instance and never invokes a drawing command", async () => {
  const lookup = { instanceId: SECOND_INSTANCE, idempotencyKey: "write:sample" };
  const writeStatus = {
    state: "committed", writeId: FIRST_INSTANCE, drawing: SECOND_DRAWING,
    committed: true, saveRequested: true, saved: false, dbmodAfter: 1, settledClean: null, hadError: true,
    finishedAtUtc: "2026-12-11T12:23:34.1123456+00:00",
  };
  const health = { authorized: true, features: ["writeStatus"], writeStatus: { ...writeStatus, unexpected: "ignored" } };
  await withInstances([
    { instanceId: FIRST_INSTANCE, processId: 41001, health },
    { instanceId: SECOND_INSTANCE, processId: 41002, health },
  ], async ([first, second]) => {
    assert.ok((await listInstances()).every((item) => item.writeStatus === undefined));
    const [instance, ...extra] = await listInstances(lookup);
    assert.equal(extra.length, 0);
    assert.equal(instance.instanceId, SECOND_INSTANCE);
    assert.deepEqual(instance.writeStatus, writeStatus);
    assert.deepEqual(second.lookups, [lookup]);
    process.env.CIVIL3D_PORT = String(first.port);
    await assert.rejects(listInstances(lookup), /instance/i);
    assert.deepEqual(first.lookups, []);
    assert.deepEqual(second.lookups, [lookup]);
    assert.ok([...first.methods, ...second.methods].every((method) => method === "getCivil3DHealth"));
  });
  for (const legacy of [{}, { ...health, authorized: false }, { ...health, features: [] }]) {
    await withInstances([{ instanceId: SECOND_INSTANCE, processId: 41002, health: legacy }], async ([plugin]) => {
      const [instance] = await listInstances(lookup);
      assert.deepEqual(instance.writeStatus, { state: "unavailable" });
      assert.deepEqual(plugin.lookups, []);
    });
  }
});

test("the instance list shows each plugin build and whether it matches the server", async () => {
  await withInstances(
    [
      {
        instanceId: FIRST_INSTANCE,
        processId: 41001,
        drawing: FIRST_DRAWING,
        reportsDrawing: true,
        build: { commit: OTHER_COMMIT, dirty: false, builtAtUtc: "2026-11-11T08:00:00Z" },
      },
      {
        instanceId: SECOND_INSTANCE,
        processId: 41002,
        drawing: SECOND_DRAWING,
        reportsDrawing: true,
        build: { ...SERVER_BUILD },
      },
    ],
    async ([first, second]) => {
      const instances = await listInstances();
      assert.deepEqual(instances.map((instance) => instance.instanceId), [FIRST_INSTANCE, SECOND_INSTANCE]);
      const [other, same] = instances;
      assert.equal(other.pluginBuild.commit, OTHER_COMMIT);
      assert.equal(other.processId, 41001);
      assert.equal(other.port, first.port);
      // The first stand-in answers like a plugin from before the modified mark
      // and the active command were reported; the second one reports them.
      assert.deepEqual(other.activeDrawing, {
        ...FIRST_DRAWING,
        observedAtUtc: "2026-11-11T09:00:00Z",
        dbmod: null,
        activeCommand: null,
      });
      assert.equal(other.blockingWindow, null, "an older plugin does not look at the windows");
      assert.equal(other.notResponding, false);
      assert.equal(other.lastWrite, null);
      assert.equal(same.activeDrawing.dbmod, 1);
      assert.equal(same.activeDrawing.activeCommand, "PLINE");
      // Every open drawing, active one marked; malformed entries are left out.
      assert.deepEqual(same.openDrawings, [
        { ...SECOND_DRAWING, isActive: true, isReadOnly: false },
        {
          databaseFilename: "C:\\Projects\\Plans\\Reference.dwg",
          fingerprintGuid: "{99999999-2222-4333-8444-555555555555}",
          isActive: false,
          isReadOnly: true,
        },
      ]);
      assert.equal(same.openDrawingsTruncated, false);
      assert.equal(other.openDrawings, null, "a plugin that does not list open drawings says nothing about them");
      assert.equal(other.activeDrawingKnown, true);
      assert.deepEqual(other.features, ["activeDrawing", "writeSafety"]);
      // The test may run from a build without git; then nothing can be compared.
      const serverKnowsItsCommit = SERVER_BUILD.commit !== "unknown";
      assert.equal(other.buildMatchesServer, serverKnowsItsCommit ? false : null);
      assert.equal(same.buildMatchesServer, serverKnowsItsCommit ? true : null);
      assert.equal(identityCommands(first) + identityCommands(second), 0);
      assert.equal(scriptCalls(first) + scriptCalls(second), 0);
    }
  );

  await withInstances(
    [{ instanceId: FIRST_INSTANCE, processId: 41001, drawing: FIRST_DRAWING, reportsDrawing: false }],
    async () => {
      const [older] = await listInstances();
      assert.equal(older.pluginBuild, null);
      assert.equal(older.buildMatchesServer, null);
      assert.equal(older.activeDrawingKnown, false);
      assert.equal(older.activeDrawing, null);
      assert.deepEqual(older.features, []);
      assert.equal(older.openDrawings, null);
    }
  );

  await withInstances([], async () => {
    assert.deepEqual(await listInstances(), []);
  });
});

const DIALOG = {
  title: "Security - Unsigned Executable File",
  text: "Load once?\r\n  Publisher unknown",
  buttons: ["Load Once", "Do Not Load", 7, " "],
  certain: true,
};

test("the instance list passes on the blocking window and the last write, checked and cut to size", async () => {
  const writeId = "abcdef0123456789abcdef0123456789";
  const instance = { instanceId: FIRST_INSTANCE, processId: 41001, drawing: FIRST_DRAWING, reportsDrawing: true };
  await withInstances(
    [{
      ...instance,
      health: {
        activeDrawing: { ...FIRST_DRAWING, activeCommand: "PLINE" },
        blockingWindow: DIALOG,
        notResponding: true,
        lastWrite: { writeId, description: "Add\n lines", finishedAtUtc: "2026-12-24T00:00:00Z", undoable: false, reason: "the command LINE ran" },
        operationInProgress: true,
        currentOperation: "undoWrite",
        operationStage: "UndoingWrite",
      },
    }],
    async () => {
      const [listed] = await listInstances();
      assert.deepEqual(listed.blockingWindow, {
        title: DIALOG.title, text: "Load once? Publisher unknown", buttons: ["Load Once", "Do Not Load"], certain: true,
      });
      assert.equal(listed.notResponding, true);
      assert.equal(listed.activeDrawing.activeCommand, "PLINE");
      assert.deepEqual(listed.lastWrite, {
        writeId, description: "Add lines", finishedAtUtc: "2026-12-24T00:00:00Z", undoable: false, reason: "the command LINE ran",
      });
      assert.equal(listed.currentOperation, "undoWrite");
      assert.equal(listed.operationStage, "UndoingWrite");
    }
  );
  await withInstances(
    [{ ...instance, health: { blockingWindow: "none", lastWrite: { writeId: "../x", undoable: true }, notResponding: "yes" } }],
    async () => {
      const [listed] = await listInstances();
      assert.equal(listed.blockingWindow, null);
      assert.equal(listed.lastWrite, null);
      assert.equal(listed.notResponding, false);
    }
  );
  // The plugin found no title, but Civil 3D's main window is locked: that must not get lost.
  await withInstances(
    [{ ...instance, health: { blockingWindow: { title: null, text: null, buttons: [], certain: true } } }],
    async () => {
      const [listed] = await listInstances();
      assert.deepEqual(listed.blockingWindow, { title: "", text: null, buttons: [], certain: true });
    }
  );
});

test("a call that gets no answer in time says which window Civil 3D shows, and its outcome stays unknown", async () => {
  const instance = {
    instanceId: FIRST_INSTANCE, processId: 41001, drawing: FIRST_DRAWING, reportsDrawing: true, silentScripts: true,
  };
  const wait = (client) => client.sendCommand("executeCode", { code: "return 1;" }, undefined, 60);
  for (const [health, expected] of [
    [{ blockingWindow: { title: null, text: null, buttons: [], certain: true } }, /is stopped by a window without a title\. Tell the user/],
    [{ blockingWindow: DIALOG }, /is stopped by "Security - Unsigned Executable File" \(text: .*; buttons: Load Once, Do Not Load\)\. Tell the user/],
    [{ notResponding: true }, /has not reacted for some seconds/],
    [{}, /^Command timed out after 60ms: executeCode$/],
  ]) {
    await withInstances([{ ...instance, health }], async ([plugin]) => {
      const error = await captureError(withApplicationConnection(wait));
      assert.equal(error.code, "CIVIL3D.COMMAND_TIMEOUT");
      assert.equal(error.outcome, "unknown");
      assert.match(error.message, expected);
      assert.equal(scriptCalls(plugin), 1, "the call itself is never repeated");
    });
  }
});

test("a save that a window holds ends the wait early, and only that", async () => {
  const instance = {
    instanceId: FIRST_INSTANCE, processId: 41001, drawing: FIRST_DRAWING, reportsDrawing: true, silentScripts: true,
  };
  const window = { title: "Message", text: "Error writing file.", buttons: ["OK"], certain: true };
  const saving = { operationInProgress: true, currentOperation: "executeCode", operationStage: "SavingDrawing" };
  const wait = (limit) => (client) => client.sendCommand("executeCode", { code: "return 1;" }, undefined, limit);

  await withInstances([{ ...instance, health: { ...saving, blockingWindow: window } }], async ([plugin]) => {
    const error = await captureError(withApplicationConnection(wait(20_000), { saveWatchIntervalMs: 15 }));
    assert.equal(error.code, "CIVIL3D.COMMAND_TIMEOUT");
    assert.equal(error.outcome, "unknown");
    assert.match(error.message, /^Stopped waiting after \d+ s: Civil 3D is stopped by "Message" \(text: Error writing file\.; buttons: OK\) in the middle of the save\. The change is then committed/);
    assert.equal(error.message.match(/is stopped by/g).length, 1, "the window is named once");
    assert.equal(scriptCalls(plugin), 1);
  });

  // With another call waiting the held save can be that of another write; nothing is said about this one's commit.
  await withInstances([{ ...instance, health: { ...saving, blockingWindow: window, queueDepth: 1 } }], async () => {
    const error = await captureError(withApplicationConnection(wait(20_000), { saveWatchIntervalMs: 15 }));
    assert.equal(error.outcome, "unknown");
    assert.match(error.message, /this can be the save of another write, and this one may not have run at all/);
    assert.doesNotMatch(error.message, /committed/);
  });

  // A running script, a window that need not be the cause, or no window: the call waits as before.
  for (const health of [
    { ...saving, operationStage: "RunningScript", blockingWindow: window },
    { ...saving, blockingWindow: { ...window, certain: false } },
    saving,
  ]) {
    await withInstances([{ ...instance, health }], async () => {
      const error = await captureError(withApplicationConnection(wait(250), { saveWatchIntervalMs: 15 }));
      assert.match(error.message, /^Command timed out after 250ms: executeCode/);
    });
  }
});

test("with the default-port fallback switched off, nothing outside the endpoint records is contacted", async () => {
  // Stands in for a Civil 3D that listens on the default port without a record.
  const connections = [];
  const bystander = net.createServer((socket) => {
    connections.push(socket);
    socket.destroy();
  });
  const listening = await new Promise((resolve) => {
    bystander.once("error", () => resolve(false));
    bystander.listen(8080, "127.0.0.1", () => resolve(true));
  });

  try {
    await withInstances([], async () => {
      assert.deepEqual(await listInstances(), []);
      const error = await captureError(withApplicationConnection(query));
      assert.ok(error instanceof Civil3dMcpError);
      assert.equal(error.code, "CIVIL3D.CONNECTION_FAILED");
      assert.equal(error.outcome, "not_started");
      assert.match(error.message, /CIVIL3D_MCP_DEFAULT_PORT_FALLBACK/);
    });

    await withInstances(
      [{ instanceId: FIRST_INSTANCE, processId: 41001, drawing: FIRST_DRAWING, reportsDrawing: true }],
      async ([only]) => {
        assert.deepEqual(await withApplicationConnection(query), { servedBy: FIRST_INSTANCE });
        assert.equal(scriptCalls(only), 1);
        assert.deepEqual((await listInstances()).map((instance) => instance.instanceId), [FIRST_INSTANCE]);
      }
    );

    await withInstances([], async () => {
      process.env.CIVIL3D_MCP_DEFAULT_PORT_FALLBACK = "yes";
      const invalid = await captureError(withApplicationConnection(query));
      assert.equal(invalid.code, "CIVIL3D.INVALID_INPUT");
      assert.match(invalid.message, /CIVIL3D_MCP_DEFAULT_PORT_FALLBACK must be 0 or 1/);
    });

    // When the port was taken by something else, the checks above still hold;
    // only this last one needs the stand-in.
    if (listening) assert.equal(connections.length, 0, "the default port must not be contacted");
  } finally {
    if (listening) await new Promise((resolve) => bystander.close(resolve));
  }
});

async function withInstances(definitions, run) {
  const endpointDirectory = await mkdtemp(path.join(os.tmpdir(), "civil3d-mcp-health-routing-"));
  const saved = Object.fromEntries(ENVIRONMENT_NAMES.map((name) => [name, process.env[name]]));
  const plugins = [];
  try {
    for (const definition of definitions) plugins.push(await startMockPlugin(definition));
    process.env.CIVIL3D_HOST = "127.0.0.1";
    delete process.env.CIVIL3D_PORT;
    process.env.CIVIL3D_CONNECT_TIMEOUT = "1000";
    process.env.CIVIL3D_DISCOVERY_TIMEOUT = "1000";
    process.env.CIVIL3D_MCP_ENDPOINT_DIR = endpointDirectory;
    // A Civil 3D that happens to run on this machine must never be reached.
    process.env.CIVIL3D_MCP_DEFAULT_PORT_FALLBACK = "0";
    for (const plugin of plugins) {
      await writeFile(
        path.join(endpointDirectory, `${plugin.processId}-${plugin.instanceId}.json`),
        JSON.stringify({
          schemaVersion: 1,
          instanceId: plugin.instanceId,
          processId: plugin.processId,
          port: plugin.port,
          startedAtUtc: "2026-08-26T00:00:00Z",
          processName: "acad",
        }),
        "utf8"
      );
    }
    await run(plugins);
  } finally {
    for (const plugin of plugins) await plugin.close();
    for (const [name, value] of Object.entries(saved)) {
      if (value === undefined) delete process.env[name];
      else process.env[name] = value;
    }
    await rm(endpointDirectory, { recursive: true, force: true });
  }
}

/**
 * reportsDrawing=false models a plugin from before the health reply carried
 * the active drawing, the build and the feature list.
 */
async function startMockPlugin({ instanceId, processId, drawing, reportsDrawing, drawingKnown = true, build, health, silentScripts = false }) {
  const methods = [];
  const lookups = [];
  let port = 0;
  const server = net.createServer((socket) => {
    const chunks = [];
    socket.on("data", (chunk) => {
      chunks.push(chunk);
      const frame = Buffer.concat(chunks);
      const delimiter = frame.indexOf(0x0a);
      if (delimiter < 0) return;

      const request = JSON.parse(frame.subarray(0, delimiter).toString("utf8"));
      methods.push(request.method);
      if (request.params?.idempotencyKey !== undefined) lookups.push(request.params);
      let result;
      if (request.method === "getCivil3DHealth") {
        result = {
          connected: true,
          listenerRunning: true,
          operationInProgress: false,
          currentOperation: null,
          queueDepth: 0,
          instanceId,
          processId,
          port,
          startedAtUtc: "2026-08-26T00:00:00Z",
          mode: "code_execution",
          roslyn: true,
          executionBackend: "modal",
          ...(reportsDrawing
            ? {
                activeDrawingKnown: drawingKnown,
                activeDrawing:
                  drawingKnown && drawing
                    ? {
                        ...drawing,
                        observedAtUtc: "2026-11-11T09:00:00Z",
                        ...(instanceId === SECOND_INSTANCE ? { dbmod: 1, activeCommand: "PLINE" } : {}),
                      }
                    : null,
                ...(instanceId === SECOND_INSTANCE && drawing
                  ? {
                      openDrawings: [
                        { ...drawing, isActive: true, isReadOnly: false },
                        {
                          databaseFilename: "C:\\Projects\\Plans\\Reference.dwg",
                          fingerprintGuid: "{99999999-2222-4333-8444-555555555555}",
                          isActive: false,
                          isReadOnly: true,
                        },
                        { fingerprintGuid: "{no-name}", isActive: false },
                        "not a drawing",
                      ],
                      openDrawingsTruncated: false,
                    }
                  : {}),
                build: build ?? { commit: "unknown", dirty: null, builtAtUtc: null },
                features: ["activeDrawing", "writeSafety"],
              }
            : {}),
          ...health,
        };
      } else if (request.method === "getActiveDrawingIdentity") {
        result = { instanceId, ...(drawing ?? { databaseFilename: "", fingerprintGuid: "" }) };
      } else if (silentScripts) {
        return;
      } else {
        result = { servedBy: instanceId };
      }
      socket.end(`${JSON.stringify({ jsonrpc: "2.0", id: request.id, result })}\n`);
    });
  });

  await new Promise((resolve, reject) => {
    server.once("error", reject);
    server.listen(0, "127.0.0.1", resolve);
  });
  port = server.address().port;

  return {
    instanceId,
    processId,
    port,
    methods,
    lookups,
    close: () => new Promise((resolve, reject) =>
      server.close((error) => error ? reject(error) : resolve())
    ),
  };
}

async function captureError(promise) {
  try {
    await promise;
    assert.fail("operation must fail");
  } catch (error) {
    return error;
  }
}
