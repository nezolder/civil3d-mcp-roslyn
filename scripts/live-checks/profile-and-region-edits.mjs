#!/usr/bin/env node
// Live check of the recipes that edit a design profile and the regions of a corridor, and of the
// recipes that check the result, through this checkout's built server, in a throwaway drawing that
// the live smoke test made (it needs the smoke test's ground surface).
//
//   npm run build
//   node scripts/live-checks/profile-and-region-edits.mjs --port <port> --drawing <mcp_smoke*.dwg> [--out <folder>] [--previews 20]
//   node scripts/live-checks/profile-and-region-edits.mjs --bodies <folder>   (only writes the C# bodies, for the check in tests/skills)
//
// It needs no plugin change: the recipes are part of the server. It makes its own alignment with an
// arc, design profile, 3D polylines and corridors, all named MCP_Edit_<time>, saves them in the
// throwaway drawing and touches nothing else in it.
//
//   S  the test objects: an assembly whose lanes take a width and an elevation target, two regions
//   P  compare_profile_to_surface against the known ground plane, and against a sampled ground profile
//   T  set_corridor_region_targets: one slot of one region, readback, rebuild, corridor_offset_check,
//      corridor_elevation_check (also after the 3D polyline has moved), two targets, refusals,
//      corridor_target_audit with projectTargets
//   F  set_corridor_region_frequency: open drawing and saved file alike, previews leave nothing
//   E  edit_design_profile_pvis: by length, by K, touching curves, refusals, previews of random layouts,
//      each read back independently and from the saved file; the corridor follows after its rebuild
//   I  corridor_region_inventory findings DUPLICATE_BASELINE and ZERO_LENGTH_REGION
//
// A step that fails is recorded and the next one runs. A call with an unknown outcome stops the
// run; nothing is sent again.
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { Client } from "@modelcontextprotocol/client";
import { StdioClientTransport } from "@modelcontextprotocol/client/stdio";
import { groundElevation, isFixturePath, NAMES, readToolResult, samePath } from "../live-smoke/lib.mjs";

const repositoryRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..", "..");
const STAMP = new Date().toISOString().replace(/[-:T]/g, "").slice(0, 14);
const PREFIX = `MCP_Edit_${STAMP}`;

function parseArguments(argv) {
  const options = { previews: 20 };
  for (let index = 0; index < argv.length; index += 2) {
    const key = argv[index];
    const value = argv[index + 1];
    if (key === "--port") options.port = Number(value);
    else if (key === "--drawing") options.drawing = value;
    else if (key === "--out") options.out = value;
    else if (key === "--previews") options.previews = Number(value);
    else if (key === "--bodies") options.bodies = value;
    else throw new Error(`Unknown option ${key}`);
  }
  if (options.bodies) return options;
  if (!Number.isInteger(options.port)) throw new Error("--port is required.");
  if (!options.drawing || !isFixturePath(options.drawing)) throw new Error("--drawing must be a mcp_smoke*.dwg file.");
  if (!Number.isInteger(options.previews) || options.previews < 0 || options.previews > 200) throw new Error("--previews must be 0 to 200.");
  options.out ??= path.join(os.tmpdir(), "c3dmcp-profile-region-edits", STAMP);
  return options;
}

// ---------------------------------------------------------------------------
// C# bodies. The first item is the kind of call the body is sent as.

const ID = `ObjectId Id(string handle) => Database.GetObjectId(false, new Handle(System.Convert.ToInt64(handle, 16)), 0);
`;
const REGION = `${ID}var corridor = (Corridor)Transaction.GetObject(Id("$corridor"), OpenMode.ForWrite);
`;
/** Puts the values in place of $name; a longer name goes first, so $station does not take a part of $stations. */
const fill = (text, values) => Object.entries(values).sort(([a], [b]) => b.length - a.length)
  .reduce((body, [name, value]) => body.replaceAll(`$${name}`, String(value)), text);

const BODIES = {
  styles: ["query", `string First(IEnumerable<ObjectId> ids) => ids.Select(id => Transaction.GetObject(id, OpenMode.ForRead)).OfType<Autodesk.Civil.DatabaseServices.Styles.StyleBase>().Select(s => s.Name).FirstOrDefault();
var styles = CivilDoc.Styles;
return new
{
    alignmentStyle = First(styles.AlignmentStyles.Cast<ObjectId>()), alignmentLabelSet = First(styles.LabelSetStyles.AlignmentLabelSetStyles.Cast<ObjectId>()),
    profileStyle = First(styles.ProfileStyles.Cast<ObjectId>()), profileLabelSet = First(styles.LabelSetStyles.ProfileLabelSetStyles.Cast<ObjectId>()),
    profileViewStyle = First(styles.ProfileViewStyles.Cast<ObjectId>()), bandSet = First(styles.ProfileViewBandSetStyles.Cast<ObjectId>()),
    surface = CivilDoc.GetSurfaceIds().Cast<ObjectId>().Select(id => (Autodesk.Civil.DatabaseServices.Surface)Transaction.GetObject(id, OpenMode.ForRead))
        .Where(s => s.Name == "$surface").Select(s => s.Handle.ToString()).FirstOrDefault()
};`],

  // Three 3D polylines along the axis: the right and the left lane edge over the whole length, and
  // a short one over the last part only. Both ends run 5 units past the axis, so that the first and
  // the last section meet them too.
  targetLines: ["write", `${ID}var axis = (Alignment)Transaction.GetObject(Id("$alignment"), OpenMode.ForRead);
var design = (Profile)Transaction.GetObject(Id("$profile"), OpenMode.ForRead);
var space = (BlockTableRecord)Transaction.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(Database), OpenMode.ForWrite);
string Line(double from, double to, double offsetFrom, double offsetTo, double lift)
{
    var points = new List<Point3d>();
    var n = (int)Math.Ceiling((to - from) / 5);
    for (var i = 0; i <= n; i++)
    {
        var station = from + (to - from) * i / n;
        var offset = offsetFrom + (offsetTo - offsetFrom) * i / n;
        double x = 0, y = 0;
        axis.PointLocation(station, offset, ref x, ref y);
        points.Add(new Point3d(x, y, design.ElevationAt(Math.Min(Math.Max(station, design.StartingStation), design.EndingStation)) + lift));
    }
    points.Insert(0, points[0] + (points[0] - points[1]).GetNormal() * 5);
    points.Add(points[points.Count - 1] + (points[points.Count - 1] - points[points.Count - 2]).GetNormal() * 5);
    var line = new Polyline3d(Poly3dType.SimplePoly, new Point3dCollection(points.ToArray()), false);
    space.AppendEntity(line);
    Transaction.AddNewlyCreatedDBObject(line, true);
    return line.Handle.ToString();
}
var (start, end) = (axis.StartingStation, axis.EndingStation);
return new { right = Line(start, end, 4.0, 5.0, -0.15), left = Line(start, end, -4.5, -4.5, -0.05), far = Line(start + (end - start) * 0.75, end, 7.0, 7.0, 0.2) };`],

  // The first stock lane that takes a width and an elevation target, on both sides, in a corridor with two regions.
  corridor: ["write", `${ID}var (axisId, profileId) = (Id("$alignment"), Id("$profile"));
var axis = (Alignment)Transaction.GetObject(axisId, OpenMode.ForRead);
var tried = new List<object>();
var n = 0;
foreach (var className in new[] { "Subassembly.LaneSuperelevationAOR", "Subassembly.LaneOutsideSuper", "Subassembly.BasicLaneTransition" })
{
    n++;
    var place = new Point3d(900, 2250 + 20 * n, 0);
    var assemblyId = CivilDoc.AssemblyCollection.Add("$prefix_Assembly" + n, AssemblyType.UndividedCrownedRoad, place);
    var assembly = (Assembly)Transaction.GetObject(assemblyId, OpenMode.ForWrite);
    string laneName;
    try
    {
        var laneId = CivilDoc.SubassemblyCollection.ImportStockSubassembly("$prefix_Lane" + n, className, place);
        var lane = (Autodesk.Civil.DatabaseServices.Subassembly)Transaction.GetObject(laneId, OpenMode.ForWrite);
        lane.Side = SubassemblySideType.Right;
        assembly.AddSubassembly(laneId);
        foreach (ObjectId id in assembly.MirrorSubassembly(laneId).GetSubassemblyIds())
            ((Autodesk.Civil.DatabaseServices.Subassembly)Transaction.GetObject(id, OpenMode.ForWrite)).Name = "$prefix_Left" + n;
        laneName = lane.Name;
    }
    catch (System.Exception ex) when (ex is not OperationCanceledException) { tried.Add(new { className, error = ex.GetType().Name + ": " + ex.Message }); continue; }
    var corridorId = CivilDoc.CorridorCollection.Add("$prefix_Corridor" + n, "Axis", axisId, profileId, "First", assemblyId);
    var corridor = (Corridor)Transaction.GetObject(corridorId, OpenMode.ForWrite);
    corridor.Rebuild();
    var region = corridor.Baselines[0].BaselineRegions[0];
    var slots = region.GetTargets().Cast<SubassemblyTargetInfo>()
        .Select(t => new { t.LogicalName, t.DisplayName, type = t.TargetType.ToString(), t.SubassemblyName, t.AssemblyGroupName }).ToList();
    tried.Add(new { className, error = (string)null, slots });
    if (!slots.Any(s => s.type == "Offset") || !slots.Any(s => s.type == "Elevation")) continue;
    var second = region.Split(axis.StartingStation + (axis.EndingStation - axis.StartingStation) * $splitShare);
    second.Name = "Second";
    corridor.Rebuild();
    return new { success = true, corridor = corridor.Handle.ToString(), className, laneName, tried,
        regions = corridor.Baselines[0].BaselineRegions.Cast<BaselineRegion>().Select(r => new { r.Name, guid = r.RegionGUID.ToString(), start = r.StartStation, end = r.EndStation, targets = r.GetTargets().Count }).ToList() };
}
return new { success = false, corridor = (string)null, className = (string)null, laneName = (string)null, tried };`],

  // The points of the built section nearest to a station, with codes, offset and height.
  section: ["query", `${ID}var corridor = (Corridor)Transaction.GetObject(Id("$corridor"), OpenMode.ForRead);
var baseline = corridor.Baselines[0];
var station = baseline.SortedStations().OrderBy(s => Math.Abs(s - $station)).First();
var points = new List<object>();
foreach (AppliedSubassembly part in baseline.GetAppliedAssemblyAtStation(station).GetAppliedSubassemblies())
    foreach (CalculatedPoint p in part.Points)
        points.Add(new { codes = string.Join("+", p.CorridorCodes.Cast<string>()), offset = p.StationOffsetElevationToBaseline.Y, z = p.XYZ.Z });
return new { station, points };`],

  // Largest difference between the built centre points (offset 0, top) and the profile.
  crown: ["query", `${ID}var corridor = (Corridor)Transaction.GetObject(Id("$corridor"), OpenMode.ForRead);
var baseline = corridor.Baselines[0];
var profile = (Profile)Transaction.GetObject(baseline.ProfileId, OpenMode.ForRead);
double worst = 0, at = double.NaN;
var checkedStations = 0;
foreach (var station in baseline.SortedStations().Distinct())
{
    var tops = baseline.GetAppliedAssemblyAtStation(station).Points.Cast<CalculatedPoint>()
        .Where(p => Math.Abs(p.StationOffsetElevationToBaseline.Y) < 0.001).Select(p => p.XYZ.Z).ToList();
    if (tops.Count == 0) continue;
    checkedStations++;
    var difference = tops.Max() - profile.ElevationAt(station);
    if (Math.Abs(difference) > Math.Abs(worst)) (worst, at) = (difference, station);
}
return new { checkedStations, worst, at = double.IsNaN(at) ? (double?)null : at, corridor.IsOutOfDate };`],

  liftLine: ["write", `${ID}var line = (Polyline3d)Transaction.GetObject(Id("$line"), OpenMode.ForWrite);
var n = 0;
foreach (ObjectId id in line)
{
    var vertex = (PolylineVertex3d)Transaction.GetObject(id, OpenMode.ForWrite);
    vertex.Position += new Vector3d(0, 0, $by);
    n++;
}
if ($touch) line.RecordGraphicsModified(true);
var corridor = (Corridor)Transaction.GetObject(Id("$corridor"), OpenMode.ForRead);
return new { vertices = n, corridorOutOfDate = corridor.IsOutOfDate };`],

  // Another way to make Civil 3D build a region again, for the case that setting its targets again is not enough.
  renew: ["write", `${REGION}var baseline = corridor.Baselines[0];
switch ("$method")
{
    case "axis": baseline.SetAlignmentAndProfile(baseline.AlignmentId, baseline.ProfileId); break;
    case "station": foreach (BaselineRegion region in baseline.BaselineRegions) { var end = region.EndStation; region.EndStation = end - 0.01; region.EndStation = end; } break;
}
return new { corridorOutOfDate = corridor.IsOutOfDate };`],

  // The curve rule of one region written as it already reads, so that it is set and not only shown.
  sameRule: ["write", `${REGION}foreach (BaselineRegion region in corridor.Baselines[0].BaselineRegions)
{
    if (region.RegionGUID.ToString() != "$region") continue;
    var setting = region.AppliedAssemblySetting;
    var (rule, distance) = (setting.CorridorAlongCurvesOption, setting.MODAlongCurves);
    (setting.CorridorAlongCurvesOption, setting.MODAlongCurves) = (rule, distance);
    return new { success = true, rule = rule.ToString(), distance, corridorOutOfDate = corridor.IsOutOfDate };
}
return new { success = false, rule = "", distance = 0.0, corridorOutOfDate = false };`],

  // A second corridor with a doubled baseline and a leftover region, not rebuilt.
  leftovers: ["write", `${ID}var source = (Corridor)Transaction.GetObject(Id("$corridor"), OpenMode.ForRead);
var axis = source.Baselines[0];
var corridorId = CivilDoc.CorridorCollection.Add("$prefix_Leftovers", "Axis", axis.AlignmentId, axis.ProfileId, "Whole", axis.BaselineRegions[0].AssemblyId);
var corridor = (Corridor)Transaction.GetObject(corridorId, OpenMode.ForWrite);
var region = corridor.Baselines[0].BaselineRegions[0];
var rest = region.Split((region.StartStation + region.EndStation) / 2);
rest.EndStation = rest.StartStation + 0.0005;
corridor.Baselines.Add("Copy", axis.AlignmentId, axis.ProfileId);
return new { corridor = corridor.Handle.ToString(), leftover = rest.RegionGUID.ToString(), length = rest.EndStation - rest.StartStation };`],

  // PVIs, curves and heights as Civil 3D holds them, without a recipe.
  profile: ["query", `${ID}var profile = (Profile)Transaction.GetObject(Id("$profile"), OpenMode.ForRead);
var pvis = new List<object>();
foreach (ProfilePVI pvi in profile.PVIs)
{
    var curve = pvi.VerticalCurve as ProfileParabolaSymmetric;
    pvis.Add(new[] { pvi.Station, pvi.Elevation, curve == null ? (pvi.VerticalCurve == null ? 0.0 : -1.0) : curve.Length });
}
var heights = new List<object>();
for (var i = 0; i <= 60; i++)
{
    var station = Math.Min(profile.StartingStation + (profile.EndingStation - profile.StartingStation) * i / 60, profile.EndingStation);
    heights.Add(new[] { station, profile.ElevationAt(station) });
}
return new { name = profile.Name, alignment = profile.AlignmentId.Handle.ToString(), pvis, heights };`],

  points: ["query", `${ID}var axis = (Alignment)Transaction.GetObject(Id("$alignment"), OpenMode.ForRead);
var points = new List<object>();
foreach (var station in new double[] { $stations }) { double x = 0, y = 0; axis.PointLocation(station, 0, ref x, ref y); points.Add(new[] { station, x, y }); }
return points;`],
};

const options = parseArguments(process.argv.slice(2));
if (options.bodies) {
  fs.mkdirSync(options.bodies, { recursive: true });
  const sample = { corridor: "1F", alignment: "1F", profile: "1F", line: "1F", surface: "X", prefix: "X", splitShare: "0.5", station: "1.0", by: "0.25", touch: "true", method: "axis", region: "X", stations: "1.0, 2.0" };
  for (const [name, [kind, text]] of Object.entries(BODIES)) fs.writeFileSync(path.join(options.bodies, `${kind}.${name}.passes.cs`), fill(text, sample));
  console.log(`${Object.keys(BODIES).length} bodies written to ${options.bodies}`);
  process.exit(0);
}
fs.mkdirSync(options.out, { recursive: true });

// ---------------------------------------------------------------------------
// Calls

class StopRun extends Error {}
const cases = [];
const print = (id, result, detail) => {
  cases.push({ id, result, detail });
  console.log(`${result.toUpperCase()} ${id}: ${JSON.stringify(detail)?.slice(0, 1500)}`);
};
const record = (id, pass, detail) => print(id, pass ? "pass" : "fail", detail);

const client = new Client({ name: "civil3d-mcp-profile-region-check", version: "1.0.0" });
const transport = new StdioClientTransport({
  command: process.execPath,
  args: [path.join(repositoryRoot, "build", "index.js")],
  cwd: repositoryRoot,
  env: { ...process.env, LOG_LEVEL: "error", CIVIL3D_PORT: String(options.port) },
});

/** The reply; an error with a known outcome is returned, an unknown outcome stops the run. */
async function call(name, args) {
  let raw;
  try {
    raw = await client.callTool({ name, arguments: args }, { timeout: 300000, maxTotalTimeout: 300000 });
  } catch (error) {
    throw new StopRun(`${name}: no reply (${error?.message ?? error}); the outcome is unknown, nothing more is sent.`);
  }
  const result = readToolResult(raw);
  if (result.isError && !["reported_error", "not_started"].includes(result.error?.outcome)) {
    throw new StopRun(`${name}: ${result.error?.code ?? "error"} (${result.error?.outcome ?? "?"}): ${result.error?.message ?? result.text}`);
  }
  return result;
}

let expectedDrawing;
// A reply cut for size comes as { result, truncated: [...] }; the payload is in result.
const payload = (reply) => {
  if (reply.isError) throw new Error(`${reply.error?.code ?? "error"}: ${reply.error?.message ?? reply.text}`);
  return Array.isArray(reply.data?.truncated) && reply.data.result ? reply.data.result : reply.data;
};
const query = async (args) => payload(await call("civil3d_query", { expectedDrawing, ...args }));
const execute = (args) => call("civil3d_execute", { expectedDrawing, changeItems: 10, ...args });
const code = (name, values = {}) => fill(BODIES[name][1], values);
const read = (name, values, extra = {}) => query({ code: code(name, values), ...extra });

/** A write that must be committed and saved; its result. */
async function write(args, description) {
  const reply = await execute({ ...args, saveDrawing: true, description: `Profile and region check: ${description}` });
  const data = payload(reply);
  if (reply.receipt?.committed !== true || reply.receipt?.saved !== true || data?.success === false)
    throw new Error(`${description}: not written: ${JSON.stringify({ data, receipt: reply.receipt }).slice(0, 1200)}`);
  return data;
}
/** A write that the recipe must refuse without a change. */
async function refused(args, pattern, description) {
  const reply = await execute({ ...args, description: `Profile and region check: ${description}` });
  const text = reply.isError ? `${reply.error?.code}: ${reply.error?.message}` : reply.data?.error;
  return { ok: reply.data?.success !== true && reply.receipt?.committed !== true && pattern.test(text ?? ""), text, committed: reply.receipt?.committed };
}

const failed = [];
/** One step: `run` returns [pass, detail]; an error with a known outcome fails the step only. */
async function step(id, run) {
  try {
    const [pass, detail] = await run();
    record(id, pass, detail);
    if (!pass) failed.push(id);
    return pass;
  } catch (error) {
    if (error instanceof StopRun) throw error;
    record(id, false, String(error?.message ?? error));
    failed.push(id);
    return false;
  }
}
const must = (pass, id) => { if (!pass) throw new StopRun(`${id} failed; the rest needs it.`); };

// ---------------------------------------------------------------------------
// The expected design height, worked out here and not by a recipe

const near = (a, b, tolerance) => typeof a === "number" && typeof b === "number" && Math.abs(a - b) <= tolerance;
const round3 = (value) => Math.round(value * 1000) / 1000;
/** Height at a station of [station, elevation, symmetric parabola length] rows. */
function designHeight(pvis, station) {
  let i = 1;
  while (i < pvis.length - 1 && station > pvis[i][0]) i++;
  const grade = (a, b) => (b[1] - a[1]) / (b[0] - a[0]);
  let height = pvis[i - 1][1] + grade(pvis[i - 1], pvis[i]) * (station - pvis[i - 1][0]);
  for (let k = 1; k < pvis.length - 1; k++) {
    const [at, , length] = pvis[k];
    const distance = length / 2 - Math.abs(station - at);
    if (length > 0 && distance > 0) height += ((grade(pvis[k], pvis[k + 1]) - grade(pvis[k - 1], pvis[k])) * distance * distance) / (2 * length);
  }
  return height;
}
/** Differences between a profile as read by the `profile` body and the expected rows. */
function profileDifferences(actual, expected, tolerance = 1e-4) {
  const differences = [];
  if (actual?.pvis?.length !== expected.length) return [`${actual?.pvis?.length} PVIs instead of ${expected.length}`];
  expected.forEach((row, i) => row.forEach((value, k) => {
    if (!near(actual.pvis[i][k], value, tolerance)) differences.push(`PVI ${i} ${["station", "elevation", "curve"][k]} ${actual.pvis[i][k]} instead of ${value}`);
  }));
  for (const [station, height] of actual.heights)
    if (!near(height, designHeight(expected, station), tolerance)) differences.push(`height at ${station}: ${height} instead of ${designHeight(expected, station)}`);
  return differences.slice(0, 10);
}

try {
  await client.connect(transport);
  const status = payload(await call("civil3d_skills", { action: "status", view: "full" }));
  const instance = status.instances?.find((item) => item.port === options.port);
  must(await step("S1 target", async () => [Boolean(instance && samePath(instance.activeDrawing?.databaseFilename ?? "", options.drawing)),
    { server: status.server?.commit, plugin: instance?.pluginBuild?.commit, active: instance?.activeDrawing?.databaseFilename }]), "S1");
  const identity = await query({ code: "return new { databaseFilename = Database.Filename, fingerprintGuid = Database.FingerprintGuid };" });
  must(await step("S2 identity", async () => [samePath(identity.databaseFilename, options.drawing), identity]), "S2");
  expectedDrawing = identity;
  const dbmod = () => query({ code: 'return System.Convert.ToInt32(Application.GetSystemVariable("DBMOD"));' });
  must(await step("S2b saved drawing", async () => {
    // A plot or an undo before this run leaves the drawing marked modified, and the first write needs a clean one.
    const before = await dbmod();
    if (before !== 0) await write({ code: "return new { settle = true };" }, "save before the check");
    const after = await dbmod();
    return [after === 0, { before, after }];
  }), "S2b");
  const styles = await read("styles", { surface: NAMES.surface });
  must(await step("S3 styles and ground surface", async () => [Object.values(styles).every(Boolean), styles]), "S3");

  // --- S: test objects ------------------------------------------------------
  const handles = {};
  let end = 0;
  must(await step("S4 alignment with an arc", async () => {
    const made = await write({ skill: "create_alignment_from_pis", backup: true, params: {
      alignmentName: `${PREFIX}_Axis`, alignmentStyleName: styles.alignmentStyle, alignmentLabelSetName: styles.alignmentLabelSet,
      pis: [[1030, 1950, 0, 0, 0], [1200, 2050, 150, 0, 0], [1370, 1950, 0, 0, 0]] } }, "alignment");
    handles.alignment = made.handle;
    end = made.endStation;
    return [made.startStation === 0 && end > 350, { handle: made.handle, end, elements: made.entityCount }];
  }), "S4");
  let design = [[0, 100, 0], [80, 101, 40], [160, 104, 40], [240, 103.5, 0], [320, 105.5, 40], [end, 104.5, 0]];
  must(await step("S5 design profile", async () => {
    const made = await write({ skill: "create_design_profile_from_pvis", params: {
      alignmentHandle: handles.alignment, profileName: `${PREFIX}_Design`, profileStyleName: styles.profileStyle, profileLabelSetName: styles.profileLabelSet, pviData: design } }, "design profile");
    handles.profile = made.handle;
    const differences = profileDifferences(await read("profile", handles), design);
    return [differences.length === 0, { handle: made.handle, differences }];
  }), "S5");
  must(await step("S6 target lines", async () => {
    const made = await write({ code: code("targetLines", handles) }, "target lines");
    Object.assign(handles, { right: made.right, left: made.left, far: made.far });
    return [Boolean(made.right && made.left && made.far), made];
  }), "S6");

  // --- P: profile against ground ---------------------------------------------
  await step("P1 profile against the ground plane", async () => {
    const data = await query({ skill: "compare_profile_to_surface", params: { profileHandle: handles.profile, surfaceHandle: styles.surface, view: "rows", step: 10, limit: 200 } });
    const rows = data.rows ?? [];
    const points = await read("points", { ...handles, stations: rows.map((row) => Number(row.stationKey)).map((s) => (Number.isInteger(s) ? `${s}.0` : String(s))).join(", ") });
    const bad = rows.map((row, i) => ({ station: points[i][0], given: row.difference, expected: designHeight(design, points[i][0]) - (100 + 0.015 * (points[i][1] - 1000) + 0.02 * (points[i][2] - 2000)) }))
      .filter((row) => !near(row.given, row.expected, 0.001));
    return [data.success === true && data.status === "complete" && rows.length > 35 && bad.length === 0, { rows: rows.length, bad: bad.slice(0, 5), totals: data.totals, probe: groundElevation(1200, 2030) }];
  });
  await step("P2 fill and cut stretches", async () => {
    const data = await query({ skill: "compare_profile_to_surface", params: { profileHandle: handles.profile, surfaceHandle: styles.surface } });
    const total = data.totals?.[0] ?? {};
    const sum = total.fillLength + total.cutLength + total.levelLength + total.noGroundLength + total.betweenRunsLength;
    return [data.success === true && near(sum, end, 0.01) && data.runs?.length >= 2 && total.crossings === data.runs.filter((run) => run.endsAtCrossing).length, { total, runs: data.runs }];
  });
  await step("P3 profile against a sampled ground profile", async () => {
    const made = await write({ skill: "create_surface_profile_view", params: {
      alignmentHandle: handles.alignment, surfaceHandle: styles.surface, profileName: `${PREFIX}_Ground`, profileViewName: `${PREFIX}_View`, insertionX: 1000, insertionY: 2500,
      profileStyleName: styles.profileStyle, profileViewStyleName: styles.profileViewStyle, profileLabelSetName: styles.profileLabelSet, bandSetStyleName: styles.bandSet } }, "ground profile and view");
    handles.ground = made.profile?.handle;
    const compare = (source) => query({ skill: "compare_profile_to_surface", params: { profileHandle: handles.profile, ...source, view: "rows", limit: 200 } });
    const [bySurface, byProfile] = [await compare({ surfaceHandle: styles.surface }), await compare({ groundProfileHandle: handles.ground })];
    const surfaceRows = new Map(bySurface.rows.map((row) => [row.stationKey, row.difference]));
    // The sampled profile has chords between its own points, so on the arc it may differ a little.
    const largest = Math.max(...byProfile.rows.filter((row) => surfaceRows.has(row.stationKey)).map((row) => Math.abs(row.difference - surfaceRows.get(row.stationKey))));
    return [byProfile.success === true && byProfile.ground?.type === "Profile" && largest < 0.05, { ground: byProfile.ground, status: byProfile.status, rows: byProfile.rows.length, largest, totals: byProfile.totals }];
  });

  // --- S: corridor ------------------------------------------------------------
  let regions = [];
  let laneName;
  must(await step("S7 corridor with width and elevation targets", async () => {
    const made = await write({ code: code("corridor", { ...handles, prefix: PREFIX, splitShare: "0.5" }) }, "assembly and corridor");
    handles.corridor = made.corridor;
    regions = made.regions ?? [];
    laneName = made.laneName;
    return [Boolean(made.corridor) && regions.length === 2, made];
  }), "S7");
  const [first, second] = regions;
  const inventory = async (extra) => (await query({ skill: "corridor_region_inventory", params: { corridorHandle: handles.corridor }, ...extra }));
  const frequencies = async (extra) => Object.fromEntries((await inventory(extra)).regions.map((row) => [row.regionGuid, { ...row.frequency, built: row.builtStationCount, largest: row.largestStationSpacing }]));
  /** The settings alone, in the open drawing and in the saved file. */
  const settings = (rows) => Object.fromEntries(Object.entries(rows).map(([guid, { built, largest, ...rest }]) => [guid, rest]));
  const memoryAndFile = async () => ({ memory: settings(await frequencies()), file: settings(await frequencies({ drawingFile: options.drawing })) });
  const audit = (extra = {}) => query({ skill: "corridor_target_audit", params: { corridorHandle: handles.corridor, ...extra } });
  const setTargets = (params) => ({ skill: "set_corridor_region_targets", params: { corridorHandle: handles.corridor, ...params } });
  const same = (a, b) => JSON.stringify(a) === JSON.stringify(b);

  // --- T: targets --------------------------------------------------------------
  let slots = [];
  must(await step("T1 target slots", async () => {
    const data = await audit();
    slots = data.targetMappings ?? [];
    print("T1b frequency of the new corridor, open drawing and file", "info", await memoryAndFile());
    print("T1c section without targets", "info", await read("section", { ...handles, station: "100.0" }));
    return [data.success === true && slots.length > 0 && slots.every((slot) => slot.targetIdCount === 0),
      slots.map((slot) => `${slot.regionName} ${slot.regionSlot} ${slot.targetType} ${slot.parameterLogicalName} (${slot.parameterDisplayName}) ${slot.subassemblyName}`)];
  }), "T1");
  const slotOf = (region, type) => slots.find((slot) => slot.regionGuid === region.guid && slot.targetType === type && slot.subassemblyName === laneName);
  const width = slotOf(first, "Offset");
  const height = slotOf(first, "Elevation");
  const assigned = async () => Object.fromEntries((await audit()).targetMappings.map((slot) => [slot.mappingIndex, slot.targets.map((target) => target.handle)]));
  await step("T1d the curve rule of one region set as it already reads", async () => {
    const written = await write({ code: code("sameRule", { ...handles, region: second.guid }) }, "the same curve rule");
    return [true, { written, first: first.guid, second: second.guid, ...(await memoryAndFile()) }];
  });
  await step("T2 one width target of one region", async () => {
    const before = await assigned();
    const written = await write(setTargets({ logicalName: width.parameterLogicalName, targetType: "Offset", subassemblyName: laneName, regionGuids: [first.guid], targetHandles: [handles.right], expectedMappings: 1 }), "width target");
    const after = await assigned();
    const changed = Object.keys(after).filter((key) => !same(before[key], after[key]));
    return [written.mappingsChanged === 1 && changed.length === 1 && Number(changed[0]) === width.mappingIndex && same(after[changed[0]], [handles.right]),
      { changed, after: after[changed[0]], kept: written.otherMappingsKept, frequencyRestored: written.frequencyRestored, outOfDate: written.corridorOutOfDate }];
  });
  await step("T3 elevation target with a rebuild", async () => {
    const before = await frequencies();
    const written = await write(setTargets({ logicalName: height.parameterLogicalName, targetType: "Elevation", subassemblyName: laneName, regionGuids: [first.guid], targetHandles: [handles.right], rebuild: true }), "elevation target");
    const after = await frequencies();
    return [written.mappingsChanged === 1 && written.rebuilt === true && same(settings(before), settings(after)),
      { frequencyRestored: written.frequencyRestored, outOfDate: written.corridorOutOfDate, before, after }];
  });
  print("T3b section with targets", "info", await read("section", { ...handles, station: "100.0" }).catch((error) => String(error)));
  const offsets = () => query({ skill: "corridor_offset_check", params: { corridorHandle: handles.corridor, regionGuid: first.guid, regionSlot: width.regionSlot, expectedLogicalName: width.parameterLogicalName, edgeCode: "ETW" } });
  const heights = () => query({ skill: "corridor_elevation_check", params: { corridorHandle: handles.corridor, regionGuid: first.guid, regionSlot: height.regionSlot, expectedLogicalName: height.parameterLogicalName, edgeCode: "ETW" } });
  const brief = ({ success, error, status, inspected, counts, edgeCounts, worstDifference, worstStation, runs, rows, note, corridorOutOfDate }) =>
    ({ success, error, status, inspected, counts, edgeCounts, worstDifference, worstStation, runs, rows: rows?.slice?.(0, 6), note, corridorOutOfDate });
  await step("T4 built edge at the width target", async () => {
    const data = await offsets();
    // The region's end is also the start of the next one, so its section belongs to neither.
    return [data.success === true && (data.counts?.sharedStation ?? 0) <= 1 && data.inspected > 5
      && data.edgeCounts?.agrees === data.inspected - (data.counts?.sharedStation ?? 0), { ...brief(data), exceptions: data.exceptions, targets: data.targets }];
  });
  await step("T5 built edge at the elevation target", async () => {
    const data = await heights();
    return [data.success === true && data.inspected > 5 && (data.counts?.agrees ?? 0) >= data.inspected - 1 && !data.counts?.differs, brief(data)];
  });
  const lift = (by, touch) => write({ code: code("liftLine", { line: handles.right, corridor: handles.corridor, by, touch }) }, `3D polyline ${by} higher`);
  const rebuild = (extra = {}) => write({ skill: "rebuild_corridors", params: { corridorHandles: [handles.corridor], onlyOutOfDate: false, ...extra } }, "rebuild");
  const agrees = (data) => data.success === true && data.inspected > 5 && !data.counts?.differs && (data.counts?.agrees ?? 0) >= data.inspected - 1;
  await step("T6 target line moved, corridor not rebuilt", async () => {
    const moved = await lift("0.25", "false");
    const data = await heights();
    return [data.success === true && data.status !== "agrees" && near(Math.abs(data.worstDifference ?? 0), 0.25, 0.001), { moved, ...brief(data) }];
  });
  await step("T7 a rebuild alone", async () => {
    // First run on ebdef77: Civil 3D did not mark the corridor out of date and the rebuild changed nothing.
    const rebuilt = await rebuild();
    const data = await heights();
    return [data.success === true, { follows: agrees(data), rebuilt: rebuilt.corridors, ...brief(data) }];
  });
  const reread = await step("T7b a rebuild with the targets read again", async () => {
    const rebuilt = await rebuild({ rereadTargets: true });
    const data = await heights();
    return [agrees(data) && same((await assigned())[height.mappingIndex], [handles.right]), { rebuilt: rebuilt.corridors, ...brief(data) }];
  });
  // Whether a script that also marks the moved line itself as changed is enough, and what else helps if T7b failed.
  for (const method of reread ? ["line"] : ["line", "axis", "station"]) {
    await step(`T7c line moved, then: ${method}`, async () => {
      const moved = await lift("0.1", String(method === "line"));
      const renewed = method === "line" ? null : await write({ code: code("renew", { ...handles, method }) }, method);
      const rebuilt = await rebuild();
      const data = await heights();
      if (reread && !agrees(data)) await rebuild({ rereadTargets: true });
      return [data.success === true, { follows: agrees(data), moved, renewed, rebuilt: rebuilt.corridors, ...brief(data) }];
    });
  }
  await step("T8 two targets with options", async () => {
    const written = await write(setTargets({ logicalName: width.parameterLogicalName, targetType: "Offset", subassemblyName: laneName, regionNamePattern: "Sec*", targetHandles: [handles.right, handles.far],
      targetToOption: "Farthest", useSameSideTarget: "true" }), "two width targets");
    const slot = (await audit()).targetMappings.find((item) => item.regionGuid === second.guid && item.targetType === "Offset" && item.subassemblyName === laneName);
    return [written.mappingsChanged === 1 && slot?.targetIdCount === 2 && slot.targetToOption === "Farthest" && slot.useSameSideTarget === true, slot];
  });
  await step("T9 projected targets", async () => {
    const added = await write(setTargets({ mode: "add", logicalName: width.parameterLogicalName, targetType: "Offset", subassemblyName: laneName, regionGuids: [first.guid], targetHandles: [handles.far] }), "a target outside the region");
    const data = await audit({ projectTargets: true });
    const row = data.targetMappings.find((slot) => slot.mappingIndex === width.mappingIndex);
    const [inside, outside] = [handles.right, handles.far].map((handle) => row?.targets.find((target) => target.handle === handle)?.projection);
    return [added.mappingsChanged === 1 && row?.warningCodes.includes("TARGET_OUTSIDE_REGION") && inside?.spansRegion === true && outside?.reachesRegion === false
      && near(inside.fromStation, 0, 1e-6) && near(inside.minOffset, 4, 0.05) && near(outside.fromStation, end * 0.75 - 5, 0.5), { warnings: data.warningCounts, inside, outside }];
  });
  await step("T10 remove and clear", async () => {
    const removed = await write(setTargets({ mode: "remove", logicalName: width.parameterLogicalName, targetType: "Offset", subassemblyName: laneName, regionGuids: [first.guid], targetHandles: [handles.far] }), "remove the outer target");
    const cleared = await write(setTargets({ mode: "clear", logicalName: width.parameterLogicalName, targetType: "Offset", subassemblyName: laneName, regionGuids: [second.guid] }), "clear the second region");
    const after = await assigned();
    const left = Object.values(after).flat();
    return [removed.mappingsChanged === 1 && cleared.mappingsChanged === 1 && same(after[width.mappingIndex], [handles.right]) && left.length === 2, { after }];
  });
  await step("T11 refusals", async () => {
    const before = await assigned();
    const rows = [
      await refused(setTargets({ logicalName: width.parameterLogicalName, targetType: "Offset", regionNamePattern: "*", targetHandles: [handles.profile] }), /./, "profile as a width target"),
      await refused(setTargets({ logicalName: width.parameterLogicalName, targetType: "Offset", regionNamePattern: "*", targetHandles: [handles.right], expectedMappings: 1 }), /expect|match/i, "more slots than expected"),
      await refused(setTargets({ logicalName: "NoSuchTarget", regionNamePattern: "*", targetHandles: [handles.right] }), /./, "unknown slot"),
    ];
    return [rows.every((item) => item.ok) && same(before, await assigned()), rows];
  });

  await step("T12 a preview leaves the targets and the built corridor", async () => {
    const before = { targets: await assigned(), section: await read("section", { ...handles, station: "100.0" }) };
    const frequency = await memoryAndFile();
    const reply = await execute({ ...setTargets({ mode: "clear", logicalName: height.parameterLogicalName, targetType: "Elevation", subassemblyName: laneName, regionGuids: [first.guid], rebuild: true }), preview: true, description: "Profile and region check: targets (preview)" });
    const planned = payload(reply);
    const after = { targets: await assigned(), section: await read("section", { ...handles, station: "100.0" }) };
    // The curve rule is only reported: the first run showed another one after a rollback than before it.
    return [planned.mappingsChanged === 1 && reply.receipt?.changes?.rolledBack === true && same(before, after), { frequency: { before: frequency, after: await memoryAndFile() }, section: after.section }];
  });

  // --- F: frequency ------------------------------------------------------------
  const setFrequency = (params) => ({ skill: "set_corridor_region_frequency", params: { corridorHandle: handles.corridor, ...params } });
  await step("F1 the curve rule of every region is in the file", async () => {
    const before = await memoryAndFile();
    const written = await write(setFrequency({ regionNamePattern: "*", curveRule: "curvature", midOrdinate: 0.15 }), "curve rule of every region");
    const after = await memoryAndFile();
    return [written.regionsChanged === 2 && same(after.memory, after.file) && regions.every((region) => after.file[region.guid].curveOption === "CurveByCurvature" && near(after.file[region.guid].midOrdinateAlongCurves, 0.15, 1e-9)),
      { writtenBack: written.settingsWrittenBack, before, after }];
  });
  await step("F2 spacing of one region with a rebuild", async () => {
    const before = await frequencies();
    const written = await write(setFrequency({ regionGuids: [first.guid], alongTangents: 10, alongCurves: 5, alongProfileCurves: 4, curveRule: "increment",
      atPoints: [["horizontalGeometry", true], ["profileHighLow", true]], rebuild: true }), "frequency of the first region");
    const after = await frequencies();
    const now = after[first.guid];
    return [written.regionsChanged === 1 && now.tangents === 10 && now.curves === 5 && now.profileCurves === 4 && now.curveOption === "CurveAtIncrement" && now.atHorizontalGeometryPoints === true
      && now.atProfileHighLowPoints === true && now.largest <= 10.001 && now.built > before[first.guid].built && same(before[second.guid], after[second.guid]),
      { writtenBack: written.settingsWrittenBack, before, after }];
  });
  await step("F2b the same in the saved file", async () => {
    const both = await memoryAndFile();
    return [same(both.memory, both.file) && both.file[first.guid].tangents === 10, both];
  });
  await step("F2c a preview leaves the frequency", async () => {
    const before = await memoryAndFile();
    const reply = await execute({ ...setFrequency({ regionNamePattern: "*", alongTangents: 7, curveRule: "both", midOrdinate: 0.07, rebuild: true }), preview: true, description: "Profile and region check: frequency (preview)" });
    const planned = payload(reply);
    const after = await memoryAndFile();
    return [planned.regionsChanged === 2 && reply.receipt?.changes?.rolledBack === true && same(before, after), { changes: planned.regions, before, after }];
  });
  await step("F3 the same again changes nothing", async () => {
    const reply = await execute(setFrequency({ regionGuids: [first.guid], alongTangents: 10, alongCurves: 5 }));
    return [reply.data?.success !== true || reply.data.regionsChanged === 0, reply.data ?? reply.error];
  });
  await step("F4 curvature rule on every region", async () => {
    const written = await write(setFrequency({ regionNamePattern: "*", curveRule: "curvature", midOrdinate: 0.05, rebuild: true }), "curvature rule");
    const { memory: after, file } = await memoryAndFile();
    return [written.regionsChanged === 2 && regions.every((region) => after[region.guid].curveOption === "CurveByCurvature" && near(after[region.guid].midOrdinateAlongCurves, 0.05, 1e-9))
      && after[first.guid].tangents === 10 && same(after, file), { writtenBack: written.settingsWrittenBack, after }];
  });

  // --- E: profile edits ----------------------------------------------------------
  const edit = (params, extra = {}) => ({ skill: "edit_design_profile_pvis", params: { profileHandle: handles.profile, expectedAlignmentHandle: handles.alignment, ...params }, ...extra });
  const active = () => read("profile", handles);
  const wholeEdit = { raiseBy: 0.1, raiseFrom: 160, raiseTo: 240, movePvis: [[80, 85, 101.2]], addPvis: [[280, 104.3, 20]], setCurves: [[240, 30]] };
  const byLength = [[0, 100, 0], [85, 101.2, 40], [160, 104.1, 40], [240, 103.6, 30], [280, 104.3, 20], [320, 105.5, 40], [end, 104.5, 0]];
  await step("E1 preview keeps the profile", async () => {
    const reply = await execute(edit(wholeEdit, { preview: true, description: "Profile and region check: edit (preview)" }));
    const data = payload(reply);
    const differences = profileDifferences(await active(), design);
    return [data.success === true && reply.receipt?.changes?.rolledBack === true && differences.length === 0, { changes: data.changes?.length, heightChange: data.heightChange, differences, leftTypes: reply.receipt?.changes?.leftTypes }];
  });
  const checked = async (id, params, expected, description, more = () => [true, {}]) => step(id, async () => {
    const written = await write(edit(params), description);
    const present = await active();
    const now = profileDifferences(present, expected);
    const saved = profileDifferences(await read("profile", handles, { drawingFile: options.drawing }), expected);
    const [ok, detail] = await more(written);
    // A failed step leaves its real layout, so that the next step is judged on its own.
    design = now.length === 0 ? expected : present.pvis;
    return [now.length === 0 && saved.length === 0 && ok, { differences: now, saved, heightChange: written.heightChange, range: written.range, corridors: written.corridorsToRebuild, simple: written.pviDataForCheck, ...detail }];
  });
  await checked("E2 raise, move, add and set a curve in one call", wholeEdit, byLength, "profile edit by length", async (written) => {
    const check = await query({ skill: "profile_design_check", params: { profileHandle: handles.profile, pviData: written.pviData.map((row) => [row.station, row.elevation, row.curveLength]) } });
    return [written.corridorsToRebuild?.some((item) => item.handle === handles.corridor) && check.status === "verified" && check.differences === 0, { designCheck: { status: check.status, issues: check.issues } }];
  });
  await step("E3 the corridor follows after its rebuild", async () => {
    const before = await read("crown", handles);
    await write({ skill: "rebuild_corridors", params: { corridorHandles: [handles.corridor], onlyOutOfDate: false } }, "rebuild after the profile edit");
    const after = await read("crown", handles);
    return [after.checkedStations > 20 && near(after.worst, 0, 0.001), { before, after }];
  });
  const lengthByK = (next) => 20 * Math.abs(((next - 101.2) / 75 - 1.2 / 85) * 100);
  await checked("E4 a curve by K", { setCurves: [[85, 20]], curveMode: "k" }, byLength.map((row) => (row[0] === 85 ? [85, 101.2, lengthByK(104.1)] : row)), "curve by K");
  await checked("E5 a neighbour moves, the curve by K keeps K", { movePvis: [[160, 160, 104.3]] },
    byLength.map((row) => (row[0] === 85 ? [85, 101.2, lengthByK(104.3)] : row[0] === 160 ? [160, 104.3, 40] : row)), "neighbour of a curve by K");
  await checked("E6 remove a PVI with its curve", { removeStations: [280] },
    design.filter((row) => row[0] !== 280), "remove a PVI");
  const touching = [[0, 100, 0], [85, 101.2, 50], [160, 104, 100], [250, 103.6, 80], [330, 105.5, 80], [end, 104.5, 0]];
  await checked("E7 a complete layout with touching curves", { pviData: touching }, touching, "touching curves");
  await checked("E8 lower everything with touching curves", { raiseBy: -0.05 }, touching.map((row) => [row[0], round3(row[1] - 0.05), row[2]]), "lower the whole profile");
  await step("E9 refusals", async () => {
    const rows = [
      await refused(edit({ removeStations: [0] }), /first|last/i, "remove the first PVI"),
      await refused(edit({ addPvis: [[90, 102, 0]] }), /curve/i, "a PVI inside a curve"),
      await refused(edit({ movePvis: [[85, 170, 102]] }), /./, "a PVI past its neighbour"),
      await refused(edit({ setCurves: [[160, 140]] }), /./, "a curve that does not fit"),
      await refused(edit({ movePvis: [[86, 90, 102]] }), /./, "a station without a PVI"),
    ];
    const differences = profileDifferences(await active(), design);
    return [rows.every((row) => row.ok) && differences.length === 0, { rows, differences }];
  });
  // Random complete layouts from the present one, half of them with touching curves. The recipe reads its own result back and throws when it differs.
  if (options.previews > 0) await step(`E10 previews of ${options.previews} random layouts`, async () => {
    let seed = 20261224;
    const random = () => { seed = (seed + 0x6d2b79f5) | 0; let t = Math.imul(seed ^ (seed >>> 15), 1 | seed); t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t; return ((t ^ (t >>> 14)) >>> 0) / 4294967296; };
    const problems = [];
    let curves = 0;
    for (let round = 0; round < options.previews; round++) {
      const stations = [0];
      for (let next = round3(25 + 60 * random()); next < end - 25; next = round3(next + 25 + 60 * random())) stations.push(next);
      stations.push(end);
      const heightsAt = stations.map(() => round3(100 + 6 * random()));
      // The curves of two neighbours meet at a point between them (touching), or leave a gap.
      const meet = stations.slice(1).map((station, i) => round3(stations[i] + (station - stations[i]) * (0.3 + 0.4 * random())));
      const reach = stations.map((station, i) => (i === 0 || i === stations.length - 1 ? 0 : Math.min(station - meet[i - 1], meet[i] - station)));
      const layout = stations.map((station, i) => [station, heightsAt[i], i === 0 || i === stations.length - 1 || random() < 0.2 ? 0 : 2 * reach[i] * (round % 2 === 0 ? 1 : 0.7)]);
      curves += layout.filter((row) => row[2] > 0).length;
      const reply = await execute(edit({ pviData: layout }, { preview: true, description: "Profile and region check: random layout (preview)" }));
      if (reply.isError || reply.data?.success !== true || reply.receipt?.changes?.rolledBack !== true)
        problems.push({ round, layout, reply: reply.isError ? reply.error?.message : reply.data?.error ?? reply.receipt?.changes });
    }
    const differences = profileDifferences(await active(), design);
    return [problems.length === 0 && differences.length === 0, { layouts: options.previews, curves, problems: problems.slice(0, 5), problemCount: problems.length, differences }];
  });

  // --- I: leftovers ------------------------------------------------------------
  await step("I1 doubled baseline and leftover region", async () => {
    const made = await write({ code: code("leftovers", { ...handles, prefix: PREFIX }) }, "corridor with leftovers");
    const data = await query({ skill: "corridor_region_inventory", params: { corridorHandle: made.corridor } });
    const kinds = data.findings.map((item) => item.finding);
    const clean = await inventory();
    return [kinds.includes("DUPLICATE_BASELINE") && data.findings.some((item) => item.finding === "ZERO_LENGTH_REGION" && item.regionGuid === made.leftover)
      && !clean.findings.some((item) => ["DUPLICATE_BASELINE", "ZERO_LENGTH_REGION"].includes(item.finding)), { made, findings: data.findings, cleanCorridor: clean.findings }];
  });

  const left = await dbmod();
  print("Z1 DBMOD at the end", left === 0 ? "pass" : "info", { dbmod: left });
} catch (error) {
  print("stop", "fail", String(error?.message ?? error));
} finally {
  await client.close().catch(() => {});
  const report = path.join(options.out, "profile-and-region-edits.json");
  fs.writeFileSync(report, JSON.stringify({ stamp: STAMP, drawing: options.drawing, port: options.port, cases }, null, 2));
  const count = (result) => cases.filter((item) => item.result === result).length;
  console.log(`${count("pass")} passed, ${count("fail")} failed, ${count("info")} for information. Report: ${report}`);
}
process.exit(cases.some((item) => item.result === "fail") ? 1 : 0);
