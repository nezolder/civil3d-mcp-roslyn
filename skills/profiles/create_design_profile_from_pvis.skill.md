---
name: create_design_profile_from_pvis
category: profiles
description: Create one local design profile from explicit ordered PVIs and optional symmetric parabolic curves, each set by its length or by a K-value that keeps its radius when a tangent moves
requires_write: true
aliases: ["tervezett hossz-szelvény létrehozása jóváhagyott PVIkből", "create design profile from ordered PVIs and curve lengths", "hossz-szelvény készítése megadott töréspontokból", "lekerekítés K-értékkel kerek sugárral", "vertical curve by K value fixed radius", "create crest and sag curves from PVIs"]
workflow_tags: ["modeling"]
tested_civil_version: "2025"
validation_summary: "Offline + live: three PVIs and one symmetric parabola, save and reopen; curveMode k live: K 150 gave radius 15000 and the expected length 144.027 m. Engineering compliance unverified. Report: docs/validation/street-recipes-d6eb7e8-2026-11-24.md."
verify_after: "Use `profile_design_check` with the parent handle, original pviData and curveMode. Check coverage, curve extrema and intermediate heights."
parameters:
  - name: alignmentHandle
    type: string
    required: true
    description: Hex handle of a local alignment without station equations
  - name: profileName
    type: string
    required: true
    description: Unique name for the new design profile
  - name: profileStyleName
    type: string
    required: true
    description: Existing profile style name
  - name: profileLabelSetName
    type: string
    required: true
    description: Existing profile label-set style name
  - name: pviData
    type: array
    required: true
    description: 2 to 200 ordered station/elevation/curveLength tuples in drawing units; with curveMode k the third value is the K-value instead of the length
  - name: curveMode
    type: string
    required: false
    description: length (third PVI value is the curve length) or k (third value is the K-value, length per percent of grade change; radius = 100 x K) (default length)
  - name: minCurveLength
    type: double
    required: false
    description: Refuse any curve shorter than this, in drawing units, including a length that results from a K-value; 0 switches the check off (default 0.0)
---

## Code Template

```csharp
var alignmentHandle = "ALIGNMENT_HANDLE";
var profileName = "NEW_DESIGN_PROFILE_NAME";
var profileStyleName = "PROFILE_STYLE_NAME";
var profileLabelSetName = "PROFILE_LABEL_SET_NAME";
var pviData = new (double station, double elevation, double curveLength)[] { };
var curveMode = "length";
var minCurveLength = 0.0;
var tolerance = 1e-6;

curveMode = (curveMode ?? "").Trim().ToLowerInvariant();
if (curveMode != "length" && curveMode != "k")
    return RejectWrite("curveMode must be length or k.");
if (!Double.IsFinite(minCurveLength) || minCurveLength < 0)
    return RejectWrite("minCurveLength must be finite and not negative.");
var byK = curveMode == "k";
// With K-values the third value is K; the curve length follows from the grade change in percent.
var lengths = new double[pviData?.Length ?? 0];
if (pviData != null)
    for (var i = 0; i < pviData.Length; i++)
    {
        var value = pviData[i].curveLength;
        if (!byK || value <= 0 || i == 0 || i == pviData.Length - 1) { lengths[i] = value; continue; }
        var gIn = (pviData[i].elevation - pviData[i - 1].elevation) / (pviData[i].station - pviData[i - 1].station);
        var gOut = (pviData[i + 1].elevation - pviData[i].elevation) / (pviData[i + 1].station - pviData[i].station);
        lengths[i] = value * Math.Abs(gOut - gIn) * 100.0;
    }

var isHandle = new Func<string, bool>(value =>
    !string.IsNullOrWhiteSpace(value)
    && System.Text.RegularExpressions.Regex.IsMatch(value, "^[0-9A-Fa-f]{1,16}$")
    && long.TryParse(value, System.Globalization.NumberStyles.HexNumber,
        System.Globalization.CultureInfo.InvariantCulture, out var parsed) && parsed > 0);
var isName = new Func<string, bool>(value =>
    !string.IsNullOrWhiteSpace(value) && value == value.Trim() && value.Length <= 200
    && !value.Any(char.IsControl));
if (!isHandle(alignmentHandle))
    return RejectWrite("Configure a positive hexadecimal alignmentHandle.");
if (!isName(profileName) || profileName == "NEW_DESIGN_PROFILE_NAME"
    || !isName(profileStyleName) || profileStyleName == "PROFILE_STYLE_NAME"
    || !isName(profileLabelSetName) || profileLabelSetName == "PROFILE_LABEL_SET_NAME")
    return RejectWrite("Configure explicit profile and existing style names.");
if (pviData == null || pviData.Length < 2 || pviData.Length > 200)
    return RejectWrite("pviData must contain 2 to 200 points.");
for (var i = 0; i < pviData.Length; i++)
{
    var p = pviData[i];
    if (!Double.IsFinite(p.station) || !Double.IsFinite(p.elevation)
        || !Double.IsFinite(p.curveLength) || p.curveLength < 0)
        return RejectWrite("PVI coordinates and nonnegative curve lengths or K-values must be finite.");
    if ((i == 0 || i == pviData.Length - 1) && p.curveLength != 0)
        return RejectWrite("Endpoint PVIs cannot have vertical curves.");
    if (i > 0)
    {
        var previous = pviData[i - 1];
        var span = p.station - previous.station;
        var grade = (p.elevation - previous.elevation) / span;
        if (!Double.IsFinite(span) || span <= tolerance || !Double.IsFinite(grade))
            return RejectWrite("PVI stations must be strictly increasing with finite tangent grades.");
        // A single curve that reaches past a neighbouring PVI is reported by the fit check below.
        if (lengths[i - 1] > 0 && lengths[i] > 0 && previous.station + lengths[i - 1] / 2 >= p.station - lengths[i] / 2 - tolerance)
            return RejectWrite($"The vertical curves at stations {previous.station:0.###} ({lengths[i - 1]:0.###} long) and {p.station:0.###} ({lengths[i]:0.###} long) overlap or touch; shorten one or move the PVIs apart.");
    }
    if (p.curveLength > 0 && i > 0 && i < pviData.Length - 1)
    {
        var before = pviData[i - 1];
        var after = pviData[i + 1];
        if (!Double.IsFinite(lengths[i]) || p.station - lengths[i] / 2 <= before.station + tolerance
            || p.station + lengths[i] / 2 >= after.station - tolerance)
            return RejectWrite($"The symmetric curve at station {p.station:0.###} ({lengths[i]:0.###} long{(byK ? $" from K {p.curveLength:0.###}" : "")}) must fit strictly between its neighboring PVIs at {before.station:0.###} and {after.station:0.###}; at most {2 * Math.Min(p.station - before.station, after.station - p.station):0.###} fits.");
        if (minCurveLength > 0 && lengths[i] < minCurveLength - tolerance)
            return RejectWrite($"The curve at station {p.station} would be {lengths[i]:0.###} long, shorter than minCurveLength {minCurveLength}.");
        var gradeIn = (p.elevation - before.elevation) / (p.station - before.station);
        var gradeOut = (after.elevation - p.elevation) / (after.station - p.station);
        if (!Double.IsFinite(gradeIn) || !Double.IsFinite(gradeOut) || Math.Abs(gradeOut - gradeIn) <= 1e-12)
            return RejectWrite("A vertical curve requires two distinct finite tangent grades.");
    }
}

// Host access starts here.
ObjectId alignmentId;
try { alignmentId = Database.GetObjectId(false, new Handle(Convert.ToInt64(alignmentHandle, 16)), 0); }
catch { return RejectWrite("alignmentHandle does not resolve in this drawing."); }
var alignment = Transaction.GetObject(alignmentId, OpenMode.ForRead) as Alignment;
if (alignment == null || alignment.IsErased || alignment.IsReferenceObject || alignment.StationEquations.Count != 0)
    return RejectWrite("A local alignment without station equations is required.");
if (!Double.IsFinite(alignment.StartingStation) || !Double.IsFinite(alignment.EndingStation)
    || pviData[0].station < alignment.StartingStation || pviData[pviData.Length - 1].station > alignment.EndingStation)
    return RejectWrite("All PVIs must be inside the alignment station range.");
foreach (ObjectId id in alignment.GetProfileIds())
{
    var existing = Transaction.GetObject(id, OpenMode.ForRead) as Profile;
    if (existing != null && !existing.IsErased && existing.Name.Equals(profileName, StringComparison.OrdinalIgnoreCase))
        return RejectWrite("This profile name already exists on the selected alignment.");
}
ObjectId styleId;
ObjectId labelsId;
try
{
    styleId = CivilDoc.Styles.ProfileStyles[profileStyleName];
    labelsId = CivilDoc.Styles.LabelSetStyles.ProfileLabelSetStyles[profileLabelSetName];
}
catch { return RejectWrite("The explicitly named profile or label-set style is unavailable."); }
if (styleId.IsNull || labelsId.IsNull || alignment.LayerId.IsNull)
    return RejectWrite("Valid existing styles and alignment layer are required.");

var profileId = Profile.CreateByLayout(profileName, alignmentId, alignment.LayerId, styleId, labelsId);
var profile = Transaction.GetObject(profileId, OpenMode.ForWrite) as Profile;
if (profile == null) throw new InvalidOperationException("Design-profile creation returned no readable Profile.");
foreach (var p in pviData) profile.PVIs.AddPVI(p.station, p.elevation);
for (var i = 1; i < pviData.Length - 1; i++)
    if (pviData[i].curveLength > 0)
        if (byK) profile.Entities.AddFreeSymmetricParabolaByPVIAndK(profile.PVIs[i], pviData[i].curveLength);
        else profile.Entities.AddFreeSymmetricParabolaByPVIAndCurveLength(profile.PVIs[i], pviData[i].curveLength);

if (profile.ProfileType != ProfileType.FG || profile.AlignmentId != alignmentId
    || profile.StyleId != styleId || profile.PVIs.Count != pviData.Length
    || profile.Name != profileName || profile.Entities.Count == 0
    || Math.Abs(profile.StartingStation - pviData[0].station) > tolerance
    || Math.Abs(profile.EndingStation - pviData[pviData.Length - 1].station) > tolerance)
    throw new InvalidOperationException("The created design profile failed its identity/range postconditions.");
var points = new List<object>();
for (var i = 0; i < pviData.Length; i++)
{
    var expected = pviData[i];
    var actual = profile.PVIs[i];
    if (Math.Abs(actual.Station - expected.station) > tolerance || Math.Abs(actual.Elevation - expected.elevation) > tolerance)
        throw new InvalidOperationException("The saved geometry would not match the requested PVI coordinates.");
    double? kValue = null, radius = null;
    if (expected.curveLength > 0)
    {
        var curve = actual.VerticalCurve as ProfileParabolaSymmetric;
        // A K-value read in another unit gives another length; refuse rather than keep a wrong curve.
        var lengthTolerance = byK ? Math.Max(tolerance, lengths[i] * 1e-6) : tolerance;
        if (curve == null || Math.Abs(curve.StartStation - (expected.station - lengths[i] / 2)) > lengthTolerance
            || Math.Abs(curve.EndStation - (expected.station + lengths[i] / 2)) > lengthTolerance)
            throw new InvalidOperationException(
                $"The vertical curve at station {expected.station} failed its type/extent postconditions"
                + (curve == null ? "." : $": expected {lengths[i]:0.######} long, Civil 3D made {curve.EndStation - curve.StartStation:0.######}."));
        kValue = curve.K;
        radius = curve.Radius;
    }
    points.Add(new { station = actual.Station, elevation = actual.Elevation, curveLength = lengths[i], k = kValue, radius });
}
return new {
    success = true, handle = profile.Handle.ToString(), name = profile.Name,
    alignmentHandle = alignment.Handle.ToString(), type = profile.ProfileType.ToString(),
    style = profile.StyleName, units = CivilDoc.Settings.DrawingSettings.UnitZoneSettings.DrawingUnits.ToString(),
    startStation = profile.StartingStation, endStation = profile.EndingStation,
    pviCount = profile.PVIs.Count, curveCount = pviData.Count(p => p.curveLength > 0), curveMode, pvis = points
};
```

## Usage Notes

- Read back the returned handle with `profile_design_check`, the parent handle and the same `pviData` and `curveMode`. Check its coverage and actual profile elevations as well as style and save state.

- This is a configured recipe, not a design generator: the caller supplies the approved station/elevation/curve-length data in the verified drawing units and vertical datum. There are no invented default PVIs, grade limits, K-values, or road-standard assumptions.
- Read the exact alignment handle, styles, full `Database.Filename` and `FingerprintGuid` with `civil3d_query` first. Follow the write order of the usage guide (`civil3d_skills` with `action: "guide"`, topic `writing`) for the named clean drawing and the backup. Execute once with the matching `expectedDrawing` and `saveDrawing: true`.
- The first scope is a new local FG profile, with straight grades and optional symmetric parabolas. Endpoint curves, coincident grades with curves, touching/overlapping curves and station equations are refused. This does not change an existing profile, corridor, profile view or source alignment.
- The host owns transaction/rollback/save. A failed postcondition throws before commit. After success, independently query the returned profile handle, PVI coordinates, curve extents, styles, range and `DBMOD=0`; reopen a saved test copy when validating the recipe. Reconcile an uncertain outcome before another write.
- The PVI/curve API idea is informed by [Mmpasta00's MIT recipe](https://github.com/Mmpasta00/civil3d-mcp/blob/618fe787ca414f551e359eac02cc9fe6c6af61ad/skills/profiles/create_design_profile_from_pvis.skill.md). This implementation is independently written with explicit 2025 API members, preflight and postconditions; it copies no upstream code body.
- `curveMode: "k"` makes each curve with `AddFreeSymmetricParabolaByPVIAndK`. A curve set by its length keeps the length when a tangent is moved later, so its radius changes; a curve set by K keeps K and the radius (radius = 100 x K, K in length per percent of grade change). The length that follows from K is checked against the neighbouring PVIs and against `minCurveLength` before anything is created, and checked again on the created curve; rounding K to a round radius can make a short curve shorter than a required minimum. Each curve's resulting length, `k` and `radius` are returned.
- [Scoped Civil 3D 2025 live test](../../docs/validation/street-recipes-d6eb7e8-2026-11-24.md)
  on three PVIs with K = 150 produced radius 15000 and length 144.0274 m. The profile was
  saved and read back. Verify other units and geometry separately.
- **Proven in a scoped Civil 3D 2025 live test (2026-10-01):** a new three-PVI FG profile with one 40-unit symmetric parabola survived host-managed save and independent close/reopen. PVI coordinates, curve extents, sampled elevations and `DBMOD=0` matched. Broader curve combinations, road-standard compliance and engineering suitability remain **Unverified**.
