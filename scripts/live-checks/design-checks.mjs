#!/usr/bin/env node
// Live check of the recipes that check a design and hand it over: superelevation_audit,
// compare_with_template, as_built_check and export_landxml, through this checkout's built server,
// in a throwaway drawing that the live smoke test made (it needs the smoke test's ground surface).
//
//   npm run build
//   node scripts/live-checks/design-checks.mjs --port <port> --drawing <mcp_smoke*.dwg> [--out <folder>] [--template <dwt>]
//   node scripts/live-checks/design-checks.mjs --bodies <folder>   (only writes the C# bodies, for a compile check)
//
// It needs no plugin change: the recipes are part of the server. It makes its own objects, all named
// MCP_Check_<time>, saves them in the throwaway drawing and changes one label style, one surface style
// and nothing else that was there. Copies of the drawing and the LandXML files go to the output folder.
//
//   S  an alignment with an arc between two spirals, a design profile, an offset alignment
//   E  superelevation_audit without superelevation, then against slopes set at known stations and
//      against lanes built from them in a corridor
//   T  compare_with_template: against a copy of the drawing (no difference), after known changes
//      (exactly those), and against the template that Civil 3D ships (counts and time only)
//   B  as_built_check: points, blocks and COGO points with known deviations from the ground plane,
//      in this drawing and from a saved copy of it, on an alignment and with tolerances
//   X  as_built_check on that copy attached as an xref, then unloaded; it stays unloaded in the drawing
//   L  export_landxml: the file is worked out again here and compared with PointLocation and
//      ElevationAt, its surface is read back by Civil 3D's own LandXML import in a preview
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
const PREFIX = `MCP_Check_${STAMP}`;

function parseArguments(argv) {
  const options = {};
  for (let index = 0; index < argv.length; index += 2) {
    const key = argv[index];
    const value = argv[index + 1];
    if (key === "--port") options.port = Number(value);
    else if (key === "--drawing") options.drawing = value;
    else if (key === "--out") options.out = value;
    else if (key === "--template") options.template = value;
    else if (key === "--bodies") options.bodies = value;
    else throw new Error(`Unknown option ${key}`);
  }
  if (options.bodies) return options;
  if (!Number.isInteger(options.port)) throw new Error("--port is required.");
  if (!options.drawing || !isFixturePath(options.drawing)) throw new Error("--drawing must be a mcp_smoke*.dwg file.");
  options.out ??= path.join(os.tmpdir(), "c3dmcp-design-checks", STAMP);
  return options;
}

// ---------------------------------------------------------------------------
// C# bodies. The first item is the kind of call the body is sent as.

const ID = `ObjectId Id(string handle) => Database.GetObjectId(false, new Handle(System.Convert.ToInt64(handle, 16)), 0);
`;
/** Puts the values in place of $name; a longer name goes first. */
const fill = (text, values) => Object.entries(values).sort(([a], [b]) => b.length - a.length)
  .reduce((body, [name, value]) => body.replaceAll(`$${name}`, String(value)), text);

const BODIES = {
  styles: ["query", `string First(IEnumerable<ObjectId> ids) => ids.Select(id => Transaction.GetObject(id, OpenMode.ForRead)).OfType<Autodesk.Civil.DatabaseServices.Styles.StyleBase>().Select(s => s.Name).FirstOrDefault();
var styles = CivilDoc.Styles;
return new
{
    alignmentStyle = First(styles.AlignmentStyles.Cast<ObjectId>()), alignmentLabelSet = First(styles.LabelSetStyles.AlignmentLabelSetStyles.Cast<ObjectId>()),
    profileStyle = First(styles.ProfileStyles.Cast<ObjectId>()), profileLabelSet = First(styles.LabelSetStyles.ProfileLabelSetStyles.Cast<ObjectId>()),
    surface = CivilDoc.GetSurfaceIds().Cast<ObjectId>().Select(id => (Autodesk.Civil.DatabaseServices.Surface)Transaction.GetObject(id, OpenMode.ForRead))
        .Where(s => s.Name == "$surface").Select(s => s.Handle.ToString()).FirstOrDefault()
};`],

  // What an alignment holds before and after: types, stations and raw slopes without a recipe.
  slopes: ["query", `${ID}var axis = (Alignment)Transaction.GetObject(Id("$alignment"), OpenMode.ForRead);
var rows = new List<object>();
foreach (SuperelevationCriticalStation item in axis.SuperelevationCriticalStations)
{
    object Slope(SuperelevationCrossSegmentType type) { try { return item.GetSlope(type); } catch (System.Exception ex) when (ex is not OperationCanceledException) { return ex.GetType().Name; } }
    rows.Add(new { station = item.Station, type = item.StationType.ToString(), left = Slope(SuperelevationCrossSegmentType.LeftOutLaneCrossSlope), right = Slope(SuperelevationCrossSegmentType.RightOutLaneCrossSlope) });
}
var parts = new List<object>();
for (var i = 0; i < axis.Entities.Count; i++)
{
    var entity = axis.Entities.GetEntityByOrder(i);
    for (var j = 0; j < entity.SubEntityCount; j++)
    {
        var part = entity[j];
        var spiral = part as AlignmentSubEntitySpiral;
        parts.Add(new { type = part.SubEntityType.ToString(), from = part.StartStation, to = part.EndStation,
            spiral = spiral == null ? null : new { definition = spiral.SpiralDefinition.ToString(), curve = spiral.CurveType.ToString(), spiral.Compound,
                radiusIn = spiral.RadiusIn.ToString(System.Globalization.CultureInfo.InvariantCulture), radiusOut = spiral.RadiusOut.ToString(System.Globalization.CultureInfo.InvariantCulture) } });
    }
}
// The unit of a slope: the API help does not say it, but the setting beside it shows -2 % as a number.
object setting = null;
try { setting = CivilDoc.Settings.GetSettings<Autodesk.Civil.Settings.SettingsAlignment>().SuperelevationOptions.NormalLaneSlope.Value; }
catch (System.Exception ex) when (ex is not OperationCanceledException) { setting = ex.GetType().Name; }
return new { normalLaneSlopeSetting = setting, type = axis.SuperelevationType.ToString(), curves = axis.SuperelevationCurves.Count, rows, parts };`],

  // Slopes at known stations, as ratios. Each step says what happened, because the API gives little help.
  // The curve of the bend is there already. A station type that its region does not take is added as a manual one.
  superelevation: ["write", `${ID}var axis = (Alignment)Transaction.GetObject(Id("$alignment"), OpenMode.ForWrite);
var log = new List<string>();
void Try(string what, Action action) { try { action(); log.Add(what + ": ok"); } catch (System.Exception ex) when (ex is not OperationCanceledException) { log.Add(what + ": " + ex.GetType().Name + " " + ex.Message); } }
foreach (var (station, type, region, left, right) in new (double, SuperelevationCriticalStationType, SuperelevationAttainmentRegionType, double, double)[] { $rows })
{
    Try("add " + station, () => axis.SuperelevationCriticalStations.Add(station, type, region));
    if (!axis.SuperelevationCriticalStations.IsCriticalStation(station, 0.001))
        Try("add manual " + station, () => axis.SuperelevationCriticalStations.Add(station, SuperelevationCriticalStationType.Manual, region));
    Try("slopes " + station, () =>
    {
        var item = axis.SuperelevationCriticalStations.GetCriticalStationAt(station, 0.001);
        item.SetSlope(SuperelevationCrossSegmentType.LeftOutLaneCrossSlope, left);
        item.SetSlope(SuperelevationCrossSegmentType.RightOutLaneCrossSlope, right);
    });
}
return log;`],

  // The unit of a slope from outside the superelevation API: a stock lane that takes the outside lane
  // slope of the alignment, built in a corridor. Slopes from the points of each section, as rise over run.
  // The first of these lanes that Civil 3D has in its catalogues and that follows the alignment is used.
  builtLanes: ["write", `${ID}var tried = new List<object>();
var n = 0;
foreach (var className in new[] { "Subassembly.LaneOutsideSuperMultiLayer", "Subassembly.LaneOutsideSuperWithWidening", "Subassembly.LaneSuperelevationAOR" })
{
    n++;
    var place = new Point3d(900, 2430 + 20 * n, 0);
    var assemblyId = CivilDoc.AssemblyCollection.Add("$prefix_Lanes" + n, AssemblyType.UndividedCrownedRoad, place);
    var assembly = (Assembly)Transaction.GetObject(assemblyId, OpenMode.ForWrite);
    ObjectId laneId;
    try { laneId = CivilDoc.SubassemblyCollection.ImportStockSubassembly("$prefix_RightLane" + n, className, place); }
    catch (ArgumentException ex) { tried.Add(new { className, error = ex.Message, parameters = (object)null }); continue; }
    // LaneSuperelevationAOR is told which slope to take; the others follow their side.
    var parameters = new List<string>();
    void TakeOutsideLane(ObjectId id, string side)
    {
        if (className != "Subassembly.LaneSuperelevationAOR") return;
        var lane = (Autodesk.Civil.DatabaseServices.Subassembly)Transaction.GetObject(id, OpenMode.ForWrite);
        foreach (var p in lane.ParamsLong)
        {
            var names = new List<string>();
            try
            {
                for (uint i = 0; i < p.EnumCount(); i++)
                {
                    string name = null, shown = null;
                    var value = 0;
                    p.GetEnumData(i, ref name, ref shown, ref value);
                    names.Add(name + "=" + value);
                    if (name.Contains(side, StringComparison.OrdinalIgnoreCase) && name.Contains("out", StringComparison.OrdinalIgnoreCase)) p.Value = value;
                }
            }
            catch (System.Exception ex) when (ex is not OperationCanceledException) { names.Add(ex.GetType().Name); }
            parameters.Add(side + " " + p.Key + " = " + p.Value + " (" + string.Join(", ", names) + ")");
        }
    }
    ((Autodesk.Civil.DatabaseServices.Subassembly)Transaction.GetObject(laneId, OpenMode.ForWrite)).Side = SubassemblySideType.Right;
    assembly.AddSubassembly(laneId);
    TakeOutsideLane(laneId, "right");
    foreach (ObjectId id in assembly.MirrorSubassembly(laneId).GetSubassemblyIds())
    {
        ((Autodesk.Civil.DatabaseServices.Subassembly)Transaction.GetObject(id, OpenMode.ForWrite)).Name = "$prefix_LeftLane" + n;
        TakeOutsideLane(id, "left");
    }
    var corridor = (Corridor)Transaction.GetObject(CivilDoc.CorridorCollection.Add("$prefix_Lanes" + n, "Axis", Id("$alignment"), Id("$profile"), "Whole", assemblyId), OpenMode.ForWrite);
    corridor.Rebuild();
    var baseline = corridor.Baselines[0];
    var rows = new List<(double station, double left, double right, double width)>();
    foreach (var station in baseline.SortedStations().Distinct())
    {
        var tops = baseline.GetAppliedAssemblyAtStation(station).Points.Cast<CalculatedPoint>()
            .GroupBy(p => Math.Round(p.StationOffsetElevationToBaseline.Y, 3)).Select(g => (offset: g.Key, z: g.Max(p => p.XYZ.Z))).OrderBy(t => t.offset).ToList();
        if (tops.Count < 3) continue;
        var (left, middle, right) = (tops[0], tops.OrderBy(t => Math.Abs(t.offset)).First(), tops[tops.Count - 1]);
        rows.Add((station, (left.z - middle.z) / (middle.offset - left.offset), (right.z - middle.z) / (right.offset - middle.offset), right.offset - left.offset));
    }
    var follows = rows.Any(r => Math.Abs(r.left - r.right) > 1e-6);
    tried.Add(new { className, error = follows ? null : "The lanes do not follow the superelevation.", parameters });
    if (follows) return new { className, tried, sections = rows.Select(r => new { r.station, r.left, r.right, r.width }).ToList() };
}
return new { className = (string)null, tried, sections = (object)null };`],

  layer: ["write", `var layers = (LayerTable)Transaction.GetObject(Database.LayerTableId, OpenMode.ForWrite);
var layer = new LayerTableRecord { Name = "$prefix_Known", Color = Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci, 1) };
layers.Add(layer);
Transaction.AddNewlyCreatedDBObject(layer, true);
return layer.Handle.ToString();`],

  // One change in each part that the comparison must find, and nothing else.
  changes: ["write", `var layers = (LayerTable)Transaction.GetObject(Database.LayerTableId, OpenMode.ForWrite);
var known = (LayerTableRecord)Transaction.GetObject(layers["$prefix_Known"], OpenMode.ForWrite);
known.Color = Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci, 3);
known.LineWeight = LineWeight.LineWeight050;
var extra = new LayerTableRecord { Name = "$prefix_Extra" };
layers.Add(extra);
Transaction.AddNewlyCreatedDBObject(extra, true);
var space = (BlockTableRecord)Transaction.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(Database), OpenMode.ForWrite);
var line = new Line(new Point3d(900, 1900, 0), new Point3d(910, 1900, 0)) { Layer = "$prefix_Extra" };
space.AppendEntity(line);
Transaction.AddNewlyCreatedDBObject(line, true);
var surfaceStyle = (Autodesk.Civil.DatabaseServices.Styles.SurfaceStyle)Transaction.GetObject(CivilDoc.Styles.SurfaceStyles[0], OpenMode.ForWrite);
var display = surfaceStyle.GetDisplayStylePlan(Autodesk.Civil.DatabaseServices.Styles.SurfaceDisplayStyleType.MajorContour);
display.Color = Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci, (short)(display.Color.ColorIndex == 6 ? 5 : 6));
var newStyle = CivilDoc.Styles.AlignmentStyles.Add("$prefix_Style");
string labelStyle = null, component = null;
foreach (ObjectId id in CivilDoc.Styles.LabelStyles.AlignmentLabelStyles.MajorStationLabelStyles)
{
    var style = (Autodesk.Civil.DatabaseServices.Styles.LabelStyle)Transaction.GetObject(id, OpenMode.ForWrite);
    var texts = style.GetComponents(Autodesk.Civil.DatabaseServices.Styles.LabelStyleComponentType.Text);
    if (texts.Count == 0) continue;
    var text = (Autodesk.Civil.DatabaseServices.Styles.LabelStyleTextComponent)Transaction.GetObject(texts[0], OpenMode.ForWrite);
    text.Text.Height.Value = text.Text.Height.Value * 2;
    labelStyle = style.Name;
    component = text.Name;
    break;
}
return new { surfaceStyle = surfaceStyle.Name, labelStyle, component };`],

  // Points on the ground plane plus a known height, at known stations and offsets.
  survey: ["write", `${ID}var axis = (Alignment)Transaction.GetObject(Id("$alignment"), OpenMode.ForRead);
var layers = (LayerTable)Transaction.GetObject(Database.LayerTableId, OpenMode.ForWrite);
var layer = new LayerTableRecord { Name = "$prefix_Survey" };
layers.Add(layer);
Transaction.AddNewlyCreatedDBObject(layer, true);
var blocks = (BlockTable)Transaction.GetObject(Database.BlockTableId, OpenMode.ForWrite);
var mark = new BlockTableRecord { Name = "$prefix_Mark" };
var markId = blocks.Add(mark);
Transaction.AddNewlyCreatedDBObject(mark, true);
foreach (var tag in new[] { "CODE", "HEIGHT" })
{
    var definition = new AttributeDefinition { Tag = tag, Prompt = tag, TextString = "", Height = 0.5, Position = Point3d.Origin };
    mark.AppendEntity(definition);
    Transaction.AddNewlyCreatedDBObject(definition, true);
}
var space = (BlockTableRecord)Transaction.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(Database), OpenMode.ForWrite);
var places = new List<object>();
Point3d At(double station, double offset, double lift)
{
    double x = 0, y = 0;
    axis.PointLocation(station, offset, ref x, ref y);
    return new Point3d(x, y, 100 + 0.015 * (x - 1000) + 0.02 * (y - 2000) + lift);
}
foreach (var (station, offset, lift) in new (double, double, double)[] { $points })
{
    var point = new DBPoint(At(station, offset, lift)) { Layer = "$prefix_Survey" };
    space.AppendEntity(point);
    Transaction.AddNewlyCreatedDBObject(point, true);
    places.Add(new { kind = "point", handle = point.Handle.ToString(), point.Position.X, point.Position.Y, point.Position.Z });
}
foreach (var (station, offset, lift) in new (double, double, double)[] { $marks })
{
    var at = At(station, offset, lift);
    var block = new BlockReference(new Point3d(at.X, at.Y, 0), markId) { Layer = "$prefix_Survey" };
    space.AppendEntity(block);
    Transaction.AddNewlyCreatedDBObject(block, true);
    foreach (ObjectId id in mark)
    {
        var definition = (AttributeDefinition)Transaction.GetObject(id, OpenMode.ForRead);
        var attribute = new AttributeReference();
        attribute.SetAttributeFromBlock(definition, block.BlockTransform);
        attribute.TextString = definition.Tag == "CODE" ? "EDGE" : at.Z.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture).Replace('.', ',');
        block.AttributeCollection.AppendAttribute(attribute);
        Transaction.AddNewlyCreatedDBObject(attribute, true);
    }
    places.Add(new { kind = "mark", handle = block.Handle.ToString(), at.X, at.Y, at.Z });
}
return places;`],

  // A saved copy of this drawing, moved along the ground plane: 10 m in X and 0.15 m up.
  attach: ["write", `var id = Database.AttachXref(@"$file", "$prefix_Xref");
var space = (BlockTableRecord)Transaction.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(Database), OpenMode.ForWrite);
var block = new BlockReference(new Point3d(10, 0, 0.15), id);
space.AppendEntity(block);
Transaction.AddNewlyCreatedDBObject(block, true);
var record = (BlockTableRecord)Transaction.GetObject(id, OpenMode.ForRead);
return new { record.Name, handle = record.Handle.ToString(), status = record.XrefStatus.ToString(), record.IsResolved };`],

  unload: ["write", `${ID}var id = Id("$xref");
Database.UnloadXrefs(new ObjectIdCollection { id });
var record = (BlockTableRecord)Transaction.GetObject(id, OpenMode.ForRead);
return new { status = record.XrefStatus.ToString(), record.IsResolved, record.IsUnloaded };`],

  group: ["write", `var id = CivilDoc.PointGroups.Add("$prefix_Group");
var group = (PointGroup)Transaction.GetObject(id, OpenMode.ForWrite);
group.SetQuery(new StandardPointGroupQuery { IncludeRawDescriptions = "$prefix_Code" });
group.Update();
return new { group.Name, numbers = group.GetPointNumbers().Select(n => (long)n).ToArray(), group.IsOutOfDate };`],

  stations: ["query", `${ID}var axis = (Alignment)Transaction.GetObject(Id("$alignment"), OpenMode.ForRead);
var profile = "$profile" == "" ? null : (Profile)Transaction.GetObject(Id("$profile" == "" ? "0" : "$profile"), OpenMode.ForRead);
var rows = new List<double[]>();
for (var i = 0; i <= $count; i++)
{
    var station = Math.Min(axis.StartingStation + (axis.EndingStation - axis.StartingStation) * i / $count, axis.EndingStation);
    double x = 0, y = 0;
    axis.PointLocation(station, 0, ref x, ref y);
    double z = 0;
    if (profile != null) z = profile.ElevationAt(Math.Min(Math.Max(station, profile.StartingStation), profile.EndingStation));
    rows.Add(new[] { station, x, y, z });
}
return new { start = axis.StartingStation, length = axis.Length, rows };`],

  terrain: ["query", `${ID}var tin = (TinSurface)Transaction.GetObject(Id("$surface"), OpenMode.ForRead);
return new { triangles = tin.GetTriangles(false).Count, vertices = tin.Vertices.Count, area = tin.GetTerrainProperties().SurfaceArea2D };`],

  // Civil 3D's own LandXML import of the exported surface. Sent as a preview, so nothing stays.
  importSurface: ["write", `var id = TinSurface.CreateFromLandXML(Database, "$prefix_Import", @"$file", "$surfaceName");
var tin = (TinSurface)Transaction.GetObject(id, OpenMode.ForWrite);
var levels = new List<object>();
foreach (var (x, y) in new (double, double)[] { $places }) levels.Add(new[] { x, y, tin.FindElevationAtXY(x, y) });
return new { name = tin.Name, triangles = tin.GetTriangles(false).Count, vertices = tin.Vertices.Count, area = tin.GetTerrainProperties().SurfaceArea2D, levels };`],
};

const options = parseArguments(process.argv.slice(2));
if (options.bodies) {
  fs.mkdirSync(options.bodies, { recursive: true });
  const sample = { xref: "1F", alignment: "1F", profile: "1F", surface: "1F", surfaceName: "X", prefix: "X", count: "10", file: "C:\\x.xml",
    rows: "(1.0, SuperelevationCriticalStationType.Manual, SuperelevationAttainmentRegionType.BeginingAttainmentRegion, 0.1, 0.1)", points: "(1.0, 2.0, 0.1)", marks: "(1.0, 2.0, 0.1)", places: "(1.0, 2.0)" };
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
  console.log(`${result.toUpperCase()} ${id}: ${JSON.stringify(detail)?.slice(0, 1800)}`);
};

const client = new Client({ name: "civil3d-mcp-design-check", version: "1.0.0" });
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
const code = (name, values = {}) => fill(BODIES[name][1], { prefix: PREFIX, ...values });
const read = (name, values) => query({ code: code(name, values) });
const recipe = (skill, params) => query({ skill, params });
const dbmod = async () => query({ code: 'return System.Convert.ToInt32(Application.GetSystemVariable("DBMOD"));' });

/** A write that must be committed and saved; its result. */
async function write(args, description) {
  const reply = await call("civil3d_execute", { expectedDrawing, changeItems: 10, ...args, saveDrawing: true, description: `Design check: ${description}` });
  const data = payload(reply);
  if (reply.receipt?.committed !== true || reply.receipt?.saved !== true || data?.success === false)
    throw new Error(`${description}: not written: ${JSON.stringify({ data, receipt: reply.receipt }).slice(0, 1200)}`);
  return data;
}

const failed = [];
/** One step: `run` returns [pass, detail]; an error with a known outcome fails the step only. */
async function step(id, run) {
  try {
    const [pass, detail] = await run();
    print(id, pass ? "pass" : "fail", detail);
    if (!pass) failed.push(id);
    return pass;
  } catch (error) {
    if (error instanceof StopRun) throw error;
    print(id, "fail", String(error?.message ?? error));
    failed.push(id);
    return false;
  }
}
const must = (pass, id) => { if (!pass) throw new StopRun(`${id} failed; the rest needs it.`); };

// ---------------------------------------------------------------------------
// Expected values, worked out here and not by a recipe

const near = (a, b, tolerance) => typeof a === "number" && typeof b === "number" && Math.abs(a - b) <= tolerance;
const literal = (value) => (Number.isInteger(value) ? `${value}.0` : String(value));
const tuples = (rows) => rows.map((row) => `(${row.map((v) => (typeof v === "number" ? literal(v) : v)).join(", ")})`).join(", ");

const attributes = (text) => Object.fromEntries([...text.matchAll(/([\w:]+)="([^"]*)"/g)].map((m) => [m[1], m[2]]));
const pair = (text) => text.trim().split(/\s+/).map(Number);
const child = (text, name) => { const m = text.match(new RegExp(`<${name}>([^<]*)</${name}>`)); return m ? pair(m[1]) : null; };

/** The elements of the first alignment of a LandXML file; points as [easting, northing]. */
function readAlignment(xml) {
  const geometry = xml.match(/<CoordGeom>([\s\S]*?)<\/CoordGeom>/)[1];
  return [...geometry.matchAll(/<(Line|Curve|Spiral) ([^>]*)>([\s\S]*?)<\/\1>/g)].map(([, kind, head, body]) => {
    const point = (name) => { const p = child(body, name); return p && [p[1], p[0]]; };
    const a = attributes(head);
    const radius = (value) => (value === "INF" ? Infinity : Number(value));
    return { kind, length: Number(a.length), turn: a.rot === "cw" ? -1 : 1, radius: Number(a.radius), from: radius(a.radiusStart), to: radius(a.radiusEnd), type: a.spiType,
      start: point("Start"), end: point("End"), center: point("Center"), pi: point("PI") };
  });
}
/** Position at a distance along the elements; a clothoid is integrated from its start direction and its two radii. */
function positionAt(elements, distance) {
  let rest = distance;
  for (const [index, e] of elements.entries()) {
    if (rest > e.length && index < elements.length - 1) { rest -= e.length; continue; }
    const s = Math.min(rest, e.length);
    if (e.kind === "Line") return e.start.map((v, k) => v + ((e.end[k] - v) * s) / e.length);
    if (e.kind === "Curve") {
      const angle = Math.atan2(e.start[1] - e.center[1], e.start[0] - e.center[0]) + (e.turn * s) / e.radius;
      return [e.center[0] + e.radius * Math.cos(angle), e.center[1] + e.radius * Math.sin(angle)];
    }
    const direction = Math.atan2(e.pi[1] - e.start[1], e.pi[0] - e.start[0]);
    const [k0, k1] = [1 / e.from, 1 / e.to];
    const heading = (t) => direction + e.turn * (k0 * t + ((k1 - k0) * t * t) / (2 * e.length));
    const n = 200;
    let [x, y] = [0, 0];
    for (let i = 0; i <= n; i++) {
      const w = i === 0 || i === n ? 1 : i % 2 ? 4 : 2;
      x += w * Math.cos(heading((s * i) / n));
      y += w * Math.sin(heading((s * i) / n));
    }
    return [e.start[0] + (x * s) / n / 3, e.start[1] + (y * s) / n / 3];
  }
  return null;
}
/** Height at a station of the first ProfAlign of a LandXML file (tangents and symmetric parabolas). */
function heightAt(xml, station) {
  const pvis = [...xml.match(/<ProfAlign [^>]*>([\s\S]*?)<\/ProfAlign>/)[1].matchAll(/<(PVI|ParaCurve)([^>]*)>([^<]*)</g)]
    .map(([, , head, text]) => [...pair(text), Number(attributes(head).length ?? 0)]);
  let i = 1;
  while (i < pvis.length - 1 && station > pvis[i][0]) i++;
  const grade = (a, b) => (b[1] - a[1]) / (b[0] - a[0]);
  let height = pvis[i - 1][1] + grade(pvis[i - 1], pvis[i]) * (station - pvis[i - 1][0]);
  for (let k = 1; k < pvis.length - 1; k++) {
    const distance = pvis[k][2] / 2 - Math.abs(station - pvis[k][0]);
    if (pvis[k][2] > 0 && distance > 0) height += ((grade(pvis[k], pvis[k + 1]) - grade(pvis[k - 1], pvis[k])) * distance * distance) / (2 * pvis[k][2]);
  }
  return height;
}

/** The templates that Civil 3D installed for this user. */
function stockTemplate() {
  const base = path.join(process.env.LOCALAPPDATA ?? "", "Autodesk", "C3D 2025");
  if (!fs.existsSync(base)) return null;
  for (const folder of fs.readdirSync(base))
    for (const name of ["_Autodesk Civil 3D (Metric) NCS.dwt", "_AutoCAD Civil 3D (Metric) NCS.dwt"])
      if (fs.existsSync(path.join(base, folder, "Template", name))) return path.join(base, folder, "Template", name);
  return null;
}

let stopped = false;
try {
  await client.connect(transport);
  const status = payload(await call("civil3d_skills", { action: "status", view: "full" }));
  const instance = status.instances?.find((item) => item.port === options.port);
  must(await step("S1 target", async () => [Boolean(instance && samePath(instance.activeDrawing?.databaseFilename ?? "", options.drawing)),
    { server: status.server?.commit, plugin: instance?.pluginBuild?.commit, active: instance?.activeDrawing?.databaseFilename }]), "S1");
  const identity = await query({ code: "return new { databaseFilename = Database.Filename, fingerprintGuid = Database.FingerprintGuid };" });
  must(await step("S2 identity", async () => [samePath(identity.databaseFilename, options.drawing), identity]), "S2");
  expectedDrawing = identity;
  must(await step("S2b a clean drawing", async () => {
    // A plot or an undo before this run leaves the drawing marked modified, and the first write needs a clean one.
    const before = await dbmod();
    if (before !== 0) await write({ code: "return new { settle = true };" }, "save before the check");
    const left = await dbmod();
    return [left === 0, { before, after: left }];
  }), "S2b");
  const styles = await read("styles", { surface: NAMES.surface });
  must(await step("S3 styles and ground surface", async () => [Object.values(styles).every(Boolean), styles]), "S3");

  const handles = { surface: styles.surface };
  let end = 0;
  must(await step("S4 alignment with spirals", async () => {
    const made = await write({ skill: "create_alignment_from_pis", backup: true, params: {
      alignmentName: `${PREFIX}_Axis`, alignmentStyleName: styles.alignmentStyle, alignmentLabelSetName: styles.alignmentLabelSet,
      pis: [[1030, 1950, 0, 0, 0], [1200, 2050, 120, 30, 40], [1370, 1950, 0, 0, 0]] } }, "alignment");
    handles.alignment = made.handle;
    end = made.endStation;
    return [end > 340, { handle: made.handle, end, elements: made.entityCount }];
  }), "S4");
  must(await step("S5 design profile", async () => {
    const made = await write({ skill: "create_design_profile_from_pvis", params: {
      alignmentHandle: handles.alignment, profileName: `${PREFIX}_Design`, profileStyleName: styles.profileStyle, profileLabelSetName: styles.profileLabelSet,
      pviData: [[0, 100, 0], [90, 102, 40], [220, 101, 60], [end, 104, 0]] } }, "design profile");
    handles.profile = made.handle;
    return [Boolean(made.handle), { handle: made.handle }];
  }), "S5");

  // --- E: superelevation -----------------------------------------------------
  await step("E1 audit without superelevation", async () => {
    const [plain, raw] = [await recipe("superelevation_audit", { alignmentHandle: handles.alignment }), await read("slopes", handles)];
    return [plain.success === true && plain.superelevationConfigured === false && plain.status === "noSuperelevation",
      { status: plain.status, criticalTotal: plain.criticalTotal, issues: plain.issues, raw }];
  });
  // Right-hand bend: the left lane rises through level, the right lane falls to the inside.
  // The normal crown ends before the bend and begins again after it.
  const [T, before, after] = ["SuperelevationCriticalStationType.", "SuperelevationAttainmentRegionType.BeginingAttainmentRegion", "SuperelevationAttainmentRegionType.EndingAttainmentRegion"];
  const slopes = [[40, `${T}EndNormalCrown`, before, -0.025, -0.025], [55, `${T}LevelCrown`, before, 0, -0.025], [70, `${T}ReverseCrown`, before, 0.025, -0.025],
    [90, `${T}BeginFullSuper`, before, 0.05, -0.05], [230, `${T}EndFullSuper`, after, 0.05, -0.05], [290, `${T}BeginNormalCrown`, after, -0.025, -0.025]];
  const raised = await step("E2 slopes set at known stations", async () => {
    const log = await write({ code: code("superelevation", { ...handles, rows: tuples(slopes) }) }, "superelevation");
    const raw = await read("slopes", handles);
    const bad = slopes.filter(([station, , , left, right]) => !raw.rows.some((r) => near(r.station, station, 0.001) && near(r.left, left, 1e-6) && near(r.right, right, 1e-6)));
    return [bad.length === 0, { log, raw: raw.rows, bad }];
  });
  if (raised) {
    await step("E3 audit gives the same slopes in percent", async () => {
      const data = await recipe("superelevation_audit", { alignmentHandle: handles.alignment, profileHandle: handles.profile, maxCrossSlopePercent: 4, flatCrossSlopePercent: 0.5, rotatedWidth: 3.5, limit: 100 });
      const [left, right] = ["leftOutsideLane", "rightOutsideLane"].map((name) => data.segmentColumns.indexOf(name));
      const bad = slopes.filter(([station, , , l, r]) => !data.criticalStations.some((c) => near(Number(c.stationKey), station, 0.001) && near(c.slopes[left], l * 100, 1e-4) && near(c.slopes[right], r * 100, 1e-4)));
      // The two ends of the alignment keep slope 0. So the left lane is flat at both ends and around each
      // of its two level stations, the right lane at both ends. The lanes never set are named, not checked.
      const flat = data.findings.filter((f) => f.kind === "flatZone");
      const level = data.transitions.filter((t) => t.zeroKey !== null).map((t) => [t.segment, Number(t.zeroKey)]);
      const levels = [["leftOutsideLane", 0], ["leftOutsideLane", 55], ["leftOutsideLane", 55], ["leftOutsideLane", 270], ["leftOutsideLane", end], ["rightOutsideLane", 0], ["rightOutsideLane", end]];
      return [data.success === true && data.status === "findings" && data.issueCount === 0 && bad.length === 0 && data.segmentColumns.length === 2
        && data.zeroSegments.includes("leftInsideLane") && data.zeroSegments.includes("rightInsideLane")
        && data.findingCounts.crossSlope === 4 && data.findingCounts.flatZone === 6 && data.transitionTotal === 10
        && level.length === levels.length && levels.every(([segment, station], i) => level[i][0] === segment && near(level[i][1], station, 0.001)),
        { status: data.status, columns: data.segmentColumns, zeroSegments: data.zeroSegments, bad, counts: data.findingCounts, issues: data.issues, flat, level, transitions: data.transitions, midpoints: data.midpointsChecked }];
    });
  }

  if (raised) {
    await step("E4 a built lane has the slope that the recipe reads", async () => {
      const built = await write({ code: code("builtLanes", handles) }, "lanes that follow the superelevation");
      // Between two critical stations the slope is linear; the two ends of the alignment keep 0.
      const table = [[0, 0, 0], ...slopes.map(([station, , , left, right]) => [station, left, right]), [end, 0, 0]];
      const expected = (station, side) => {
        const k = Math.max(1, table.findIndex((row) => row[0] >= station - 1e-6));
        const [a, b] = [table[k - 1], table[k]];
        return a[side] + ((b[side] - a[side]) * (station - a[0])) / (b[0] - a[0]);
      };
      if (!built.sections) return [false, built];
      const rows = built.sections.map((r) => ({ ...r, expectedLeft: expected(r.station, 1), expectedRight: expected(r.station, 2) }));
      const bad = rows.filter((r) => !near(r.left, r.expectedLeft, 1e-4) || !near(r.right, r.expectedRight, 1e-4));
      const full = rows.filter((r) => r.station >= 90 && r.station <= 230);
      return [full.length > 0 && full.every((r) => !bad.includes(r)), { className: built.className, tried: built.tried, sections: rows.length, full: full.slice(0, 2), bad }];
    });
  }

  // --- T: template comparison ------------------------------------------------
  const reference = path.join(options.out, `mcp_smoke_reference_${STAMP}.dwg`);
  await step("T1 a copy of the drawing matches", async () => {
    await write({ code: code("layer") }, "known layer");
    fs.copyFileSync(options.drawing, reference);
    const before = await dbmod();
    const started = Date.now();
    const data = await recipe("compare_with_template", { templatePath: reference, limit: 20 });
    return [data.success === true && data.status === "matches" && data.findingTotal === 0 && before === (await dbmod()),
      { status: data.status, seconds: (Date.now() - started) / 1000, families: data.summary?.length, items: data.summary?.reduce((n, f) => n + f.inDrawing, 0), unreadable: data.unreadable, rows: data.rows?.slice(0, 5) }];
  });
  await step("T2 exactly the known changes are found", async () => {
    const made = await write({ code: code("changes") }, "known style changes");
    const data = await recipe("compare_with_template", { templatePath: reference, limit: 60 });
    const row = (family, kind, name) => data.rows.find((r) => r.family === family && r.kind === kind && r.name === name);
    const settings = (r) => (r?.differences ?? []).map((d) => d.setting).sort();
    const known = row("layers", "different", `${PREFIX}_Known`);
    const extra = row("layers", "extra", `${PREFIX}_Extra`);
    const surface = row("surface", "different", made.surfaceStyle);
    const label = row("label.alignment.majorStation", "different", made.labelStyle);
    const expected = known && extra?.objects === 1 && surface && label && row("alignment", "extra", `${PREFIX}_Style`);
    return [Boolean(expected) && data.findingTotal === 5 && settings(known).join() === "color,lineweight" && settings(surface).join() === "plan.MajorContour"
      && settings(label).join() === `text.${made.component}.height`, { made, total: data.findingTotal, rows: data.rows }];
  });
  const template = options.template ?? stockTemplate();
  if (template && fs.existsSync(template)) {
    await step("T3 the shipped template", async () => {
      const started = Date.now();
      const data = await recipe("compare_with_template", { templatePath: template, limit: 10 });
      return [data.success === true, { template: path.basename(template), seconds: (Date.now() - started) / 1000, totals: data.totals, unreadable: data.unreadable,
        changedFamilies: data.summary?.filter((f) => f.different + f.extra + f.missing > 0), rows: data.rows }];
    });
  } else print("T3 the shipped template", "skip", { reason: "no template found; give one with --template" });

  // --- B: as-built check -----------------------------------------------------
  const points = [[20, -3, 0.004], [60, 3, -0.004], [100, -3, 0.025], [140, 3, -0.03], [180, 0, 0.0], [220, 3, 1.5]];
  const marks = [[40, 2, 0.012], [120, 2.05, -0.002], [210, 2.4, 0.001]];
  const layerFilter = `${PREFIX}_Survey`;
  // Without xrefs: one that an earlier run left unloaded in this drawing would make every result partial.
  const check = { designSurfaceHandle: handles.surface, layerFilter, includeCogoPoints: false, includeXrefs: false, lowerTolerance: -0.01, upperTolerance: 0.01, outlierLimit: 0.5 };
  let places = [];
  const surveyed = await step("B1 survey points", async () => {
    places = await write({ code: code("survey", { ...handles, points: tuples(points), marks: tuples(marks) }) }, "survey points");
    return [places.length === points.length + marks.length, { first: places[0] }];
  });
  if (surveyed) {
    await step("B2 deviations of points from the ground plane", async () => {
      const data = await recipe("as_built_check", { ...check, includeBlocks: false, view: "all" });
      const bad = points.filter(([, , lift], i) => !near(data.rows.find((r) => r.source === places[i].handle)?.deviation, lift, 0.0002));
      return [bad.length === 0 && data.status === "findings" && data.counts.compared === 5 && data.counts.outliers === 1 && data.counts.above === 1 && data.counts.below === 1,
        { status: data.status, counts: data.counts, height: data.height, bad, probe: groundElevation(places[0].X, places[0].Y) }];
    });
    await step("B3 heights from attributes, offsets from the alignment", async () => {
      const data = await recipe("as_built_check", { ...check, includePoints: false, blockNames: `${PREFIX}_Mark`, codeAttributeTag: "CODE", codes: ["EDGE"], elevationAttributeTag: "HEIGHT",
        alignmentHandle: handles.alignment, expectedOffset: 2, offsetTolerance: 0.1, groupBy: "station", stationInterval: 100, sortBy: "station", view: "all" });
      const bad = marks.filter(([station, offset, lift], i) => { const r = data.rows[i]; return !near(r?.rawStation, station, 0.002) || !near(r?.offset, offset, 0.002) || !near(r?.deviation, lift, 0.0002); });
      return [bad.length === 0 && data.counts.above === 1 && data.counts.offsetOutOfTolerance === 1 && data.groupCount === 3, { counts: data.counts, groups: data.groups, rows: data.rows, bad }];
    });
    const copy = path.join(options.out, `mcp_smoke_survey_${STAMP}.dwg`);
    await step("B4 the same from a saved copy that is not open", async () => {
      fs.copyFileSync(options.drawing, copy);
      const data = await recipe("as_built_check", { ...check, includeBlocks: false, surveyDrawingPath: copy, view: "all" });
      const bad = points.filter(([, , lift], i) => !near(data.rows.find((r) => r.source === places[i].handle)?.deviation, lift, 0.0002));
      return [bad.length === 0 && data.counts.compared === 5, { status: data.status, survey: data.survey, bad }];
    });
    await step("B5 COGO points of a group", async () => {
      const rows = [[1100, 1980, 0.02], [1120, 2010, -0.005]].map(([x, y, lift]) => [x, y, Math.round((groundElevation(x, y) + lift) * 1e4) / 1e4, `${PREFIX}_Code`]);
      await write({ skill: "create_cogo_points", params: { points: rows } }, "COGO points");
      const group = await write({ code: code("group") }, "point group");
      const data = await recipe("as_built_check", { designSurfaceHandle: handles.surface, includePoints: false, includeBlocks: false, pointGroupNames: [`${PREFIX}_Group`], lowerTolerance: -0.01, upperTolerance: 0.01, view: "all" });
      return [group.numbers.length === 2 && data.counts.compared === 2 && data.counts.above === 1 && near(data.rows[0].deviation, 0.02, 0.0002), { group, counts: data.counts, rows: data.rows }];
    });
  }

  // --- L: LandXML ------------------------------------------------------------
  const file = path.join(options.out, "design.xml");
  const exported = await step("L1 export", async () => {
    const before = await dbmod();
    const data = await recipe("export_landxml", { outputPath: file, alignmentHandles: [handles.alignment], profiles: "all", surfaceHandles: [handles.surface], pointGroupNames: surveyed ? [`${PREFIX}_Group`] : [] });
    const axis = data.alignments?.[0];
    return [data.success === true && axis?.largestDifference < 0.001 && Math.abs(axis?.elementLengthDifference) < 0.001 && axis?.spiralsAsLines === 0 && axis.profiles.every((p) => p.largestDifference < 0.001) && before === (await dbmod()), data];
  });
  if (exported) {
    const xml = fs.readFileSync(file, "utf8");
    await step("L2 the written alignment and profile, worked out again", async () => {
      const real = await read("stations", { ...handles, count: 120 });
      const elements = readAlignment(xml);
      let [plan, level] = [0, 0];
      for (const [station, x, y, z] of real.rows) {
        const p = positionAt(elements, station - real.start);
        plan = Math.max(plan, Math.hypot(p[0] - x, p[1] - y));
        level = Math.max(level, Math.abs(heightAt(xml, station) - z));
      }
      return [plan < 0.001 && level < 0.001, { plan, level, points: real.rows.length, elements: elements.map((e) => [e.kind, e.length, e.type, e.from, e.to]) }];
    });
    await step("L3 Civil 3D reads the surface back", async () => {
      const real = await read("terrain", handles);
      const spots = [[1005, 1925], [1203.3, 2011.7], [1391, 2071]];
      const reply = await call("civil3d_execute", { expectedDrawing, preview: true, changeItems: 5, description: "Design check: LandXML import preview",
        code: code("importSurface", { file, surfaceName: NAMES.surface, places: tuples(spots) }) });
      const data = payload(reply);
      return [reply.receipt?.committed !== true && data.triangles === real.triangles && near(data.area, real.area, 0.01) && data.levels.every(([x, y, z]) => near(z, groundElevation(x, y), 0.001)), { real, data }];
    });
    await step("L4 an existing file stays", async () => {
      const data = await recipe("export_landxml", { outputPath: file, alignmentHandles: [handles.alignment] });
      return [data.success !== true && /exists/.test(data.error ?? "") && fs.readFileSync(file, "utf8") === xml, { error: data.error }];
    });
  }
  await step("L5 offset alignment of the spirals", async () => {
    const made = await write({ skill: "create_offset_alignments", params: { parentAlignmentHandle: handles.alignment, offsets: [[`${PREFIX}_Edge`, 3.5]] } }, "offset alignment");
    const handle = made.created[0].handle;
    const offsetFile = path.join(options.out, "offset.xml");
    const data = await recipe("export_landxml", { outputPath: offsetFile, alignmentHandles: [handle], profiles: "none" });
    const real = await read("stations", { alignment: handle, profile: "", count: 120 });
    const raw = await read("slopes", { alignment: handle });
    const elements = readAlignment(fs.readFileSync(offsetFile, "utf8"));
    // Civil 3D counts the stations of an offset spiral in proportion to the parent spiral, not along the curve. So a point is
    // compared beside the written line, and the difference along it with the shift that the recipe reports.
    const end = elements.reduce((sum, e) => sum + e.length, 0);
    let [beside, along] = [0, 0];
    for (const [station, x, y] of real.rows) {
      const s = Math.min(station - real.start, end - 0.02);
      const [p, q] = [positionAt(elements, s), positionAt(elements, s + 0.01)];
      const [tx, ty] = [(q[0] - p[0]) / Math.hypot(q[0] - p[0], q[1] - p[1]), (q[1] - p[1]) / Math.hypot(q[0] - p[0], q[1] - p[1])];
      beside = Math.max(beside, Math.abs(tx * (y - p[1]) - ty * (x - p[0])));
      if (s === station - real.start) along = Math.max(along, Math.abs(tx * (x - p[0]) + ty * (y - p[1])));
    }
    // 3.5 m beside a 40 m clothoid to radius 120: a quarter of the offset times the angle of the spiral.
    const expected = (3.5 * 40) / (2 * 120) / 4;
    const report = data.alignments[0];
    return [data.success === true && beside < 0.0015 && along < report.spiralStationShift + 0.001 && near(report.spiralStationShift, expected, 0.001) && report.spiralLinesBeside < 0.0015, { beside, along, expected, report: data.alignments, warnings: data.warnings, parts: raw.parts, kinds: elements.length }];
  });
  // Last, because the attached copy stays in the throwaway drawing (unloaded).
  if (surveyed) {
    const inXref = { ...check, includeXrefs: true, includePoints: false, blockNames: `${PREFIX}_Mark`, elevationAttributeTag: "HEIGHT", view: "all" };
    let xref;
    await step("X1 written heights inside an attached drawing move with it", async () => {
      xref = await write({ code: code("attach", { file: path.join(options.out, `mcp_smoke_survey_${STAMP}.dwg`) }) }, "attach a copy as an xref");
      const data = await recipe("as_built_check", inXref);
      const found = data.rows.filter((r) => r.source.startsWith(`${PREFIX}_Xref:`)).map((r) => r.deviation).sort((a, b) => a - b);
      const lifts = marks.map(([, , lift]) => lift).sort((a, b) => a - b);
      return [data.counts.compared === 2 * marks.length && found.length === lifts.length && found.every((v, i) => near(v, lifts[i], 0.0002)), { xref, status: data.status, counts: data.counts, warnings: data.warnings, rows: data.rows }];
    });
    if (xref) await step("X2 an unloaded xref makes the result partial", async () => {
      const state = await write({ code: code("unload", { xref: xref.handle }) }, "unload the xref");
      const data = await recipe("as_built_check", inXref);
      return [data.status === "partial" && data.counts.compared === marks.length && data.warnings.some((w) => w.includes(`${PREFIX}_Xref`)), { state, status: data.status, counts: data.counts, warnings: data.warnings }];
    });
  }
  print("Z1 DBMOD at the end", "info", { dbmod: await dbmod() });
} catch (error) {
  stopped = true;
  console.log(`STOP: ${error?.message ?? error}`);
  cases.push({ id: "stop", result: "fail", detail: String(error?.message ?? error) });
} finally {
  const report = path.join(options.out, "design-checks.json");
  fs.writeFileSync(report, JSON.stringify({ stamp: STAMP, cases }, null, 2));
  console.log(`${cases.filter((c) => c.result === "pass").length} passed, ${failed.length} failed${failed.length ? `: ${failed.join("; ")}` : ""}. Report: ${report}`);
  await client.close().catch(() => {});
}
process.exit(stopped || failed.length > 0 ? 1 : 0);
