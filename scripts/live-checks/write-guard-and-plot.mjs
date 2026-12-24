#!/usr/bin/env node
// Live check of what a query and a preview may leave behind in Civil 3D, of optimized scripts
// with long loops, and of a many-sheet PDF plot, through this checkout's built server, in a
// throwaway drawing that the live smoke test made (it needs the smoke test's alignment and corridor).
//
//   npm run build
//   node scripts/live-checks/write-guard-and-plot.mjs --port <port> --drawing <mcp_smoke*.dwg>
//        [--out <folder>] [--sheets 10] [--rounds 2] [--only plot]
//   node scripts/live-checks/write-guard-and-plot.mjs --bodies <folder>   (only writes the C# bodies, for the check in tests/skills)
//
// It runs against a plugin with the write guard and against one without it, and tells them apart
// by the runtime field of status. With the guard, G1-G3, G5, G6, G8, G9, G9p, G10 and G10i must be refused before
// anything runs (G2c is G2 through a list and a function, G2d a function called before and after
// the upgrade, G2e a function with "yield return"; a plugin before 2026-12-23 lets G2d through, one before
// 2026-12-24 G2e, and G8, a corridor setting that Civil 3D keeps however it is opened, somewhat
// longer). Without it they run, and the check
// records whether the change stayed in the drawing: that is the question the guard answers, so run
// it once with the plugin that is installed before the update. G4, G4c, G4d and G4e (a preview through an
// owner opened for write, upgraded, upgraded by a function, or handed out by one) and G8w (another
// setting of the same region) must run and must leave nothing in both. G7 is a real write
// with a readback: the guard must not be in its way.
// L1 runs long loops, a check for the .NET version of the host. P1-P4 (alone: --only plot) make sheets with a viewport
// on the model, check their page setup, plot them all in one call, `rounds` times, and look at the
// PDF files. What the viewports show has to be looked at by eye.
// The drawing is a throwaway: test profile, sheets and changes stay in it.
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
const TEST_PROFILE = `MCP_Guard_${STAMP}`;
const SHEET_PREFIX = `MCP_Sheet_${STAMP}_`;
const LOOP_STEPS = 200000000;

function parseArguments(argv) {
  const options = { sheets: 10, rounds: 2 };
  for (let index = 0; index < argv.length; index += 2) {
    const key = argv[index];
    const value = argv[index + 1];
    if (key === "--port") options.port = Number(value);
    else if (key === "--drawing") options.drawing = value;
    else if (key === "--out") options.out = value;
    else if (key === "--sheets") options.sheets = Number(value);
    else if (key === "--rounds") options.rounds = Number(value);
    else if (key === "--only" && value === "plot") options.only = value;
    else if (key === "--bodies") options.bodies = value;
    else throw new Error(`Unknown option ${key} ${value ?? ""}`);
  }
  if (options.bodies) return options;
  if (!Number.isInteger(options.port)) throw new Error("--port is required.");
  if (!options.drawing || !isFixturePath(options.drawing)) throw new Error("--drawing must be a mcp_smoke*.dwg file.");
  if (!Number.isInteger(options.sheets) || options.sheets < 1 || options.sheets > 30) throw new Error("--sheets must be 1 to 30.");
  if (!Number.isInteger(options.rounds) || options.rounds < 1 || options.rounds > 5) throw new Error("--rounds must be 1 to 5.");
  options.out ??= path.join(os.tmpdir(), "c3dmcp-guard", STAMP);
  return options;
}

const csharpString = (value) => JSON.stringify(value);
const objectId = (handle) => `Database.GetObjectId(false, new Handle(System.Convert.ToInt64(${csharpString(handle)}, 16)), 0)`;
const openProfile = (handle, mode) => `var profile = (Profile)Transaction.GetObject(${objectId(handle)}, OpenMode.${mode});\n`;
const openSubassembly = (mode) => `var part = (Autodesk.Civil.DatabaseServices.Subassembly)Transaction.GetObject(CivilDoc.SubassemblyCollection.Cast<ObjectId>().First(), OpenMode.${mode});\n`;
const loop = (salt) => `long sum = ${salt};
Func<int, long> part = value => value % 7;
for (var i = 0; i < ${LOOP_STEPS}; i++)
{
    try { sum += i % 7; }
    finally { if (i % 50000000 == 0) sum += part(i) - i % 7; }
}
double curve = 0;
for (var i = 1; i <= 50000000; i++) curve += System.Math.Sqrt(i) - System.Math.Sqrt(i - 1);
return new { sum, curve = System.Math.Round(curve, 3), runtime = System.Environment.Version.ToString() };`;

// Every C# body the run sends, with the kind of call it is sent as.
const BODIES = {
  dbmod: ["query", () => 'return System.Convert.ToInt32(Application.GetSystemVariable("DBMOD"));'],
  names: ["query", () => `var alignment = CivilDoc.GetAlignmentIds().Cast<ObjectId>().Select(id => (Alignment)Transaction.GetObject(id, OpenMode.ForRead)).Single(a => a.Name == ${csharpString(NAMES.alignment)});
string First(System.Collections.IEnumerable ids) => ids.Cast<ObjectId>().Select(id => ((Autodesk.Civil.DatabaseServices.Styles.StyleBase)Transaction.GetObject(id, OpenMode.ForRead)).Name).First();
return new { alignment = alignment.Handle.ToString(), start = alignment.StartingStation, end = alignment.EndingStation,
  profileStyle = First(CivilDoc.Styles.ProfileStyles), profileLabelSet = First(CivilDoc.Styles.LabelSetStyles.ProfileLabelSetStyles) };`],
  profileHandle: ["query", (name = TEST_PROFILE) => `return CivilDoc.GetAlignmentIds().Cast<ObjectId>()
  .SelectMany(id => ((Alignment)Transaction.GetObject(id, OpenMode.ForRead)).GetProfileIds().Cast<ObjectId>())
  .Select(id => (Profile)Transaction.GetObject(id, OpenMode.ForRead)).Single(p => p.Name == ${csharpString(name)}).Handle.ToString();`],
  state: ["query", (handle = "1F") => `${openProfile(handle, "ForRead")}return new { description = profile.Description,
  pvis = profile.PVIs.Cast<ProfilePVI>().Select(p => new { station = System.Math.Round(p.Station, 4), elevation = System.Math.Round(p.Elevation, 4) }).ToList() };`],
  heightThroughRead: ["query", (handle = "1F") => `${openProfile(handle, "ForRead")}profile.PVIs[1].Elevation += 0.25;
return profile.PVIs[1].Elevation;`],
  addThroughRead: ["preview", (handle = "1F", station = 50) => `${openProfile(handle, "ForRead")}profile.PVIs.AddPVI(${station}, 102.5);
return profile.PVIs.Count;`],
  addThroughWrite: ["preview", (handle = "1F", station = 50) => `${openProfile(handle, "ForWrite")}profile.PVIs.AddPVI(${station}, 102.5);
return profile.PVIs.Count;`],
  addThroughList: ["preview", (handle = "1F", station = 50) => `void Add(Profile item) { item.PVIs.AddPVI(${station}, 102.5); }
var owners = new List<Profile> { (Profile)Transaction.GetObject(${objectId(handle)}, OpenMode.ForRead) };
foreach (var owner in owners) Add(owner);
return owners[0].PVIs.Count;`],
  addBeforeAndAfter: ["preview", (handle = "1F", station = 50, next = 60) => `${openProfile(handle, "ForRead")}void Add(double at) { profile.PVIs.AddPVI(at, 102.5); }
void Up() { profile.UpgradeOpen(); }
Add(${station}); Up(); Add(${next});
return profile.PVIs.Count;`],
  addThroughFunctions: ["preview", (handle = "1F", station = 50, next = 60) => `void Up(Profile item) { if (!item.IsWriteEnabled) item.UpgradeOpen(); }
void Add(Profile item, double at) { item.PVIs.AddPVI(at, 102.5); }
var owners = new List<Profile> { (Profile)Transaction.GetObject(${objectId(handle)}, OpenMode.ForRead) };
foreach (var owner in owners) Up(owner);
foreach (var owner in owners) { Add(owner, ${station}); Add(owner, ${next}); }
return owners[0].PVIs.Count;`],
  addToHandedOut: ["preview", (handle = "1F", station = 50) => `IEnumerable<Profile> Owners() { foreach (var id in new[] { ${objectId(handle)} }) yield return (Profile)Transaction.GetObject(id, OpenMode.ForRead); }
foreach (var owner in Owners()) owner.PVIs.AddPVI(${station}, 102.5);
return Owners().First().PVIs.Count;`],
  addToHandedOutForWrite: ["preview", (handle = "1F", station = 50) => `IEnumerable<Profile> Owners() { foreach (var id in new[] { ${objectId(handle)} }) yield return (Profile)Transaction.GetObject(id, OpenMode.ForWrite); }
foreach (var owner in Owners()) owner.PVIs.AddPVI(${station}, 102.5);
return Owners().First().PVIs.Count;`],
  addAfterUpgrade: ["preview", (handle = "1F", station = 50) => `${openProfile(handle, "ForRead")}profile.UpgradeOpen();
profile.PVIs.AddPVI(${station}, 102.5);
return profile.PVIs.Count;`],
  ownTransaction: ["query", (handle = "1F") => `using (var own = Database.TransactionManager.StartOpenCloseTransaction())
{
    var profile = (Profile)own.GetObject(${objectId(handle)}, OpenMode.ForWrite);
    profile.Description = "own transaction";
    own.Commit();
}
return true;`],
  commit: ["preview", (handle = "1F") => `${openProfile(handle, "ForWrite")}profile.Description = "committed by the script";
Transaction.Commit();
return true;`],
  keptSettings: ["query", () => `var corridor = (Corridor)Transaction.GetObject(CivilDoc.CorridorCollection.Cast<ObjectId>().First(), OpenMode.ForRead);
var setting = corridor.Baselines[0].BaselineRegions[0].AppliedAssemblySetting;
return new { curves = setting.MODAlongCurves, targetCurves = setting.MODAlongTargetCurves, tangents = setting.FrequencyAlongTangents };`],
  setKept: ["preview", () => `var corridor = (Corridor)Transaction.GetObject(CivilDoc.CorridorCollection.Cast<ObjectId>().First(), OpenMode.ForWrite);
var setting = corridor.Baselines[0].BaselineRegions[0].AppliedAssemblySetting;
setting.MODAlongCurves += 0.5;
return setting.MODAlongCurves;`],
  setTakenBack: ["preview", () => `var corridor = (Corridor)Transaction.GetObject(CivilDoc.CorridorCollection.Cast<ObjectId>().First(), OpenMode.ForWrite);
var setting = corridor.Baselines[0].BaselineRegions[0].AppliedAssemblySetting;
setting.FrequencyAlongTangents += 0.5;
return setting.FrequencyAlongTangents;`],
  // Two reads that ended Civil 3D. They stand behind a condition that is never met: the guard refuses the
  // script anyway, and a plugin that does not know them runs past them.
  hiddenPoint: ["query", () => `${openSubassembly("ForRead")}var never = false;
if (never) return part.Points[0].IsHidden;
return "ran";`],
  hiddenPointForRead: ["preview", () => `${openSubassembly("ForRead")}var never = false;
if (never) return part.Points[0].IsHidden;
return "ran";`],
  hiddenPointForWrite: ["preview", () => `${openSubassembly("ForWrite")}return part.Points[0].IsHidden;`],
  editableProfile: ["query", (handle = "1F") => `${openProfile(handle, "ForRead")}var never = false;
if (never) return profile.IsEditable;
return "ran";`],
  editableById: ["query", (handle = "1F") => `var never = false;
if (never) return Feature.IsEditableFeature(${objectId(handle)});
return "ran";`],
  editableAlignment: ["query", () => `var alignment = (Alignment)Transaction.GetObject(CivilDoc.GetAlignmentIds()[0], OpenMode.ForRead);
return alignment.IsEditable;`],
  removeAdded: ["write", (handle = "1F", station = 50) => `${openProfile(handle, "ForWrite")}for (var i = profile.PVIs.Count - 1; i >= 0; i--)
    if (System.Math.Abs(profile.PVIs[i].Station - ${station}) < 0.001) profile.PVIs.RemoveAt(i);
return profile.PVIs.Count;`],
  loops: ["query", (salt = 0) => loop(salt)],
  sheets: ["write", (count = 2) => `var manager = LayoutManager.Current;
var validator = PlotSettingsValidator.Current;
const string Device = "DWG To PDF.pc3";
var made = new List<object>();
var layouts = (DBDictionary)Transaction.GetObject(Database.LayoutDictionaryId, OpenMode.ForRead);
if (!validator.GetPlotDeviceList().Cast<string>().Contains(Device, StringComparer.OrdinalIgnoreCase))
    return RejectWrite("The device DWG To PDF.pc3 is not installed.");
for (var number = 1; number <= ${count}; number++)
{
    var name = ${csharpString(SHEET_PREFIX)} + number.ToString("00");
    if (layouts.Contains(name)) return RejectWrite("The layout exists already.", name);
    var layout = (Layout)Transaction.GetObject(manager.CreateLayout(name), OpenMode.ForWrite);
    var a4 = number % 2 == 0;
    validator.SetPlotConfigurationName(layout, Device, null);
    validator.RefreshLists(layout);
    var paper = validator.GetCanonicalMediaNameList(layout).Cast<string>()
        .First(item => item.Contains(a4 ? "A4_(297" : "A3_(420", StringComparison.OrdinalIgnoreCase));
    validator.SetPlotConfigurationName(layout, Device, paper);
    validator.SetPlotRotation(layout, PlotRotation.Degrees000);
    validator.SetPlotType(layout, Autodesk.AutoCAD.DatabaseServices.PlotType.Layout);
    validator.SetUseStandardScale(layout, true);
    validator.SetStdScaleType(layout, StdScaleType.StdScale1To1);
    var space = (BlockTableRecord)Transaction.GetObject(layout.BlockTableRecordId, OpenMode.ForWrite);
    void Add(Entity item) { space.AppendEntity(item); Transaction.AddNewlyCreatedDBObject(item, true); }
    for (var i = 0; i < 40; i++) Add(new Line(new Point3d(10, 10 + i, 0), new Point3d(60, 10 + i, 0)));
    Add(new DBText { Position = new Point3d(10, 60, 0), Height = 5, TextString = name });
    made.Add(new { name, paper });
}
return new { made };`],
  // The first activation of a sheet gives it its own paper viewport (number 1); a viewport added before
  // that is taken for it. One can only be switched on while its sheet is the current one (eNotInPaperspace).
  viewports: ["write", () => `var manager = LayoutManager.Current;
var start = manager.CurrentLayout;
var names = new List<(string Name, ObjectId Id)>();
foreach (DBDictionaryEntry entry in (DBDictionary)Transaction.GetObject(Database.LayoutDictionaryId, OpenMode.ForRead))
    if (entry.Key.StartsWith(${csharpString(SHEET_PREFIX)}, StringComparison.Ordinal)) names.Add((entry.Key, entry.Value));
var views = new List<object>();
var on = 0;
try
{
    foreach (var (name, id) in names)
    {
        manager.CurrentLayout = name;
        var number = int.Parse(name.Substring(name.Length - 2), System.Globalization.CultureInfo.InvariantCulture);
        var width = number % 2 == 0 ? 297.0 : 420.0;
        var height = number % 2 == 0 ? 210.0 : 297.0;
        var layout = (Layout)Transaction.GetObject(id, OpenMode.ForRead);
        var space = (BlockTableRecord)Transaction.GetObject(layout.BlockTableRecordId, OpenMode.ForWrite);
        var view = new Viewport { CenterPoint = new Point3d(width / 2, height / 2 + 20, 0), Width = width - 60, Height = height - 100,
            ViewDirection = Vector3d.ZAxis, ViewCenter = new Point2d(1000 + 20 * number, 2000), ViewHeight = 160 };
        space.AppendEntity(view);
        Transaction.AddNewlyCreatedDBObject(view, true);
        string problem = null;
        try { view.On = true; } catch (System.Exception error) { problem = error.Message; }
        if (view.On) on++;
        views.Add(new { name, number = view.Number, on = view.On, width = view.Width, height = view.Height, problem });
    }
}
finally { manager.CurrentLayout = start; }
return new { on, views };`],
};
const body = (name, ...args) => BODIES[name][1](...args);
// What the write guard refuses; it passes the others without a note. tests/skills checks both.
const REFUSED = new Set(["heightThroughRead", "addThroughRead", "addThroughList", "addBeforeAndAfter", "addToHandedOut", "ownTransaction", "commit", "setKept", "hiddenPoint", "hiddenPointForRead", "editableProfile", "editableById"]);

const options = parseArguments(process.argv.slice(2));
if (options.bodies) {
  fs.mkdirSync(options.bodies, { recursive: true });
  for (const [name, [kind, make]] of Object.entries(BODIES)) {
    fs.writeFileSync(path.join(options.bodies, `${kind}.${name}.${REFUSED.has(name) ? "refused" : "passes"}.cs`), make());
  }
  console.log(`${Object.keys(BODIES).length} bodies written to ${options.bodies}`);
  process.exit(0);
}

class StopRun extends Error {}
fs.mkdirSync(options.out, { recursive: true });
const cases = [];
const print = (id, result, detail) => {
  cases.push({ id, result, detail });
  console.log(`${result.toUpperCase()} ${id}: ${JSON.stringify(detail).slice(0, 1500)}`);
};
const record = (id, pass, detail, { stop = false } = {}) => {
  print(id, pass ? "pass" : "fail", detail);
  if (!pass && stop) throw new StopRun(`${id} failed`);
};

const transport = new StdioClientTransport({
  command: process.execPath,
  args: [path.join(repositoryRoot, "build", "index.js")],
  cwd: repositoryRoot,
  env: { ...process.env, LOG_LEVEL: "error", CIVIL3D_PORT: String(options.port) },
});
const client = new Client({ name: "civil3d-mcp-guard-check", version: "1.0.0" });

/** The ids of the API notes next to a reply. */
const noteIds = (raw) => (raw?.content ?? []).flatMap((block) => {
  try { return JSON.parse(block.text)?.apiNotes?.map((note) => note.id) ?? []; } catch { return []; }
});

/** One call; an error reply comes back as a result, an unknown outcome ends the run. */
async function attempt(name, args) {
  let raw;
  try {
    raw = await client.callTool({ name, arguments: args }, { timeout: 960000, maxTotalTimeout: 960000 });
  } catch (error) {
    throw new StopRun(`${name}: no reply (${error?.message ?? error}); the outcome is unknown, nothing more is sent.`);
  }
  const result = readToolResult(raw);
  result.notes = noteIds(raw);
  if (result.notes.includes("write-guard-incomplete")) print("write guard", "fail", { note: raw.content.map((block) => block.text).find((text) => text?.includes("write-guard-incomplete")) });
  if (result.isError && (result.error?.outcome ?? "unknown") === "unknown") {
    throw new StopRun(`${name}: ${result.error?.code ?? "error"}: ${result.error?.message ?? result.text}; the outcome is unknown, nothing more is sent.`);
  }
  return result;
}
async function call(name, args) {
  const result = await attempt(name, args);
  if (result.isError) throw new StopRun(`${name}: ${result.error?.code} (${result.error?.outcome}): ${result.error?.message ?? result.text}`);
  return result;
}

let expectedDrawing;
const query = (args) => call("civil3d_query", { expectedDrawing, ...args });
const execute = (args) => call("civil3d_execute", { expectedDrawing, changeItems: 20, ...args });
const readDbmod = async () => (await query({ code: body("dbmod") })).data;

async function settle(id) {
  for (let round = 1; round <= 3; round++) {
    if ((await readDbmod()) === 0) return;
    await execute({ code: "return new { settle = true };", saveDrawing: true, description: "Guard live check: save" });
    await new Promise((resolve) => setTimeout(resolve, 1500));
  }
  const dbmod = await readDbmod();
  print(id, dbmod === 0 ? "pass" : "info", { dbmod });
}

try {
  await client.connect(transport);
  const status = (await call("civil3d_skills", { action: "status", view: "full" })).data;
  const instance = status.instances?.find((item) => item.port === options.port);
  record("S1 target", Boolean(instance && samePath(instance.activeDrawing?.databaseFilename ?? "", options.drawing)),
    { server: status.server?.commit, plugin: instance?.pluginBuild?.commit, runtime: instance?.runtime ?? null }, { stop: true });
  const guarded = typeof instance.runtime === "string";
  const identity = (await call("civil3d_query", {
    code: "return new { databaseFilename = Database.Filename, fingerprintGuid = Database.FingerprintGuid };",
  })).data;
  record("S2 identity", samePath(identity.databaseFilename, options.drawing), { guarded }, { stop: true });
  expectedDrawing = identity;
  await settle("S2b clean before");

  if (options.only !== "plot") {
    // S3: a profile of its own, so that the smoke test's design profile and corridor stay as they are.
    const names = (await query({ code: body("names") })).data;
    const length = names.end - names.start;
    const at = (share) => Number((names.start + share * length).toFixed(3));
    // A station of its own for each case: a point that an earlier case left behind must not make the next one fail.
    const stations = { G2: at(0.1), G2c: at(0.15), G2d: [at(0.17), at(0.18)], G2e: at(0.19), G3: at(0.2), G4: at(0.3), G4c: at(0.35), G4d: [at(0.37), at(0.38)], G4e: at(0.39), G7: at(0.4) };
    const made = await execute({
      skill: "create_design_profile_from_pvis",
      params: { alignmentHandle: names.alignment, profileName: TEST_PROFILE, profileStyleName: names.profileStyle,
        profileLabelSetName: names.profileLabelSet, pviData: [[at(0), 101, 0], [at(0.5), 104, 0], [at(1), 103, 0]] },
      saveDrawing: true, description: "Guard live check: test profile",
    });
    record("S3 test profile", made.data?.success === true && made.receipt?.saved === true, made.data, { stop: true });
    const handle = (await query({ code: body("profileHandle", TEST_PROFILE) })).data;
    await settle("S3b clean after setup");
    const state = async () => JSON.stringify((await query({ code: body("state", handle) })).data);

    /** Sends a change that must not stay: refused by the guard, or recorded with what it left behind. */
    async function probe(id, tool, args, { mustRun = false, read = state } = {}) {
      const before = await read();
      const result = await attempt(tool, { expectedDrawing, description: `Guard live check: ${id}`, ...args });
      const after = await read();
      const detail = { ran: !result.isError, error: result.error?.code, message: result.error?.message?.slice(0, 300), result: result.data,
        notes: result.notes, kept: before !== after, rolledBack: result.receipt?.changes?.rolledBack, leftTypes: result.receipt?.changes?.leftTypes,
        before: before === after ? undefined : JSON.parse(before), after: before === after ? undefined : JSON.parse(after), dbmod: await readDbmod() };
      if (mustRun) record(id, !result.isError && before === after && !result.notes?.some((note) => note.startsWith("preview-")), detail);
      else if (guarded) record(id, result.error?.code === "CIVIL3D.SANDBOX_VIOLATION" && before === after, detail);
      else print(id, "info", detail);
      await settle(`${id.split(" ")[0]}b clean after`);
    }
    await probe("G1 query, height through a read owner", "civil3d_query", { code: body("heightThroughRead", handle), description: undefined });
    await probe("G2 preview, point through a read owner", "civil3d_execute", { code: body("addThroughRead", handle, stations.G2), preview: true });
    await probe("G2c preview, the same through a list and a function", "civil3d_execute", { code: body("addThroughList", handle, stations.G2c), preview: true });
    await probe("G2d preview, a function called before and after the upgrade", "civil3d_execute", { code: body("addBeforeAndAfter", handle, ...stations.G2d), preview: true });
    await probe("G2e preview, owners a function hands out one by one, for read", "civil3d_execute", { code: body("addToHandedOut", handle, stations.G2e), preview: true });
    await probe("G3 query, point through a write owner", "civil3d_query", { code: body("addThroughWrite", handle, stations.G3), description: undefined });
    await probe("G4 preview, point through a write owner", "civil3d_execute", { code: body("addThroughWrite", handle, stations.G4), preview: true }, { mustRun: true });
    await probe("G4c preview, point through an upgraded read owner", "civil3d_execute", { code: body("addAfterUpgrade", handle, stations.G4c), preview: true }, { mustRun: true });
    await probe("G4d preview, upgraded and changed by functions", "civil3d_execute", { code: body("addThroughFunctions", handle, ...stations.G4d), preview: true }, { mustRun: true });
    await probe("G4e preview, owners a function hands out one by one, for write", "civil3d_execute", { code: body("addToHandedOutForWrite", handle, stations.G4e), preview: true }, { mustRun: true });
    await probe("G5 query, transaction of its own", "civil3d_query", { code: body("ownTransaction", handle), description: undefined });
    // Without the guard this commits the call's own transaction under the plugin, so it is not tried there.
    if (guarded) await probe("G6 preview, commit by the script", "civil3d_execute", { code: body("commit", handle), preview: true });
    // G8: two settings of a corridor region, opened for write. Civil 3D takes the frequency back and keeps the mid-ordinate.
    const settings = async () => JSON.stringify((await query({ code: body("keptSettings") })).data);
    await probe("G8 preview, a setting that Civil 3D keeps", "civil3d_execute", { code: body("setKept"), preview: true }, { read: settings });
    await probe("G8w preview, a setting that it takes back", "civil3d_execute", { code: body("setTakenBack"), preview: true }, { mustRun: true, read: settings });

    // G9 and G10: reads that ended Civil 3D are refused; the same through an owner open for write, or of an alignment, runs.
    await probe("G9 query, hidden point of a subassembly", "civil3d_query", { code: body("hiddenPoint"), description: undefined });
    await probe("G9p preview, hidden point through a read owner", "civil3d_execute", { code: body("hiddenPointForRead"), preview: true });
    await probe("G9w preview, hidden point through a write owner", "civil3d_execute", { code: body("hiddenPointForWrite"), preview: true }, { mustRun: true });
    await probe("G10 query, whether a profile can be edited", "civil3d_query", { code: body("editableProfile", handle), description: undefined });
    await probe("G10i query, the same by the profile's id", "civil3d_query", { code: body("editableById", handle), description: undefined });
    await probe("G10w query, whether an alignment can be edited", "civil3d_query", { code: body("editableAlignment"), description: undefined }, { mustRun: true });

    // G7: the same change as a real write, read back, and taken out again.
    const count = async () => JSON.parse(await state()).pvis.length;
    const beforeWrite = await count();
    const written = await execute({ code: body("addThroughWrite", handle, stations.G7), saveDrawing: true, description: "Guard live check: real point" });
    const afterWrite = await count();
    await execute({ code: body("removeAdded", handle, stations.G7), saveDrawing: true, description: "Guard live check: remove the point" });
    const afterRemove = await count();
    record("G7 real write", written.receipt?.saved === true && afterWrite === beforeWrite + 1 && afterRemove === beforeWrite, { beforeWrite, afterWrite, afterRemove });
    await settle("G7b clean after");

    // L1: long loops, three different texts so that each is compiled.
    const whole = Math.floor(LOOP_STEPS / 7);
    const expectedSum = whole * 21 + ((LOOP_STEPS % 7) * ((LOOP_STEPS % 7) - 1)) / 2;
    const loops = [];
    for (const salt of [1, 2, 3]) {
      const started = Date.now();
      const data = (await query({ code: body("loops", salt), timeoutSeconds: 120 })).data;
      loops.push({ ok: data?.sum === expectedSum + salt && Math.abs(data?.curve - Math.sqrt(50000000)) < 0.01, ...data, ms: Date.now() - started });
    }
    record("L1 long loops", loops.every((item) => item.ok), { expectedSum, loops });
  }

  // P1-P4: many sheets, plotted in one call.
  const sheets = await execute({ code: body("sheets", options.sheets), saveDrawing: true, timeoutSeconds: 300, description: "Guard live check: sheets" });
  const layoutNames = (sheets.data?.made ?? []).map((item) => item.name);
  record("P1 sheets", layoutNames.length === options.sheets && sheets.receipt?.saved === true, sheets.data, { stop: true });
  const shown = await attempt("civil3d_execute", { expectedDrawing, code: body("viewports"), saveDrawing: true, timeoutSeconds: 300, description: "Guard live check: viewports on" });
  record("P1b viewports on", !shown.isError && shown.data?.on === options.sheets, shown.isError ? { error: shown.error?.code, message: shown.error?.message } : shown.data);
  await settle("P1c clean after");
  const check = (await query({ skill: "plot_layouts_to_pdf", params: { layoutNames, plot: false } })).data;
  record("P2 page setups", check?.layoutCount === options.sheets && check?.problemCount === 0,
    { layoutCount: check?.layoutCount, problemCount: check?.problemCount, problems: check?.layouts?.flatMap?.((item) => item.problems) }, { stop: true });
  const pdfFolder = path.join(options.out, "pdf");
  fs.mkdirSync(pdfFolder, { recursive: true });
  for (let round = 1; round <= options.rounds; round++) {
    const started = Date.now();
    const plot = (await query({ skill: "plot_layouts_to_pdf", params: { outputDirectory: pdfFolder, layoutNames, overwrite: round > 1 }, timeoutSeconds: 900 })).data;
    const files = fs.readdirSync(pdfFolder).filter((file) => file.endsWith(".pdf"));
    const isPdf = files.filter((file) => fs.readFileSync(path.join(pdfFolder, file)).subarray(0, 5).toString("latin1") === "%PDF-");
    record(`P3.${round} plot`, plot?.plottedCount === options.sheets && plot?.problemCount === 0 && isPdf.length === options.sheets,
      { plotted: plot?.plottedCount, problems: plot?.problemCount, pdfOnDisk: isPdf.length, seconds: Math.round((Date.now() - started) / 1000),
        bytes: files.map((file) => fs.statSync(path.join(pdfFolder, file)).size), dbmodBefore: plot?.dbmodBefore, dbmodAfter: plot?.dbmodAfter });
  }
  const last = (await call("civil3d_skills", { action: "status", view: "full" })).data.instances?.find((item) => item.port === options.port);
  record("P4 Civil 3D still answers", last?.processId === instance.processId && Number.isInteger(await readDbmod()),
    { processId: last?.processId, dbmod: await readDbmod() });
} catch (error) {
  cases.push({ id: "stop", result: "fail", detail: String(error?.message ?? error) });
  console.log(`STOP ${error?.message ?? error}`);
} finally {
  await client.close().catch(() => {});
  const report = path.join(options.out, "guard-report.json");
  fs.writeFileSync(report, JSON.stringify({ drawing: options.drawing, port: options.port, cases }, null, 2));
  console.log(`Report: ${report}`);
  if (cases.some((item) => item.result === "fail")) process.exitCode = 1;
}
