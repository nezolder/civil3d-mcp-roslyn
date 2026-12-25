#!/usr/bin/env node
// Live check of the corridors that Civil 3D rebuilds by itself after a recipe has built another one,
// and of building a corridor anew whose regions are not in station order, through this checkout's
// built server, in a throwaway drawing that the live smoke test made (it needs the smoke test's
// corridor). The crash that the held garbage collection prevents needs a large model; here the check
// is that the plugin holds it when it should and that Civil 3D's own rebuild still does its work.
// It needs a plugin with the feature collectionHold.
//
//   npm run build
//   node scripts/live-checks/automatic-corridors.mjs --port <port> --drawing <mcp_smoke*.dwg> [--out <folder>] [--only automatic,hold,order]
//   node scripts/live-checks/automatic-corridors.mjs --bodies <folder>   (only writes the C# bodies, for the check in tests/skills)
//
// It makes its own objects, all named MCP_Auto_<time>, and saves them in the throwaway drawing.
//
//   A  automatic: one corridor and three that rebuild automatically. The first follows its lane edge through a
//      dynamic feature line, the second hits its surface, the third has nothing to do with it. After each
//      recipe the first two have followed and none is out of date, also after a failed and an undone call
//   H  hold: the plugin holds the collection after own code that writes, is previewed or fails, not after
//      a query; also when no corridor rebuilds automatically, because the drawing has subassemblies. It ends
//      the hold by itself once Civil 3D is at rest. That closing Civil 3D right after a write does not end it
//      with an error is checked by hand: close it and look for a crash of acad.exe in the Windows event log
//   O  order: a corridor whose regions are not listed by station is built anew
import { ID, parseArguments, pause, runCheck, same, STAMP } from "./harness.mjs";

const NAME = "automatic-corridors";
const PREFIX = `MCP_Auto_${STAMP}`;

const BODIES = {
  // A lane corridor on the smoke test's axis with a surface, and a site for the feature lines.
  main: ["write", `Corridor source = null;
foreach (ObjectId id in CivilDoc.CorridorCollection) if (Transaction.GetObject(id, OpenMode.ForRead) is Corridor c && c.Name == "MCP_Corridor") source = c;
if (source == null) throw new InvalidOperationException("The corridor of the smoke test is not here.");
var place = new Point3d(900, 3600, 0);
var assemblyId = CivilDoc.AssemblyCollection.Add("$prefix_Main", AssemblyType.UndividedCrownedRoad, place);
var assembly = (Assembly)Transaction.GetObject(assemblyId, OpenMode.ForWrite);
var laneId = CivilDoc.SubassemblyCollection.ImportStockSubassembly("$prefix_Lane", "Subassembly.BasicLane", place);
((Autodesk.Civil.DatabaseServices.Subassembly)Transaction.GetObject(laneId, OpenMode.ForWrite)).Side = SubassemblySideType.Right;
assembly.AddSubassembly(laneId);
var corridor = (Corridor)Transaction.GetObject(CivilDoc.CorridorCollection.Add("$prefix_Main", "Axis", source.Baselines[0].AlignmentId, source.Baselines[0].ProfileId, "Whole", assemblyId), OpenMode.ForWrite);
corridor.RebuildAutomatic = false;
corridor.Rebuild();
var top = corridor.CorridorSurfaces.Add("$prefix_Top");
top.AddLinkCode(corridor.GetLinkCodes()[0], true);
corridor.Rebuild();
Autodesk.Civil.DatabaseServices.Site.Create(CivilDoc, "$prefix_Site");
return new { success = true, corridor = corridor.Handle.ToString(), region = corridor.Baselines[0].BaselineRegions[0].RegionGUID.ToString(), lane = "$prefix_Lane", assembly = assembly.Handle.ToString(), profile = corridor.Baselines[0].ProfileId.Handle.ToString() };`],

  followers: ["write", `${ID}var main = (Corridor)Transaction.GetObject(Id("$corridor"), OpenMode.ForWrite);
var baseline = main.Baselines[0];
ObjectId site = ObjectId.Null;
foreach (ObjectId id in CivilDoc.GetSiteIds()) if (((Autodesk.Civil.DatabaseServices.Site)Transaction.GetObject(id, OpenMode.ForRead)).Name == "$prefix_Site") site = id;
var space = (BlockTableRecord)Transaction.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(Database), OpenMode.ForWrite);
ObjectId AssemblyWith(string name, string className, double y)
{
    var place = new Point3d(900, y, 0);
    var partId = CivilDoc.SubassemblyCollection.ImportStockSubassembly("$prefix_" + name, "Subassembly." + className, place);
    var part = (Autodesk.Civil.DatabaseServices.Subassembly)Transaction.GetObject(partId, OpenMode.ForWrite);
    if (className == "LinkSlopeToSurface") foreach (var p in part.ParamsDouble) p.Value = 0.5;
    var id = CivilDoc.AssemblyCollection.Add("$prefix_" + name, AssemblyType.Other, place);
    ((Assembly)Transaction.GetObject(id, OpenMode.ForWrite)).AddSubassembly(partId);
    return id;
}
ObjectId Line(string name, IEnumerable<Point3d> points)
{
    var line = new Polyline3d(Poly3dType.SimplePoly, new Point3dCollection(points.ToArray()), false);
    space.AppendEntity(line);
    Transaction.AddNewlyCreatedDBObject(line, true);
    return Autodesk.Civil.DatabaseServices.FeatureLine.Create("$prefix_" + name, line.ObjectId, site);
}
Corridor Along(string name, ObjectId line, ObjectId assembly) => (Corridor)Transaction.GetObject(CivilDoc.CorridorCollection.Add("$prefix_" + name, "Line", line, "Whole", assembly), OpenMode.ForWrite);

var alignment = (Alignment)Transaction.GetObject(baseline.AlignmentId, OpenMode.ForRead);
double OffsetOf(CorridorFeatureLine f)
{
    double station = 0, offset = 0;
    var p = f.FeatureLinePoints[f.FeatureLinePoints.Count / 2].XYZ;
    alignment.StationOffset(p.X, p.Y, ref station, ref offset);
    return Math.Abs(offset);
}
var lines = new List<CorridorFeatureLine>();
foreach (FeatureLineCollection group in baseline.MainBaselineFeatureLines.FeatureLineCollectionMap) foreach (CorridorFeatureLine f in group) lines.Add(f);
var kerb = AssemblyWith("Kerb", "LinkWidthAndSlope", 3650);
var edge = Along("Edge", lines.OrderByDescending(OffsetOf).First().ExportAsGradingFeatureLine(site, true), kerb);
edge.Rebuild();

var slope = Along("Slope", Line("High", Enumerable.Range(0, 10).Select(i => baseline.StationOffsetElevationToXYZ(new Point3d(5 + 10 * i, 1, 1)))), AssemblyWith("Slope", "LinkSlopeToSurface", 3700));
var region = slope.Baselines[0].BaselineRegions[0];
var targets = region.GetTargets();
foreach (SubassemblyTargetInfo info in targets) if (info.TargetType == SubassemblyLogicalNameType.Surface) info.TargetIds = new ObjectIdCollection(new[] { main.CorridorSurfaces[0].SurfaceId });
region.SetTargets(targets);
slope.Rebuild();

var alone = Along("Alone", Line("Own", Enumerable.Range(0, 11).Select(i => new Point3d(900 + 10 * i, 3800 + i % 3, 100))), kerb);
alone.Rebuild();
foreach (var c in new[] { edge, slope, alone }) c.RebuildAutomatic = true;
return new { success = true, hits = slope.Baselines[0].SortedStations().Count(s => slope.Baselines[0].GetAppliedAssemblyAtStation(s).Points.Count > 1) };`],

  // Per corridor of this run: the settings and one number that changes with any built point.
  state: ["query", `var result = new Dictionary<string, object>();
foreach (ObjectId id in CivilDoc.CorridorCollection)
{
    var c = (Corridor)Transaction.GetObject(id, OpenMode.ForRead);
    if (!c.Name.StartsWith("$prefix_")) continue;
    double plan = 0, height = 0;
    foreach (Baseline b in c.Baselines)
        foreach (var station in b.SortedStations())
            foreach (CalculatedPoint p in b.GetAppliedAssemblyAtStation(station).Points) { plan += p.XYZ.X + p.XYZ.Y; height += p.XYZ.Z; }
    result[c.Name.Substring("$prefix_".Length)] = new { automatic = c.RebuildAutomatic, outOfDate = c.IsOutOfDate, built = Math.Round(plan, 3) + "/" + Math.Round(height, 3) };
}
return result;`],

  raise: ["write", `${ID}var profile = (Autodesk.Civil.DatabaseServices.Profile)Transaction.GetObject(Id("$profile"), OpenMode.ForWrite);
profile.PVIs[1].Elevation += $by;
return new { success = true, corridorOutOfDate = ((Corridor)Transaction.GetObject(Id("$corridor"), OpenMode.ForRead)).IsOutOfDate };`],

  // Ends the hold of the call before, so that the next look shows what this call left.
  release: ["write", `if (System.Runtime.GCSettings.LatencyMode == System.Runtime.GCLatencyMode.NoGCRegion) GC.EndNoGCRegion();
if ($fails) throw new InvalidOperationException("fails on purpose");
return new { success = true };`],

  held: ["query", `return new { held = System.Runtime.GCSettings.LatencyMode == System.Runtime.GCLatencyMode.NoGCRegion };`],

  automatic: ["write", `var own = new List<string>();
var others = 0;
foreach (ObjectId id in CivilDoc.CorridorCollection)
{
    var c = (Corridor)Transaction.GetObject(id, OpenMode.ForRead);
    if (c.IsReferenceObject) continue;
    if (!new[] { "$prefix_Edge", "$prefix_Slope", "$prefix_Alone" }.Contains(c.Name)) { if (c.RebuildAutomatic) others++; continue; }
    c = (Corridor)Transaction.GetObject(id, OpenMode.ForWrite);
    c.RebuildAutomatic = $on;
    own.Add(c.Name);
}
if (System.Runtime.GCSettings.LatencyMode == System.Runtime.GCLatencyMode.NoGCRegion) GC.EndNoGCRegion();
return new { success = true, own = own.Count, others };`],

  // The region from 60 on is made first and the one before it afterwards, so the list is not in station order.
  unordered: ["write", `${ID}var main = (Corridor)Transaction.GetObject(Id("$corridor"), OpenMode.ForRead);
var corridor = (Corridor)Transaction.GetObject(CivilDoc.CorridorCollection.Add("$prefix_Order", "Axis", main.Baselines[0].AlignmentId, main.Baselines[0].ProfileId), OpenMode.ForWrite);
var regions = corridor.Baselines[0].BaselineRegions;
regions.Add("Second", Id("$assembly"), 60, 90);
regions.Add("First", Id("$assembly"), 10, 50);
corridor.Rebuild();
return new { success = true, corridor = corridor.Handle.ToString(), order = regions.Cast<BaselineRegion>().Select(r => r.Name).ToList() };`],

  regions: ["query", `${ID}var corridor = (Corridor)Transaction.GetObject(Id("$corridor"), OpenMode.ForRead);
return corridor.Baselines[0].BaselineRegions.Cast<BaselineRegion>().Select(r => new { r.Name, r.StartStation, r.EndStation, built = r.SortedStations().Length }).ToList();`],
};

const options = parseArguments({
  name: NAME, groups: ["automatic", "hold", "order"], bodies: BODIES,
  sample: { prefix: PREFIX, corridor: "1A2", profile: "1A3", assembly: "1A4", by: 0.1, fails: false, on: true },
});

await runCheck({ name: NAME, bodies: BODIES, options, prefix: PREFIX, ground: false }, async (live) => {
  const main = await live.make("main", {}, "own corridor");
  const others = ["Alone", "Edge", "Slope"];
  const upToDate = (now) => others.every((name) => now[name].automatic && !now[name].outOfDate);
  const state = () => live.read("state", {});
  const held = async () => (await live.read("held", {})).held;
  const set = (width) => ({ skill: "set_corridor_transitions", params: { corridorHandle: main.corridor, regionGuid: main.region, setName: `Wide ${width}`, subassembly: main.lane, parameter: "Width",
    transitions: [{ startStation: 20, endStation: 80, startValue: width, endValue: width }] } });

  if (options.groups.includes("automatic")) {
    await live.need("A1 one corridor and three automatic ones", async () => {
      const made = await live.make("followers", { corridor: main.corridor }, "automatic corridors");
      const now = await state();
      return [made.hits > 3 && upToDate(now) && !now.Main.automatic, { made, now }];
    });
    // What the three look like once the call has ended.
    const followed = async (id, args, before) => live.step(id, async () => {
      const reply = await live.commit(args, id);
      const [quiet, after] = [await held(), await state()];
      const moved = Object.keys(after).filter((name) => after[name].built !== before[name].built).sort();
      return [quiet && reply.receipt.garbageCollectionHeld === undefined && upToDate(after)
        && same(moved, ["Edge", "Main", "Slope"]), { quiet, moved, after }];
    });
    const slopeSet = { skill: "set_corridor_transitions", params: { ...set(4.6).params, setName: "Fall", parameter: "Slope", transitions: [{ startStation: 0, endStation: 90, startValue: -0.05, endValue: -0.05 }] } };
    await followed("A2 transitions", slopeSet, await state());
    const level = await state();
    await live.make("raise", { corridor: main.corridor, profile: main.profile, by: 0.1 }, "profile change");
    await followed("A3 rebuild after a profile change", { skill: "rebuild_corridors", params: { corridorHandles: [main.corridor] } }, level);
    await live.step("A4 closer sections", async () => {
      const reply = await live.commit({ skill: "set_corridor_region_frequency", params: { corridorHandle: main.corridor, regionGuids: [main.region], alongTangents: 4, rebuild: true } }, "frequency");
      const after = await state();
      return [reply.data.rebuilt && upToDate(after), { after }];
    });
    await live.step("A5 a profile edited and set back", async () => {
      const before = await state();
      const by = async (raiseBy) => live.commit({ skill: "edit_design_profile_pvis", params: { profileHandle: main.profile, raiseBy } }, "raise the profile");
      await by(0.2);
      await by(-0.2);
      await live.commit({ skill: "rebuild_corridors", params: { corridorHandles: [main.corridor] } }, "rebuild after the profile edits");
      return [same(await state(), before), { before, after: await state() }];
    });
    await live.step("A6 a check, a preview and a refused call change nothing", async () => {
      const before = await state();
      await live.execute({ ...set(5), params: { ...set(5).params, checkOnly: true } }, "check only");
      const preview = await live.execute({ ...set(5), preview: true }, "preview");
      const refused = await live.refused({ ...set(5), params: { ...set(5).params, setName: "Fall" } }, /already/, "a name that is taken");
      return [preview.data.changed && refused.ok && same(await state(), before), { refused: refused.text, notRestored: preview.receipt?.notRestored }];
    });
    await live.step("A7 undone, the others follow back", async () => {
      const before = await state();
      const write = await live.commit(set(5), "wider lane");
      const wide = await state();
      const undo = await live.undo(write.receipt.writeId);
      const after = await state();
      // Known from the earlier checks: a corridor made in this session shows another curve rule than it saves.
      const known = undo.ok || (undo.undo?.notRestored ?? []).length > 0 && undo.undo.notRestored.every((item) => item.setting === "CorridorAlongCurvesOption");
      return [known && wide.Edge.built !== before.Edge.built && same(after, before), { undo: undo.undo ?? undo.message, wide, after }];
    });
  }

  if (options.groups.includes("hold")) {
    const others = async (on) => live.make("automatic", { on }, `automatic rebuild ${on ? "on" : "off"}`);
    if (!options.groups.includes("automatic")) await live.make("followers", { corridor: main.corridor }, "automatic corridors");
    await live.step("H1 held after own code: written, previewed, failed; not after a query", async () => {
      const seen = {};
      await live.write({ code: live.code("release", { fails: false }) }, "own code");
      seen.written = await held();
      await live.execute({ code: live.code("release", { fails: false }), preview: true }, "own code, preview");
      seen.previewed = await held();
      const failed = await live.refused({ code: live.code("release", { fails: true }) }, /fails on purpose/, "own code that fails");
      seen.failed = await held();
      await live.query({ code: live.code("release", { fails: false }) });
      seen.queried = await held();
      return [failed.ok && same(seen, { written: true, previewed: true, failed: true, queried: false }), seen];
    });
    await live.step("H2 held for the subassemblies too, when no corridor rebuilds automatically", async () => {
      const off = await others(false);
      const without = await held();
      await others(true);
      const again = await held();
      return [off.own === 3 && without && again, { ...off, without, again }];
    });
    await live.step("H3 the hold ends by itself once Civil 3D is at rest", async () => {
      await live.write({ code: "return new { settle = true };" }, "a write before the rest");
      const right = await held();
      await pause(60000);
      const rested = await held();
      return [right && !rested, { right, rested }];
    });
  }

  if (options.groups.includes("order")) {
    await live.step("O1 regions that are not listed by station are built anew", async () => {
      await live.write({ code: "return new { settle = true };" }, "save before the check");
      const made = await live.make("unordered", { corridor: main.corridor, assembly: main.assembly }, "regions out of order");
      const before = await live.read("regions", { corridor: made.corridor });
      const reply = await live.commit({ skill: "rebuild_corridors", params: { corridorHandles: [made.corridor], onlyOutOfDate: false, buildAnew: true } }, "build anew");
      const after = await live.read("regions", { corridor: made.corridor });
      return [same(made.order, ["Second", "First"]) && reply.data.corridors[0].regionsReread === 2 && same(after, before), { order: made.order, corridors: reply.data.corridors, after }];
    });
  }
});
