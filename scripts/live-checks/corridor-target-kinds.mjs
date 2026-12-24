#!/usr/bin/env node
// Live check of the corridor and profile recipes on the cases that profile-and-region-edits.mjs left
// out, and of undoWriteId on corridor writes, through this checkout's built server, in a throwaway
// drawing that the live smoke test made (it needs the smoke test's ground surface).
//
//   npm run build
//   node scripts/live-checks/corridor-target-kinds.mjs --port <port> --drawing <mcp_smoke*.dwg> [--out <folder>] [--only targets,reread,surface,offset,spirals,undo,afterundo]
//   node scripts/live-checks/corridor-target-kinds.mjs --bodies <folder>   (only writes the C# bodies, for the check in tests/skills)
//
// It makes its own objects, all named MCP_Gap_<time>, and saves them in the throwaway drawing.
//
//   T  targets: offset alignment, own alignment, profile of the axis and of the other alignment, feature
//      lines without and with arcs, 2D polylines; each built edge is measured without a recipe as well.
//      Then the targets move, and wrong targets are refused
//   X  reread: a 3D polyline moves unnoticed; which change of the region makes Civil 3D build it anew,
//      and does the region keep its sections and settings
//   G  surface: a daylight subassembly on the ground plane, then on another surface
//   O  offset: an assembly with an offset assembly, its slots, its baseline and what the recipes say of it
//   R  spirals: spacing on spirals, sections at superelevation stations and on target curves, a profile
//      edit and targets with spirals on an axis with spirals
//   U  undo: a target change, a new frequency, a profile edit and a new corridor of some 500 sections,
//      each with its rebuild, compared by every built point in the drawing and in the saved file
//   H  afterundo: one change of a region after another, each previewed, then made, undone and rebuilt
//      again. Each rebuild after must give the corridor of before: a value that only looks like the old one shows here
// A data reference cannot be made here: DataShortcuts.CreateReference needs an active data shortcut
// project, which is a setting of the computer and not of the drawing.
import { doubles, ID, near, parseArguments, pause, round3, runCheck, same, STAMP, StopRun, STYLES } from "./harness.mjs";

const NAME = "corridor-target-kinds";
const PREFIX = `MCP_Gap_${STAMP}`;
const LANE = "Subassembly.LaneSuperelevationAOR";

const LANES = `// A stock lane that takes a width and an elevation target, on both sides.
void Lanes(Assembly assembly, string name, Point3d place)
{
    var laneId = CivilDoc.SubassemblyCollection.ImportStockSubassembly(name + "_Right", "${LANE}", place);
    var lane = (Autodesk.Civil.DatabaseServices.Subassembly)Transaction.GetObject(laneId, OpenMode.ForWrite);
    lane.Side = SubassemblySideType.Right;
    assembly.AddSubassembly(laneId);
    foreach (ObjectId id in assembly.MirrorSubassembly(laneId).GetSubassemblyIds())
        ((Autodesk.Civil.DatabaseServices.Subassembly)Transaction.GetObject(id, OpenMode.ForWrite)).Name = name + "_Left";
}
`;

const BODIES = {
  styles: STYLES,

  // Along the axis, on its right side: a 3D polyline with 5 m chords and a feature line from it, a
  // polyline with the axis' own arc and a feature line from that, and an old-style 2D polyline.
  // All run 5 units past both ends of the axis.
  lines: ["write", `${ID}var axis = (Alignment)Transaction.GetObject(Id("$alignment"), OpenMode.ForRead);
var design = (Profile)Transaction.GetObject(Id("$profile"), OpenMode.ForRead);
var space = (BlockTableRecord)Transaction.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(Database), OpenMode.ForWrite);
Point3d At(double station, double offset, double z) { double x = 0, y = 0; axis.PointLocation(station, offset, ref x, ref y); return new Point3d(x, y, z); }
ObjectId Keep(Entity entity) { var id = space.AppendEntity(entity); Transaction.AddNewlyCreatedDBObject(entity, true); return id; }
var (start, end) = (axis.StartingStation, axis.EndingStation);
var chords = new List<Point3d>();
var n = (int)Math.Ceiling((end - start) / 5);
for (var i = 0; i <= n; i++)
{
    var station = start + (end - start) * i / n;
    chords.Add(At(station, 4.0 + 1.0 * i / n, design.ElevationAt(Math.Min(Math.Max(station, design.StartingStation), design.EndingStation)) - 0.15));
}
chords.Insert(0, chords[0] + (chords[0] - chords[1]).GetNormal() * 5);
chords.Add(chords[chords.Count - 1] + (chords[chords.Count - 1] - chords[chords.Count - 2]).GetNormal() * 5);
var spatialId = Keep(new Polyline3d(Poly3dType.SimplePoly, new Point3dCollection(chords.ToArray()), false));
var straightId = FeatureLine.Create("$prefix_Straight", spatialId);

AlignmentSubEntityArc arc = null;
for (var i = 0; i < axis.Entities.Count; i++)
{
    var entity = axis.Entities.GetEntityByOrder(i);
    for (var j = 0; j < entity.SubEntityCount; j++) if (entity[j] is AlignmentSubEntityArc found) arc = found;
}
var bulge = Math.Tan(Math.Abs(arc.Delta) / 4) * (arc.Clockwise ? -1 : 1);
Point3d[] Corners(double offset)
{
    var (a, b, c, d) = (At(start, offset, 0), At(arc.StartStation, offset, 0), At(arc.EndStation, offset, 0), At(end, offset, 0));
    return new[] { a + (a - b).GetNormal() * 5, b, c, d + (d - c).GetNormal() * 5 };
}
Polyline Plan(double offset)
{
    var line = new Polyline();
    var corners = Corners(offset);
    for (var i = 0; i < corners.Length; i++) line.AddVertexAt(i, new Point2d(corners[i].X, corners[i].Y), i == 1 ? bulge : 0, 0, 0);
    return line;
}
var planId = Keep(Plan(5.5));
var arcsId = FeatureLine.Create("$prefix_Arcs", planId);
var arcs = (FeatureLine)Transaction.GetObject(arcsId, OpenMode.ForWrite);
var length = arcs.Length2D;
// One grade along the whole line, so that the height follows from the distance along it alone.
var points = arcs.GetPoints(Autodesk.Civil.FeatureLinePointType.AllPoints);
var radius = arc.Radius + (arc.Clockwise ? -5.5 : 5.5);
var distances = new[] { 0, 5 + arc.StartStation - start, 5 + arc.StartStation - start + radius * Math.Abs(arc.Delta), length };
for (var i = 0; i < points.Count; i++) arcs.SetPointElevation(i, 99.4 + 0.01 * distances[i]);
var oldId = Keep(new Polyline2d(Poly2dType.SimplePoly, new Point3dCollection(Corners(5.0)), 0, false, 0, 0, new DoubleCollection(new[] { 0, bulge, 0, 0 })));
return new { spatial = spatialId.Handle.ToString(), straight = straightId.Handle.ToString(), plan = planId.Handle.ToString(), arcs = arcsId.Handle.ToString(), old = oldId.Handle.ToString(),
    arcPoints = points.Count, curves = arcs.CurvesCount, length, expectedLength = distances[2] + end - arc.EndStation + 5, arcStart = arc.StartStation, arcEnd = arc.EndStation, radius = arc.Radius, clockwise = arc.Clockwise };`],

  // Lanes on both sides of an axis, one region, with a corridor surface of the top links when asked.
  corridor: ["write", `${ID}${LANES}var assemblyId = CivilDoc.AssemblyCollection.Add("$prefix_$name", AssemblyType.UndividedCrownedRoad, new Point3d(900, $y, 0));
Lanes((Assembly)Transaction.GetObject(assemblyId, OpenMode.ForWrite), "$prefix_$name", new Point3d(900, $y, 0));
var corridorId = CivilDoc.CorridorCollection.Add("$prefix_$name", "Axis", Id("$alignment"), Id("$profile"), "Whole", assemblyId);
var corridor = (Corridor)Transaction.GetObject(corridorId, OpenMode.ForWrite);
var region = corridor.Baselines[0].BaselineRegions[0];
if ($spacing > 0)
{
    var setting = region.AppliedAssemblySetting;
    setting.CorridorAlongCurvesOption = CorridorAlongCurveOption.CurveAtIncrement;
    setting.FrequencyAlongTangents = setting.FrequencyAlongCurves = setting.FrequencyAlongSpirals = setting.FrequencyAlongProfileCurves = $spacing;
    // Link codes exist only after the first build.
    corridor.Rebuild();
    var top = corridor.CorridorSurfaces.Add("$prefix_$name_Top");
    top.AddLinkCode("Top", true);
}
corridor.Rebuild();
return new { success = true, corridor = corridor.Handle.ToString(), region = region.RegionGUID.ToString(), right = "$prefix_$name_Right", left = "$prefix_$name_Left", stations = region.SortedStations().Length,
    slots = region.GetTargets().Cast<SubassemblyTargetInfo>().Select(t => new { t.LogicalName, type = t.TargetType.ToString(), t.SubassemblyName, t.AssemblyGroupName }).ToList() };`],

  // The built points with a code on one side: [station, offset, height, then the same point's station,
  // offset and design height on another alignment, then its distance and height from a line], null where there is none.
  edges: ["query", `${ID}var corridor = (Corridor)Transaction.GetObject(Id("$corridor"), OpenMode.ForRead);
var other = "$other" == "" ? null : (Alignment)Transaction.GetObject(Id("$other" == "" ? "0" : "$other"), OpenMode.ForRead);
var profile = "$levels" == "" ? null : (Profile)Transaction.GetObject(Id("$levels" == "" ? "0" : "$levels"), OpenMode.ForRead);
var line = "$line" == "" ? null : (Curve)Transaction.GetObject(Id("$line" == "" ? "0" : "$line"), OpenMode.ForRead);
var baseline = corridor.Baselines[0];
var rows = new List<double?[]>();
foreach (var station in baseline.SortedStations().Distinct())
    foreach (AppliedSubassembly part in baseline.GetAppliedAssemblyAtStation(station).GetAppliedSubassemblies())
        foreach (CalculatedPoint p in part.Points)
        {
            var at = p.StationOffsetElevationToBaseline;
            if (at.Y * $side <= 0 || !p.CorridorCodes.Cast<string>().Contains("$code")) continue;
            var row = new double?[8];
            (row[0], row[1], row[2]) = (station, at.Y, p.XYZ.Z);
            if (other != null)
            {
                double s = 0, o = 0;
                try
                {
                    other.StationOffset(p.XYZ.X, p.XYZ.Y, ref s, ref o);
                    (row[3], row[4]) = (s, o);
                    if (profile != null && s >= profile.StartingStation && s <= profile.EndingStation) row[5] = profile.ElevationAt(s);
                }
                catch (Autodesk.Civil.PointNotOnEntityException) { }
            }
            if (line != null)
            {
                var close = line.GetClosestPointTo(new Point3d(p.XYZ.X, p.XYZ.Y, 0), Vector3d.ZAxis, false);
                (row[6], row[7]) = (Math.Sqrt((close.X - p.XYZ.X) * (close.X - p.XYZ.X) + (close.Y - p.XYZ.Y) * (close.Y - p.XYZ.Y)), close.Z);
            }
            rows.Add(row);
        }
return new { corridor.IsOutOfDate, rows };`],

  liftFeature: ["write", `${ID}var line = (FeatureLine)Transaction.GetObject(Id("$line"), OpenMode.ForWrite);
var points = line.GetPoints(Autodesk.Civil.FeatureLinePointType.AllPoints);
for (var i = 0; i < points.Count; i++) line.SetPointElevation(i, points[i].Z + $by);
return new { points = points.Count, corridorOutOfDate = ((Corridor)Transaction.GetObject(Id("$corridor"), OpenMode.ForRead)).IsOutOfDate };`],

  liftSpatial: ["write", `${ID}var line = (Polyline3d)Transaction.GetObject(Id("$line"), OpenMode.ForWrite);
var n = 0;
foreach (ObjectId id in line)
{
    var vertex = (PolylineVertex3d)Transaction.GetObject(id, OpenMode.ForWrite);
    vertex.Position += new Vector3d(0, 0, $by);
    n++;
}
return new { points = n, corridorOutOfDate = ((Corridor)Transaction.GetObject(Id("$corridor"), OpenMode.ForRead)).IsOutOfDate };`],

  // One way to make Civil 3D take a region as changed, then a rebuild. Everything is put back to what it was.
  mark: ["write", `${ID}var corridor = (Corridor)Transaction.GetObject(Id("$corridor"), OpenMode.ForWrite);
var region = corridor.Baselines[0].BaselineRegions[0];
var setting = region.AppliedAssemblySetting;
var (start, end, tangents, rule) = (region.StartStation, region.EndStation, setting.FrequencyAlongTangents, setting.CorridorAlongCurvesOption);
var sections = region.SortedStations().Length;
var was = corridor.IsOutOfDate;
var ways = new Dictionary<string, Action>
{
    ["nothing"] = () => { },
    ["endStation"] = () => { region.EndStation = end - 0.01; region.EndStation = end; },
    ["station"] = () => { region.AddStation(start + 1.2345, "MCP"); region.DeleteStation(start + 1.2345); },
    ["processing"] = () => { region.NeedsProcessing = false; region.NeedsProcessing = true; },
    ["spacing"] = () => { setting.FrequencyAlongTangents = tangents * 2; setting.FrequencyAlongTangents = tangents; },
    ["rule"] = () => { setting.CorridorAlongCurvesOption = rule == CorridorAlongCurveOption.CurveBoth ? CorridorAlongCurveOption.CurveAtIncrement : CorridorAlongCurveOption.CurveBoth; setting.CorridorAlongCurvesOption = rule; },
    ["targets"] = () =>
    {
        var kept = region.GetTargets();
        var empty = region.GetTargets();
        foreach (SubassemblyTargetInfo info in empty) if (info.TargetIds.Count > 0) info.TargetIds = new ObjectIdCollection();
        region.SetTargets(empty);
        region.SetTargets(kept);
    },
};
ways["$way"]();
var marked = corridor.IsOutOfDate;
corridor.Rebuild();
return new { was, marked, sectionsBefore = sections, sectionsAfter = region.SortedStations().Length, sameEnds = region.StartStation == start && region.EndStation == end,
    added = region.AdditionalStations().Length, targets = region.GetTargets().Cast<SubassemblyTargetInfo>().Sum(t => t.TargetIds.Count), regions = corridor.Baselines[0].BaselineRegions.Count };`],

  // One change of the only region, with its rebuild.
  change: ["write", `${ID}var corridor = (Corridor)Transaction.GetObject(Id("$corridor"), OpenMode.ForWrite);
var region = corridor.Baselines[0].BaselineRegions[0];
var setting = region.AppliedAssemblySetting;
var ways = new Dictionary<string, Action>
{
    ["nothing"] = () => { },
    ["tangents"] = () => setting.FrequencyAlongTangents = 2,
    ["curves"] = () => setting.FrequencyAlongCurves = 2,
    ["profileCurves"] = () => setting.FrequencyAlongProfileCurves = 2,
    ["geometryPoints"] = () => setting.AppliedAdjacentToOffsetTargetStartEnd = !setting.AppliedAdjacentToOffsetTargetStartEnd,
    ["horizontalPoints"] = () => setting.AppliedAtHorizontalGeometryPoints = !setting.AppliedAtHorizontalGeometryPoints,
    ["end"] = () => region.EndStation -= 20,
    ["station"] = () => region.AddStation(region.StartStation + 1.2345, "MCP"),
    ["target"] = () =>
    {
        var slots = region.GetTargets();
        foreach (SubassemblyTargetInfo info in slots)
            if (info.TargetType == SubassemblyLogicalNameType.Offset && info.SubassemblyName.EndsWith("_Right")) info.TargetIds = new ObjectIdCollection(new[] { Id("$other") });
        region.SetTargets(slots);
    },
};
ways["$way"]();
corridor.Rebuild();
return region.SortedStations().Length;`],

  // The curve rule, which a preview may not change.
  changeCurveRule: ["write", `${ID}var corridor = (Corridor)Transaction.GetObject(Id("$corridor"), OpenMode.ForWrite);
var region = corridor.Baselines[0].BaselineRegions[0];
region.AppliedAssemblySetting.CorridorAlongCurvesOption = CorridorAlongCurveOption.CurveBoth;
region.AppliedAssemblySetting.MODAlongCurves = 0.01;
corridor.Rebuild();
return region.SortedStations().Length;`],

  // Sets the spacing to what it already shows, at once or by way of another value.
  setAgain: ["write", `${ID}var corridor = (Corridor)Transaction.GetObject(Id("$corridor"), OpenMode.ForWrite);
var setting = corridor.Baselines[0].BaselineRegions[0].AppliedAssemblySetting;
var (tangents, curves, spirals, profileCurves) = (setting.FrequencyAlongTangents, setting.FrequencyAlongCurves, setting.FrequencyAlongSpirals, setting.FrequencyAlongProfileCurves);
if ($detour)
{
    setting.FrequencyAlongTangents = tangents + 1;
    setting.FrequencyAlongCurves = curves + 1;
    setting.FrequencyAlongSpirals = spirals + 1;
    setting.FrequencyAlongProfileCurves = profileCurves + 1;
}
setting.FrequencyAlongTangents = tangents;
setting.FrequencyAlongCurves = curves;
setting.FrequencyAlongSpirals = spirals;
setting.FrequencyAlongProfileCurves = profileCurves;
return new { tangents, curves, spirals, profileCurves };`],

  // What the calls of corridor_target_audit give for each kind of line.
  curveCalls: ["query", `${ID}object Read(Func<object> value) { try { return value(); } catch (System.Exception ex) when (ex is not OperationCanceledException) { return ex.GetType().Name + ": " + ex.Message; } }
return new[] { $handles }.Select(handle => (Curve)Transaction.GetObject(Id(handle), OpenMode.ForRead)).Select(c => new { type = c.GetType().Name, start = Read(() => c.StartParam), end = Read(() => c.EndParam),
    length = Read(() => c.GetDistanceAtParameter(c.EndParam)), first = Read(() => c.GetPointAtDist(0).ToString()), middle = Read(() => c.GetPointAtDist(c.GetDistanceAtParameter(c.EndParam) / 2).ToString()),
    last = Read(() => c.GetPointAtDist(c.GetDistanceAtParameter(c.EndParam)).ToString()), endPoint = Read(() => c.EndPoint.ToString()),
    parameters = Read(() => string.Join(" ", Enumerable.Range(0, 7).Select(i => c.GetPointAtParameter(c.StartParam + (c.EndParam - c.StartParam) * i / 6).ToString()))) }).ToList();`],

  widerOffset: ["write", `${ID}var line = (Alignment)Transaction.GetObject(Id("$other"), OpenMode.ForWrite);
line.OffsetAlignmentInfo.NominalOffset = $by;
return new { offset = line.OffsetAlignmentInfo.NominalOffset, corridorOutOfDate = ((Corridor)Transaction.GetObject(Id("$corridor"), OpenMode.ForRead)).IsOutOfDate };`],

  // Lanes with the first stock side slope that has a surface slot, on both sides.
  daylight: ["write", `${ID}${LANES}var tried = new List<object>();
var n = 0;
foreach (var className in new[] { "DaylightStandard", "DaylightGeneral", "DaylightMaxWidth", "DaylightInsideROW", "BasicSideSlopeCutDitch", "LinkSlopeToSurface", "LinkSlopetoSurface", "DaylightBench" })
{
    n++;
    var place = new Point3d(900, 2700 + 20 * n, 0);
    ObjectId slopeId;
    try { slopeId = CivilDoc.SubassemblyCollection.ImportStockSubassembly("$prefix_Slope" + n + "_Right", "Subassembly." + className, place); }
    catch (System.Exception ex) when (ex is not OperationCanceledException) { tried.Add(new { className, error = ex.GetType().Name + ": " + ex.Message }); continue; }
    var assemblyId = CivilDoc.AssemblyCollection.Add("$prefix_Slope" + n, AssemblyType.UndividedCrownedRoad, place);
    var assembly = (Assembly)Transaction.GetObject(assemblyId, OpenMode.ForWrite);
    Lanes(assembly, "$prefix_SlopeLane" + n, place);
    var parts = assembly.Groups.Cast<AssemblyGroup>().SelectMany(g => g.GetSubassemblyIds().Cast<ObjectId>())
        .Select(id => (Autodesk.Civil.DatabaseServices.Subassembly)Transaction.GetObject(id, OpenMode.ForWrite)).ToList();
    Autodesk.Civil.DatabaseServices.Point Edge(string side)
    {
        var lane = parts.First(p => p.Name.EndsWith(side));
        for (var i = 0; i < lane.Points.Count; i++) if (lane.Points[i].Codes.Cast<string>().Contains("ETW")) return lane.Points[i];
        return lane.Points[lane.Points.Count - 1];
    }
    var slope = (Autodesk.Civil.DatabaseServices.Subassembly)Transaction.GetObject(slopeId, OpenMode.ForWrite);
    slope.Side = SubassemblySideType.Right;
    assembly.AddSubassembly(slopeId, Edge("_Right"));
    var leftId = assembly.MirrorSubassembly(slopeId, Edge("_Left"));
    ((Autodesk.Civil.DatabaseServices.Subassembly)Transaction.GetObject(leftId, OpenMode.ForWrite)).Name = "$prefix_Slope" + n + "_Left";
    var corridorId = CivilDoc.CorridorCollection.Add("$prefix_Slope" + n, "Axis", Id("$alignment"), Id("$profile"), "Whole", assemblyId);
    var corridor = (Corridor)Transaction.GetObject(corridorId, OpenMode.ForWrite);
    var slots = corridor.Baselines[0].BaselineRegions[0].GetTargets().Cast<SubassemblyTargetInfo>()
        .Select(t => new { t.LogicalName, type = t.TargetType.ToString(), t.SubassemblyName, t.AssemblyGroupName }).ToList();
    tried.Add(new { className, error = slots.Any(s => s.type == "Surface") ? null : "no surface slot" });
    if (!slots.Any(s => s.type == "Surface")) continue;
    corridor.Rebuild();
    var top = corridor.CorridorSurfaces.Add("$prefix_SlopeTop");
    top.AddLinkCode("Top", true);
    corridor.Rebuild();
    return new { success = true, className, corridor = corridor.Handle.ToString(), region = corridor.Baselines[0].BaselineRegions[0].RegionGUID.ToString(), ownSurface = top.SurfaceId.Handle.ToString(), slots, tried };
}
return new { success = false, className = (string)null, corridor = (string)null, region = (string)null, ownSurface = (string)null, slots = (object)null, tried };`],

  // The outermost built point of each side at every station: [station, offset, x, y, z].
  outermost: ["query", `${ID}var corridor = (Corridor)Transaction.GetObject(Id("$corridor"), OpenMode.ForRead);
var baseline = corridor.Baselines[0];
var rows = new List<double[]>();
var codes = new SortedSet<string>(StringComparer.Ordinal);
foreach (var station in baseline.SortedStations().Distinct())
{
    var points = baseline.GetAppliedAssemblyAtStation(station).Points.Cast<CalculatedPoint>().OrderBy(p => p.StationOffsetElevationToBaseline.Y).ToList();
    if (points.Count == 0) continue;
    foreach (var p in new[] { points[0], points[points.Count - 1] })
    {
        rows.Add(new[] { station, p.StationOffsetElevationToBaseline.Y, p.XYZ.X, p.XYZ.Y, p.XYZ.Z });
        foreach (var code in p.CorridorCodes.Cast<string>()) codes.Add(code);
    }
}
return new { codes, rows };`],

  // An offset assembly 15 units to the right with a lane of its own. Each step says what happened.
  offsetCorridor: ["write", `${ID}${LANES}var log = new List<string>();
void Try(string what, Action action) { try { action(); log.Add(what + ": ok"); } catch (System.Exception ex) when (ex is not OperationCanceledException) { log.Add(what + ": " + ex.GetType().Name + " " + ex.Message); } }
var place = new Point3d(900, 2950, 0);
var assemblyId = CivilDoc.AssemblyCollection.Add("$prefix_Side", AssemblyType.UndividedCrownedRoad, place);
var assembly = (Assembly)Transaction.GetObject(assemblyId, OpenMode.ForWrite);
Lanes(assembly, "$prefix_Main", place);
Try("offset assembly", () => assembly.OffsetAssemblies.Add("$prefix_Path", new Vector2d(15, 0.5)));
Try("its lane", () =>
{
    var laneId = CivilDoc.SubassemblyCollection.ImportStockSubassembly("$prefix_PathLane", "${LANE}", place + new Vector3d(15, 0.5, 0));
    ((Autodesk.Civil.DatabaseServices.Subassembly)Transaction.GetObject(laneId, OpenMode.ForWrite)).Side = SubassemblySideType.Right;
    assembly.OffsetAssemblies[0].AddSubassembly(laneId);
});
var corridor = (Corridor)Transaction.GetObject(CivilDoc.CorridorCollection.Add("$prefix_Side", "Axis", Id("$alignment"), Id("$profile"), "Whole", assemblyId), OpenMode.ForWrite);
Try("rebuild", () => corridor.Rebuild());
return new { success = true, corridor = corridor.Handle.ToString(), region = corridor.Baselines[0].BaselineRegions[0].RegionGUID.ToString(), log };`],

  // Alignment and profile of the offset baseline. The API guide knows no call that makes a variable offset
  // baseline; this one is inherited from the main baseline.
  offsetSource: ["write", `${ID}var corridor = (Corridor)Transaction.GetObject(Id("$corridor"), OpenMode.ForWrite);
var log = new List<string>();
foreach (OffsetBaseline offset in corridor.Baselines[0].BaselineRegions[0].OffsetBaselines)
{
    try { offset.SetAlignmentAndProfile(Id("$other"), Id("$levels")); log.Add("set"); }
    catch (System.Exception ex) when (ex is not OperationCanceledException) { log.Add(ex.GetType().Name + ": " + ex.Message); }
}
if (log.Contains("set")) corridor.Rebuild();
return new { log };`],

  // Heights of the offset assembly by four ways: applied points, feature lines, conversion by the offset baseline, extents.
  offsetHeights: ["query", `${ID}var corridor = (Corridor)Transaction.GetObject(Id("$corridor"), OpenMode.ForRead);
var main = corridor.Baselines[0];
var station = main.SortedStations().OrderBy(s => Math.Abs(s - 100)).First();
object Read(Func<object> value) { try { return value(); } catch (System.Exception ex) when (ex is not OperationCanceledException) { return ex.GetType().Name + ": " + ex.Message; } }
var points = new List<object>();
string lane = null;
foreach (AppliedSubassembly part in main.GetAppliedAssemblyAtStation(station).GetAppliedSubassemblies())
{
    if (((Autodesk.Civil.DatabaseServices.Subassembly)Transaction.GetObject(part.SubassemblyId, OpenMode.ForRead)).AttachedToOffsetAssembly) lane = part.SubassemblyId.Handle.ToString();
    foreach (CalculatedPoint p in part.Points)
        points.Add(new { part = part.SubassemblyId.Handle.ToString(), codes = string.Join("+", p.CorridorCodes.Cast<string>()), soe = p.StationOffsetElevationToBaseline.ToString(), xyz = p.XYZ.ToString() });
}
var lines = new List<object>();
void Lines(string source, BaselineFeatureLines set)
{
    foreach (FeatureLineCollection collection in set.FeatureLineCollectionMap)
        foreach (CorridorFeatureLine line in collection)
            foreach (FeatureLinePoint p in line.FeatureLinePoints)
                if (Math.Abs(p.Station - station) < 0.001) lines.Add(new { source, code = line.CodeName, p.Station, p.Offset, x = p.XYZ.X, y = p.XYZ.Y, z = p.XYZ.Z });
}
var errors = new List<string>();
try { Lines("main", main.MainBaselineFeatureLines); } catch (System.Exception ex) when (ex is not OperationCanceledException) { errors.Add("main: " + ex.Message); }
try { foreach (BaselineFeatureLines set in main.OffsetBaselineFeatureLinesCol) Lines("offset " + Read(() => set.OffsetAlignmentId.IsNull ? set.HardcodedOffsetBaselineName : "along " + set.OffsetAlignmentId.Handle), set); }
catch (System.Exception ex) when (ex is not OperationCanceledException) { errors.Add("offset: " + ex.Message); }
var converted = corridor.Baselines[0].BaselineRegions[0].OffsetBaselines.Cast<OffsetBaseline>()
    .Select(o => new { o.Name, xyz = Read(() => o.StationOffsetElevationToXYZ(new Point3d(station, 0, 0)).ToString()), offset = Read(() => o.GetOffsetElevationFromMainBaselineStation(station).ToString()) }).ToList();
var profile = (Profile)Transaction.GetObject(main.ProfileId, OpenMode.ForRead);
return new { station, lane, profile = profile.ElevationAt(station), points, lines, errors, converted, extents = Read(() => corridor.GeometricExtents.ToString()) };`],

  // Slots, offset baselines and what is built on them.
  offsetState: ["query", `${ID}var corridor = (Corridor)Transaction.GetObject(Id("$corridor"), OpenMode.ForRead);
var region = corridor.Baselines[0].BaselineRegions[0];
string Hex(ObjectId id) => id.IsNull ? null : id.Handle.ToString();
object Read(Func<object> value) { try { return value(); } catch (System.Exception ex) when (ex is not OperationCanceledException) { return ex.GetType().Name + ": " + ex.Message; } }
var slots = region.GetTargets().Cast<SubassemblyTargetInfo>()
    .Select(t => new { t.LogicalName, t.DisplayName, type = t.TargetType.ToString(), t.SubassemblyName, t.AssemblyGroupName, targets = t.TargetIds.Cast<ObjectId>().Select(Hex).ToList() }).ToList();
var offsets = new List<object>();
foreach (OffsetBaseline o in region.OffsetBaselines)
    offsets.Add(new { name = Read(() => o.Name), kind = Read(() => o.BaselineType.ToString()), alignment = Read(() => Hex(o.AlignmentId)), profile = Read(() => Hex(o.ProfileId)),
        start = Read(() => o.StartStation), end = Read(() => o.EndStation), startOnMain = Read(() => o.StartStationOnMainBaseline), endOnMain = Read(() => o.EndStationOnMainBaseline),
        at100 = Read(() => o.GetOffsetElevationFromMainBaselineStation(100).ToString()) });
var station = corridor.Baselines[0].SortedStations().OrderBy(s => Math.Abs(s - 100)).First();
var parts = new List<object>();
foreach (AppliedSubassembly part in corridor.Baselines[0].GetAppliedAssemblyAtStation(station).GetAppliedSubassemblies())
{
    var name = Read(() => ((Autodesk.Civil.DatabaseServices.Subassembly)Transaction.GetObject(part.SubassemblyId, OpenMode.ForRead)).Name);
    parts.Add(new { name, points = part.Points.Cast<CalculatedPoint>().Select(p => new { codes = string.Join("+", p.CorridorCodes.Cast<string>()), offset = p.StationOffsetElevationToBaseline.Y, z = p.XYZ.Z }).ToList() });
}
var assembly = (Assembly)Transaction.GetObject(region.AssemblyId, OpenMode.ForRead);
var groups = assembly.OffsetAssemblies.Cast<OffsetAssembly>().Select(o => new { o.Name, offset = o.Offset.ToString(), groups = o.Groups.Cast<AssemblyGroup>().Select(g => new { g.Name, parts = g.GetSubassemblyIds().Cast<ObjectId>()
    .Select(id => ((Autodesk.Civil.DatabaseServices.Subassembly)Transaction.GetObject(id, OpenMode.ForRead)).Name).ToList() }).ToList() }).ToList();
return new { corridor.IsOutOfDate, slots, corridorSlots = corridor.GetTargets().Count, groups, offsets, station, parts };`],

  // The parts of an alignment and its critical stations.
  axisParts: ["query", `${ID}var axis = (Alignment)Transaction.GetObject(Id("$alignment"), OpenMode.ForRead);
var parts = new List<object>();
for (var i = 0; i < axis.Entities.Count; i++)
{
    var entity = axis.Entities.GetEntityByOrder(i);
    for (var j = 0; j < entity.SubEntityCount; j++) parts.Add(new { type = entity[j].SubEntityType.ToString(), from = entity[j].StartStation, to = entity[j].EndStation });
}
return new { parts, critical = axis.SuperelevationCriticalStations.Cast<SuperelevationCriticalStation>().Select(c => c.Station).ToList() };`],

  critical: ["write", `${ID}var axis = (Alignment)Transaction.GetObject(Id("$alignment"), OpenMode.ForWrite);
foreach (var station in new double[] { $stations })
    axis.SuperelevationCriticalStations.Add(station, SuperelevationCriticalStationType.Manual, SuperelevationAttainmentRegionType.BeginingAttainmentRegion);
return axis.SuperelevationCriticalStations.Count;`],

  built: ["query", `${ID}var corridor = (Corridor)Transaction.GetObject(Id("$corridor"), OpenMode.ForRead);
return corridor.Baselines[0].BaselineRegions[0].SortedStations();`],

  // A line 6 units right of the axis from station 10 to 100, with an arc from 40 to 70.
  arcTarget: ["write", `${ID}var axis = (Alignment)Transaction.GetObject(Id("$alignment"), OpenMode.ForRead);
var space = (BlockTableRecord)Transaction.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(Database), OpenMode.ForWrite);
var line = new Polyline();
var i = 0;
foreach (var (station, bulge) in new[] { (10.0, 0.0), (40.0, 0.3), (70.0, 0.0), (100.0, 0.0) })
{
    double x = 0, y = 0;
    axis.PointLocation(station, 6, ref x, ref y);
    line.AddVertexAt(i++, new Point2d(x, y), bulge, 0, 0);
}
space.AppendEntity(line);
Transaction.AddNewlyCreatedDBObject(line, true);
return line.Handle.ToString();`],

  // Largest difference between the built centre points and the profile.
  crown: ["query", `${ID}var corridor = (Corridor)Transaction.GetObject(Id("$corridor"), OpenMode.ForRead);
var baseline = corridor.Baselines[0];
var profile = (Profile)Transaction.GetObject(baseline.ProfileId, OpenMode.ForRead);
var differences = baseline.SortedStations().Distinct().Select(station => (station, tops: baseline.GetAppliedAssemblyAtStation(station).Points.Cast<CalculatedPoint>()
        .Where(p => Math.Abs(p.StationOffsetElevationToBaseline.Y) < 0.001).Select(p => p.XYZ.Z).ToList()))
    .Where(t => t.tops.Count > 0).Select(t => Math.Abs(t.tops.Max() - profile.ElevationAt(t.station))).ToList();
return new { checkedStations = differences.Count, worst = differences.Max(), corridor.IsOutOfDate };`],

  // Everything of one corridor that a write could change: targets, spacing, and a hash of every built point.
  state: ["query", `${ID}var culture = System.Globalization.CultureInfo.InvariantCulture;
var regions = new List<object>();
object built = null;
if ("$corridor" != "")
{
    var corridor = (Corridor)Transaction.GetObject(Id("$corridor" == "" ? "0" : "$corridor"), OpenMode.ForRead);
    var text = new System.Text.StringBuilder();
    var points = 0;
    foreach (Baseline baseline in corridor.Baselines)
    {
        foreach (BaselineRegion region in baseline.BaselineRegions)
        {
            var s = region.AppliedAssemblySetting;
            regions.Add(new { region.Name, stations = region.SortedStations().Length, targets = region.GetTargets().Cast<SubassemblyTargetInfo>().Select(t => string.Join("+", t.TargetIds.Cast<ObjectId>().Select(id => id.Handle.ToString()))).ToList(),
                spacing = new[] { s.FrequencyAlongTangents, s.FrequencyAlongCurves, s.FrequencyAlongSpirals, s.FrequencyAlongProfileCurves, s.MODAlongCurves }, rule = s.CorridorAlongCurvesOption.ToString() });
        }
        foreach (var station in baseline.SortedStations().Distinct())
            foreach (CalculatedPoint p in baseline.GetAppliedAssemblyAtStation(station).Points)
            {
                points++;
                text.Append(string.Format(culture, "{0:F5} {1:F5} {2:F5};", p.XYZ.X, p.XYZ.Y, p.XYZ.Z));
            }
    }
    var hash = System.Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(text.ToString()))).Substring(0, 16);
    built = new { points, hash, corridor.IsOutOfDate };
}
var levels = "$profile" == "" ? null : ((Profile)Transaction.GetObject(Id("$profile" == "" ? "0" : "$profile"), OpenMode.ForRead)).PVIs.Cast<ProfilePVI>().Select(p => new[] { p.Station, p.Elevation }).ToList();
var space = (BlockTableRecord)Transaction.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(Database), OpenMode.ForRead);
return new { regions, built, levels, objects = space.Cast<ObjectId>().Count(), alignments = CivilDoc.GetAlignmentIds().Count, surfaces = CivilDoc.GetSurfaceIds().Count,
    corridors = CivilDoc.CorridorCollection.Count, assemblies = CivilDoc.AssemblyCollection.Count, subassemblies = CivilDoc.SubassemblyCollection.Count };`],
};

/** The text of an answer that says no. After an unknown outcome the whole check ends, so that one goes on. */
const refusal = (error) => {
  if (error instanceof StopRun) throw error;
  return String(error?.message ?? error);
};

const GROUPS = ["targets", "reread", "surface", "offset", "spirals", "undo", "afterundo"];
const options = parseArguments({ name: NAME, groups: GROUPS, bodies: BODIES, sample: {
  prefix: "X", surface: "X", alignment: "1F", profile: "1F", corridor: "1F", name: "Main", y: "2650", spacing: "5.0", other: "1F", levels: "1F", line: "1F", side: "1", code: "ETW", by: "0.25", way: "endStation", detour: "true",
  stations: "1.0, 2.0", handles: '"1F"' } });

await runCheck({ name: NAME, bodies: BODIES, options, prefix: PREFIX }, async (live) => {
  const { step, need, note, print, recipe, read, write, make, refused, styles } = live;
  const wants = (group) => options.groups.includes(group);
  const ground = styles.surface;
  const alignment = async (name, pis) => write({ skill: "create_alignment_from_pis", params: { alignmentName: `${PREFIX}_${name}`, alignmentStyleName: styles.alignmentStyle, alignmentLabelSetName: styles.alignmentLabelSet, pis } }, `alignment ${name}`);
  const profile = async (name, alignmentHandle, pviData) => (await write({ skill: "create_design_profile_from_pvis", params: { alignmentHandle, profileName: `${PREFIX}_${name}`, profileStyleName: styles.profileStyle, profileLabelSetName: styles.profileLabelSet, pviData } }, `profile ${name}`)).handle;
  const offsetAlignment = async (name, parentAlignmentHandle, offset) => (await write({ skill: "create_offset_alignments", params: { parentAlignmentHandle, offsets: [[`${PREFIX}_${name}`, offset]] } }, `offset alignment ${name}`)).created[0].handle;
  const audit = (corridorHandle, extra = {}) => recipe("corridor_target_audit", { corridorHandle, ...extra });
  const slotOf = async (road, type, subassemblyName) => (await audit(road.corridor)).targetMappings.find((slot) => slot.targetType === type && slot.subassemblyName === subassemblyName);
  /** One slot of the whole corridor through the recipe; no handles empty it. */
  const setTarget = (road, slot, handles, extra = {}) => ({ skill: "set_corridor_region_targets", params: { corridorHandle: road.corridor, logicalName: slot.parameterLogicalName, targetType: slot.targetType,
    subassemblyName: slot.subassemblyName, regionNamePattern: "*", ...(handles.length ? { targetHandles: handles } : { mode: "clear" }), ...extra } });
  const rebuild = (corridorHandle, extra = {}) => write({ skill: "rebuild_corridors", params: { corridorHandles: [corridorHandle], onlyOutOfDate: false, ...extra } }, "rebuild");
  const checkOf = (road, slot) => recipe(slot.targetType === "Offset" ? "corridor_offset_check" : "corridor_elevation_check",
    { corridorHandle: road.corridor, regionGuid: road.region, regionSlot: slot.regionSlot, expectedLogicalName: slot.parameterLogicalName, edgeCode: "ETW" });
  const brief = (data) => data && ({ success: data.success, error: data.error, status: data.status, inspected: data.inspected, counts: data.counts, edgeCounts: data.edgeCounts, worst: data.worstDifference, runs: data.runs, targets: data.targets, rows: data.rows?.slice?.(0, 3), note: data.note });
  const edges = (road, values = {}) => read("edges", { corridor: road.corridor, side: 1, code: "ETW", other: "", levels: "", line: "", ...values });

  // --- S: the road the targets are tried on --------------------------------------
  const axis = {};
  await need("S4 axis with an arc, two profiles", async () => {
    const made = await alignment("Axis", [[1030, 1950, 0, 0, 0], [1200, 2050, 150, 0, 0], [1370, 1950, 0, 0, 0]]);
    axis.alignment = made.handle;
    axis.end = made.endStation;
    axis.profile = await profile("Design", made.handle, [[0, 100, 0], [90, 102, 40], [220, 104, 60], [axis.end, 105, 0]]);
    return [axis.end > 350 && Boolean(axis.profile), axis];
  });

  if (wants("targets")) {
    let road;
    let lines;
    const own = {};
    await need("T1 lines, alignments and a corridor", async () => {
      lines = await make("lines", axis, "target lines");
      own.edge = await offsetAlignment("Edge", axis.alignment, 6);
      own.low = await profile("Low", axis.alignment, [[0, 99.6, 0], [120, 101.9, 50], [axis.end, 104.1, 0]]);
      const side = await alignment("Side", [[1024.4, 1939.8, 0, 0, 0], [1200, 2041.9, 140, 0, 0], [1374.6, 1938, 0, 0, 0]]);
      Object.assign(own, { side: side.handle, sideEnd: side.endStation });
      own.sideLevels = await profile("SideLevels", side.handle, [[0, 99.5, 0], [150, 102.4, 60], [side.endStation, 104.3, 0]]);
      road = await make("corridor", { ...axis, name: "Main", y: 2650, spacing: 0 }, "corridor");
      return [near(lines.length, lines.expectedLength, 0.001) && lines.curves === 1 && road.slots.some((s) => s.type === "Offset") && road.slots.some((s) => s.type === "Elevation"), { lines, own, road }];
    });
    const width = await slotOf(road, "Offset", road.right);
    const height = await slotOf(road, "Elevation", road.right);
    // The distance along the feature line with the arc: the axis' own, and on the arc in proportion to the radius.
    const [r, inner] = [lines.radius, lines.radius + (lines.clockwise ? -5.5 : 5.5)];
    const along = (s) => 5 + Math.min(s, lines.arcStart) + (Math.max(0, Math.min(s, lines.arcEnd) - lines.arcStart) * inner) / r + Math.max(0, s - lines.arcEnd);
    const kinds = [
      { id: "T2 offset alignment as width", offset: own.edge, values: { other: own.edge }, plan: (row) => row[1] - 6 },
      { id: "T3 another alignment as width, its profile as height", offset: own.side, elevation: own.sideLevels, values: { other: own.side, levels: own.sideLevels }, plan: (row) => row[4], level: (row) => row[2] - row[5] },
      { id: "T4 a second profile of the axis as height", offset: own.edge, elevation: own.low, values: { other: axis.alignment, levels: own.low }, plan: (row) => row[1] - 6, level: (row) => row[2] - row[5] },
      { id: "T5 feature line without arcs", offset: lines.straight, elevation: lines.straight, values: { line: lines.spatial }, plan: (row) => row[6], level: (row) => row[2] - row[7] },
      { id: "T6 feature line with an arc", offset: lines.arcs, elevation: lines.arcs, plan: (row) => row[1] - 5.5, level: (row) => row[2] - (99.4 + 0.01 * along(row[0])) },
      { id: "T7 polyline with an arc as width", offset: lines.plan, values: { line: lines.plan }, plan: (row) => row[6] },
      { id: "T8 old 2D polyline as width", offset: lines.old, plan: (row) => row[1] - 5 },
    ];
    for (const kind of kinds) {
      await step(kind.id, async () => {
        const set = [await write(setTarget(road, width, [kind.offset]), `${kind.id}: width`), await write(setTarget(road, height, kind.elevation ? [kind.elevation] : [], { rebuild: true }), `${kind.id}: height`)];
        const now = await audit(road.corridor, { projectTargets: true });
        const slots = [width, height].map((slot) => now.targetMappings.find((item) => item.mappingIndex === slot.mappingIndex));
        const { rows } = await edges(road, kind.values);
        // An offset alignment ends exactly on the first and the last section line; those two are listed, not judged.
        const off = rows.filter((row) => !near(kind.plan(row), 0, 0.001) || (kind.level && !near(kind.level(row), 0, 0.001)));
        const inside = off.filter((row) => row[0] > 0.001 && row[0] < axis.end - 0.001);
        const plan = await checkOf(road, width);
        const level = kind.elevation ? await checkOf(road, height) : null;
        const judged = (data) => data.success === true && !data.counts?.differs && !data.edgeCounts?.noAgreement;
        return [set[0].mappingsMatched === 1 && same(slots.map((slot) => slot.targets.map((t) => t.handle)), [[kind.offset], kind.elevation ? [kind.elevation] : []]) && rows.length > 10 && inside.length === 0
          && judged(plan) && (!level || judged(level)),
          { slots: slots.map((slot) => slot.targets), warnings: now.warningCounts, sections: rows.length, off: off.slice(0, 5), inside: inside.length, plan: brief(plan), level: brief(level) }];
      });
    }
    await step("T8b the targets as the saved file holds them", async () => {
      const handles = (data) => data.targetMappings.map((slot) => slot.targets.map((target) => target.handle));
      await write(setTarget(road, height, [lines.arcs], { rebuild: true }), "a height target for the reading of the file");
      const [open, saved] = [await audit(road.corridor), live.payload(await live.call("civil3d_query", { drawingFile: options.drawing, skill: "corridor_target_audit", params: { corridorHandle: road.corridor } }))];
      // Civil 3D gives no targets from a file; the recipe has to say so and not that there are none.
      const passed = open.status === "complete" && handles(open).flat().length === 2 &&
        (saved.status === "unknownFromFile" || (same(handles(open), handles(saved)) && saved.status === "complete"));
      await write(setTarget(road, height, [], { rebuild: true }), "no height target");
      return [passed, { open: handles(open), saved: handles(saved), status: [open.status, saved.status], warnings: saved.warningCounts, total: saved.targetMappingTotal }];
    });
    await step("T9 a wrong target is refused", async () => {
      const before = (await audit(road.corridor)).targetMappings.map((slot) => slot.targets.map((t) => t.handle));
      const rows = [
        await refused(setTarget(road, width, [own.low]), /cannot be a target/i, "a profile as width"),
        await refused(setTarget(road, width, [ground]), /cannot be a target/i, "a surface as width"),
        await refused(setTarget(road, height, [own.edge]), /cannot be a target/i, "an alignment as height"),
        await refused(setTarget(road, height, [lines.plan]), /cannot be a target/i, "a 2D polyline as height"),
      ];
      return [rows.every((row) => row.ok) && same(before, (await audit(road.corridor)).targetMappings.map((slot) => slot.targets.map((t) => t.handle))), { rows }];
    });

    await note("T9b the calls behind a projected target", () => read("curveCalls", { handles: [lines.plan, lines.old, lines.spatial].map((handle) => `"${handle}"`).join(", ") }));

    // Does the corridor notice that a target has moved? A 3D polyline needed rereadTargets.
    const moved = async (id, prepare, move, slot, by) => {
      await step(id, async () => {
        await prepare();
        const start = (await edges(road)).rows;
        const result = await move();
        const shift = async () => {
          const now = await edges(road);
          const k = slot === width ? 1 : 2;
          const shifts = now.rows.filter((row) => row[0] > 0.001 && row[0] < axis.end - 0.001).map((row) => row[k] - (start.find((old) => old[0] === row[0])?.[k] ?? NaN));
          return { outOfDate: now.isOutOfDate, sections: now.rows.length, least: Math.min(...shifts), most: Math.max(...shifts) };
        };
        const before = { ...(await shift()), check: brief(await checkOf(road, slot)) };
        await rebuild(road.corridor);
        const plain = await shift();
        const follows = (item) => near(item.least, by, 0.001) && near(item.most, by, 0.001);
        const seen = { result, before, followsPlainRebuild: follows(plain), plain };
        // Building the regions anew must not change where the sections are.
        for (const again of ["reread", "rereadOnceMore"]) {
          const done = await rebuild(road.corridor, { rereadTargets: true }).catch((error) => ({ error: refusal(error) }));
          seen[again] = done.error ? done : { ...(await shift()), regions: done.corridors[0].regionsReread, check: brief(await checkOf(road, slot)) };
        }
        return [follows(seen.reread) && follows(seen.rereadOnceMore) && seen.reread.sections === start.length && seen.rereadOnceMore.sections === start.length, seen];
      });
    };
    await moved("T10 a feature line is lifted", async () => {
      await write(setTarget(road, width, [lines.straight]), "feature line as width");
      await write(setTarget(road, height, [lines.straight], { rebuild: true }), "feature line as height");
    }, () => make("liftFeature", { line: lines.straight, corridor: road.corridor, by: 0.25 }, "lift the feature line"), height, 0.25);
    await moved("T11 an offset alignment gets another offset", async () => {
      await write(setTarget(road, height, []), "no height target");
      await write(setTarget(road, width, [own.edge], { rebuild: true }), "offset alignment as width");
    }, () => make("widerOffset", { other: own.edge, corridor: road.corridor, by: 6.5 }, "offset 6.5"), width, 0.5);
    await moved("T12 a profile that is a height target is raised", async () => {
      await write(setTarget(road, height, [own.low], { rebuild: true }), "profile as height");
    }, async () => {
      const edited = await write({ skill: "edit_design_profile_pvis", params: { profileHandle: own.low, expectedAlignmentHandle: axis.alignment, raiseBy: 0.1 } }, "raise the target profile");
      const uses = edited.corridorsToRebuild.find((item) => item.handle === road.corridor)?.uses;
      if (!uses?.includes("elevation target")) throw new Error(`corridorsToRebuild: ${JSON.stringify(edited.corridorsToRebuild)}`);
      return edited.corridorsToRebuild;
    }, height, 0.1);
  }

  // --- X: a target that moved unnoticed ----------------------------------------------
  if (wants("reread")) {
    const lines = await make("lines", { ...axis, prefix: `${PREFIX}_X` }, "target lines for the rereading");
    const road = await make("corridor", { ...axis, name: "Reread", y: 3200, spacing: 0 }, "corridor for the rereading");
    await write(setTarget(road, await slotOf(road, "Offset", road.right), [lines.spatial]), "3D polyline as width");
    await write(setTarget(road, await slotOf(road, "Elevation", road.right), [lines.spatial], { rebuild: true }), "3D polyline as height");
    const frequency = async (drawingFile) => live.payload(await live.call("civil3d_query", { ...(drawingFile ? { drawingFile } : {}), skill: "corridor_region_inventory", params: { corridorHandle: road.corridor } })).regions[0].frequency;
    const look = async () => ({ built: await read("built", road), memory: await frequency(), file: await frequency(options.drawing) });
    const tried = async (id, run) => note(id, async () => {
      const before = await look();
      const lift = await make("liftSpatial", { line: lines.spatial, corridor: road.corridor, by: 0.1 }, "lift the 3D polyline");
      const done = await run();
      const after = await look();
      const { rows } = await edges(road, { line: lines.spatial });
      const off = rows.filter((row) => row[0] > 0.001 && row[0] < axis.end - 0.001 && !near(row[2], row[7], 0.001));
      return { follows: off.length === 0, off: [off.length, rows.length], lift, done, sameSections: same(before.built, after.built), sections: [before.built.length, after.built.length],
        sameMemory: same(before.memory, after.memory), sameFile: same(before.file, after.file), ...(same(before.memory, after.memory) && same(before.file, after.file) ? {} : { before: [before.memory, before.file], after: [after.memory, after.file] }) };
    });
    const mark = (way) => tried(`X ${way}`, () => make("mark", { ...road, way }, `region marked by ${way}`));
    await note("X0 the new corridor in the drawing and in the file", async () => { const { memory, file, built } = await look(); return { memory, file, sections: built.length }; });
    for (const way of ["nothing", "endStation", "station", "processing", "spacing", "targets", "rule", "endStation"]) await mark(way);
    await tried("X rebuild_corridors with rereadTargets", async () => (await rebuild(road.corridor, { rereadTargets: true })).corridors);
  }

  // --- G: surfaces ------------------------------------------------------------------
  if (wants("surface")) {
    let road;
    const have = await step("G1 a side slope with a surface slot", async () => {
      road = await make("daylight", axis, "corridor with side slopes");
      return [Boolean(road.corridor), road];
    });
    if (have) {
      const slots = (await audit(road.corridor)).targetMappings.filter((slot) => slot.targetType === "Surface");
      const name = slots[0].parameterLogicalName;
      const surfaceTarget = (handle, extra = {}) => ({ skill: "set_corridor_region_targets", params: { corridorHandle: road.corridor, logicalName: name, targetType: "Surface", regionNamePattern: "*", targetHandles: [handle], ...extra } });
      const plane = (x, y) => 100 + 0.015 * (x - 1000) + 0.02 * (y - 2000);
      const lands = async (lift) => {
        const { rows, codes } = await read("outermost", road);
        const off = rows.filter(([, , x, y, z]) => !near(z, plane(x, y) + lift, 0.001));
        return { ok: rows.length > 20 && off.length === 0, points: rows.length, off: off.length, first: off.slice(0, 4).map((row) => [...row, plane(row[2], row[3]) + lift]), codes };
      };
      await note("G1b without a target", () => lands(0));
      await step("G2 the side slopes end on the ground", async () => {
        const set = await write(surfaceTarget(ground, { expectedMappings: slots.length, rebuild: true }), "ground as target");
        const result = await lands(0);
        const data = await audit(road.corridor, { projectTargets: true });
        return [set.mappingsChanged === slots.length && result.ok, { mappings: set.mappings, result, warnings: data.warningCounts, slot: data.targetMappings.find((slot) => slot.targetType === "Surface") }];
      });
      await step("G3 another surface, 0.5 higher", async () => {
        const points = [[980, 1880], [1420, 1880], [1420, 2100], [980, 2100], [1200, 1990]].map(([x, y]) => [x, y, round3(plane(x, y) + 0.5)]);
        const raised = (await write({ skill: "create_tin_surface", params: { surfaceName: `${PREFIX}_Raised`, points } }, "raised surface")).handle;
        const set = await write(surfaceTarget(raised, { rebuild: true }), "raised surface as target");
        const result = await lands(0.5);
        road.raised = raised;
        return [set.mappingsChanged === slots.length && result.ok, { raised, result }];
      });
      await step("G4 wrong surfaces are refused", async () => {
        const volume = await write({ skill: "create_tin_volume_surface", params: { baseSurfaceHandle: ground, comparisonSurfaceHandle: road.raised, volumeSurfaceName: `${PREFIX}_Volume` } }, "volume surface");
        const rows = [
          await refused(surfaceTarget(road.ownSurface), /same corridor/i, "the corridor's own surface"),
          await refused(surfaceTarget(volume.handle), /cannot be a target/i, "a volume surface"),
          await refused(surfaceTarget(axis.alignment), /cannot be a target/i, "an alignment as surface"),
          await refused(surfaceTarget(ground, { targetHandles: [ground, road.raised] }), /one surface/i, "two surfaces"),
        ];
        return [rows.every((row) => row.ok), { volume: volume.handle, rows }];
      });
    }
  }

  // --- O: offset assembly and offset baseline ----------------------------------------
  if (wants("offset")) {
    let road;
    const state = () => read("offsetState", { corridor: road.corridor });
    const have = await step("O1 a corridor with an offset assembly", async () => {
      road = await make("offsetCorridor", axis, "corridor with an offset assembly");
      const now = await state();
      return [now.slots.some((slot) => slot.subassemblyName === `${PREFIX}_PathLane`), { log: road.log, now }];
    });
    if (have) {
      const path15 = {};
      path15.alignment = await offsetAlignment("Path", axis.alignment, 20);
      const { to: end } = (await read("axisParts", path15)).parts.at(-1);
      path15.profile = await profile("PathLevels", path15.alignment, [[0, 101, 0], [150, 103, 40], [round3(end - 0.001), 105.2, 0]]);
      const heights = async () => read("offsetHeights", { corridor: road.corridor });
      await note("O2 heights of the offset assembly", heights);
      await note("O3 the recipes on this corridor", async () => ({
        inventory: await recipe("corridor_region_inventory", { corridorHandle: road.corridor }),
        audit: await audit(road.corridor, { projectTargets: true }),
      }));
      const slot = (await audit(road.corridor)).targetMappings.find((item) => item.targetType === "Offset" && item.subassemblyName === `${PREFIX}_PathLane`);
      await step("O4 a width target of the offset assembly's lane", async () => {
        const edge = await offsetAlignment("PathEdge", axis.alignment, 25);
        const set = await write(setTarget(road, slot, [edge], { rebuild: true }), "width target on the offset assembly");
        const now = await state();
        const lane = now.parts.find((part) => part.name === `${PREFIX}_PathLane`);
        const check = await recipe("corridor_offset_check", { corridorHandle: road.corridor, regionGuid: road.region, regionSlot: slot.regionSlot, edgeCode: "ETW" });
        return [set.mappingsChanged === 1 && Boolean(lane?.points.some((p) => near(p.offset, 25, 0.001))) && check.success === true && check.status === "unresolvedPart", { lane, slots: now.slots, offsets: now.offsets, check: brief(check), note: check.note }];
      });
      await note("O5 heights with the width target", heights);
      // The lane's edge as three recipes give it, against the corridor's own feature line there.
      const recipesAgree = async () => {
        const truth = await heights();
        const line = truth.lines.find((item) => item.source.startsWith("offset") && item.code === "ETW");
        const at = { corridorHandle: road.corridor, stationSnapTolerance: 1 };
        const byCode = await recipe("corridor_points_by_code", { ...at, pointCodes: ["ETW"], exactCodes: true, stations: [truth.station] });
        const section = await recipe("corridor_applied_section", { ...at, station: truth.station, kind: "point", codeFilter: ["ETW"], exactCodes: true });
        const measured = await recipe("road_section", { ...at, innerCode: "Crown", outerCode: "ETW", exactCodes: true, stations: [truth.station], side: "right", view: "detail", subassemblyHandle: truth.lane });
        const seen = {
          byCode: byCode.rows?.[0]?.points?.find((point) => point.subassemblyHandle === truth.lane),
          section: section.subassemblies?.find((part) => part.handle === truth.lane)?.points?.[0],
          measured: measured.rows?.[0]?.sides?.[0],
        };
        const level = (value) => near(value, line?.z, 0.0002);
        return [Boolean(line) && level(seen.byCode?.elevation) && level(seen.section?.elevation) && near(seen.section?.x, line.x, 0.0002) && near(seen.section?.y, line.y, 0.0002) && level(seen.measured?.outerElevation),
          { line, seen, parts: [byCode.offsetAssemblyParts, section.offsetAssemblyParts, measured.offsetAssemblyParts], errors: truth.errors }];
      };
      await step("O6 the section recipes give the height of the offset assembly", recipesAgree);
      await note("O6b other recipes on this corridor", async () => {
        const params = { corridorHandle: road.corridor };
        const tried = {};
        for (const [name, extra] of [["stakeout_points", { alignmentName: `${PREFIX}_Axis`, corridorHandle: road.corridor, featureCode: "ETW", tangentInterval: 50, curveInterval: 50 }],
          ["corridor_section_check", { ...params, startStation: 90, endStation: 110 }]]) {
          const result = await recipe(name, extra).catch(refusal);
          tried[name] = { notes: result.notes, text: JSON.stringify(result).slice(0, 800) };
        }
        return tried;
      });
      await note("O7 its own alignment and profile set by the API", async () => {
        const set = await make("offsetSource", { ...road, other: path15.alignment, levels: path15.profile }, "offset alignment and profile");
        const now = await state();
        path15.set = now.offsets.some((item) => item.alignment === path15.alignment && item.profile === path15.profile);
        return { reached: path15.set, set, now, heights: await heights() };
      });
      if (path15.set) await step("O7b the section recipes with that offset baseline", recipesAgree);
      if (path15.set) await step("O8 a profile edit names the offset baseline", async () => {
        const edited = await write({ skill: "edit_design_profile_pvis", params: { profileHandle: path15.profile, expectedAlignmentHandle: path15.alignment, raiseBy: 0.2 } }, "raise the profile of the offset baseline");
        const before = await state();
        await rebuild(road.corridor);
        const after = await state();
        return [edited.corridorsToRebuild.some((item) => item.handle === road.corridor), { corridors: edited.corridorsToRebuild, before: before.parts.at(-1), after: after.parts.at(-1), outOfDate: before.isOutOfDate }];
      });
    }
  }

  // --- R: an axis with spirals -----------------------------------------------------
  if (wants("spirals")) {
    const bend = {};
    let road;
    let parts;
    await need("R1 axis with spirals, superelevation stations and a corridor", async () => {
      const made = await alignment("Bend", [[1030, 1950, 0, 0, 0], [1200, 2050, 120, 30, 40], [1370, 1950, 0, 0, 0]]);
      Object.assign(bend, { alignment: made.handle, end: made.endStation });
      bend.profile = await profile("BendDesign", made.handle, [[0, 100, 0], [90, 102, 40], [220, 104, 60], [bend.end, 105, 0]]);
      await make("critical", { ...bend, stations: doubles([33.3, 87.7, 266.6]) }, "superelevation stations");
      road = await make("corridor", { ...bend, name: "Bend", y: 3000, spacing: 0 }, "corridor with spirals");
      parts = await read("axisParts", bend);
      return [parts.parts.filter((part) => part.type === "Spiral").length === 2 && [33.3, 87.7, 266.6].every((s) => parts.critical.some((c) => near(c, s, 1e-6))), { bend, road, parts }];
    });
    const setFrequency = (params) => ({ skill: "set_corridor_region_frequency", params: { corridorHandle: road.corridor, regionNamePattern: "*", ...params } });
    const frequency = async (extra) => (await recipe("corridor_region_inventory", { corridorHandle: road.corridor }, extra)).regions[0].frequency;
    const inFile = async () => live.payload(await live.call("civil3d_query", { drawingFile: options.drawing, skill: "corridor_region_inventory", params: { corridorHandle: road.corridor } })).regions[0].frequency;
    /** The widest gap between neighbouring sections from one station to another. */
    const widest = (stations, from, to) => { const inside = stations.filter((s) => s >= from - 1e-6 && s <= to + 1e-6); return inside.length < 2 ? Infinity : Math.max(...inside.slice(1).map((s, i) => s - inside[i])); };
    const has = (stations, at) => stations.some((s) => near(s, at, 0.001));
    await step("R2 spacing on spirals and sections at superelevation stations", async () => {
      const before = await read("built", road);
      const set = await write(setFrequency({ alongTangents: 20, alongCurves: 8, alongSpirals: 3, curveRule: "increment", midOrdinate: 0.1, atPoints: [["horizontalGeometry", true], ["superelevation", true]], rebuild: true }), "spacing on spirals");
      const built = await read("built", road);
      const gaps = parts.parts.map((part) => [part.type, widest(built, part.from, part.to)]);
      const allowed = { Line: 20, Arc: 8, Spiral: 3 };
      const [memory, file] = [await frequency(), await inFile()];
      return [set.regionsChanged === 1 && gaps.every(([type, gap]) => gap <= allowed[type] + 0.001) && gaps.some(([type, gap]) => type === "Line" && gap > 8) && gaps.some(([type, gap]) => type === "Arc" && gap > 3)
        && parts.parts.every((part) => has(built, part.from) && has(built, part.to)) && parts.critical.every((s) => has(built, s)) && same(memory, file),
        { sections: [before.length, built.length], gaps, critical: parts.critical, missing: parts.critical.filter((s) => !has(built, s)), memory, file, changes: set.regions }];
    });
    await step("R2b without them", async () => {
      await write(setFrequency({ alongSpirals: 10, atPoints: [["superelevation", false]], rebuild: true }), "superelevation stations off");
      const built = await read("built", road);
      return [!has(built, 33.3) && !has(built, 87.7) && parts.parts.filter((part) => part.type === "Spiral").some((part) => widest(built, part.from, part.to) > 3), { built }];
    });
    const width = await slotOf(road, "Offset", road.right);
    const height = await slotOf(road, "Elevation", road.right);
    await step("R3 sections on the curve of a width target", async () => {
      const line = await make("arcTarget", bend, "target with an arc");
      await write(setTarget(road, width, [line], { rebuild: true }), "target with an arc as width");
      const plain = await read("built", road);
      const set = await write(setFrequency({ alongTargetCurves: 2, targetCurveRule: "increment", targetMidOrdinate: 0.1, atPoints: [["targetGeometry", true], ["targetStartEnd", true]], rebuild: true }), "spacing on target curves");
      const built = await read("built", road);
      const { rows } = await edges(road, { line });
      const onLine = rows.filter((row) => row[0] > 10.001 && row[0] < 99.999);
      const [memory, file] = [await frequency(), await inFile()];
      return [[40, 70].every((s) => has(built, s)) && widest(built, 40, 70) <= 2.6 && widest(plain, 40, 70) > 3 && onLine.length > 10 && onLine.every((row) => near(row[6], 0, 0.001)) && same(memory, file),
        { set: set.regions, plain: plain.filter((s) => s < 110), built: built.filter((s) => s < 110), off: onLine.filter((row) => !near(row[6], 0, 0.001)), ends: rows.filter((row) => near(row[0], 10, 1) || near(row[0], 100, 1)), memory, file }];
    });
    await step("R3b the curvature rule on the target curve", async () => {
      await write(setFrequency({ targetCurveRule: "curvature", targetMidOrdinate: 0.02, rebuild: true }), "curvature rule on target curves");
      const built = await read("built", road);
      const [memory, file] = [await frequency(), await inFile()];
      return [same(memory, file) && widest(built, 40, 70) < 5, { built: built.filter((s) => s >= 40 && s <= 70), memory, file }];
    });
    await step("R4 a profile edit on an axis with spirals", async () => {
      const old = (await edges(road, { side: -1 })).rows;
      const edited = await write({ skill: "edit_design_profile_pvis", params: { profileHandle: bend.profile, expectedAlignmentHandle: bend.alignment, movePvis: [[90, 95, 102.3]], setCurves: [[220, 40]] } }, "profile edit");
      const before = await read("crown", road);
      await rebuild(road.corridor);
      const after = await read("crown", road);
      const now = (await edges(road, { side: -1 })).rows;
      // Until the rebuild the corridor may already show its points at the new profile; the mark tells that it is out of date.
      const largest = Math.max(...now.map((row) => Math.abs(row[2] - (old.find((item) => near(item[0], row[0], 1e-6))?.[2] ?? row[2]))));
      return [edited.success === true && before.isOutOfDate && !after.isOutOfDate && after.checkedStations > 20 && after.worst < 0.001 && largest > 0.1, { before, after, largest, corridors: edited.corridorsToRebuild }];
    });
    await step("R5 an offset alignment with spirals and its profile as targets", async () => {
      const edge = await offsetAlignment("BendEdge", bend.alignment, 6);
      const end = (await read("axisParts", { alignment: edge })).parts.at(-1).to;
      const levels = await profile("BendEdgeLevels", edge, [[0, 99.8, 0], [150, 102.6, 40], [round3(end - 0.001), 104.7, 0]]);
      await write(setTarget(road, width, [edge]), "offset alignment as width");
      await write(setTarget(road, height, [levels], { rebuild: true }), "its profile as height");
      const { rows } = await edges(road, { other: edge, levels });
      const off = rows.filter((row) => row[0] > 0.001 && row[0] < bend.end - 0.001 && (!near(row[1], 6, 0.002) || !near(row[2], row[5], 0.001)));
      const [plan, level] = [await checkOf(road, width), await checkOf(road, height)];
      return [rows.length > 20 && off.length === 0 && plan.success === true && level.success === true && !plan.edgeCounts?.noAgreement && !level.counts?.differs, { sections: rows.length, worst: Math.max(...rows.filter((row) => row[0] > 0.001 && row[0] < bend.end - 0.001).map((row) => Math.abs(row[1] - 6))), off: off.slice(0, 6), offCount: off.length, plan: brief(plan), level: brief(level) }];
    });
  }

  // --- H: the rebuild after an undo --------------------------------------------------
  if (wants("afterundo")) {
    const edge = await offsetAlignment("AfterEdge", axis.alignment, 5);
    const ways = ["nothing", "tangents", "curves", "profileCurves", "curveRule", "horizontalPoints", "end", "station", "target"];
    for (const [i, way] of ways.entries()) await step(`H${i + 1} ${way}`, async () => {
      const road = await write({ code: live.code("corridor", { ...axis, name: `After${i}`, y: 3500 + 60 * i, spacing: "10.0" }) }, `corridor for ${way}`);
      const look = { corridor: road.corridor, profile: "" };
      const points = async () => (await read("state", look)).built;
      const again = async () => { await rebuild(road.corridor); return points(); };
      await rebuild(road.corridor);
      const before = await points();
      const steady = await again();
      const whole = await read("state", look);
      const edit = { code: way === "curveRule" ? live.code("changeCurveRule", { corridor: road.corridor }) : live.code("change", { corridor: road.corridor, way, other: edge }) };
      if (way !== "curveRule") live.payload(await live.execute({ ...edit, preview: true }, `preview of ${way}`));
      const afterPreview = await again();
      const written = await live.commit({ ...edit, saveDrawing: false }, `change ${way}`);
      const between = await points();
      const undo = await live.undo(written.receipt.writeId);
      const after = await read("state", look);
      const next = await again();
      const sound = next.hash === before.hash;
      const detail = { undo, previewSound: afterPreview.hash === before.hash, points: { before: before.points, afterPreview: afterPreview.points, steady: steady.points, between: between.points, after: after.built.points, next: next.points }, readsAsBefore: same(whole.regions, after.regions), builtAsBefore: after.built.hash === before.hash, sound };
      // Which way of setting the shown spacing again makes Civil 3D use it.
      if (!sound) {
        detail.repairs = {};
        for (const [name, detour, preview] of [["same value, abandoned", false, true], ["detour, abandoned", true, true], ["same value", false, false], ["detour", true, false]]) {
          const args = { code: live.code("setAgain", { corridor: road.corridor, detour }) };
          if (preview) live.payload(await live.execute({ ...args, preview: true }, `set again, ${name}`));
          else await live.commit({ ...args, saveDrawing: false }, `set again, ${name}`);
          const now = await again();
          detail.repairs[name] = [now.points, now.hash === before.hash];
          if (now.hash === before.hash) break;
        }
      }
      return [undo.ok && before.hash === steady.hash && (way === "nothing" || between.hash !== before.hash) && after.built.hash === before.hash && sound && detail.previewSound, detail];
    });
  }

  // --- U: undo of corridor writes -----------------------------------------------------
  const settled = (state) => ({ ...state, built: state.built && { points: state.built.points, hash: state.built.hash } });
  // A file read has no targets, and a new corridor shows another mid-ordinate distance than its file.
  const inFile = (state) => ({ ...settled(state), regions: state.regions?.map(({ targets, spacing, ...rest }) => ({ ...rest, spacing: spacing.slice(0, 4) })) });
  /** A write and its undo; the drawing before and after must hold the same objects and the same built points. */
  const undone = async (id, args, description, look, changed, saved = false) => step(id, async () => {
    const before = await read("state", look);
    const written = await live.commit({ ...args, saveDrawing: saved }, description);
    const between = await read("state", { ...look, ...(changed.look?.(written.data) ?? {}) });
    const undo = await live.undo(written.receipt.writeId, { saveDrawing: saved });
    const after = await read("state", look);
    const file = saved && undo.ok ? await live.readFile("state", look) : null;
    const equal = same(settled(before), settled(after));
    const fileEqual = !file || same(inFile(before), inFile(file));
    return [undo.ok && changed.test(before, between) && equal && fileEqual, { undo, writeMs: written.receipt?.durationMs, changes: written.receipt?.changes?.modified, before, between, after: equal ? "as before" : after, file: file ? (fileEqual ? "as before" : file) : null, outOfDate: [before.built?.isOutOfDate, after.built?.isOutOfDate] }];
  });
  if (wants("undo")) {
    const long = {};
    let road;
    await need("U1 a long axis and an edge line", async () => {
      const made = await alignment("Long", [[1000, 3200, 0, 0, 0], [1700, 3500, 400, 60, 60], [2500, 3150, 350, 60, 60], [3400, 3400, 0, 0, 0]]);
      Object.assign(long, { alignment: made.handle, end: made.endStation });
      long.profile = await profile("LongDesign", made.handle, [[0, 120, 0], [600, 126, 200], [1300, 119, 250], [2000, 124, 200], [long.end, 121, 0]]);
      long.edge = await offsetAlignment("LongEdge", made.handle, 6);
      return [long.end > 2400, long];
    });
    const look = { corridor: "", profile: long.profile };
    const create = { code: live.code("corridor", { ...long, name: "Long", y: 3100, spacing: "5.0" }), timeoutSeconds: 600 };
    const more = (before, between) => between.corridors === before.corridors + 1 && between.surfaces === before.surfaces + 1 && between.built?.points > 2000;
    const made = { look: (data) => ({ corridor: data.corridor }), test: more };
    await undone("U2 a new corridor of some 500 sections", create, "long corridor", look, made);
    await pause(4000);
    await undone("U3 the same, saved", create, "long corridor, saved", look, made, true);
    await need("U4 the corridor for the next steps", async () => {
      road = await write(create, "long corridor to keep");
      return [road.stations > 450, { road }];
    });
    const whole = { corridor: road.corridor, profile: long.profile };
    const width = await slotOf(road, "Offset", road.right);
    const other = { test: (before, between) => before.built.hash !== between.built.hash };
    await undone("U5 a target with its rebuild", { ...setTarget(road, width, [long.edge], { rebuild: true }), timeoutSeconds: 600 }, "target on the long corridor", whole, other);
    await pause(4000);
    await undone("U6 the same, saved", { ...setTarget(road, width, [long.edge], { rebuild: true }), timeoutSeconds: 600 }, "target on the long corridor, saved", whole, other, true);
    const denser = { skill: "set_corridor_region_frequency", params: { corridorHandle: road.corridor, regionNamePattern: "*", alongTangents: 10, alongCurves: 4, curveRule: "both", midOrdinate: 0.05, rebuild: true }, timeoutSeconds: 600 };
    await undone("U7 another frequency with its rebuild", denser, "frequency of the long corridor", whole, other);
    await undone("U8 the same, saved", denser, "frequency of the long corridor, saved", whole, other, true);
    const raised = { skill: "edit_design_profile_pvis", params: { profileHandle: long.profile, expectedAlignmentHandle: long.alignment, raiseBy: 0.3 } };
    await undone("U9 a profile edit under the corridor", raised, "raise the long profile", whole, { test: (before, between) => !same(before.levels, between.levels) }, true);
    await undone("U10 a rebuild after a profile edit", { skill: "rebuild_corridors", params: { corridorHandles: [road.corridor], onlyOutOfDate: false }, timeoutSeconds: 600 }, "rebuild of the long corridor", whole, { test: () => true });
  }
});
