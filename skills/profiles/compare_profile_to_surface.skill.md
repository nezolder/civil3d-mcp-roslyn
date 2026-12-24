---
name: compare_profile_to_surface
category: profiles
description: Compare a design profile with a TIN surface or a ground profile along its alignment and report the fill and cut stretches, where they change, the largest height differences and the parts without ground data
requires_write: false
aliases: ["hossz-szelvény és terep összevetése", "tervezett pályaszint és terep magasságkülönbsége", "töltés és bevágás szakaszai a tengely mentén", "compare design profile with existing ground", "cut and fill ranges along the profile", "where does the design profile meet the terrain", "profile to surface height difference"]
workflow_tags: ["geometry_query", "quality_control"]
tested_civil_version: "2025"
validation_summary: "Live 2025 on 310517e: rows against a sloped TIN plane agreed with calculated heights within 1 mm, stretches add up to the length, a sampled ground profile within 5 cm. Offline: offsets, crossings, gaps in the ground. Project surfaces unverified."
parameters:
  - name: profileHandle
    type: string
    required: true
    description: Hex handle of the profile to compare, normally the design profile
  - name: surfaceHandle
    type: string
    required: false
    description: Hex handle of a non-volume TIN surface to compare with. Supply this or groundProfileHandle.
  - name: groundProfileHandle
    type: string
    required: false
    description: Hex handle of a second profile of the same alignment to compare with, for example the sampled ground profile
  - name: offsets
    type: array
    required: false
    description: Plan offsets at which the surface is read, left negative, right positive, up to 20. The design height stays the axis height (default centerline only). Not used with groundProfileHandle.
  - name: designShift
    type: double
    required: false
    description: Height added to the profile before comparing, for example minus the pavement thickness to compare the formation level (default 0.0)
  - name: startStation
    type: double
    required: false
    accepts_station_key: true
    description: Raw start of the compared range (default the start of the profile)
  - name: endStation
    type: double
    required: false
    accepts_station_key: true
    description: Raw end of the compared range (default the end of the profile)
  - name: step
    type: double
    required: false
    description: Largest distance between compared stations in drawing units; PVIs and the ends, high and low points of vertical curves are always added (default 10.0)
  - name: levelTolerance
    type: double
    required: false
    description: A difference up to this counts as level, neither fill nor cut, in drawing units (default 0.001)
  - name: view
    type: string
    required: false
    description: runs (default) for the fill, cut, level and noGround stretches, or rows for every compared station
  - name: rowOffset
    type: int
    required: false
    description: Zero-based position in the selected view (default 0)
  - name: limit
    type: int
    required: false
    description: Runs or rows to return, 1 to 1000 (default 50). The totals cover the whole range.
---

## Code Template

```csharp
var profileHandle = "PROFILE_HANDLE";
var surfaceHandle = "";
var groundProfileHandle = "";
var offsets = new double[] { };
var designShift = 0.0;
var startStation = double.NaN;
var endStation = double.NaN;
var step = 10.0;
var levelTolerance = 0.001;
var view = "runs";
var rowOffset = 0;
var limit = 50;

var culture = System.Globalization.CultureInfo.InvariantCulture;
view = (view ?? "").Trim().ToLowerInvariant();
if (view != "runs" && view != "rows") return new { success = false, error = "Use runs or rows." };
if (rowOffset < 0 || limit < 1 || limit > 1000) return new { success = false, error = "Use a nonnegative rowOffset and a limit of 1..1000." };
if (!double.IsFinite(designShift) || !double.IsFinite(step) || step <= 0 || !double.IsFinite(levelTolerance) || levelTolerance < 0
    || double.IsInfinity(startStation) || double.IsInfinity(endStation))
    return new { success = false, error = "Use finite values, a positive step and a nonnegative levelTolerance." };
offsets ??= new double[] { };
if (offsets.Length > 20 || offsets.Any(o => !double.IsFinite(o)) || offsets.Distinct().Count() != offsets.Length)
    return new { success = false, error = "Supply at most 20 distinct finite offsets." };
var bySurface = !string.IsNullOrWhiteSpace(surfaceHandle);
if (bySurface == !string.IsNullOrWhiteSpace(groundProfileHandle))
    return new { success = false, error = "Supply either surfaceHandle or groundProfileHandle." };
if (!bySurface && offsets.Any(o => o != 0))
    return new { success = false, error = "A ground profile holds heights on the axis only. Use surfaceHandle for offsets." };
if (offsets.Length == 0) offsets = new[] { 0.0 };

// Host access starts here.
object Resolve(string text) =>
    long.TryParse((text ?? "").Trim(), System.Globalization.NumberStyles.HexNumber, culture, out var value)
        && value > 0 && Database.TryGetObjectId(new Handle(value), out var id) && !id.IsErased ? Transaction.GetObject(id, OpenMode.ForRead) : null;
if (!(Resolve(profileHandle) is Profile design))
    return new { success = false, error = "profileHandle does not resolve to a profile in this drawing." };
if (design.AlignmentId.IsNull || !(Transaction.GetObject(design.AlignmentId, OpenMode.ForRead) is Alignment axis))
    return new { success = false, error = "The alignment of the profile is unavailable." };
TinSurface tin = null;
Profile ground = null;
if (bySurface)
{
    tin = Resolve(surfaceHandle) as TinSurface;
    if (tin == null || tin is TinVolumeSurface)
        return new { success = false, error = "surfaceHandle does not resolve to a non-volume TIN surface in this drawing." };
}
else
{
    ground = Resolve(groundProfileHandle) as Profile;
    if (ground == null || ground.AlignmentId != design.AlignmentId || ground.ObjectId == design.ObjectId)
        return new { success = false, error = "groundProfileHandle must be another profile of the same alignment.", alignmentHandle = axis.Handle.ToString() };
}

var sourceWarnings = new List<object>();
void Source(Autodesk.Civil.DatabaseServices.Entity obj, bool outOfDate)
{
    if (outOfDate) sourceWarnings.Add(new { handle = obj.Handle.ToString(), kind = "outOfDate" });
    try
    {
        if (obj.IsReferenceObject && (!obj.IsReferenceValid || obj.IsReferenceStale || !obj.IsReferencedSourceExisting))
            sourceWarnings.Add(new { handle = obj.Handle.ToString(), kind = "referenceProblem" });
    }
    catch (System.Exception ex) when (ex is not OperationCanceledException)
    { sourceWarnings.Add(new { handle = obj.Handle.ToString(), kind = "stateUnknown" }); }
}
Source(axis, false);
Source(design, false);
if (tin != null) Source(tin, tin.IsOutOfDate);
if (ground != null) Source(ground, false);

var lo = Math.Max(design.StartingStation, axis.StartingStation);
var hi = Math.Min(design.EndingStation, axis.EndingStation);
if (!double.IsNaN(startStation)) lo = Math.Max(lo, startStation);
if (!double.IsNaN(endStation)) hi = Math.Min(hi, endStation);
if (!double.IsFinite(lo) || !double.IsFinite(hi) || hi <= lo)
    return new { success = false, error = "The requested range does not overlap the profile.",
        profileStartKey = Road.StationKey(design.StartingStation), profileEndKey = Road.StationKey(design.EndingStation) };

// The grid, and every station where one of the two lines can bend or turn.
var controls = new SortedSet<double>();
try { controls.UnionWith(Road.StationRange(lo, hi, step, 20000)); }
catch (ArgumentException ex) { return new { success = false, error = ex.Message }; }
var controlErrors = 0;
void AddControls(Profile profile)
{
    var pvis = profile.PVIs;
    for (var i = 0; i < pvis.Count; i++)
    {
        try
        {
            var pvi = pvis[i];
            var extra = new List<double> { pvi.RawStation };
            if (pvi.VerticalCurve is ProfileParabolaSymmetric curve)
                extra.AddRange(new[] { curve.StartStation, curve.EndStation, curve.HighLowPointStation });
            else if (pvi.VerticalCurve is ProfileEntity other) extra.AddRange(new[] { other.StartStation, other.EndStation });
            controls.UnionWith(extra.Where(s => double.IsFinite(s) && s >= lo && s <= hi));
        }
        catch (System.Exception ex) when (ex is not OperationCanceledException) { controlErrors++; }
    }
}
AddControls(design);
if (ground != null) AddControls(ground);
if ((long)controls.Count * offsets.Length > 50000)
    return new { success = false, error = "Too many stations. Use a larger step, fewer offsets or a shorter range.", stations = controls.Count, offsets = offsets.Length };

var readErrors = 0;
double? DesignAt(double station)
{
    try
    {
        var z = design.ElevationAt(station) + designShift;
        return double.IsFinite(z) ? z : (double?)null;
    }
    catch (System.Exception ex) when (ex is not OperationCanceledException) { readErrors++; return null; }
}
double? GroundAt(double station, double offset)
{
    try
    {
        double z;
        if (ground != null)
        {
            if (station < ground.StartingStation || station > ground.EndingStation) return null;
            z = ground.ElevationAt(station);
        }
        else
        {
            double x = 0, y = 0;
            axis.PointLocation(station, offset, ref x, ref y);
            z = tin.FindElevationAtXY(x, y);
        }
        return double.IsFinite(z) ? z : (double?)null;
    }
    catch (Autodesk.Civil.PointNotOnEntityException) { return null; }
    catch (System.Exception ex) when (ex is not OperationCanceledException) { readErrors++; return null; }
}
string Kind(double? difference) => !difference.HasValue ? "noGround" : Math.Abs(difference.Value) <= levelTolerance ? "level" : difference.Value > 0 ? "fill" : "cut";
string Display(double station)
{
    try { return axis.GetStationStringWithEquations(station); }
    catch (System.Exception ex) when (ex is not OperationCanceledException) { return null; }
}
// Where the difference changes sign between two compared stations. Null when the ground ends in between.
double? Crossing(double a, double fa, double b, double offset)
{
    for (var i = 0; i < 60 && b - a > 1e-4; i++)
    {
        var mid = a + (b - a) / 2;
        var difference = DesignAt(mid) - GroundAt(mid, offset);
        if (!difference.HasValue) return null;
        if (difference.Value == 0) return mid;
        if (difference.Value > 0 == fa > 0) a = mid; else b = mid;
    }
    return a + (b - a) / 2;
}

double? Rounded(double? value) => value.HasValue ? Math.Round(value.Value, 4) : (double?)null;
var delivered = new List<object>();
var total = 0;
var totals = new List<object>();
var crossingTotal = 0;
void Deliver(Func<object> make)
{
    if (total >= rowOffset && delivered.Count < limit) delivered.Add(make());
    total++;
}
foreach (var offset in offsets)
{
    var samples = controls.Select(s =>
    {
        double? top = DesignAt(s), bottom = GroundAt(s, offset);
        return (station: s, design: top, ground: bottom, difference: top - bottom);
    }).ToList();
    if (view == "rows")
        foreach (var s in samples)
            Deliver(() => new { offset, stationKey = Road.StationKey(s.station), display = Display(s.station),
                design = Rounded(s.design), ground = Rounded(s.ground), difference = Rounded(s.difference), kind = Kind(s.difference) });

    var lengths = new Dictionary<string, double> { ["fill"] = 0, ["cut"] = 0, ["level"] = 0, ["noGround"] = 0 };
    var areas = new Dictionary<string, double> { ["fill"] = 0, ["cut"] = 0, ["level"] = 0 };
    (double value, double station)? highest = null, lowest = null;
    var crossings = 0;
    double unassigned = 0;
    double? entry = null;
    for (var first = 0; first < samples.Count;)
    {
        var kind = Kind(samples[first].difference);
        var last = first;
        while (last + 1 < samples.Count && Kind(samples[last + 1].difference) == kind) last++;
        var from = entry ?? samples[first].station;
        var to = samples[last].station;
        double? exit = null;
        if (last + 1 < samples.Count)
        {
            var next = Kind(samples[last + 1].difference);
            if ((kind == "fill" && next == "cut") || (kind == "cut" && next == "fill"))
                exit = Crossing(samples[last].station, samples[last].difference.Value, samples[last + 1].station, offset);
            if (exit.HasValue) { to = exit.Value; crossings++; }
            else unassigned += samples[last + 1].station - samples[last].station;
        }
        double area = 0;
        (double value, double station)? extreme = null;
        if (kind != "noGround")
        {
            // Trapezoids between compared stations; the difference is zero at a crossing.
            if (entry.HasValue) area += samples[first].difference.Value * (samples[first].station - from) / 2;
            for (var i = first; i <= last; i++)
            {
                var value = samples[i].difference.Value;
                if (!extreme.HasValue || Math.Abs(value) > Math.Abs(extreme.Value.value)) extreme = (value, samples[i].station);
                if (i > first) area += (value + samples[i - 1].difference.Value) * (samples[i].station - samples[i - 1].station) / 2;
                if (!highest.HasValue || value > highest.Value.value) highest = (value, samples[i].station);
                if (!lowest.HasValue || value < lowest.Value.value) lowest = (value, samples[i].station);
            }
            if (exit.HasValue) area += samples[last].difference.Value * (exit.Value - samples[last].station) / 2;
            areas[kind] += area;
        }
        lengths[kind] += to - from;
        if (view == "runs")
        {
            var stations = last - first + 1;
            var startsAtCrossing = entry.HasValue;
            Deliver(() => new
            {
                offset, kind, fromKey = Road.StationKey(from), toKey = Road.StationKey(to), from = Display(from), to = Display(to),
                length = Math.Round(to - from, 3), startsAtCrossing, endsAtCrossing = exit.HasValue, stations,
                largest = Rounded(extreme?.value), largestAtKey = extreme.HasValue ? Road.StationKey(extreme.Value.station) : null,
                area = kind == "noGround" ? (double?)null : Math.Round(area, 3)
            });
        }
        entry = exit;
        first = last + 1;
    }
    crossingTotal += crossings;
    totals.Add(new
    {
        offset, comparedStations = samples.Count, withoutGround = samples.Count(s => !s.ground.HasValue), crossings,
        highest = Rounded(highest?.value), highestAtKey = highest.HasValue ? Road.StationKey(highest.Value.station) : null,
        lowest = Rounded(lowest?.value), lowestAtKey = lowest.HasValue ? Road.StationKey(lowest.Value.station) : null,
        fillLength = Math.Round(lengths["fill"], 3), cutLength = Math.Round(lengths["cut"], 3),
        levelLength = Math.Round(lengths["level"], 3), noGroundLength = Math.Round(lengths["noGround"], 3),
        betweenRunsLength = Math.Round(unassigned, 3),
        fillArea = Math.Round(areas["fill"], 3), cutArea = Math.Round(areas["cut"], 3)
    });
}
return new
{
    success = true,
    status = readErrors > 0 || controlErrors > 0 ? "partial" : sourceWarnings.Count > 0 ? "sourceWarning" : "complete",
    differenceDefinition = "profile + designShift - ground; positive is fill, negative is cut",
    drawing = new { databaseFilename = Database.Filename, fingerprintGuid = Database.FingerprintGuid,
        storage = DrawingFile == null ? "active" : "saved", units = CivilDoc.Settings.DrawingSettings.UnitZoneSettings.DrawingUnits.ToString() },
    alignment = new { handle = axis.Handle.ToString(), name = axis.Name, stationEquations = axis.StationEquations.Count },
    profile = new { handle = design.Handle.ToString(), name = design.Name, type = design.ProfileType.ToString() },
    ground = bySurface
        ? new { handle = tin.Handle.ToString(), name = tin.Name, type = "TinSurface" }
        : new { handle = ground.Handle.ToString(), name = ground.Name, type = "Profile" },
    sourceWarnings, readErrors, controlErrors, designShift, levelTolerance, step,
    fromKey = Road.StationKey(lo), toKey = Road.StationKey(hi), crossingTotal, totals,
    view, total, rowOffset, delivered = delivered.Count,
    nextRowOffset = rowOffset < total - delivered.Count ? rowOffset + delivered.Count : (int?)null,
    runs = view == "runs" ? delivered : null, rows = view == "rows" ? delivered : null
};
```

## Usage Notes

- Find the handles with `list_profiles` and `list_surfaces`. A difference is the profile height plus `designShift` minus the ground at the same raw station: positive is fill (the design is above the ground), negative is cut.
- Compared stations are a grid of `step`, both range ends, all PVIs of the profile (and of a ground profile), and the start, end and high or low point of symmetric vertical curves. Between them nothing is read, apart from the crossings: a TIN can be higher or lower between two stations. Use a smaller `step` for rough ground, or the sampled ground profile, whose PVIs are the bends of the terrain line.
- A run ends where the kind changes. From fill to cut or back the crossing is located to 0.0001 drawing units and both runs meet there. Next to a `level` or `noGround` run each run ends at its own last compared station; the length in between is `betweenRunsLength` in the totals. `noGround` means outside the TIN, in a hole of it, or outside the ground profile. It is never taken as zero.
- `area` is the signed longitudinal area between the two lines (difference times length, trapezoids between compared stations). It shows where fill and cut balance along the axis. It is not a volume: use `surface_volume`, `bounded_volumes` or `material_quantity_report` for earthworks.
- With `offsets` the surface is read beside the axis while the design height stays the axis height, without crossfall. For real edge heights use `corridor_points_by_code`, or `road_samples` for several surfaces in one table.
- `status: "sourceWarning"` names a stale reference or an out-of-date surface; `partial` counts heights that could not be read for another reason. Stations are raw; `display`, `from` and `to` show the label with station equations.
- The query changes nothing. It cannot judge gradients, sight distances or the design itself; `profile_design_check` compares a profile with the intended PVIs.
