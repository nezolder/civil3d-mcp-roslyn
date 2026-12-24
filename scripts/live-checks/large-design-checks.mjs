#!/usr/bin/env node
// Live check of superelevation_audit, compare_with_template, as_built_check and export_landxml on
// the cases that design-checks.mjs left out: divided roads and Civil 3D's own superelevation wizard,
// a template with thousands of styles, a curved surface with thousands of surveyed points, and
// LandXML files with everything the recipe can write. It runs through this checkout's built server,
// in a throwaway drawing that the live smoke test made.
//
//   npm run build
//   node scripts/live-checks/large-design-checks.mjs --port <port> --drawing <mcp_smoke*.dwg> [--out <folder>]
//        [--only divided,wizard,template,asbuilt,landxml,emptysurfaces,samples,samplestyles,sampleprofiles] [--samples <folder with .dwg files>] [--files <pattern of file names>] [--wizard-command <name>] [--wizard-roads Undivided,Divided] [--wizard-spiral <length, 0 for none>] [--action-wait <minutes>]
//   node scripts/live-checks/large-design-checks.mjs --bodies <folder>   (only writes the C# bodies, for the check in tests/skills)
//
// It makes its own objects, all named MCP_Large_<time>, and saves them in the throwaway drawing.
//
//   E  divided: slopes of all eight lanes and shoulders at known stations, and the import of a CSV file
//   W  wizard: starts Civil 3D's own superelevation command (--wizard-command) for an undivided and a
//      divided road, prints a line that starts with ACTION and waits for the file it names there; it
//      sends nothing to Civil 3D in between
//   T  template: some 1500 layers and 1000 styles, a known random part of them changed, removed or
//      renamed; exactly those must be found. Then every installed template is compared
//   B  asbuilt: 4000 points with known deviations on a curved surface; every number of the statistics
//      is worked out here
//   L  landxml: files with every kind of element, for a check against the official schema elsewhere
//   K  emptysurfaces: export of a surface without anything, of one with two points and of one that is
//      hidden as a whole; walking through the triangles of an empty one ended Civil 3D
//   M  samples: Civil 3D's installed tutorial drawings, read from disk: superelevation that its wizard
//      made, corridors with their targets, surfaces; each recipe must give an answer without an error
//   N  samplestyles: the styles of the same drawings against this one
//   P  sampleprofiles: PVIs of the same drawings where the profile has another height at that station
import fs from "node:fs";
import path from "node:path";
import { groundElevation } from "../live-smoke/lib.mjs";
import { doubles, ID, near, parseArguments, pause, randomNumbers, round3, runCheck, same, STAMP, StopRun, STYLES, tuples } from "./harness.mjs";

const NAME = "large-design-checks";
const PREFIX = `MCP_Large_${STAMP}`;

const COLLECTIONS = `var labels = CivilDoc.Styles.LabelStyles;
var families = new (string family, Autodesk.Civil.DatabaseServices.Styles.StyleCollectionBase list)[]
{
    ("surface", CivilDoc.Styles.SurfaceStyles), ("alignment", CivilDoc.Styles.AlignmentStyles), ("profile", CivilDoc.Styles.ProfileStyles), ("featureLine", CivilDoc.Styles.FeatureLineStyles),
    ("link", CivilDoc.Styles.LinkStyles), ("marker", CivilDoc.Styles.MarkerStyles), ("point", CivilDoc.Styles.PointStyles), ("shape", CivilDoc.Styles.ShapeStyles),
    ("sectionView", CivilDoc.Styles.SectionViewStyles), ("profileView", CivilDoc.Styles.ProfileViewStyles),
    ("label.alignment.majorStation", labels.AlignmentLabelStyles.MajorStationLabelStyles), ("label.alignment.stationOffset", labels.AlignmentLabelStyles.StationOffsetLabelStyles),
    ("label.profile.line", labels.ProfileLabelStyles.LineLabelStyles), ("label.section.gradeBreak", labels.SectionLabelStyles.GradeBreakLabelStyles),
    ("label.surface.spotElevation", labels.SurfaceLabelStyles.SpotElevationLabelStyles), ("label.point", labels.PointLabelStyles.LabelStyles), ("label.general.note", labels.GeneralNoteLabelStyles)
};
var aci = Autodesk.AutoCAD.Colors.ColorMethod.ByAci;
`;
const SEGMENTS = ["LeftOutShoulder", "LeftOutLane", "LeftInLane", "LeftInShoulder", "RightOutShoulder", "RightOutLane", "RightInLane", "RightInShoulder"];
/** The recipe's names of the same eight, in the same order. */
const COLUMNS = ["leftOutsideShoulder", "leftOutsideLane", "leftInsideLane", "leftInsideShoulder", "rightOutsideShoulder", "rightOutsideLane", "rightInsideLane", "rightInsideShoulder"];

const BODIES = {
  styles: STYLES,

  // Every critical station with its eight slopes, without a recipe.
  slopes: ["query", `${ID}var axis = (Alignment)Transaction.GetObject(Id("$alignment"), OpenMode.ForRead);
var segments = new[] { ${SEGMENTS.map((name) => `SuperelevationCrossSegmentType.${name}CrossSlope`).join(", ")} };
double? Read(Func<double> value) { try { return value(); } catch (InvalidOperationException) { return null; } }
return axis.SuperelevationCriticalStations.Cast<SuperelevationCriticalStation>().Select(item => new { station = item.Station, type = item.StationType.ToString(), curve = item.SuperelevationCurveName,
    slopes = segments.Select(s => Read(() => item.GetSlope(s))).ToArray(), smoothing = segments.Select(s => Read(() => item.GetSmoothingLength(s))).ToArray() }).ToList();`],

  // [station, type, attainment region, eight slopes as ratios]. A type its region does not take becomes a manual one.
  eightSlopes: ["write", `${ID}var axis = (Alignment)Transaction.GetObject(Id("$alignment"), OpenMode.ForWrite);
var log = new List<string>();
var segments = new[] { ${SEGMENTS.map((name) => `SuperelevationCrossSegmentType.${name}CrossSlope`).join(", ")} };
void Try(string what, Action action) { try { action(); } catch (System.Exception ex) when (ex is not OperationCanceledException) { log.Add(what + ": " + ex.GetType().Name + " " + ex.Message); } }
foreach (var (station, type, region, slopes) in new (double, SuperelevationCriticalStationType, SuperelevationAttainmentRegionType, double[])[] { $rows })
{
    Try("add " + station + " " + type, () => axis.SuperelevationCriticalStations.Add(station, type, region));
    if (!axis.SuperelevationCriticalStations.IsCriticalStation(station, 0.001))
        Try("add manual " + station, () => axis.SuperelevationCriticalStations.Add(station, SuperelevationCriticalStationType.Manual, region));
    for (var i = 0; i < segments.Length; i++)
        Try("slope " + station + " " + segments[i], () => axis.SuperelevationCriticalStations.GetCriticalStationAt(station, 0.001).SetSlope(segments[i], slopes[i]));
}
return log;`],

  importSlopes: ["write", `${ID}SuperelevationCurveCollection.ImportSuperelevationDataFromFile(@"$file", Id("$alignment"), true);
var axis = (Alignment)Transaction.GetObject(Id("$alignment"), OpenMode.ForRead);
return axis.SuperelevationCriticalStations.Count;`],

  // A design speed and the road type for the wizard, which starts from the drawing's settings.
  prepareWizard: ["write", `${ID}var axis = (Alignment)Transaction.GetObject(Id("$alignment"), OpenMode.ForWrite);
axis.UseDesignSpeed = true;
axis.DesignSpeeds.Add(axis.StartingStation, 60);
var options = CivilDoc.Settings.GetSettings<Autodesk.Civil.Settings.SettingsAlignment>().SuperelevationOptions;
options.CorridorType.Value = Autodesk.Civil.SuperelevationCorridorType.$road;
return new { road = options.CorridorType.Value.ToString(), speeds = axis.DesignSpeeds.Count, criteria = axis.CriteriaFileName };`],

  // Selects the alignment and queues the command; it starts when this query has ended.
  startWizard: ["query", `${ID}Editor.SetImpliedSelection(new[] { Id("$alignment") });
Document.SendStringToExecute("$command ", true, false, false);
return true;`],

  // Where a profile's height at the station of a PVI is not the height of that PVI, with the neighbours.
  profileSteps: ["query", `var rows = new List<object>();
foreach (ObjectId axisId in CivilDoc.GetAlignmentIds())
{
    var axis = (Alignment)Transaction.GetObject(axisId, OpenMode.ForRead);
    foreach (ObjectId id in axis.GetProfileIds())
    {
        var profile = (Profile)Transaction.GetObject(id, OpenMode.ForRead);
        object At(double station) { try { return profile.ElevationAt(station); } catch (System.Exception ex) when (ex is not OperationCanceledException) { return ex.GetType().Name; } }
        var pvis = profile.PVIs.Cast<ProfilePVI>().Select(p => (raw: p.RawStation, station: p.Station, z: p.Elevation)).ToList();
        var bad = Enumerable.Range(0, pvis.Count).Where(i => At(pvis[i].raw) is not double z || Math.Abs(z - pvis[i].z) > 0.005).ToList();
        if (bad.Count == 0) continue;
        rows.Add(new { axis = axis.Name, profile = profile.Name, type = profile.ProfileType.ToString(), update = profile.UpdateMode.ToString(), from = profile.StartingStation, to = profile.EndingStation, pvis = pvis.Count,
            equations = axis.StationEquations.Count, descending = Enumerable.Range(1, Math.Max(0, pvis.Count - 1)).Count(i => pvis[i].raw < pvis[i - 1].raw), equal = Enumerable.Range(1, Math.Max(0, pvis.Count - 1)).Count(i => Math.Abs(pvis[i].raw - pvis[i - 1].raw) < 1e-6),
            bad = bad.Count, list = bad.Take(4).Select(i => new { i, before = At(pvis[i].raw - 0.001), at = At(pvis[i].raw), after = At(pvis[i].raw + 0.001),
                around = Enumerable.Range(Math.Max(0, i - 2), Math.Min(pvis.Count, i + 3) - Math.Max(0, i - 2)).Select(k => new[] { pvis[k].raw, pvis[k].station, pvis[k].z }).ToList() }).ToList() });
    }
}
return rows;`],

  manyStyles: ["write", `${COLLECTIONS}var layers = (LayerTable)Transaction.GetObject(Database.LayerTableId, OpenMode.ForWrite);
for (var i = 0; i < $layers; i++)
{
    var layer = new LayerTableRecord { Name = "$prefix_L" + i.ToString("0000"), Color = Autodesk.AutoCAD.Colors.Color.FromColorIndex(aci, (short)(1 + i % 200)) };
    layers.Add(layer);
    Transaction.AddNewlyCreatedDBObject(layer, true);
}
var texts = (TextStyleTable)Transaction.GetObject(Database.TextStyleTableId, OpenMode.ForWrite);
for (var i = 0; i < 100; i++)
{
    var style = new TextStyleTableRecord { Name = "$prefix_T" + i.ToString("000"), FileName = "txt.shx", XScale = 1 + 0.01 * i };
    texts.Add(style);
    Transaction.AddNewlyCreatedDBObject(style, true);
}
var made = new List<object>();
foreach (var (family, list) in families)
{
    for (var i = 0; i < $each; i++)
    {
        var id = list.Add("$prefix_" + i.ToString("000"));
        if (!family.StartsWith("label.")) continue;
        var label = (Autodesk.Civil.DatabaseServices.Styles.LabelStyle)Transaction.GetObject(id, OpenMode.ForWrite);
        if (label.GetComponentsCount(Autodesk.Civil.DatabaseServices.Styles.LabelStyleComponentType.Text) == 0) label.AddComponent("Known", Autodesk.Civil.DatabaseServices.Styles.LabelStyleComponentType.Text);
        // Every fifth label style has a child, as office templates do.
        if (i % 5 == 0) label.AddChild("$prefix_Child");
    }
    made.Add(new { family, count = list.Count });
}
return made;`],

  // Changes the styles with the given numbers and returns what the comparison must find, as family|kind|name|settings.
  someChanges: ["write", `${COLLECTIONS}var expected = new List<string>();
var layers = (LayerTable)Transaction.GetObject(Database.LayerTableId, OpenMode.ForWrite);
Autodesk.AutoCAD.Colors.Color Other(Autodesk.AutoCAD.Colors.Color old) => Autodesk.AutoCAD.Colors.Color.FromColorIndex(aci, (short)(old.IsByAci && old.ColorIndex == 211 ? 212 : 211));
var n = 0;
foreach (var i in new[] { $layerNumbers })
{
    var name = "$prefix_L" + i.ToString("0000");
    var layer = (LayerTableRecord)Transaction.GetObject(layers[name], OpenMode.ForWrite);
    switch (n++ % 5)
    {
        case 0: layer.Color = Other(layer.Color); expected.Add("layers|different|" + name + "|color"); break;
        case 1: layer.LineWeight = LineWeight.LineWeight070; layer.IsPlottable = false; expected.Add("layers|different|" + name + "|lineweight,plot"); break;
        case 2: layer.Description = "changed"; expected.Add("layers|different|" + name + "|description"); break;
        case 3: layer.Erase(); expected.Add("layers|missing|" + name + "|"); break;
        default: layer.Name = name + "_new"; expected.Add("layers|missing|" + name + "|"); expected.Add("layers|extra|" + name + "_new|"); break;
    }
}
var texts = (TextStyleTable)Transaction.GetObject(Database.TextStyleTableId, OpenMode.ForRead);
foreach (var i in new[] { $textNumbers })
{
    var name = "$prefix_T" + i.ToString("000");
    ((TextStyleTableRecord)Transaction.GetObject(texts[name], OpenMode.ForWrite)).XScale = 0.5;
    expected.Add("textStyles|different|" + name + "|widthFactor");
}
foreach (var (family, list) in families)
{
    var k = 0;
    foreach (var i in new[] { $styleNumbers })
    {
        var name = "$prefix_" + i.ToString("000");
        var style = Transaction.GetObject(list[name], OpenMode.ForWrite);
        if (k++ == 3)
        {
            // A label style with a child takes the child along.
            var children = style is Autodesk.Civil.DatabaseServices.Styles.LabelStyle parent ? parent.ChildrenCount : 0;
            if (children > 0) expected.Add(family + "|missing|" + name + " > $prefix_Child|");
            list.Remove(name);
            expected.Add(family + "|missing|" + name + "|");
            continue;
        }
        string setting = null;
        void Paint(Autodesk.Civil.DatabaseServices.Styles.DisplayStyle display, string what) { display.Color = Other(display.Color); setting = what; }
        switch (style)
        {
            case Autodesk.Civil.DatabaseServices.Styles.SurfaceStyle s: Paint(s.GetDisplayStylePlan(Autodesk.Civil.DatabaseServices.Styles.SurfaceDisplayStyleType.MinorContour), "plan.MinorContour"); break;
            case Autodesk.Civil.DatabaseServices.Styles.AlignmentStyle s: Paint(s.GetDisplayStylePlan(Autodesk.Civil.DatabaseServices.Styles.AlignmentDisplayStyleType.Curve), "plan.Curve"); break;
            case Autodesk.Civil.DatabaseServices.Styles.ProfileStyle s: Paint(s.GetDisplayStyleProfile(Autodesk.Civil.DatabaseServices.Styles.ProfileDisplayStyleProfileType.Line), "profile.Line"); break;
            case Autodesk.Civil.DatabaseServices.Styles.FeatureLineStyle s: Paint(s.GetFeatureLineDisplayStylePlan(), "plan"); break;
            case Autodesk.Civil.DatabaseServices.Styles.LinkStyle s: Paint(s.GetDisplayStyleSection(), "section"); break;
            case Autodesk.Civil.DatabaseServices.Styles.MarkerStyle s: Paint(s.GetMarkerDisplayStylePlan(), "plan"); break;
            case Autodesk.Civil.DatabaseServices.Styles.PointStyle s: Paint(s.GetDisplayStylePlan(Autodesk.Civil.DatabaseServices.Styles.PointDisplayStyleType.Marker), "plan.Marker"); break;
            case Autodesk.Civil.DatabaseServices.Styles.LabelStyle s:
                var text = (Autodesk.Civil.DatabaseServices.Styles.LabelStyleTextComponent)Transaction.GetObject(s.GetComponents(Autodesk.Civil.DatabaseServices.Styles.LabelStyleComponentType.Text)[0], OpenMode.ForWrite);
                text.Text.Height.Value = text.Text.Height.Value * 2 + 0.001;
                setting = "text." + text.Name + ".height";
                // A child takes the height over from its parent.
                if (s.ChildrenCount > 0) expected.Add(family + "|different|" + name + " > $prefix_Child|" + setting);
                break;
        }
        if (setting != null) expected.Add(family + "|different|" + name + "|" + setting);
    }
}
return expected;`],

  // A curved surface of 101 x 61 points, 2 apart. Its height at the points is given by one formula.
  curved: ["write", `var id = TinSurface.Create(Database, "$prefix_Curved");
var tin = (TinSurface)Transaction.GetObject(id, OpenMode.ForWrite);
var points = new Point3dCollection();
for (var i = 0; i <= 100; i++)
    for (var j = 0; j <= 60; j++)
    {
        var (x, y) = (5000.0 + 2 * i, 5000.0 + 2 * j);
        points.Add(new Point3d(x, y, 100 + 3 * Math.Sin((x - 5000) / 40) + 2 * Math.Cos((y - 5000) / 25) - 0.025 * Math.Abs(y - 5060)));
    }
tin.AddVertices(points);
tin.Rebuild();
return new { handle = tin.Handle.ToString(), vertices = tin.Vertices.Count, triangles = tin.GetTriangles(false).Count };`],

  // Rows of x, y, z, kind (0 point, 1 block with the height as text) and code.
  survey: ["write", `var layers = (LayerTable)Transaction.GetObject(Database.LayerTableId, OpenMode.ForWrite);
if (!layers.Has("$prefix_Survey"))
{
    var layer = new LayerTableRecord { Name = "$prefix_Survey" };
    layers.Add(layer);
    Transaction.AddNewlyCreatedDBObject(layer, true);
}
var blocks = (BlockTable)Transaction.GetObject(Database.BlockTableId, OpenMode.ForWrite);
if (!blocks.Has("$prefix_Mark"))
{
    var created = new BlockTableRecord { Name = "$prefix_Mark" };
    blocks.Add(created);
    Transaction.AddNewlyCreatedDBObject(created, true);
    foreach (var tag in new[] { "CODE", "HEIGHT" })
    {
        var definition = new AttributeDefinition { Tag = tag, Prompt = tag, TextString = "", Height = 0.5, Position = Point3d.Origin };
        created.AppendEntity(definition);
        Transaction.AddNewlyCreatedDBObject(definition, true);
    }
}
var mark = (BlockTableRecord)Transaction.GetObject(blocks["$prefix_Mark"], OpenMode.ForRead);
var definitions = mark.Cast<ObjectId>().Select(id => (AttributeDefinition)Transaction.GetObject(id, OpenMode.ForRead)).ToList();
var space = (BlockTableRecord)Transaction.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(Database), OpenMode.ForWrite);
var n = 0;
foreach (var (x, y, z, kind, code) in new (double, double, double, int, string)[] { $points })
{
    n++;
    if (kind == 0)
    {
        var point = new DBPoint(new Point3d(x, y, z)) { Layer = "$prefix_Survey" };
        space.AppendEntity(point);
        Transaction.AddNewlyCreatedDBObject(point, true);
        continue;
    }
    var block = new BlockReference(new Point3d(x, y, 0), mark.ObjectId) { Layer = "$prefix_Survey" };
    space.AppendEntity(block);
    Transaction.AddNewlyCreatedDBObject(block, true);
    foreach (var definition in definitions)
    {
        var attribute = new AttributeReference();
        attribute.SetAttributeFromBlock(definition, block.BlockTransform);
        attribute.TextString = definition.Tag == "CODE" ? code : z.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture).Replace('.', ',');
        block.AttributeCollection.AppendAttribute(attribute);
        Transaction.AddNewlyCreatedDBObject(attribute, true);
    }
}
return n;`],

  // A station equation, an asymmetric parabola and a circular vertical curve, for the LandXML file.
  rarities: ["write", `${ID}var axis = (Alignment)Transaction.GetObject(Id("$alignment"), OpenMode.ForWrite);
axis.StationEquations.Add(200, 1000, StationEquationType.Increasing);
axis.StationEquations.Add(260, 300, StationEquationType.Decreasing);
var profile = (Profile)Transaction.GetObject(Id("$profile"), OpenMode.ForWrite);
profile.PVIs.AddPVIAsymParabola(60, 101.5, 15, 25);
profile.PVIs.AddPVIArc(180, 101, 800);
var kinds = profile.PVIs.Cast<ProfilePVI>().Select(p => p.VerticalCurve == null ? "none" : p.VerticalCurve.GetType().Name).ToList();
return new { equations = axis.StationEquations.Count, kinds };`],

  // A hole in the curved surface.
  hole: ["write", `${ID}var tin = (TinSurface)Transaction.GetObject(Id("$surface"), OpenMode.ForWrite);
tin.BoundariesDefinition.AddBoundaries(new Point2dCollection(new[] { new Point2d(5061, 5031), new Point2d(5101, 5031), new Point2d(5101, 5061), new Point2d(5061, 5061), new Point2d(5061, 5031) }), 0.1, Autodesk.Civil.SurfaceBoundaryType.Hide, true);
tin.Rebuild();
return new { visible = tin.GetTriangles(false).Count, all = tin.GetTriangles(true).Count };`],

  // A surface without anything, one with two points, and one whose triangles are all hidden.
  empties: ["write", `var handles = new List<string>();
foreach (var kind in new[] { "Nothing", "TwoPoints", "Hidden" })
{
    var tin = (TinSurface)Transaction.GetObject(TinSurface.Create(Database, "$prefix_" + kind), OpenMode.ForWrite);
    handles.Add(tin.Handle.ToString());
    if (kind == "Nothing") continue;
    var points = new Point3dCollection { new Point3d(6000, 6000, 10), new Point3d(6010, 6000, 11) };
    if (kind == "Hidden") { points.Add(new Point3d(6010, 6010, 12)); points.Add(new Point3d(6000, 6010, 12)); }
    tin.AddVertices(points);
    if (kind == "Hidden") tin.BoundariesDefinition.AddBoundaries(new Point2dCollection(new[] { new Point2d(5990, 5990), new Point2d(6020, 5990), new Point2d(6020, 6020), new Point2d(5990, 6020), new Point2d(5990, 5990) }), 0.1, Autodesk.Civil.SurfaceBoundaryType.Hide, true);
    tin.Rebuild();
}
return handles;`],

  group: ["write", `var id = CivilDoc.PointGroups.Add("$prefix_Group");
var group = (PointGroup)Transaction.GetObject(id, OpenMode.ForWrite);
group.SetQuery(new StandardPointGroupQuery { IncludeRawDescriptions = "$prefix_Code*" });
group.Update();
return group.GetPointNumbers().Length;`],
};

const GROUPS = ["divided", "wizard", "template", "asbuilt", "landxml", "emptysurfaces", "samples", "samplestyles", "sampleprofiles"];
const options = parseArguments({ name: NAME, groups: GROUPS, own: { samples: undefined, files: ".", "wizard-command": undefined, "wizard-roads": "Undivided,Divided", "wizard-spiral": "40", "action-wait": "15" }, bodies: BODIES, sample: {
  prefix: "X", surface: "1F", alignment: "1F", profile: "1F", file: "C:\\x.csv", road: "Divided", command: "_.REGEN", layers: "1500", each: "50", layerNumbers: "1, 2, 3, 4, 5", textNumbers: "1, 2", styleNumbers: "1, 2, 3, 4",
  rows: "(1.0, SuperelevationCriticalStationType.Manual, SuperelevationAttainmentRegionType.BeginingAttainmentRegion, new[] { 0.1, 0.1, 0.1, 0.1, 0.1, 0.1, 0.1, 0.1 })", points: '(1.0, 2.0, 0.1, 0, "A"), (1.0, 2.0, 0.1, 1, "B")' } });

/** The folder of Civil 3D's tutorial drawings, and the templates Civil 3D installed for this user. */
function installed() {
  const program = path.join(process.env.ProgramFiles ?? "", "Autodesk", "AutoCAD 2025", "C3D", "Help", "Civil Tutorials", "Drawings");
  const user = path.join(process.env.LOCALAPPDATA ?? "", "Autodesk", "C3D 2025");
  const templates = [];
  if (fs.existsSync(user))
    for (const folder of fs.readdirSync(user)) {
      const place = path.join(user, folder, "Template");
      // Only the ones that carry Autodesk's own names: the folder may hold an office's templates too.
      if (fs.existsSync(place)) for (const file of fs.readdirSync(place)) if (/^_?Auto(desk|CAD) Civil 3D.*\.dwt$/i.test(file)) templates.push(path.join(place, file));
    }
  return { samples: options.samples ?? (fs.existsSync(program) ? program : null), templates };
}

await runCheck({ name: NAME, bodies: BODIES, options, prefix: PREFIX }, async (live) => {
  const { step, need, note, print, recipe, read, write, make, styles } = live;
  const wants = (group) => options.groups.includes(group);
  const alignment = (name, pis) => write({ skill: "create_alignment_from_pis", params: { alignmentName: `${PREFIX}_${name}`, alignmentStyleName: styles.alignmentStyle, alignmentLabelSetName: styles.alignmentLabelSet, pis } }, `alignment ${name}`);
  const profile = async (name, alignmentHandle, pviData) => (await write({ skill: "create_design_profile_from_pvis", params: { alignmentHandle, profileName: `${PREFIX}_${name}`, profileStyleName: styles.profileStyle, profileLabelSetName: styles.profileLabelSet, pviData } }, `profile ${name}`)).handle;
  /** A slope on the straight line between the two critical stations around it, worked out from the raw stations. */
  const between = (raw, station, k) => {
    const rows = raw.filter((row) => row.slopes[k] !== null).sort((a, b) => a.station - b.station);
    const i = rows.findIndex((row) => row.station >= station - 1e-9);
    if (i < 0) return null;
    if (i === 0 || near(rows[i].station, station, 1e-9)) return rows[i].slopes[k];
    const [a, b] = [rows[i - 1], rows[i]];
    return a.slopes[k] + ((b.slopes[k] - a.slopes[k]) * (station - a.station)) / (b.station - a.station);
  };
  /** The audit against the raw stations: every critical station, and 40 stations in between. */
  const auditAgrees = async (handle, extra = {}) => {
    const raw = await read("slopes", { alignment: handle });
    const [from, to] = [Math.min(...raw.map((row) => row.station)), Math.max(...raw.map((row) => row.station))];
    const stations = Array.from({ length: 40 }, (_, i) => round3(from + ((to - from) * (i + 0.37)) / 40));
    const data = await recipe("superelevation_audit", { alignmentHandle: handle, stations, limit: 500, ...extra });
    const columns = data.segmentColumns.map((name) => COLUMNS.indexOf(name));
    const used = COLUMNS.map((_, k) => k).filter((k) => raw.some((row) => Math.abs(row.slopes[k] ?? 0) > 1e-8));
    // Of several critical stations at one place, any may be the one that is meant.
    const bad = data.criticalStations.filter((row) => !raw.some((r) => near(r.station, Number(row.stationKey), 1e-6) && r.type === row.type && columns.every((k, i) => (r.slopes[k] === null ? row.slopes[i] === null : near(row.slopes[i], r.slopes[k] * 100, 1e-4)))));
    const off = data.requested.flatMap((row, i) => columns.map((k, c) => ({ station: stations[i], column: COLUMNS[k], given: row.slopes[c], expected: between(raw, stations[i], k) }))
      .filter((item) => !near(item.given, (item.expected ?? NaN) * 100, 1e-3)));
    return { ok: data.success === true && data.criticalTotal === raw.length && bad.length === 0 && off.length === 0 && same([...columns].sort(), [...used].sort()) && !["partial", "noSuperelevation"].includes(data.status),
      data, raw, detail: { status: data.status, columns: data.segmentColumns, zero: data.zeroSegments, critical: data.criticalTotal, curves: data.curves, issues: data.issues, issueCount: data.issueCount, findings: data.findingCounts, transitions: data.transitionTotal, midpoints: data.midpointsChecked, largest: data.largestLaneSlopes, bad: bad.slice(0, 5), off: off.slice(0, 8), offCount: off.length } };
  };
  /** Every row of a long answer. The pages are short, because the server cuts a reply above 40 000 characters. */
  const allRows = async (skill, params, total) => {
    const rows = [];
    let data;
    do { data = await recipe(skill, { ...params, limit: 100, rowOffset: rows.length }); rows.push(...data.rows); } while (data.rows.length > 0 && rows.length < data[total]);
    return { data, rows };
  };
  const bend = [[1030, 1950, 0, 0, 0], [1200, 2050, 120, 30, 40], [1370, 1950, 0, 0, 0]];

  // --- E: a divided road ---------------------------------------------------------------
  if (wants("divided")) {
    const [T, first, last] = ["SuperelevationCriticalStationType.", "SuperelevationAttainmentRegionType.BeginingAttainmentRegion", "SuperelevationAttainmentRegionType.EndingAttainmentRegion"];
    // Left outside shoulder, lane, left inside lane, shoulder, then the same on the right. A right-hand bend.
    const crown = [-0.05, -0.02, -0.02, -0.05, -0.05, -0.02, -0.02, -0.05];
    const table = [
      [15, "EndNormalShoulder", first, [-0.05, -0.02, -0.02, -0.05, -0.05, -0.02, -0.02, -0.05]], [25, "EndNormalCrown", first, [-0.03, -0.02, -0.02, -0.03, -0.05, -0.02, -0.02, -0.05]],
      [40, "LevelCrown", first, [0, 0, -0.03, -0.03, -0.05, -0.02, 0, 0]], [55, "ReverseCrown", first, [0.02, 0.02, -0.04, -0.04, -0.05, -0.02, 0.02, 0.02]],
      [80, "BeginFullSuper", first, [0.05, 0.05, -0.05, -0.05, -0.05, -0.05, 0.05, 0.05]], [230, "EndFullSuper", last, [0.05, 0.05, -0.05, -0.05, -0.05, -0.05, 0.05, 0.05]],
      [255, "ReverseCrown", last, [0.02, 0.02, -0.04, -0.04, -0.05, -0.02, 0.02, 0.02]], [290, "BeginNormalCrown", last, crown], [300, "BeginNormalShoulder", last, crown],
    ];
    const road = {};
    await step("E1 slopes of all lanes and shoulders", async () => {
      const made = await alignment("Divided", bend);
      Object.assign(road, { alignment: made.handle, end: made.endStation });
      const log = await make("eightSlopes", { ...road, rows: table.map(([s, type, region, slopes]) => `(${doubles([s])}, ${T}${type}, ${region}, new[] { ${doubles(slopes)} })`).join(", ") }, "eight slopes at known stations");
      const raw = await read("slopes", road);
      const bad = table.filter(([station, , , slopes]) => !raw.some((row) => near(row.station, station, 0.001) && slopes.every((slope, k) => near(row.slopes[k], slope, 1e-9))));
      return [bad.length === 0, { log, bad, raw }];
    });
    await step("E2 the audit reads all eight and checks the four lanes", async () => {
      const result = await auditAgrees(road.alignment, { maxCrossSlopePercent: 4.5, flatCrossSlopePercent: 0.5, rotatedWidth: 7 });
      const { data } = result;
      // Four lanes are above 4.5 % at the two ends of the full superelevation; shoulders are not checked.
      return [result.ok && data.segmentColumns.length === 8 && data.zeroSegments.length === 0 && data.findingCounts.crossSlope === 8 && Object.keys(data.largestLaneSlopes).length === 4
        && data.findings.every((f) => /Lane$/.test(f.segment)) && data.midpointsChecked === 4 * (data.criticalTotal - 1), result.detail];
    });
    await note("E3 the same table from a CSV file", async () => {
      const made = await alignment("Imported", bend);
      const names = { EndNormalShoulder: "End Normal Shoulder", EndNormalCrown: "End Normal Crown", LevelCrown: "Level Crown", ReverseCrown: "Reverse Crown", BeginFullSuper: "Begin Full Super", EndFullSuper: "End Full Super", BeginNormalCrown: "Begin Normal Crown", BeginNormalShoulder: "Begin Normal Shoulder" };
      const file = path.join(options.out, "superelevation.csv");
      fs.writeFileSync(file, ["Superelevation Region,Station,Description,Smoothing Curve Length,Left Outside Shoulder,Left Outside Lane,Left Inside Lane,Left Inside Shoulder,Right Outside Shoulder,Right Outside Lane,Right Inside Lane,Right Inside Shoulder",
        ...table.map(([s, type, , slopes]) => `Curve.1,${s.toFixed(3)},${names[type]},,${slopes.map((slope) => `${(slope * 100).toFixed(2)}%`).join(",")}`)].join("\r\n"));
      const count = await make("importSlopes", { alignment: made.handle, file }, "superelevation from a CSV file");
      const result = await auditAgrees(made.handle);
      return { count, ok: result.ok, ...result.detail, raw: result.raw };
    });
  }

  // --- W: the wizard -------------------------------------------------------------------
  if (wants("wizard")) {
    if (!options["wizard-command"]) print("W1 the wizard", "skip", { reason: "give its command with --wizard-command" });
    else for (const roadType of options["wizard-roads"].split(",")) await step(`W1 the wizard, ${roadType.toLowerCase()} road`, async () => {
      const spiral = Number(options["wizard-spiral"]);
      const made = await alignment(`Wizard${roadType}`, [[1030, 1950, 0, 0, 0], [1300, 2150, 150, spiral, spiral], [1600, 1950, 180, spiral, spiral], [1900, 2100, 0, 0, 0]]);
      const prepared = await make("prepareWizard", { alignment: made.handle, road: roadType }, `${roadType} road for the wizard`);
      const before = (await read("slopes", { alignment: made.handle })).length;
      await read("startWizard", { alignment: made.handle, command: options["wizard-command"] });
      // Nothing is sent to Civil 3D while the wizard is open or works: it ended once 12 s after Finish,
      // when this script still asked every 15 s. A file says that the wizard is done.
      const signal = path.join(options.out, `wizard-done-${roadType}.txt`);
      console.log(`ACTION: go through the superelevation wizard in Civil 3D for ${PREFIX}_Wizard${roadType} (${roadType} road), keep its defaults, choose Finish and close the table it opens. Then create the file ${signal}; until then nothing is sent to Civil 3D.`);
      const until = Date.now() + Number(options["action-wait"]) * 60000;
      while (!fs.existsSync(signal) && Date.now() < until) await pause(1000);
      if (!fs.existsSync(signal)) throw new StopRun(`The file ${signal} did not appear; the wizard may still be open, so nothing more is sent.`);
      const after = (await read("slopes", { alignment: made.handle })).length;
      if (after <= before) return [false, { prepared, before, after, reason: "no critical stations came from the wizard" }];
      const result = await auditAgrees(made.handle, { flatCrossSlopePercent: 0.5, rotatedWidth: 3.5 });
      return [result.ok, { prepared, ...result.detail, raw: result.raw }];
    });
  }

  // --- T: a large template -------------------------------------------------------------
  if (wants("template")) {
    const reference = path.join(options.out, `mcp_smoke_template_${STAMP}.dwg`);
    await need("T1 many styles, and a copy that matches", async () => {
      const started = Date.now();
      const made = await write({ code: live.code("manyStyles", { layers: 1500, each: 50 }), timeoutSeconds: 600 }, "many styles");
      const makingSeconds = (Date.now() - started) / 1000;
      fs.copyFileSync(options.drawing, reference);
      const compared = Date.now();
      const data = await recipe("compare_with_template", { templatePath: reference, limit: 20 });
      return [data.status === "matches" && data.findingTotal === 0, { status: data.status, makingSeconds, seconds: (Date.now() - compared) / 1000, items: data.summary?.reduce((n, f) => n + f.inDrawing, 0), unreadable: data.unreadable, made, rows: data.rows }];
    });
    await step("T2 exactly the known changes are found", async () => {
      const random = randomNumbers(20261224);
      const pick = (count, from) => { const all = new Set(); while (all.size < count) all.add(Math.floor(random() * from)); return [...all]; };
      const expected = await write({ code: live.code("someChanges", { layerNumbers: pick(60, 1500).join(", "), textNumbers: pick(7, 100).join(", "), styleNumbers: pick(6, 50).join(", ") }), timeoutSeconds: 300 }, "known changes");
      const started = Date.now();
      const { data, rows } = await allRows("compare_with_template", { templatePath: reference, countObjects: false }, "findingTotal");
      const seconds = (Date.now() - started) / 1000;
      const found = rows.map((row) => `${row.family}|${row.kind}|${row.name}|${(row.differences ?? []).map((d) => d.setting).sort().join(",")}`);
      const [missed, extra] = [expected.filter((row) => !found.includes(row)), found.filter((row) => !expected.includes(row))];
      return [missed.length === 0 && extra.length === 0 && data.findingTotal === expected.length, { expected: expected.length, found: data.findingTotal, listed: found.length, seconds, missed: missed.slice(0, 20), extra: extra.slice(0, 20), unreadable: data.unreadable }];
    });
    const { templates } = installed();
    for (const template of templates) await step(`T3 installed template ${path.basename(template)}`, async () => {
      const started = Date.now();
      const data = await recipe("compare_with_template", { templatePath: template, limit: 3 });
      return [data.success === true && !Object.keys(data.unreadable ?? {}).length, { seconds: (Date.now() - started) / 1000, totals: data.totals, unreadable: data.unreadable }];
    });
  }

  // --- B: a large survey -----------------------------------------------------------------
  if (wants("asbuilt")) {
    const surveyed = {};
    const level = (i, j) => { const [x, y] = [5000 + 2 * i, 5000 + 2 * j]; return 100 + 3 * Math.sin((x - 5000) / 40) + 2 * Math.cos((y - 5000) / 25) - 0.025 * Math.abs(y - 5060); };
    const random = randomNumbers(424242);
    const normal = () => Math.sqrt(-2 * Math.log(1 - random())) * Math.cos(2 * Math.PI * random());
    // On an edge of the grid, which is an edge of a triangle however the squares are divided: the design height is linear there.
    const rows = [];
    const taken = new Set();
    while (rows.length < 4000) {
      const [i, j, t, alongX] = [Math.floor(random() * 100), Math.floor(random() * 60), 0.1 * Math.floor(random() * 10), random() < 0.5];
      const key = alongX || t === 0 ? `x${i}/${j}/${t === 0 ? 0 : t}` : `y${i}/${j}/${t}`;
      if (taken.has(key)) continue;
      taken.add(key);
      const design = alongX ? level(i, j) + t * (level(i + 1, j) - level(i, j)) : level(i, j) + t * (level(i, j + 1) - level(i, j));
      const n = rows.length;
      const wanted = n % 400 === 7 ? 0.9 : 0.002 + 0.006 * normal();
      const z = Math.round((design + wanted) * 1e4) / 1e4;
      rows.push({ x: 5000 + 2 * (i + (alongX ? t : 0)), y: 5000 + 2 * (j + (alongX ? 0 : t)), z, deviation: z - design, kind: n % 5 === 0 ? 1 : 0, code: n % 5 === 0 ? ["EDGE", "AXIS", "KERB"][Math.floor(random() * 3)] : "" });
    }
    const outside = Array.from({ length: 30 }, (_, i) => ({ x: 5000 + i * 5, y: 4990, z: 100, kind: 0, code: "" }));
    const flat = Array.from({ length: 12 }, (_, i) => ({ x: 5011 + 10 * i, y: 5007, z: 0, kind: 0, code: "" }));
    const statistics = (values) => {
      const mean = values.reduce((sum, v) => sum + v, 0) / values.length;
      const absolute = values.map(Math.abs).sort((a, b) => a - b);
      return { mean, min: Math.min(...values), max: Math.max(...values), standardDeviation: Math.sqrt(values.reduce((sum, v) => sum + (v - mean) ** 2, 0) / (values.length - 1)),
        rootMeanSquare: Math.sqrt(values.reduce((sum, v) => sum + v * v, 0) / values.length), absolute95: absolute[Math.ceil(absolute.length * 0.95) - 1] };
    };
    const alike = (a, b, tolerance = 2e-4) => a && Object.keys(b).every((key) => near(a[key], b[key], tolerance));
    await need("B1 a curved surface and 4042 surveyed points", async () => {
      const surface = await make("curved", {}, "curved surface");
      surveyed.surface = surface.handle;
      const all = [...rows, ...outside, ...flat];
      let made = 0;
      for (let i = 0; i < all.length; i += 1000)
        made += await write({ code: live.code("survey", { points: tuples(all.slice(i, i + 1000).map((p) => [p.x, p.y, p.z, String(p.kind), `"${p.code}"`])) }), saveDrawing: i + 1000 >= all.length, timeoutSeconds: 300 }, `survey points from ${i}`);
      return [surface.vertices === 6161 && surface.triangles === 12000 && made === all.length, { surface, made }];
    });
    const check = { designSurfaceHandle: surveyed.surface, layerFilter: `${PREFIX}_Survey`, includeCogoPoints: false, includeXrefs: false, lowerTolerance: -0.01, upperTolerance: 0.01, outlierLimit: 0.5 };
    /** The counts and statistics that must come out for these points. */
    const compare = (data, points) => {
      const kept = points.filter((p) => Math.abs(p.deviation) <= 0.5);
      const above = kept.filter((p) => p.deviation > 0.0101).length;
      const below = kept.filter((p) => p.deviation < -0.0101).length;
      const expected = { compared: kept.length, outliers: points.length - kept.length, above, below };
      return { ok: Object.entries(expected).every(([key, value]) => data.counts[key] === value) && alike(data.height, statistics(kept.map((p) => p.deviation))), expected, statistics: statistics(kept.map((p) => p.deviation)) };
    };
    const [plain, marks] = [rows.filter((p) => p.kind === 0), rows.filter((p) => p.kind === 1)];
    await step("B2 3200 points against the curved surface", async () => {
      const started = Date.now();
      const data = await recipe("as_built_check", { ...check, includeBlocks: false, saveRows: true, limit: 5 });
      const result = compare(data, plain);
      return [result.ok && data.counts.outsideDesignSurface === outside.length && data.counts.withoutHeight === flat.length && data.status === "findings", { seconds: (Date.now() - started) / 1000, counts: data.counts, height: data.height, result, saved: data.saved, warnings: data.warnings }];
    });
    await step("B3 800 blocks with written heights, by code", async () => {
      const data = await recipe("as_built_check", { ...check, includePoints: false, blockNames: `${PREFIX}_Mark`, codeAttributeTag: "CODE", elevationAttributeTag: "HEIGHT", groupBy: "code", limit: 5 });
      const result = compare(data, marks);
      const groups = ["AXIS", "EDGE", "KERB"].map((code) => { const kept = marks.filter((p) => p.code === code && Math.abs(p.deviation) <= 0.5); return { code, points: kept.length, out: kept.filter((p) => Math.abs(p.deviation) > 0.0101).length, height: statistics(kept.map((p) => p.deviation)) }; });
      return [result.ok && data.groups.length === 3 && groups.every((g, i) => data.groups[i].group === g.code && data.groups[i].points === g.points && data.groups[i].outOfTolerance === g.out && alike(data.groups[i].height, g.height)), { counts: data.counts, groups: data.groups, expected: groups }];
    });
    await step("B4 by station along an arc, all rows page by page", async () => {
      const axis = await alignment("SurveyAxis", [[4995, 5020, 0, 0, 0], [5100, 5095, 90, 0, 0], [5205, 5020, 0, 0, 0]]);
      const params = { ...check, includeBlocks: false, alignmentHandle: axis.handle, minOffset: -12, maxOffset: 12, groupBy: "station", stationInterval: 50, view: "all", sortBy: "station" };
      const { data, rows: all } = await allRows("as_built_check", params, "rowTotal");
      const bad = all.filter((row) => !plain.some((p) => near(p.x, row.x, 1e-3) && near(p.y, row.y, 1e-3) && near(p.deviation, row.deviation, 1.5e-4)));
      const ordered = all.every((row, i) => i === 0 || row.rawStation >= all[i - 1].rawStation - 1e-4);
      const grouped = data.groups.reduce((sum, g) => sum + g.points, 0);
      return [all.length > 300 && all.length === data.rowTotal && bad.length === 0 && ordered && grouped === data.counts.compared && all.every((row) => Math.abs(row.offset) <= 12.0001), { rows: all.length, bad: bad.slice(0, 5), counts: data.counts, groups: data.groups.map((g) => [g.group, g.points]) }];
    });
    await step("B5 the same survey from a file that is not open", async () => {
      const copy = path.join(options.out, `mcp_smoke_survey_${STAMP}.dwg`);
      fs.copyFileSync(options.drawing, copy);
      const started = Date.now();
      const result = compare(await recipe("as_built_check", { ...check, includeBlocks: false, surveyDrawingPath: copy, limit: 5 }), plain);
      return [result.ok, { seconds: (Date.now() - started) / 1000, result }];
    });
  }

  // --- L: LandXML with everything -----------------------------------------------------------
  if (wants("landxml")) await step("L1 a file with every kind of element", async () => {
    const axis = await alignment("Xml", bend);
    const design = await profile("XmlDesign", axis.handle, [[0, 100, 0], [110, 102, 20], [250, 102.5, 40], [round3(axis.endStation - 0.001), 104, 0]]);
    const extra = await make("rarities", { alignment: axis.handle, profile: design }, "station equations and other vertical curves");
    const edge = (await write({ skill: "create_offset_alignments", params: { parentAlignmentHandle: axis.handle, offsets: [[`${PREFIX}_XmlEdge`, 3.5]] } }, "offset alignment")).created[0].handle;
    const surface = await make("curved", { prefix: `${PREFIX}_Xml` }, "curved surface");
    const hole = await make("hole", { surface: surface.handle }, "a hole in it");
    await write({ skill: "create_cogo_points", params: { points: [[1100, 1980, 100.1, `${PREFIX}_Code <&"> ő`], [1120, 2010, 100.2, `${PREFIX}_Code2`]].map(([x, y, z, text]) => [x, y, round3(groundElevation(x, y) + z - 100), text]) } }, "COGO points");
    const points = await make("group", {}, "point group");
    const file = path.join(options.out, "everything.xml");
    const data = await recipe("export_landxml", { outputPath: file, alignmentHandles: [axis.handle, edge], profiles: "all", surfaceHandles: [surface.handle, styles.surface], pointGroupNames: [`${PREFIX}_Group`], epsg: 23700 });
    const text = data.success ? fs.readFileSync(file, "utf8") : "";
    const count = (name) => (text.match(new RegExp(`<${name}[ >]`, "g")) ?? []).length;
    const kinds = Object.fromEntries(["StaEquation", "Spiral", "Curve", "ParaCurve", "UnsymParaCurve", "CircCurve", "PVI", "CgPoint", "F", "P"].map((name) => [name, count(name)]));
    return [data.success === true && points === 2 && kinds.StaEquation >= 2 && kinds.Spiral === 2 && kinds.ParaCurve === 2 && kinds.UnsymParaCurve === 1 && kinds.CircCurve === 1 && kinds.F === hole.visible + 320
      && data.alignments.every((a) => a.largestDifference < 0.001 && a.profiles.every((p) => p.largestDifference < 0.001)), { extra, hole, kinds, data }];
  });

  // --- K: surfaces without a visible triangle ------------------------------------------------
  if (wants("emptysurfaces")) {
    const handles = await make("empties", {}, "surfaces without a visible triangle");
    for (const [i, kind] of ["nothing", "two points", "all hidden"].entries()) await step(`K${i + 1} export of a surface with ${kind}`, async () => {
      const file = path.join(options.out, `empty-${i}.xml`);
      const data = live.payload(await live.call("civil3d_query", { skill: "export_landxml", params: { outputPath: file, surfaceHandles: [handles[i]] }, timeoutSeconds: 120 }));
      return [data?.success === false && /no visible triangles/.test(data.error) && !fs.existsSync(file), { data }];
    });
  }

  // --- M: Civil 3D's own drawings ------------------------------------------------------------
  if (["samples", "samplestyles", "sampleprofiles"].some(wants)) {
    const { samples } = installed();
    if (!samples) print("M1 tutorial drawings", "skip", { reason: "no folder with tutorial drawings found; give one with --samples" });
    else {
      const files = fs.readdirSync(samples).filter((name) => /\.dwg$/i.test(name) && new RegExp(options.files, "i").test(name) && fs.statSync(path.join(samples, name)).size < 80e6);
      print("M0 tutorial drawings", "info", { files });
      for (const file of files) {
        const drawingFile = path.join(samples, file);
        const seen = { files: file, recipes: {}, errors: [] };
        /** One recipe on the file; an error is collected, and its answer returned when there is one. */
        const run = async (skill, params, look) => {
          const started = Date.now();
          const reply = await live.call("civil3d_query", { drawingFile, skill, params, timeoutSeconds: 300 });
          const entry = (seen.recipes[skill] ??= { calls: 0, ms: 0, statuses: {} });
          entry.calls++;
          entry.ms += Date.now() - started;
          const data = reply.isError ? null : live.payload(reply);
          const status = reply.isError ? "ERROR" : data.success === false ? "refused" : data.status ?? "ok";
          entry.statuses[status] = (entry.statuses[status] ?? 0) + 1;
          if (reply.isError || data.success === false) seen.errors.push({ skill, params, error: reply.error?.message ?? data?.error });
          else look?.(data, entry);
          return data;
        };
        if (wants("samples")) await step(`M1 ${file}`, async () => {
          const axes = (await run("list_alignments", {}))?.alignments ?? [];
          for (const axis of axes.slice(0, 40)) await run("superelevation_audit", { alignmentHandle: axis.handle, flatCrossSlopePercent: 0.5, maxCrossSlopePercent: 4, rotatedWidth: 3.5, limit: 20 }, (data, entry) => {
            if (data.status === "noSuperelevation") return;
            (entry.found ??= []).push({ axis: axis.name, status: data.status, columns: data.segmentColumns.length, critical: data.criticalTotal, midpoints: data.midpointsChecked, findings: data.findingCounts, issues: data.issues, zero: data.zeroSegments });
          });
          const roads = (await run("corridor_summary", { limit: 20 }))?.corridors ?? [];
          for (const road of roads) {
            await run("corridor_region_inventory", { corridorHandle: road.handle }, (data, entry) => { (entry.found ??= []).push({ road: road.name, findings: data.findings?.length, regions: data.regions?.length }); });
            const audit = await run("corridor_target_audit", { corridorHandle: road.handle, projectTargets: true }, (data, entry) => {
              (entry.found ??= []).push({ road: road.name, warnings: data.warningCounts, types: [...new Set((data.targetMappings ?? []).flatMap((slot) => slot.targets.map((t) => `${slot.targetType}:${t.type ?? t.objectType ?? t.className}`)))] });
            });
            const slots = (audit?.targetMappings ?? []).filter((slot) => slot.targetIdCount > 0 && ["Offset", "Elevation"].includes(slot.targetType));
            for (const slot of slots.slice(0, 8)) await run(slot.targetType === "Offset" ? "corridor_offset_check" : "corridor_elevation_check",
              { corridorHandle: road.handle, regionGuid: slot.regionGuid, regionSlot: slot.regionSlot, ...(slot.targetType === "Offset" ? {} : { edgeCode: "ETW" }), limit: 2 },
              (data, entry) => { (entry.found ??= []).push({ road: road.name, slot: slot.parameterDisplayName, part: slot.subassemblyName, status: data.status, counts: data.counts, targets: data.targets?.filter((t) => t.error) }); });
          }
          const terrains = ((await run("list_surfaces", {}))?.surfaces ?? []).filter((item) => /tin/i.test(item.type ?? "") && !/volume/i.test(item.type ?? ""));
          const surfaces = terrains.filter((item) => item.numberOfPoints > 0);
          // A surface without points has nothing to write; the recipe has to say so.
          const empty = terrains.find((item) => !(item.numberOfPoints > 0));
          if (empty) {
            const reply = await live.call("civil3d_query", { drawingFile, skill: "export_landxml", params: { outputPath: path.join(options.out, "empty.xml"), surfaceHandles: [empty.handle] }, timeoutSeconds: 300 });
            const data = reply.isError ? null : live.payload(reply);
            seen.empty = { surface: empty.name, answer: reply.error?.message ?? data?.error ?? data };
            if (data?.success !== false) seen.errors.push({ skill: "export_landxml", params: { surfaceHandles: [empty.handle] }, error: "an empty surface was not refused in words" });
          }
          if (axes.length + surfaces.length > 0) await run("export_landxml", { outputPath: path.join(options.out, `${file.replace(/\.dwg$/i, "")}.xml`), alignmentHandles: axes.slice(0, 60).map((a) => a.handle), profiles: "all", surfaceHandles: surfaces.slice(0, 5).map((s) => s.handle), maxFaces: 400000 },
            (data, entry) => { entry.found = { alignments: data.alignments?.length, surfaces: data.surfaces?.length, worst: Math.max(0, ...(data.alignments ?? []).map((a) => a.largestDifference)), worstProfile: Math.max(0, ...(data.alignments ?? []).flatMap((a) => a.profiles.map((p) => p.largestDifference))), verticalSteps: (data.alignments ?? []).flatMap((a) => a.profiles.filter((p) => p.verticalSteps).map((p) => ({ profile: p.name, steps: p.verticalSteps, highest: p.highestVerticalStep }))), warnings: data.warnings }; });
          return [seen.errors.length === 0, seen];
        });
        if (wants("sampleprofiles")) await note(`P1 ${file}`, async () => live.payload(await live.call("civil3d_query", { drawingFile, code: live.code("profileSteps"), timeoutSeconds: 300 })));
        if (wants("samplestyles")) await step(`N1 ${file}`, async () => {
          const data = await run("compare_with_template", { templatePath: options.drawing, limit: 1, countObjects: false });
          // Two object layer settings cannot be read from the tutorial drawings (seen in three of them).
          const unread = Object.keys(data?.unreadable ?? {}).filter((key) => !["drawing:objectLayers.Assembly", "drawing:objectLayers.Corridor"].includes(key));
          return [data?.success === true && !unread.length, { totals: data?.totals, unreadable: data?.unreadable, errors: seen.errors.filter((e) => e.skill === "compare_with_template") }];
        });
      }
    }
  }
});
