---
name: set_corridor_region_frequency
category: corridors
description: Set the assembly frequency of chosen corridor regions - spacing along tangents, curves, spirals, profile curves and target curves, the curve rule, and sections at geometry points - leaving every other setting as it was
requires_write: true
aliases: ["mintakeresztszelvény gyakoriság beállítása", "korridorrégió szelvénysűrűsége", "nyomterv szelvénykiosztás sűrítése", "set corridor region frequency", "assembly insertion frequency", "denser corridor sections along curves", "apply assembly at profile high low points"]
workflow_tags: ["modeling"]
tested_civil_version: "2025"
validation_summary: "Live 2025.2.6: spacing, curve rule, mid-ordinate distance, geometry points, spirals, superelevation stations and target curves read back alike from drawing and file, with a rebuild; checkOnly changed nothing; refused with a missing subassembly file."
no_preview: "Civil 3D keeps a new mid-ordinate distance in the open drawing after the preview is taken back. Use checkOnly: true instead."
verify_after: "Rebuild the corridor, then read `corridor_region_inventory`: frequency, builtStationCount and largestStationSpacing."
parameters:
  - name: corridorHandle
    type: string
    required: true
    description: Hex handle of one corridor of this drawing
  - name: regionGuids
    type: array
    required: false
    description: Region GUIDs from corridor_region_inventory. Supply these or regionNamePattern.
  - name: regionNamePattern
    type: string
    required: false
    description: Region name with * as wildcard, compared without case; "*" takes every region (default "")
  - name: baselineName
    type: string
    required: false
    description: Only regions of baselines with this exact name (default "")
  - name: alongTangents
    type: double
    required: false
    description: Spacing along tangents in drawing units; NaN leaves it (default double.NaN)
  - name: alongCurves
    type: double
    required: false
    description: Spacing along horizontal curves; NaN leaves it (default double.NaN)
  - name: alongSpirals
    type: double
    required: false
    description: Spacing along spirals; NaN leaves it (default double.NaN)
  - name: alongProfileCurves
    type: double
    required: false
    description: Spacing along vertical curves; NaN leaves it (default double.NaN)
  - name: alongTargetCurves
    type: double
    required: false
    description: Spacing along curves of offset targets; NaN leaves it (default double.NaN)
  - name: curveRule
    type: string
    required: false
    description: Rule on horizontal curves - increment, curvature or both; empty leaves it (default "")
  - name: midOrdinate
    type: double
    required: false
    description: Largest mid-ordinate distance for the curvature rule; NaN leaves it (default double.NaN)
  - name: targetCurveRule
    type: string
    required: false
    description: Rule on curves of offset targets - none, increment or curvature; empty leaves it (default "")
  - name: targetMidOrdinate
    type: double
    required: false
    description: Largest mid-ordinate distance along target curves; NaN leaves it (default double.NaN)
  - name: atPoints
    type: array
    required: false
    description: Rows of point (horizontalGeometry, superelevation, profileGeometry, profileHighLow, targetGeometry, targetStartEnd) and on (true or false)
  - name: checkOnly
    type: bool
    required: false
    description: Only report what would change; use this instead of preview (default false)
  - name: rebuild
    type: bool
    required: false
    description: Rebuild the corridor in the same call. Leave false for a large corridor and use rebuild_corridors in the next call (default false)
  - name: allowMissingSubassemblyFiles
    type: bool
    required: false
    description: Go on although Civil 3D cannot find the file of a subassembly (default false); such a subassembly loses its points, links and shapes at the next build
---

## Code Template

```csharp
var corridorHandle = "CORRIDOR_HANDLE";
var regionGuids = new string[] { };
var regionNamePattern = "";
var baselineName = "";
var alongTangents = double.NaN;
var alongCurves = double.NaN;
var alongSpirals = double.NaN;
var alongProfileCurves = double.NaN;
var alongTargetCurves = double.NaN;
var curveRule = "";
var midOrdinate = double.NaN;
var targetCurveRule = "";
var targetMidOrdinate = double.NaN;
var atPoints = new (string point, bool on)[] { };
var checkOnly = false;
var rebuild = false;
var allowMissingSubassemblyFiles = false;

var names = StringComparer.OrdinalIgnoreCase;
regionGuids ??= new string[] { };
atPoints ??= new (string point, bool on)[] { };
regionNamePattern = (regionNamePattern ?? "").Trim();
baselineName = (baselineName ?? "").Trim();
if ((regionGuids.Length == 0) == (regionNamePattern.Length == 0))
    return RejectWrite("Select the regions with either regionGuids or regionNamePattern.");
var wantedGuids = new HashSet<Guid>();
foreach (var text in regionGuids)
    if (!Guid.TryParse((text ?? "").Trim(), out var guid) || guid == Guid.Empty || !wantedGuids.Add(guid))
        return RejectWrite("regionGuids must be distinct non-empty GUIDs.", new { regionGuid = text });

// Every setting by name; "wanted" holds only the ones to change.
var settings = new[] { "alongTangents", "alongCurves", "alongSpirals", "alongProfileCurves", "alongTargetCurves", "midOrdinate", "targetMidOrdinate",
    "curveRule", "targetCurveRule", "horizontalGeometry", "superelevation", "profileGeometry", "profileHighLow", "targetGeometry", "targetStartEnd" };
var wanted = new Dictionary<string, object>(names);
foreach (var (name, value) in new[] { ("alongTangents", alongTangents), ("alongCurves", alongCurves), ("alongSpirals", alongSpirals),
    ("alongProfileCurves", alongProfileCurves), ("alongTargetCurves", alongTargetCurves), ("midOrdinate", midOrdinate), ("targetMidOrdinate", targetMidOrdinate) })
{
    if (double.IsNaN(value)) continue;
    if (!double.IsFinite(value) || value <= 0) return RejectWrite($"{name} must be greater than zero.");
    wanted[name] = value;
}
curveRule = (curveRule ?? "").Trim().ToLowerInvariant();
targetCurveRule = (targetCurveRule ?? "").Trim().ToLowerInvariant();
if (curveRule.Length > 0)
{
    if (curveRule != "increment" && curveRule != "curvature" && curveRule != "both") return RejectWrite("curveRule must be increment, curvature or both.");
    wanted["curveRule"] = curveRule == "increment" ? CorridorAlongCurveOption.CurveAtIncrement
        : curveRule == "curvature" ? CorridorAlongCurveOption.CurveByCurvature : CorridorAlongCurveOption.CurveBoth;
}
if (targetCurveRule.Length > 0)
{
    if (targetCurveRule != "none" && targetCurveRule != "increment" && targetCurveRule != "curvature") return RejectWrite("targetCurveRule must be none, increment or curvature.");
    wanted["targetCurveRule"] = targetCurveRule == "none" ? CorridorAlongOffsetTargetCurveOption.TargetCurveNone
        : targetCurveRule == "increment" ? CorridorAlongOffsetTargetCurveOption.TargetCurveAtIncrement : CorridorAlongOffsetTargetCurveOption.TargetCurveByCurvature;
}
foreach (var (point, on) in atPoints)
{
    var name = settings.Skip(9).FirstOrDefault(s => names.Equals(s, (point ?? "").Trim()));
    if (name == null || wanted.ContainsKey(name))
        return RejectWrite("atPoints takes each of horizontalGeometry, superelevation, profileGeometry, profileHighLow, targetGeometry and targetStartEnd once.", new { point });
    wanted[name] = on;
}
if (wanted.Count == 0) return RejectWrite("Give at least one setting to change.");

Dictionary<string, object> Read(BaselineRegion region)
{
    var s = region.AppliedAssemblySetting;
    return new Dictionary<string, object>
    {
        ["alongTangents"] = s.FrequencyAlongTangents, ["alongCurves"] = s.FrequencyAlongCurves, ["alongSpirals"] = s.FrequencyAlongSpirals,
        ["alongProfileCurves"] = s.FrequencyAlongProfileCurves, ["alongTargetCurves"] = s.FrequencyAlongTargetCurves,
        ["midOrdinate"] = s.MODAlongCurves, ["targetMidOrdinate"] = s.MODAlongTargetCurves,
        ["curveRule"] = s.CorridorAlongCurvesOption, ["targetCurveRule"] = s.TargetCurveOption,
        ["horizontalGeometry"] = s.AppliedAtHorizontalGeometryPoints, ["superelevation"] = s.AppliedAtSuperelevationCriticalPoints,
        ["profileGeometry"] = s.AppliedAtProfileGeometryPoints, ["profileHighLow"] = s.AppliedAtProfileHighLowPoints,
        ["targetGeometry"] = s.AppliedAtOffsetTargetGeometryPoints, ["targetStartEnd"] = s.AppliedAdjacentToOffsetTargetStartEnd
    };
}
bool Same(object a, object b) => a is double x && b is double y ? Math.Abs(x - y) <= 1e-9 * Math.Max(1, Math.Abs(y)) : object.Equals(a, b);
List<string> Differences(Dictionary<string, object> a, Dictionary<string, object> b) => settings.Where(k => !Same(a[k], b[k])).ToList();
object Shown(object value) => value is Enum ? value.ToString() : value;

// Host access starts here.
if (!long.TryParse((corridorHandle ?? "").Trim(), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var number)
    || number <= 0 || !Database.TryGetObjectId(new Handle(number), out var corridorId) || corridorId.IsErased
    || !(Transaction.GetObject(corridorId, OpenMode.ForRead) is Corridor corridor))
    return RejectWrite("corridorHandle does not resolve to a corridor in this drawing.");
if (corridor.IsReferenceObject) return RejectWrite("The corridor is a data reference; change it in its source drawing.");
// Civil 3D builds a subassembly without any point when it cannot find its file, and gives no error and no out-of-date mark for it.
List<string> MissingFiles(Corridor c)
{
    var files = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
    if (c.IsReferenceObject) return files.ToList();
    foreach (var assemblyId in c.Baselines.Cast<Baseline>().SelectMany(b => b.BaselineRegions.Cast<BaselineRegion>()).Select(r => r.AssemblyId).Where(id => !id.IsNull).Distinct().ToList())
    {
        var made = (Autodesk.Civil.DatabaseServices.Assembly)Transaction.GetObject(assemblyId, OpenMode.ForRead);
        var groups = made.Groups.Cast<AssemblyGroup>().Concat(made.OffsetAssemblies.Cast<OffsetAssembly>().SelectMany(side => side.Groups.Cast<AssemblyGroup>()));
        foreach (var id in groups.SelectMany(group => group.GetSubassemblyIds().Cast<ObjectId>()))
            if (Transaction.GetObject(id, OpenMode.ForRead) is Autodesk.Civil.DatabaseServices.Subassembly part && part.Status == SubassemblyStatus.FileNotFound)
                files.Add(part.GeometryGenerator?.ProjectOrAssemblyName ?? part.Name);
    }
    return files.ToList();
}
var missingSubassemblyFiles = MissingFiles(corridor);
if (missingSubassemblyFiles.Count > 0 && !checkOnly && !allowMissingSubassemblyFiles)
    return RejectWrite("Civil 3D cannot find the files of subassemblies in this corridor and would build them without any point. Make the files reachable (network drive, VPN, country kit) and open the drawing again.", new { missingSubassemblyFiles });
bool NameFits(string name) => regionNamePattern.Length > 0
    && System.Text.RegularExpressions.Regex.IsMatch(name ?? "",
        "^" + System.Text.RegularExpressions.Regex.Escape(regionNamePattern).Replace("\\*", ".*") + "$",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant
            | System.Text.RegularExpressions.RegexOptions.Singleline);

var plan = new List<(Guid guid, string baseline, string region, double length, int stations, Dictionary<string, object> before, Dictionary<string, object> after)>();
foreach (Baseline baseline in corridor.Baselines)
{
    if (baselineName.Length > 0 && !names.Equals(baseline.Name, baselineName)) continue;
    foreach (BaselineRegion region in baseline.BaselineRegions)
    {
        if (!wantedGuids.Contains(region.RegionGUID) && !NameFits(region.Name)) continue;
        if (region.RegionGUID == Guid.Empty || plan.Any(p => p.guid == region.RegionGUID))
            return RejectWrite("A selected region has no unique GUID.", new { region = region.Name });
        var before = Read(region);
        var after = new Dictionary<string, object>(before);
        foreach (var item in wanted) after[item.Key] = item.Value;
        plan.Add((region.RegionGUID, baseline.Name, region.Name, region.EndStation - region.StartStation, region.SortedStations().Length, before, after));
    }
}
if (plan.Count == 0 || (wantedGuids.Count > 0 && wantedGuids.Count != plan.Count))
    return RejectWrite("Not every requested region was found in this corridor.", new { regionsMatched = plan.Count, regionsRequested = wantedGuids.Count });
// The closest spacing set here must not ask for an endless rebuild.
var spacing = new[] { alongTangents, alongCurves, alongSpirals, alongProfileCurves, alongTargetCurves }.Where(v => !double.IsNaN(v)).DefaultIfEmpty(double.PositiveInfinity).Min();
var mostSections = plan.Sum(p => p.length) / spacing;
if (mostSections > 20000) return RejectWrite("The spacing could make more than 20000 sections in the chosen regions.", new { mostSections = Math.Round(mostSections) });

var changes = plan.Where(p => Differences(p.before, p.after).Count > 0).ToList();
// Civil 3D can show another curve rule than it saves, for a corridor that was made in this session. A rule or distance
// that is given is therefore written also when it already reads so, and any write takes the shown curve settings along.
var curveSettings = new[] { "curveRule", "midOrdinate", "targetCurveRule", "targetMidOrdinate" };
var writes = curveSettings.Any(wanted.ContainsKey) ? plan : changes;
// An earlier call may have left the corridor out of date, so a requested rebuild does not depend on a change in this one.
var build = rebuild && !checkOnly && (writes.Count > 0 || corridor.IsOutOfDate);
if ((writes.Count > 0 && !checkOnly) || build)
{
    var writable = (Corridor)Transaction.GetObject(corridorId, OpenMode.ForWrite);
    BaselineRegion RegionOf(Guid guid)
    {
        foreach (Baseline b in writable.Baselines)
            foreach (BaselineRegion r in b.BaselineRegions) if (r.RegionGUID == guid) return r;
        throw new InvalidOperationException($"Region {guid} is no longer in the corridor.");
    }
    void Write(BaselineRegion region, string name, object value)
    {
        var s = region.AppliedAssemblySetting;
        switch (name)
        {
            case "alongTangents": s.FrequencyAlongTangents = (double)value; break;
            case "alongCurves": s.FrequencyAlongCurves = (double)value; break;
            case "alongSpirals": s.FrequencyAlongSpirals = (double)value; break;
            case "alongProfileCurves": s.FrequencyAlongProfileCurves = (double)value; break;
            case "alongTargetCurves": s.FrequencyAlongTargetCurves = (double)value; break;
            // The same distance again is not saved, so another one goes first.
            case "midOrdinate" when (double)value > 0: s.MODAlongCurves = (double)value * 2; s.MODAlongCurves = (double)value; break;
            case "targetMidOrdinate" when (double)value > 0: s.MODAlongTargetCurves = (double)value * 2; s.MODAlongTargetCurves = (double)value; break;
            case "curveRule": s.CorridorAlongCurvesOption = (CorridorAlongCurveOption)value; break;
            case "targetCurveRule": s.TargetCurveOption = (CorridorAlongOffsetTargetCurveOption)value; break;
            case "horizontalGeometry": s.AppliedAtHorizontalGeometryPoints = (bool)value; break;
            case "superelevation": s.AppliedAtSuperelevationCriticalPoints = (bool)value; break;
            case "profileGeometry": s.AppliedAtProfileGeometryPoints = (bool)value; break;
            case "profileHighLow": s.AppliedAtProfileHighLowPoints = (bool)value; break;
            case "targetGeometry": s.AppliedAtOffsetTargetGeometryPoints = (bool)value; break;
            case "targetStartEnd": s.AppliedAdjacentToOffsetTargetStartEnd = (bool)value; break;
        }
    }
    void CheckSettings(string when)
    {
        foreach (var item in writes)
        {
            var off = Differences(Read(RegionOf(item.guid)), item.after);
            if (off.Count > 0) throw new InvalidOperationException($"Region {item.region} does not keep {string.Join(", ", off)} {when}; nothing was changed.");
        }
    }
    foreach (var item in writes)
    {
        var shown = object.Equals(item.after["targetCurveRule"], CorridorAlongOffsetTargetCurveOption.TargetCurveNone) ? curveSettings.Take(2) : curveSettings;
        foreach (var name in Differences(item.before, item.after).Union(curveSettings.Where(wanted.ContainsKey)).Union(shown))
            Write(RegionOf(item.guid), name, item.after[name]);
    }
    CheckSettings("after the edit");
    if (build)
    {
        writable.Rebuild();
        CheckSettings("after the rebuild");
    }
}

var result = (Corridor)Transaction.GetObject(corridorId, OpenMode.ForRead);
var stationsAfter = new Dictionary<Guid, int>();
foreach (Baseline b in result.Baselines)
    foreach (BaselineRegion r in b.BaselineRegions) if (plan.Any(p => p.guid == r.RegionGUID)) stationsAfter[r.RegionGUID] = r.SortedStations().Length;
// After the call Civil 3D rebuilds the corridors that are set to rebuild automatically. In a large model it crashed or hung
// there in about one write of four, when .NET collected garbage meanwhile, and in none of 64 with the collection held.
// So none is collected until 512 MB more have been used.
bool HoldGarbageCollection()
{
    if (!CivilDoc.CorridorCollection.Cast<ObjectId>().Any(id => Transaction.GetObject(id, OpenMode.ForRead) is Corridor { IsReferenceObject: false, RebuildAutomatic: true })) return false;
    try
    {
        if (System.Runtime.GCSettings.LatencyMode == System.Runtime.GCLatencyMode.NoGCRegion) GC.EndNoGCRegion();
        return GC.TryStartNoGCRegion(512L * 1024 * 1024);
    }
    catch (System.Exception ex) when (ex is InvalidOperationException or ArgumentException) { return false; }
}
var garbageCollectionHeld = !checkOnly && (writes.Count > 0 || build) && HoldGarbageCollection();
return new
{
    success = true, checkOnly, corridor = result.Name, corridorHandle = result.Handle.ToString(),
    regionsMatched = plan.Count, regionsChanged = changes.Count, regionsWritten = checkOnly ? 0 : writes.Count,
    rebuilt = build, corridorOutOfDate = result.IsOutOfDate, garbageCollectionHeld, missingSubassemblyFiles,
    regions = plan.Take(100).Select(p => new
    {
        baseline = p.baseline, region = p.region, regionGuid = p.guid,
        changes = Differences(p.before, p.after).Select(k => new { setting = k, before = Shown(p.before[k]), after = Shown(p.after[k]) }).ToList(),
        builtStationsBefore = p.stations, builtStationsAfter = stationsAfter.TryGetValue(p.guid, out var count) ? count : (int?)null
    }).ToList()
};
```

## Usage Notes

- Read `corridor_region_inventory` first: it gives the region GUIDs, the present `frequency` and the built station count. Only the settings given here change; all others are read back and must stay as they were.
- `builtStationsAfter` changes only with a rebuild. Without `rebuild: true` the corridor is out of date after this call; run `rebuild_corridors` next, with a `timeoutSeconds` that fits the size.
- The curve spacing applies when the rule on curves is `increment` or `both`, the mid-ordinate distance when it is `curvature` or `both`. The recipe sets what is given and does not switch the rule by itself.
- Sections at single stations (driveways, structures) are added with `add_sample_line_stations_to_corridor` or in Civil 3D; this recipe does not touch added stations.
- Check first with `checkOnly: true`, not with `preview`: in a live test the mid-ordinate distance of a preview stayed in the open drawing after it was taken back, and the next save could have written it. A run by name refuses `preview`; do not preview an adapted copy either.
- A corridor made in this session can show another curve rule and mid-ordinate distance than the file holds, and falls back to the file's values when it is opened again or an edit is taken back. After making a corridor, give `curveRule` and `midOrdinate` explicitly: they are written even when they already read so (`regionsWritten`). Give them for every region: in a live test a region outside the call got the new distance in the file and kept its old rule. `corridor_region_inventory` with `drawingFile` shows what was saved.
- Read the full `Database.Filename` and `FingerprintGuid` first and follow the write order of the usage guide (`civil3d_skills` with `action: "guide"`, topic `writing`): send the write once with the matching `expectedDrawing` and `saveDrawing: true`.
- `garbageCollectionHeld` is true when other corridors rebuild automatically after the call; see `rebuild_corridors` for the reason.
- A corridor with a subassembly whose file Civil 3D cannot find (`missingSubassemblyFiles`) is refused: its next build would leave that subassembly without points, see `rebuild_corridors`. `checkOnly` still answers.
- A spacing that could give more than 20000 sections in the chosen regions is refused. Denser sections make every rebuild, surface and section view slower; use the smallest range of regions that needs them.
