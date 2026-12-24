#!/usr/bin/env node
// Live check: which parts of a corridor does Civil 3D's Undo leave as the undone write set them?
//
// On 2026-12-24 a write that set a region's target and rebuilt the corridor was taken back with
// undoWriteId. The built sections were the old ones again, the target was not, and the receipt said
// "complete". This run finds out when that happens (with a rebuild in the same write, in a write of
// its own, without one), which settings stay as well, whether the next rebuild builds the undone
// target, and what a drawing saved after the undo holds when it is opened again.
//
//   npm run build
//   node scripts/live-checks/undo-leftovers.mjs --port <port> --drawing <mcp_smoke*.dwg> [--out <folder>] [--reopen no]
//   node scripts/live-checks/undo-leftovers.mjs --bodies <folder>   (only writes the C# bodies, for the check in tests/skills)
//
// The simple properties of other objects are looked at by preview-survivors.mjs --undo yes.
//
// THROWAWAY DRAWING ONLY, the one the live smoke test made: it gets an alignment, a profile, two 3D
// polylines, an assembly and a corridor, all named MCP_Undo_<time>, which are saved in it. After each
// case the corridor is set back by a write, so that every case starts alike. The last case opens a
// copy of the saved drawing read-only and comes back. A call with an unknown outcome stops the run;
// nothing is sent again.
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { Client } from "@modelcontextprotocol/client";
import { StdioClientTransport } from "@modelcontextprotocol/client/stdio";
import { isFixturePath, readToolResult, samePath, StopRun } from "../live-smoke/lib.mjs";

const repositoryRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..", "..");
const STAMP = new Date().toISOString().replace(/[-:T]/g, "").slice(0, 14);
const PREFIX = `MCP_Undo_${STAMP}`;
const pause = (ms) => new Promise((resolve) => setTimeout(resolve, ms));
/** Puts the values in place of $name; a longer name goes first. */
const fill = (text, values) => Object.entries(values).sort(([a], [b]) => b.length - a.length)
  .reduce((body, [name, value]) => body.replaceAll(`$${name}`, String(value)), text);

const ID = `ObjectId Id(string handle) => Database.GetObjectId(false, new Handle(System.Convert.ToInt64(handle, 16)), 0);
`;
const OPEN = `${ID}var corridor = (Corridor)Transaction.GetObject(Id("$corridor"), OpenMode.ForWrite);
var region = corridor.Baselines[0].BaselineRegions[0];
var setting = region.AppliedAssemblySetting;
`;
/** Sets the right lane's width target to one line, or to none. */
const TARGET = (line, owner = "region") => `var infos = ${owner}.GetTargets();
var wanted = new ObjectIdCollection();
${line ? `wanted.Add(${line});
` : ""}foreach (SubassemblyTargetInfo info in infos)
    if (info.TargetType.ToString() == "Offset" && info.SubassemblyName == "$lane") info.TargetIds = wanted;
${owner}.SetTargets(infos);
`;
const REBUILD = `corridor.Rebuild();
return corridor.IsOutOfDate;`;
const DONE = `return corridor.IsOutOfDate;`;

const BODIES = {
  styles: ["query", `string First(IEnumerable<ObjectId> ids) => ids.Select(id => Transaction.GetObject(id, OpenMode.ForRead)).OfType<Autodesk.Civil.DatabaseServices.Styles.StyleBase>().Select(s => s.Name).FirstOrDefault();
var styles = CivilDoc.Styles;
return new
{
    alignmentStyle = First(styles.AlignmentStyles.Cast<ObjectId>()), alignmentLabelSet = First(styles.LabelSetStyles.AlignmentLabelSetStyles.Cast<ObjectId>()),
    profileStyle = First(styles.ProfileStyles.Cast<ObjectId>()), profileLabelSet = First(styles.LabelSetStyles.ProfileLabelSetStyles.Cast<ObjectId>())
};`],

  // Two lines beside the axis, 5 and 6 units to the right, and a corridor whose right lane can follow them.
  corridor: ["write", `${ID}var axis = (Alignment)Transaction.GetObject(Id("$alignment"), OpenMode.ForRead);
var space = (BlockTableRecord)Transaction.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(Database), OpenMode.ForWrite);
string Line(double offset)
{
    var points = new List<Point3d>();
    for (var i = 0; i <= 60; i++)
    {
        double x = 0, y = 0;
        axis.PointLocation(axis.StartingStation + (axis.EndingStation - axis.StartingStation) * i / 60, offset, ref x, ref y);
        points.Add(new Point3d(x, y, 100));
    }
    points.Insert(0, points[0] + (points[0] - points[1]).GetNormal() * 5);
    points.Add(points[points.Count - 1] + (points[points.Count - 1] - points[points.Count - 2]).GetNormal() * 5);
    var line = new Polyline3d(Poly3dType.SimplePoly, new Point3dCollection(points.ToArray()), false);
    space.AppendEntity(line);
    Transaction.AddNewlyCreatedDBObject(line, true);
    return line.Handle.ToString();
}
var place = new Point3d(900, 2750, 0);
var assemblyId = CivilDoc.AssemblyCollection.Add("$prefix_Assembly", AssemblyType.UndividedCrownedRoad, place);
var assembly = (Assembly)Transaction.GetObject(assemblyId, OpenMode.ForWrite);
var laneId = CivilDoc.SubassemblyCollection.ImportStockSubassembly("$prefix_Right", "Subassembly.LaneSuperelevationAOR", place);
var lane = (Autodesk.Civil.DatabaseServices.Subassembly)Transaction.GetObject(laneId, OpenMode.ForWrite);
lane.Side = SubassemblySideType.Right;
assembly.AddSubassembly(laneId);
var corridorId = CivilDoc.CorridorCollection.Add("$prefix_Corridor", "Axis", Id("$alignment"), Id("$profile"), "Whole", assemblyId);
var corridor = (Corridor)Transaction.GetObject(corridorId, OpenMode.ForWrite);
corridor.Rebuild();
return new { corridor = corridor.Handle.ToString(), lane = lane.Name, near = Line(5.0), far = Line(6.0),
    slots = corridor.Baselines[0].BaselineRegions[0].GetTargets().Cast<SubassemblyTargetInfo>().Select(t => t.SubassemblyName + "|" + t.TargetType).ToList() };`],

  // Found by name, so that it also works in a copy of the drawing.
  state: ["query", `var corridor = CivilDoc.CorridorCollection.Cast<ObjectId>().Select(id => (Corridor)Transaction.GetObject(id, OpenMode.ForRead)).First(item => item.Name == "$name");
var region = corridor.Baselines[0].BaselineRegions[0];
var s = region.AppliedAssemblySetting;
var stations = region.SortedStations();
var edges = stations.Distinct().Select(station => corridor.Baselines[0].GetAppliedAssemblyAtStation(station).Points.Cast<CalculatedPoint>().Max(p => p.StationOffsetElevationToBaseline.Y)).ToList();
return new
{
    corridorText = corridor.Description, regionName = region.Name,
    targets = region.GetTargets().Cast<SubassemblyTargetInfo>().Select(t => t.SubassemblyName + "|" + t.TargetType + "|" + string.Join("+", t.TargetIds.Cast<ObjectId>().Select(id => id.Handle.ToString()))).ToList(),
    options = s.CorridorAlongCurvesOption + "|" + s.TargetCurveOption, tangents = s.FrequencyAlongTangents, curves = s.FrequencyAlongCurves, spirals = s.FrequencyAlongSpirals, profileCurves = s.FrequencyAlongProfileCurves,
    targetCurves = s.FrequencyAlongTargetCurves, midOrdinate = s.MODAlongCurves, midOrdinateTargets = s.MODAlongTargetCurves,
    points = s.AppliedAtHorizontalGeometryPoints + "|" + s.AppliedAtSuperelevationCriticalPoints + "|" + s.AppliedAtProfileGeometryPoints + "|" + s.AppliedAtProfileHighLowPoints,
    start = region.StartStation, end = region.EndStation, added = region.AdditionalStations().Length, sections = stations.Length,
    widest = Math.Round(edges.Max(), 4), narrowest = Math.Round(edges.Min(), 4), outOfDate = corridor.IsOutOfDate
};`],

  target: ["write", `${OPEN}${TARGET('Id("$line")')}${DONE}`],
  targetAndRebuild: ["write", `${OPEN}${TARGET('Id("$line")')}${REBUILD}`],
  // The same change next to one that Civil 3D does take back, before and after it, and set higher up.
  targetAfterText: ["write", `${OPEN}corridor.Description = "MCP undo " + corridor.Description;
region.Name = region.Name + "x";
${TARGET('Id("$line")')}${DONE}`],
  targetBeforeText: ["write", `${OPEN}${TARGET('Id("$line")')}corridor.Description = "MCP undo " + corridor.Description;
region.Name = region.Name + "x";
${DONE}`],
  targetOfCorridor: ["write", `${OPEN}${TARGET('Id("$line")', "corridor")}${DONE}`],
  targetOfBaseline: ["write", `${OPEN}${TARGET('Id("$line")', "corridor.Baselines[0]")}${DONE}`],
  clearAndRebuild: ["write", `${OPEN}${TARGET("")}${REBUILD}`],
  rebuild: ["write", `${OPEN}${REBUILD}`],
  midOrdinate: ["write", `${OPEN}setting.MODAlongCurves += 0.05;
${DONE}`],
  midOrdinateAndRebuild: ["write", `${OPEN}setting.MODAlongCurves += 0.05;
setting.MODAlongTargetCurves += 0.05;
${REBUILD}`],
  spacingAndRebuild: ["write", `${OPEN}setting.FrequencyAlongTangents = setting.FrequencyAlongTangents / 2;
setting.CorridorAlongCurvesOption = setting.CorridorAlongCurvesOption == CorridorAlongCurveOption.CurveAtIncrement ? CorridorAlongCurveOption.CurveByCurvature : CorridorAlongCurveOption.CurveAtIncrement;
setting.AppliedAtProfileHighLowPoints = !setting.AppliedAtProfileHighLowPoints;
${REBUILD}`],
  endAndRebuild: ["write", `${OPEN}region.EndStation = region.EndStation - 20;
region.AddStation(region.StartStation + 7.5, "MCP");
${REBUILD}`],
  // Back to the first state of all cases.
  reset: ["write", `${OPEN}${TARGET("")}corridor.Description = @"$text";
region.Name = "$region";
if (Math.Abs(region.EndStation - $end) > 0.001) region.EndStation = corridor.Baselines[0].EndStation;
foreach (var station in region.AdditionalStations()) region.DeleteStation(station);
setting.FrequencyAlongTangents = $tangents;
setting.CorridorAlongCurvesOption = CorridorAlongCurveOption.$rule;
setting.AppliedAtProfileHighLowPoints = $highLow;
setting.MODAlongCurves = $midOrdinate;
setting.MODAlongTargetCurves = $midOrdinateTargets;
${REBUILD}`],
};

const options = { reopen: "yes" };
for (let index = 2; index < process.argv.length; index += 2) {
  const [key, value] = [process.argv[index], process.argv[index + 1]];
  if (key === "--port") options.port = Number(value);
  else if (["--drawing", "--out", "--reopen", "--bodies"].includes(key) && value) options[key.slice(2)] = value;
  else throw new Error(`Unknown option ${key} ${value ?? ""}`);
}
if (options.bodies) {
  fs.mkdirSync(options.bodies, { recursive: true });
  const sample = { corridor: "1F", alignment: "1F", profile: "1F", line: "1F", lane: "X", prefix: "X", name: "X", text: "X", region: "X", end: "100.0",
    tangents: "25", rule: "CurveAtIncrement", highLow: "false", midOrdinate: "0.1", midOrdinateTargets: "0.1" };
  for (const [name, [kind, text]] of Object.entries(BODIES)) fs.writeFileSync(path.join(options.bodies, `${kind}.${name}.passes.cs`), fill(text, sample));
  process.exit(0);
}
if (!Number.isInteger(options.port)) throw new Error("--port is required.");
if (!options.drawing || !isFixturePath(options.drawing)) throw new Error("--drawing must be a mcp_smoke*.dwg file.");
options.out ??= path.join(os.tmpdir(), "c3dmcp-undo-leftovers", STAMP);
fs.mkdirSync(options.out, { recursive: true });

const report = { cases: [], stopped: null };
const reportFile = path.join(options.out, "undo-leftovers.json");
const print = (id, detail) => {
  report.cases.push({ id, detail });
  fs.writeFileSync(reportFile, `${JSON.stringify(report, null, 2)}\n`, "utf8");
  console.log(`${id}: ${JSON.stringify(detail)}`);
};

const client = new Client({ name: "civil3d-mcp-undo-leftovers", version: "1.0.0" });
let expectedDrawing;
/** A reply; an unknown outcome ends the run. */
async function call(name, args) {
  let raw;
  try {
    raw = await client.callTool({ name, arguments: { expectedDrawing, ...args } }, { timeout: 600_000, maxTotalTimeout: 600_000 });
  } catch (error) {
    throw new StopRun(`${name}: no reply (${error?.message ?? error}); the outcome is unknown, nothing more is sent.`);
  }
  const result = readToolResult(raw);
  if (result.isError && !["reported_error", "not_started"].includes(result.error?.outcome)) throw new StopRun(`${name}: ${result.error?.code} (${result.error?.outcome}): ${result.error?.message}`);
  return result;
}
async function must(name, args) {
  const result = await call(name, args);
  if (result.isError || result.data?.success === false) throw new StopRun(`${name}: ${result.error?.code ?? "refused"}: ${result.error?.message ?? JSON.stringify(result.data).slice(0, 500)}`);
  return result;
}
const made = {};
const query = async (name, values = {}) => (await must("civil3d_query", { code: fill(BODIES[name][1], { ...made, prefix: PREFIX, name: `${PREFIX}_Corridor`, ...values }) })).data;
const write = (name, values = {}, inputs = {}) => must("civil3d_execute", {
  code: fill(BODIES[name][1], { ...made, prefix: PREFIX, ...values }), description: `Undo leftovers: ${name}`, ...inputs });
const recipe = async (skill, params) => (await must("civil3d_execute", { skill, params, saveDrawing: true, description: `Undo leftovers: ${skill}` })).data;
const state = () => query("state");
const differences = (a, b) => Object.fromEntries(Object.keys(a).filter((key) => JSON.stringify(a[key]) !== JSON.stringify(b[key])).map((key) => [key, [a[key], b[key]]]));

/** Writes, takes them back in reverse order, and says what is still different. */
async function undone(id, writes, inputs = {}) {
  const before = await state();
  const ids = [];
  for (const [name, values] of writes) ids.push((await write(name, values, inputs)).receipt.writeId);
  const between = await state();
  const undo = [];
  for (const undoWriteId of ids.reverse()) {
    const reply = await call("civil3d_execute", { undoWriteId, description: "Undo leftovers: undo", ...inputs });
    undo.push(reply.isError ? { error: `${reply.error.code}: ${reply.error.message}` } : reply.receipt?.undo);
    if (reply.isError) break;
  }
  const after = await state();
  print(id, { changed: differences(before, between), left: differences(before, after), undo });
  return { before, after };
}
async function reset(id, first) {
  await write("reset", { text: first.corridorText ?? "", region: first.regionName, end: first.end, tangents: first.tangents, rule: first.options.split("|")[0],
    highLow: first.points.split("|")[3].toLowerCase(), midOrdinate: first.midOrdinate, midOrdinateTargets: first.midOrdinateTargets });
  const left = differences(first, await state());
  if (Object.keys(left).length > 0) print(`${id} reset`, { left });
  await pause(500);
}

try {
  await client.connect(new StdioClientTransport({
    command: process.execPath, args: [path.join(repositoryRoot, "build", "index.js")], cwd: repositoryRoot,
    env: { ...process.env, LOG_LEVEL: "error", CIVIL3D_PORT: String(options.port) },
  }));
  const open = (await must("civil3d_query", { code: "return new { databaseFilename = Database.Filename, fingerprintGuid = Database.FingerprintGuid };" })).data;
  if (!samePath(open.databaseFilename, options.drawing)) throw new StopRun(`The active drawing is ${open.databaseFilename}.`);
  expectedDrawing = open;
  const styles = await query("styles");
  const axis = await recipe("create_alignment_from_pis", { alignmentName: `${PREFIX}_Axis`, alignmentStyleName: styles.alignmentStyle, alignmentLabelSetName: styles.alignmentLabelSet,
    pis: [[1030, 2750, 0, 0, 0], [1200, 2850, 150, 0, 0], [1370, 2750, 0, 0, 0]] });
  made.alignment = axis.handle;
  made.profile = (await recipe("create_design_profile_from_pvis", { alignmentHandle: axis.handle, profileName: `${PREFIX}_Design`, profileStyleName: styles.profileStyle, profileLabelSetName: styles.profileLabelSet,
    pviData: [[0, 100, 0], [160, 104, 40], [Math.floor(axis.endStation * 1000) / 1000, 101, 0]] })).handle;
  const road = (await write("corridor", {}, { saveDrawing: true })).data;
  Object.assign(made, { corridor: road.corridor, lane: road.lane });
  const first = await state();
  print("S1 the corridor", { road, first });
  const near = { line: road.near };
  const far = { line: road.far };

  await undone("K1 a target, no rebuild", [["target", near]]);
  await reset("K1", first);
  for (const name of ["targetAfterText", "targetBeforeText", "targetOfCorridor", "targetOfBaseline"]) {
    await undone(`K1 ${name}`, [[name, near]]);
    await reset(`K1 ${name}`, first);
  }
  await undone("K2 a target with its rebuild", [["targetAndRebuild", near]]);
  // Does the next rebuild build the target that was taken back?
  const beforeRebuild = await state();
  await write("rebuild");
  const rebuilt = await state();
  print("K2b a rebuild after that undo", { changed: differences(beforeRebuild, rebuilt), asAtFirst: Object.keys(differences(first, rebuilt)).length === 0 });
  await reset("K2", first);
  await undone("K3 a target, then a rebuild as a second write", [["target", near], ["rebuild"]]);
  await reset("K3", first);
  await write("targetAndRebuild", near);
  await undone("K4 another target in place of one", [["targetAndRebuild", far]]);
  await reset("K4", first);
  await write("targetAndRebuild", near);
  await undone("K5 a target taken away", [["clearAndRebuild"]]);
  await reset("K5", first);
  await undone("K6 the mid-ordinate distance, no rebuild", [["midOrdinate"]]);
  await reset("K6", first);
  await undone("K7 both mid-ordinate distances with a rebuild", [["midOrdinateAndRebuild"]]);
  await reset("K7", first);
  await undone("K8 spacing, curve rule and profile points with a rebuild", [["spacingAndRebuild"]]);
  await reset("K8", first);
  await undone("K9 the end of the region and a station with a rebuild", [["endAndRebuild"]]);
  await reset("K9", first);
  await undone("K10 a rebuild alone", [["rebuild"]]);
  await reset("K10", first);

  // A preview of the same write, for comparison.
  const beforePreview = await state();
  await write("targetAndRebuild", near, { preview: true });
  print("K11 a preview of a target with its rebuild", { left: differences(beforePreview, await state()) });

  // Saved with the undone write in it, then undone and saved again; a copy is opened to see what the file holds.
  await pause(4000);
  await undone("K12 a target with its rebuild, both saved", [["targetAndRebuild", near]], { saveDrawing: true });
  if (options.reopen === "yes") {
    const copy = path.join(options.out, `mcp_smoke_undone_${STAMP}.dwg`);
    fs.copyFileSync(options.drawing, copy);
    const open2 = async (filePath) => {
      await must("civil3d_execute", { skill: "switch_drawing", params: { filePath }, description: "Undo leftovers: switch" });
      for (let attempt = 0; attempt < 30; attempt++) {
        await pause(1000);
        const raw = await client.callTool({ name: "civil3d_query", arguments: { code: "return new { databaseFilename = Database.Filename, fingerprintGuid = Database.FingerprintGuid };" } }, { timeout: 120_000 });
        const now = readToolResult(raw);
        if (!now.isError && samePath(now.data.databaseFilename, filePath)) return now.data;
      }
      throw new StopRun(`${path.basename(filePath)} did not become the active drawing.`);
    };
    expectedDrawing = await open2(copy);
    const opened = await state();
    print("K13 the saved drawing, opened again", { left: differences(first, opened), opened });
    expectedDrawing = await open2(options.drawing);
  }
} catch (error) {
  report.stopped = String(error?.message ?? error);
  print("STOPPED", report.stopped);
} finally {
  await client.close().catch(() => {});
}
fs.writeFileSync(reportFile, `${JSON.stringify(report, null, 2)}\n`, "utf8");
console.log(`Report: ${reportFile}`);
process.exitCode = report.stopped ? 1 : 0;
