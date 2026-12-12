---
name: corridor_points_by_code
category: corridors
description: Read the coded points of the built corridor sections along one baseline, over a station range or at listed stations - per station the offset and elevation of each point with the given codes, the baseline profile elevation, and optionally shape areas by code
requires_write: false
aliases: ["korridor pontkódok eltolása és magassága több szelvényen", "corridor point codes offset elevation along stations", "nyomterv szelvénypontjai kód szerint szelvénytartományban", "corridor feature points by code over a station range", "burkolatszél pontok magassága szelvényenként", "ETW point offsets and elevations"]
workflow_tags: ["geometry_query", "source_state"]
tested_civil_version: "2025"
validation_summary: "Live 2025 on a generated BasicLane corridor: all stations, code filter and side, listed stations with snap and not-built report, shape areas, same points as an independent read, drawing left unmodified."
parameters:
  - name: corridorHandle
    type: string
    required: true
    description: Hex handle of one corridor
  - name: baselineName
    type: string
    required: false
    description: Exact baseline name; may be empty when the corridor has one baseline (default "")
  - name: pointCodes
    type: array
    required: false
    description: Point codes to list; empty lists every coded point (default none)
  - name: stations
    type: array
    required: false
    description: Stations to read, in drawing units; when empty, every built corridor station from startStation to endStation is read (default none)
  - name: startStation
    type: double
    required: false
    description: First station of the range; NaN means the baseline start (default NaN)
  - name: endStation
    type: double
    required: false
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
    description: Shape codes to list with includeShapes; empty lists every coded shape (default none)
  - name: stationSnapTolerance
    type: double
    required: false
    description: A listed station this close to a built corridor station is read at that corridor station, in drawing units (default 0.02)
  - name: maxItems
    type: int
    required: false
    description: Maximum points plus shapes listed over all stations, 1 to 20000 (default 5000)
---

## Code Template

```csharp
var corridorHandle = "CORRIDOR_HANDLE";
var baselineName = "";
var pointCodes = new string[] { };
var stations = new double[] { };
var startStation = double.NaN;
var endStation = double.NaN;
var side = "both";
var includeShapes = false;
var shapeCodes = new string[] { };
var stationSnapTolerance = 0.02;
var maxItems = 5000;

pointCodes ??= new string[] { };
shapeCodes ??= new string[] { };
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

var baselineNames = new List<string>();
Baseline baseline = null;
foreach (Baseline candidate in corridor.Baselines)
{
    baselineNames.Add(candidate.Name);
    if (string.IsNullOrWhiteSpace(baselineName) || string.Equals(candidate.Name, baselineName.Trim(), StringComparison.OrdinalIgnoreCase))
        baseline ??= candidate;
}
if (string.IsNullOrWhiteSpace(baselineName) && baselineNames.Count > 1)
    return new { success = false, error = "The corridor has several baselines; give baselineName.", baselines = baselineNames };
if (baseline == null) return new { success = false, error = "No baseline with that name.", baselines = baselineNames };

// GetAppliedAssemblyAtStation needs an exact station of the built corridor.
var built = baseline.SortedStations();
if (built.Length == 0) return new { success = false, error = "The baseline has no built stations; rebuild the corridor first.", corridorOutOfDate = corridor.IsOutOfDate };

var toRead = new List<(double requested, double builtStation)>();
var notBuilt = new List<object>();
if (stations.Length > 0)
{
    foreach (var requested in stations)
    {
        var nearest = built.OrderBy(s => Math.Abs(s - requested)).First();
        if (Math.Abs(nearest - requested) <= stationSnapTolerance) { toRead.Add((requested, nearest)); continue; }
        var index = Array.BinarySearch(built, requested);
        if (index < 0) index = ~index;
        notBuilt.Add(new
        {
            station = requested,
            stationBefore = index > 0 ? Math.Round(built[index - 1], 4) : (double?)null,
            stationAfter = index < built.Length ? Math.Round(built[index], 4) : (double?)null
        });
    }
}
else
{
    var from = double.IsFinite(startStation) ? startStation - stationSnapTolerance : double.NegativeInfinity;
    var to = double.IsFinite(endStation) ? endStation + stationSnapTolerance : double.PositiveInfinity;
    foreach (var s in built) if (s >= from && s <= to) toRead.Add((s, s));
}

Profile profile = null;
try { if (!baseline.ProfileId.IsNull) profile = Transaction.GetObject(baseline.ProfileId, OpenMode.ForRead) as Profile; }
catch (System.Exception) { profile = null; }

var regions = new List<(string name, double start, double end)>();
foreach (BaselineRegion region in baseline.BaselineRegions) regions.Add((region.Name, region.StartStation, region.EndStation));

List<string> Codes(CorridorCodeCollection codes)
{
    var list = new List<string>();
    for (var i = 0; i < codes.Count; i++) list.Add(codes[i]);
    return list;
}
bool Wanted(List<string> codes, string[] filter) =>
    codes.Count > 0 && (filter.Length == 0 || codes.Any(c => filter.Any(f => string.Equals(f, c, StringComparison.OrdinalIgnoreCase))));
bool OnSide(double offset) =>
    sideKey == "both" || (sideKey == "left" ? offset <= 1e-6 : offset >= -1e-6);

var listed = 0;
var cut = false;
bool Room() { if (listed < maxItems) { listed++; return true; } cut = true; return false; }

var rows = new List<object>();
var notApplied = new List<double>();
var codesFound = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
foreach (var item in toRead)
{
    if (cut) break;
    AppliedAssembly applied;
    try { applied = baseline.GetAppliedAssemblyAtStation(item.builtStation); }
    catch (System.ArgumentException) { applied = null; }
    if (applied == null) { notApplied.Add(Math.Round(item.builtStation, 4)); continue; }

    double? profileElevation = null;
    if (profile != null)
    {
        try { profileElevation = Math.Round(profile.ElevationAt(item.builtStation), 4); }
        catch (System.Exception) { profileElevation = null; }
    }

    var points = new List<object>();
    var shapes = new List<object>();
    foreach (AppliedSubassembly sub in applied.GetAppliedSubassemblies())
    {
        foreach (CalculatedPoint point in sub.Points)
        {
            var codes = Codes(point.CorridorCodes);
            foreach (var code in codes) codesFound.Add(code);
            if (!Wanted(codes, pointCodes)) continue;
            var soe = point.StationOffsetElevationToBaseline;
            if (!OnSide(soe.Y) || !Room()) continue;
            points.Add(new
            {
                codes,
                offset = Math.Round(soe.Y, 4),
                elevation = Math.Round(point.XYZ.Z, 4),
                elevationToBaseline = Math.Round(soe.Z, 4)
            });
        }
        if (!includeShapes) continue;
        foreach (CalculatedShape shape in sub.Shapes)
        {
            var codes = Codes(shape.CorridorCodes);
            if (!Wanted(codes, shapeCodes) || !Room()) continue;
            shapes.Add(new { codes, area = Math.Round(shape.Area, 4) });
        }
    }

    var regionName = regions.Where(r => item.builtStation >= r.start - 1e-6 && item.builtStation <= r.end + 1e-6).Select(r => r.name).FirstOrDefault();
    rows.Add(new
    {
        station = Math.Round(item.builtStation, 4),
        requestedStation = Math.Abs(item.requested - item.builtStation) > 1e-9 ? item.requested : (double?)null,
        region = regionName,
        profileElevation,
        points,
        shapes = includeShapes ? shapes : null
    });
}

return new
{
    success = true,
    corridor = corridor.Name,
    corridorOutOfDate = corridor.IsOutOfDate,
    baseline = baseline.Name,
    builtStationRange = new[] { Math.Round(built[0], 4), Math.Round(built[built.Length - 1], 4) },
    stationsRead = rows.Count,
    itemsListed = listed,
    itemLimitReached = cut,
    pointCodes,
    side = sideKey,
    stationsNotBuilt = notBuilt,
    stationsWithoutAssembly = notApplied,
    pointCodesFound = codesFound.OrderBy(c => c, StringComparer.OrdinalIgnoreCase).ToList(),
    rows
};
```

## Usage Notes

- Read-only: it reads the corridor and changes nothing. With `corridorOutOfDate` true the values are not a fresh build, and they are not simply the old one either: in a live test the points of a corridor left out of date by a profile change were already read at the changed profile's elevation. Rebuild first (`rebuild_corridors`); do not judge from the elevations whether a rebuild is needed.
- Stations: give `stations` for chosen stations (each is read at the built corridor station within `stationSnapTolerance`; the others come back in `stationsNotBuilt` with the built stations before and after), or leave it empty to read every built station from `startStation` to `endStation`.
- `offset` is measured from the baseline: negative is left. `elevation` is the drawing elevation of the point; `elevationToBaseline` is relative to the baseline's profile point at that station. `profileElevation` is the baseline profile's elevation there, `null` when the baseline has no profile or the station is outside it. The last built station can lie a fraction of a millimetre past the profile's end (seen with a profile drawn to a rounded end station), so `null` there is normal.
- A point is listed once with all its codes when any of them is in `pointCodes`. `pointCodesFound` names every point code met at the stations read, also those left out by the filter; run once with a short range and no filter to learn the drawing's codes.
- `itemLimitReached: true` means the list was cut at `maxItems`; narrow the range or the codes, then call again for the rest.
- `corridor_applied_section` shows one station in full (links with slope, subassembly names); `corridor_section_check` checks many stations for faults.
