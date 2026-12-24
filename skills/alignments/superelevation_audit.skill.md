---
name: superelevation_audit
category: alignments
description: Read an alignment's superelevation - curves, critical stations and the cross slope of every lane and shoulder - and check transitions against given limits - largest cross slope, flat zones, pavement edge slope relative to the axis, and the resultant slope with a profile
requires_write: false
aliases: ["túlemelés kiolvasása és ellenőrzése", "oldalesés átmenetek kritikus szelvényei", "túlemelés kifuttatás járulékos emelkedő ellenőrzése", "lapos burkolatfelület vízelvezetés eredő esés", "superelevation table and critical stations", "superelevation transition rate and flat spot check", "cross slope of lanes at a station from superelevation"]
workflow_tags: ["audit", "geometry_query", "quality_control"]
tested_civil_version: "2025"
validation_summary: "Live 2025.2.6 on test alignments: slopes, transitions, level stations and limits as expected, eight lanes and shoulders of a divided road, a CSV import; slopes between stations equal to Civil 3D's. Wizard superelevation and axis of rotation unverified live."
parameters:
  - name: alignmentHandle
    type: string
    required: true
    description: Hex handle of the alignment in this drawing
  - name: profileHandle
    type: string
    required: false
    description: Hex handle of a profile on this alignment; adds the resultant of cross slope and longitudinal grade (default none)
  - name: stations
    type: array
    required: false
    accepts_station_key: true
    description: Raw stations at which the cross slopes are read as well, at most 500 (default none)
  - name: startStation
    type: double
    required: false
    accepts_station_key: true
    description: Raw station where the checks start; NaN uses the alignment start (default NaN)
  - name: endStation
    type: double
    required: false
    accepts_station_key: true
    description: Raw station where the checks end; NaN uses the alignment end (default NaN)
  - name: maxCrossSlopePercent
    type: double
    required: false
    description: Largest allowed lane cross slope as a positive percentage; NaN skips the check (default NaN)
  - name: flatCrossSlopePercent
    type: double
    required: false
    description: Lane stretches flatter than this percentage are reported as flat zones; NaN skips the check (default NaN)
  - name: rotatedWidth
    type: double
    required: false
    description: Pavement width between the rotation axis and the edge in drawing units; with it each transition gets the slope of the edge relative to the axis (default NaN)
  - name: minEdgeSlopePercent
    type: double
    required: false
    description: Smallest allowed relative edge slope in percent while the cross slope changes, needs rotatedWidth; NaN skips the check (default NaN)
  - name: maxEdgeSlopePercent
    type: double
    required: false
    description: Largest allowed relative edge slope in percent, needs rotatedWidth; NaN skips the check (default NaN)
  - name: minResultantSlopePercent
    type: double
    required: false
    description: Smallest allowed resultant slope in percent, needs profileHandle; NaN skips the check (default NaN)
  - name: sampleStep
    type: double
    required: false
    description: Station interval of the resultant slope samples, greater than 0; critical stations are always added (default 5)
  - name: detailOffset
    type: int
    required: false
    description: Zero-based position in the critical station, transition and finding lists (default 0)
  - name: limit
    type: int
    required: false
    description: Rows returned per list, 1 to 500 (default 50); the checks always cover the whole range
---

## Code Template

```csharp
var alignmentHandle = "ALIGNMENT_HANDLE";
var profileHandle = "";
var stations = new double[] { };
var startStation = double.NaN;
var endStation = double.NaN;
var maxCrossSlopePercent = double.NaN;
var flatCrossSlopePercent = double.NaN;
var rotatedWidth = double.NaN;
var minEdgeSlopePercent = double.NaN;
var maxEdgeSlopePercent = double.NaN;
var minResultantSlopePercent = double.NaN;
var sampleStep = 5.0;
var detailOffset = 0;
var limit = 50;

const double Same = 1e-6;       // stations, in drawing units
const double SameSlope = 1e-6;  // cross slopes, in percentage points
var culture = System.Globalization.CultureInfo.InvariantCulture;
stations ??= new double[] { };
if (stations.Length > 500 || stations.Any(s => !double.IsFinite(s)))
    return new { success = false, error = "Use at most 500 finite stations." };
if (double.IsInfinity(startStation) || double.IsInfinity(endStation))
    return new { success = false, error = "startStation and endStation must be finite, or NaN for the alignment's own ends." };
bool BadLimit(double value) => double.IsInfinity(value) || value < 0;
if (BadLimit(maxCrossSlopePercent) || BadLimit(flatCrossSlopePercent) || BadLimit(minEdgeSlopePercent)
    || BadLimit(maxEdgeSlopePercent) || BadLimit(minResultantSlopePercent))
    return new { success = false, error = "Give slope limits as nonnegative percentages, or NaN to skip a check." };
if (double.IsInfinity(rotatedWidth) || rotatedWidth <= 0)
    return new { success = false, error = "rotatedWidth must be greater than 0, or NaN." };
if (double.IsNaN(rotatedWidth) && (!double.IsNaN(minEdgeSlopePercent) || !double.IsNaN(maxEdgeSlopePercent)))
    return new { success = false, error = "The edge slope limits need rotatedWidth." };
if (minEdgeSlopePercent > maxEdgeSlopePercent)
    return new { success = false, error = "minEdgeSlopePercent is larger than maxEdgeSlopePercent." };
var hasProfile = !string.IsNullOrWhiteSpace(profileHandle);
if (!hasProfile && !double.IsNaN(minResultantSlopePercent))
    return new { success = false, error = "minResultantSlopePercent needs profileHandle." };
if (!double.IsFinite(sampleStep) || sampleStep <= 0)
    return new { success = false, error = "sampleStep must be greater than 0." };
if (detailOffset < 0 || limit < 1 || limit > 500)
    return new { success = false, error = "Use a nonnegative detailOffset and a limit of 1..500." };

// Host access starts here.
ObjectId Resolve(string text) =>
    long.TryParse((text ?? "").Trim(), System.Globalization.NumberStyles.HexNumber, culture, out var value)
        && value > 0 && Database.TryGetObjectId(new Handle(value), out var id) && !id.IsErased ? id : ObjectId.Null;
var alignmentId = Resolve(alignmentHandle);
if (alignmentId.IsNull || !(Transaction.GetObject(alignmentId, OpenMode.ForRead) is Alignment alignment))
    return new { success = false, error = "Select an alignment by handle in this drawing." };
Profile profile = null;
if (hasProfile)
{
    var profileId = Resolve(profileHandle);
    if (!profileId.IsNull) profile = Transaction.GetObject(profileId, OpenMode.ForRead) as Profile;
    if (profile == null || profile.AlignmentId != alignmentId)
        return new { success = false, error = "Select a profile on the chosen alignment." };
}
if (alignment.SuperelevationType == SuperelevationType.Cant)
    return new { success = false, error = "This is a rail alignment with cant. The recipe reads road superelevation only." };

var first = alignment.StartingStation;
var last = alignment.EndingStation;
var from = double.IsNaN(startStation) ? first : startStation;
var to = double.IsNaN(endStation) ? last : endStation;
if (from < first - Same || to > last + Same || to - from < Same)
    return new { success = false, error = "The station range must lie on the alignment and have a length.",
        alignmentStart = first, alignmentEnd = last };
from = Math.Max(from, first);
to = Math.Min(to, last);

var issues = new List<object>();
var issueCount = 0;
void Issue(string kind, object detail)
{
    issueCount++;
    if (issues.Count < 20) issues.Add(new { kind, detail });
}
var findingCounts = new SortedDictionary<string, int>(StringComparer.Ordinal);
var findings = new List<object>();
var findingTotal = 0;
void Finding(string kind, string segment, double a, double b, object detail)
{
    findingCounts[kind] = findingCounts.TryGetValue(kind, out var seen) ? seen + 1 : 1;
    if (findingTotal++ >= detailOffset && findings.Count < limit)
        findings.Add(new { kind, segment, startKey = Road.StationKey(a), endKey = Road.StationKey(b), length = b - a, detail });
}
foreach (var item in hasProfile ? new Autodesk.Civil.DatabaseServices.Entity[] { alignment, profile } : new Autodesk.Civil.DatabaseServices.Entity[] { alignment })
{
    try
    {
        if (item.IsReferenceObject && (!item.IsReferenceValid || item.IsReferenceStale || !item.IsReferencedSourceExisting))
            Issue("referenceProblem", item.Handle.ToString());
    }
    catch (System.Exception ex) when (ex is not OperationCanceledException) { Issue("referenceRead", ex.GetType().Name); }
}

// Civil measures each slope outward from the axis, so a crowned road is negative on both sides.
var segments = new (string name, bool lane, SuperelevationCrossSegmentType type)[]
{
    ("leftOutsideShoulder", false, SuperelevationCrossSegmentType.LeftOutShoulderCrossSlope),
    ("leftOutsideLane", true, SuperelevationCrossSegmentType.LeftOutLaneCrossSlope),
    ("leftInsideLane", true, SuperelevationCrossSegmentType.LeftInLaneCrossSlope),
    ("leftInsideShoulder", false, SuperelevationCrossSegmentType.LeftInShoulderCrossSlope),
    ("rightInsideShoulder", false, SuperelevationCrossSegmentType.RightInShoulderCrossSlope),
    ("rightInsideLane", true, SuperelevationCrossSegmentType.RightInLaneCrossSlope),
    ("rightOutsideLane", true, SuperelevationCrossSegmentType.RightOutLaneCrossSlope),
    ("rightOutsideShoulder", false, SuperelevationCrossSegmentType.RightOutShoulderCrossSlope)
};

var curves = new List<object>();
try
{
    foreach (SuperelevationCurve curve in alignment.SuperelevationCurves)
        curves.Add(new { name = curve.Name, startKey = Road.StationKey(curve.StartStation), endKey = Road.StationKey(curve.EndStation) });
}
catch (System.Exception ex) when (ex is not OperationCanceledException) { Issue("curveRead", ex.GetType().Name); }

// Critical stations with the slopes at each. For a segment without a slope Civil throws
// InvalidOperationException, or returns 0 at every station (seen on 2025 for lanes never set).
var critical = new List<(double station, string type, string region, string curve, double?[] slopes, List<string> breaks)>();
try
{
    foreach (SuperelevationCriticalStation item in alignment.SuperelevationCriticalStations)
    {
        var station = item.Station;
        if (!double.IsFinite(station)) { Issue("criticalStation", "not a finite station"); continue; }
        var slopes = new double?[segments.Length];
        var breaks = new List<string>();
        for (var i = 0; i < segments.Length; i++)
        {
            try
            {
                var slope = item.GetSlope(segments[i].type) * 100;
                if (double.IsFinite(slope)) slopes[i] = slope;
                else Issue("slopeValue", new { stationKey = Road.StationKey(station), segment = segments[i].name });
            }
            catch (InvalidOperationException) { }
            try { if (slopes[i].HasValue && item.IsGradeBreak(segments[i].type)) breaks.Add(segments[i].name); }
            catch (InvalidOperationException) { }
        }
        string region = null, curveName = null;
        try { region = item.TransitionRegionType.ToString(); }
        catch (System.Exception ex) when (ex is not OperationCanceledException) { }
        try { curveName = item.SuperelevationCurveName; }
        catch (System.Exception ex) when (ex is not OperationCanceledException) { }
        critical.Add((station, item.StationType.ToString(), region, string.IsNullOrWhiteSpace(curveName) ? null : curveName, slopes, breaks));
    }
}
catch (System.Exception ex) when (ex is not OperationCanceledException) { Issue("criticalStationRead", ex.GetType().Name + ": " + ex.Message); }
critical = critical.OrderBy(c => c.station).ToList();
var read = Enumerable.Range(0, segments.Length).Where(i => critical.Any(c => c.slopes[i].HasValue)).ToArray();
var used = read.Where(i => critical.Any(c => Math.Abs(c.slopes[i] ?? 0) > SameSlope)).ToArray();
// Every alignment has a superelevation curve for its bends and the two entries of its ends, with zero slopes, before anything is calculated.
var configured = critical.Any(c => c.slopes.Any(q => Math.Abs(q ?? 0) > SameSlope)
    || (c.type != nameof(SuperelevationCriticalStationType.BeginAlignment) && c.type != nameof(SuperelevationCriticalStationType.EndAlignment)));
var lanes = configured ? used.Where(i => segments[i].lane).ToArray() : new int[] { };

string Display(double raw)
{
    try { return alignment.GetStationStringWithEquations(raw); }
    catch (System.Exception ex) when (ex is not OperationCanceledException) { return null; }
}
double? Native(double raw, int segment)
{
    try
    {
        var value = alignment.GetCrossSlopeAtStation(raw, segments[segment].type, false) * 100;
        return double.IsFinite(value) ? value : null;
    }
    catch (InvalidOperationException) { return null; }
    catch (ArgumentException) { return null; }
}

// Each lane between two neighbouring stations with a set slope. The slope is taken as linear there;
// the midpoint is compared with the slope Civil itself returns.
var transitions = new List<object>();
var transitionTotal = 0;
var midpointsChecked = 0;
var largest = new Dictionary<string, object>();
foreach (var i in lanes)
{
    var name = segments[i].name;
    var points = critical.Where(c => c.slopes[i].HasValue).Select(c => (s: c.station, q: c.slopes[i].Value)).ToList();
    var inRange = points.Where(p => p.s >= from - Same && p.s <= to + Same).ToList();
    // The ends of a requested part usually lie between set stations: their slope is on the line between those.
    foreach (var end in new[] { from, to }.Distinct())
        for (var k = 1; k < points.Count; k++)
        {
            var (before, after) = (points[k - 1], points[k]);
            if (before.s < end - Same && after.s > end + Same)
                inRange.Add((end, before.q + (after.q - before.q) * (end - before.s) / (after.s - before.s)));
        }
    inRange = inRange.OrderBy(p => p.s).ToList();
    if (inRange.Count > 0)
    {
        var top = inRange.OrderByDescending(p => Math.Abs(p.q)).First();
        largest[name] = new { percent = top.q, stationKey = Road.StationKey(top.s) };
    }
    if (points.Count > 0 && (points[0].s > from + Same || points[points.Count - 1].s < to - Same))
        Issue("slopeCoverage", new { segment = name, startKey = Road.StationKey(points[0].s), endKey = Road.StationKey(points[points.Count - 1].s) });
    if (!double.IsNaN(maxCrossSlopePercent))
        foreach (var p in inRange.Where(p => Math.Abs(p.q) > maxCrossSlopePercent + SameSlope))
            Finding("crossSlope", name, p.s, p.s, new { percent = p.q, allowed = maxCrossSlopePercent });

    double? flatFrom = null, flatTo = null;
    var flattest = double.MaxValue;
    void CloseFlat()
    {
        if (flatFrom.HasValue && flatTo.Value - flatFrom.Value > Same)
            Finding("flatZone", name, flatFrom.Value, flatTo.Value, new { flattestPercent = flattest, limit = flatCrossSlopePercent });
        flatFrom = flatTo = null;
        flattest = double.MaxValue;
    }
    for (var k = 1; k < points.Count; k++)
    {
        var a = points[k - 1];
        var b = points[k];
        var length = b.s - a.s;
        // A step at an end of the part belongs to it. A stretch that only touches an end does not.
        if (length <= Same ? b.s < from - Same || a.s > to + Same : b.s <= from + Same || a.s >= to - Same) continue;
        var change = b.q - a.q;
        if (length <= Same)
        {
            if (Math.Abs(change) > SameSlope)
                Finding("slopeJump", name, a.s, b.s, new { fromPercent = a.q, toPercent = b.q });
            continue;
        }
        var middle = (a.s + b.s) / 2;
        var native = Native(middle, i);
        var expected = (a.q + b.q) / 2;
        if (native.HasValue) midpointsChecked++;
        if (!native.HasValue || Math.Abs(native.Value - expected) > 0.001)
            Issue("notLinear", new { segment = name, stationKey = Road.StationKey(middle), linearPercent = expected, civilPercent = native });

        double? zero = Math.Abs(change) > SameSlope && a.q * b.q <= 0 ? a.s + length * a.q / (a.q - b.q) : (double?)null;
        if (Math.Abs(change) > SameSlope)
        {
            double? edge = double.IsNaN(rotatedWidth) ? (double?)null : Math.Abs(change) * rotatedWidth / length;
            if (transitionTotal++ >= detailOffset && transitions.Count < limit)
                transitions.Add(new { segment = name, startKey = Road.StationKey(a.s), endKey = Road.StationKey(b.s), length,
                    fromPercent = a.q, toPercent = b.q, edgeSlopePercent = edge,
                    zeroKey = zero.HasValue ? Road.StationKey(zero.Value) : null });
            if (edge < minEdgeSlopePercent - SameSlope)
                Finding("edgeSlopeLow", name, a.s, b.s, new { edgeSlopePercent = edge, allowed = minEdgeSlopePercent });
            if (edge > maxEdgeSlopePercent + SameSlope)
                Finding("edgeSlopeHigh", name, a.s, b.s, new { edgeSlopePercent = edge, allowed = maxEdgeSlopePercent });
        }
        if (double.IsNaN(flatCrossSlopePercent)) continue;
        // Part of this stretch where the slope lies strictly between -limit and +limit.
        double lower = 0, upper = 1;
        if (Math.Abs(change) <= SameSlope)
        {
            if (Math.Abs(a.q) >= flatCrossSlopePercent - SameSlope) lower = 2;
        }
        else
        {
            var t1 = (-flatCrossSlopePercent - a.q) / change;
            var t2 = (flatCrossSlopePercent - a.q) / change;
            lower = Math.Max(0, Math.Min(t1, t2));
            upper = Math.Min(1, Math.Max(t1, t2));
        }
        var zoneFrom = Math.Max(from, a.s + lower * length);
        var zoneTo = Math.Min(to, a.s + upper * length);
        if (lower >= upper || zoneTo - zoneFrom <= Same) { CloseFlat(); continue; }
        if (flatTo.HasValue && zoneFrom - flatTo.Value > Same) CloseFlat();
        flatFrom ??= zoneFrom;
        flatTo = zoneTo;
        double SlopeAt(double s) => a.q + change * (s - a.s) / length;
        var least = zero.HasValue && zero.Value >= zoneFrom && zero.Value <= zoneTo ? 0
            : Math.Min(Math.Abs(SlopeAt(zoneFrom)), Math.Abs(SlopeAt(zoneTo)));
        flattest = Math.Min(flattest, least);
    }
    CloseFlat();
}

// Resultant of the lane's cross slope and the profile grade, sampled.
object resultant = null;
if (profile != null && lanes.Length > 0)
{
    var sampleFrom = Math.Max(from, profile.StartingStation);
    var sampleTo = Math.Min(to, profile.EndingStation);
    if (sampleTo - sampleFrom <= Same) Issue("profileRange", "The profile does not cover the checked range.");
    else
    {
        if (sampleFrom > from + Same || sampleTo < to - Same)
            Issue("profileRange", new { startKey = Road.StationKey(sampleFrom), endKey = Road.StationKey(sampleTo) });
        double[] grid;
        try { grid = Road.StationRange(sampleFrom, sampleTo, sampleStep, 20000); }
        catch (ArgumentException ex) { return new { success = false, error = "Resultant slope samples: " + ex.Message }; }
        var samples = new SortedSet<double>(grid);
        samples.UnionWith(critical.Select(c => c.station).Where(s => s >= sampleFrom && s <= sampleTo));
        var lowest = new Dictionary<string, object>();
        var unread = 0;
        foreach (var i in lanes)
        {
            (double value, double station, double cross, double grade)? minimum = null, zoneMinimum = null;
            double zoneStart = 0, zoneEnd = 0;
            void CloseZone()
            {
                if (zoneMinimum.HasValue)
                    Finding("resultantSlope", segments[i].name, zoneStart, zoneEnd, new { lowestPercent = zoneMinimum.Value.value,
                        lowestKey = Road.StationKey(zoneMinimum.Value.station), crossPercent = zoneMinimum.Value.cross,
                        gradePercent = zoneMinimum.Value.grade, allowed = minResultantSlopePercent });
                zoneMinimum = null;
            }
            foreach (var s in samples)
            {
                var cross = Native(s, i);
                double? grade = null;
                try { grade = profile.GradeAt(s) * 100; }
                catch (System.Exception ex) when (ex is not OperationCanceledException) { }
                if (!cross.HasValue || !grade.HasValue || !double.IsFinite(grade.Value)) { unread++; CloseZone(); continue; }
                var value = Math.Sqrt(cross.Value * cross.Value + grade.Value * grade.Value);
                var sample = (value, s, cross.Value, grade.Value);
                if (!minimum.HasValue || value < minimum.Value.value) minimum = sample;
                if (!(value < minResultantSlopePercent - SameSlope)) { CloseZone(); continue; }
                if (!zoneMinimum.HasValue) { zoneStart = s; zoneMinimum = sample; }
                else if (value < zoneMinimum.Value.value) zoneMinimum = sample;
                zoneEnd = s;
            }
            CloseZone();
            if (minimum.HasValue)
                lowest[segments[i].name] = new { percent = minimum.Value.value, stationKey = Road.StationKey(minimum.Value.station),
                    crossPercent = minimum.Value.cross, gradePercent = minimum.Value.grade };
        }
        if (unread > 0) Issue("resultantSamples", new { unread });
        resultant = new { samplesPerLane = samples.Count, sampleStep, lowest };
    }
}

var requested = new List<object>();
foreach (var s in stations)
{
    var onAxis = s >= first && s <= last;
    if (!onAxis) Issue("outsideAlignment", Road.StationKey(s));
    requested.Add(new { stationKey = Road.StationKey(s), display = onAxis ? Display(s) : null,
        slopes = used.Select(i => onAxis ? Native(s, i) : null).ToArray() });
}

var checks = new List<string>();
if (!double.IsNaN(maxCrossSlopePercent)) checks.Add("crossSlope");
if (!double.IsNaN(flatCrossSlopePercent)) checks.Add("flatZone");
if (!double.IsNaN(minEdgeSlopePercent) || !double.IsNaN(maxEdgeSlopePercent)) checks.Add("edgeSlope");
if (!double.IsNaN(minResultantSlopePercent)) checks.Add("resultantSlope");
var status = !configured ? "noSuperelevation" : lanes.Length == 0 ? "noLaneSlopes" : issueCount > 0 ? "partial" : findingTotal > 0 ? "findings"
    : checks.Count > 0 ? "withinLimits" : "inspection";
var pageSize = Math.Max(critical.Count, Math.Max(transitionTotal, findingTotal));
return new
{
    success = true, status, superelevationConfigured = configured, checks, findingCounts, issueCount,
    drawing = new { databaseFilename = Database.Filename, fingerprintGuid = Database.FingerprintGuid,
        storage = DrawingFile == null ? "active" : "saved", units = CivilDoc.Settings.DrawingSettings.UnitZoneSettings.DrawingUnits.ToString() },
    alignment = new { handle = alignment.Handle.ToString(), name = alignment.Name, startKey = Road.StationKey(first), endKey = Road.StationKey(last),
        stationEquations = alignment.StationEquations.Count },
    profile = profile == null ? null : new { handle = profile.Handle.ToString(), name = profile.Name },
    checkedRange = new { startKey = Road.StationKey(from), endKey = Road.StationKey(to) },
    slopeDefinition = "percent, measured outward from the axis; negative falls away from the axis",
    curveCount = curves.Count, curves = curves.Take(limit).ToList(),
    segmentColumns = used.Select(i => segments[i].name).ToArray(),
    zeroSegments = read.Except(used).Select(i => segments[i].name).ToArray(),
    criticalTotal = critical.Count,
    criticalStations = critical.Skip(detailOffset).Take(limit).Select(c => new { stationKey = Road.StationKey(c.station), display = Display(c.station),
        c.type, c.region, c.curve, slopes = used.Select(i => c.slopes[i]).ToArray(), gradeBreaks = c.breaks.Count > 0 ? c.breaks : null }).ToList(),
    transitionTotal, transitions, midpointsChecked, largestLaneSlopes = largest, resultant, requested,
    findingTotal, findings, issues,
    detailOffset, limit, nextOffset = detailOffset < pageSize - limit ? detailOffset + limit : (int?)null
};
```

## Usage Notes

- Take the handles from `list_alignments` and `list_profiles`. Without limits the recipe only reads (`status: "inspection"`); it has no built-in design values, so take the limits from the project's own standard. `withinLimits` covers only the checks listed in `checks`.
- Slopes are percentages measured outward from the axis: a crowned road is negative on both sides, and in a superelevated curve the outer lane becomes positive. `slopes` follows the order of `segmentColumns`. A `null` slope means that Civil 3D has no value set for that lane or shoulder at that critical station.
- Civil 3D returns 0 at every critical station for a lane or shoulder whose slope was never set, for example the inside lanes of an undivided road. Such segments are named in `zeroSegments` only: they have no column and no check covers them. If the road does have that lane, its superelevation is missing.
- An entry at the start or end of the alignment that was not filled in keeps slope 0, and Civil 3D interpolates from it to the next critical station. A `flatZone` at the very start or end usually comes from that.
- `transitions` lists every stretch where a lane's cross slope changes; `zeroKey` is the station where the lane is level in it. With `rotatedWidth`, `edgeSlopePercent` is the change of cross slope times that width over the length: the slope of the pavement edge relative to the rotation axis. Give the width that really turns; lane widening inside the transition is not considered.
- A `flatZone` is a stretch where the lane's cross slope is between plus and minus the limit, usually around the point where the outer lane passes zero. Water may stand there when the longitudinal grade is small too: give `profileHandle` and `minResultantSlopePercent` to check both together. The resultant is sampled at `sampleStep` and at the critical stations, so a low point between two samples can be missed; use a smaller step in a sag.
- With `startStation` and `endStation`, the largest cross slope is also checked at the two ends of that part, not only at the critical stations inside it.
- The checks cover lanes, not shoulders. Between two set slopes the cross slope is taken as linear, without smoothing curves, and compared with Civil 3D's own value at the midpoint; a difference is reported as the issue `notLinear`. `status: "partial"` means that something could not be read or did not agree: read `issues` before using the findings.
- This is the superelevation stored on the alignment. A corridor follows it only where its subassemblies use it. Measure the built pavement with `road_section`, and rebuild the corridor after a change of superelevation.
- `noSuperelevation` (`superelevationConfigured: false`) means that no superelevation was calculated or entered for the alignment, so nothing was checked. Civil 3D lists a curve and the two ends with zero slopes even then. `noLaneSlopes` means that critical stations exist, but none has a lane slope other than 0. Rail alignments with cant are refused.
