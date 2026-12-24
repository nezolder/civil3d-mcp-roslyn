#!/usr/bin/env node
// Live check: does Civil 3D survive the Undo of a change to a TIN surface?
//
// On 2026-12-24 Civil 3D 2025.2.6 ended every time a write that had changed an existing TIN surface was
// undone in the generated drawing: a breakline, a raised surface, even another surface style. This check
// makes one change after another and takes each back, so that the drawing, the way of the change and the
// way of the Undo can be varied. Found with it: Civil 3D ends there with its own command and its own U as
// well, also without the plugin; in a copy of a tutorial drawing U came back without a word and the change
// stayed, in some runs. Since then the plugin does not undo such a write: with --undo-by plugin every
// change of the surface must come back as refused, and "new" as undone.
//
//   npm run build
//   node scripts/live-checks/surface-undo.mjs --port <port> --drawing <mcp_smoke*.dwg> [--changes raise,style,layer,breakline,new,command] [--undo-by command|plugin] [--collect yes] [--look both|before|after|none] [--surface <handle>] [--out <folder>]
//   node scripts/live-checks/surface-undo.mjs --bodies <folder>   (only writes the C# bodies, for the check in tests/skills)
//
// "command" raises the surface with Civil 3D's own command AeccRaiseLowerSurface, as a user does; the
// others are scripts. --collect yes makes .NET clean up after every step. Every step is named before it
// is sent: when Civil 3D ends, the last line says where. --look says when the surface is read: before the
// change, between the change and the Undo, at both places or at none; the read after the Undo stays.
// With --surface nothing looks for the surface first, so --look none does not touch it before the Undo.
//
// THROWAWAY DRAWING ONLY: the one of the live smoke test, or a copy of a tutorial drawing with a TIN
// surface that is named mcp_smoke_*.dwg. Nothing is saved. A call with an unknown outcome stops the
// run; nothing is sent again.
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { Client } from "@modelcontextprotocol/client";
import { StdioClientTransport } from "@modelcontextprotocol/client/stdio";
import { isFixturePath, readToolResult, samePath, StopRun } from "../live-smoke/lib.mjs";

const repositoryRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..", "..");
const STAMP = new Date().toISOString().replace(/[-:T]/g, "").slice(0, 14);
const pause = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

const OPEN = `var x = (TinSurface)Transaction.GetObject(Database.GetObjectId(false, new Handle(System.Convert.ToInt64("$surface", 16)), 0), OpenMode.ForWrite);
`;
const BODIES = {
  // The surface with the most points that is this drawing's own.
  find: ["query", `var found = new List<(string handle, string name, int points, int uses)>();
foreach (ObjectId id in CivilDoc.GetSurfaceIds())
{
    if (Transaction.GetObject(id, OpenMode.ForRead) is not TinSurface surface || surface.IsReferenceObject) continue;
    try { found.Add((surface.Handle.ToString(), surface.Name, surface.GetGeneralProperties().NumberOfPoints, surface.Operations.Count)); }
    catch (InvalidOperationException) { }
}
return found.OrderByDescending(item => item.points).Select(item => new { item.handle, item.name, item.points, definitionEntries = item.uses }).Take(5).ToList();`],
  state: ["query", `var surfaces = CivilDoc.GetSurfaceIds().Cast<ObjectId>().Select(id => (Autodesk.Civil.DatabaseServices.Surface)Transaction.GetObject(id, OpenMode.ForRead)).ToList();
var x = (TinSurface)surfaces.First(item => item.Handle.ToString() == "$surface");
var general = x.GetGeneralProperties();
return new { count = surfaces.Count, points = general.NumberOfPoints, lowest = Math.Round(general.MinimumElevation, 4), highest = Math.Round(general.MaximumElevation, 4), style = x.StyleName, layer = x.Layer, entries = x.Operations.Count };`],
  collect: ["query", "for (var i = 0; i < 2; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); } return GC.CollectionCount(2);"],
  userUndo: ["query", 'Document.SendStringToExecute("_.U ", true, false, false); return true;'],
  // One blank or line end after each answer: the surface, then the height.
  command: ["query", 'Document.SendStringToExecute("_AeccRaiseLowerSurface (handent \\"$surface\\")\\n0.5\\n", true, false, false); return true;'],
  raise: ["write", `${OPEN}x.RaiseSurface(0.5); return true;`],
  style: ["write", `${OPEN}x.StyleId = CivilDoc.Styles.SurfaceStyles.Cast<ObjectId>().First(id => id != x.StyleId); return x.StyleName;`],
  layer: ["write", `${OPEN}var layers = (LayerTable)Transaction.GetObject(Database.LayerTableId, OpenMode.ForRead);
x.LayerId = layers.Cast<ObjectId>().First(id => id != x.LayerId); return x.Layer;`],
  breakline: ["write", `${OPEN}var corners = x.Vertices.Cast<TinSurfaceVertex>().Take(2).Select(item => item.Location).ToArray();
x.BreaklinesDefinition.AddStandardBreaklines(new Point3dCollection(corners), 1, 0, 0, 0); x.Rebuild(); return true;`],
  new: ["write", `var x = (TinSurface)Transaction.GetObject(TinSurface.Create("MCP_Undo_$stamp", CivilDoc.Styles.SurfaceStyles[0]), OpenMode.ForWrite);
x.AddVertices(new Point3dCollection(new[] { new Point3d(0, 0, 1), new Point3d(10, 0, 2), new Point3d(0, 10, 3) })); return x.Handle.ToString();`],
};
const CHANGES = ["raise", "style", "layer", "breakline", "new", "command"];

const options = { changes: "raise", "undo-by": "command", look: "both" };
for (let index = 2; index < process.argv.length; index += 2) {
  const [key, value] = [process.argv[index], process.argv[index + 1]];
  if (key === "--port") options.port = Number(value);
  else if (["--drawing", "--out", "--changes", "--undo-by", "--collect", "--look", "--surface", "--bodies"].includes(key) && value) options[key.slice(2)] = value;
  else throw new Error(`Unknown option ${key} ${value ?? ""}`);
}
if (options.bodies) {
  fs.mkdirSync(options.bodies, { recursive: true });
  for (const [name, [kind, text]] of Object.entries(BODIES)) {
    fs.writeFileSync(path.join(options.bodies, `${kind}.${name}.passes.cs`), text.replaceAll("$surface", "1F").replaceAll("$stamp", "0"));
  }
  process.exit(0);
}
if (!Number.isInteger(options.port)) throw new Error("--port is required.");
if (!options.drawing || !isFixturePath(options.drawing)) throw new Error("--drawing must be a mcp_smoke*.dwg file.");
const changes = options.changes.split(",");
if (changes.some((name) => !CHANGES.includes(name))) throw new Error(`--changes takes ${CHANGES.join(", ")}.`);
if (!["command", "plugin"].includes(options["undo-by"])) throw new Error("--undo-by takes command or plugin.");
if (options["undo-by"] === "plugin" && changes.includes("command")) throw new Error("The plugin undoes only its own writes, not a command.");
if (!["both", "before", "after", "none"].includes(options.look)) throw new Error("--look takes both, before, after or none.");
options.out ??= path.join(os.tmpdir(), "c3dmcp-surface-undo", STAMP);
fs.mkdirSync(options.out, { recursive: true });

const report = [];
const print = (id, detail) => {
  report.push({ id, detail });
  fs.writeFileSync(path.join(options.out, "surface-undo.json"), `${JSON.stringify(report, null, 2)}\n`, "utf8");
  console.log(`${id}: ${JSON.stringify(detail)}`);
};

const client = new Client({ name: "civil3d-mcp-surface-undo", version: "1.0.0" });
let expectedDrawing;
let surface = "";
/** A reply without an error; anything else ends the run. */
async function must(name, args) {
  let raw;
  try {
    raw = await client.callTool({ name, arguments: { expectedDrawing, ...args } }, { timeout: 600_000, maxTotalTimeout: 600_000 });
  } catch (error) {
    throw new StopRun(`${name}: no reply (${error?.message ?? error}); the outcome is unknown, nothing more is sent.`);
  }
  const result = readToolResult(raw);
  if (result.isError) throw new StopRun(`${name}: ${result.error?.code} (${result.error?.outcome}): ${result.error?.message}`);
  return result;
}
/** Null when the plugin undid the write; its words when it refused to. */
async function undoByPlugin({ writeId, undoWarning }) {
  const raw = await client.callTool({ name: "civil3d_execute", arguments: { expectedDrawing, undoWriteId: writeId, description: "Surface undo: undo" } }, { timeout: 600_000, maxTotalTimeout: 600_000 });
  const reply = readToolResult(raw);
  if (!reply.isError) return null;
  if (reply.error?.code !== "CIVIL3D.UNDO_REFUSED") throw new StopRun(`undo: ${reply.error?.code}: ${reply.error?.message}`);
  return { refused: reply.error.message, undoWarning };
}
const run = (name) => must(BODIES[name][0] === "query" ? "civil3d_query" : "civil3d_execute", {
  code: BODIES[name][1].replaceAll("$surface", surface).replaceAll("$stamp", STAMP),
  ...(BODIES[name][0] === "query" ? {} : { description: `Surface undo: ${name}` }),
});

try {
  await client.connect(new StdioClientTransport({
    command: process.execPath, args: [path.join(repositoryRoot, "build", "index.js")], cwd: repositoryRoot,
    env: { ...process.env, LOG_LEVEL: "error", CIVIL3D_PORT: String(options.port) },
  }));
  const open = (await must("civil3d_query", { code: "return new { databaseFilename = Database.Filename, fingerprintGuid = Database.FingerprintGuid };" })).data;
  if (!samePath(open.databaseFilename, options.drawing)) throw new StopRun(`The active drawing is ${open.databaseFilename}.`);
  expectedDrawing = open;
  if (options.surface) surface = options.surface;
  else {
    const found = (await run("find")).data;
    if (!(found?.length > 0)) throw new StopRun("This drawing has no TIN surface of its own with points.");
    surface = found[0].handle;
    print("surface", found[0]);
  }

  for (const change of changes) {
    const step = async (text, action) => {
      console.log(`... ${change}: ${text}`);
      const result = await action();
      if (options.collect === "yes") await run("collect");
      return result;
    };
    const before = ["both", "before"].includes(options.look) ? (await step("read", () => run("state"))).data : null;
    const made = await step(change === "command" ? "raise it with Civil 3D's own command" : "write", () => run(change));
    if (change === "command") await pause(4000);
    let refused = null;
    const between = ["both", "after"].includes(options.look) ? (await step("read after the change", () => run("state"))).data : null;
    if (before && JSON.stringify(before) === JSON.stringify(between)) {
      // An Undo would take back something else.
      throw new StopRun(`${change} changed nothing that is read here, so nothing is undone: ${JSON.stringify(before)}`);
    }
    await step(`undo by ${options["undo-by"] === "command" ? "Civil 3D's own U" : "the plugin"}`, async () => {
      if (options["undo-by"] === "plugin") return (refused = await undoByPlugin(made.receipt));
      await run("userUndo");
      return pause(4000);
    });
    const after = (await step("read after the undo", () => run("state"))).data;
    if (refused) print(change, { ...refused, unchanged: !between || JSON.stringify(between) === JSON.stringify(after) });
    else if (!before) print(change, { back: "compare it with the file", between, after });
    else print(change, JSON.stringify(before) === JSON.stringify(after) ? { back: true, before, between } : { back: false, before, between, after });
  }
} catch (error) {
  print("STOPPED", String(error?.message ?? error));
  process.exitCode = 1;
} finally {
  await client.close().catch(() => {});
}
console.log(`Report: ${options.out}`);
