#!/usr/bin/env node
// Live check of the recipes on a road model that somebody designed: many corridors, hundreds of
// baselines, feature lines as baselines, office styles, a real survey. The other checks build their
// own small objects; this one takes the objects as they are and compares each recipe with a second way
// to the same numbers. It runs through this checkout's built server.
//
//   npm run build
//   node scripts/live-checks/real-model-checks.mjs --port <port> --drawing <mcp_smoke*.dwg> [--out <folder>]
//        [--only overview,points,targets,profiles,superelevation,sections,impact,landxml,template,survey,preview,undo]
//        [--ground <surface name>] [--templates <file;file>] [--survey <dwg>] [--corridors <pattern of names>]
//        [--sample <how many of a kind>] [--undo-corridor <name>] [--undo-by command]
//   node scripts/live-checks/real-model-checks.mjs --bodies <folder>   (only writes the C# bodies, for the check in tests/skills)
//
// The drawing must be a LOCAL COPY of the model, renamed to mcp_smoke*.dwg, whose xrefs and data
// references lead to local copies too. Civil 3D puts lock files beside every drawing that a reference
// leads to, so a copy that still points at the originals touches them. Only the groups `preview` and `undo`
// write; they do not save, and `undo` takes back each write.
//
//   V  overview: counts of the lists against the drawing, findings, times
//   P  points: corridor_points_by_code against the corridor's own feature lines
//   T  targets: the whole target audit page by page, then the edge checks on a sample of the slots
//   R  profiles: compare_profile_to_surface against heights read here
//   E  superelevation: the audit of every alignment
//   S  sections: section check, codes and transitions of each corridor
//   I  impact: the corridors that change_impact names for a profile against those that use it
//   L  landxml: every alignment and surface in one file
//   C  template: layers against a second comparison; the drawing against its own file, which must match
//   B  survey: as_built_check against statistics worked out here
//   W  preview: closer sections in one region of each corridor, only previewed; the next rebuild must still
//      give the corridor of before
//   U  undo: targets, spacing and a profile of a real corridor, previewed, written, rebuilt and taken
//      back; the state of ALL corridors must be as before. With --undo-by command Civil 3D's own U takes it
//      back, as Ctrl+Z would: that shows what Civil 3D does where the plugin refuses. Also the time a write
//      takes only because it names a corridor
import fs from "node:fs";
import path from "node:path";
import { ID, near, parseArguments, pause, round3, runCheck, same, STAMP, StopRun } from "./harness.mjs";

const NAME = "real-model-checks";

const BODIES = {
  // What the drawing holds, without a recipe.
  overview: ["query", `var corridors = CivilDoc.CorridorCollection.Cast<ObjectId>().Select(id => (Corridor)Transaction.GetObject(id, OpenMode.ForRead)).ToList();
var axes = CivilDoc.GetAlignmentIds().Cast<ObjectId>().Select(id => (Alignment)Transaction.GetObject(id, OpenMode.ForRead)).ToList();
var profiles = axes.SelectMany(a => a.GetProfileIds().Cast<ObjectId>()).Select(id => (Profile)Transaction.GetObject(id, OpenMode.ForRead)).ToList();
var tins = CivilDoc.GetSurfaceIds().Cast<ObjectId>().Select(id => (Autodesk.Civil.DatabaseServices.Surface)Transaction.GetObject(id, OpenMode.ForRead)).ToList();
string Hex(ObjectId id) => id.IsNull ? null : id.Handle.ToString();
return new
{
    alignments = axes.Count, profiles = profiles.Count,
    designProfiles = profiles.Where(p => p.ProfileType == ProfileType.FG && !p.IsReferenceObject).Select(p => new { handle = Hex(p.ObjectId), alignment = Hex(p.AlignmentId), from = p.StartingStation, to = p.EndingStation, pvis = p.PVIs.Count }).ToList(),
    axes = axes.Select(a => Hex(a.ObjectId)).ToList(),
    surfaces = tins.Select(s => new { handle = Hex(s.ObjectId), name = s.Name, type = s.GetType().Name, points = Points(s), reference = s.IsReferenceObject }).ToList(),
    corridors = corridors.Select(c => new { handle = Hex(c.ObjectId), name = c.Name, outOfDate = c.IsOutOfDate, reference = c.IsReferenceObject, regions = c.Baselines.Sum(b => b.BaselineRegions.Count),
        baselines = c.Baselines.Count, onFeatureLines = c.Baselines.Count(b => b.IsFeatureLineBased()), stations = c.Baselines.Sum(b => b.SortedStations().Length) }).ToList()
};
long Points(Autodesk.Civil.DatabaseServices.Surface s) { try { return s.GetGeneralProperties().NumberOfPoints; } catch (InvalidOperationException) { return 0; } }`],

  // Baselines of a corridor with a few built stations each: evenly spread, never the ends.
  baselines: ["query", `${ID}var corridor = (Corridor)Transaction.GetObject(Id("$corridor"), OpenMode.ForRead);
return corridor.Baselines.Cast<Baseline>().Select(b =>
{
    var all = b.SortedStations().Distinct().ToArray();
    var stations = all.Length < 3 ? new double[0] : Enumerable.Range(1, $each).Select(i => all[(int)((long)i * (all.Length - 1) / ($each + 1))]).Distinct().ToArray();
    return new { guid = b.BaselineGuid.ToString(), name = b.Name, onFeatureLine = b.IsFeatureLineBased(), built = all.Length, stations };
}).ToList();`],

  // The corridor's feature line points at the given stations: [station, offset, height, code]. The offset is
  // worked out from the position: that of the feature line point counts from the corridor's first baseline.
  featurePoints: ["query", `${ID}var corridor = (Corridor)Transaction.GetObject(Id("$corridor"), OpenMode.ForRead);
var baseline = corridor.Baselines.Cast<Baseline>().First(b => b.BaselineGuid.ToString() == "$guid");
var wanted = new double[] { $stations };
var rows = new List<object[]>();
var errors = new List<string>();
var normals = wanted.ToDictionary(s => s, s =>
{
    var origin = baseline.StationOffsetElevationToXYZ(new Point3d(s, 0, 0));
    return (origin, right: baseline.StationOffsetElevationToXYZ(new Point3d(s, 1, 0)) - origin);
});
void Lines(BaselineFeatureLines set)
{
    foreach (FeatureLineCollection collection in set.FeatureLineCollectionMap)
        foreach (CorridorFeatureLine line in collection)
            foreach (FeatureLinePoint p in line.FeatureLinePoints)
                foreach (var s in wanted)
                {
                    if (Math.Abs(s - p.Station) >= 1e-6) continue;
                    var (origin, right) = normals[s];
                    rows.Add(new object[] { p.Station, (p.XYZ.X - origin.X) * right.X + (p.XYZ.Y - origin.Y) * right.Y, p.XYZ.Z, line.CodeName });
                    break;
                }
}
try { Lines(baseline.MainBaselineFeatureLines); } catch (System.Exception ex) when (ex is not OperationCanceledException) { errors.Add(ex.GetType().Name + ": " + ex.Message); }
return new { rows, errors };`],

  // The codes of the point of a subassembly that is farthest from its attachment, at the middle section of a region.
  outerCodes: ["query", `${ID}var corridor = (Corridor)Transaction.GetObject(Id("$corridor"), OpenMode.ForRead);
var found = new List<object>();
foreach (var (guid, name) in new (string, string)[] { $parts })
    foreach (Baseline baseline in corridor.Baselines)
        foreach (BaselineRegion region in baseline.BaselineRegions)
        {
            if (region.RegionGUID.ToString() != guid) continue;
            var stations = region.SortedStations();
            if (stations.Length == 0) continue;
            var codes = new List<string>();
            foreach (AppliedSubassembly part in baseline.GetAppliedAssemblyAtStation(stations[stations.Length / 2]).GetAppliedSubassemblies())
            {
                if (part.SubassemblyId.IsNull || ((Autodesk.Civil.DatabaseServices.Subassembly)Transaction.GetObject(part.SubassemblyId, OpenMode.ForRead)).Name != name) continue;
                var origin = part.OriginStationOffsetElevationToBaseline.Y;
                foreach (var p in part.Points.Cast<CalculatedPoint>().OrderByDescending(p => Math.Abs(p.StationOffsetElevationToBaseline.Y - origin)))
                    foreach (var code in p.CorridorCodes.Cast<string>()) if (!codes.Contains(code)) codes.Add(code);
            }
            found.Add(new { guid, name, codes = codes.Take(4).ToList() });
        }
return found;`],

  // Design height and ground height at raw stations on the axis.
  heights: ["query", `${ID}var profile = (Profile)Transaction.GetObject(Id("$profile"), OpenMode.ForRead);
var axis = (Alignment)Transaction.GetObject(profile.AlignmentId, OpenMode.ForRead);
var ground = (TinSurface)Transaction.GetObject(Id("$surface"), OpenMode.ForRead);
var rows = new List<double?[]>();
foreach (var station in new double[] { $stations })
{
    double x = 0, y = 0;
    axis.PointLocation(station, 0, ref x, ref y);
    double? z = null;
    try { z = ground.FindElevationAtXY(x, y); } catch (System.Exception ex) when (ex is not OperationCanceledException) { }
    rows.Add(new double?[] { station, profile.ElevationAt(station), z });
}
return rows;`],

  // The corridors that use a profile as a baseline profile or as a target.
  profileUsers: ["query", `${ID}var id = Id("$profile");
return CivilDoc.CorridorCollection.Cast<ObjectId>().Select(c => (Corridor)Transaction.GetObject(c, OpenMode.ForRead))
    .Where(c => c.Baselines.Any(b => (!b.IsFeatureLineBased() && b.ProfileId == id) || b.BaselineRegions.Any(r => r.GetTargets().Cast<SubassemblyTargetInfo>().Any(t => t.TargetIds.Contains(id)))))
    .Select(c => c.Handle.ToString()).ToList();`],

  // Layer names and settings of the drawing against a file, without the recipe.
  layers: ["query", `Dictionary<string, string> Read(Database database, Transaction transaction)
{
    var layers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    foreach (ObjectId id in (LayerTable)transaction.GetObject(database.LayerTableId, OpenMode.ForRead))
    {
        var layer = (LayerTableRecord)transaction.GetObject(id, OpenMode.ForRead);
        if (layer.IsDependent) continue;
        layers[layer.Name] = layer.Color.ToString() + "|" + layer.LineWeight + "|" + layer.IsPlottable + "|" + ((LinetypeTableRecord)transaction.GetObject(layer.LinetypeObjectId, OpenMode.ForRead)).Name.ToUpperInvariant();
    }
    return layers;
}
var mine = Read(Database, Transaction);
Dictionary<string, string> theirs;
using (var other = new Database(false, true))
{
    other.ReadDwgFile(@"$file", FileOpenMode.OpenForReadAndAllShare, true, null);
    using (var reading = other.TransactionManager.StartTransaction()) theirs = Read(other, reading);
}
return new { own = mine.Count, extra = mine.Keys.Where(k => !theirs.ContainsKey(k)).OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList(), missing = theirs.Keys.Where(k => !mine.ContainsKey(k)).OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList(),
    different = mine.Where(p => theirs.TryGetValue(p.Key, out var t) && t != p.Value).Select(p => p.Key).OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList() };`],

  // Points and blocks of a survey file against the surface; the statistics of what is within the limit.
  survey: ["query", `${ID}var ground = (TinSurface)Transaction.GetObject(Id("$surface"), OpenMode.ForRead);
var seen = new HashSet<(double, double)>();
var deltas = new List<double>();
var (flat, outside, again) = (0, 0, 0);
void Take(Database other, Transaction reading)
{
    foreach (ObjectId id in (BlockTableRecord)reading.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(other), OpenMode.ForRead))
    {
        var entity = reading.GetObject(id, OpenMode.ForRead);
        Point3d p;
        if (entity is DBPoint point) p = point.Position;
        else if (entity is BlockReference block && !((BlockTableRecord)reading.GetObject(block.BlockTableRecord, OpenMode.ForRead)).IsFromExternalReference) p = block.Position;
        else continue;
        if (p.Z == 0) { flat++; continue; }
        if (!seen.Add((Math.Round(p.X, 4), Math.Round(p.Y, 4)))) { again++; continue; }
        try { deltas.Add(p.Z - ground.FindElevationAtXY(p.X, p.Y)); } catch (System.Exception ex) when (ex is not OperationCanceledException) { outside++; }
    }
}
using (var other = new Database(false, true))
{
    other.ReadDwgFile(@"$file", FileOpenMode.OpenForReadAndAllShare, true, null);
    using (var reading = other.TransactionManager.StartTransaction()) Take(other, reading);
}
var good = deltas.Where(d => Math.Abs(d) <= $limit).ToList();
return new { flat, outside, again, compared = good.Count, outliers = deltas.Count - good.Count, mean = good.Count == 0 ? 0 : good.Average(), low = good.Count == 0 ? 0 : good.Min(), high = good.Count == 0 ? 0 : good.Max(), withinCentimetre = good.Count(d => Math.Abs(d) <= 0.01) };`],

  // Closer sections in the first region, without the recipe: that one refuses a preview and missing subassembly files.
  closer: ["write", `${ID}var corridor = (Corridor)Transaction.GetObject(Id("$corridor"), OpenMode.ForWrite);
var setting = corridor.Baselines[0].BaselineRegions[0].AppliedAssemblySetting;
setting.FrequencyAlongTangents = 1.5;
setting.FrequencyAlongCurves = 1.5;
corridor.Rebuild();
return true;`],

  // Which surfaces a rebuild changes, seen by Civil 3D's notifications and in the open transaction, and whose they are.
  rebuildTrace: ["write", `${ID}var corridor = (Corridor)Transaction.GetObject(Id("$corridor"), OpenMode.ForWrite);
var owners = new Dictionary<ObjectId, string>();
foreach (ObjectId id in CivilDoc.CorridorCollection)
    foreach (CorridorSurface surface in ((Corridor)Transaction.GetObject(id, OpenMode.ForRead)).CorridorSurfaces)
        if (!surface.SurfaceId.IsNull) owners[surface.SurfaceId] = id.Handle + (surface.IsBuild ? "" : " (off)") + " boundaries " + surface.Boundaries.Count + ", feature line codes " + surface.FeatureLineCodes().Length + ", link codes " + surface.LinkCodes().Length;
var raised = new Dictionary<ObjectId, int>();
var kinds = new SortedDictionary<string, int>();
ObjectEventHandler note = (sender, change) =>
{
    var id = change.DBObject.ObjectId;
    kinds[id.ObjectClass.Name] = kinds.TryGetValue(id.ObjectClass.Name, out var n) ? n + 1 : 1;
    if (change.DBObject is Autodesk.Civil.DatabaseServices.Surface) raised[id] = raised.TryGetValue(id, out var m) ? m + 1 : 1;
};
Database.ObjectModified += note;
try { corridor.Rebuild(); } finally { Database.ObjectModified -= note; }
var open = Transaction.GetAllObjects().Cast<DBObject>().Select(o => { GC.SuppressFinalize(o); return o; }).Where(o => o is Autodesk.Civil.DatabaseServices.Surface && o.IsWriteEnabled).Select(o => new { o.Handle, o.IsModified }).Select(o => o.Handle + (o.IsModified ? " modified" : "")).ToList();
return new { raised = raised.Select(p => new { surface = ((Autodesk.Civil.DatabaseServices.Surface)Transaction.GetObject(p.Key, OpenMode.ForRead)).Name, times = p.Value, corridor = owners.TryGetValue(p.Key, out var owner) ? owner : null }).ToList(),
    open, kinds, own = owners.Where(p => p.Value.StartsWith("$corridor", StringComparison.OrdinalIgnoreCase)).Select(p => p.Key.Handle + ": " + p.Value).ToList() };`],
  userUndo: ["query", 'Document.SendStringToExecute("_.U ", true, false, false); return true;'],
  nothing: ["write", "return 1;"],
  nothingNamed: ["write", "return CivilDoc.CorridorCollection.Count;"],

  // Everything a corridor write could change, for every corridor: settings, targets and built points as hashes.
  state: ["query", `var culture = System.Globalization.CultureInfo.InvariantCulture;
string Hash(System.Text.StringBuilder text) => System.Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text.ToString()))).Substring(0, 12);
var corridors = new List<object>();
foreach (ObjectId id in CivilDoc.CorridorCollection)
{
    var corridor = (Corridor)Transaction.GetObject(id, OpenMode.ForRead);
    var (settings, targets, built) = (new System.Text.StringBuilder(), new System.Text.StringBuilder(), new System.Text.StringBuilder());
    var points = 0;
    foreach (Baseline baseline in corridor.Baselines)
    {
        foreach (BaselineRegion region in baseline.BaselineRegions)
        {
            var s = region.AppliedAssemblySetting;
            settings.Append(string.Format(culture, "{0} {1:F6} {2:F6} {3} {4} {5} {6} {7} {8} {9} {10};", region.Name, region.StartStation, region.EndStation, s.FrequencyAlongTangents, s.FrequencyAlongCurves, s.FrequencyAlongSpirals, s.FrequencyAlongProfileCurves, s.MODAlongCurves, s.CorridorAlongCurvesOption, s.MODAlongTargetCurves, region.AssemblyId.Handle));
            foreach (SubassemblyTargetInfo info in region.GetTargets()) targets.Append(string.Join("+", info.TargetIds.Cast<ObjectId>().Select(t => t.Handle.ToString()))).Append(';');
        }
        foreach (var station in baseline.SortedStations().Distinct())
        {
            AppliedAssembly applied;
            try { applied = baseline.GetAppliedAssemblyAtStation(station); } catch (ArgumentException) { continue; }
            foreach (CalculatedPoint p in applied.Points)
            {
                points++;
                built.Append(string.Format(culture, "{0:F4} {1:F4} {2:F4};", p.XYZ.X, p.XYZ.Y, p.XYZ.Z));
            }
        }
    }
    corridors.Add(new { name = corridor.Name, outOfDate = corridor.IsOutOfDate, settings = Hash(settings), targets = Hash(targets), points, built = Hash(built) });
}
var levels = new System.Text.StringBuilder();
foreach (ObjectId axisId in CivilDoc.GetAlignmentIds())
    foreach (ObjectId profileId in ((Alignment)Transaction.GetObject(axisId, OpenMode.ForRead)).GetProfileIds())
        foreach (ProfilePVI pvi in ((Profile)Transaction.GetObject(profileId, OpenMode.ForRead)).PVIs) levels.Append(string.Format(culture, "{0:F4} {1:F4};", pvi.RawStation, pvi.Elevation));
var surfaces = new System.Text.StringBuilder();
foreach (ObjectId surfaceId in CivilDoc.GetSurfaceIds())
{
    var surface = (Autodesk.Civil.DatabaseServices.Surface)Transaction.GetObject(surfaceId, OpenMode.ForRead);
    try { var g = surface.GetGeneralProperties(); surfaces.Append(string.Format(culture, "{0} {1} {2:F4} {3:F4} {4:F5};", surface.Name, g.NumberOfPoints, g.MinimumElevation, g.MaximumElevation, g.MeanElevation)); }
    catch (InvalidOperationException) { surfaces.Append(surface.Name).Append(" empty;"); }
}
var space = (BlockTableRecord)Transaction.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(Database), OpenMode.ForRead);
return new { corridors, profiles = Hash(levels), surfaces = Hash(surfaces), objects = space.Cast<ObjectId>().Count() };`],
};

const GROUPS = ["overview", "points", "targets", "profiles", "superelevation", "sections", "impact", "landxml", "template", "survey", "preview", "undo"];
const options = parseArguments({ name: NAME, groups: GROUPS, own: { ground: "", templates: "", survey: "", corridors: ".", sample: "12", "undo-corridor": "", "undo-by": "plugin" }, bodies: BODIES, sample: {
  prefix: "X", corridor: "1F", each: "4", guid: "g", stations: "1.0, 2.0", parts: '("a", "b")', profile: "1F", surface: "1F", file: "C:\\x.dwg", limit: "0.5" } });
const SAMPLE = Number(options.sample);

/** Up to `count` items, evenly spread over the list. */
const spread = (list, count) => (list.length <= count ? list : Array.from({ length: count }, (_, i) => list[Math.floor((i * list.length) / count)]));
const tally = (list) => list.reduce((counts, key) => ({ ...counts, [key]: (counts[key] ?? 0) + 1 }), {});
const add = (total, counts) => { for (const [key, n] of Object.entries(counts ?? {})) total[key] = (total[key] ?? 0) + n; };

await runCheck({ name: NAME, bodies: BODIES, options, prefix: `MCP_Real_${STAMP}`, ground: false }, async (live) => {
  const { step, note, print, code } = live;
  const wants = (group) => options.groups.includes(group);
  const times = {};
  const faults = [];
  /** One recipe; its time is kept, and an error or a refusal is collected instead of ending the step. */
  const run = async (skill, params) => {
    const started = Date.now();
    const reply = await live.call("civil3d_query", { skill, params, timeoutSeconds: 600 });
    const spent = Date.now() - started;
    const entry = (times[skill] ??= { calls: 0, ms: 0, slowest: 0 });
    entry.calls++;
    entry.ms += spent;
    entry.slowest = Math.max(entry.slowest, spent);
    const data = reply.isError ? null : live.payload(reply);
    if (!data || data.success === false) {
      faults.push({ skill, params, error: reply.error?.message ?? data?.error });
      return null;
    }
    return data;
  };
  /** The faults since the last call, for the detail of a step. */
  const newFaults = () => faults.splice(0);
  const read = (body, values) => live.read(body, values, { timeoutSeconds: 600 });
  const timed = async (work) => {
    const started = Date.now();
    const value = await work();
    return [value, Date.now() - started];
  };

  const model = await read("overview");
  const corridors = model.corridors.filter((item) => new RegExp(options.corridors, "i").test(item.name));
  const ground = model.surfaces.find((item) => item.name === options.ground && item.type === "TinSurface" && item.points > 0);
  const tins = model.surfaces.filter((item) => item.type === "TinSurface" && item.points > 0);

  if (wants("overview")) await step("V1 the lists hold what the drawing holds", async () => {
    const lists = { alignments: (await run("list_alignments", {}))?.count, surfaces: (await run("list_surfaces", {}))?.count, profiles: (await run("list_profiles", { limit: 1 }))?.total };
    const summary = await run("corridor_summary", { limit: 100, baselineLimit: 1 });
    const inventory = await run("corridor_region_inventory", { limit: 1000, stationListLimit: 0 });
    const regions = model.corridors.reduce((sum, item) => sum + item.regions, 0);
    const wrong = faults.length;
    return [wrong === 0 && lists.alignments === model.alignments && lists.surfaces === model.surfaces.length && lists.profiles === model.profiles && summary.total === model.corridors.length && inventory.regionTotal === regions,
      { lists, model: { alignments: model.alignments, profiles: model.profiles, surfaces: model.surfaces, corridors: model.corridors }, regionFindings: tally((inventory?.findings ?? []).map((f) => f.finding)), findingCount: inventory?.findingCount, findings: inventory?.findings?.slice(0, 6), readErrors: [summary?.readErrors, inventory?.readErrors], faults: newFaults() }];
  });

  if (wants("points")) for (const road of corridors) await step(`P1 points of ${road.name}`, async () => {
    const baselines = spread((await read("baselines", { corridor: road.handle, each: 4 })).filter((b) => b.stations.length > 0), SAMPLE);
    const seen = { baselines: baselines.length, onFeatureLines: baselines.filter((b) => b.onFeatureLine).length, points: 0, lines: 0, missing: [], missingCount: 0, notOnLine: 0, issues: 0, offsetParts: 0, noLines: 0 };
    for (const baseline of baselines) {
      const data = await run("corridor_points_by_code", { corridorHandle: road.handle, baselineGuid: baseline.guid, stations: baseline.stations, exactCodes: true, view: "table", maxItems: 20000 });
      if (!data) continue;
      seen.issues += data.issues.length;
      seen.offsetParts += data.offsetAssemblyParts?.length ?? 0;
      const lines = await read("featurePoints", { corridor: road.handle, guid: baseline.guid, stations: baseline.stations.map((s) => (Number.isInteger(s) ? `${s}.0` : String(s))).join(", ") });
      if (lines.errors.length) seen.lineErrors = [...(seen.lineErrors ?? []), ...lines.errors].slice(0, 4);
      if (lines.rows.length === 0) seen.noLines++;
      const points = data.rows.flatMap((row) => row[5].map((p) => ({ station: Number(row[0]), codes: p[0], offset: p[1], z: p[2] })));
      seen.points += points.length;
      seen.lines += lines.rows.length;
      for (const [station, offset, z, label] of lines.rows) {
        if (points.some((p) => near(p.station, station, 1e-5) && p.codes.includes(label) && near(p.offset, offset, 0.0015) && near(p.z, z, 0.0015))) continue;
        seen.missingCount++;
        if (seen.missing.length < 6) seen.missing.push({ baseline: baseline.name, station, offset: round3(offset), z: round3(z), label, there: points.filter((p) => near(p.station, station, 1e-5) && p.codes.includes(label)).map((p) => [p.offset, p.z]).slice(0, 6) });
      }
    }
    return [faults.length === 0 && seen.missingCount === 0, { ...seen, faults: newFaults() }];
  });

  /** All slots of a corridor with a target, and the warnings of the audit. */
  const slotsOf = async (road) => {
    const slots = [];
    let data;
    let offset = 0;
    do {
      data = await run("corridor_target_audit", { corridorHandle: road.handle, targetOffset: offset, targetLimit: 40, targetObjectLimit: 5 });
      if (!data) break;
      slots.push(...data.targetMappings);
      offset = data.nextTargetOffset;
    } while (offset);
    return { slots, data };
  };
  if (wants("targets")) for (const road of corridors) await step(`T1 targets of ${road.name}`, async () => {
    const { slots, data } = await slotsOf(road);
    const used = slots.filter((slot) => slot.targetIdCount > 0);
    const seen = { slots: slots.length, used: used.length, status: data?.status, warnings: data?.warningCounts, errors: [data?.targetObjectOpenErrorCount, data?.targetEnumerationErrorCount], types: tally(used.map((slot) => slot.targetType)), objects: tally(used.flatMap((slot) => slot.targets.map((t) => t.objectType ?? t.type ?? t.className))) };
    const complete = data && slots.length === data.targetMappingTotal;
    const checks = { Offset: { statuses: {}, counts: {}, edges: {}, odd: [] }, Elevation: { statuses: {}, counts: {}, odd: [] } };
    for (const type of ["Offset", "Elevation"]) {
      const chosen = spread(used.filter((slot) => slot.targetType === type), SAMPLE);
      if (chosen.length === 0) continue;
      const outer = await read("outerCodes", { corridor: road.handle, parts: chosen.map((slot) => `("${slot.regionGuid}", @"${slot.subassemblyName.replaceAll('"', '""')}")`).join(", ") });
      for (const slot of chosen) {
        const codes = outer.find((item) => item.guid === slot.regionGuid && item.name === slot.subassemblyName)?.codes ?? [];
        const params = { corridorHandle: road.handle, regionGuid: slot.regionGuid, regionSlot: slot.regionSlot, expectedLogicalName: slot.parameterLogicalName, exactCodes: true, limit: 2 };
        const result = await run(type === "Offset" ? "corridor_offset_check" : "corridor_elevation_check", { ...params, ...(codes.length ? { edgeCode: codes[0] } : type === "Offset" ? {} : { edgeCode: "?" }) });
        const into = checks[type];
        add(into.statuses, { [result?.status ?? "refused"]: 1 });
        add(into.counts, result?.counts);
        if (type === "Offset") add(into.edges, result?.edgeCounts);
        if (result && result.status !== "agrees" && into.odd.length < 4) into.odd.push({ region: slot.regionName, part: slot.subassemblyName, name: slot.parameterDisplayName, code: codes[0], targets: slot.targets.map((t) => t.objectType ?? t.type), status: result.status, counts: result.counts, edges: result.edgeCounts, worst: result.worstDifference, rows: result.rows?.slice(0, 1) });
      }
    }
    // A part that is on several places of the assembly, or a baseline on a feature line, is refused in words.
    const refused = newFaults();
    const expected = refused.filter((item) => /subassembl|alignment-based|alignment based|feature line/i.test(item.error ?? ""));
    return [complete && refused.length === expected.length, { ...seen, checks, refused: tally(refused.map((item) => `${item.skill}: ${item.error}`.slice(0, 220))) }];
  });

  if (wants("profiles")) await step("R1 design profiles against the ground", async () => {
    if (!ground) return [false, { error: `no surface "${options.ground}" with points; give one with --ground`, surfaces: tins.map((s) => s.name) }];
    const chosen = spread(model.designProfiles.filter((p) => p.pvis > 1 && p.to - p.from > 5), SAMPLE);
    const seen = { profiles: chosen.length, stations: 0, withoutGround: 0, statuses: {}, worst: 0, bad: [] };
    for (const profile of chosen) {
      const data = await run("compare_profile_to_surface", { profileHandle: profile.handle, surfaceHandle: ground.handle, view: "rows", step: 10, limit: 200 });
      if (!data) continue;
      add(seen.statuses, { [data.status]: 1 });
      const raw = await read("heights", { profile: profile.handle, surface: ground.handle, stations: data.rows.map((row) => (/[.eE]/.test(row.stationKey) ? row.stationKey : `${row.stationKey}.0`)).join(", ") });
      data.rows.forEach((row, i) => {
        const [station, design, z] = raw[i];
        seen.stations++;
        if (z === null) seen.withoutGround++;
        const good = near(row.design, design, 0.0011) && (z === null ? row.ground === null : near(row.ground, z, 0.0011) && near(row.difference, design - z, 0.0011));
        if (!good && seen.bad.length < 6) seen.bad.push({ profile: profile.handle, station, row, design, z });
      });
    }
    return [faults.length === 0 && seen.stations > 0 && seen.bad.length === 0, { ...seen, faults: newFaults() }];
  });

  if (wants("superelevation")) await step("E1 superelevation of every alignment", async () => {
    const [found, ms] = await timed(async () => {
      const list = [];
      for (const handle of model.axes) list.push(await run("superelevation_audit", { alignmentHandle: handle, limit: 5 }));
      return list;
    });
    return [faults.length === 0, { alignments: model.axes.length, ms, statuses: tally(found.map((data) => data?.status ?? "refused")), some: found.filter((data) => data && data.status !== "noSuperelevation").slice(0, 3), faults: newFaults() }];
  });

  if (wants("sections")) for (const road of corridors) await step(`S1 sections of ${road.name}`, async () => {
    const started = Date.now();
    const seen = { stations: road.stations, checked: 0, findings: {}, errors: 0, linkCodes: undefined };
    let offset = 0;
    do {
      const data = await run("corridor_section_check", { corridorHandle: road.handle, exactCodes: true, maxStations: 2000, stationOffset: offset, limit: 1 });
      if (!data) break;
      seen.checked += data.stationsChecked;
      seen.errors += data.stationReadErrors + data.baselineReadErrors;
      seen.without = (seen.without ?? 0) + data.stationsWithoutAssembly;
      add(seen.findings, data.findingCounts);
      seen.linkCodes ??= data.linkCodesSeen;
      offset = data.nextStationOffset;
    } while (offset);
    const codes = await run("corridor_code_inventory", { corridorHandle: road.handle, limit: 200 });
    const context = await run("road_context", { corridorHandle: road.handle, regionLimit: 5, detailLimit: 5 });
    const transitions = {};
    for (const baseline of spread(await read("baselines", { corridor: road.handle, each: 1 }), SAMPLE)) {
      const data = await run("corridor_transition_audit", { corridorHandle: road.handle, baselineGuid: baseline.guid });
      if (data) add(transitions, Object.fromEntries(Object.entries(data).filter(([, value]) => typeof value === "number")));
    }
    return [faults.length === 0 && seen.errors === 0, { ...seen, ms: Date.now() - started, codes: { total: codes?.total, coverage: codes?.coverage, issues: codes?.issues }, context: { status: context?.status, coverage: context?.coverage, assignments: context?.assignments, problems: context?.problems?.slice(0, 3) },
      transitions, faults: newFaults() }];
  });

  if (wants("impact")) await step("I1 the corridors behind a profile", async () => {
    const seen = { profiles: 0, statuses: {}, wrong: [], some: [] };
    for (const profile of spread(model.designProfiles, SAMPLE)) {
      const data = await run("change_impact", { sourceHandles: [profile.handle] });
      if (!data) continue;
      const users = await read("profileUsers", { profile: profile.handle });
      seen.profiles++;
      add(seen.statuses, { [data.status]: 1 });
      // The recipe follows the chain further, so it may name more corridors than the direct users.
      if (users.some((handle) => !data.affectedCorridors.includes(handle))) seen.wrong.push({ profile: profile.handle, users, named: data.affectedCorridors });
      if (seen.some.length < 3 && users.length) seen.some.push({ users: users.length, named: data.affectedCorridorCount, reached: data.reachedCount, order: data.orderedLocalCount, problems: data.problems?.slice(0, 2) });
    }
    return [faults.length === 0 && seen.wrong.length === 0, { ...seen, faults: newFaults() }];
  });

  if (wants("landxml")) await step("L1 every alignment and surface in one file", async () => {
    const file = path.join(options.out, "model.xml");
    const data = await run("export_landxml", { outputPath: file, alignmentHandles: model.axes, profiles: "all", surfaceHandles: tins.map((s) => s.handle), maxFaces: 3000000, epsg: 0 });
    const parts = data?.alignments ?? [];
    const worst = [...parts].sort((a, b) => b.largestDifference - a.largestDifference)[0];
    const levels = parts.flatMap((a) => (a.profiles ?? []).map((p) => ({ axis: a.name, ...p }))).sort((a, b) => b.largestDifference - a.largestDifference);
    // The reply names only the first ones of so many; the file must hold them all.
    const text = data ? fs.readFileSync(file, "utf8") : "";
    const written = Object.fromEntries(["Alignment", "ProfAlign", "ProfSurf", "Surface"].map((name) => [name, (text.match(new RegExp(`<${name}[ >]`, "g")) ?? []).length]));
    return [faults.length === 0 && written.Alignment === model.alignments && written.Surface === tins.length && worst.largestDifference < 0.001 && !(levels[0]?.largestDifference >= 0.001),
      { file, bytes: data?.bytes, written, listed: parts.length, profiles: levels.length, surfaces: data?.surfaces, worst, worstProfiles: levels.slice(0, 3), steps: levels.filter((p) => p.verticalSteps).length, warnings: data?.warnings?.slice?.(0, 8), warningCount: data?.warnings?.length, faults: newFaults() }];
  });

  if (wants("template")) {
    await step("C1 the drawing against a copy of its own file", async () => {
      const copy = path.join(options.out, "own-file.dwg");
      fs.copyFileSync(options.drawing, copy);
      const data = await run("compare_with_template", { templatePath: copy, countObjects: false, limit: 20 });
      return [data?.status === "matches" || (data?.status === "partial" && data.findingTotal === 0), { status: data?.status, totals: data?.totals, unreadable: data?.unreadable, notCompared: data?.notCompared, summary: data?.summary, rows: data?.rows, faults: newFaults() }];
    });
    for (const templatePath of options.templates.split(";").filter(Boolean)) await step(`C2 against ${path.basename(templatePath)}`, async () => {
      const whole = await run("compare_with_template", { templatePath, limit: 1 });
      const rows = [];
      let data;
      do {
        data = await run("compare_with_template", { templatePath, parts: ["layers"], countObjects: false, limit: 100, rowOffset: rows.length });
        rows.push(...(data?.rows ?? []));
      } while (data?.nextRowOffset);
      const raw = await read("layers", { file: templatePath });
      const names = (kind) => rows.filter((row) => row.kind === kind).map((row) => row.name.toLowerCase()).sort();
      const low = (list) => list.map((name) => name.toLowerCase()).sort();
      const different = new Set(names("different"));
      const good = same(names("extra"), low(raw.extra)) && same(names("missing"), low(raw.missing)) && raw.different.every((name) => different.has(name.toLowerCase()));
      return [faults.length === 0 && good, { status: whole?.status, totals: whole?.totals, unreadable: whole?.unreadable, notCompared: whole?.notCompared, summary: whole?.summary, layers: { recipe: tally(rows.map((row) => row.kind)), raw: [raw.extra.length, raw.missing.length, raw.different.length] }, faults: newFaults() }];
    });
  }

  if (wants("survey")) await step("B1 the survey against the ground surface", async () => {
    if (!ground || !options.survey) return [false, { error: "give --ground and --survey" }];
    const limit = 0.5;
    const data = await run("as_built_check", { designSurfaceHandle: ground.handle, surveyDrawingPath: options.survey, outlierLimit: limit, lowerTolerance: -0.01, upperTolerance: 0.01, groupBy: "layer", limit: 8 });
    const raw = await read("survey", { surface: ground.handle, file: options.survey, limit });
    const good = data && data.counts.compared === raw.compared && data.counts.outliers === raw.outliers && data.counts.withoutHeight === raw.flat && data.counts.outsideDesignSurface === raw.outside && data.counts.withinTolerance === raw.withinCentimetre;
    return [faults.length === 0 && good, { counts: data?.counts, height: data?.height, status: data?.status, groups: data?.groups?.slice(0, 12), survey: data && { ...data.survey, drawing: undefined }, warnings: data?.warnings, rows: data?.rows?.slice(0, 5), raw, faults: newFaults() }];
  });

  /** What differs between two states, by corridor and kind. */
  const change = (before, after) => [...before.corridors.flatMap((item, i) => Object.keys(item).filter((key) => item[key] !== after.corridors[i]?.[key]).map((key) => `${item.name}: ${key} ${item[key]} -> ${after.corridors[i]?.[key]}`)),
    ...["profiles", "surfaces", "objects"].filter((key) => before[key] !== after[key]).map((key) => `${key} ${before[key]} -> ${after[key]}`)];
  const closer = (road) => ({ code: live.code("closer", { corridor: road.handle }) });
  if (wants("preview")) for (const road of corridors.filter((item) => !item.reference)) await step(`W1 a preview in ${road.name}`, async () => {
    const rebuild = () => live.commit({ skill: "rebuild_corridors", params: { corridorHandles: [road.handle], onlyOutOfDate: false, allowMissingSubassemblyFiles: true }, saveDrawing: false, timeoutSeconds: 1200 }, "rebuild");
    await rebuild();
    const before = await read("state");
    const reply = await live.execute({ ...closer(road), preview: true, timeoutSeconds: 1200 }, "preview of closer sections");
    const after = await read("state");
    await rebuild();
    const next = await read("state");
    const result = live.payload(reply);
    return [result.success !== false && same(before, after) && same(before, next), { preview: { ...reply.receipt, changes: undefined }, afterPreview: change(before, after), afterRebuild: change(before, next) }];
  });

  if (wants("undo")) {
    const road = corridors.find((item) => item.name === options["undo-corridor"]) ?? [...corridors].filter((item) => !item.reference && item.regions > 1).sort((a, b) => a.stations - b.stations)[0];
    if (!road) throw new StopRun("no corridor to write in; give one with --undo-corridor");
    const write = async (args, description, extra = {}) => live.commit({ saveDrawing: false, timeoutSeconds: 1200, ...args, ...extra }, description);
    const quiet = (state) => JSON.stringify(state);

    await note("U0 a write that names a corridor", async () => {
      const result = {};
      for (const body of ["nothing", "nothingNamed", "nothing", "nothingNamed"]) {
        const [reply, ms] = await timed(() => write({ code: code(body) }, body));
        (result[body] ??= []).push({ ms, script: reply.receipt?.durationMs });
      }
      return result;
    });
    let [start, readMs] = await timed(() => read("state"));
    print("U1 the state before", "info", { road, readMs, start });

    const { slots } = await slotsOf(road);
    const slot = slots.find((item) => item.targetIdCount > 0 && item.targetType !== "Surface") ?? slots.find((item) => item.targetIdCount > 0);
    const clear = slot && { skill: "set_corridor_region_targets", params: { corridorHandle: road.handle, logicalName: slot.parameterLogicalName, targetType: slot.targetType, subassemblyName: slot.subassemblyName, assemblyGroupName: slot.assemblyGroupName, regionGuids: [slot.regionGuid], mode: "clear" } };
    await note("U1b which surfaces a rebuild changes", async () => live.payload(await live.execute({ code: code("rebuildTrace", { corridor: road.handle }), preview: true, timeoutSeconds: 1200 }, "rebuild, only looked at")));
    if (clear) await step("U2 a preview of an emptied target", async () => {
      const [reply, ms] = await timed(() => live.execute({ ...clear, preview: true, timeoutSeconds: 1200 }, "preview of an emptied target"));
      const after = await read("state");
      return [!reply.isError && reply.data?.success !== false && quiet(start) === quiet(after), { slot: [slot.regionName, slot.subassemblyName, slot.parameterDisplayName], ms, receipt: reply.receipt && { ...reply.receipt, changes: undefined }, error: reply.error, changed: change(start, after) }];
    });
    /** Undoes the write and reads the state again. Civil 3D's own U may need a second step when one of them held nothing. */
    const takeBack = async (writeId, between) => {
      if (options["undo-by"] !== "command") return { undo: await live.undo(writeId), after: await read("state") };
      let after = between;
      let steps = 0;
      while (steps < 4 && quiet(after) === quiet(between)) {
        await read("userUndo");
        await pause(5000);
        after = await read("state");
        steps++;
      }
      return { undo: { ok: true, by: "Civil 3D's U", steps }, after };
    };
    const undone = (id, args, description, expected) => step(id, async () => {
      const before = await read("state");
      const [written, writeMs] = await timed(() => write(args, description));
      const between = await read("state");
      const { undo, after } = await takeBack(written.receipt.writeId, between);
      const changed = change(before, between);
      return [undo.ok && (expected ? changed.some((line) => expected.test(line)) : changed.length === 0) && quiet(before) === quiet(after), { objects: written.receipt?.changes?.modified, writeMs, script: written.receipt?.durationMs, undo, warnings: written.receipt?.warnings, changed: changed.slice(0, 12), left: change(before, after) }];
    });
    if (clear) await undone("U3 the target emptied, with its rebuild", { skill: clear.skill, params: { ...clear.params, rebuild: true } }, "empty a target", new RegExp("targets|built"));
    await undone("U4 closer sections in one region, with its rebuild", closer(road), "closer sections", /settings/);
    const profile = [];
    for (const item of model.designProfiles) if (item.pvis > 1 && profile.length === 0 && (await read("profileUsers", { profile: item.handle })).includes(road.handle)) profile.push(item);
    if (profile.length) await undone("U5 a raised profile", { skill: "edit_design_profile_pvis", params: { profileHandle: profile[0].handle, expectedAlignmentHandle: profile[0].alignment, raiseBy: 0.05 } }, "raise a profile", /profiles/);
    // An undone value that only looks like the old one shows when the corridor is built again.
    await undone("U6 a rebuild after all that changes nothing", { skill: "rebuild_corridors", params: { corridorHandles: [road.handle], onlyOutOfDate: false, allowMissingSubassemblyFiles: true } }, "rebuild", null);
    print("U7 state at the end", "info", { left: change(start, await read("state")) });
    newFaults();
  }
  print("times", "info", times);
});
