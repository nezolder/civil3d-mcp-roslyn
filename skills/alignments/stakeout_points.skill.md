---
name: stakeout_points
category: alignments
description: List setting-out points along an alignment, or along a corridor feature line of its baseline - points at set intervals per tangent, curve, spiral and vertical curve, plus horizontal, vertical and superelevation key points, with number, station, key point name, X, Y and elevation
requires_write: false
aliases: ["kitűzési pontlista nyomvonalból", "kitűzési koordinátajegyzék szelvényenként", "setting-out point list along an alignment", "stakeout coordinates at station interval with key points", "nyomtervvonal kitűzési pontjai", "corridor feature line stakeout points with breaks", "főpontok és lépésközös pontok koordinátái"]
workflow_tags: ["geometry_query", "coordinate_conversion"]
tested_civil_version: "2025"
validation_summary: "Live 2025 on be07ea8 (smoke drawing): centreline with profile, a test curve and corridor ETW both sides matched independent reads within 1 mm. Later fixes (MidCurve name, profile end, interval origin) offline only. Superelevation untested."
parameters:
  - name: alignmentName
    type: string
    required: true
    description: Exact alignment name; with featureCode it must be the alignment of the corridor baseline
  - name: profileName
    type: string
    required: false
    description: Profile of that alignment for elevations and vertical key points; empty gives no elevations in alignment mode (default "")
  - name: corridorHandle
    type: string
    required: false
    description: Hex handle of the corridor; needed with featureCode (default "")
  - name: baselineName
    type: string
    required: false
    description: Baseline name when several baselines of the corridor follow the alignment (default "")
  - name: featureCode
    type: string
    required: false
    description: Corridor feature line code (point code) to set out instead of the alignment itself; empty sets out the alignment (default "")
  - name: side
    type: string
    required: false
    description: For featureCode - both, left (offset below 0) or right (offset above 0) (default "both")
  - name: tangentInterval
    type: double
    required: false
    description: Interval on tangents in drawing units; 0 lists no interval points there (default 20)
  - name: curveInterval
    type: double
    required: false
    description: Interval on circular curves; 0 lists no interval points there (default 10)
  - name: spiralInterval
    type: double
    required: false
    description: Interval on spirals; 0 lists no interval points there (default 10)
  - name: verticalCurveInterval
    type: double
    required: false
    description: Extra interval inside vertical curves of the profile; 0 adds none (default 0)
  - name: roundStations
    type: bool
    required: false
    description: Interval points on round stations (multiples of the interval); false counts from the start of each element (default true)
  - name: includeHorizontalKeyPoints
    type: bool
    required: false
    description: Add the alignment geometry points (start, end, tangent-curve, curve-spiral and so on) (default true)
  - name: includeVerticalKeyPoints
    type: bool
    required: false
    description: Add PVIs, vertical curve start and end and the high or low point of each curve, when a profile is given (default true)
  - name: includeSuperelevationPoints
    type: bool
    required: false
    description: Add the superelevation critical stations of the alignment; none is not an error (default true)
  - name: startStation
    type: double
    required: false
    accepts_station_key: true
    description: First station; NaN means the alignment start (default NaN)
  - name: endStation
    type: double
    required: false
    accepts_station_key: true
    description: Last station; NaN means the alignment end (default NaN)
  - name: firstNumber
    type: int
    required: false
    description: Number of the first point (default 1)
  - name: view
    type: string
    required: false
    description: rows (default), csv for one comma-separated text with a header line, or file to store the rows as a result file
  - name: maxPoints
    type: int
    required: false
    description: Maximum points listed, 1 to 20000 (default 2000)
---

## Code Template

```csharp
var alignmentName = "";
var profileName = "";
var corridorHandle = "";
var baselineName = "";
var featureCode = "";
var side = "both";
var tangentInterval = 20.0;
var curveInterval = 10.0;
var spiralInterval = 10.0;
var verticalCurveInterval = 0.0;
var roundStations = true;
var includeHorizontalKeyPoints = true;
var includeVerticalKeyPoints = true;
var includeSuperelevationPoints = true;
var startStation = double.NaN;
var endStation = double.NaN;
var firstNumber = 1;
var view = "rows";
var maxPoints = 2000;

var inv = System.Globalization.CultureInfo.InvariantCulture;
view = (view ?? "").Trim().ToLowerInvariant();
if (view != "rows" && view != "csv" && view != "file") return new { success = false, error = "view must be rows, csv or file." };
if (view == "file" && !ResultFilesEnabled) return new { success = false, error = "Result files are disabled. Use rows or csv." };
if (maxPoints < 1 || maxPoints > 20000) return new { success = false, error = "maxPoints must be between 1 and 20000." };
foreach (var interval in new[] { tangentInterval, curveInterval, spiralInterval, verticalCurveInterval })
    if (!double.IsFinite(interval) || interval < 0) return new { success = false, error = "Intervals must be finite and not negative; 0 means none." };
if (double.IsInfinity(startStation) || double.IsInfinity(endStation)) return new { success = false, error = "Station bounds must be finite when set." };
var sideKey = (side ?? "").Trim().ToLowerInvariant();
if (sideKey != "both" && sideKey != "left" && sideKey != "right") return new { success = false, error = "side must be both, left or right." };
var featureMode = !string.IsNullOrWhiteSpace(featureCode);
if (string.IsNullOrWhiteSpace(alignmentName)) return new { success = false, error = "alignmentName is required." };

// The alignment, by exact name first.
var alignmentMatches = new List<Alignment>();
foreach (ObjectId id in CivilDoc.GetAlignmentIds())
{
    var candidate = Transaction.GetObject(id, OpenMode.ForRead) as Alignment;
    if (candidate != null && string.Equals(candidate.Name, alignmentName, StringComparison.OrdinalIgnoreCase)) alignmentMatches.Add(candidate);
}
if (alignmentMatches.Count > 1 && alignmentMatches.Any(a => a.Name == alignmentName)) alignmentMatches.RemoveAll(a => a.Name != alignmentName);
if (alignmentMatches.Count != 1)
    return new { success = false, error = alignmentMatches.Count == 0 ? "Alignment not found." : "Ambiguous alignment name.",
        candidates = alignmentMatches.Take(10).Select(a => new { name = a.Name, handle = a.Handle.ToString() }).ToList() };
var alignment = alignmentMatches[0];
var from = Math.Max(alignment.StartingStation, double.IsNaN(startStation) ? double.NegativeInfinity : startStation);
var to = Math.Min(alignment.EndingStation, double.IsNaN(endStation) ? double.PositiveInfinity : endStation);
if (from > to) return new { success = false, error = "The station range lies outside the alignment.",
    alignmentStart = alignment.StartingStation, alignmentEnd = alignment.EndingStation };

Profile profile = null;
if (!string.IsNullOrWhiteSpace(profileName))
{
    var profiles = new List<Profile>();
    foreach (ObjectId id in alignment.GetProfileIds())
        if (Transaction.GetObject(id, OpenMode.ForRead) is Profile p && string.Equals(p.Name, profileName, StringComparison.OrdinalIgnoreCase)) profiles.Add(p);
    if (profiles.Count > 1 && profiles.Any(p => p.Name == profileName)) profiles.RemoveAll(p => p.Name != profileName);
    if (profiles.Count != 1) return new { success = false, error = profiles.Count == 0 ? "Profile not found on this alignment." : "Ambiguous profile name." };
    profile = profiles[0];
}

// Stations with their key point names. Keys are rounded to a micrometre so that
// the same station from two sources becomes one point.
var keyNames = new SortedDictionary<long, List<string>>();
var stationOf = new Dictionary<long, double>();
long Key(double s) => (long)Math.Round(s * 1e6);
void AddStation(double s, string name)
{
    if (!double.IsFinite(s) || s < from - 1e-6 || s > to + 1e-6) return;
    s = Math.Min(Math.Max(s, from), to);
    var key = Key(s);
    if (!keyNames.TryGetValue(key, out var names)) { names = new List<string>(); keyNames[key] = names; stationOf[key] = s; }
    if (!string.IsNullOrEmpty(name) && !names.Contains(name)) names.Add(name);
}
// Interval points between start and end (the element clipped to the range). Without
// roundStations they count from the element's own start (origin), also when the
// range cuts the element, so that overlapping requests give the same stations.
void AddIntervals(double origin, double start, double end, double interval)
{
    if (interval <= 0 || end <= start) return;
    var first = roundStations
        ? Math.Ceiling((start - 1e-9) / interval) * interval
        : origin + Math.Ceiling((start - origin - 1e-9) / interval) * interval;
    for (var k = 0; keyNames.Count <= 200000; k++)
    {
        var s = first + k * interval;
        if (s >= end - 1e-6) break;
        if (s > start + 1e-6) AddStation(s, "");
    }
}

AddStation(from, from <= alignment.StartingStation + 1e-6 ? "BegOfAlign" : "RangeStart");
AddStation(to, to >= alignment.EndingStation - 1e-6 ? "EndOfAlign" : "RangeEnd");
var notes = new List<string>();

// Interval points per horizontal element.
var elementCount = 0;
var arcMiddles = new List<double>();
foreach (AlignmentEntity entity in alignment.Entities)
{
    for (var i = 0; i < entity.SubEntityCount; i++)
    {
        var sub = entity[i];
        if (sub.SubEntityType == AlignmentSubEntityType.Arc) arcMiddles.Add((sub.StartStation + sub.EndStation) / 2);
        var interval = sub.SubEntityType == AlignmentSubEntityType.Arc ? curveInterval
            : sub.SubEntityType == AlignmentSubEntityType.Spiral ? spiralInterval : tangentInterval;
        AddIntervals(sub.StartStation, Math.Max(sub.StartStation, from), Math.Min(sub.EndStation, to), interval);
        elementCount++;
    }
}

// A PI of a curve lies off the alignment: it is listed with its own coordinates
// (alignment mode only), not as a point on the alignment at the PI station.
var corners = new List<(double station, string name, double x, double y)>();
// Civil 3D 2025 also reports geometry point types that have no name in the API
// (seen live: 285 at the middle of a circular curve).
string PointName(AlignmentGeometryPointStationType type, double s)
{
    if (Enum.IsDefined(typeof(AlignmentGeometryPointStationType), type)) return type.ToString();
    if (arcMiddles.Any(m => Math.Abs(m - s) <= 1e-3)) return "MidCurve";
    return "GeometryPoint" + ((int)type).ToString(inv);
}
bool IsCorner(AlignmentGeometryPointStationType type) =>
    type == AlignmentGeometryPointStationType.PI || type == AlignmentGeometryPointStationType.CPI || type == AlignmentGeometryPointStationType.SPI;
if (includeHorizontalKeyPoints)
{
    foreach (var station in alignment.GetStationSet(StationTypes.GeometryPoint))
        if (!IsCorner(station.GeometryStationType)) AddStation(station.RawStation, PointName(station.GeometryStationType, station.RawStation));
    if (!featureMode)
        foreach (var station in alignment.GetStationSet(StationTypes.PIPoint))
        {
            if (station.RawStation < from - 1e-6 || station.RawStation > to + 1e-6) continue;
            // An angle point without a curve is on the alignment and already listed.
            double ax = 0, ay = 0;
            alignment.PointLocation(station.RawStation, 0, ref ax, ref ay);
            if (Math.Abs(ax - station.Location.X) <= 1e-3 && Math.Abs(ay - station.Location.Y) <= 1e-3) continue;
            corners.Add((station.RawStation, PointName(station.GeometryStationType, station.RawStation), station.Location.X, station.Location.Y));
        }
}

var superelevationCount = 0;
if (includeSuperelevationPoints)
{
    try
    {
        foreach (var station in alignment.GetStationSet(StationTypes.SuperTransPoint))
        {
            AddStation(station.RawStation, "SE " + PointName(station.GeometryStationType, station.RawStation));
            superelevationCount++;
        }
    }
    catch (System.Exception ex) when (ex is not OperationCanceledException)
    {
        notes.Add("Superelevation stations could not be read: " + ex.Message);
    }
}

var verticalCurveCount = 0;
if (profile != null)
{
    foreach (ProfileEntity entity in profile.Entities)
    {
        if (entity.EntityType == ProfileEntityType.Tangent || entity.EntityType == ProfileEntityType.None) continue;
        verticalCurveCount++;
        AddIntervals(entity.StartStation, Math.Max(entity.StartStation, from), Math.Min(entity.EndStation, to), verticalCurveInterval);
        if (!includeVerticalKeyPoints) continue;
        AddStation(entity.StartStation, "BVC");
        AddStation(entity.EndStation, "EVC");
        double highLow = double.NaN;
        VerticalCurveType? curveType = null;
        if (entity is ProfileParabolaSymmetric parabola) { highLow = parabola.HighLowPointStation; curveType = parabola.CurveType; }
        else if (entity is ProfileCircular circular) { highLow = circular.HighLowPointStation; curveType = circular.CurveType; }
        if (curveType != null && highLow > entity.StartStation + 1e-6 && highLow < entity.EndStation - 1e-6)
            AddStation(highLow, curveType == VerticalCurveType.Crest ? "HighPoint" : "LowPoint");
    }
    if (includeVerticalKeyPoints)
        foreach (ProfilePVI pvi in profile.PVIs) AddStation(pvi.RawStation, "PVI");
}

// Feature line mode: the pieces of one code along the baseline, split at real gaps.
Baseline baseline = null;
var pieces = new List<List<(double station, double offset, double z, Point3d xyz, bool isBreak)>>();
var pieceStations = new List<double[]>();
var builtStations = new double[0];
var regions = new List<(double start, double end)>();
if (featureMode)
{
    Corridor corridor = null;
    if (long.TryParse((corridorHandle ?? "").Trim(), System.Globalization.NumberStyles.HexNumber, inv, out var handleValue)
        && handleValue > 0 && Database.TryGetObjectId(new Handle(handleValue), out var corridorId) && !corridorId.IsErased)
        corridor = Transaction.GetObject(corridorId, OpenMode.ForRead) as Corridor;
    if (corridor == null) return new { success = false, error = "featureCode needs corridorHandle of a corridor in this drawing." };
    var baselines = corridor.Baselines.Cast<Baseline>()
        .Where(b => b.AlignmentId == alignment.ObjectId
            && (string.IsNullOrWhiteSpace(baselineName) || string.Equals(b.Name, baselineName.Trim(), StringComparison.OrdinalIgnoreCase)))
        .ToList();
    if (baselines.Count != 1)
        return new { success = false,
            error = baselines.Count == 0 ? "No baseline of this corridor follows the alignment." : "Several baselines follow the alignment. Name one in baselineName.",
            baselines = corridor.Baselines.Cast<Baseline>().Select(b => b.Name).ToList() };
    baseline = baselines[0];
    try
    {
        builtStations = corridor.IsReferenceObject
            ? baseline.BaselineRegions.Cast<BaselineRegion>().SelectMany(r => r.AppliedAssemblies.Stations()).ToArray()
            : baseline.SortedStations();
    }
    catch (System.Exception ex) when (ex is not OperationCanceledException)
    {
        return new { success = false, error = "Cannot read the built corridor stations.", readError = ex.Message };
    }
    Array.Sort(builtStations);
    regions = baseline.BaselineRegions.Cast<BaselineRegion>().Select(r => (r.StartStation, r.EndStation)).ToList();
    var codeFound = false;
    foreach (FeatureLineCollection collection in baseline.MainBaselineFeatureLines.FeatureLineCollectionMap)
    {
        foreach (CorridorFeatureLine line in collection)
        {
            if (!string.Equals(line.CodeName, featureCode.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
            codeFound = true;
            var points = new List<(double station, double offset, double z, Point3d xyz, bool isBreak)>();
            foreach (FeatureLinePoint point in line.FeatureLinePoints)
                points.Add((point.Station, point.Offset, point.XYZ.Z, point.XYZ, point.IsBreak));
            points.Sort((a, b) => a.station.CompareTo(b.station));
            if (points.Count > 0) pieces.Add(points);
        }
    }
    pieceStations = pieces.Select(piece => piece.Select(point => point.station).ToArray()).ToList();
    if (!codeFound)
        return new { success = false, error = "The baseline has no feature line with this code.",
            codes = baseline.MainBaselineFeatureLines.CodeNames().Take(50).ToList(), corridorOutOfDate = corridor.IsOutOfDate };
    if (corridor.IsOutOfDate) notes.Add("The corridor is out of date: the feature line is not a fresh build.");
    var offsetNames = baseline.BaselineRegions.Cast<BaselineRegion>().SelectMany(r => r.OffsetBaselines.Cast<OffsetBaseline>()).Select(o => o.Name).Distinct().ToList();
    if (offsetNames.Count > 0) notes.Add("Not listed: feature lines of the offset baselines " + string.Join(", ", offsetNames) + ". This list holds those of the main baseline only.");
}

// A gap between two neighbouring feature line points is real when the first one
// is marked as a break, when a built corridor station lies between them, or when
// no region holds both. Otherwise the two are joined by a straight chord.
bool Joined(double a, double b, bool isBreak)
{
    if (isBreak) return false;
    var i = Array.BinarySearch(builtStations, a + 1e-6);
    if (i < 0) i = ~i;
    if (i < builtStations.Length && builtStations[i] < b - 1e-6) return false;
    return regions.Any(r => r.start - 1e-6 <= a && b <= r.end + 1e-6);
}

var rows = new List<Dictionary<string, object>>();
var number = firstNumber;
var truncated = false;
var outsideFeatureLine = 0;
var gapsSkipped = 0;
double? Elevation(double s)
{
    if (profile == null) return null;
    // A profile drawn to a rounded end can stop a fraction of a millimetre short of
    // the alignment (seen live: 0.5 mm); within 1 mm its end elevation is used.
    if (s < profile.StartingStation && profile.StartingStation - s <= 1e-3) s = profile.StartingStation;
    if (s > profile.EndingStation && s - profile.EndingStation <= 1e-3) s = profile.EndingStation;
    try { return profile.ElevationAt(s); }
    catch (System.Exception ex) when (ex is not OperationCanceledException) { return null; }
}
// Points on the alignment and corner PIs, in station order; a corner after the
// point on the alignment at the same station.
var entries = keyNames.Select(pair => (station: stationOf[pair.Key], name: string.Join("; ", pair.Value), corner: false, cx: 0.0, cy: 0.0))
    .Concat(corners.Select(c => (station: c.station, name: c.name, corner: true, cx: c.x, cy: c.y)))
    .OrderBy(e => e.station).ThenBy(e => e.corner).ToList();
foreach (var entry in entries)
{
    if (rows.Count >= maxPoints) { truncated = true; break; }
    var station = entry.station;
    var name = entry.name;
    string stationText = null;
    try { stationText = alignment.GetStationStringWithEquations(station); } catch (System.Exception ex) when (ex is not OperationCanceledException) { }
    if (!featureMode)
    {
        double x = entry.cx, y = entry.cy;
        if (!entry.corner) alignment.PointLocation(station, 0, ref x, ref y);
        rows.Add(new Dictionary<string, object> { ["number"] = number++, ["station"] = station, ["stationText"] = stationText,
            ["name"] = name, ["onAlignment"] = !entry.corner, ["x"] = x, ["y"] = y, ["z"] = entry.corner ? null : Elevation(station) });
        continue;
    }
    var found = false;
    for (var p = 0; p < pieces.Count && !truncated; p++)
    {
        var points = pieces[p];
        var stations = pieceStations[p];
        // The last point at or before the station.
        var i = Array.BinarySearch(stations, station + 1e-6);
        i = (i < 0 ? ~i : i + 1) - 1;
        if (i < 0) continue;
        var a = points[i];
        double offset, z, x, y;
        if (Math.Abs(a.station - station) <= 1e-6) { offset = a.offset; z = a.z; x = a.xyz.X; y = a.xyz.Y; }
        else
        {
            if (i + 1 >= points.Count) continue;
            var b = points[i + 1];
            if (!Joined(a.station, b.station, a.isBreak)) { gapsSkipped++; continue; }
            // Between two corridor stations the feature line is a chord: offset and
            // elevation are interpolated, the place comes from the baseline alignment.
            var t = (station - a.station) / (b.station - a.station);
            offset = a.offset + t * (b.offset - a.offset);
            z = a.z + t * (b.z - a.z);
            x = 0; y = 0;
            alignment.PointLocation(station, offset, ref x, ref y);
        }
        if (sideKey == "left" && offset > 1e-6 || sideKey == "right" && offset < -1e-6) continue;
        found = true;
        if (rows.Count >= maxPoints) { truncated = true; break; }
        rows.Add(new Dictionary<string, object> { ["number"] = number++, ["station"] = station, ["stationText"] = stationText,
            ["name"] = name, ["offset"] = offset, ["x"] = x, ["y"] = y, ["z"] = z, ["piece"] = p });
    }
    if (!found) outsideFeatureLine++;
    if (truncated) break;
}

string F(object value) => value switch
{
    null => "",
    double d => d.ToString("0.####", inv),
    bool b => b ? "true" : "false",
    int n => n.ToString(inv),
    string s => s.Contains(',') || s.Contains('"') ? "\"" + s.Replace("\"", "\"\"") + "\"" : s,
    _ => Convert.ToString(value, inv)
};
var columns = featureMode
    ? new[] { "number", "station", "stationText", "name", "offset", "x", "y", "z", "piece" }
    : new[] { "number", "station", "stationText", "name", "onAlignment", "x", "y", "z" };
object listing = rows;
if (view == "csv")
    listing = string.Join("\n", new[] { string.Join(",", columns) }.Concat(rows.Select(r => string.Join(",", columns.Select(c => F(r[c]))))));
else if (view == "file")
    listing = SaveTable("stakeout-points", rows);

return new
{
    success = true,
    status = truncated ? "truncated" : "complete",
    alignment = new { name = alignment.Name, handle = alignment.Handle.ToString(), start = alignment.StartingStation, end = alignment.EndingStation },
    profile = profile == null ? null : new { name = profile.Name, handle = profile.Handle.ToString() },
    mode = featureMode ? "featureLine" : "alignment",
    measuredAlong = featureMode
        ? "stations and offsets along the baseline alignment " + alignment.Name + ", not along the feature line itself"
        : "points on the alignment, offset 0",
    featureLine = featureMode ? new { code = featureCode.Trim(), baseline = baseline.Name, pieces = pieces.Count, side = sideKey } : null,
    range = new { from, to },
    horizontalElements = elementCount, superelevationStations = superelevationCount, verticalCurves = verticalCurveCount,
    cornerPoints = corners.Count, stationsConsidered = keyNames.Count, points = rows.Count, truncated,
    stationsWithoutFeatureLine = featureMode ? (int?)outsideFeatureLine : null,
    gapsSkipped = featureMode ? (int?)gapsSkipped : null,
    notes,
    columns,
    rows = listing
};
```

## Usage Notes

- Read-only: it reads the alignment, the profile and the corridor and changes nothing.
- Interval points come per horizontal element: `tangentInterval` on tangents, `curveInterval` on circular curves, `spiralInterval` on spirals; `verticalCurveInterval` adds points inside vertical curves. With `roundStations` they sit on multiples of the interval, otherwise they count from the start of each element, also when `startStation` cuts into the element. Office intervals belong to the caller, not to this recipe.
- Key point names are Civil 3D's own: horizontal geometry points by their type (`BegOfAlign`, `TanCurve`, `CurveSpiral`, `PI` and so on; a type without a name in the API is `MidCurve` at the middle of a circular curve, otherwise `GeometryPoint` with its number), superelevation critical stations with `SE` in front, and `PVI`, `BVC`, `EVC`, `HighPoint` or `LowPoint` from the profile. Several names at one station are joined with `; `. An alignment without superelevation has no `SE` points; that is not an error.
- Alignment mode lists points on the alignment itself (offset 0). Elevations come from `profileName`; without a profile `z` is empty, and so it is at a station more than 1 mm outside the profile. A profile that ends up to 1 mm short of the alignment (a rounded end station) gives its end elevation there.
- The PI of a curve lies off the alignment. In alignment mode it is a row of its own with `onAlignment: false`, its station (the PI station Civil 3D reports) and its own X and Y, and no elevation; it is not repeated as a point on the alignment. An angle point without a curve is on the alignment and is listed only there. Feature line mode leaves PIs out.
- Feature line mode (`featureCode` with `corridorHandle`) lists, at the same stations, the points of that corridor feature line of the baseline that follows the alignment. Station and offset are measured along the baseline alignment, not the feature line; when the baseline is itself an edge (for example a junction return), the values are not those of the road centreline. `measuredAlong` says which alignment it is.
- Between two built corridor stations the feature line is a straight chord, so offset and elevation are interpolated linearly by station and the place is computed from the baseline alignment at that offset. On a curve the chord lies inside the arc by about c²/8R; use a denser corridor frequency where that matters.
- One code can make several pieces (left and right, or interrupted). A gap is taken as real when the point before it is marked as a break, when a built corridor station without a point lies between the two points, or when no region holds both. Stations in a gap are not listed (`stationsWithoutFeatureLine`, `gapsSkipped`), so no invented line fills it. `piece` tells the pieces apart; `side` keeps one side.
- With `corridorOutOfDate` in `notes` rebuild first (`rebuild_corridors`) and read again.
- `view: "csv"` returns one text with a header line, decimal points and commas; `view: "file"` stores the rows as a result file. Check `truncated` and raise `maxPoints` or narrow the range when it is true.
- Cross-check: `station_offset` converts one station and offset; `corridor_points_by_code` lists the built corridor points by code; `alignment_geometry_audit` checks the horizontal geometry.
