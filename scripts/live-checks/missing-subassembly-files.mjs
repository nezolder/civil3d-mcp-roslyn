#!/usr/bin/env node
// Live check of corridors whose subassembly files Civil 3D cannot find, through this checkout's built
// server, in a throwaway drawing that the live smoke test made (it needs its ground surface).
//
//   npm run build
//   node scripts/live-checks/missing-subassembly-files.mjs --port <port> --drawing <mcp_smoke*.dwg> --pkt <file.pkt> [--out <folder>] [--only session,opened]
//   node scripts/live-checks/missing-subassembly-files.mjs --bodies <folder>   (only writes the C# bodies, for the check in tests/skills)
//
// --pkt is any Subassembly Composer package that builds points without a target. It is only read: the
// check works with a copy in a folder of its own, and it is that copy which it moves away and back, as a
// network drive or a VPN comes and goes. It makes its own objects, all named MCP_Part_<time>.
//
// The corridor has three regions on one baseline: two whose assembly has stock lanes and the package,
// one between them with stock lanes only. A further corridor has the package on an offset assembly. Each
// state counts, for each region and subassembly, what was built.
//
//   A  session: the file goes while the drawing is open. What Civil 3D says of it, what a rebuild
//      without and with a change builds, whether the recipes refuse, and whether undo and the file bring
//      everything back
//   B  opened: a copy of the drawing is opened while the file is away, the usual case; then the file
//      comes back, and a corridor that was saved without it is built anew
import fs from "node:fs";
import path from "node:path";
import { ID, parseArguments, runCheck, same, STAMP, STYLES } from "./harness.mjs";

const NAME = "missing-subassembly-files";
const PREFIX = `MCP_Part_${STAMP}`;

const BODIES = {
  styles: STYLES,

  // Two assemblies, with and without the package, and a corridor of three regions on them.
  road: ["write", `${ID}Autodesk.Civil.DatabaseServices.Subassembly Lane(Assembly assembly, string name, Point3d place)
{
    var id = CivilDoc.SubassemblyCollection.ImportStockSubassembly(name, "Subassembly.LaneSuperelevationAOR", place);
    var lane = (Autodesk.Civil.DatabaseServices.Subassembly)Transaction.GetObject(id, OpenMode.ForWrite);
    lane.Side = SubassemblySideType.Right;
    assembly.AddSubassembly(id);
    return lane;
}
Assembly Made(string name, double y) => (Assembly)Transaction.GetObject(CivilDoc.AssemblyCollection.Add(name, AssemblyType.UndividedCrownedRoad, new Point3d(900, y, 0)), OpenMode.ForWrite);
var full = Made("$prefix_$name", $y);
Lane(full, "$prefix_$name_Lane", full.Location);
var partId = CivilDoc.SubassemblyCollection.ImportSACSubassembly("$prefix_$name_Part", @"$file", full.Location);
full.AddSubassembly(partId);
var stock = Made("$prefix_$name_Stock", $y + 20);
Lane(stock, "$prefix_$name_StockLane", stock.Location);
var corridor = (Corridor)Transaction.GetObject(CivilDoc.CorridorCollection.Add("$prefix_$name", "Axis", Id("$alignment"), Id("$profile"), "First", full.ObjectId), OpenMode.ForWrite);
var regions = corridor.Baselines[0].BaselineRegions;
var end = regions[0].EndStation;
regions[0].EndStation = 100;
regions.Add("Stock", stock.ObjectId, 100, 200);
regions.Add("Last", full.ObjectId, 200, end);
corridor.Rebuild();
corridor.RebuildAutomatic = $automatic;
var part = (Autodesk.Civil.DatabaseServices.Subassembly)Transaction.GetObject(partId, OpenMode.ForRead);
return new { success = true, corridor = corridor.Handle.ToString(), region = regions[0].RegionGUID.ToString(), status = part.Status.ToString(), file = part.GeometryGenerator.ProjectOrAssemblyName, part.IsFromSubassemblyComposer };`],

  // One assembly with a stock lane; the package is only on its offset assembly, 15 units to the right.
  side: ["write", `${ID}var assembly = (Assembly)Transaction.GetObject(CivilDoc.AssemblyCollection.Add("$prefix_Side", AssemblyType.UndividedCrownedRoad, new Point3d(900, $y, 0)), OpenMode.ForWrite);
var laneId = CivilDoc.SubassemblyCollection.ImportStockSubassembly("$prefix_Side_Lane", "Subassembly.LaneSuperelevationAOR", assembly.Location);
((Autodesk.Civil.DatabaseServices.Subassembly)Transaction.GetObject(laneId, OpenMode.ForWrite)).Side = SubassemblySideType.Right;
assembly.AddSubassembly(laneId);
assembly.OffsetAssemblies.Add("$prefix_Path", new Vector2d(15, 0));
var partId = CivilDoc.SubassemblyCollection.ImportSACSubassembly("$prefix_Side_Part", @"$file", assembly.Location + new Vector3d(15, 0, 0));
assembly.OffsetAssemblies[0].AddSubassembly(partId);
var corridor = (Corridor)Transaction.GetObject(CivilDoc.CorridorCollection.Add("$prefix_Side", "Axis", Id("$alignment"), Id("$profile"), "Whole", assembly.ObjectId), OpenMode.ForWrite);
corridor.Rebuild();
return new { success = true, corridor = corridor.Handle.ToString(), region = corridor.Baselines[0].BaselineRegions[0].RegionGUID.ToString(),
    mainParts = assembly.Groups.Cast<AssemblyGroup>().Sum(g => g.GetSubassemblyIds().Count), offsetParts = assembly.OffsetAssemblies[0].Groups.Cast<AssemblyGroup>().Sum(g => g.GetSubassemblyIds().Count) };`],

  // For each region and subassembly: how often it was applied, how often it gave nothing, its points, links and shapes.
  state: ["query", `${ID}var culture = System.Globalization.CultureInfo.InvariantCulture;
var corridor = (Corridor)Transaction.GetObject(Id("$corridor"), OpenMode.ForRead);
var baseline = corridor.Baselines[0];
var text = new System.Text.StringBuilder();
var rows = new List<object>();
var slots = new List<string>();
foreach (BaselineRegion region in baseline.BaselineRegions)
{
    var parts = new SortedDictionary<string, int[]>(StringComparer.Ordinal);
    foreach (var station in region.SortedStations().Distinct())
        foreach (AppliedSubassembly applied in baseline.GetAppliedAssemblyAtStation(station).GetAppliedSubassemblies())
        {
            var name = ((Autodesk.Civil.DatabaseServices.Subassembly)Transaction.GetObject(applied.SubassemblyId, OpenMode.ForRead)).Name;
            var key = name.Substring(name.LastIndexOf('_') + 1);
            if (!parts.TryGetValue(key, out var n)) parts[key] = n = new int[5];
            n[0]++;
            if (applied.Points.Count == 0) n[1]++;
            n[2] += applied.Points.Count;
            n[3] += applied.Links.Count;
            n[4] += applied.Shapes.Count;
            foreach (CalculatedPoint p in applied.Points) text.Append(string.Format(culture, "{0:F5} {1:F5} {2:F5};", p.XYZ.X, p.XYZ.Y, p.XYZ.Z));
        }
    rows.Add(new { region = region.Name, sections = region.SortedStations().Length, spacing = region.AppliedAssemblySetting.FrequencyAlongTangents, parts = parts.ToDictionary(p => p.Key, p => string.Join("/", p.Value)) });
    slots.Add(region.Name + ": " + string.Join(", ", region.GetTargets().Cast<SubassemblyTargetInfo>().Select(t => t.SubassemblyName.Substring(t.SubassemblyName.LastIndexOf('_') + 1) + "." + t.LogicalName)));
}
var status = new SortedDictionary<string, string>();
var files = new SortedDictionary<string, bool>();
foreach (ObjectId id in CivilDoc.SubassemblyCollection)
{
    var part = (Autodesk.Civil.DatabaseServices.Subassembly)Transaction.GetObject(id, OpenMode.ForRead);
    if (!part.IsFromSubassemblyComposer || !part.Name.StartsWith("$prefix_", StringComparison.Ordinal)) continue;
    status[part.Name] = part.Status.ToString();
    files[part.GeometryGenerator.ProjectOrAssemblyName] = System.IO.File.Exists(part.GeometryGenerator.ProjectOrAssemblyName);
}
var hash = System.Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(text.ToString()))).Substring(0, 16);
return new { built = new { hash, rows }, corridor.IsOutOfDate, slots, status, files };`],

  rebuild: ["write", `${ID}((Corridor)Transaction.GetObject(Id("$corridor"), OpenMode.ForWrite)).Rebuild();
return true;`],

  // Closer sections in the first region only, without a recipe.
  closer: ["write", `${ID}var corridor = (Corridor)Transaction.GetObject(Id("$corridor"), OpenMode.ForWrite);
corridor.Baselines[0].BaselineRegions[0].AppliedAssemblySetting.FrequencyAlongTangents = $spacing;
corridor.Rebuild();
return true;`],

  raise: ["write", `${ID}var profile = (Profile)Transaction.GetObject(Id("$profile"), OpenMode.ForWrite);
foreach (ProfilePVI pvi in profile.PVIs) pvi.Elevation += 0.1;
return true;`],
};

const GROUPS = ["session", "opened"];
const options = parseArguments({ name: NAME, groups: GROUPS, own: { pkt: "" }, bodies: BODIES, sample: {
  prefix: "X", surface: "X", alignment: "1F", profile: "1F", corridor: "1F", name: "Main", y: "2650.0", spacing: "5.0", automatic: "false", file: "C:\\parts\\Part.pkt" } });
if (!options.pkt || !fs.existsSync(options.pkt)) throw new Error("--pkt must be an existing Subassembly Composer package.");

const folder = path.join(options.out, "package");
fs.mkdirSync(folder, { recursive: true });
const file = path.join(folder, "Part.pkt");
fs.copyFileSync(options.pkt, file);
const away = () => fs.renameSync(file, `${file}.away`);
const back = () => fs.renameSync(`${file}.away`, file);

await runCheck({ name: NAME, bodies: BODIES, options, prefix: PREFIX }, async (live) => {
  const { step, need, note, write, make, styles } = live;
  const wants = (group) => options.groups.includes(group);

  /** The package's subassembly by region, "applied/without points/points/links/shapes"; at a shared boundary the neighbour has one too. */
  const partOf = (state) => state.built.rows.filter((row) => row.parts.Part).map((row) => row.parts.Part);
  const lost = (state) => partOf(state).some((text) => Number(text.split("/")[1]) > 0);
  const brief = (state) => ({ rows: state.built.rows, hash: state.built.hash, isOutOfDate: state.isOutOfDate, status: Object.values(state.status), files: Object.values(state.files) });
  const known = (state) => Object.values(state.status).includes("FileNotFound");

  /** The recipes that would change or build the corridor. One that does not refuse is taken back at once. */
  const refusals = async (road, extra) => {
    const calls = {
      rebuild_corridors: { corridorHandles: [road.corridor], onlyOutOfDate: false },
      set_corridor_region_frequency: { corridorHandle: road.corridor, regionGuids: [road.region], alongTangents: 4, rebuild: true },
      set_corridor_region_targets: { corridorHandle: road.corridor, regionGuids: [road.region], logicalName: "Width", targetHandles: [road.alignment], rebuild: true },
    };
    const answers = {};
    for (const [skill, params] of Object.entries(calls)) {
      const reply = await live.refused({ skill, params, ...extra }, /cannot find the files/, `refusal of ${skill}`);
      answers[skill] = [reply.ok, reply.text?.slice(0, 120)];
      if (reply.committed) answers[skill].push(await live.undo(reply.writeId, extra.expectedDrawing ? { expectedDrawing: extra.expectedDrawing } : {}));
    }
    return answers;
  };

  const axis = {};
  await need("P1 an axis and its profile", async () => {
    axis.alignment = (await write({ skill: "create_alignment_from_pis", params: { alignmentName: `${PREFIX}_Axis`, alignmentStyleName: styles.alignmentStyle,
      alignmentLabelSetName: styles.alignmentLabelSet, pis: [[1030, 2250, 0, 0, 0], [1330, 2250, 0, 0, 0]] } }, "alignment")).handle;
    axis.profile = (await write({ skill: "create_design_profile_from_pvis", params: { alignmentHandle: axis.alignment, profileName: `${PREFIX}_Design`,
      profileStyleName: styles.profileStyle, profileLabelSetName: styles.profileLabelSet, pviData: [[0, 100, 0], [300, 103, 0]] } }, "profile")).handle;
    return [Boolean(axis.alignment && axis.profile), axis];
  });

  /** What corridor_summary says of the saved file, which is read without opening it. */
  const fromFile = async (drawingFile) => live.payload(await live.call("civil3d_query", { drawingFile, skill: "corridor_summary", params: { corridorName: `${PREFIX}_Main` } })).corridors[0].missingSubassemblyFiles;

  const roads = {};
  const fresh = {};
  await need("P2 two corridors that use the package, one of them rebuilt automatically", async () => {
    for (const [name, y, automatic] of [["Main", "2650.0", false], ["Auto", "2700.0", true]]) {
      roads[name] = { ...(await make("road", { ...axis, name, y, automatic, file }, `corridor ${name}`)), alignment: axis.alignment };
      fresh[name] = await live.read("state", { corridor: roads[name].corridor });
    }
    const good = Object.values(fresh).every((state) => !lost(state) && partOf(state).length >= 2 && !known(state));
    roads.Side = { ...(await make("side", { ...axis, y: "2750.0", file }, "corridor with an offset assembly")), alignment: axis.alignment };
    fresh.Side = await live.read("state", { corridor: roads.Side.corridor });
    return [good && roads.Side.offsetParts === 1, { roads, main: brief(fresh.Main), slots: fresh.Main.slots, side: brief(fresh.Side) }];
  });
  const state = (name) => live.read("state", { corridor: roads[name].corridor });
  const main = { corridor: roads.Main.corridor };

  await step("P3 no missing file is reported while it is there, also from the saved file", async () => {
    const lists = [(await live.recipe("corridor_summary", { corridorName: `${PREFIX}_Main` })).corridors[0].missingSubassemblyFiles, await fromFile(options.drawing)];
    return [lists.every((list) => list?.length === 0), lists];
  });

  if (wants("session")) {
    away();
    try {
      await note("A1 the file goes while the drawing is open", async () => {
        const now = await state("Main");
        return { ...brief(now), sameSlots: same(now.slots, fresh.Main.slots), summary: (await live.recipe("corridor_summary", { corridorName: `${PREFIX}_Main` })).corridors[0].missingSubassemblyFiles };
      });
      await note("A2 a rebuild without a change", async () => {
        const written = await live.commit({ code: live.code("rebuild", main), saveDrawing: false }, "rebuild without a change");
        const now = await state("Main");
        return { ...brief(now), asBefore: now.built.hash === fresh.Main.built.hash, undo: await live.undo(written.receipt.writeId) };
      });
      await step("A3 closer sections in the first region: nothing is lost, or the recipes refuse before", async () => {
        const at = await state("Main");
        const written = await live.commit({ code: live.code("closer", { ...main, spacing: "5.0" }), saveDrawing: false }, "closer sections");
        const now = await state("Main");
        const undo = await live.undo(written.receipt.writeId);
        const after = await state("Main");
        return [!lost(now) || known(at), { lost: lost(now), knownBefore: known(at), now: brief(now), undo, after: brief(after), asBefore: after.built.hash === at.built.hash }];
      });
      await note("A4 a profile edit with the corridor that is rebuilt automatically", async () => {
        const written = await live.commit({ code: live.code("raise", axis), saveDrawing: false }, "raise the profile");
        const now = await state("Auto");
        const undo = await live.undo(written.receipt.writeId);
        return { lost: lost(now), now: brief(now), undo, after: brief(await state("Auto")) };
      });
      await step("A5 the recipes lose nothing either", async () => {
        const answers = await refusals(roads.Main, { saveDrawing: false });
        const now = await state("Main");
        return [now.built.hash === fresh.Main.built.hash, { answers, now: brief(now) }];
      });
    } finally {
      back();
    }
    await step("A6 the file is back: a rebuild gives the corridor of before", async () => {
      const first = await state("Main");
      await make("closer", { ...main, spacing: "5.0" }, "closer sections with the file");
      const closer = await state("Main");
      await make("closer", { ...main, spacing: String(fresh.Main.built.rows[0].spacing) }, "sections as before");
      const now = await state("Main");
      return [!lost(closer) && now.built.hash === fresh.Main.built.hash, { first: brief(first), closer: brief(closer), now: brief(now) }];
    });
  }

  if (wants("opened")) {
    const copyOf = (name) => path.join(path.dirname(options.drawing), `mcp_smoke_${PREFIX}${name}.dwg`);
    const [copy, second] = [copyOf(""), copyOf("_emptied")];
    const original = await live.query({ code: "return new { databaseFilename = Database.Filename, fingerprintGuid = Database.FingerprintGuid };" });
    const there = { expectedDrawing: { ...original, databaseFilename: copy } };
    const open = async (filePath, from) => {
      const reply = await live.execute({ skill: "switch_drawing", params: { filePath, openReadOnly: false }, ...from }, "switch the drawing");
      live.payload(reply);
      return reply.receipt?.drawingSwitch;
    };
    const look = (name, extra = {}) => live.read("state", { corridor: roads[name].corridor }, { ...there, ...extra });
    let opened = false;
    const clean = await live.dbmod();
    if (clean !== 0) await write({ code: "return true;" }, "save before the copy");
    fs.copyFileSync(options.drawing, copy);
    away();
    try {
      await need("B1 the copy is opened while the file is away", async () => {
        const moved = await open(copy, {});
        opened = moved?.done === true;
        const now = await look("Main");
        return [opened && known(now), { moved, now: brief(now), sameSlots: same(now.slots, fresh.Main.slots), slots: now.slots, builtAsBefore: now.built.hash === fresh.Main.built.hash }];
      });
      await step("B2 the reads name the file", async () => {
        const summary = (await live.recipe("corridor_summary", { corridorName: `${PREFIX}_Main` }, there)).corridors[0].missingSubassemblyFiles;
        const inventory = (await live.recipe("assembly_inventory", { includeParameters: false }, there)).missingSubassemblyFiles;
        const check = await live.recipe("corridor_section_check", { corridorHandle: roads.Main.corridor }, there);
        const plan = await live.execute({ skill: "set_corridor_region_frequency", params: { corridorHandle: roads.Main.corridor, regionGuids: [roads.Main.region], alongTangents: 4, checkOnly: true }, ...there }, "check only");
        const audit = await live.recipe("corridor_target_audit", { corridorHandle: roads.Main.corridor }, there);
        const regions = (await live.recipe("corridor_region_inventory", { corridorHandle: roads.Main.corridor }, there)).corridors[0].missingSubassemblyFiles;
        const context = (await live.recipe("road_context", { corridorHandle: roads.Main.corridor }, there)).corridor.missingSubassemblyFiles;
        const skipped = live.payload(await live.execute({ skill: "rebuild_corridors", params: { corridorHandles: [roads.Main.corridor] }, saveDrawing: false, ...there }, "rebuild what is out of date"));
        return [[summary, inventory, regions, context, live.payload(plan).missingSubassemblyFiles, skipped.missingSubassemblyFiles].every((list) => list?.length === 1)
          && check.subassembliesWithoutGeometryCount === 0 && audit.status === "missingSubassemblyFiles" && skipped.rebuiltCount === 0,
          { summary, inventory, without: check.subassembliesWithoutGeometry, audit: [audit.status, audit.targetMappingTotal], skipped: skipped.missingSubassemblyFiles }];
      });
      await note("B2b the saved file, read without opening it", async () => ({ missing: await fromFile(copy) }));
      await step("B3 the recipes refuse and change nothing", async () => {
        const before = await look("Main");
        const answers = await refusals(roads.Main, there);
        const after = await look("Main");
        return [Object.values(answers).every(([ok]) => ok) && same(before, after), answers];
      });
      await step("B3b the package only on an offset assembly: named and refused as well", async () => {
        const before = await look("Side");
        const summary = (await live.recipe("corridor_summary", { corridorName: `${PREFIX}_Side` }, there)).corridors[0].missingSubassemblyFiles;
        const inventory = (await live.recipe("assembly_inventory", { includeParameters: false, assemblyName: `${PREFIX}_Side` }, there)).missingSubassemblyFiles;
        const answers = await refusals(roads.Side, there);
        const after = await look("Side");
        return [summary?.length === 1 && inventory[0]?.subassemblies === 1 && Object.values(answers).every(([ok]) => ok) && same(before, after), { summary, inventory, answers }];
      });
      await note("B3c what a build after a change leaves of it, without a recipe", async () => {
        const written = await live.commit({ code: live.code("closer", { corridor: roads.Side.corridor, spacing: "5.0" }), saveDrawing: false, ...there }, "closer sections, offset assembly");
        const now = await look("Side");
        return { lost: lost(now), now: brief(now), undo: await live.undo(written.receipt.writeId, there), backAsBefore: (await look("Side")).built.hash === fresh.Side.built.hash };
      });
      await note("B4 a rebuild without a change", async () => {
        const written = await live.commit({ code: live.code("rebuild", main), saveDrawing: false, ...there }, "rebuild without a change");
        const now = await look("Main");
        return { ...brief(now), asBefore: now.built.hash === fresh.Main.built.hash, undo: await live.undo(written.receipt.writeId, there) };
      });
      await step("B5 closer sections with allowMissingSubassemblyFiles: the parts are empty, and the check finds them", async () => {
        const reply = await live.commit({ skill: "set_corridor_region_frequency", saveDrawing: false, ...there,
          params: { corridorHandle: roads.Main.corridor, regionGuids: [roads.Main.region], alongTangents: 5, rebuild: true, allowMissingSubassemblyFiles: true } }, "closer sections all the same");
        const now = await look("Main");
        const check = await live.recipe("corridor_section_check", { corridorHandle: roads.Main.corridor }, there);
        const undo = await live.undo(reply.receipt.writeId, there);
        const after = await look("Main");
        return [lost(now) && now.isOutOfDate === false && check.subassembliesWithoutGeometry[0]?.fileFound === false && check.subassembliesWithoutGeometry[0]?.timesEmpty > 0,
          { now: brief(now), check: check.subassembliesWithoutGeometry, undo, after: brief(after), undoneAsBefore: after.built.hash === fresh.Main.built.hash }];
      });
      await step("B6 a profile edit with the corridor that is rebuilt automatically: the recipe refuses, own code empties it", async () => {
        const refused = await live.refused({ skill: "edit_design_profile_pvis", params: { profileHandle: axis.profile, raiseBy: 0.1 }, saveDrawing: false, ...there }, /cannot find the files/, "raise the profile by the recipe");
        const written = await live.commit({ code: live.code("raise", axis), saveDrawing: false, ...there }, "raise the profile");
        const now = await look("Auto");
        const undo = await live.undo(written.receipt.writeId, there);
        const after = await look("Auto");
        return [refused.ok && lost(now) && after.built.hash === fresh.Auto.built.hash, { refused, lost: lost(now), now: brief(now), undo, after: brief(after) }];
      });
      await need("B7 a copy of the drawing with the emptied corridor", async () => {
        for (const spacing of ["5.0", String(fresh.Main.built.rows[0].spacing)])
          await live.commit({ code: live.code("closer", { ...main, spacing }), ...there }, `spacing ${spacing} without the file`);
        const now = await look("Main");
        fs.copyFileSync(copy, second);
        return [lost(now), brief(now)];
      });
    } finally {
      back();
    }
    if (opened) {
      await note("B8 the file is back, the drawing still open", async () => {
        const first = await look("Main");
        await live.commit({ code: live.code("closer", { ...main, spacing: "5.0" }), saveDrawing: false, ...there }, "closer sections with the file");
        const closer = await look("Main");
        return { known: known(first), lostAfterChange: lost(closer), first: brief(first), closer: brief(closer) };
      });
      const later = { expectedDrawing: { ...original, databaseFilename: second } };
      await step("B9 the emptied corridor in a drawing opened with the file: built anew", async () => {
        const moved = await open(second, there);
        const first = await look("Main", later);
        const check = await live.recipe("corridor_section_check", { corridorHandle: roads.Main.corridor }, later);
        const build = async (more, description) => {
          await live.commit({ skill: "rebuild_corridors", params: { corridorHandles: [roads.Main.corridor], onlyOutOfDate: false, ...more }, ...later }, description);
          return look("Main", later);
        };
        const plain = await build({}, "plain rebuild");
        const anew = await build({ buildAnew: true }, "build anew");
        const part = check.subassembliesWithoutGeometry[0];
        return [moved?.done === true && !known(first) && lost(first) && part?.fileFound === true && part.timesBuilt === 0 && anew.built.hash === fresh.Main.built.hash && same(anew.slots, fresh.Main.slots),
          { moved, first: brief(first), check: part, plainStillEmpty: lost(plain), anew: brief(anew) }];
      });
      await need("B10 back to the first drawing", async () => {
        const moved = await open(options.drawing, later);
        return [moved?.done === true, moved];
      });
      console.log(`${copy} and ${second} are still open; close them without saving and delete them.`);
    }
  }
});
