---
name: corridor_points_by_code
category: corridors
description: Read the coded points of the built corridor sections along one baseline, over a station range or at listed stations - per station the offset and elevation of each point with the given codes, the baseline profile elevation, and optionally shape areas by code
requires_write: false
aliases: ["korridor pontkódok eltolása és magassága több szelvényen", "corridor point codes offset elevation along stations", "nyomterv szelvénypontjai kód szerint szelvénytartományban", "corridor feature points by code over a station range", "burkolatszél pontok magassága szelvényenként", "ETW point offsets and elevations"]
workflow_tags: ["geometry_query", "source_state"]
tested_civil_version: "2025"
validation_summary: "Live 2025 on 174834f confirmed five nonempty stations after rebuild using codes from the drawing; on 1342382 the heights of an offset assembly equal the corridor's feature line. DREF and truncation controls tested offline."
parameters:
  - name: corridorHandle
    type: string
    required: true
    description: Hex handle of one corridor
  - name: baselineGuid
    type: string
    required: false
    description: Optional baseline GUID for exact selection, particularly when names repeat (default "")
  - name: baselineName
    type: string
    required: false
    description: Exact baseline name; may be empty when the corridor has one baseline (default "")
  - name: pointCodes
    type: array
    required: false
    description: Point codes to list; empty lists every coded point (default none)
  - name: exactCodes
    type: bool
    required: false
    description: Match project codes verbatim, including case and spaces. Use true with corridor_code_inventory (default false for existing clients).
  - name: stations
    type: array
    required: false
    accepts_station_key: true
    description: Stations to read, in drawing units; when empty, every built corridor station from startStation to endStation is read (default none)
  - name: startStation
    type: double
    required: false
    accepts_station_key: true
    description: First station of the range; NaN means the baseline start (default NaN)
  - name: endStation
    type: double
    required: false
    accepts_station_key: true
    description: Last station of the range; NaN means the baseline end (default NaN)
  - name: side
    type: string
    required: false
    description: both, left (offset below 0) or right (offset above 0); a point on the baseline counts for either side (default "both")
  - name: includeShapes
    type: bool
    required: false
    description: Also list the area of each shape per station, filtered by shapeCodes (default false)
  - name: shapeCodes
    type: array
    required: false
    description: Shape codes to list. A nonempty filter enables shape reads. Empty with includeShapes lists every coded shape.
  - name: stationSnapTolerance
    type: double
    required: false
    description: A listed station this close to a built corridor station is read at that corridor station, in drawing units (default 0.02)
  - name: view
    type: string
    required: false
    description: rows (default), table with headers, summary with code counts and coverage, or archive for a filterable table of stations, points and shapes
  - name: stationOffset
    type: int
    required: false
    description: Zero-based request index for the next page on unchanged inputs (default 0)
  - name: maxStations
    type: int
    required: false
    description: Maximum requests to read on this page, 1 to 2000 (default 50)
  - name: maxItems
    type: int
    required: false
    description: Maximum points plus shapes listed over all stations, 1 to 20000 (default 5000)
---

## Code Template

```csharp
var corridorHandle = "CORRIDOR_HANDLE";
var baselineName = "";
var baselineGuid = "";
var pointCodes = new string[] { };
var exactCodes = false;
var stations = new double[] { };
var startStation = double.NaN;
var endStation = double.NaN;
var side = "both";
var includeShapes = false;
var shapeCodes = new string[] { };
var stationSnapTolerance = 0.02;
var view = "rows";
var stationOffset = 0;
var maxStations = 50;
var maxItems = 5000;

view = (view ?? "").Trim().ToLowerInvariant();
var archive = view == "archive";
if (archive && !ResultFilesEnabled) return new { success = false, error = "Result files are disabled. Use rows, table or summary." };
if (view != "table" && view != "rows" && view != "summary" && !archive)
    return new { success = false, error = "Use rows, table, summary or archive." };
if (stationOffset < 0 || maxStations < 1 || maxStations > 2000)
    return new { success = false, error = "stationOffset must be non-negative and maxStations between 1 and 2000." };
if (double.IsInfinity(startStation) || double.IsInfinity(endStation))
    return new { success = false, error = "Station bounds must be finite when set." };

pointCodes ??= new string[] { };
shapeCodes ??= new string[] { };
includeShapes = includeShapes || shapeCodes.Length > 0;
var codeComparer = exactCodes ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
stations ??= new double[] { };
var sideKey = (side ?? "").Trim().ToLowerInvariant();
if (sideKey != "both" && sideKey != "left" && sideKey != "right")
    return new { success = false, error = "side must be both, left or right." };
if (!double.IsFinite(stationSnapTolerance) || stationSnapTolerance < 0 || stationSnapTolerance > 10)
    return new { success = false, error = "stationSnapTolerance must be between 0 and 10." };
if (maxItems < 1 || maxItems > 20000) return new { success = false, error = "maxItems must be between 1 and 20000." };
if (stations.Any(s => !double.IsFinite(s))) return new { success = false, error = "stations must be finite numbers." };
if (double.IsFinite(startStation) && double.IsFinite(endStation) && startStation > endStation)
    return new { success = false, error = "startStation must not be greater than endStation." };

Corridor corridor = null;
if (long.TryParse((corridorHandle ?? "").Trim(), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var handleValue)
    && handleValue > 0 && Database.TryGetObjectId(new Handle(handleValue), out var corridorId) && !corridorId.IsErased)
    corridor = Transaction.GetObject(corridorId, OpenMode.ForRead) as Corridor;
if (corridor == null) return new { success = false, error = "corridorHandle does not resolve to a corridor in this drawing." };

var guid = Guid.Empty;
var byGuid = !string.IsNullOrWhiteSpace(baselineGuid);
if (byGuid && (!Guid.TryParse(baselineGuid, out guid) || guid == Guid.Empty))
    return new { success = false, error = "baselineGuid must be a non-empty GUID." };
var choices = corridor.Baselines.Cast<Baseline>().Select(b => new { baseline = b, name = b.Name, id = b.BaselineGuid }).ToList();
var matching = choices.Where(b => (!byGuid || b.id == guid)
    && (string.IsNullOrWhiteSpace(baselineName) || string.Equals(b.name, baselineName.Trim(), StringComparison.OrdinalIgnoreCase))).ToList();
if (matching.Count != 1)
    return new
    {
        success = false, error = matching.Count == 0 ? "No matching baseline." : "Several baselines match. Select one by baselineGuid.",
        baselines = choices.Select(b => b.name).ToList(),
        baselineChoices = choices.Select(b => new { b.name, baselineGuid = b.id }).ToList()
    };
var baseline = matching[0].baseline;
Civil3DMcpPlugin.BuiltStationIndex built;
try
{
    built = Road.Stations(corridor.IsReferenceObject
        ? baseline.BaselineRegions.Cast<BaselineRegion>().SelectMany(r => r.AppliedAssemblies.Stations())
        : baseline.SortedStations());
}
catch (System.Exception ex) when (ex is not OperationCanceledException)
{
    return new { success = false, error = "Cannot read the built stations.", readError = ex.Message, baselineGuid = baseline.BaselineGuid };
}
if (built.Count == 0) return new { success = false, error = "The baseline has no built stations.", corridorOutOfDate = corridor.IsOutOfDate };

var requests = stations.Length > 0 ? stations : built.Between(double.IsNaN(startStation) ? double.NegativeInfinity : startStation,
    double.IsNaN(endStation) ? double.PositiveInfinity : endStation).ToArray();
var tolerance = stations.Length == 0 ? 0 : stationSnapTolerance;
var featureBased = baseline.IsFeatureLineBased();
Profile profile = null;
try
{
    if (!featureBased && !baseline.ProfileId.IsNull)
        profile = Transaction.GetObject(baseline.ProfileId, OpenMode.ForRead) as Profile;
}
catch (System.Exception ex) when (ex is not OperationCanceledException) { profile = null; }
var regions = baseline.BaselineRegions.Cast<BaselineRegion>()
    .Select(r => (name: r.Name, guid: r.RegionGUID, start: r.StartStation, end: r.EndStation)).ToList();

List<string> Codes(CorridorCodeCollection codes)
{
    var list = new List<string>();
    for (var i = 0; i < codes.Count; i++)
        if (!string.IsNullOrWhiteSpace(codes[i])) list.Add(codes[i]);
    return list;
}
bool Wanted(List<string> codes, string[] filter) =>
    codes.Count > 0 && (filter.Length == 0 || codes.Any(c => filter.Any(f => codeComparer.Equals(f, c))));
bool OnSide(double offset) =>
    sideKey == "both" || (sideKey == "left" ? offset <= 1e-6 : offset >= -1e-6);

// Civil 3D gives the XYZ of a point of an offset assembly in that assembly's own system: X is the
// station and Z the height above its baseline. Its station, offset and height count from the main
// baseline, or from the offset baseline when that one follows its own alignment or feature line.
var offsetParts = new SortedDictionary<string, object>(StringComparer.Ordinal);
Func<CalculatedPoint, Point3d> Placer(AppliedAssembly applied, AppliedSubassembly sub, double at)
{
    List<BaseBaseline> sources = null;
    return point =>
    {
        var soe = point.StationOffsetElevationToBaseline;
        var xyz = point.XYZ;
        if (Math.Abs(xyz.X - soe.X) > 1e-6) return xyz;
        if (sources == null)
        {
            string assemblyOffset = null;
            if (!sub.SubassemblyId.IsNull && Transaction.GetObject(sub.SubassemblyId, OpenMode.ForRead) is Autodesk.Civil.DatabaseServices.Subassembly part && part.AttachedToOffsetAssembly)
                assemblyOffset = part.OffsetAssemblyName;
            var own = assemblyOffset == null ? new List<OffsetBaseline>() : baseline.BaselineRegions.Cast<BaselineRegion>()
                .Where(r => r.AssemblyId == applied.AssemblyId && at >= r.StartStation - 1e-6 && at <= r.EndStation + 1e-6)
                .SelectMany(r => r.OffsetBaselines.Cast<OffsetBaseline>())
                .Where(o => o.Name == assemblyOffset && o.BaselineType == CorridorBaselineType.OffsetBaseline).ToList();
            sources = own.Count > 0 ? own.Cast<BaseBaseline>().ToList() : new List<BaseBaseline> { baseline };
            if (assemblyOffset != null)
                offsetParts[sub.SubassemblyId.Handle.ToString()] = new { subassemblyHandle = sub.SubassemblyId.Handle.ToString(), offsetAssembly = assemblyOffset,
                    measuredFrom = own.Count > 0 ? "offsetBaseline" : "mainBaseline" };
        }
        var places = sources.Select(b => b.StationOffsetElevationToXYZ(soe)).ToList();
        // Two regions that meet here can carry different offset baselines; without one answer there is none.
        return places.All(p => p.DistanceTo(places[0]) < 0.001) ? places[0] : new Point3d(double.NaN, double.NaN, double.NaN);
    };
}

var table = view == "table";
var summary = view == "summary";
var listed = 0;
var read = 0;
var noPointMatch = 0;
var noShapeMatch = 0;
var notBuilt = new List<object>();
var notApplied = new List<double>();
var issues = new List<object>();
var codesFound = new HashSet<string>(codeComparer);
// Verbatim labels of the matched items: without exactCodes, labels that differ only in case are one code here.
var labels = new HashSet<string>(StringComparer.Ordinal);
bool Asked(string code, string[] filter) => filter.Length == 0 || filter.Any(f => codeComparer.Equals(f, code));
var matchedCodes = new Dictionary<string, int>(codeComparer);
var matchedShapes = new Dictionary<string, int>(codeComparer);
void Count(Dictionary<string, int> counts, HashSet<string> present)
{
    foreach (var key in present) counts[key] = counts.TryGetValue(key, out var n) ? n + 1 : 1;
}
var rows = new List<object>();
var records = new List<object>();
var usedRegions = new HashSet<Guid>();
var start = Math.Min(stationOffset, requests.Length);
var end = start + Math.Min(maxStations, requests.Length - start);
var position = start;
var requiredItems = 0;
var profileErrors = 0;
var ambiguous = 0;
for (; position < end; position++)
{
    var requested = requests[position];
    var hit = built.Locate(requested, tolerance);
    if (!hit.Built.HasValue)
    {
        if (hit.Status == "ambiguous") ambiguous++;
        notBuilt.Add(new { station = requested, stationKey = Road.StationKey(requested), status = hit.Status,
            stationBefore = hit.Before, stationAfter = hit.After,
            beforeKey = hit.Before.HasValue ? Road.StationKey(hit.Before.Value) : null,
            afterKey = hit.After.HasValue ? Road.StationKey(hit.After.Value) : null });
        if (archive) records.Add(new { kind = "station", requestIndex = position, requestedKey = Road.StationKey(requested),
            status = hit.Status, beforeKey = hit.Before.HasValue ? Road.StationKey(hit.Before.Value) : null,
            afterKey = hit.After.HasValue ? Road.StationKey(hit.After.Value) : null });
        continue;
    }
    var raw = hit.Built.Value;
    var stationKey = Road.StationKey(raw);
    try
    {
        AppliedAssembly applied;
        try { applied = baseline.GetAppliedAssemblyAtStation(raw); }
        catch (System.ArgumentException ex) when (ex is not ArgumentOutOfRangeException) { applied = null; }
        if (applied == null)
        {
            notApplied.Add(raw);
            issues.Add(new { stationKey, status = "noAssembly" });
            if (archive) records.Add(new { kind = "station", requestIndex = position, requestedKey = Road.StationKey(requested),
                stationKey, status = "noAssembly" });
            continue;
        }
        var seen = new HashSet<string>(codeComparer);
        var pointMatches = new HashSet<string>(codeComparer);
        var shapeMatches = new HashSet<string>(codeComparer);
        var points = new List<object>();
        var shapes = new List<object>();
        var pending = archive ? new List<(List<string> codes, string handle, string side,
            double? offset, double? elevation, double? relative, double? area)>() : null;
        foreach (AppliedSubassembly sub in applied.GetAppliedSubassemblies())
        {
            var handle = sub.SubassemblyId.IsNull ? null : sub.SubassemblyId.Handle.ToString();
            var place = Placer(applied, sub, raw);
            foreach (CalculatedPoint point in sub.Points)
            {
                var codes = Codes(point.CorridorCodes);
                seen.UnionWith(codes);
                if (!Wanted(codes, pointCodes)) continue;
                var soe = point.StationOffsetElevationToBaseline;
                if (!double.IsFinite(soe.Y)) throw new InvalidOperationException("Non-finite point offset.");
                if (!OnSide(soe.Y)) continue;
                var z = place(point).Z;
                if (!double.IsFinite(z) || !double.IsFinite(soe.Z)) throw new InvalidOperationException("Non-finite point elevation.");
                pointMatches.UnionWith(codes);
                labels.UnionWith(codes.Where(c => Asked(c, pointCodes)));
                if (summary) continue;
                var offset = Math.Round(soe.Y, 4);
                var elevation = Math.Round(z, 4);
                var elevationToBaseline = Math.Round(soe.Z, 4);
                if (archive)
                {
                    pending.Add((codes, handle, Math.Abs(soe.Y) <= 1e-6 ? "axis" : soe.Y < 0 ? "left" : "right",
                        offset, elevation, elevationToBaseline, null));
                    continue;
                }
                points.Add(table ? new object[] { codes, offset, elevation, elevationToBaseline, handle }
                    : new { codes, offset, elevation, elevationToBaseline, subassemblyHandle = handle });
            }
            if (!includeShapes) continue;
            foreach (CalculatedShape shape in sub.Shapes)
            {
                var codes = Codes(shape.CorridorCodes);
                if (!Wanted(codes, shapeCodes)) continue;
                var area = Math.Round(shape.Area, 4);
                if (!double.IsFinite(area)) throw new InvalidOperationException("Non-finite shape area.");
                shapeMatches.UnionWith(codes);
                labels.UnionWith(codes.Where(c => Asked(c, shapeCodes)));
                if (summary) continue;
                if (archive) { pending.Add((codes, handle, null, null, null, null, area)); continue; }
                shapes.Add(table ? new object[] { codes, area, handle } : new { codes, area, subassemblyHandle = handle });
            }
        }
        // Keep both sides and all matching shapes together. A skipped row
        // does not contribute to page statistics or advance the cursor.
        var size = archive ? pending.Count : points.Count + shapes.Count;
        if (!summary && size > maxItems - listed) { requiredItems = size; break; }
        double? profileElevation = null;
        if (profile != null)
        {
            try
            {
                var z = profile.ElevationAt(raw);
                if (double.IsFinite(z)) profileElevation = Math.Round(z, 4);
                else profileErrors++;
            }
            catch (System.Exception ex) when (ex is not OperationCanceledException) { profileErrors++; }
        }
        string assemblyHandle = null;
        try
        {
            var appliedId = applied.AssemblyId;
            if (!appliedId.IsNull) assemblyHandle = appliedId.Handle.ToString();
        }
        catch (System.Exception ex) when (ex is not OperationCanceledException) { assemblyHandle = null; }
        var candidates = regions.Where(r => raw >= r.start && raw <= r.end).ToArray();
        var regionIds = candidates.Select(r => r.guid).ToArray();
        var sourceKey = hit.Status == "exact" ? null : Road.StationKey(requested);
        if (archive)
        {
            // Only publish after the whole station was read and passed the item budget.
            var requestedKey = Road.StationKey(requested);
            var pointCount = pending.Count(item => item.offset.HasValue);
            records.Add(new { kind = "station", requestIndex = position, requestedKey, stationKey, status = hit.Status,
                regionGuids = regionIds, assemblyHandle, profileElevation, pointCount,
                shapeCount = includeShapes ? (int?)(pending.Count - pointCount) : null });
            foreach (var item in pending)
                records.Add(new { kind = item.offset.HasValue ? "point" : "shape", requestIndex = position,
                    requestedKey, stationKey, regionGuids = regionIds, assemblyHandle, profileElevation,
                    subassemblyHandle = item.handle, item.codes, item.side, item.offset, item.elevation,
                    elevationToBaseline = item.relative, item.area });
            listed += size;
            usedRegions.UnionWith(regionIds);
        }
        else if (!summary)
        {
            rows.Add(table ? new object[] { stationKey, sourceKey, regionIds, assemblyHandle, profileElevation,
                    points, includeShapes ? shapes : null }
                : new
                {
                    station = Math.Round(raw, 4), stationKey,
                    requestedStation = sourceKey != null ? requested : (double?)null, requestedStationKey = sourceKey,
                    region = candidates.Length == 1 ? candidates[0].name : null, regionGuids = regionIds,
                    assemblyHandle, profileElevation, pointCount = points.Count, points,
                    shapeCount = includeShapes ? shapes.Count : (int?)null, shapes = includeShapes ? shapes : null
                });
            listed += size;
            usedRegions.UnionWith(regionIds);
        }
        read++;
        codesFound.UnionWith(seen);
        Count(matchedCodes, pointMatches);
        Count(matchedShapes, shapeMatches);
        if (pointMatches.Count == 0) noPointMatch++;
        if (includeShapes && shapeMatches.Count == 0) noShapeMatch++;
    }
    catch (System.Exception ex) when (ex is not OperationCanceledException)
    {
        issues.Add(new { stationKey, status = "readError", reason = ex.Message });
        if (archive) records.Add(new { kind = "station", requestIndex = position, requestedKey = Road.StationKey(requested),
            stationKey, status = "readError", reason = ex.Message });
    }
}
var oversized = requiredItems > maxItems;
var hasMore = position < requests.Length;
return new
{
    success = true, view,
    corridor = corridor.Name, corridorOutOfDate = corridor.IsOutOfDate,
    baseline = baseline.Name, baselineGuid = baseline.BaselineGuid,
    builtStationRange = new[] { built.Values[0], built.Values[built.Count - 1] },
    builtStationKeys = new[] { Road.StationKey(built.Values[0]), Road.StationKey(built.Values[built.Count - 1]) },
    stationSource = stations.Length > 0 ? "listed" : "range",
    stationsRequested = requests.Length, stationOffset = start, stationsProcessed = position - start,
    stationsRead = read,
    coverage = requests.Length == 0 ? "empty" : read == requests.Length ? "complete" : "partial",
    itemsListed = listed,
    itemLimitReached = requiredItems > 0,
    minimumItemsForNext = requiredItems > 0 ? requiredItems : (int?)null,
    nextStationOffset = hasMore && !oversized ? position : (int?)null,
    retryStationOffset = oversized ? position : (int?)null,
    hint = oversized ? "One station exceeds maxItems. Narrow the codes or raise maxItems before retrying." : null,
    pointCodes, exactCodes, mergedCodes = exactCodes ? null : labels.GroupBy(c => c, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.OrderBy(c => c, StringComparer.Ordinal).ToArray()).ToArray(), side = sideKey, stationsWithoutMatchingPoints = noPointMatch,
    stationsWithoutMatchingShapes = includeShapes ? noShapeMatch : (int?)null,
    stationsNotBuilt = notBuilt, ambiguousStations = ambiguous,
    stationsWithoutAssembly = notApplied, issues,
    pointCodesFound = codesFound.OrderBy(c => c, codeComparer).ToList(),
    stationsByPointCode = matchedCodes, stationsByShapeCode = includeShapes ? matchedShapes : null,
    profileStatus = featureBased ? "featureLine" : profile == null ? "unavailable" : profileErrors > 0 ? "partial" : "readable",
    profileErrors,
    offsetAssemblyParts = offsetParts.Count > 0 ? offsetParts.Values.ToList() : null,
    archive = archive ? SaveTable("corridor-points", records, compact: true) : null,
    regions = regions.Where(r => usedRegions.Contains(r.guid))
        .Select(r => new { regionGuid = r.guid, r.name, startKey = Road.StationKey(r.start), endKey = Road.StationKey(r.end) }).ToList(),
    columns = table ? new
    {
        rows = new[] { "stationKey", "requestedStationKey", "regionGuids", "assemblyHandle", "profileElevation", "points", "shapes" },
        points = new[] { "codes", "offset", "elevation", "elevationToBaseline", "subassemblyHandle" },
        shapes = new[] { "codes", "area", "subassemblyHandle" }
    } : null,
    rows
};
```

## Usage Notes

- Discover the project's point, link and shape labels in `corridor_code_inventory`. Use `exactCodes: true` to reuse them verbatim. `pointCodes` and `shapeCodes` are independent. Matching one label returns the whole physical item with all its labels. A shape with two codes contributes its area once. A nonempty `shapeCodes` enables shape reads.

- `mergedCodes` lists labels that differ only in upper and lower case and were treated as one code because `exactCodes` is false. If they are different edges or layers, repeat with `exactCodes: true`.
- `view: "archive"` stores this page with one `kind: "station"` row per processed request, including misses, followed by its matching `point` and `shape` records. Check `archive.complete` and `nextStationOffset`. The table has `stationsProcessed + itemsListed` rows when complete. Use `civil3d_skills` action `result` with `archive.resultRef`. Filter on `kind`, `stationKey`, `codes` or `side` (left, right, axis for points). Use `requestIndex` for repeated requests. The page respects `maxStations` and `maxItems`. Each file stores the rows measured in that call.
- `rows` preserves named fields. `table` returns the same station geometry in arrays with column headers. `summary` scans the page for code presence without listing points and ignores the item budget. Use a short range or a small page when exploring.
- The range includes its exact endpoints. Snap tolerance applies only to explicit requests. Each listed request keeps its position even if two snap to the same station. An ambiguity has both neighbours and no returned geometry. Use `stationKey` for later precision. Only one baseline may match. `baselineGuid` resolves duplicate names.
- A station is included with all matching points and shapes, or deferred. Continue with `nextStationOffset`. If one section exceeds the entire item budget, narrow the codes or increase the budget and restart at `retryStationOffset`. If the transport reports `truncated`, reduce the page and retry from its start. In a named call the server withholds any incomplete row. `coverage` measures station reads, including withheld rows. Check code counts and missing matches separately.
- At shared boundaries, `regionGuids` includes all containing regions and the single name remains null. `assemblyHandle` identifies the actual application when available. `pointCodesFound` covers all encountered point codes on the page. `stationsByPointCode` counts stations with each code among matching points on the selected side. Shape areas cover the full section independently of the point side.
- Read-only: it reads the corridor and changes nothing. With `corridorOutOfDate` true the values are not a fresh build, and they are not simply the old one either: in a live test the points of a corridor left out of date by a profile change were already read at the changed profile's elevation. Rebuild first (`rebuild_corridors`); do not judge from the elevations whether a rebuild is needed.
- `offset` is measured from the baseline: negative is left. `elevation` is the drawing elevation of the point; `elevationToBaseline` is relative to the baseline's profile point at that station. `profileElevation` is the baseline profile's elevation there, `null` when the baseline has no profile or the station is outside it. The last built station can lie a fraction of a millimetre past the profile's end (seen with a profile drawn to a rounded end station), so `null` there is normal.
- `offsetAssemblyParts` names the subassemblies of an offset assembly among the listed points. With `measuredFrom: "mainBaseline"` (the constant offset of the assembly) `offset` counts from this baseline, as for the others. With `"offsetBaseline"` the offset assembly follows its own alignment and profile or feature line: `offset`, `side` and `elevationToBaseline` then count from that one. `elevation` is the drawing elevation in both cases; Civil 3D itself gives such points in the assembly's own system, and earlier versions of this recipe passed that height on.
- `corridor_applied_section` shows one station in full (links with slope, subassembly names); `corridor_section_check` checks many stations for faults.
