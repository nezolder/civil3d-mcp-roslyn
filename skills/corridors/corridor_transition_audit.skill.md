---
name: corridor_transition_audit
category: corridors
description: Inspect configured corridor transitions on a baseline, including raw ranges, parameter and side, candidate overlaps, sampling gaps and nearby built section keys
requires_write: false
aliases: ["nyomtervátmenetek ellenőrzése átfedések", "alkotóelem paraméter átmenet vizsgálata", "sávszélesség átmenetek sorrendje", "corridor transition sets by station and side", "overlapping parameter transitions and control stations", "lane width transitions and overlapping station ranges"]
workflow_tags: ["audit", "source_state"]
tested_civil_version: "2025"
validation_summary: "Offline only. Compiled with Civil 3D 2025 metadata. Synthetic partial, adjacent, overlapping and unsampled transitions. Native availability and relation of API order to Panorama priority unverified."
parameters:
  - name: corridorHandle
    type: string
    required: true
    description: Corridor handle in this drawing
  - name: baselineGuid
    type: string
    required: false
    description: Baseline GUID, optional on a single baseline (default "")
  - name: baselineName
    type: string
    required: false
    description: Exact unique name as an alternative to the GUID (default "")
  - name: startStation
    type: double
    required: false
    accepts_station_key: true
    description: Inclusive raw start (default NaN for no lower bound)
  - name: endStation
    type: double
    required: false
    accepts_station_key: true
    description: Inclusive raw end (default NaN for no upper bound)
  - name: transitionOffset
    type: int
    required: false
    description: First matching transition to return in API enumeration order, zero-based (default 0)
  - name: overlapOffset
    type: int
    required: false
    description: First candidate overlap to return in station order within each comparison group (default 0)
  - name: limit
    type: int
    required: false
    description: Maximum entries per list, 1 to 200 (default 24)
---

## Code Template

```csharp
var corridorHandle = "CORRIDOR_HANDLE";
var baselineGuid = "";
var baselineName = "";
var startStation = double.NaN;
var endStation = double.NaN;
var transitionOffset = 0;
var overlapOffset = 0;
var limit = 24;

if (transitionOffset < 0 || overlapOffset < 0 || limit < 1 || limit > 200)
    return new { success = false, error = "Use nonnegative offsets and a limit between 1 and 200." };
if (double.IsInfinity(startStation) || double.IsInfinity(endStation) || endStation < startStation)
    return new { success = false, error = "Use an ordered, finite station range." };
var from = double.IsNaN(startStation) ? double.NegativeInfinity : startStation;
var to = double.IsNaN(endStation) ? double.PositiveInfinity : endStation;
var culture = System.Globalization.CultureInfo.InvariantCulture;
if (!long.TryParse((corridorHandle ?? "").Trim(), System.Globalization.NumberStyles.HexNumber, culture, out var value)
    || value <= 0 || !Database.TryGetObjectId(new Handle(value), out var corridorId) || corridorId.IsErased
    || !(Transaction.GetObject(corridorId, OpenMode.ForRead) is Corridor corridor))
    return new { success = false, error = "Use a corridor handle in this drawing." };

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
Civil3DMcpPlugin.BuiltStationIndex built = null;
string stationError = null;
try
{
    built = Road.Stations(corridor.IsReferenceObject
        ? baseline.BaselineRegions.Cast<BaselineRegion>().SelectMany(r => r.AppliedAssemblies.Stations())
        : baseline.SortedStations());
}
catch (System.Exception ex) when (ex is not OperationCanceledException) { stationError = ex.GetType().Name; }

var entries = new List<object>();
var problems = new List<object>();
var spans = new List<(int row, string nameType, string sub, string parameter, string side, double lo, double hi)>();
int sets = 0, visited = 0, inScope = 0, emptySets = 0, incomplete = 0, readErrors = 0, noSamples = 0, unknownRange = 0;
void Problem(string kind, int setIndex, int? transitionIndex, string reason)
{
    if (problems.Count < limit) problems.Add(new { kind, setIndex, transitionIndex, reason });
}
double? Number(object x) => x is int n ? n : x is double d && double.IsFinite(d) ? d : null;
string Normalize(string value) => (value ?? "").Trim().ToUpperInvariant();
List<string> Controls(double lo, double hi)
{
    if (built == null) return null;
    var keys = new SortedSet<double>();
    foreach (var bound in new[] { lo, hi })
    {
        var match = built.Locate(bound);
        if (match.Before.HasValue) keys.Add(match.Before.Value);
        if (match.Built.HasValue) keys.Add(match.Built.Value);
        if (match.After.HasValue) keys.Add(match.After.Value);
    }
    return keys.Select(s => Road.StationKey(s)).ToList();
}

void ReadSet(CorridorTransitionSet group, int setIndex)
{
    var total = group.TransitionCount;
    if (total == 0) { emptySets++; return; }
    var setName = group.Name;
    var subassembly = group.SubassemblyName;
    var nameType = group.NameType.ToString();
    var locked = group.StationLocked;
    for (var i = 0; i < total; i++)
    {
        visited++;
        try
        {
            var t = group.GetTransitionAt(i);
            double? start = t.HasStartStation ? t.StartStation : null;
            double? end = t.HasEndStation ? t.EndStation : null;
            var located = start.HasValue && end.HasValue && double.IsFinite(start.Value) && double.IsFinite(end.Value) && end >= start;
            if (located && (end < from || start > to)) continue;
            if (!located) unknownRange++;
            var side = t.HasSide ? t.Side.ToString() : null;
            var parameter = t.ParameterName;
            var first = Number(t.StartValue);
            var last = Number(t.EndValue);
            var interpolation = t.TransitionType.ToString();
            var identified = !string.IsNullOrWhiteSpace(parameter) && !string.IsNullOrWhiteSpace(subassembly);
            var complete = located && identified && first.HasValue && last.HasValue;
            var row = inScope++;
            if (!complete)
            {
                incomplete++;
                Problem("incomplete", setIndex, i, !located ? "range" : !identified ? "identity" : "value");
            }
            int? sampleCount = null;
            if (located)
            {
                if (identified && end > start)
                    spans.Add((row, nameType, Normalize(subassembly), Normalize(parameter), side, start.Value, end.Value));
                if (built != null)
                {
                    sampleCount = built.CountBetween(Math.Max(from, start.Value), Math.Min(to, end.Value));
                    if (sampleCount == 0) noSamples++;
                }
            }
            if (row < transitionOffset || entries.Count >= limit) continue;
            entries.Add(new
            {
                row, setIndex, transitionIndex = i, setName, locked, subassembly, nameType, parameter, side, interpolation,
                startKey = start.HasValue && double.IsFinite(start.Value) ? Road.StationKey(start.Value) : null,
                endKey = end.HasValue && double.IsFinite(end.Value) ? Road.StationKey(end.Value) : null,
                startValue = first, endValue = last, complete, builtInWindow = sampleCount,
                controlKeys = located ? Controls(start.Value, end.Value) : null
            });
        }
        catch (System.Exception ex) when (ex is not OperationCanceledException)
        {
            readErrors++;
            Problem("transition", setIndex, i, ex.GetType().Name);
        }
    }
}

try
{
    foreach (CorridorTransitionSet group in baseline.getTransitions())
    {
        var index = sets++;
        try { ReadSet(group, index); }
        catch (System.Exception ex) when (ex is not OperationCanceledException)
        {
            readErrors++;
            Problem("set", index, null, ex.GetType().Name);
        }
    }
}
catch (System.Exception ex) when (ex is not OperationCanceledException)
{
    readErrors++;
    Problem("enumeration", sets, null, ex.GetType().Name);
}

// Preserve API order in entries. Sort only inside this separate sweep.
// Count all candidate pairs, materializing only the requested sample.
var overlaps = new List<object>();
long pairCount = 0;
foreach (var group in spans.GroupBy(s => (s.nameType, s.sub, s.parameter, s.side)))
{
    var active = new SortedSet<(double end, int row)>();
    foreach (var span in group.OrderBy(s => s.lo).ThenBy(s => s.row))
    {
        while (active.Count > 0 && active.Min.end <= span.lo) active.Remove(active.Min);
        if (pairCount + active.Count > overlapOffset && overlaps.Count < limit)
        {
            var skip = (int)Math.Max(0L, overlapOffset - pairCount);
            foreach (var prior in active.Skip(skip).Take(limit - overlaps.Count))
                overlaps.Add(new { firstRow = Math.Min(prior.row, span.row), secondRow = Math.Max(prior.row, span.row),
                    startKey = Road.StationKey(span.lo), endKey = Road.StationKey(Math.Min(prior.end, span.hi)) });
        }
        pairCount += active.Count;
        active.Add((span.hi, span.row));
    }
}

return new
{
    success = true, corridor = corridor.Name, corridorOutOfDate = corridor.IsOutOfDate,
    baseline = baseline.Name, baselineGuid = baseline.BaselineGuid,
    status = readErrors > 0 || incomplete > 0 ? "partial" : inScope > 0 ? "read" : "noMatch",
    sets, emptySets, inspected = visited, matching = inScope, unknownRange, incomplete, readErrors,
    stationError, noBuiltSample = built == null ? (int?)null : noSamples,
    candidateOverlaps = pairCount,
    nextTransitionOffset = transitionOffset < inScope - entries.Count ? transitionOffset + entries.Count : (int?)null,
    nextOverlapOffset = overlapOffset < pairCount - overlaps.Count ? (long?)overlapOffset + overlaps.Count : null,
    problemsComplete = readErrors + incomplete == problems.Count, problems, entries, overlaps
};
```

## Usage Notes

- This is a read of transition configuration. No station parameters, overrides or superelevation collections are traversed. Use `road_section` to compare measured results with design intent. A configured transition alone cannot establish the controlling cause.
- `setIndex` and `transitionIndex` preserve the API enumeration. `row` is the index after filtering. Civil applies transitions in Panorama order, with later rows taking priority. Verify the actual order in Panorama before relying on an API index. Do not resolve a winner from a name alone.
- Candidate pairs have the same subassembly name and name type, parameter and side, and a positive-length overlap. Distinct instances can share these labels. A touching endpoint alone adds no pair. Overlap bounds describe the actual intervals. Incomplete ranges stay visible because their intersection with the window is unknown. A null side means the API provides no side.
- The scan counts every matching row separately from its detail pages. Use a candidate row as `transitionOffset` on identical inputs. Counts are lower bounds if reads failed. Values are native parameter values, with no automatic unit conversion or interpolation.
- `builtInWindow` counts stations in the clipped range. `controlKeys` are exact built keys at and around the actual boundaries and may be outside the window. Include neighbouring stations when checking an intentional transition. A missing built sample is a reason for review.
