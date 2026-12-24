#!/usr/bin/env node
// Live check: does an Undo, a preview and a failed script leave a corridor as it was?
//
// On 2026-12-24 a write that set a region's target and rebuilt the corridor was taken back with
// undoWriteId. The built sections were the old ones again, the target was not, and the receipt said
// "complete". A preview left its target as well, and the next save wrote it to the file. Since then
// the plugin sets these values back itself and says so (valuesSetBack, notRestored). The K cases set a
// target in several ways, with and without a rebuild, the spacing and the extent, undo them, and open a
// copy of the saved drawing; the P cases are previews and scripts that fail after the change. "left"
// should be {} in all of them.
//
//   npm run build
//   node scripts/live-checks/undo-leftovers.mjs --port <port> --drawing <mcp_smoke*.dwg> [--out <folder>] [--only corridor|others] [--cases breakline,boundary] [--undo-by command] [--reopen no]
//   node scripts/live-checks/undo-leftovers.mjs --bodies <folder>   (only writes the C# bodies, for the check in tests/skills)
//
// The second half (--only others) does the same with one change after another of other kinds, mostly
// made by a method and not by a property: a design speed, a PVI, bands, breaklines, a corridor surface,
// a region split in two, a subassembly parameter, a style, a feature line, a point. For each it says
// whether everything read is as before ("back"), or what is left. --cases runs only the named ones.
// With --undo-by command they are undone by Civil 3D's own U, as with Ctrl+Z, and not by the plugin.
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
var baseline = corridor.Baselines[0];
var region = baseline.BaselineRegions[0];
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
const FAIL = `throw new InvalidOperationException("on purpose, after the change");`;

const BODIES = {
  userUndo: ["query", 'Document.SendStringToExecute("_.U ", true, false, false); return true;'],
  collect: ["query", "for (var i = 0; i < 2; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); } return GC.CollectionCount(2);"],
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
    slot = corridor.Baselines[0].BaselineRegions[0].GetTargets().Cast<SubassemblyTargetInfo>().First(t => t.TargetType.ToString() == "Offset" && t.SubassemblyName == lane.Name).LogicalName,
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
    targets = region.GetTargets().Cast<SubassemblyTargetInfo>().Select(t => t.SubassemblyName + "|" + t.TargetType + "|" + string.Join("+", t.TargetIds.Cast<ObjectId>().Select(id => id.Handle.ToString()))
        + (t.TargetIds.Count < 2 ? "" : "|" + t.TargetToOption + "|" + (t.TargetType.ToString() == "Offset" ? t.UseSameSideTarget.ToString() : ""))).ToList(),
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
  targetOfBaseline: ["write", `${OPEN}${TARGET('Id("$line")', "baseline")}${DONE}`],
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
  targetAndFail: ["write", `${OPEN}${TARGET('Id("$line")')}corridor.Rebuild();
${FAIL}`],
  midOrdinateAndFail: ["write", `${OPEN}setting.MODAlongCurves += 0.05;
setting.MODAlongTargetCurves += 0.05;
${FAIL}`],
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

// name -> [C# that opens x (and more) in MODE, the change, what is read]. Each is undone before the next.
const OPEN_ONE = (type, handle) => `var x = (${type})Transaction.GetObject(Id("$${handle}"), OpenMode.MODE);\n`;
const OTHER = (styles) => `${styles}.Cast<ObjectId>().First(id => id != x.StyleId)`;
const CORRIDOR = `${OPEN_ONE("Corridor", "corridor")}var line = x.Baselines[0];
`;
// How the surfaces of "dependents" are now: made from a feature line, from that and the corridor, and between the two.
const DEPENDENTS_READ = `string.Join(";", new[] { Id("$ground"), Id("$joined") }.Select(id => (TinSurface)Transaction.GetObject(id, OpenMode.ForRead)).Select(item => item.Name + ":" + item.IsOutOfDate + ":" + item.GetGeneralProperties().NumberOfPoints + ":" + Math.Round(item.GetGeneralProperties().MeanElevation, 6)))
    + ";" + ((TinVolumeSurface)Transaction.GetObject(Id("$volume"), OpenMode.ForRead)).IsOutOfDate + ":" + Math.Round(((TinVolumeSurface)Transaction.GetObject(Id("$volume"), OpenMode.ForRead)).GetVolumeProperties().UnadjustedNetVolume, 4)`;
const OTHERS = {
  designSpeed: [OPEN_ONE("Alignment", "alignment"), "x.DesignSpeeds.Add(x.StartingStation + 20, 60);",
    `string.Join(";", x.DesignSpeeds.Cast<DesignSpeed>().Select(item => item.Station + "=" + item.Value))`],
  stationEquation: [OPEN_ONE("Alignment", "alignment"), "x.StationEquations.Add(x.StartingStation + 50, 1000, StationEquationType.Increasing);",
    `string.Join(";", x.StationEquations.Cast<StationEquation>().Select(item => item.RawStationBack + "=" + item.StationAhead))`],
  referencePoint: [OPEN_ONE("Alignment", "alignment"), "x.ReferencePointStation = x.ReferencePointStation + 100;", "x.ReferencePointStation + \"|\" + x.StartingStation"],
  alignmentStyle: [OPEN_ONE("Alignment", "alignment"), `x.StyleId = ${OTHER("CivilDoc.Styles.AlignmentStyles")};`, "x.StyleName"],
  arcRadius: [`${OPEN_ONE("Alignment", "alignment")}var arcs = x.Entities.Cast<AlignmentEntity>().OfType<AlignmentArc>().ToList();
`, "arcs[0].Radius = arcs[0].Radius + 10;", `string.Join(";", arcs.Select(item => item.Radius + "/" + item.Length)) + "|" + x.Length`],
  addedLine: [OPEN_ONE("Alignment", "alignment"), "x.Entities.AddFixedLine(new Point3d(1500, 2750, 0), new Point3d(1550, 2760, 0));", "x.Entities.Count + \"|\" + x.Length"],
  pviElevation: [OPEN_ONE("Profile", "profile"), "x.PVIs[1].Elevation = x.PVIs[1].Elevation + 0.5;", `string.Join(";", x.PVIs.Cast<ProfilePVI>().Select(item => item.Station + "=" + item.Elevation)) + "|" + x.ElevationAt(160)`],
  addedPvi: [OPEN_ONE("Profile", "profile"), "x.PVIs.AddPVI(250, 103);", `string.Join(";", x.PVIs.Cast<ProfilePVI>().Select(item => item.Station + "=" + item.Elevation)) + "|" + x.ElevationAt(240)`],
  profileViewBands: [OPEN_ONE("ProfileView", "profileView"), `var items = x.Bands.GetBottomBandItems();
items.Add(Autodesk.Civil.BandType.ProfileData, ((Autodesk.Civil.DatabaseServices.Styles.StyleBase)Transaction.GetObject(CivilDoc.Styles.BandStyles.ProfileViewProfileDataBandStyles[0], OpenMode.ForRead)).Name);
x.Bands.SetBottomBandItems(items);`, "x.Bands.GetBottomBandItems().Count + \"|\" + x.Bands.GetTopBandItems().Count"],
  profileViewRange: [OPEN_ONE("ProfileView", "profileView"), `x.StationRangeMode = StationRangeType.UserSpecified;
x.StationEnd = x.StationEnd - 20;`, "x.StationRangeMode + \"|\" + x.StationEnd"],
  profileViewOverride: [OPEN_ONE("ProfileView", "profileView"), "foreach (GraphOverride item in x.GraphOverrides) item.Draw = !item.Draw;",
    `string.Join(";", x.GraphOverrides.Cast<GraphOverride>().Select(item => item.Draw))`],
  raisedSurface: [OPEN_ONE("TinSurface", "surface"), "x.RaiseSurface(0.5);", "x.GetGeneralProperties().MaximumElevation + \"|\" + x.FindElevationAtXY(1150, 1992.5)"],
  addedVertex: [OPEN_ONE("TinSurface", "surface"), "x.AddVertex(new Point3d(1111, 1999, 120));", "x.GetGeneralProperties().NumberOfPoints + \"|\" + x.GetGeneralProperties().MaximumElevation"],
  surfaceStyle: [OPEN_ONE("TinSurface", "surface"), `x.StyleId = ${OTHER("CivilDoc.Styles.SurfaceStyles")};`, "x.StyleName"],
  sampleLineEnd: [OPEN_ONE("SampleLine", "sampleLine"), "var end = x.Vertices[x.Vertices.Count - 1]; end.Location = end.Location + (end.Location - x.Vertices[0].Location) * 0.1;",
    `string.Join(";", x.Vertices.Cast<SampleLineVertex>().Select(item => item.Location.ToString()))`],
  corridorSurfaceMade: [CORRIDOR, `var made = x.CorridorSurfaces.Add("$prefix_Second");
made.AddLinkCode("Top", true);
made.Boundaries.AddCorridorExtentsBoundary("Outer");
x.Rebuild();`, `string.Join(";", x.CorridorSurfaces.Cast<CorridorSurface>().Select(item => item.Name + ":" + string.Join(",", item.LinkCodes()) + ":" + item.Boundaries.Count))`],
  corridorSurfaceCodes: [CORRIDOR, `var one = x.CorridorSurfaces["$prefix_Datum"];
one.AddLinkCode("Pave", true);
one.RemoveLinkCode("Top");
one.OverhangCorrection = OverhangCorrectionType.BottomLinks;
one.Boundaries.AddCorridorExtentsBoundary("Outer");`, `string.Join(";", x.CorridorSurfaces.Cast<CorridorSurface>().Select(item => item.Name + ":" + string.Join(",", item.LinkCodes()) + ":" + item.OverhangCorrection + ":" + item.IsBuild + ":" + item.Boundaries.Count))`],
  corridorSurfaceOff: [CORRIDOR, `x.CorridorSurfaces["$prefix_Datum"].IsBuild = false;
x.Rebuild();`, `string.Join(";", x.CorridorSurfaces.Cast<CorridorSurface>().Select(item => item.Name + ":" + item.IsBuild))`],
  regionSplit: [CORRIDOR, "line.BaselineRegions[0].Split(150);", `string.Join(";", line.BaselineRegions.Cast<BaselineRegion>().Select(item => item.Name + ":" + item.StartStation + "-" + item.EndStation))`],
  regionAssembly: [CORRIDOR, `line.BaselineRegions[0].AssemblyId = Id("$assembly");
x.Rebuild();`, `string.Join(";", line.BaselineRegions.Cast<BaselineRegion>().Select(item => item.AssemblyId.Handle + ":" + item.SortedStations().Length + ":" + item.GetTargets().Count))`],
  regionAdded: [CORRIDOR, `line.BaselineRegions[0].EndStation = 200;
line.BaselineRegions.Add("Second", Id("$assembly"), 210, 300);
x.Rebuild();`, `string.Join(";", line.BaselineRegions.Cast<BaselineRegion>().Select(item => item.Name + ":" + item.StartStation + "-" + item.EndStation + ":" + item.SortedStations().Length))`],
  regionDropped: [CORRIDOR, `line.BaselineRegions.RemoveAt(0);
x.Rebuild();`, `string.Join(";", line.BaselineRegions.Cast<BaselineRegion>().Select(item => item.Name + ":" + item.StartStation + "-" + item.EndStation + ":" + item.SortedStations().Length + ":" + string.Join(",", item.GetTargets().Cast<SubassemblyTargetInfo>().Select(t => t.TargetIds.Count))))`],
  featureLineCode: [CORRIDOR, "foreach (FeatureLineCodeInfo item in x.FeatureLineCodeInfos) item.IsConnected = !item.IsConnected;",
    `string.Join(";", x.FeatureLineCodeInfos.Cast<FeatureLineCodeInfo>().Select(item => item.CodeName + "=" + item.IsConnected))`],
  corridorCodeSet: [CORRIDOR, "x.CodeSetStyleId = CivilDoc.Styles.CodeSetStyles.Cast<ObjectId>().First(id => id != x.CodeSetStyleId);", "x.CodeSetStyleName"],
  secondBaseline: [CORRIDOR, `x.Baselines.Add("Second", Id("$smokeAlignment"), Id("$smokeProfile")).BaselineRegions.Add("Whole", Id("$assembly"));
x.Rebuild();`, `string.Join(";", x.Baselines.Cast<Baseline>().Select(item => item.Name + ":" + item.BaselineRegions.Count))`],
  laneWidth: [OPEN_ONE("Autodesk.Civil.DatabaseServices.Subassembly", "laneHandle"), "x.ParamsDouble[\"Width\"].Value = x.ParamsDouble[\"Width\"].Value + 0.5;",
    `string.Join(";", x.ParamsDouble.Cast<Autodesk.Civil.Runtime.ParamDouble>().Select(item => item.Key + "=" + item.Value))`],
  laneCode: [OPEN_ONE("Autodesk.Civil.DatabaseServices.Subassembly", "laneHandle"), "x.Points[0].Codes.Add(\"MCP\");",
    `string.Join(";", x.Points.Cast<Autodesk.Civil.DatabaseServices.Point>().Select(item => string.Join(",", Enumerable.Range(0, item.Codes.Count).Select(i => item.Codes[i]))))`],
  styleDisplay: [`var style = CivilDoc.Styles.AlignmentStyles.Cast<ObjectId>().First();
var x = ((Autodesk.Civil.DatabaseServices.Styles.AlignmentStyle)Transaction.GetObject(style, OpenMode.MODE)).GetDisplayStylePlan(Autodesk.Civil.DatabaseServices.Styles.AlignmentDisplayStyleType.Line);
`, `x.Visible = !x.Visible;
x.Lineweight = LineWeight.LineWeight050;`, "x.Visible + \"|\" + x.Lineweight + \"|\" + x.Layer"],
  featureLinePoint: [OPEN_ONE("FeatureLine", "featureLine"), "x.SetPointElevation(1, x.GetPoints(Autodesk.Civil.FeatureLinePointType.AllPoints)[1].Z + 1);",
    `string.Join(";", x.GetPoints(Autodesk.Civil.FeatureLinePointType.AllPoints).Cast<Point3d>().Select(item => item.ToString()))`],
  featureLineAdded: [OPEN_ONE("FeatureLine", "featureLine"), "x.InsertElevationPoint(new Point3d(1525, 2800, 107));",
    `string.Join(";", x.GetPoints(Autodesk.Civil.FeatureLinePointType.AllPoints).Cast<Point3d>().Select(item => item.ToString()))`],
  cogoPoint: [OPEN_ONE("CogoPoint", "point"), `x.Elevation = x.Elevation + 1;
x.Easting = x.Easting + 2;
x.RawDescription = "B";`, "x.Elevation + \"|\" + x.Easting + \"|\" + x.RawDescription + \"|\" + x.PointNumber"],
  cogoPointsByList: [`CogoPoint x = (CogoPoint)Transaction.GetObject(Id("$point"), OpenMode.MODE);
`, "CivilDoc.CogoPoints.SetElevation(x.ObjectId, x.Elevation + 1);", "x.Elevation"],
  drawingScale: [`var x = CivilDoc.Settings.DrawingSettings.UnitZoneSettings;
`, "x.DrawingScale = x.DrawingScale * 2;", "x.DrawingScale"],
  // The last three: a breakline given as points ended Civil 3D, see the steps in otherCases.
  breaklineOfLine: [OPEN_ONE("TinSurface", "surface"), `x.BreaklinesDefinition.AddStandardBreaklines(new ObjectIdCollection(new[] { Id("$near") }), 1, 0, 0, 0);
x.Rebuild();`, "x.BreaklinesDefinition.Count + \"|\" + x.GetGeneralProperties().NumberOfPoints + \"|\" + x.FindElevationAtXY(1150, 1992.5)"],
  boundary: [OPEN_ONE("TinSurface", "surface"), `x.BoundariesDefinition.AddBoundaries(new Point3dCollection(new[] { new Point3d(1050, 1950, 0), new Point3d(1300, 1950, 0), new Point3d(1300, 2050, 0), new Point3d(1050, 2050, 0) }), 1, Autodesk.Civil.SurfaceBoundaryType.Outer, false);
x.Rebuild();`, "x.BoundariesDefinition.Count + \"|\" + x.GetTerrainProperties().SurfaceArea2D"],
  breakline: [OPEN_ONE("TinSurface", "surface"), `x.BreaklinesDefinition.AddStandardBreaklines(new Point3dCollection(new[] { new Point3d(1100, 1990, 109), new Point3d(1200, 1995, 110) }), 1, 0, 0, 0);
x.Rebuild();`, "x.BreaklinesDefinition.Count + \"|\" + x.GetGeneralProperties().NumberOfPoints + \"|\" + x.FindElevationAtXY(1150, 1992.5)"],
  // The same surface, not open for write any more when the script ends.
  raisedAndDowngraded: [OPEN_ONE("TinSurface", "surface"), "x.RaiseSurface(0.5); x.DowngradeOpen();", "x.GetGeneralProperties().MaximumElevation"],
  raisedOnItsOwn: [OPEN_ONE("Alignment", "alignment"), `using (var own = Database.TransactionManager.StartOpenCloseTransaction())
{
    ((TinSurface)own.GetObject(Id("$surface"), OpenMode.ForWrite)).RaiseSurface(0.5);
    own.Commit();
}`, `((TinSurface)Transaction.GetObject(Id("$surface"), OpenMode.ForRead)).GetGeneralProperties().MaximumElevation`],
  // Writes that only use a surface: do they count as a change of it?
  usedByProfile: [OPEN_ONE("Alignment", "smokeAlignment"), `var profile = (Profile)Transaction.GetObject(Id("$smokeProfile"), OpenMode.ForRead);
Profile.CreateFromSurface("$prefix_Used", x.ObjectId, Id("$surface"), profile.LayerId, profile.StyleId, CivilDoc.Styles.LabelSetStyles.ProfileLabelSetStyles[0]);`, "x.GetProfileIds().Count"],
  usedBySections: [OPEN_ONE("SampleLine", "sampleLine"), `var group = (SampleLineGroup)Transaction.GetObject(x.GroupId, OpenMode.ForWrite);
foreach (SectionSource source in group.GetSectionSources())
    if (source.SourceId == Id("$surface")) source.IsSampled = !source.IsSampled;`, "x.GetSectionIds().Count"],
  usedByVolume: [OPEN_ONE("Alignment", "alignment"), `var other = (TinSurface)Transaction.GetObject(TinSurface.Create("$prefix_Other", CivilDoc.Styles.SurfaceStyles[0]), OpenMode.ForWrite);
other.PasteSurface(Id("$surface"));
other.RaiseSurface(1);
TinVolumeSurface.Create("$prefix_Between", Id("$surface"), other.ObjectId);`, "CivilDoc.GetSurfaceIds().Count"],
  // Surfaces that Civil 3D updates because what they are made from has changed.
  belowCorridor: [CORRIDOR, `var lane = (Autodesk.Civil.DatabaseServices.Subassembly)Transaction.GetObject(Id("$laneHandle"), OpenMode.ForWrite);
lane.ParamsDouble["Width"].Value = lane.ParamsDouble["Width"].Value + 0.5;
x.Rebuild();`, DEPENDENTS_READ],
  belowFeatureLine: [OPEN_ONE("FeatureLine", "featureLine"), "x.SetPointElevation(1, x.GetPoints(Autodesk.Civil.FeatureLinePointType.AllPoints)[1].Z + 1);", DEPENDENTS_READ],
  erasedSurface: [OPEN_ONE("TinSurface", "joined"), "x.Erase();", "x.Name + \"|\" + x.GetGeneralProperties().NumberOfPoints"],
};
/** Cases that need the surfaces of the step "dependents"; those would be updated in the other cases as well. */
const WITH_DEPENDENTS = ["belowCorridor", "belowFeatureLine", "erasedSurface"];
for (const [name, [open, change, read]] of Object.entries(OTHERS)) {
  const text = (mode) => ID + open.replaceAll("OpenMode.MODE", `OpenMode.${mode}`);
  BODIES[`read-${name}`] = ["query", `${text("ForRead")}return (${read}).ToString();`];
  BODIES[`change-${name}`] = ["write", `${text("ForWrite")}${change}
return true;`];
}
// What the second half needs besides the corridor: a surface of the corridor, a feature line and a point;
// and the smoke test's own objects by name.
BODIES.extras = ["write", `${ID}var corridor = (Corridor)Transaction.GetObject(Id("$corridor"), OpenMode.ForWrite);
corridor.CorridorSurfaces.Add("$prefix_Datum").AddLinkCode("Top", true);
corridor.Rebuild();
var space = (BlockTableRecord)Transaction.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(Database), OpenMode.ForWrite);
var drawn = new Polyline3d(Poly3dType.SimplePoly, new Point3dCollection(new[] { new Point3d(1500, 2800, 100), new Point3d(1550, 2800, 103), new Point3d(1600, 2820, 104) }), false);
var drawnId = space.AppendEntity(drawn);
Transaction.AddNewlyCreatedDBObject(drawn, true);
var alignments = CivilDoc.GetAlignmentIds().Cast<ObjectId>().Select(id => (Alignment)Transaction.GetObject(id, OpenMode.ForRead)).ToList();
var smoke = alignments.First(item => item.Name == "MCP_Centerline");
var region = corridor.Baselines[0].BaselineRegions[0];
var group = (SampleLineGroup)Transaction.GetObject(smoke.GetSampleLineGroupIds()[0], OpenMode.ForRead);
return new
{
    featureLine = FeatureLine.Create("$prefix_Edge", drawnId).Handle.ToString(), point = CivilDoc.CogoPoints.Add(new Point3d(1500, 2850, 100), "A", true).Handle.ToString(),
    smokeAlignment = smoke.Handle.ToString(), profileView = smoke.GetProfileViewIds()[0].Handle.ToString(), sampleLine = group.GetSampleLineIds()[0].Handle.ToString(),
    smokeProfile = smoke.GetProfileIds().Cast<ObjectId>().Select(id => (Profile)Transaction.GetObject(id, OpenMode.ForRead)).First(item => item.ProfileType == ProfileType.FG).Handle.ToString(),
    surface = CivilDoc.GetSurfaceIds().Cast<ObjectId>().Select(id => (Autodesk.Civil.DatabaseServices.Surface)Transaction.GetObject(id, OpenMode.ForRead)).First(item => item.Name == "MCP_Ground").Handle.ToString(),
    assembly = CivilDoc.AssemblyCollection.Cast<ObjectId>().First(id => id != region.AssemblyId).Handle.ToString(),
    laneHandle = CivilDoc.SubassemblyCollection.Cast<ObjectId>().First(id => ((Autodesk.Civil.DatabaseServices.Subassembly)Transaction.GetObject(id, OpenMode.ForRead)).Name == "$lane").Handle.ToString()
};`];

BODIES.dependents = ["write", `${ID}var corridor = (Corridor)Transaction.GetObject(Id("$corridor"), OpenMode.ForRead);
var datum = corridor.CorridorSurfaces["$prefix_Datum"].SurfaceId;
TinSurface Open(ObjectId id) => (TinSurface)Transaction.GetObject(id, OpenMode.ForWrite);
var ground = Open(TinSurface.Create("$prefix_Ground", CivilDoc.Styles.SurfaceStyles[0]));
ground.AddVertices(new Point3dCollection(new[] { new Point3d(1000, 2700, 98), new Point3d(1650, 2700, 98), new Point3d(1650, 2900, 99), new Point3d(1000, 2900, 99) }));
ground.BreaklinesDefinition.AddStandardBreaklines(new ObjectIdCollection(new[] { Id("$featureLine") }), 1, 0, 0, 0);
ground.AutoRebuild = true;
ground.Rebuild();
var joined = Open(TinSurface.Create("$prefix_Joined", CivilDoc.Styles.SurfaceStyles[0]));
joined.PasteSurface(ground.ObjectId);
joined.PasteSurface(datum);
joined.AutoRebuild = true;
joined.Rebuild();
var volume = (TinVolumeSurface)Transaction.GetObject(TinVolumeSurface.Create("$prefix_Volume", ground.ObjectId, datum), OpenMode.ForWrite);
volume.AutoRebuild = true;
return new { ground = ground.Handle.ToString(), joined = joined.Handle.ToString(), volume = volume.Handle.ToString() };`];

const options = { reopen: "yes" };
for (let index = 2; index < process.argv.length; index += 2) {
  const [key, value] = [process.argv[index], process.argv[index + 1]];
  if (key === "--port") options.port = Number(value);
  else if (["--drawing", "--out", "--only", "--cases", "--undo-by", "--reopen", "--bodies"].includes(key) && value) options[key.slice(2)] = value;
  else throw new Error(`Unknown option ${key} ${value ?? ""}`);
}
if (options.bodies) {
  fs.mkdirSync(options.bodies, { recursive: true });
  const sample = { corridor: "1F", alignment: "1F", profile: "1F", line: "1F", lane: "X", laneHandle: "1F", prefix: "X", surface: "1F", assembly: "1F", profileView: "1F", sampleLine: "1F", smokeAlignment: "1F", smokeProfile: "1F", featureLine: "1F", ground: "1F", joined: "1F", volume: "1F", point: "1F", near: "1F", name: "X", text: "X", region: "X", end: "100.0",
    tangents: "25", rule: "CurveAtIncrement", highLow: "false", midOrdinate: "0.1", midOrdinateTargets: "0.1" };
  for (const [name, [kind, text]] of Object.entries(BODIES)) fs.writeFileSync(path.join(options.bodies, `${kind}.${name}.${name === "change-drawingScale" ? "note" : "passes"}.cs`), fill(text, sample));
  process.exit(0);
}
if (!Number.isInteger(options.port)) throw new Error("--port is required.");
const unknown = (options.cases?.split(",") ?? []).filter((name) => !OTHERS[name]);
if (unknown.length > 0) throw new Error(`Unknown case ${unknown.join(", ")}; known: ${Object.keys(OTHERS).join(", ")}`);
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

/** Writes (a body or a recipe by name), takes them back in reverse order, and says what is still different. */
async function undone(id, writes, inputs = {}) {
  const before = await state();
  const ids = [];
  for (const [name, values] of writes) {
    const work = BODIES[name] ? { code: fill(BODIES[name][1], { ...made, prefix: PREFIX, ...values }) } : { skill: name, params: values };
    const written = await call("civil3d_execute", { ...work, description: `Undo leftovers: ${name}`, ...inputs });
    if (written.isError) return print(id, { refused: `${name}: ${written.error.code}: ${written.error.message}`.slice(0, 300), undoneFirst: ids.length });
    ids.push(written.receipt.writeId);
  }
  const between = await state();
  const undo = [];
  for (const undoWriteId of ids.reverse()) {
    const reply = await call("civil3d_execute", { undoWriteId, description: "Undo leftovers: undo", ...inputs });
    undo.push(reply.isError ? { error: `${reply.error.code}: ${reply.error.message}` } : reply.receipt?.undo);
    if (reply.isError) break;
  }
  const after = await state();
  print(id, { changed: differences(before, between), left: differences(before, after), undo });
}
/** A preview, or a script that fails: the drawing should be as before, and the receipt should say what was done for it. */
async function rolledBack(id, args) {
  const before = await state();
  const started = Date.now();
  const reply = await call("civil3d_execute", { ...args, description: `Undo leftovers: ${id}` });
  const ms = Date.now() - started;
  const { valuesSetBack, notRestored, valuesUnread, changes, dbmodBefore, dbmodAfter } = reply.receipt ?? {};
  print(id, { left: differences(before, await state()), ...(reply.isError ? { error: `${reply.error.code}: ${reply.error.message}`.slice(0, 200) } : {}),
    valuesSetBack, notRestored, valuesUnread, rolledBack: changes?.rolledBack, dbmod: [dbmodBefore, dbmodAfter], ms });
}
/** What a rebuild makes of the corridor, against the state before it and against the first one. */
async function rebuiltAfter(id, first) {
  const before = await state();
  await write("rebuild");
  const rebuilt = await state();
  print(id, { changed: differences(before, rebuilt), againstTheFirst: differences(first, rebuilt) });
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
  Object.assign(made, { corridor: road.corridor, lane: road.lane, near: road.near });
  const first = await state();
  print("S1 the corridor", { road, first });
  if (options.only !== "others") await corridorCases(road, first);
  if (options.only !== "corridor") await otherCases();
} catch (error) {
  report.stopped = String(error?.message ?? error);
  print("STOPPED", report.stopped);
} finally {
  await client.close().catch(() => {});
}
fs.writeFileSync(reportFile, `${JSON.stringify(report, null, 2)}\n`, "utf8");
console.log(`Report: ${reportFile}`);
process.exitCode = report.stopped ? 1 : 0;

/** The surfaces in a receipt's change list, by group and type; null when there are none. */
function surfacesIn(changes) {
  const found = ["added", "modified", "erased"].flatMap((group) => Object.entries(changes?.[group]?.byType ?? {})
    .filter(([type]) => /Surface/.test(type)).map(([type, count]) => [`${group} ${type}`, count]));
  return found.length > 0 ? Object.fromEntries(found) : null;
}

/** One change after another, each undone before the next. A refused one is named and passed over. */
async function otherCases() {
  Object.assign(made, (await write("extras")).data);
  // A reading that fails is a result too.
  const look = async (name) => {
    const result = await call("civil3d_query", { code: fill(BODIES[`read-${name}`][1], { ...made, prefix: PREFIX }) });
    return result.isError ? `${result.error.code}: ${result.error.message}`.slice(0, 200) : result.data;
  };
  for (const name of options.cases?.split(",") ?? Object.keys(OTHERS)) {
    if (WITH_DEPENDENTS.includes(name) && !made.volume) Object.assign(made, (await write("dependents")).data);
    // Each step is named before it is sent: when Civil 3D ends, the last line says where. .NET cleans up
    // after every step, because Civil 3D ended here while an object was cleaned up that was already gone.
    const step = async (text, action) => {
      console.log(`... ${name}: ${text}`);
      const result = await action();
      await query("collect");
      return result;
    };
    const id = `M ${name}`;
    const before = await step("read", () => look(name));
    const written = await step("write", () => call("civil3d_execute", { code: fill(BODIES[`change-${name}`][1], { ...made, prefix: PREFIX }), description: `Undo leftovers: ${name}` }));
    if (written.isError) {
      print(id, { refused: `${written.error.code}: ${written.error.message}`.slice(0, 300), same: before === await look(name) });
      continue;
    }
    // Whether Civil 3D reports a change of a surface, the script's own or one that followed it.
    const surfaces = surfacesIn(written.receipt?.changes);
    if (surfaces) console.log(`    surfaces in the receipt: ${JSON.stringify(surfaces)}`);
    const between = await step("read after the write", () => look(name));
    const reply = await step("undo", async () => {
      if (options["undo-by"] !== "command") return call("civil3d_execute", { undoWriteId: written.receipt.writeId, description: "Undo leftovers: undo" });
      await query("userUndo");
      await pause(3000);
      return { receipt: { undo: "by Civil 3D's own U" } };
    });
    const after = await step("read after the undo", () => look(name));
    const undo = reply.isError ? `${reply.error.code}: ${reply.error.message}` : reply.receipt?.undo;
    print(id, { ...(before === between ? { changedNothing: before } : before === after ? { back: true } : { back: false, before, between, after }), undo, ...(surfaces && { surfaces }) });
    // The plugin does not undo a change of a surface; it stays in this throwaway drawing.
    const surface = reply.error?.code === "CIVIL3D.UNDO_REFUSED" && written.receipt.undoWarning;
    if (reply.isError && before !== between && !surface && reply.error.code !== "CIVIL3D.UNDO_FAILED") throw new StopRun(`${name}: the write could not be undone and is still in the drawing.`);
  }
}

async function corridorCases(road, first) {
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
  await rebuiltAfter("K2b a rebuild after that undo", first);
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
  await rebuiltAfter("K8b a rebuild after that undo", first);
  await reset("K8", first);
  await undone("K9 the end of the region and a station with a rebuild", [["endAndRebuild"]]);
  await rebuiltAfter("K9b a rebuild after that undo", first);
  await reset("K9", first);
  await undone("K15 the recipe sets spacing, curve rule and mid-ordinate distance", [["set_corridor_region_frequency", { corridorHandle: road.corridor, regionNamePattern: "*",
    alongTangents: 10, curveRule: first.options.startsWith("CurveByCurvature") ? "increment" : "curvature", midOrdinate: 0.05, targetMidOrdinate: 0.05, rebuild: true }]]);
  await rebuiltAfter("K15b a rebuild after that undo", first);
  await reset("K15", first);
  await undone("K10 a rebuild alone", [["rebuild"]]);
  await reset("K10", first);

  // Previews, and scripts that fail after the change.
  const slot = { corridorHandle: road.corridor, logicalName: road.slot, targetType: "Offset", subassemblyName: road.lane, regionNamePattern: "*", rebuild: true };
  const body = (name, values) => ({ code: fill(BODIES[name][1], { ...made, prefix: PREFIX, ...values }) });
  const preview = (skill, params) => ({ ...(typeof skill === "string" ? { skill, params } : skill), preview: true });
  await rolledBack("P1 preview: a target with its rebuild", preview(body("targetAndRebuild", near)));
  await rolledBack("P2 preview: a target, no rebuild", preview(body("target", near)));
  await rolledBack("P3 preview: the recipe sets a target", preview("set_corridor_region_targets", { ...slot, targetHandles: [road.near] }));
  await rolledBack("P4 failed script: a target with its rebuild", body("targetAndFail", near));
  await rolledBack("P5 failed script: both mid-ordinate distances", body("midOrdinateAndFail"));
  await reset("P5", first);
  await write("targetAndRebuild", near);
  await rolledBack("P6 preview: a target taken away", preview(body("clearAndRebuild")));
  await rolledBack("P7 preview: another target in place of one", preview(body("targetAndRebuild", far)));
  await rolledBack("P8 preview: the recipe takes the target away", preview("set_corridor_region_targets", { ...slot, mode: "clear" }));
  await rolledBack("P9 preview: a second target beside it", preview("set_corridor_region_targets", { ...slot, mode: "add", targetHandles: [road.far], targetToOption: "Farthest" }));
  const both = { ...slot, mode: "add", targetHandles: [road.far], targetToOption: "Farthest", useSameSideTarget: "true" };
  await must("civil3d_execute", { skill: "set_corridor_region_targets", params: both, description: "Undo leftovers: two targets" });
  await rolledBack("P10 preview: both targets taken away", preview("set_corridor_region_targets", { ...slot, mode: "clear" }));
  await rolledBack("P11 preview: one of two targets taken away", preview("set_corridor_region_targets", { ...slot, mode: "remove", targetHandles: [road.near] }));
  await rolledBack("P12 preview: the other choice between two targets", preview("set_corridor_region_targets", { ...slot, targetHandles: [road.near, road.far], targetToOption: "Nearest", useSameSideTarget: "false" }));
  await undone("K14 one target in place of two", [["targetAndRebuild", near]]);
  await reset("P9", first);
  // The same in a drawing without unsaved changes: the mark should be gone again.
  await write("rebuild", {}, { saveDrawing: true });
  await pause(4000);
  await rolledBack("P13 preview in a saved drawing: a target with its rebuild", preview(body("targetAndRebuild", near)));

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
}
