---
name: road_samples
category: alignments
description: Sample a batch of alignment stations, offsets or XY points together with profile heights and TIN surfaces, resolving repeated station numbers and reporting per-source coverage
requires_write: false
aliases: ["kötegelt szelvény külpont terep és pályaszint", "több szelvény magasság és koordináta keresztszelvényi pontok", "hibaszelvény ismétlődő szelvényszám feloldása", "station equation back and ahead ambiguous chainage", "batch XY station offset elevation on terrain profile and surfaces", "surface levels along alignment at interval", "szelvényenkénti magasságmérés tengelyben és mindkét oldalon", "terrain and profile levels on a station grid"]
workflow_tags: ["geometry_query", "coordinate_conversion", "quality_control"]
tested_civil_version: "2025"
validation_summary: "Offline only. Civil 3D 2025 compilation. Generated station equation checks and synthetic projection, range, profile, TIN and missing-value tests. Native projections, references, equation labels and levels unverified."
parameters:
  - name: alignmentHandle
    type: string
    required: true
    description: Hex handle in this drawing
  - name: profileHandle
    type: string
    required: false
    description: Optional hex handle for profile elevation and native grade along this axis
  - name: surfaceHandles
    type: array
    required: false
    description: Ordered non-volume TIN handles for Z at each XY. Differences are relative to the first TIN.
  - name: stations
    type: array
    required: false
    accepts_station_key: true
    description: Explicit raw stations. Supply only one of stations, reportedStations, samplePoints or a startStation/endStation/step range.
  - name: reportedStations
    type: array
    required: false
    description: Numeric stations after equations, before display rounding. Ambiguous values return candidate raw stations only.
  - name: samplePoints
    type: array
    required: false
    description: XY coordinates to project with native StationOffset. A projection does not prove a unique branch.
  - name: startStation
    type: double
    required: false
    accepts_station_key: true
    description: Raw range start, requires endStation and step
  - name: endStation
    type: double
    required: false
    accepts_station_key: true
    description: Raw range end included once
  - name: step
    type: double
    required: false
    description: Positive interval in drawing units for range mode
  - name: offsets
    type: array
    required: false
    description: One row per offset at each requested station, left negative, right positive. Default centerline. Omit for samplePoints.
  - name: view
    type: string
    required: false
    description: table (default), issues for incomplete rows, summary for coverage and extremes, or archive for the full measurement table with resultRef
  - name: rowOffset
    type: int
    required: false
    description: Zero-based position in the selected view (default 0)
  - name: limit
    type: int
    required: false
    description: Rows to return in table or issues, 1 to 1000 (default 50). Totals cover the whole request.
---

## Code Template

```csharp
var alignmentHandle = "ALIGNMENT_HANDLE";
var profileHandle = "";
var surfaceHandles = new string[] { };
var stations = new double[] { };
var reportedStations = new double[] { };
var samplePoints = new (double x, double y)[] { };
var startStation = double.NaN;
var endStation = double.NaN;
var step = double.NaN;
var offsets = new double[] { };
var view = "table";
var rowOffset = 0;
var limit = 50;

var culture = System.Globalization.CultureInfo.InvariantCulture;
view = (view ?? "").Trim().ToLowerInvariant();
var archive = view == "archive";
if (archive && !ResultFilesEnabled) return new { success = false, error = "Result files are disabled. Use table, issues or summary." };
if (archive && rowOffset != 0) return new { success = false, error = "Archive covers the full input. Omit rowOffset and page with resultRef." };
if (rowOffset < 0 || limit < 1 || limit > 1000 || (view != "table" && view != "issues" && view != "summary" && !archive))
    return new { success = false, error = "Use table, issues, summary or archive, a nonnegative rowOffset and limit of 1..1000." };
var grid = !double.IsNaN(startStation) || !double.IsNaN(endStation) || !double.IsNaN(step);
var xy = samplePoints.Length > 0;
var labels = reportedStations.Length > 0;
if (new[] { xy, labels, grid, stations.Length > 0 }.Count(x => x) != 1 || (xy && offsets.Length > 0))
    return new { success = false, error = "Choose one of stations, reportedStations, startStation/endStation/step or samplePoints. Omit offsets with samplePoints." };
if (samplePoints.Any(p => !double.IsFinite(p.x) || !double.IsFinite(p.y))
    || stations.Concat(reportedStations).Concat(offsets).Any(x => !double.IsFinite(x)))
    return new { success = false, error = "Use finite coordinates, stations and offsets." };
if (offsets.Length == 0) offsets = new[] { 0.0 };
if (grid)
{
    try { stations = Road.StationRange(startStation, endStation, step, 50000); }
    catch (ArgumentException ex) { return new { success = false, error = ex.Message }; }
}
var n = xy ? samplePoints.Length : labels ? reportedStations.Length : stations.Length;
var hasProfile = !string.IsNullOrWhiteSpace(profileHandle);
var maxRows = 50000 / (1 + surfaceHandles.Length + (hasProfile ? 2 : 0));
if (n > maxRows / offsets.Length)
    return new { success = false, error = "Split the request into fewer station/offset rows or sources.", maxRows };
var count = n * offsets.Length;

// Host access starts here.
ObjectId Resolve(string text)
{
    if (long.TryParse((text ?? "").Trim(), System.Globalization.NumberStyles.HexNumber, culture, out var value)
        && value > 0 && Database.TryGetObjectId(new Handle(value), out var id) && !id.IsErased) return id;
    return ObjectId.Null;
}
var axisId = Resolve(alignmentHandle);
if (axisId.IsNull || !(Transaction.GetObject(axisId, OpenMode.ForRead) is Alignment axis))
    return new { success = false, error = "Select an alignment by handle in this drawing." };
Profile profile = null;
if (hasProfile)
{
    var profileId = Resolve(profileHandle);
    if (!profileId.IsNull) profile = Transaction.GetObject(profileId, OpenMode.ForRead) as Profile;
    if (profile == null || profile.AlignmentId != axisId)
        return new { success = false, error = "Select a profile on the chosen alignment.", alignmentHandle = axis.Handle.ToString() };
}
var tins = new List<TinSurface>();
var unique = new HashSet<ObjectId>();
foreach (var handle in surfaceHandles)
{
    var id = Resolve(handle);
    if (id.IsNull || !unique.Add(id) || !(Transaction.GetObject(id, OpenMode.ForRead) is TinSurface tin) || tin is TinVolumeSurface)
        return new { success = false, error = "Supply distinct non-volume TIN surface handles.", handle };
    tins.Add(tin);
}
var sourceWarnings = new List<object>();
object Source(Autodesk.Civil.DatabaseServices.Entity obj)
{
    var handle = obj.Handle.ToString();
    var reference = obj.IsReferenceObject;
    try
    {
        if (reference && (!obj.IsReferenceValid || obj.IsReferenceStale || !obj.IsReferencedSourceExisting))
            sourceWarnings.Add(new { handle, kind = "referenceProblem" });
        if (obj is TinSurface tin && tin.IsOutOfDate)
            sourceWarnings.Add(new { handle, kind = "outOfDate" });
    }
    catch (System.Exception ex) when (ex is not OperationCanceledException)
    { sourceWarnings.Add(new { handle, kind = "stateUnknown" }); }
    return new { handle, name = obj.Name, reference };
}
var axisInfo = Source(axis);
var profileInfo = hasProfile ? Source(profile) : null;
var surfaceInfo = tins.Select(t => Source(t)).ToList();
var from = axis.StartingStation;
var to = axis.EndingStation;
if (!double.IsFinite(from) || !double.IsFinite(to) || to < from)
    return new { success = false, error = "The alignment has no valid raw station range." };
var eqs = new List<(double raw, double before, double after, bool increasing)>();
var eqCount = axis.StationEquations.Count;
Civil3DMcpPlugin.AlignmentStationing scale = null;
if (labels)
{
    try
    {
        for (var k = 0; k < eqCount; k++)
        {
            var eq = axis.StationEquations[k];
            if (eq.EquationType != StationEquationType.Increasing && eq.EquationType != StationEquationType.Decreasing)
                throw new InvalidOperationException();
            eqs.Add((eq.RawStationBack, eq.StationBack, eq.StationAhead, eq.EquationType == StationEquationType.Increasing));
        }
        scale = Road.Stationing(from, to, axis.EndingStationWithEquations, eqs);
    }
    catch (System.Exception ex) when (ex is not OperationCanceledException)
    { return new { success = false, error = "Cannot establish the station equations. Inspect the alignment or supply raw stations.", eqCount }; }
}

var columns = new List<string> { "index", "stationKey", "display", "offset", "x", "y" };
if (labels) columns.AddRange(new[] { "reportedKey", "candidateKeys" });
var columnStart = columns.Count;
if (hasProfile) columns.AddRange(new[] { "axisProfileZ", "gradeRaw" });
foreach (var tin in tins) columns.Add("z:" + tin.Handle);
foreach (var tin in tins.Skip(1)) columns.Add("delta:" + tin.Handle + "-" + tins[0].Handle);
var valueCount = columns.Count - columnStart;
columns.Add("issues");
var minima = new (double value, int i)[valueCount];
var maxima = new (double value, int i)[valueCount];
var available = new int[valueCount];
var issueCounts = new Dictionary<string, int>();
var observedRows = 0;
var complete = 0;
var eligible = 0;
var rowsWithXY = 0;
var rowsOnAlignment = 0;

// Enumerate once. The archive writes each measurement before the next request.
IEnumerable<List<object>> Measure()
{
    for (var request = 0; request < n; request++)
    {
        double? raw = null, projectedOffset = null, profileZ = null, grade = null;
        string display = null;
        string[] candidates = null;
        var common = new List<string>();
        if (xy)
        {
            try
            {
                double s = double.NaN, d = double.NaN;
                axis.StationOffset(samplePoints[request].x, samplePoints[request].y, ref s, ref d);
                if (!double.IsFinite(s) || !double.IsFinite(d)) common.Add("invalidProjection");
                else { raw = s; projectedOffset = d; }
            }
            catch (Autodesk.Civil.PointNotOnEntityException) { common.Add("outsideAlignment"); }
            catch (System.Exception ex) when (ex is not OperationCanceledException) { common.Add("projectionError"); }
        }
        else if (labels)
        {
            try
            {
                var possible = scale.RawCandidates(reportedStations[request]);
                if (possible.Count == 1) raw = possible[0];
                else
                {
                    common.Add(possible.Count == 0 ? "noStation" : "ambiguousStation");
                    candidates = possible.Select(s => Road.StationKey(s)).ToArray();
                }
            }
            catch (ArithmeticException) { common.Add("unresolvedStation"); }
        }
        else raw = stations[request];

        bool onAxis = raw.HasValue && raw.Value >= from && raw.Value <= to;
        if (raw.HasValue && !onAxis) common.Add("outsideAlignment");
        if (onAxis)
        {
            try
            {
                display = axis.GetStationStringWithEquations(raw.Value);
                if (string.IsNullOrWhiteSpace(display)) common.Add("noDisplay");
            }
            catch (System.Exception ex) when (ex is not OperationCanceledException) { common.Add("noDisplay"); }
            if (hasProfile)
            {
                if (raw.Value < profile.StartingStation || raw.Value > profile.EndingStation) common.Add("outsideProfile");
                else
                {
                    try
                    {
                        var z = profile.ElevationAt(raw.Value);
                        if (double.IsFinite(z)) profileZ = z;
                        else common.Add("invalidProfileZ");
                    }
                    catch (System.Exception ex) when (ex is not OperationCanceledException) { common.Add("profileError"); }
                    try
                    {
                        var g = profile.GradeAt(raw.Value);
                        if (double.IsFinite(g)) grade = g;
                        else common.Add("invalidGrade");
                    }
                    catch (System.Exception ex) when (ex is not OperationCanceledException) { common.Add("gradeError"); }
                }
            }
        }

        for (var j = 0; j < offsets.Length; j++)
        {
            var index = request * offsets.Length + j;
            var issues = new List<string>(common);
            var offset = xy ? projectedOffset : offsets[j];
            double? x = null, y = null;
            if (onAxis) rowsOnAlignment++;
            if (xy) { x = samplePoints[request].x; y = samplePoints[request].y; }
            else if (onAxis)
            {
                try
                {
                    double east = double.NaN, north = double.NaN;
                    axis.PointLocation(raw.Value, offset.Value, ref east, ref north);
                    if (double.IsFinite(east) && double.IsFinite(north)) { x = east; y = north; }
                    else issues.Add("invalidXY");
                }
                catch (Autodesk.Civil.PointNotOnEntityException) { issues.Add("outsideOffset"); }
                catch (System.Exception ex) when (ex is not OperationCanceledException) { issues.Add("xyError"); }
            }
            var values = new double?[valueCount];
            var zStart = hasProfile ? 2 : 0;
            if (hasProfile) { values[0] = profileZ; values[1] = grade; }
            if (x.HasValue && y.HasValue)
            {
                rowsWithXY++;
                for (var k = 0; k < tins.Count; k++)
                {
                    var tin = tins[k];
                    try
                    {
                        var z = tin.FindElevationAtXY(x.Value, y.Value);
                        if (!double.IsFinite(z)) { issues.Add("invalidZ:" + tin.Handle); continue; }
                        values[zStart + k] = z;
                        if (k > 0 && values[zStart].HasValue)
                        {
                            var delta = z - values[zStart].Value;
                            if (double.IsFinite(delta)) values[zStart + tins.Count + k - 1] = delta;
                            else issues.Add("invalidDelta:" + tin.Handle);
                        }
                    }
                    catch (Autodesk.Civil.PointNotOnEntityException) { issues.Add("outsideTIN:" + tin.Handle); }
                    catch (System.Exception ex) when (ex is not OperationCanceledException) { issues.Add("tinError:" + tin.Handle); }
                }
            }
            for (var k = 0; k < values.Length; k++)
            {
                if (!values[k].HasValue) continue;
                var z = values[k].Value;
                if (available[k] == 0 || z < minima[k].value) minima[k] = (z, index);
                if (available[k] == 0 || z > maxima[k].value) maxima[k] = (z, index);
                available[k]++;
            }
            observedRows++;
            if (issues.Count == 0) complete++;
            foreach (var issue in issues) issueCounts[issue] = issueCounts.TryGetValue(issue, out var seen) ? seen + 1 : 1;
            if (view == "summary" || (view == "issues" && issues.Count == 0)) continue;
            var position = eligible++;
            if (!archive && (position < rowOffset || position - rowOffset >= limit)) continue;
            var row = new List<object> { index, raw.HasValue ? Road.StationKey(raw.Value) : null, display, offset, x, y };
            if (labels) { row.Add(Road.StationKey(reportedStations[request])); row.Add(candidates); }
            foreach (var z in values) row.Add(z);
            row.Add(issues.Count > 0 ? issues : null);
            yield return row;
        }
    }
}
var rows = new List<List<object>>();
Dictionary<string, object> snapshot = null;
if (archive)
{
    var records = Measure().Select(row => columns.Select((name, i) => (name, i))
        .ToDictionary(field => field.name, field => row[field.i]));
    snapshot = SaveTable("road-samples", records, compact: true);
}
else rows.AddRange(Measure());
var statistics = Enumerable.Range(0, valueCount).Select(k => new
{
    column = columns[columnStart + k], valid = available[k], missing = observedRows - available[k],
    min = available[k] > 0 ? (double?)minima[k].value : null, minRow = available[k] > 0 ? (int?)minima[k].i : null,
    max = available[k] > 0 ? (double?)maxima[k].value : null, maxRow = available[k] > 0 ? (int?)maxima[k].i : null
}).ToList();
return new
{
    success = true, status = complete != count ? "partial" : sourceWarnings.Count > 0 ? "sourceWarning" : "complete",
    drawing = new { databaseFilename = Database.Filename, fingerprintGuid = Database.FingerprintGuid,
        storage = DrawingFile == null ? "active" : "saved", units = CivilDoc.Settings.DrawingSettings.UnitZoneSettings.DrawingUnits.ToString() },
    alignment = axisInfo, profile = profileInfo, surfaces = surfaceInfo, sourceWarnings, stationEquationCount = eqCount,
    mode = xy ? "nativeProjection" : labels ? "reportedStations" : grid ? "range" : "rawStations",
    inputCount = n, totalRows = count, observedRows, rowsOnAlignment, rowsWithXY, completeRows = complete, issueCounts, statistics,
    view, archive = snapshot, eligible, rowOffset, rowsDelivered = rows.Count,
    rowsComplete = !archive || observedRows == count && (bool)snapshot["complete"],
    nextRowOffset = !archive && rowOffset < eligible - limit ? rowOffset + limit : (int?)null,
    columns = view == "summary" || archive ? null : columns, rows
};
```

## Usage Notes

- `view: "archive"` streams the request once to a named-column table before the inline `limit`, with no `rowOffset`. Use `civil3d_skills` action `result` with `archive.resultRef`. Filter by `stationKey`, `offset` or `issues` and select the needed columns. Check `archive.complete`, stored `archive.rows` and `observedRows` against `totalRows`. If a storage limit stopped the scan, statistics cover the measured prefix. The archive preserves incomplete observations too.
- Supply handles from the same drawing. Read `sourceWarnings` even when point coverage is complete. These are geometric samples. Use `road_section` for actual built corridor geometry.
- Inputs are in drawing coordinates and units. A raw range includes its exact end, including a shorter last interval. The output follows input order, then offset order, retaining duplicates. A regular start/end/step needs no expanded station list. The budget of 50,000 covers one alignment, two profile fields when requested, and each TIN per row.
- `reportedStations` takes numeric engineering station values after equations, before display formatting. For 1+234.50 use 1234.5 if the station interval is 1000. Incoming and outgoing station numbers can name the same physical station. `ambiguousStation` returns the possible raw keys for a repeated value. A gap has no candidates. Use raw `stations` when the branch is known. Display rounding can hide further ambiguity.
- `samplePoints` reports the native station/offset projection, which need not be unique near crossing or doubling alignments. Surface elevations use the original XY even when projection fails. Conversely, an unreadable offset can still have an axis profile value at that station. Profile Z and native grade are on the axis, never a pavement edge estimate.
- Use `view: "issues"` for incomplete rows, or `"summary"` for totals with min/max and their first zero-based table row indices. Missing measurements are null. Each delta subtracts the first TIN at the same XY. Extremes describe sampled points only. `nextRowOffset` pages one view on unchanged inputs. Each call recomputes all requested measurements, so repeat the query after any edit.
