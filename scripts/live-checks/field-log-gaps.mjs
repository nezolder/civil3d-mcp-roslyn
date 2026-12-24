#!/usr/bin/env node
// Live check of what the logs of daily work asked for: hatch areas and outlines, boundaries and
// masks of corridor surfaces, corridor transitions, and the line that names a recipe next to a
// script of its kind, through this checkout's built server, in a throwaway drawing that the live
// smoke test made (it needs the smoke test's corridor and ground surface).
//
//   npm run build
//   node scripts/live-checks/field-log-gaps.mjs --port <port> --drawing <mcp_smoke*.dwg> [--out <folder>] [--only hatches,boundaries,transitions,hints]
//   node scripts/live-checks/field-log-gaps.mjs --bodies <folder>   (only writes the C# bodies, for the check in tests/skills)
//
// It makes its own objects, all named MCP_Field_<time>, and saves them in the throwaway drawing.
//
//   H  hatches: areas that are known beforehand (island, arcs, a circle, an ellipse, seen from below, on
//      a layer that is off, drawn twice, in a block, crossing itself), their outlines, a window, the saved file
//   B  boundaries: corridor surfaces with the corridor extents, a polygon with a mask, a polygon with
//      an inside boundary and without any, compared with the areas of the built surfaces
//   T  transitions: on an own corridor. The first set, both sides, every kind of curve, an overlap,
//      replace, remove, refusals, a preview and an undo; each width is measured on the built sections
//   N  hints and repaired reads: a recipe is named next to an own script, once; reading a saved file
//      and the pipe network check on this drawing
import fs from "node:fs";
import { ID, near, parseArguments, round3, runCheck, same, STAMP, STYLES } from "./harness.mjs";

const NAME = "field-log-gaps";
const PREFIX = `MCP_Field_${STAMP}`;

const OWN_HATCH_SCRIPT = `var space = (BlockTableRecord)Transaction.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(Database), OpenMode.ForRead);
double area = 0;
foreach (ObjectId id in space) if (Transaction.GetObject(id, OpenMode.ForRead) is Hatch hatch && hatch.Layer == "$prefix_A") area += hatch.Area;
return new { area };`;

const BODIES = {
  styles: STYLES,

  hatches: ["write", `var layers = (LayerTable)Transaction.GetObject(Database.LayerTableId, OpenMode.ForWrite);
var blocks = (BlockTable)Transaction.GetObject(Database.BlockTableId, OpenMode.ForWrite);
var space = (BlockTableRecord)Transaction.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(Database), OpenMode.ForWrite);
void Layer(string name, bool off) { var layer = new LayerTableRecord { Name = name, IsOff = off }; layers.Add(layer); Transaction.AddNewlyCreatedDBObject(layer, true); }
Layer("$prefix_A", false); Layer("$prefix_B", false); Layer("$prefix_Off", true);
var made = new Dictionary<string, object>();
Hatch Start(BlockTableRecord owner, string layer, string pattern, Vector3d normal)
{
    var hatch = new Hatch { Normal = normal, Layer = "$prefix_" + layer };
    owner.AppendEntity(hatch);
    Transaction.AddNewlyCreatedDBObject(hatch, true);
    hatch.SetHatchPattern(HatchPatternType.PreDefined, pattern);
    hatch.HatchStyle = HatchStyle.Normal;
    return hatch;
}
void Loop(Hatch hatch, HatchLoopTypes type, params (double x, double y, double bulge)[] points)
{
    var (at, bulges) = (new Point2dCollection(), new DoubleCollection());
    foreach (var p in points.Append(points[0])) { at.Add(new Point2d(p.x, p.y)); bulges.Add(p.bulge); }
    hatch.AppendLoop(type | HatchLoopTypes.Polyline, at, bulges);
}
void Keep(string name, Hatch hatch)
{
    string area;
    try { hatch.EvaluateHatch(true); area = hatch.Area.ToString("R", System.Globalization.CultureInfo.InvariantCulture); } catch (System.Exception ex) { area = ex.Message; }
    made[name] = new { handle = hatch.Handle.ToString(), area };
}
(double x, double y, double bulge)[] Box(double x, double y, double w, double h) => new[] { (x, y, 0.0), (x + w, y, 0.0), (x + w, y + h, 0.0), (x, y + h, 0.0) };
var (up, x0, y0) = (Vector3d.ZAxis, $x, $y);
foreach (var name in new[] { "island", "copy" })
{
    var h = Start(space, "A", "SOLID", up);
    Loop(h, HatchLoopTypes.External, Box(x0, y0, 20, 10));
    Loop(h, HatchLoopTypes.Default, Box(x0 + 5, y0 + 2, 4, 5));
    Keep(name, h);
}
// A rectangle of 10 by 6 whose right side is a half circle outwards.
var slot = Start(space, "A", "ANSI31", up);
Loop(slot, HatchLoopTypes.External, (x0 + 40, y0, 0), (x0 + 50, y0, 1), (x0 + 50, y0 + 6, 0), (x0 + 40, y0 + 6, 0));
Keep("slot", slot);
void Curves(string name, string layer, Curve2d curve)
{
    var h = Start(space, layer, "SOLID", up);
    var kinds = new IntegerCollection { curve is CircularArc2d ? 2 : 3 };
    h.AppendLoop(HatchLoopTypes.External, new Curve2dCollection { curve }, kinds);
    Keep(name, h);
}
Curves("circle", "B", new CircularArc2d(new Point2d(x0 + 70, y0 + 5), 5));
Curves("ellipse", "B", new EllipticalArc2d(new Point2d(x0 + 90, y0 + 5), Vector2d.XAxis, Vector2d.YAxis, 6, 3));
// Seen from below: the hatch's own X runs the other way.
var below = Start(space, "B", "SOLID", -up);
Loop(below, HatchLoopTypes.External, (-(x0 + 110), y0, 0), (-(x0 + 118), y0, 0), (-(x0 + 118), y0 + 4, 0.5), (-(x0 + 110), y0 + 4, 0));
Keep("below", below);
var bow = Start(space, "B", "SOLID", up);
Loop(bow, HatchLoopTypes.External, (x0 + 130, y0, 0), (x0 + 140, y0 + 10, 0), (x0 + 140, y0, 0), (x0 + 130, y0 + 6, 0));
Keep("bow", bow);
var off = Start(space, "Off", "SOLID", up);
Loop(off, HatchLoopTypes.External, Box(x0 + 150, y0, 3, 3));
Keep("off", off);
var block = new BlockTableRecord { Name = "$prefix_Sign" };
blocks.Add(block);
Transaction.AddNewlyCreatedDBObject(block, true);
var inside = Start(block, "A", "SOLID", up);
Loop(inside, HatchLoopTypes.External, Box(0, 0, 1, 1));
Keep("inside", inside);
for (var i = 0; i < 2; i++) { var insert = new BlockReference(new Point3d(x0 + 160 + 3 * i, y0, 0), block.ObjectId); space.AppendEntity(insert); Transaction.AddNewlyCreatedDBObject(insert, true); }
return new { success = true, made };`],
  ownHatches: ["query", OWN_HATCH_SCRIPT],

  // An own assembly and corridor on the smoke test's axis and design profile, with surfaces when asked.
  corridor: ["write", `Corridor source = null;
foreach (ObjectId id in CivilDoc.CorridorCollection) if (Transaction.GetObject(id, OpenMode.ForRead) is Corridor c && c.Name == "MCP_Corridor") source = c;
if (source == null) throw new InvalidOperationException("The corridor of the smoke test is not here.");
var place = new Point3d(900, $y, 0);
var assemblyId = CivilDoc.AssemblyCollection.Add("$prefix_$name", AssemblyType.UndividedCrownedRoad, place);
var assembly = (Assembly)Transaction.GetObject(assemblyId, OpenMode.ForWrite);
var laneId = CivilDoc.SubassemblyCollection.ImportStockSubassembly("$prefix_$name_Lane", "Subassembly.BasicLane", place);
((Autodesk.Civil.DatabaseServices.Subassembly)Transaction.GetObject(laneId, OpenMode.ForWrite)).Side = SubassemblySideType.Right;
assembly.AddSubassembly(laneId);
assembly.MirrorSubassembly(laneId);
var corridorId = CivilDoc.CorridorCollection.Add("$prefix_$name", "Axis", source.Baselines[0].AlignmentId, source.Baselines[0].ProfileId, "Whole", assemblyId);
var corridor = (Corridor)Transaction.GetObject(corridorId, OpenMode.ForWrite);
corridor.Rebuild();
var region = corridor.Baselines[0].BaselineRegions[0];
return new { success = true, corridor = corridor.Handle.ToString(), region = region.RegionGUID.ToString(), start = region.StartStation, end = region.EndStation, lane = "$prefix_$name_Lane", codes = corridor.GetLinkCodes() };`],

  surfaces: ["write", `${ID}var corridor = (Corridor)Transaction.GetObject(Id("$corridor"), OpenMode.ForWrite);
var baseline = corridor.Baselines[0];
Point3d At(double station, double offset) => baseline.StationOffsetElevationToXYZ(new Point3d(station, offset, 0));
Point3dCollection Ring(double from, double to, double left, double right) => new Point3dCollection(new[] { At(from, left), At(to, left), At(to, right), At(from, right) });
CorridorSurface Top(string name) { var s = corridor.CorridorSurfaces.Add("$prefix_" + name); s.AddLinkCode(corridor.GetLinkCodes()[0], true); return s; }
Top("Bare");
Top("Extents").Boundaries.AddCorridorExtentsBoundary("Edge");
var cut = Top("Cut");
var outer = cut.Boundaries.Add("Part", Ring(10, 60, -2, 3));
outer.BoundaryType = CorridorSurfaceBoundaryType.OutsideBoundary;
cut.Masks.Add("Hole", Ring(20, 30, -1, 1));
var island = Top("Island");
island.Boundaries.Add("Part", Ring(10, 60, -2, 3)).BoundaryType = CorridorSurfaceBoundaryType.OutsideBoundary;
island.Boundaries.Add("Island", Ring(20, 30, -1, 1)).BoundaryType = CorridorSurfaceBoundaryType.InsideBoundary;
corridor.Rebuild();
return new { success = true, outOfDate = corridor.IsOutOfDate };`],
  surfaceAreas: ["query", `${ID}var corridor = (Corridor)Transaction.GetObject(Id("$corridor"), OpenMode.ForRead);
return corridor.CorridorSurfaces.Cast<CorridorSurface>().Select(s => new { s.Name, area = ((TinSurface)Transaction.GetObject(s.SurfaceId, OpenMode.ForRead)).GetTerrainProperties().SurfaceArea2D }).ToList();`],

  // The sets as Civil 3D holds them and the built width on both sides at each station.
  built: ["query", `${ID}var corridor = (Corridor)Transaction.GetObject(Id("$corridor"), OpenMode.ForRead);
var baseline = corridor.Baselines[0];
var widths = new Dictionary<string, double[]>();
foreach (var station in baseline.SortedStations().Distinct())
{
    var offsets = baseline.GetAppliedAssemblyAtStation(station).Points.Cast<CalculatedPoint>().Select(p => p.StationOffsetElevationToBaseline.Y).ToList();
    widths[station.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)] = new[] { Math.Round(-offsets.Min(), 6), Math.Round(offsets.Max(), 6) };
}
return new { corridor.IsOutOfDate, sets = baseline.getTransitions().Select(s => s.Name + ":" + s.TransitionCount).ToList(), widths };`],
};

const options = parseArguments({
  name: NAME, groups: ["hatches", "boundaries", "transitions", "hints"], bodies: BODIES,
  sample: { prefix: PREFIX, surface: "MCP_Ground", x: 5000, y: 5000, name: "A", corridor: "1A2" },
});

await runCheck({ name: NAME, bodies: BODIES, options, prefix: PREFIX }, async (live) => {
  const rows = (table) => fs.readFileSync(table.file, "utf8").split("\n").filter(Boolean).map((line) => JSON.parse(line));
  const spot = Date.now() % 100000;

  if (options.groups.includes("hatches")) {
    const half = (Math.PI * 9) / 2;
    const segment = (chord, bulge) => {
      const angle = 4 * Math.atan(bulge);
      const radius = (chord * (1 + bulge * bulge)) / (4 * bulge);
      return ((radius * radius) / 2) * (angle - Math.sin(angle));
    };
    const known = { island: 180, copy: 180, slot: 60 + half, circle: 25 * Math.PI, ellipse: 18 * Math.PI, below: 32 - segment(8, 0.5), off: 9 };
    let made;
    await live.need("H1 hatches with known areas", async () => {
      made = (await live.make("hatches", { x: spot, y: 7000 }, "hatches with known areas")).made;
      return [Object.keys(known).every((name) => near(Number(made[name].area), known[name], 0.01)), { made, known }];
    });
    const filter = { layerFilter: `${PREFIX}_*` };
    let all;
    await live.step("H2 areas by layer", async () => {
      all = await live.recipe("hatch_inventory", { ...filter, view: "hatches" });
      const layer = (name) => all.layers.find((item) => item.layer === `${PREFIX}_${name}`);
      const bow = Number(made.bow.area);
      const b = known.circle + known.ellipse + known.below + (Number.isFinite(bow) ? bow : 0);
      return [all.matching === 8 && near(layer("A").area, 360 + known.slot, 0.01) && near(layer("B").area, b, 0.02) && layer("Off").hidden === true && layer("A").hidden === false
        && all.notRead.blocks.some((item) => item.block === `${PREFIX}_Sign` && item.inserts === 2 && item.hatches === 1), { layers: all.layers, notRead: all.notRead, bow: made.bow }];
    });
    await live.step("H3 the hatch drawn twice", async () => [all.copyCount === 1 && near(all.copyArea, 180, 1e-6) && same([...all.copies[0].handles].sort(), [made.island.handle, made.copy.handle].sort()),
      { copies: all.copies, copyArea: all.copyArea }]);
    await live.note("H4 the outline that crosses itself", async () => ({ area: made.bow.area, withoutArea: all.withoutArea }));
    await live.step("H5 outlines in world coordinates", async () => {
      const reply = await live.recipe("hatch_inventory", { ...filter, saveLoops: true });
      const loops = rows(reply.loops);
      const of = (name) => loops.filter((loop) => loop.handle === made[name].handle);
      const x = (name) => of(name)[0].points.map((point) => point[0] - spot);
      const detail = Object.fromEntries(Object.keys(known).map((name) => [name, of(name).map((loop) => [round3(loop.area), loop.exact, round3(loop.gap), loop.points.length])]));
      return [near(of("island")[0].area - of("island")[1].area, 180, 1e-6) && near(of("slot")[0].area, known.slot, 1e-3) && near(of("circle")[0].area, known.circle, 1e-3)
        && of("ellipse")[0].exact === false && near(of("ellipse")[0].area, known.ellipse, 0.5) && near(of("below")[0].area, known.below, 1e-3)
        && near(Math.min(...x("below")), 110, 1e-6) && near(Math.max(...x("below")), 118, 1e-6), { detail, below: of("below")[0].points }];
    });
    await live.step("H6 a window takes whole hatches", async () => {
      const reply = await live.recipe("hatch_inventory", { ...filter, xMin: spot + 45, yMin: 7000, xMax: spot + 72, yMax: 7010, view: "hatches" });
      return [same(reply.hatches.map((item) => item.handle).sort(), [made.slot.handle, made.circle.handle].sort()), reply.hatches];
    });
    await live.step("H7 the same from the saved file", async () => {
      const reply = live.payload(await live.call("civil3d_query", { drawingFile: options.drawing, skill: "hatch_inventory", params: { ...filter, view: "hatches" } }));
      return [same(reply.layers, all.layers) && same(reply.hatches.map((item) => item.handle), all.hatches.map((item) => item.handle)), { layers: reply.layers.length, matching: reply.matching }];
    });
  }

  if (options.groups.includes("boundaries")) {
    let made;
    await live.need("B1 a corridor with four surfaces", async () => {
      made = await live.make("corridor", { name: "Bounds", y: 3000 }, "own corridor");
      return [(await live.make("surfaces", { corridor: made.corridor }, "surfaces with and without boundaries")).success, made];
    });
    const params = { corridorHandle: made.corridor };
    let areas;
    await live.step("B2 boundaries, mask and the surface without any", async () => {
      areas = Object.fromEntries((await live.read("surfaceAreas", { corridor: made.corridor })).map((item) => [item.name.replace(`${PREFIX}_`, ""), item.area]));
      const reply = await live.recipe("corridor_surface_boundaries", params);
      const of = (name) => reply.corridors[0].surfaces.find((item) => item.surface === `${PREFIX}_${name}`);
      const [extents, part, hole] = [of("Extents").boundaries[0], of("Cut").boundaries[0], of("Cut").masks[0]];
      return [reply.surfaces === 4 && reply.boundaries === 4 && reply.masks === 1 && reply.unreadableCount === 0 && same(reply.withoutBoundary.map((item) => item.surface), [`${PREFIX}_Bare`])
        && extents.source === "corridorExtents" && near(extents.largestPart, areas.Extents, areas.Extents * 0.005) && part.source === "polygon" && hole.source === "polygon"
        && near(part.largestPart, 250, 2) && near(hole.largestPart, 20, 0.5), { areas, extents, part, hole }];
    });
    await live.step("B3 in the built surface an inside boundary cuts out, a mask does not", async () =>
      [areas.Bare > areas.Extents && near(areas.Island, 230, 2) && near(areas.Cut, 250, 2), areas]);
    await live.step("B4 parts and their points in a file", async () => {
      const reply = await live.recipe("corridor_surface_boundaries", { ...params, surfaceName: `${PREFIX}_cut`, view: "parts", savePoints: true });
      const parts = rows(reply.points);
      return [reply.partCount === 2 && reply.parts[0].area >= reply.parts[1].area && parts.length === 2 && parts.every((item) => item.points.length >= 4), { parts: reply.parts, saved: parts.map((item) => [item.kind, item.points.length]) }];
    });
    await live.step("B5 every corridor, and the drawing stays clean", async () => {
      const reply = await live.recipe("corridor_surface_boundaries", {});
      return [reply.corridorsRead >= 2 && (await live.dbmod()) === 0, { corridors: reply.corridorsRead, surfaces: reply.surfaces, unreadable: reply.unreadable }];
    });
    await live.note("B6 from the saved file", async () => {
      const reply = live.payload(await live.call("civil3d_query", { drawingFile: options.drawing, skill: "corridor_surface_boundaries", params }));
      return { boundaries: reply.boundaries, masks: reply.masks, unreadable: reply.unreadable, first: reply.corridors?.[0]?.surfaces?.[1]?.boundaries };
    });
  }

  if (options.groups.includes("transitions")) {
    let made;
    await live.need("T1 a corridor without transitions", async () => {
      made = await live.make("corridor", { name: "Trans", y: 3200 }, "own corridor");
      const now = await live.read("built", { corridor: made.corridor });
      return [now.sets.length === 0 && Object.values(now.widths).every(([l, r]) => near(l, 3.6, 1e-4) && near(r, 3.6, 1e-4)), { made, stations: Object.keys(now.widths).length }];
    });
    const base = { corridorHandle: made.corridor, regionGuid: made.region, subassembly: made.lane, parameter: "Width" };
    const row = (startStation, endStation, startValue, endValue) => ({ startStation, endStation, startValue, endValue });
    const set = (params, extra = {}) => ({ skill: "set_corridor_transitions", params: { ...base, ...params }, timeoutSeconds: 120, ...extra });
    const built = () => live.read("built", { corridor: made.corridor });
    const file = () => live.readFile("built", { corridor: made.corridor });
    // The widths on one side between two stations against a formula, elsewhere against the lane's own 3.6.
    const fits = (now, side, from, to, width) => Object.entries(now.widths).every(([station, sides]) => {
      const s = Number(station);
      return near(sides[side], s >= from - 1e-3 && s <= to + 1e-3 ? width(s) : 3.6, 2e-3);
    });
    const [LEFT, RIGHT] = [0, 1];

    await live.step("T2 wrong inputs are refused before anything changes", async () => {
      const wrong = [
        [{ setName: "x", transitions: [row(20, 60, 3.6, 5)] }, /Several subassemblies fit/],
        [{ setName: "x", side: "right", transitions: [row(20, 5000, 3.6, 5)] }, /out of the region/],
        [{ setName: "x", side: "right", parameter: "Lane width", transitions: [row(20, 60, 3.6, 5)] }, /no number parameter/],
        [{ setName: "x", side: "right", transitions: [row(60, 60, 3.6, 5)] }, /must end after/],
        [{ setName: "x", mode: "replace", side: "right", transitions: [row(20, 60, 3.6, 5)] }, /no transition set with this name/],
      ];
      const answers = [];
      for (const [params, pattern] of wrong) answers.push(await live.refused(set(params), pattern, "a wrong transition"));
      return [answers.every((answer) => answer.ok) && (await live.dbmod()) === 0 && (await built()).sets.length === 0, answers.map((answer) => answer.text)];
    });
    const bay = { setName: "Bay", side: "right", transitions: [row(40, 100, 5.1, 5.1), row(20, 40, 3.6, 5.1), row(100, 130, 5.1, 3.6)], comment: "bus bay" };
    const bayWidth = (s) => (s < 40 ? 3.6 + (1.5 * (s - 20)) / 20 : s <= 100 ? 5.1 : 5.1 - (1.5 * (s - 100)) / 30);
    await live.step("T3 a check and a preview leave nothing", async () => {
      const check = await live.execute(set({ ...bay, checkOnly: true }), "check only");
      const preview = await live.execute(set(bay, { preview: true }), "preview");
      const now = await built();
      return [check.data.changed === false && check.data.after.transitionCount === 3 && preview.data.changed === true && preview.receipt.committed !== true
        && now.sets.length === 0 && fits(now, RIGHT, 0, 0, () => 3.6) && (await live.dbmod()) === 0, { check: check.data, notRestored: preview.receipt.notRestored }];
    });
    let first;
    await live.step("T4 the first set, built at once, in the drawing and the file", async () => {
      first = await live.commit(set(bay), "bus bay");
      const [now, saved] = [await built(), await file()];
      return [first.data.changed && first.data.after.side === "Right" && same(now.sets, ["Bay:3"]) && fits(now, RIGHT, 20, 130, bayWidth) && fits(now, LEFT, 0, 0, () => 3.6) && first.data.rebuiltAsWell === true && now.isOutOfDate === false
        && same(saved.sets, now.sets) && same(saved.widths, now.widths), { after: first.data.after, outOfDate: now.isOutOfDate, widths: Object.entries(now.widths).slice(0, 8) }];
    });
    await live.step("T5 the other side in a set of its own", async () => {
      const left = await live.commit(set({ setName: "Left bay", side: "left", transitions: [row(20, 60, 4, 4.5)] }), "left side");
      const now = await built();
      return [left.data.overlapCount === 0 && left.data.rebuiltAsWell === false && now.isOutOfDate === false && same(now.sets, ["Bay:3", "Left bay:1"]) && fits(now, LEFT, 20, 60, (s) => 4 + (0.5 * (s - 20)) / 40) && fits(now, RIGHT, 20, 130, bayWidth), left.data];
    });
    await live.step("T6 an overlap: the later set decides", async () => {
      const over = await live.commit(set({ setName: "Island", side: "right", transitions: [row(50, 80, 6, 6)] }), "overlapping set");
      const now = await built();
      return [over.data.overlapCount === 1 && over.data.overlaps[0].decides === "this set" && fits(now, RIGHT, 20, 130, (s) => (s >= 50 && s <= 80 ? 6 : bayWidth(s))), { overlaps: over.data.overlaps }];
    });
    await live.step("T7 replaced in its place: the later set still decides", async () => {
      const wide = await live.commit(set({ setName: "bay", mode: "replace", side: "right", transitions: [row(20, 130, 5, 5)] }), "replace the first set");
      const now = await built();
      return [wide.data.position === 0 && wide.data.before.transitionCount === 3 && wide.data.overlaps[0].decides === "the other set" && now.sets[0] === "bay:1" && now.sets.length === 3
        && fits(now, RIGHT, 20, 130, (s) => (s >= 50 && s <= 80 ? 6 : 5)) && fits(now, LEFT, 20, 60, (s) => 4 + (0.5 * (s - 20)) / 40), { overlaps: wide.data.overlaps, sets: now.sets }];
    });
    await live.step("T8 the same again builds nothing", async () => {
      const again = await live.execute(set({ setName: "bay", mode: "replace", side: "right", transitions: [row(20, 130, 5, 5)] }), "the same set again");
      return [again.data.changed === false && (await live.dbmod()) === 0, { changed: again.data.changed, committed: again.receipt.committed }];
    });
    await live.step("T9 every kind of curve is taken and kept", async () => {
      const seen = {};
      for (const kind of ["BayTaper", "CubicIn", "CubicOut", "ParabolicIn", "ParabolicOut", "ReverseParabolic"]) {
        const reply = await live.commit(set({ setName: "bay", mode: "replace", side: "right", interpolation: kind, transitions: [row(100, 150, 4, 6)] }), `replace with ${kind}`);
        seen[kind] = { kept: reply.data.after.transitions[0].interpolation, at125: (await built()).widths["125.00"]?.[RIGHT] };
      }
      return [Object.entries(seen).every(([kind, item]) => item.kept === kind && item.at125 >= 4 && item.at125 <= 6), seen];
    });
    await live.step("T10 a set removed, the others stay", async () => {
      const gone = await live.commit(set({ setName: "Island", mode: "remove" }), "remove one set");
      const now = await built();
      return [gone.data.setsAfter === 2 && same(now.sets, ["bay:1", "Left bay:1"]) && fits(now, LEFT, 20, 60, (s) => 4 + (0.5 * (s - 20)) / 40) && near(now.widths["75.00"][RIGHT], 3.6, 1e-3), { sets: now.sets }];
    });
    await live.step("T11 undone: the sets and the built widths of before", async () => {
      const before = await built();
      const write = await live.commit(set({ setName: "Slope", side: "right", parameter: "Slope", transitions: [row(20, 60, -0.02, 0.04)] }), "crossfall");
      const changed = await built();
      const undo = await live.undo(write.receipt.writeId);
      const after = await built();
      return [changed.sets.length === 3 && undo.ok && same(after.sets, before.sets) && same(after.widths, before.widths), { sets: changed.sets, undo: undo.undo, isOutOfDate: after.isOutOfDate }];
    });
    await live.step("T12 the last set cannot be removed, and the recipe says so", async () => {
      await live.write({ code: "return new { settle = true };" }, "save after the undo");
      await live.commit(set({ setName: "Left bay", mode: "remove" }), "remove the second set");
      const last = await live.refused(set({ setName: "bay", mode: "remove" }), /cannot remove the last one/, "remove the last set");
      return [last.ok && same((await built()).sets, ["bay:1"]), last.text];
    });
    await live.step("T13 the audit reads the same", async () => {
      const audit = await live.recipe("corridor_transition_audit", { corridorHandle: made.corridor });
      return [audit.entries?.length === 1 && audit.entries[0].parameter === "Width" && audit.entries[0].side === "Right" && audit.entries[0].startKey === "100", { status: audit.status, entries: audit.entries }];
    });
  }

  if (options.groups.includes("hints")) {
    await live.step("N1 the recipe is named next to an own script, once", async () => {
      const [first, second] = [await live.call("civil3d_query", { code: live.code("ownHatches") }), await live.call("civil3d_query", { code: live.code("ownHatches") })];
      return [first.recipeHint?.recipes?.[0]?.skill === "hatch_inventory" && second.recipeHint === undefined, { data: first.data, hint: first.recipeHint }];
    });
    await live.step("N2 the saved file is read back", async () => {
      const reply = await live.recipe("saved_drawing_readback", { filePath: options.drawing });
      return [reply.success !== false, { keys: Object.keys(reply).slice(0, 12) }];
    });
    await live.step("N3 the pipe network check on a drawing", async () => {
      const reply = await live.recipe("pipe_network_qc", {});
      return [reply.success !== false, { total: reply.total, note: reply.note }];
    });
  }
});
