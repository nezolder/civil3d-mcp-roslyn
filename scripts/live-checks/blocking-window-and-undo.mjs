#!/usr/bin/env node
// Live check of two abilities, through this checkout's built server, in a throwaway drawing that
// the live smoke test made (it needs the smoke test's design profile):
//   - an undo of the plugin's own last write (civil3d_execute undoWriteId), and
//   - naming the window or the command that keeps Civil 3D from taking a call.
//
//   npm run build
//   node scripts/live-checks/blocking-window-and-undo.mjs --port <port> --drawing <mcp_smoke*.dwg>
//        [--out <folder>] [--only undo|windows] [--action-wait <minutes, default 15>]
//   node scripts/live-checks/blocking-window-and-undo.mjs --bodies <folder>   (only writes the C# bodies, for a compile check)
//
// T1-T2 target. U1-U9 undo: added, saved, modified and erased objects, several writes, refusals
// after other work, Civil objects. They need nobody at the computer and leave the drawing as it was.
// W1-W4 windows: each opens a dialog (or a waiting command) on purpose, checks that the refused
// call and status name it, prints a line that starts with ACTION and waits until somebody has
// closed it in Civil 3D. The check presses nothing itself.
// A call with an unknown outcome stops the run; nothing is sent again.
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { Client } from "@modelcontextprotocol/client";
import { StdioClientTransport } from "@modelcontextprotocol/client/stdio";
import { NAMES, isFixturePath, readToolResult, samePath } from "../live-smoke/lib.mjs";

const repositoryRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..", "..");
const STAMP = new Date().toISOString().replace(/[-:T]/g, "").slice(0, 14);
const TEST_ALIGNMENT = `MCP_Undo_${STAMP}`;
const ALERT = "MCP live check: this message was opened on purpose.";
const pause = (ms) => new Promise((resolve) => setTimeout(resolve, ms));
const text = (value) => JSON.stringify(value);

const objectId = (handle) => `Database.GetObjectId(false, new Handle(System.Convert.ToInt64(${text(handle)}, 16)), 0)`;
const modelSpace = (mode) => `var blocks = (BlockTable)Transaction.GetObject(Database.BlockTableId, OpenMode.ForRead);
var model = (BlockTableRecord)Transaction.GetObject(blocks[BlockTableRecord.ModelSpace], OpenMode.${mode});
`;
const designProfile = (mode) => `var found = CivilDoc.GetAlignmentIds().Cast<ObjectId>()
  .Select(id => (Alignment)Transaction.GetObject(id, OpenMode.ForRead))
  .SelectMany(alignment => alignment.GetProfileIds().Cast<ObjectId>())
  .Select(id => (Profile)Transaction.GetObject(id, OpenMode.ForRead))
  .First(item => item.Name == ${text(NAMES.designProfile)});
var profile = (Profile)Transaction.GetObject(found.ObjectId, OpenMode.${mode});
`;

/** Name: [how it is sent, the body]. */
const BODIES = {
  identity: ["query", () => "return new { databaseFilename = Database.Filename, fingerprintGuid = Database.FingerprintGuid };"],
  dbmod: ["query", () => 'return System.Convert.ToInt32(Application.GetSystemVariable("DBMOD"));'],
  settle: ["write", () => "return new { settle = true };"],
  // Every plain line, and how many objects the model space holds.
  state: ["query", () => `${modelSpace("ForRead")}var ids = model.Cast<ObjectId>().ToArray();
var lines = ids.Select(id => Transaction.GetObject(id, OpenMode.ForRead)).OfType<Line>()
  .Select(line => new { handle = line.Handle.ToString(), color = line.ColorIndex, x = line.StartPoint.X, length = line.Length }).ToArray();
return new { count = ids.Length, lines, alignments = CivilDoc.GetAlignmentIds().Count };`],
  savedLines: ["query", () => `${modelSpace("ForRead")}return model.Cast<ObjectId>().Select(id => Transaction.GetObject(id, OpenMode.ForRead)).OfType<Line>()
  .Select(line => line.Handle.ToString()).ToArray();`],
  addLines: ["write", (count = 3) => `${modelSpace("ForWrite")}var handles = new List<string>();
for (var i = 0; i < ${count}; i++)
{
  var line = new Line(new Point3d(900 + 10 * i, 1700, 0), new Point3d(900 + 10 * i, 1720, 0));
  model.AppendEntity(line);
  Transaction.AddNewlyCreatedDBObject(line, true);
  handles.Add(line.Handle.ToString());
}
return handles;`],
  recolor: ["write", (handle = "1F") => `var line = (Line)Transaction.GetObject(${objectId(handle)}, OpenMode.ForWrite);
line.ColorIndex = 3;
return line.ColorIndex;`],
  erase: ["write", (handles = ["1F"]) => `foreach (var handle in new[] { ${handles.map(text).join(", ")} })
{
  var id = Database.GetObjectId(false, new Handle(System.Convert.ToInt64(handle, 16)), 0);
  Transaction.GetObject(id, OpenMode.ForWrite).Erase();
}
return true;`],
  addBlock: ["write", (name = "MCP_Undo_A") => `var blocks = (BlockTable)Transaction.GetObject(Database.BlockTableId, OpenMode.ForWrite);
var block = new BlockTableRecord { Name = ${text(name)} };
blocks.Add(block);
Transaction.AddNewlyCreatedDBObject(block, true);
return block.Handle.ToString();`],
  renameBlock: ["write", (handle = "1F", name = "MCP_Undo_B") => `var block = (BlockTableRecord)Transaction.GetObject(${objectId(handle)}, OpenMode.ForWrite);
block.Name = ${text(name)};
return block.Name;`],
  blockName: ["query", (handle = "1F") => `return ((BlockTableRecord)Transaction.GetObject(${objectId(handle)}, OpenMode.ForRead)).Name;`],
  lineScale: ["query", () => "return Database.Ltscale;"],
  setLineScale: ["write", (value = 1.5) => `Database.Ltscale = ${value};
return Database.Ltscale;`],
  heights: ["query", () => `${designProfile("ForRead")}return profile.PVIs.Cast<ProfilePVI>().Select(point => new { point.Station, point.Elevation }).ToArray();`],
  raise: ["write", (by = 0.25) => `${designProfile("ForWrite")}var point = profile.PVIs[0];
point.Elevation += ${by};
return point.Elevation;`],
  alignmentStyles: ["query", () => `string Name(ObjectId id) => ((Autodesk.Civil.DatabaseServices.Styles.StyleBase)Transaction.GetObject(id, OpenMode.ForRead)).Name;
return new { style = Name(CivilDoc.Styles.AlignmentStyles[0]), labelSet = Name(CivilDoc.Styles.LabelSetStyles.AlignmentLabelSetStyles[0]) };`],
  // Runs when the query that queues it has ended: to the plugin it is somebody else's command.
  queue: ["query", (command = "_.ZOOM _E ") => `Document.SendStringToExecute(${text(command)}, true, false, false);
return true;`],
  alertInside: ["query", () => `Application.ShowAlertDialog(${text(ALERT)});
return "closed";`],
};
const body = (name, ...args) => BODIES[name][1](...args);

function parseArguments(argv) {
  const options = { actionWait: 15 };
  for (let index = 0; index < argv.length; index += 2) {
    const key = argv[index];
    const value = argv[index + 1];
    if (key === "--port") options.port = Number(value);
    else if (key === "--drawing") options.drawing = value;
    else if (key === "--out") options.out = value;
    else if (key === "--only") options.only = value;
    else if (key === "--action-wait") options.actionWait = Number(value);
    else if (key === "--bodies") options.bodies = value;
    else throw new Error(`Unknown option ${key}`);
  }
  if (options.bodies) return options;
  if (!Number.isInteger(options.port)) throw new Error("--port is required.");
  if (!options.drawing || !isFixturePath(options.drawing)) throw new Error("--drawing must be a mcp_smoke*.dwg file.");
  if (options.only !== undefined && !["undo", "windows"].includes(options.only)) throw new Error("--only takes undo or windows.");
  if (!(options.actionWait > 0)) throw new Error("--action-wait takes minutes.");
  options.out ??= path.join(os.tmpdir(), "c3dmcp-undo", STAMP);
  return options;
}

const options = parseArguments(process.argv.slice(2));
if (options.bodies) {
  fs.mkdirSync(options.bodies, { recursive: true });
  for (const [name, [kind, make]] of Object.entries(BODIES)) {
    fs.writeFileSync(path.join(options.bodies, `${kind}.${name}.passes.cs`), make());
  }
  console.log(`${Object.keys(BODIES).length} bodies written to ${options.bodies}`);
  process.exit(0);
}

class StopRun extends Error {}

fs.mkdirSync(options.out, { recursive: true });
const cases = [];
const print = (id, result, detail) => {
  cases.push({ id, result, detail });
  console.log(`${result.toUpperCase()} ${id}: ${typeof detail === "string" ? detail : JSON.stringify(detail).slice(0, 1800)}`);
};
const record = (id, pass, detail) => {
  print(id, pass ? "pass" : "fail", detail);
  return pass;
};

const transport = new StdioClientTransport({
  command: process.execPath,
  args: [path.join(repositoryRoot, "build", "index.js")],
  cwd: repositoryRoot,
  env: { ...process.env, LOG_LEVEL: "error", CIVIL3D_PORT: String(options.port) },
});
const client = new Client({ name: "civil3d-mcp-undo-check", version: "1.0.0" });

/** An error with a definite outcome is a result here; an unknown one ends the run. */
async function call(name, args) {
  let raw;
  try {
    raw = await client.callTool({ name, arguments: args }, { timeout: 1_200_000, maxTotalTimeout: 1_200_000 });
  } catch (error) {
    throw new StopRun(`${name}: no reply (${error?.message ?? error}); the outcome is unknown, nothing more is sent.`);
  }
  const result = readToolResult(raw);
  if (result.isError && result.error?.outcome === "unknown") {
    throw new StopRun(`${name}: ${result.error.code}: ${result.error.message}`);
  }
  return result;
}

async function must(name, args) {
  const result = await call(name, args);
  if (result.isError) throw new StopRun(`${name}: ${result.error?.code ?? "error"}: ${result.error?.message ?? result.text}`);
  return result;
}

let expectedDrawing;
const query = async (name, ...args) => (await must("civil3d_query", { expectedDrawing, code: body(name, ...args) })).data;
const write = (name, args = [], inputs = {}) =>
  must("civil3d_execute", { expectedDrawing, code: body(name, ...args), description: `Undo live check: ${name}`, ...inputs });
const undo = async (undoWriteId, inputs = {}) => {
  const started = Date.now();
  const result = await call("civil3d_execute", { expectedDrawing, undoWriteId, description: "Undo live check: undo", ...inputs });
  return { ...result, ms: Date.now() - started };
};
const state = () => query("state");
const same = (a, b) => JSON.stringify(a) === JSON.stringify(b);
async function readStatus() {
  const status = (await must("civil3d_skills", { action: "status" })).data;
  // One fixed port, so there is one instance at most.
  return { ...status.instances?.[0], warnings: status.warnings };
}
const undoFacts = (result) => ({
  error: result.error?.code, message: result.error?.message?.slice(0, 300), undo: result.receipt?.undo,
  saved: result.receipt?.saved, dbmodAfter: result.receipt?.dbmodAfter, ms: result.ms,
});

async function settle(id) {
  for (let attempt = 1; attempt <= 3; attempt++) {
    if ((await query("dbmod")) === 0) return;
    await write("settle", [], { saveDrawing: true });
    await pause(1500);
  }
  record(id, (await query("dbmod")) === 0, "the drawing stays modified after three saves");
}

async function checkUndo() {
  const start = await state();

  // U1: added objects, not saved.
  let made = await write("addLines", [3]);
  let shown = await readStatus();
  record("U1a the last write is offered", shown.lastWrite?.writeId === made.receipt?.writeId && shown.lastWrite?.undoable === true,
    { writeId: made.receipt?.writeId, lastWrite: shown.lastWrite });
  let undone = await undo(made.receipt.writeId);
  let now = await state();
  record("U1 added lines are taken back", !undone.isError && undone.receipt?.undo?.removed === 3 && undone.receipt.undo.complete === true && same(now, start),
    { ...undoFacts(undone), before: start.count, after: now.count });
  const twice = await undo(made.receipt.writeId);
  record("U1b a second undo is refused", twice.error?.code === "CIVIL3D.UNDO_REFUSED" && same(await state(), start), undoFacts(twice));

  // U2: a saved write, then a query and a preview, then the undo with a save; the file is read back.
  made = await write("addLines", [2], { saveDrawing: true });
  const inFile = async () => (await must("civil3d_query", { drawingFile: options.drawing, code: body("savedLines") })).data;
  const savedBefore = await inFile();
  const preview = await write("addLines", [4], { preview: true });
  undone = await undo(made.receipt.writeId, { saveDrawing: true });
  now = await state();
  const savedAfter = await inFile();
  record("U2 a saved write is taken back in the drawing and in the file",
    made.data.every((handle) => savedBefore.includes(handle)) && !made.data.some((handle) => savedAfter.includes(handle))
      && preview.receipt?.changes?.rolledBack === true && !undone.isError && undone.receipt?.saved === true && same(now, start),
    { ...undoFacts(undone), saveSettle: undone.receipt?.saveSettle, savedBefore: savedBefore.length, savedAfter: savedAfter.length });

  // U3-U4: a change of a property alone, and an erased object.
  const base = await write("addLines", [1], { saveDrawing: true });
  const [handle] = base.data;
  await settle("U3 setup");
  const withBase = await state();
  made = await write("recolor", [handle]);
  const recolored = await state();
  undone = await undo(made.receipt.writeId);
  record("U3 a changed property is taken back in one step",
    !same(recolored, withBase) && !undone.isError && undone.receipt?.undo?.reverted >= 1 && undone.receipt.undo.steps === 1 && same(await state(), withBase),
    { ...undoFacts(undone), modified: made.receipt?.changes?.modified });
  made = await write("erase", [[handle]]);
  const erased = await state();
  undone = await undo(made.receipt.writeId);
  record("U4 an erased object is brought back",
    erased.count === withBase.count - 1 && !undone.isError && undone.receipt?.undo?.restored === 1 && same(await state(), withBase), undoFacts(undone));

  // U5: two writes; the earlier one has to wait.
  const first = await write("addLines", [1]);
  const second = await write("recolor", [handle]);
  const early = await undo(first.receipt.writeId);
  const later = await undo(second.receipt.writeId);
  const earlier = await undo(first.receipt.writeId);
  record("U5 two writes are undone from the last one back",
    early.error?.code === "CIVIL3D.UNDO_REFUSED" && early.error.message.includes("Undo that one first") && !later.isError && !earlier.isError
      && same(await state(), withBase), { early: undoFacts(early), later: undoFacts(later), earlier: undoFacts(earlier) });

  // U5b: a renamed block changes only its block record. The write before it must not be undone over it.
  const [blockName, newName] = [`MCP_Undo_${STAMP}_A`, `MCP_Undo_${STAMP}_B`];
  const block = (await write("addBlock", [blockName])).data;
  const under = await write("addLines", [1]);
  const renamed = await write("renameBlock", [block, newName]);
  const over = await undo(under.receipt.writeId);
  const untouched = (await query("blockName", block)) === newName && (await state()).count === withBase.count + 1;
  const back = await undo(renamed.receipt.writeId);
  const nameAfter = await query("blockName", block);
  const line = back.isError ? undefined : await undo(under.receipt.writeId);
  record(`U5b a renamed block is a step of its own${back.isError ? " (its undo was refused)" : ""}`,
    over.error?.code === "CIVIL3D.UNDO_REFUSED" && untouched
      && (back.isError ? back.error?.code === "CIVIL3D.UNDO_REFUSED" && nameAfter === newName
        : nameAfter === blockName && !line.isError && same(await state(), withBase)),
    { over: undoFacts(over), back: undoFacts(back), line: line && undoFacts(line), nameAfter });
  if (back.isError) await write("erase", [under.data]);
  await write("erase", [[block]]);

  // U5c: a write that changes only a setting of the drawing. It adds no object, so the write before
  // it stays the last one; its undo has to notice the setting and leave both as they are.
  const scale = await query("lineScale");
  const below = await write("addLines", [1]);
  await write("setLineScale", [scale + 0.5]);
  const overSetting = await undo(below.receipt.writeId);
  const scaleAfter = await query("lineScale");
  record("U5c a changed setting is not lost under an undo",
    ["CIVIL3D.UNDO_REFUSED", "CIVIL3D.UNDO_FAILED"].includes(overSetting.error?.code) && scaleAfter === scale + 0.5
      && (await state()).count === withBase.count + 1, { ...undoFacts(overSetting), scale, scaleAfter });
  await write("setLineScale", [scale]);
  if ((await state()).count > withBase.count) await write("erase", [below.data]);

  // U6: looking around does not count as work, also after the time in which Civil 3D's own updates are expected.
  made = await write("addLines", [1]);
  await pause(4000);
  for (const command of ["_.ZOOM _E ", "_.-PAN 0,0 10,10 ", "_.REGEN "]) {
    await query("queue", command);
    await pause(1500);
  }
  undone = await undo(made.receipt.writeId);
  record("U6 a zoom, a pan and a regen after the write are no obstacle", !undone.isError && undone.receipt?.undo?.complete === true && same(await state(), withBase),
    undoFacts(undone));

  // U7: somebody else's LINE after the write.
  const beforeForeign = await state();
  made = await write("addLines", [1]);
  await query("queue", "_.LINE 900,1750 920,1750  ");
  await pause(1500);
  const drawn = await state();
  shown = await readStatus();
  undone = await undo(made.receipt.writeId);
  const kept = await state();
  record("U7 after a foreign command the undo is refused and nothing changes",
    drawn.count === beforeForeign.count + 2 && undone.error?.code === "CIVIL3D.UNDO_REFUSED" && shown.lastWrite?.undoable === false && same(kept, drawn),
    { ...undoFacts(undone), lastWrite: shown.lastWrite, counts: [beforeForeign.count, drawn.count, kept.count] });
  const known = new Set(withBase.lines.map((line) => line.handle));
  await write("erase", [kept.lines.map((line) => line.handle).filter((item) => !known.has(item))]);

  // U8: a new Civil object with its labels.
  const beforeAlignment = await state();
  const styles = await query("alignmentStyles");
  made = await must("civil3d_execute", {
    expectedDrawing, skill: "create_alignment_from_pis", description: "Undo live check: alignment",
    params: {
      alignmentName: TEST_ALIGNMENT, alignmentStyleName: styles.style, alignmentLabelSetName: styles.labelSet,
      pis: [[1000, 1500, 0, 0, 0], [1100, 1500, 50, 0, 0], [1150, 1580, 0, 0, 0]],
    },
  });
  await pause(5000);
  undone = await undo(made.receipt.writeId);
  now = await state();
  record("U8 a new alignment is taken back", !undone.isError && undone.receipt?.undo?.complete === true && same(now, beforeAlignment),
    { ...undoFacts(undone), added: made.receipt?.changes?.added?.count, alignments: [beforeAlignment.alignments, now.alignments] });

  // U9: a height in the design profile, on which the profile view and the corridor depend. What
  // Civil 3D updates later can close the list: then the undo has to be refused, not to go wrong.
  const heights = await query("heights");
  made = await write("raise", [0.25]);
  const raised = await query("heights");
  await pause(10_000);
  shown = await readStatus();
  undone = await undo(made.receipt.writeId);
  const heightsAfter = await query("heights");
  // UNDO_FAILED means that the last step was another one and REDO has put it back.
  const refused = ["CIVIL3D.UNDO_REFUSED", "CIVIL3D.UNDO_FAILED"].includes(undone.error?.code);
  record(`U9 a changed profile height is ${refused ? "left alone with a reason" : "taken back"}`,
    !same(raised, heights) && (refused ? same(heightsAfter, raised) && Boolean(undone.error.message) : !undone.isError && same(heightsAfter, heights)),
    { ...undoFacts(undone), lastWrite: shown.lastWrite, modified: made.receipt?.changes?.modified?.byType });
  if (refused) await write("raise", [-0.25]);

  await write("erase", [[handle]]);
  await settle("U10 clean after");
  const end = await state();
  record("U10 the drawing is as it was", same(end, start), { before: start.count, after: end.count });
}

/** Prints what to do in Civil 3D and waits until status shows that it is done. */
async function waitForAction(id, what, isOver) {
  console.log(`ACTION ${id}: ${what}`);
  const until = Date.now() + options.actionWait * 60_000;
  while (Date.now() < until) {
    await pause(3000);
    if (isOver(await readStatus())) return true;
  }
  return false;
}

async function checkWindow(id, name, command, expected, action, { mustAppear = true } = {}) {
  await query("queue", command);
  await pause(1500);
  // A plain read is refused after 15 seconds; it has started nothing.
  const refused = await call("civil3d_query", { expectedDrawing, code: body("dbmod") });
  const shown = await readStatus();
  const window = shown.blockingWindow;
  const detail = { error: refused.error?.code, message: refused.error?.message?.slice(0, 500), blockingWindow: window,
    activeDrawing: { activeCommand: shown.activeDrawing?.activeCommand }, warnings: shown.warnings };
  if (!refused.isError && !mustAppear) {
    print(`${id} ${name}: no window came up`, "info", detail);
    return;
  }
  record(`${id} ${name}: the window is named`, refused.error?.code === "CIVIL3D.COMMAND_CONTEXT_TIMEOUT" && window?.certain === true
    && Boolean(window.title) && refused.error.message.includes(window.title) && expected(window)
    && shown.warnings.some((warning) => warning.includes(window.title)), detail);
  if (!refused.isError) return;
  const closed = await waitForAction(id, `${action} (window: ${window?.title ?? "not recognised"})`, (status) => !status.blockingWindow);
  if (!closed) throw new StopRun(`${id}: the window is still open.`);
  await pause(1500);
  const after = await call("civil3d_query", { expectedDrawing, code: body("dbmod") });
  record(`${id}b once it is closed, calls work again`, !after.isError, { error: after.error?.message, dbmod: after.data });
}

async function checkWindows() {
  await checkWindow("W1", "message", `(alert ${text(ALERT)}) `, (window) => (window.text ?? "").includes(ALERT) && window.buttons.length > 0,
    "press OK in the message that says it was opened on purpose");
  await checkWindow("W2", "drawing units", "_.UNITS ", (window) => window.buttons.length >= 2, "press Cancel (Mégse) in the drawing units window");
  await checkWindow("W3", "Civil 3D dialog", "_AeccCreateAlignmentLayout ", () => true,
    "press Cancel (Mégse) in the window that creates an alignment", { mustAppear: false });

  // W4: the dialog opens inside a running call, which goes on when it is closed.
  const running = call("civil3d_query", { expectedDrawing, code: body("alertInside"), timeoutSeconds: 1800 });
  await pause(4000);
  const shown = await readStatus();
  record("W4 a dialog inside a running call is named by status", shown.operationInProgress === true && shown.blockingWindow?.certain === true
    && (shown.blockingWindow.text ?? "").includes(ALERT), { blockingWindow: shown.blockingWindow, stage: shown.operationStage, warnings: shown.warnings });
  console.log("ACTION W4: press OK in the message that says it was opened on purpose");
  const finished = await running;
  record("W4b the call goes on after it", finished.data === "closed", { data: finished.data, error: finished.error?.message });

  // W5, the last one: a command that waits for a point. Its Esc is not needed for the result.
  await query("queue", "_.PLINE ");
  await pause(1500);
  const waiting = await call("civil3d_query", { expectedDrawing, code: body("dbmod") });
  const asked = await readStatus();
  const { activeCommand } = asked.activeDrawing ?? {};
  record("W5 a waiting command is named", waiting.error?.code === "CIVIL3D.COMMAND_CONTEXT_TIMEOUT"
    && activeCommand === "PLINE" && waiting.error.message.includes("active command: PLINE")
    && !asked.blockingWindow, { message: waiting.error?.message?.slice(0, 500), activeCommand, blockingWindow: asked.blockingWindow });
  const ended = await waitForAction("W5", "press Esc in the drawing window", (status) => !status.activeDrawing?.activeCommand);
  print("W5b the command was ended", "info", { ended });
}

try {
  await client.connect(transport);
  const status = (await must("civil3d_skills", { action: "status", view: "full" })).data;
  const instance = status.instances?.find((item) => item.port === options.port);
  const able = ["undoWrite", "blockingWindow"].every((feature) => instance?.features?.includes(feature));
  if (!record("T1 target", Boolean(instance && able && samePath(instance.activeDrawing?.databaseFilename ?? "", options.drawing)),
    { server: status.server?.commit, plugin: instance?.pluginBuild?.commit, active: instance?.activeDrawing?.databaseFilename, features: able })) {
    throw new StopRun("this is not the drawing or the plugin to test");
  }
  expectedDrawing = (await must("civil3d_query", { code: body("identity") })).data;
  if (!record("T2 identity", samePath(expectedDrawing.databaseFilename, options.drawing), expectedDrawing)) throw new StopRun("another drawing is active");
  await settle("T2b clean before");
  if (options.only !== "windows") await checkUndo();
  if (options.only !== "undo") await checkWindows();
} catch (error) {
  print("stop", "fail", String(error?.message ?? error));
} finally {
  await client.close().catch(() => {});
  const report = path.join(options.out, "undo-report.json");
  fs.writeFileSync(report, JSON.stringify({ drawing: options.drawing, port: options.port, cases }, null, 2));
  const count = (result) => cases.filter((item) => item.result === result).length;
  console.log(`${count("pass")} passed, ${count("fail")} failed. Report: ${report}`);
  if (count("fail") > 0) process.exitCode = 1;
}
