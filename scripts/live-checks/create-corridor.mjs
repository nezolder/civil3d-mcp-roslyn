#!/usr/bin/env node
// Live check of the recipe create_corridor, through this checkout's built server, in a throwaway
// drawing that the live smoke test made (it needs the smoke test's alignment and design profile).
//
//   npm run build
//   node scripts/live-checks/create-corridor.mjs --port <port> --drawing <mcp_smoke*.dwg> [--out <folder>] [--only refuse,build,line]
//   node scripts/live-checks/create-corridor.mjs --bodies <folder>   (only writes the C# bodies, for the check in tests/skills)
//
// It makes its own objects, all named MCP_New_<time>, and saves them in the throwaway drawing.
//
//   R  refuse: wrong inputs are refused and a preview is taken back; the drawing holds no new corridor after either
//   B  build: one baseline with three regions, two assemblies, a gap, spacing and two surfaces; stations,
//      built points and surfaces are measured without a recipe, in the drawing and in the saved file
//   L  line: an alignment and a feature line as baselines of one corridor
import { ID, near, parseArguments, runCheck, same, STAMP, STYLES } from "./harness.mjs";
import { NAMES } from "../live-smoke/lib.mjs";

const NAME = "create-corridor";
const PREFIX = `MCP_New_${STAMP}`;

const BODIES = {
  styles: STYLES,

  // Two assemblies of two stock lanes, one narrower, and a feature line beside the axis with heights of its own.
  parts: ["write", `var axis = (Alignment)Transaction.GetObject(CivilDoc.GetAlignmentIds().Cast<ObjectId>().First(id => ((Alignment)Transaction.GetObject(id, OpenMode.ForRead)).Name == "$alignment"), OpenMode.ForRead);
var design = axis.GetProfileIds().Cast<ObjectId>().Select(id => (Profile)Transaction.GetObject(id, OpenMode.ForRead)).First(p => p.Name == "$profile");
var ground = axis.GetProfileIds().Cast<ObjectId>().Select(id => (Profile)Transaction.GetObject(id, OpenMode.ForRead)).First(p => p.Name != "$profile");
string Make(string name, double width, double y, string kind = "BasicLane")
{
    var place = new Point3d(700, y, 0);
    var assemblyId = CivilDoc.AssemblyCollection.Add("$prefix_" + name, AssemblyType.UndividedCrownedRoad, place);
    var assembly = (Assembly)Transaction.GetObject(assemblyId, OpenMode.ForWrite);
    foreach (var side in new[] { SubassemblySideType.Right, SubassemblySideType.Left })
    {
        var laneId = CivilDoc.SubassemblyCollection.ImportStockSubassembly("$prefix_" + name + "_" + side, "Subassembly." + kind, place);
        var lane = (Autodesk.Civil.DatabaseServices.Subassembly)Transaction.GetObject(laneId, OpenMode.ForWrite);
        lane.Side = side;
        if (width > 0) lane.ParamsDouble["Width"].Value = width;
        assembly.AddSubassembly(laneId);
    }
    return assembly.Handle.ToString();
}
var wide = Make("Wide", 4.0, 0);
var narrow = Make("Narrow", 2.5, 40);
var aimed = Make("Aimed", 0, 120, "LaneSuperelevationAOR");
var bare = (Assembly)Transaction.GetObject(CivilDoc.AssemblyCollection.Add("$prefix_Bare", AssemblyType.UndividedCrownedRoad, new Point3d(700, 80, 0)), OpenMode.ForRead);
var space = (BlockTableRecord)Transaction.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(Database), OpenMode.ForWrite);
var points = new Point3dCollection();
for (var i = 0; i <= 4; i++)
{
    double x = 0, y = 0;
    axis.PointLocation(axis.StartingStation + 10 + 20 * i, 25, ref x, ref y);
    points.Add(new Point3d(x, y, 120 + 0.5 * i));
}
var path = new Polyline3d(Poly3dType.SimplePoly, points, false);
var pathId = space.AppendEntity(path);
Transaction.AddNewlyCreatedDBObject(path, true);
var line = (FeatureLine)Transaction.GetObject(FeatureLine.Create("$prefix_Line", pathId), OpenMode.ForRead);
// The stock lane's codes follow the language of the installation, so they come from the smoke test's corridor: top, pave, datum.
var codes = CivilDoc.CorridorCollection.Cast<ObjectId>().Select(id => (Corridor)Transaction.GetObject(id, OpenMode.ForRead)).First(c => c.Name == "$corridor").GetLinkCodes();
return new { success = true, top = codes[0], datum = codes[2], alignment = axis.Handle.ToString(), design = design.Handle.ToString(), ground = ground.Handle.ToString(), wide, narrow, aimed, bare = bare.Handle.ToString(),
    line = line.Handle.ToString(), lineLength = line.Length2D,
    codeSet = ((Autodesk.Civil.DatabaseServices.Styles.StyleBase)Transaction.GetObject(CivilDoc.Styles.CodeSetStyles.Cast<ObjectId>().Last(), OpenMode.ForRead)).Name,
    surfaceStyle = ((Autodesk.Civil.DatabaseServices.Styles.StyleBase)Transaction.GetObject(CivilDoc.Styles.SurfaceStyles.Cast<ObjectId>().Last(), OpenMode.ForRead)).Name,
    start = Math.Max(axis.StartingStation, design.StartingStation), end = Math.Min(axis.EndingStation, design.EndingStation) };`],

  // How many corridors, corridor surfaces and surfaces the drawing holds.
  count: ["query", `return new { corridors = CivilDoc.CorridorCollection.Count, surfaces = CivilDoc.GetSurfaceIds().Count,
    named = CivilDoc.CorridorCollection.Cast<ObjectId>().Select(id => ((Corridor)Transaction.GetObject(id, OpenMode.ForRead)).Name).Where(n => n.StartsWith("$prefix")).ToList() };`],

  // The corridor as it is: every region with its stations, the widest and the narrowest section inside it, and the height of the
  // axis point against the design. At a station that two regions share Civil 3D may answer with the section of the other one.
  measure: ["query", `var corridor = CivilDoc.CorridorCollection.Cast<ObjectId>().Select(id => (Corridor)Transaction.GetObject(id, OpenMode.ForRead)).First(c => c.Name == "$name");
var regions = new List<object>();
foreach (Baseline baseline in corridor.Baselines)
    foreach (BaselineRegion region in baseline.BaselineRegions)
    {
        double most = 0, least = double.MaxValue, off = 0, step = 0;
        double? previous = null;
        var compared = 0;
        var stations = region.SortedStations();
        foreach (var station in stations)
        {
            if (previous != null) step = Math.Max(step, station - previous.Value);
            previous = station;
            var design = baseline.IsFeatureLineBased() ? double.NaN : ((Profile)Transaction.GetObject(baseline.ProfileId, OpenMode.ForRead)).ElevationAt(Math.Min(Math.Max(station, region.StartStation), region.EndStation));
            double width = 0;
            foreach (AppliedSubassembly part in region.AppliedAssemblies.GetItemAt(station).GetAppliedSubassemblies())
                foreach (CalculatedPoint p in part.Points)
                {
                    width = Math.Max(width, Math.Abs(p.StationOffsetElevationToBaseline.Y));
                    if (Math.Abs(p.StationOffsetElevationToBaseline.Y) < 1e-6 && Math.Abs(p.StationOffsetElevationToBaseline.Z) < 1e-6 && !double.IsNaN(design)) { off = Math.Max(off, Math.Abs(p.XYZ.Z - design)); compared++; }
                }
            if (station - region.StartStation < 1e-6 || region.EndStation - station < 1e-6) continue;
            (most, least) = (Math.Max(most, width), Math.Min(least, width));
        }
        regions.Add(new { baseline = baseline.Name, region = region.Name, start = region.StartStation, end = region.EndStation, sections = stations.Length, widest = most, narrowest = least, heightOff = off, heightsCompared = compared, largestStep = step,
            rule = region.AppliedAssemblySetting.CorridorAlongCurvesOption.ToString(), tangents = region.AppliedAssemblySetting.FrequencyAlongTangents });
    }
var surfaces = new List<object>();
foreach (CorridorSurface s in corridor.CorridorSurfaces)
{
    var surface = s.SurfaceId.IsNull ? null : (TinSurface)Transaction.GetObject(s.SurfaceId, OpenMode.ForRead);
    surfaces.Add(new { s.Name, codes = string.Join(",", s.LinkCodes()), overhang = s.OverhangCorrection.ToString(), boundaries = s.Boundaries.Count, style = surface?.StyleName, points = surface?.GetGeneralProperties().NumberOfPoints, area = surface?.GetTerrainProperties().SurfaceArea2D });
}
return new { corridor.IsOutOfDate, corridor.Layer, codeSet = corridor.CodeSetStyleName, regions, surfaces };`]
};

const options = parseArguments({ name: NAME, groups: ["refuse", "build", "line"], bodies: BODIES,
  sample: { prefix: "MCP_New_Sample", name: "MCP_New_Sample_Road", alignment: NAMES.alignment, profile: NAMES.designProfile, corridor: NAMES.corridor, surface: NAMES.surface } });

await runCheck({ name: NAME, bodies: BODIES, options, prefix: PREFIX }, async (live) => {
  let parts;
  await live.need("P1 assemblies and a feature line", async () => {
    parts = await live.make("parts", { alignment: NAMES.alignment, profile: NAMES.designProfile, corridor: NAMES.corridor }, "assemblies and a feature line");
    return [parts.end - parts.start > 200 && near(parts.lineLength, 80, 5), parts];
  });
  const count = () => live.read("count");
  const measure = (name) => live.read("measure", { name });
  const axis = [{ name: "Axis", source: parts.alignment, profile: parts.design }];
  const region = (name, from, to, assembly = parts.wide, spacing = 0, baseline = "Axis") => ({ baseline, name, assembly, from, to, spacing });
  const create = (name, params) => ({ skill: "create_corridor", params: { name: `${PREFIX}_${name}`, ...params } });
  const top = (name, linkCodes = parts.top) => ({ name: `${PREFIX}_${name}`, linkCodes, featureLineCodes: "", overhang: "top", outerBoundary: true });

  if (options.groups.includes("refuse")) {
    const before = await count();
    const wrong = {
      "a name that exists": [{ skill: "create_corridor", params: { name: NAMES.corridor, baselines: axis, regions: [region("A", "", "")] } }, /this name exists/],
      "regions that overlap": [create("Bad", { baselines: axis, regions: [region("A", "", "60"), region("B", "50", "")] }), /must not overlap/],
      "a region past the profile": [create("Bad", { baselines: axis, regions: [region("A", "", String(parts.end + 5))] }), /reaches past/],
      "a station that is not a number": [create("Bad", { baselines: axis, regions: [region("A", "0+050", "")] }), /raw stations/],
      "an assembly without a subassembly": [create("Bad", { baselines: axis, regions: [region("A", "", "", parts.bare)] }), /no subassembly/],
      "a feature line with a profile": [create("Bad", { baselines: [{ name: "Axis", source: parts.line, profile: parts.design }], regions: [region("A", "", "")] }), /takes its heights from the line/],
      "a code that is not built": [create("Bad", { baselines: axis, regions: [region("A", "", "")], surfaces: [top("Bad", "NoSuchCode")] }), /does not have these codes/],
      "far too many sections": [create("Bad", { baselines: axis, regions: [region("A", "", "", parts.wide, 0.001)] }), /more than 20000/],
    };
    for (const [what, [args, pattern]] of Object.entries(wrong))
      await live.step(`R refused: ${what}`, async () => {
        const reply = await live.refused(args, pattern, what);
        return [reply.ok && same(await count(), before), reply.text?.slice(0, 200)];
      });
    await live.step("R preview builds and leaves nothing", async () => {
      const reply = await live.execute({ ...create("Trial", { baselines: axis, regions: [region("A", "", "", parts.wide, 10)], surfaces: [top("Trial")] }), preview: true }, "preview");
      const data = live.payload(reply);
      return [data.success === true && data.regions[0].sections > 0 && reply.receipt.changes.rolledBack === true && same(await count(), before),
        { sections: data.regions[0].sections, dbmod: await live.dbmod() }];
    });
  }

  if (options.groups.includes("build")) {
    const name = `${PREFIX}_Road`;
    let made;
    await live.need("B1 three regions, two assemblies, a gap and two surfaces", async () => {
      made = await live.write(create("Road", { baselines: axis, layer: "0",
        regions: [region("First", "", "80", parts.wide, 10), region("Second", "", "140", parts.narrow, 5), region("Third", "160", "", parts.wide)],
        surfaces: [top("Top"), { name: `${PREFIX}_Datum`, linkCodes: parts.datum, featureLineCodes: "", overhang: "bottom", outerBoundary: false }] }), "create a corridor");
      return [made.regions.length === 3 && made.gaps.length === 1 && near(made.gaps[0].length, 20, 1e-9) && made.corridorOutOfDate === false, made];
    });
    const right = (now) => {
      const [first, second, third] = now.regions;
      return now.isOutOfDate === false && now.regions.length === 3 && now.layer === "0"
        && first.start === parts.start && first.end === 80 && second.start === 80 && second.end === 140 && third.start === 160 && third.end === parts.end
        && [[first, 4], [second, 2.5], [third, 4]].every(([r, width]) => near(r.widest, width, 1e-6) && near(r.narrowest, width, 1e-6))
        && first.largestStep <= 10 + 1e-6 && second.largestStep <= 5 + 1e-6 && first.tangents === 10 && second.tangents === 5
        && now.regions.every((r) => r.sections > 2 && r.heightsCompared >= r.sections && r.heightOff < 1e-6);
    };
    await live.step("B2 stations, widths and heights measured without a recipe", async () => {
      const now = await measure(name);
      return [right(now), now];
    });
    await live.step("B3 the surfaces have points, codes and the boundary", async () => {
      const { surfaces } = await measure(name);
      const [road, datum] = [surfaces.find((s) => s.name.endsWith("_Top")), surfaces.find((s) => s.name.endsWith("_Datum"))];
      // Two lanes along each region; the gap of 20 has no surface inside the boundary.
      const area = 8 * (80 - parts.start) + 5 * 60 + 8 * (parts.end - 160);
      return [road.points > 10 && datum.points > 10 && road.codes === parts.top && datum.codes === parts.datum && road.overhang === "TopLinks" && datum.overhang === "BottomLinks" && road.boundaries === 1 && datum.boundaries === 0
        && near(road.area, area, area * 0.02), { surfaces, area }];
    });
    await live.step("B4 the saved file holds the same", async () => {
      const now = await live.readFile("measure", { name });
      return [right({ ...now, isOutOfDate: false }), now];
    });
    await live.step("B5 corridor_region_inventory finds only the gap that was asked for", async () => {
      const reply = await live.recipe("corridor_region_inventory", { corridorHandle: made.corridorHandle });
      return [reply.findingCount === 1 && reply.findings[0].finding === "GAP_BETWEEN_REGIONS" && near(reply.findings[0].length, 20, 1e-9), reply.findings];
    });
    await live.step("B6 undone: the corridor and its surfaces are gone", async () => {
      const before = await count();
      const reply = await live.commit(create("Short", { baselines: axis, regions: [region("A", "20", "60", parts.narrow, 5)] }), "a corridor to undo");
      const undo = await live.undo(reply.receipt.writeId, { saveDrawing: true });
      return [undo.ok && same(await count(), before), undo];
    });
  }

  if (options.groups.includes("line")) {
    await live.step("L1 an alignment and a feature line in one corridor", async () => {
      const made = await live.write(create("Two", { baselines: [...axis, { name: "Edge", source: parts.line, profile: "" }],
        regions: [region("Road", "", "100", parts.wide, 10), region("Path", "", "", parts.narrow, 5, "Edge")] }), "two baselines");
      const now = await measure(`${PREFIX}_Two`);
      const path = now.regions.find((r) => r.region === "Path");
      return [now.regions.length === 2 && path.sections > 10 && near(path.widest, 2.5, 1e-6) && near(path.narrowest, 2.5, 1e-6) && near(path.end - path.start, parts.lineLength, 1e-3) && now.isOutOfDate === false, { made: made.regions, now: now.regions }];
    });
    await live.step("L2 styles by name, and the target slots that are still empty", async () => {
      const made = await live.write(create("Aimed", { baselines: axis, regions: [region("Road", "", "60", parts.aimed, 10)], surfaces: [top("Styled")], codeSetStyle: parts.codeSet, surfaceStyle: parts.surfaceStyle }), "styles and targets");
      const now = await measure(`${PREFIX}_Aimed`);
      const audit = await live.recipe("corridor_target_audit", { corridorHandle: made.corridorHandle });
      return [made.codeSetStyle === parts.codeSet && now.codeSet === parts.codeSet && now.surfaces[0].style === parts.surfaceStyle && made.emptyTargetSlots === 4
        && made.emptyTargets.every((t) => ["Offset", "Elevation"].includes(t.type) && t.logicalName), { empty: made.emptyTargets, codeSet: now.codeSet, surfaces: now.surfaces, audit: Object.keys(audit) }];
    });
  }
});
