import assert from "node:assert/strict";
import net from "node:net";
import test from "node:test";
import { Client } from "@modelcontextprotocol/client";
import { StdioClientTransport } from "@modelcontextprotocol/client/stdio";
import { InMemoryTransport } from "@modelcontextprotocol/server";
import { McpServer } from "@modelcontextprotocol/server";

import {
  Civil3dMcpError,
  civil3dErrorFromPlugin,
  createStructuredToolErrorResult,
} from "../../build/errors/structuredError.js";
import { MCP_BENCHMARK_META_KEY } from "../../build/benchmark/liveTrace.js";
import { registerExecuteTool } from "../../build/tools/executeTool.js";
import { registerQueryTool } from "../../build/tools/queryTool.js";
import { ApplicationClientConnection } from "../../build/utils/SocketClient.js";

async function getUnusedLoopbackPort() {
  const server = net.createServer();
  await new Promise((resolve, reject) => {
    server.once("error", reject);
    server.listen(0, "127.0.0.1", resolve);
  });
  const address = server.address();
  assert.ok(address && typeof address === "object");
  await new Promise((resolve, reject) => server.close((error) => (error ? reject(error) : resolve())));
  return address.port;
}

test("plugin error codes survive the private JSON-RPC hop", async () => {
  const connection = new ApplicationClientConnection("127.0.0.1", 65535);
  connection.isConnected = true;
  connection.socket.write = () => true;

  try {
    const pending = connection.sendCommand("executeCode", {
      code: "return missingSymbol;",
      readOnly: true,
    });
    const [requestId] = connection.responseCallbacks.keys();
    assert.ok(requestId);

    connection.socket.emit(
      "data",
      Buffer.from(
        JSON.stringify({
          jsonrpc: "2.0",
          id: requestId,
          error: {
            code: "CIVIL3D.COMPILATION_ERROR",
            message: "C# compilation failed",
          },
        }) + "\n"
      )
    );

    const error = await pending.then(
      () => assert.fail("plugin error must reject"),
      (reason) => reason
    );
    assert.ok(error instanceof Civil3dMcpError);
    assert.equal(error.code, "CIVIL3D.COMPILATION_ERROR");
    assert.equal(error.category, "compilation");
    assert.equal(error.source, "plugin");
    assert.equal(error.outcome, "reported_error");
  } finally {
    connection.socket.destroy();
  }
});

test("structured tool errors preserve the legacy text response", () => {
  const error = civil3dErrorFromPlugin({
    code: "CIVIL3D.COMPILATION_ERROR",
    message: "C# compilation failed",
  });
  const result = createStructuredToolErrorResult(error, "Query failed: ");

  assert.equal(result.isError, true);
  assert.equal(result.content[0].text, "Query failed: C# compilation failed");
  assert.deepEqual(result.structuredContent, {
    schema_version: "civil3d-mcp-error/v1",
    ok: false,
    error: {
      code: "CIVIL3D.COMPILATION_ERROR",
      category: "compilation",
      message: "C# compilation failed",
      source: "plugin",
      outcome: "reported_error",
      retryable: false,
    },
  });
});

test("command timeout is explicit and never marked retryable", async () => {
  const connection = new ApplicationClientConnection("127.0.0.1", 65535);
  connection.isConnected = true;
  connection.socket.write = () => true;
  const originalSetTimeout = globalThis.setTimeout;
  globalThis.setTimeout = (callback, _delay, ...args) => {
    queueMicrotask(() => callback(...args));
    return 0;
  };

  try {
    const error = await connection.sendCommand("executeCode", { code: "return 1;" }).then(
      () => assert.fail("timeout must reject"),
      (reason) => reason
    );
    const result = createStructuredToolErrorResult(error, "Execution failed: ");

    assert.ok(error instanceof Civil3dMcpError);
    assert.equal(error.code, "CIVIL3D.COMMAND_TIMEOUT");
    assert.equal(result.structuredContent.error.outcome, "unknown");
    assert.equal(result.structuredContent.error.retryable, false);
  } finally {
    globalThis.setTimeout = originalSetTimeout;
    connection.socket.destroy();
  }
});

test("malformed plugin errors receive a stable fallback code", () => {
  const error = civil3dErrorFromPlugin({ code: 500, message: "plugin failed" });
  assert.equal(error.code, "CIVIL3D.PLUGIN_ERROR");
  assert.equal(error.category, "execution");
  assert.equal(error.source, "plugin");
  assert.equal(error.outcome, "reported_error");
});

test("drawing guard plugin errors have stable non-retryable classifications", () => {
  const cases = [
    ["CIVIL3D.DRAWING_GUARD_REQUIRED", "drawing"],
    ["CIVIL3D.DRAWING_GUARD_INVALID", "validation"],
    ["CIVIL3D.DRAWING_MISMATCH", "drawing"],
  ];

  for (const [code, category] of cases) {
    const error = civil3dErrorFromPlugin({ code, message: "guard rejected" });
    assert.equal(error.code, code);
    assert.equal(error.category, category);
    assert.equal(error.outcome, "not_started");
    assert.equal(error.toStructuredError().retryable, false);
  }
});

test("command-context start timeout is not confused with an uncertain running script", () => {
  const notStarted = createStructuredToolErrorResult(civil3dErrorFromPlugin({
    code: "CIVIL3D.COMMAND_CONTEXT_TIMEOUT",
    message: "The command context was not entered; the script did not run.",
  }));
  assert.equal(notStarted.isError, true);
  assert.equal(notStarted.structuredContent.error.category, "timeout");
  assert.equal(notStarted.structuredContent.error.outcome, "not_started");
  assert.equal(notStarted.structuredContent.error.retryable, false);

  const startedTimeout = civil3dErrorFromPlugin({
    code: "CIVIL3D.TIMEOUT",
    message: "Script execution timed out.",
  });
  // The plugin's script limit fires inside the transaction, before any
  // commit: the changes were rolled back, which is a definite outcome.
  assert.equal(startedTimeout.category, "timeout");
  assert.equal(startedTimeout.outcome, "reported_error");
  assert.equal(startedTimeout.toStructuredError().retryable, false);

  const readOnlyDrawing = civil3dErrorFromPlugin({
    code: "CIVIL3D.DRAWING_READ_ONLY",
    message: "The active drawing is open read-only.",
  });
  assert.equal(readOnlyDrawing.category, "drawing");
  assert.equal(readOnlyDrawing.outcome, "not_started");
});

test("known Civil 3D situations add a hint to the plugin message", () => {
  const busy = civil3dErrorFromPlugin({
    code: "CIVIL3D.COMMAND_CONTEXT_TIMEOUT",
    message: "Civil 3D command context was not entered within 15 seconds; the script did not run.",
  });
  assert.match(busy.message, /^Civil 3D command context was not entered/);
  assert.match(busy.message, /Hint: Civil 3D was busy/);
  assert.match(busy.message, /Esc or click into the drawing/);
  assert.match(busy.message, /security prompt about loading a file/);
  assert.match(busy.message, /until the user answers it/);
  assert.equal(busy.outcome, "not_started");

  // The plugin has named the window: the general list of causes would only hide it.
  const dialog = civil3dErrorFromPlugin({
    code: "CIVIL3D.COMMAND_CONTEXT_TIMEOUT",
    message: "The script did not run. Civil 3D shows the window \"Options\" (buttons: OK) and takes no command until it is closed: " +
      "it has to be answered in Civil 3D, then try again.",
  });
  assert.match(dialog.message, /Tell the user which window it is/);
  assert.match(dialog.message, /do not press its buttons yourself/);
  assert.doesNotMatch(dialog.message, /Civil 3D was busy/);
  assert.equal(dialog.outcome, "not_started");

  // A call behind an operation that a window holds: the next step is that operation, not a second try.
  const behind = civil3dErrorFromPlugin({
    code: "CIVIL3D.COMMAND_CONTEXT_TIMEOUT",
    message: "This call did not run. The operation before it (stage SavingDrawing, running for 96 s) is held: Civil 3D shows " +
      "the window \"Message\" (text: Error writing file.; buttons: OK) and takes no command until it is closed. " +
      "How that operation ends is not known yet; do not repeat it.",
  });
  assert.match(behind.message, /Queue nothing more/);
  assert.match(behind.message, /how the operation before this one ended/);
  assert.doesNotMatch(behind.message, /send the call again once/);
  assert.equal(behind.outcome, "not_started");

  const released = civil3dErrorFromPlugin({
    code: "CIVIL3D.COMMAND_CONTEXT_TIMEOUT",
    message: "The waiting request was released in Civil 3D with C3DMCPRESET before it started; the script did not run.",
  });
  assert.doesNotMatch(released.message, /Hint:/);

  const locked = civil3dErrorFromPlugin({
    code: "CIVIL3D.SAVE_FAILED",
    message: "Drawing changes were committed in memory, but saving the active drawing failed: eFileAccessErr",
  });
  assert.match(locked.message, /one possible cause of eFileAccessErr/);
  assert.doesNotMatch(locked.message, /means another program/);
  assert.match(locked.message, /do not close the drawing or repeat the change/i);
  assert.match(locked.message, /command history/);
  assert.match(locked.message, /AUDIT with fixing errors on/);
  assert.equal(locked.outcome, "reported_error");

  const readers = civil3dErrorFromPlugin({
    code: "CIVIL3D.TRANSACTION_FAILED",
    message: "Autodesk.AutoCAD.Runtime.Exception: eAtMaxReaders at script line 12",
  });
  assert.match(readers.message, /Hint: eAtMaxReaders/);
  assert.match(readers.message, /do not resend the write/);
  assert.match(readers.message, /loaded_addins/);

  const untried = civil3dErrorFromPlugin({
    code: "CIVIL3D.SAVE_FAILED",
    message: "Drawing changes were committed in memory, but saving the active drawing failed: it was not tried. " +
      "Civil 3D lets nobody read corridor 5A1 (handle) any more (eAtMaxReaders)",
  });
  assert.match(untried.message, /the file is as it was/);
  assert.doesNotMatch(untried.message, /arranging a save|command history/);

  const otherSave = civil3dErrorFromPlugin({
    code: "CIVIL3D.SAVE_FAILED",
    message: "Drawing changes were committed in memory, but saving the active drawing failed: eDiskFull",
  });
  assert.match(otherSave.message, /do not close the drawing or repeat the change/i);
  assert.doesNotMatch(otherSave.message, /contention|eFileAccessErr/);

  const readOpen = civil3dErrorFromPlugin({
    code: "CIVIL3D.TRANSACTION_FAILED",
    message: "Autodesk.AutoCAD.Runtime.Exception: eNotOpenForWrite at script line 4",
  });
  assert.match(readOpen.message, /Hint: eNotOpenForWrite/);
  assert.match(readOpen.message, /OpenMode\.ForWrite/);

  for (const message of [
    "Script threw Autodesk.Civil.PointNotOnEntityException at script line 12: The point is not on the entity.",
    "Script threw System.ArgumentException at script line 7: Value does not fall within the expected range.",
  ]) {
    const outside = civil3dErrorFromPlugin({ code: "CIVIL3D.TRANSACTION_FAILED", message });
    assert.match(outside.message, /Hint: with Alignment\.StationOffset/);
    assert.match(outside.message, /StartingStation and EndingStation/);
  }
  const otherArgument = civil3dErrorFromPlugin({
    code: "CIVIL3D.TRANSACTION_FAILED",
    message: "Script threw System.ArgumentException at script line 7: An item with the same key has already been added.",
  });
  assert.doesNotMatch(otherArgument.message, /Hint:/);

  for (const [text, expected] of [
    ["System.InvalidOperationException at script line 4: The count of TargetIds should be greater or equal to 2.", /TargetToOption or UseSameSideTarget.*TargetIds\.Count first/],
    ["System.InvalidOperationException at script line 3: For corridor extents boundary, use ExtentsBoundariesPoints() instead.", /GetExtentsBoundaries\(\)/],
    ["Autodesk.Civil.CivilException at script line 36: Retrieve attribute failed.", /own try\/catch or return the handle/],
    ["System.InvalidOperationException at script line 25: Cound not remove the first or the last PVI.", /edit_design_profile_pvis/],
  ]) {
    const known = civil3dErrorFromPlugin({ code: "CIVIL3D.TRANSACTION_FAILED", message: `Script threw ${text}` });
    assert.match(known.message, expected);
    assert.equal(known.outcome, "reported_error");
  }

  const subassemblyName = civil3dErrorFromPlugin({
    code: "CIVIL3D.COMPILATION_ERROR",
    message: "C# compilation failed:\n(85,66): error CS0118: 'Subassembly' is a namespace but is used like a type",
  });
  assert.match(subassemblyName.message, /Autodesk\.Civil\.DatabaseServices\.Subassembly/);

  const structured = createStructuredToolErrorResult(locked);
  assert.equal(structured.content[0].text, locked.message);
  assert.equal(structured.structuredContent.error.message, locked.message);
});

test("a command can opt into a longer timeout for a synchronous drawing save", async () => {
  const connection = new ApplicationClientConnection("127.0.0.1", 65535);
  connection.isConnected = true;
  connection.socket.write = () => true;
  const originalSetTimeout = globalThis.setTimeout;
  let observedDelay;
  globalThis.setTimeout = (callback, delay, ...args) => {
    observedDelay = delay;
    queueMicrotask(() => callback(...args));
    return 0;
  };

  try {
    const error = await connection
      .sendCommand("executeCode", { code: "return 1;" }, undefined, 600_000)
      .then(
        () => assert.fail("timeout must reject"),
        (reason) => reason
      );
    assert.equal(observedDelay, 600_000);
    assert.equal(error.code, "CIVIL3D.COMMAND_TIMEOUT");
    assert.match(error.message, /600000ms/);
  } finally {
    globalThis.setTimeout = originalSetTimeout;
    connection.socket.destroy();
  }
});

test("post-commit save errors distinguish missing paths from failed disk writes", () => {
  const missingPath = civil3dErrorFromPlugin({
    code: "CIVIL3D.SAVE_PATH_REQUIRED",
    message: "drawing has no file path",
  });
  assert.equal(missingPath.category, "drawing");
  assert.equal(missingPath.outcome, "not_started");

  const failedSave = civil3dErrorFromPlugin({
    code: "CIVIL3D.SAVE_FAILED",
    message: "changes committed in memory, save failed",
  });
  assert.equal(failedSave.category, "execution");
  assert.equal(failedSave.outcome, "reported_error");
  assert.equal(failedSave.toStructuredError().retryable, false);
});

test("idempotency plugin outcomes are stable and never retryable", () => {
  for (const code of [
    "CIVIL3D.IDEMPOTENCY_CONFLICT",
    "CIVIL3D.IDEMPOTENCY_IN_PROGRESS",
    "CIVIL3D.IDEMPOTENCY_COMPLETED",
    "CIVIL3D.IDEMPOTENCY_UNCERTAIN",
  ]) {
    const error = civil3dErrorFromPlugin({ code, message: "idempotency state" });
    assert.equal(error.category, "execution");
    assert.equal(error.outcome, "not_started");
    assert.equal(error.toStructuredError().retryable, false);
  }
});

test("a commit exception has an unknown outcome and must not be replayed", () => {
  const error = civil3dErrorFromPlugin({ code: "CIVIL3D.COMMIT_UNCERTAIN", message: "commit failed" });
  assert.equal(error.category, "execution");
  assert.equal(error.outcome, "unknown");
  assert.equal(error.toStructuredError().retryable, false);
});

test("result serialization failure reports post-script pre-commit execution failure", () => {
  const error = civil3dErrorFromPlugin({
    code: "CIVIL3D.RESULT_SERIALIZATION_FAILED",
    message: "Result type is not supported",
  });

  assert.equal(error.code, "CIVIL3D.RESULT_SERIALIZATION_FAILED");
  assert.equal(error.category, "execution");
  assert.equal(error.outcome, "reported_error");
  assert.equal(error.toStructuredError().retryable, false);
});

test("query and execute expose the same contract through MCP", async () => {
  const [clientTransport, serverTransport] = InMemoryTransport.createLinkedPair();
  const server = new McpServer({ name: "structured-error-test", version: "1.0.0" });
  registerQueryTool(server);
  registerExecuteTool(server);
  const client = new Client({ name: "structured-error-client", version: "1.0.0" });

  try {
    await server.connect(serverTransport);
    await client.connect(clientTransport);
    for (const name of ["civil3d_query", "civil3d_execute"]) {
      const result = await client.callTool({
        name,
        arguments: {
          code: "return 1;",
          ...(name === "civil3d_execute"
            ? {
                expectedDrawing: {
                  databaseFilename: "C:\\Tests\\Drawing.dwg",
                  fingerprintGuid: "11111111-2222-4333-8444-555555555555",
                },
              }
            : {}),
        },
        _meta: {
          [MCP_BENCHMARK_META_KEY]: {
            enabled: true,
            run_id: "INVALID_PRIVATE_MARKER",
          },
        },
      });

      assert.equal(result.isError, true);
      assert.equal(result.structuredContent.schema_version, "civil3d-mcp-error/v1");
      assert.equal(result.structuredContent.error.code, "CIVIL3D.INVALID_BENCHMARK_METADATA");
      assert.equal(result.structuredContent.error.outcome, "not_started");
      assert.equal(result.structuredContent.error.retryable, false);
      assert.equal(JSON.stringify(result).includes("INVALID_PRIVATE_MARKER"), false);
    }
  } finally {
    await client.close();
    await server.close();
  }
});

test("connection refusal is reported before command execution", async () => {
  const unusedPort = await getUnusedLoopbackPort();
  const transport = new StdioClientTransport({
    command: process.execPath,
    args: ["build/index.js"],
    cwd: process.cwd(),
    env: {
      ...process.env,
      CIVIL3D_HOST: "127.0.0.1",
      CIVIL3D_PORT: String(unusedPort),
      CIVIL3D_CONNECT_TIMEOUT: "250",
      LOG_LEVEL: "error",
    },
  });
  const client = new Client({ name: "connection-error-client", version: "1.0.0" });

  try {
    await client.connect(transport);
    const result = await client.callTool({
      name: "civil3d_query",
      arguments: { code: "return 1;" },
    });

    assert.equal(result.isError, true);
    assert.equal(result.structuredContent.error.code, "CIVIL3D.CONNECTION_FAILED");
    assert.equal(result.structuredContent.error.category, "connection");
    assert.equal(result.structuredContent.error.outcome, "not_started");
    assert.equal(result.structuredContent.error.retryable, false);
  } finally {
    await client.close();
  }
});
