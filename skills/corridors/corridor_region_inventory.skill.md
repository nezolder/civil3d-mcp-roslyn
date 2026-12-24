---
name: corridor_region_inventory
category: corridors
description: List the regions of one or all corridors with station range, assembly, applied frequency settings, built and added stations, targets and offset baselines, and report gaps, overlaps, inexact shared boundaries and regions listed out of station order on a baseline
requires_write: false
aliases: ["korridor régiók szerelvény és gyakoriság listája", "corridor regions with assembly frequency and stations", "régiók közötti hézag és átfedés ellenőrzése", "corridor region gap and overlap check", "régiók lefedettsége és üres részek", "régiók sorrendje és pontatlan határa", "region order and inexact boundary check"]
workflow_tags: ["source_state", "audit"]
tested_civil_version: "2025"
validation_summary: "Live 2025: one and two regions, frequency in drawing and file, spacing, an offset baseline; a leftover region and a doubled baseline found; missing subassembly files named. From a file no targets. Gap, order and boundary findings unverified."
parameters:
  - name: corridorHandle
    type: string
    required: false
    description: Hex handle of one corridor; empty lists every corridor (default "")
  - name: baselineNameFilter
    type: string
    required: false
    description: Exact baseline name; empty lists every baseline (default "")
  - name: gapTolerance
    type: double
    required: false
    description: A gap or overlap between neighbouring regions up to this length is not a gap or overlap, in drawing units; a non-zero one is reported as an inexact boundary (default 0.001)
  - name: stationListLimit
    type: int
    required: false
    description: Maximum added stations listed per region, 0 to 200 (default 20)
  - name: limit
    type: int
    required: false
    description: Maximum regions listed over all corridors, 1 to 1000 (default 200)
---

## Code Template

```csharp
var corridorHandle = "";
var baselineNameFilter = "";
var gapTolerance = 0.001;
var stationListLimit = 20;
var limit = 200;

if (!double.IsFinite(gapTolerance) || gapTolerance < 0) return new { success = false, error = "gapTolerance must be finite and not negative." };
if (stationListLimit < 0 || stationListLimit > 200) return new { success = false, error = "stationListLimit must be between 0 and 200." };
if (limit < 1 || limit > 1000) return new { success = false, error = "limit must be between 1 and 1000." };

var corridorIds = new List<ObjectId>();
if (!string.IsNullOrWhiteSpace(corridorHandle))
{
    if (!long.TryParse(corridorHandle.Trim(), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var value) || value <= 0
        || !Database.TryGetObjectId(new Handle(value), out var id) || id.IsErased
        || !(Transaction.GetObject(id, OpenMode.ForRead) is Corridor))
        return new { success = false, error = "corridorHandle does not resolve to a corridor in this drawing." };
    corridorIds.Add(id);
}
else
{
    foreach (ObjectId id in CivilDoc.CorridorCollection) corridorIds.Add(id);
}

var readErrors = 0;
string Hex(ObjectId id) => id.IsNull ? null : id.Handle.ToString();
string Raw(double station) => station.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
var names = new Dictionary<ObjectId, string>();
string NameOf(ObjectId id)
{
    if (id.IsNull) return null;
    if (names.TryGetValue(id, out var known)) return known;
    string name = null;
    try
    {
        var obj = Transaction.GetObject(id, OpenMode.ForRead);
        name = obj switch
        {
            Autodesk.Civil.DatabaseServices.Assembly a => a.Name,
            Alignment a => a.Name,
            Profile p => p.Name,
            Autodesk.Civil.DatabaseServices.Surface s => s.Name,
            FeatureLine f => f.Name,
            _ => obj.GetType().Name
        };
    }
    catch (System.Exception ex) when (ex is not OperationCanceledException) { readErrors++; name = null; }
    names[id] = name;
    return name;
}

var rows = new List<object>();
var regionTotal = 0;
var findings = new List<object>();
var findingCount = 0;
var baselinesMatched = 0;
var baselinesWithUnknownRanges = 0;
var regionsWithUnknownTargets = 0;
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
var corridorsOut = new List<object>();
foreach (var corridorId in corridorIds)
{
    var corridor = Transaction.GetObject(corridorId, OpenMode.ForRead) as Corridor;
    if (corridor == null) continue;
    var baselinesOut = new List<object>();
    var sources = new Dictionary<(ObjectId, ObjectId), string>();
    foreach (Baseline baseline in corridor.Baselines)
    {
        if (!string.IsNullOrWhiteSpace(baselineNameFilter)
            && !string.Equals(baseline.Name, baselineNameFilter.Trim(), StringComparison.OrdinalIgnoreCase)) continue;

        baselinesMatched++;
        var rangesComplete = true;
        var ranges = new List<(string name, double start, double end, int position)>();
        var position = -1;
        foreach (BaselineRegion region in baseline.BaselineRegions)
        {
            regionTotal++;
            position++;
            var rangeRead = false;
            try
            {
                var start = region.StartStation;
                var end = region.EndStation;
                if (!double.IsFinite(start) || !double.IsFinite(end) || end < start)
                    throw new InvalidOperationException("Invalid region range");
                ranges.Add((region.Name, start, end, position));
                rangeRead = true;
                // Civil 3D refuses a region of length zero but keeps one of half a thousandth; it holds no usable section.
                if (end - start <= gapTolerance)
                {
                    findingCount++;
                    if (findings.Count < 200)
                        findings.Add(new { finding = "ZERO_LENGTH_REGION", corridor = corridor.Name, baseline = baseline.Name, region = region.Name,
                            regionGuid = region.RegionGUID.ToString(), listPosition = position, startRaw = Raw(start), endRaw = Raw(end) });
                }
                if (rows.Count >= limit) continue;

                var setting = region.AppliedAssemblySetting;
                var stations = corridor.IsReferenceObject
                    ? region.AppliedAssemblies.Stations().Distinct().OrderBy(st => st).ToArray()
                    : region.SortedStations();
                double maxSpacing = 0;
                for (var i = 1; i < stations.Length; i++) maxSpacing = Math.Max(maxSpacing, stations[i] - stations[i - 1]);
                var added = setting.AdditionalAppliedAssemblies ?? new List<AdditionalAppliedAssemblyInfo>();

                var targets = new List<object>();
                var targetsWithoutObject = 0;
                var targetInfos = region.GetTargets();
                // Read from a file, every region answers an empty list, also one that has targets.
                var targetsKnown = DrawingFile == null || targetInfos.Count > 0;
                if (!targetsKnown) regionsWithUnknownTargets++;
                foreach (SubassemblyTargetInfo target in targetInfos)
                {
                    var targetNames = new List<string>();
                    foreach (ObjectId t in target.TargetIds) targetNames.Add(NameOf(t));
                    if (targetNames.Count == 0) targetsWithoutObject++;
                    if (targets.Count < 30)
                        targets.Add(new
                        {
                            subassembly = target.SubassemblyName,
                            target = target.DisplayName,
                            logicalName = target.LogicalName,
                            type = target.TargetType.ToString(),
                            objects = targetNames
                        });
                }

                var offsetBaselines = new List<string>();
                foreach (OffsetBaseline offset in region.OffsetBaselines) offsetBaselines.Add(offset.Name);

                rows.Add(new
                {
                    corridor = corridor.Name,
                    corridorHandle = corridor.Handle.ToString(),
                    baseline = baseline.Name,
                    baselineGuid = baseline.BaselineGuid.ToString(),
                    region = region.Name,
                    listPosition = position,
                    regionGuid = region.RegionGUID.ToString(),
                    assemblyHandle = Hex(region.AssemblyId),
                    startRaw = Raw(start),
                    endRaw = Raw(end),
                    startStation = Math.Round(region.StartStation, 4),
                    endStation = Math.Round(region.EndStation, 4),
                    length = Math.Round(region.EndStation - region.StartStation, 4),
                    assembly = NameOf(region.AssemblyId),
                    isProcessed = region.IsProcessed,
                    needsProcessing = region.NeedsProcessing,
                    baselineNeedsProcessing = baseline.NeedsProcessing,
                    rebuildEnabled = baseline.NeedsProcessing && region.NeedsProcessing,
                    frequency = new
                    {
                        tangents = setting.FrequencyAlongTangents,
                        curves = setting.FrequencyAlongCurves,
                        spirals = setting.FrequencyAlongSpirals,
                        profileCurves = setting.FrequencyAlongProfileCurves,
                        targetCurves = setting.FrequencyAlongTargetCurves,
                        curveOption = setting.CorridorAlongCurvesOption.ToString(),
                        midOrdinateAlongCurves = setting.MODAlongCurves,
                        targetCurveOption = setting.TargetCurveOption.ToString(),
                        midOrdinateAlongTargetCurves = setting.MODAlongTargetCurves,
                        atHorizontalGeometryPoints = setting.AppliedAtHorizontalGeometryPoints,
                        atSuperelevationCriticalPoints = setting.AppliedAtSuperelevationCriticalPoints,
                        atProfileGeometryPoints = setting.AppliedAtProfileGeometryPoints,
                        atProfileHighLowPoints = setting.AppliedAtProfileHighLowPoints,
                        atOffsetTargetGeometryPoints = setting.AppliedAtOffsetTargetGeometryPoints,
                        adjacentToOffsetTargetStartEnd = setting.AppliedAdjacentToOffsetTargetStartEnd
                    },
                    builtStationCount = stations.Length,
                    largestStationSpacing = stations.Length < 2 ? (double?)null : Math.Round(maxSpacing, 4),
                    addedStationCount = added.Count,
                    addedStationsTruncated = added.Count > stationListLimit,
                    addedStations = added.Take(stationListLimit)
                        .Select(a => new { station = Math.Round(a.Station, 4), raw = Raw(a.Station), description = a.Description }).ToList(),
                    targetCount = targetsKnown ? targetInfos.Count : (int?)null,
                    targetsWithoutObject = targetsKnown ? targetsWithoutObject : (int?)null,
                    targetsTruncated = targetInfos.Count > targets.Count,
                    targets,
                    offsetBaselines
                });
            }
            catch (System.Exception ex) when (ex is not OperationCanceledException)
            {
                readErrors++;
                if (!rangeRead) rangesComplete = false;
                if (rows.Count < limit)
                    rows.Add(new { corridor = corridor.Name, baseline = baseline.Name, region = region.Name,
                        readError = ex.GetType().Name });
            }
        }

        // Regions are kept in list order, and a new one goes to the end. A
        // region listed before one that starts earlier has made the region
        // dialog report an error in field use.
        for (var i = 1; rangesComplete && i < ranges.Count; i++)
        {
            if (ranges[i].start >= ranges[i - 1].start) continue;
            findingCount++;
            if (findings.Count < 200)
                findings.Add(new
                {
                    finding = "REGION_ORDER",
                    corridor = corridor.Name,
                    baseline = baseline.Name,
                    from = ranges[i - 1].name,
                    to = ranges[i].name,
                    fromPosition = ranges[i - 1].position,
                    toPosition = ranges[i].position,
                    fromStart = Math.Round(ranges[i - 1].start, 4),
                    toStart = Math.Round(ranges[i].start, 4),
                    fromStartRaw = Raw(ranges[i - 1].start),
                    toStartRaw = Raw(ranges[i].start)
                });
        }

        // A nested region must not create a gap after it. Follow the
        // farthest covered end, and measure only the actual shared interval.
        var ordered = ranges.OrderBy(r => r.start).ThenByDescending(r => r.end).ToList();
        if (!rangesComplete) baselinesWithUnknownRanges++;
        var active = 0;
        for (var i = 1; rangesComplete && i < ordered.Count; i++)
        {
            var prior = ordered[active];
            var current = ordered[i];
            if (current.end > prior.end) active = i;
            var difference = current.start - prior.end;
            var length = difference >= 0 ? difference : Math.Min(prior.end, current.end) - current.start;
            if (length <= gapTolerance)
            {
                // Neighbours that almost meet: a boundary that differs from
                // the neighbour's by a rounding amount (about 1e-11 was seen)
                // has preceded region dialog errors and a crash.
                if (difference == 0 || Math.Abs(difference) > gapTolerance) continue;
                findingCount++;
                if (findings.Count < 200)
                    findings.Add(new
                    {
                        finding = "INEXACT_BOUNDARY",
                        corridor = corridor.Name,
                        baseline = baseline.Name,
                        from = prior.name,
                        to = current.name,
                        fromEnd = Math.Round(prior.end, 4),
                        toStart = Math.Round(current.start, 4),
                        fromEndRaw = Raw(prior.end),
                        toStartRaw = Raw(current.start),
                        difference = difference.ToString("R", System.Globalization.CultureInfo.InvariantCulture)
                    });
                continue;
            }
            findingCount++;
            if (findings.Count < 200)
                findings.Add(new
                {
                    finding = difference > 0 ? "GAP_BETWEEN_REGIONS" : "OVERLAPPING_REGIONS",
                    corridor = corridor.Name,
                    baseline = baseline.Name,
                    from = prior.name,
                    to = current.name,
                    fromEnd = Math.Round(prior.end, 4),
                    toStart = Math.Round(current.start, 4),
                    fromEndRaw = Raw(prior.end),
                    toStartRaw = Raw(current.start),
                    length = Math.Round(length, 4)
                });
        }

        bool? feature = null;
        var alignmentId = ObjectId.Null;
        var profileId = ObjectId.Null;
        var featureId = ObjectId.Null;
        string sourceError = null;
        try
        {
            feature = baseline.IsFeatureLineBased();
            if (feature.Value) featureId = baseline.FeatureLineId;
            else { alignmentId = baseline.AlignmentId; profileId = baseline.ProfileId; }
        }
        catch (System.Exception ex) when (ex is not OperationCanceledException)
        {
            readErrors++;
            sourceError = ex.GetType().Name;
        }
        // Two baselines on the same alignment and profile usually are a copy that was left in the corridor: its sections are built twice.
        var source = feature == true ? (featureId, ObjectId.Null) : (alignmentId, profileId);
        if (sourceError == null && !source.Item1.IsNull && !sources.TryAdd(source, baseline.Name))
        {
            findingCount++;
            if (findings.Count < 200)
                findings.Add(new { finding = "DUPLICATE_BASELINE", corridor = corridor.Name, baseline = baseline.Name, baselineGuid = baseline.BaselineGuid.ToString(),
                    sameAs = sources[source], source = NameOf(source.Item1), profile = NameOf(source.Item2) });
        }
        baselinesOut.Add(new
        {
            corridor = corridor.Name,
            baseline = baseline.Name,
            baselineGuid = baseline.BaselineGuid.ToString(),
            featureLineBased = feature,
            featureLineHandle = Hex(featureId),
            alignment = NameOf(alignmentId),
            alignmentHandle = Hex(alignmentId),
            profile = NameOf(profileId),
            profileHandle = Hex(profileId),
            sourceError,
            rangesComplete,
            startStation = rangesComplete && ordered.Count > 0 ? Math.Round(ordered[0].start, 4) : (double?)null,
            endStation = rangesComplete && ordered.Count > 0 ? Math.Round(ordered.Max(r => r.end), 4) : (double?)null,
            regionCount = baseline.BaselineRegions.Count
        });
    }
    List<string> missingSubassemblyFiles = null;
    try { missingSubassemblyFiles = MissingFiles(corridor); }
    catch (System.Exception ex) when (ex is not OperationCanceledException) { readErrors++; }
    corridorsOut.Add(new
    {
        name = corridor.Name,
        handle = corridor.Handle.ToString(),
        isOutOfDate = corridor.IsOutOfDate,
        missingSubassemblyFiles,
        baselines = baselinesOut
    });
}

return new
{
    success = true,
    corridors = corridorsOut,
    regionTotal,
    regionsListed = rows.Count,
    truncated = regionTotal > rows.Count,
    baselinesMatched,
    readErrors,
    complete = baselinesMatched > 0 && readErrors == 0 && regionTotal == rows.Count && findingCount == findings.Count,
    baselinesWithUnknownRanges,
    regionsWithUnknownTargets,
    findingCount,
    findingsListed = findings.Count,
    findingsTruncated = findingCount > findings.Count,
    findings,
    regions = rows
};
```

## Usage Notes

- `target` is the localized display text. Use `logicalName` together with the subassembly and region to match a parameter. Use `corridor_target_audit` for the specific target slot.

- Read-only. Check `isOutOfDate` for a stale corridor. `needsProcessing` and `baselineNeedsProcessing` select what participates in a rebuild. Both must be enabled (`rebuildEnabled`) for the region to follow source changes. The legacy `isProcessed` flag alone does not establish freshness.
- `frequency` holds the region's Frequency to Apply Assemblies settings: spacing along tangents, curves, spirals and profile curves (drawing units), the curve option and mid-ordinate distance, and whether stations are added at geometry, superelevation and profile points. `builtStationCount` and `largestStationSpacing` come from the stations the region was built at; a spacing far above the tangent frequency points to a region that was not rebuilt or a setting that differs from what was intended.
- `addedStations` are the stations added by hand or by a recipe such as `add_sample_line_stations_to_corridor`, with their descriptions.
- `targets` lists each target of the region with the objects it points to (first 30); `targetsWithoutObject` counts targets with no object set, which is often intended (an optional target) and is not reported as an error. `corridor_target_audit` goes deeper.
- With `drawingFile` Civil 3D 2025 answers empty target lists, also for regions that have targets. `targetCount` is then null and `regionsWithUnknownTargets` counts these regions; read targets in the open drawing.
- `missingSubassemblyFiles` of a corridor lists subassembly files that Civil 3D cannot find. The targets of those subassemblies are missing from `targets` and `targetCount`, and the corridor must not be rebuilt, see `rebuild_corridors`.
- `findings` reports neighbouring regions of a baseline that do not meet within `gapTolerance`: `GAP_BETWEEN_REGIONS` (no assembly applied between them) or `OVERLAPPING_REGIONS`. Whether a gap is intended, for example at a junction, is the designer's decision.
- `REGION_ORDER`: a region is listed before a region that starts earlier on the same baseline
  (`listPosition` is the region's place in the baseline's list). New regions go to the end of the
  list, so this happens when a region is added between existing ones. In field use it made the
  region dialog report an error and preceded a crash; removing the later regions and adding them
  again in station order fixed it.
- `INEXACT_BOUNDARY`: neighbours meet within `gapTolerance` but not exactly; `difference` is the
  signed raw value (negative: overlap). A shared boundary should be the same number on both
  sides; copy it from `fromEndRaw`. Reported from field use: an overlap of about 1e-11 preceded
  region dialog errors and a crash.
- `ZERO_LENGTH_REGION`: a region no longer than `gapTolerance`. Civil 3D refuses equal ends but accepts
  0.0005; such a leftover of an edit has no usable section and disturbs neighbours. Delete it.
- `DUPLICATE_BASELINE`: another baseline of the corridor (`sameAs`) stands on the same alignment and
  profile, or on the same feature line. Civil 3D allows it. It is intended when the regions split the
  work; when the ranges overlap, sections, surfaces and quantities are built twice.
- All ranges are checked even beyond the detail limit. A contained region does not create a
  gap in the enclosing region. Each overlapping region is compared to the farthest covered
  end so the count is per event, not every possible pair. An unreadable range suppresses
  gap checks for its baseline (`baselinesWithUnknownRanges`). Check `findingsTruncated` and
  `readErrors` separately. For referenced corridors, station lists come from applied assemblies.
- Station overrides (`GetOverriddenStations`) and the parameter values applied at a station are not read: reading overridden applied parameters has crashed Civil 3D in field use.
