---
name: profile_design_check
category: profiles
description: Verify a design profile against expected PVI stations, elevations and symmetric curves, comparing actual profile heights with independent design calculations at controls and extrema
requires_write: false
aliases: ["tervezett hossz-szelvény ellenőrzése PVI és lekerekítés", "magassági vonalvezetés visszamérése mélypont magaspont", "hossz-szelvény változás vizsgálata", "verify saved design profile by PVI and K", "vertical curve elevation and crest sag checks"]
workflow_tags: ["audit", "geometry_query", "source_state"]
tested_civil_version: "2025"
validation_summary: "Offline only. Civil 3D 2025 compilation. Analytical tangent and symmetric parabola cases, K and length, extrema and incomplete or changed synthetic reads. Native profiles, station equations and saved readback unverified."
parameters:
  - name: profileHandle
    type: string
    required: true
    description: Design profile hex handle in this drawing
  - name: expectedAlignmentHandle
    type: string
    required: false
    description: Optional expected parent alignment hex handle
  - name: pviData
    type: array
    required: false
    description: Complete ordered station, elevation and curveLength tuples as in create_design_profile_from_pvis. Omit for inspection.
  - name: curveMode
    type: string
    required: false
    description: length (default) or k. In k mode the third PVI value is K in drawing units per percentage point.
  - name: stations
    type: array
    required: false
    accepts_station_key: true
    description: Additional raw stations for actual heights and comparison inside the expected range (default empty)
  - name: tolerance
    type: double
    required: false
    description: Absolute station, elevation and curve extent tolerance in drawing units (default 0.00001)
  - name: expectedGeometryKey
    type: string
    required: false
    description: Earlier geometryKey to compare exact PVI and curve fields (default empty)
  - name: detailOffset
    type: int
    required: false
    description: Zero-based position in PVI and control lists, independent of check totals (default 0)
  - name: limit
    type: int
    required: false
    description: Maximum rows per detail list, 1 to 500 (default 30)
---

## Code Template

```csharp
var profileHandle = "PROFILE_HANDLE";
var expectedAlignmentHandle = "";
var pviData = new (double station, double elevation, double curveLength)[] { };
var curveMode = "length";
var stations = new double[] { };
var tolerance = 0.00001;
var expectedGeometryKey = "";
var detailOffset = 0;
var limit = 30;

var culture = System.Globalization.CultureInfo.InvariantCulture;
curveMode = (curveMode ?? "").Trim().ToLowerInvariant();
expectedGeometryKey = (expectedGeometryKey ?? "").Trim();
if (curveMode != "length" && curveMode != "k") return new { success = false, error = "Use length or k." };
if (!double.IsFinite(tolerance) || tolerance < 0 || stations.Any(s => !double.IsFinite(s)))
    return new { success = false, error = "Use finite stations and a finite nonnegative tolerance." };
if (detailOffset < 0 || limit < 1 || limit > 500) return new { success = false, error = "Use nonnegative detailOffset and limit between 1 and 500." };
if (expectedGeometryKey.Length > 0 && (expectedGeometryKey.Length != 64 || !expectedGeometryKey.All(Uri.IsHexDigit)))
    return new { success = false, error = "Use a full geometryKey from the same profile." };
Civil3DMcpPlugin.VerticalDesign design = null;
if (pviData.Length > 0)
{
    try { design = Road.ProfileDesign(pviData, curveMode == "k"); }
    catch (ArgumentException ex) { return new { success = false, error = ex.Message }; }
}
bool HandleValue(string text, out long key) =>
    long.TryParse((text ?? "").Trim(), System.Globalization.NumberStyles.HexNumber, culture, out key) && key > 0;
// Host access starts here.
if (!HandleValue(profileHandle, out var value) || !Database.TryGetObjectId(new Handle(value), out var id)
    || id.IsErased || !(Transaction.GetObject(id, OpenMode.ForRead) is Profile profile))
    return new { success = false, error = "Select a profile in this drawing." };
if (profile.ProfileType != ProfileType.FG)
    return new { success = false, error = "This check covers finished-ground design profiles.", type = profile.ProfileType.ToString() };
var alignmentId = profile.AlignmentId;
if (alignmentId.IsNull || !(Transaction.GetObject(alignmentId, OpenMode.ForRead) is Alignment alignment))
    return new { success = false, error = "The parent alignment is unavailable." };
var axis = alignmentId.Handle.ToString();
if (!string.IsNullOrWhiteSpace(expectedAlignmentHandle)
    && (!HandleValue(expectedAlignmentHandle, out var expectedAxis) || !string.Equals(expectedAxis.ToString("X", culture), axis, StringComparison.OrdinalIgnoreCase)))
    return new { success = false, error = "Parent alignment differs from expectedAlignmentHandle.", alignmentHandle = axis };

var controls = new SortedSet<double>(stations);
if (design != null) controls.UnionWith(design.Controls);
var pvis = new List<object>();
var heights = new List<object>();
var issues = new List<object>();
int differences = 0, unavailable = 0;
void Issue(string kind, object detail, bool unknown)
{
    if (unknown) unavailable++; else differences++;
    if (differences + unavailable > detailOffset && issues.Count < limit) issues.Add(new { kind, detail });
}
bool Within(double a, double b) => Math.Abs(a - b) <= tolerance;
string Raw(double v) => v.ToString("R", culture);
var fields = new List<string> { "profile-v1", Database.FingerprintGuid, profile.Handle.ToString(), axis };
var native = profile.PVIs;
var total = native.Count;
var equations = alignment.StationEquations.Count;
if (equations != 0) Issue("stationEquations", equations, true);
foreach (var obj in new Autodesk.Civil.DatabaseServices.Entity[] { profile, alignment })
{
    try
    {
        if (obj.IsReferenceObject && (!obj.IsReferenceValid || obj.IsReferenceStale || !obj.IsReferencedSourceExisting))
            Issue("referenceProblem", obj.Handle.ToString(), true);
    }
    catch (System.Exception ex) when (ex is not OperationCanceledException)
    { Issue("referenceRead", new { handle = obj.Handle.ToString(), reason = ex.GetType().Name }, true); }
}
if (!double.IsFinite(profile.StartingStation) || !double.IsFinite(profile.EndingStation) || profile.EndingStation <= profile.StartingStation)
    Issue("invalidProfileRange", profile.Handle.ToString(), true);
if (design != null && (!Within(profile.StartingStation, design.Points[0].Station) || !Within(profile.EndingStation, design.Points[^1].Station)))
    Issue("profileRange", new { startKey = Raw(profile.StartingStation), endKey = Raw(profile.EndingStation) }, false);
if (design != null && total != design.Points.Count)
    Issue("pviCount", new { actual = total, expected = design.Points.Count }, false);
if (total < 2) Issue("incompleteLayout", total, true);

for (var i = 0; i < total; i++)
{
    try
    {
        var pvi = native[i];
        var station = pvi.RawStation;
        var elevation = pvi.Elevation;
        var type = pvi.PVIType;
        if (!double.IsFinite(station) || !double.IsFinite(elevation))
            throw new InvalidOperationException("Non-finite intersection.");
        var length = 0.0;
        double? k = null, start = null, end = null;
        if (type == ProfileEntityType.ParabolaSymmetric)
        {
            var curve = pvi.VerticalCurve as ProfileParabolaSymmetric;
            if (curve == null || !double.IsFinite(curve.K) || !double.IsFinite(curve.StartStation)
                || !double.IsFinite(curve.EndStation) || curve.EndStation <= curve.StartStation)
                throw new InvalidOperationException("Symmetric vertical curve is unavailable.");
            start = curve.StartStation;
            end = curve.EndStation;
            length = end.Value - start.Value;
            k = curve.K;
        }
        else if (type != ProfileEntityType.None && type != ProfileEntityType.Tangent)
        {
            Issue("unsupportedCurve", new { index = i, type = type.ToString() }, true);
            continue;
        }
        fields.AddRange(new[] { Raw(station), Raw(elevation), type.ToString(), start?.ToString("R", culture),
            end?.ToString("R", culture), k?.ToString("R", culture) });
        var matches = (bool?)null;
        string extremumKey = null;
        if (design != null && i < design.Points.Count)
        {
            var expected = design.Points[i];
            extremumKey = expected.Extremum.HasValue ? Raw(expected.Extremum.Value) : null;
            matches = Within(station, expected.Station) && Within(elevation, expected.Elevation)
                && ((expected.Length == 0 && length == 0) || (expected.Length > 0 && start.HasValue && end.HasValue
                    && Within(start.Value, expected.Start) && Within(end.Value, expected.End)));
            if (matches == false)
                Issue("pviOrCurve", new { index = i, stationKey = Raw(station), elevation, length,
                    expectedStation = Raw(expected.Station), expectedElevation = expected.Elevation, expectedLength = expected.Length }, false);
        }
        if (i >= detailOffset && i - detailOffset < limit)
            pvis.Add(new { index = i, stationKey = Raw(station), elevation, type = type.ToString(), curveLength = length,
                startKey = start?.ToString("R", culture), endKey = end?.ToString("R", culture), k, matches, expectedExtremumKey = extremumKey });
    }
    catch (System.Exception ex) when (ex is not OperationCanceledException)
    { Issue("pviRead", new { index = i, reason = ex.GetType().Name }, true); }
}
var geometryKey = unavailable == 0 ? Road.ComparisonKey(fields) : null;
var keyStatus = expectedGeometryKey.Length == 0 ? null : geometryKey == null ? "unknown"
    : string.Equals(expectedGeometryKey, geometryKey, StringComparison.OrdinalIgnoreCase) ? "same" : "changed";
if (keyStatus == "changed") Issue("geometryKey", new { actual = geometryKey }, false);

int checkedHeights = 0, readHeights = 0, index = 0;
double? worstDifference = null;
string worstStation = null;
foreach (var raw in controls)
{
    var ordinal = index++;
    var key = Road.StationKey(raw);
    try
    {
        if (design != null && (raw < design.Points[0].Station || raw > design.Points[^1].Station))
        {
            Issue("outsideDesign", new { stationKey = key }, true);
            continue;
        }
        double? expected = design == null ? null : design.ElevationAt(raw);
        if (raw < profile.StartingStation || raw > profile.EndingStation)
        {
            Issue("outsideProfile", new { stationKey = key }, true);
            continue;
        }
        var actual = profile.ElevationAt(raw);
        if (!double.IsFinite(actual)) throw new InvalidOperationException("Non-finite elevation.");
        readHeights++;
        var delta = actual - expected;
        if (delta.HasValue && !double.IsFinite(delta.Value)) throw new ArithmeticException();
        if (delta.HasValue)
        {
            checkedHeights++;
            if (!worstDifference.HasValue || Math.Abs(delta.Value) > Math.Abs(worstDifference.Value))
            { worstDifference = delta; worstStation = key; }
            if (Math.Abs(delta.Value) > tolerance)
                Issue("elevation", new { stationKey = key, expected, actual, delta }, false);
        }
        if (ordinal >= detailOffset && ordinal - detailOffset < limit)
            heights.Add(new { stationKey = key, expected, actual, delta });
    }
    catch (System.Exception ex) when (ex is not OperationCanceledException)
    { Issue("controlRead", new { stationKey = key, reason = ex.GetType().Name }, true); }
}

var comparison = design != null || expectedGeometryKey.Length > 0;
var status = unavailable > 0 ? "partial" : differences > 0 ? "differences" : comparison ? "verified" : "inspection";
var pageSize = Math.Max(Math.Max(total, controls.Count), differences + unavailable);
return new
{
    success = true, status, differences, unavailable, tolerance, geometryKey, keyStatus,
    drawing = new { databaseFilename = Database.Filename, fingerprintGuid = Database.FingerprintGuid,
        storage = DrawingFile == null ? "active" : "saved", units = CivilDoc.Settings.DrawingSettings.UnitZoneSettings.DrawingUnits.ToString() },
    profile = new { handle = profile.Handle.ToString(), name = profile.Name, alignmentHandle = axis, alignmentName = alignment.Name,
        stationEquations = equations, startKey = Raw(profile.StartingStation), endKey = Raw(profile.EndingStation),
        reference = profile.IsReferenceObject, updateMode = profile.UpdateMode.ToString() },
    pviCount = total, expectedPviCount = design?.Points.Count, curveMode = design == null ? null : curveMode,
    controlCount = controls.Count, readHeights, checkedHeights, worstDifference, worstStation,
    detailOffset, limit, nextOffset = detailOffset < pageSize - limit ? detailOffset + limit : (int?)null,
    issues, pvis, heights
};
```

## Usage Notes

- Select an FG profile with `list_profiles`. Use the same handle, alignment, drawing identity and units when comparing active and saved reads. This is a query.
- Send the complete input to `create_design_profile_from_pvis` as `pviData` with the same `curveMode`. A K-value determines the expected length using the absolute grade change in percentage points. The check compares the actual extent, not the constraint used to create it. PVI elevation is the tangent intersection. Heights are evaluated on the profile at all PVIs, curve starts and ends, internal extrema and extra raw stations.
- `status: "inspection"` means no expectations were supplied. `verified` covers only supplied comparisons. `differences` counts findings, including the signed `actual - expected` elevation changes. `partial` means some evidence is missing or uncertain. Check both counts even on a partial result. Station equations, inaccessible references and other curve types require separate inspection.
- `geometryKey` covers ordered PVI coordinates, curve types and symmetric extents/K, the profile and alignment handles and the drawing fingerprint. It excludes other properties, the alignment geometry and intermediate measurements. A changed key can reflect tiny numeric changes. Reuse it as `expectedGeometryKey` to detect exact field changes across calls.
- `detailOffset` pages all three lists at once. Totals and the signed largest absolute height difference cover every check on every page. Inspect the active drawing and saved copy separately. The result cannot establish design compliance.
