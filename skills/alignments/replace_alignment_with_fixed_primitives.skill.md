---
name: replace_alignment_with_fixed_primitives
category: alignments
description: Replace a pre-audited plain siteless alignment with a bounded, pre-planned chain of native fixed lines, arcs, and clothoids while preserving identity and design-speed records
requires_write: true
aliases: ["előzetesen auditált nyomvonal geometria cseréje", "replace alignment with planned fixed lines arcs and spirals", "audited alignment replacement from fixed primitives"]
workflow_tags: ["modeling"]
tested_civil_version: "2025"
validation_summary: "Live 2025 by name with row inputs: a one-line siteless alignment replaced by an eight-primitive clothoid chain, saved file read back; stale audit refused. Earlier form also reopened. Other baselines, dependents and standards unverified."
verify_after: "Compare `alignment_geometry_audit` with the planned chain. Check handle, neighbours and dependent objects separately."
parameters:
  - name: alignmentHandle
    type: string
    required: true
    description: Hex handle of the audited Alignment to replace in place
  - name: expectedName
    type: string
    required: true
    description: Alignment name from the fresh audit
  - name: expectedLayer
    type: string
    required: true
    description: Alignment layer from the fresh audit
  - name: expectedStyle
    type: string
    required: true
    description: Alignment style name from the fresh audit
  - name: expectedUseDesignSpeed
    type: bool
    required: true
    description: Design-speed mode from the fresh audit
  - name: expectedStartX
    type: double
    required: true
    description: Audited start point X in drawing units
  - name: expectedStartY
    type: double
    required: true
    description: Audited start point Y in drawing units
  - name: expectedEndX
    type: double
    required: true
    description: Audited end point X in drawing units
  - name: expectedEndY
    type: double
    required: true
    description: Audited end point Y in drawing units
  - name: auditVerifiedPlainIndependentCentreline
    type: bool
    required: true
    description: True only when a fresh check confirmed a plain independent centreline (default false refuses)
  - name: auditVerifiedNoStationEquations
    type: bool
    required: true
    description: True only when a fresh check confirmed no station equations (default false refuses)
  - name: auditVerifiedNoSuperelevation
    type: bool
    required: true
    description: True only when a fresh check confirmed no superelevation (default false refuses)
  - name: expectedSpeedRecords
    type: array
    required: true
    description: Every audited design-speed record as (station, value, comment) rows, at most 32; empty when there are none
  - name: expectedExistingPrimitives
    type: array
    required: true
    description: 1 to 64 audited primitives in connected order as (kind, startX, startY, endX, endY, length, radius, clockwise, lineDirection, startDirection, endDirection, spiralDirection, curveType, radiusIn, radiusOut) rows; kind line, curve or spiral; unused fields 0, false or ""; a tangent spiral radius is 0
  - name: plannedPrimitives
    type: array
    required: true
    description: 1 to 64 checked replacement primitives as (kind, startX, startY, middleX, middleY, endX, endY, piX, piY, length, radius, transitionLength, radiusIn, radiusOut, startDirection, endDirection, curveType, clockwise) rows; the first is a line; curveType InCurve or OutCurve for a spiral; a tangent spiral radius is 0
  - name: preserveEndpoints
    type: bool
    required: false
    description: Refuse a plan whose start and end differ from the audited endpoints (default true)
  - name: tolerance
    type: double
    required: false
    description: Drawing-unit verification tolerance (default 0.001)
---

## Scope and authorization

Use this only for an approved **whole-alignment replacement** of one ordinary, siteless, independent centreline. It is not a route optimiser, a geometric solver, an offset/connected/railway-alignment editor, or a standards/superelevation tool.

The caller must first run a fresh `alignment_geometry_audit` and copy its complete connected `geometry.items` rows into `expectedExistingPrimitives`, one row per item. `kind` comes from `subentityType` (`Line`, `Arc` and `Spiral` become `line`, `curve` and `spiral`); `startXY`/`endXY` become `startX`, `startY`, `endX`, `endY`; a line's `direction` becomes `lineDirection` and a spiral's `direction` becomes `spiralDirection`. Fields a kind does not use are `0`, `false` or `""`. A tangent spiral end (`startRadius`/`endRadius` null with the matching `startIsTangent`/`endIsTangent` flag) is written as radius `0`, which the recipe reads as an infinite radius; an unknown radius is unsupported. Planned spiral radii follow the same rule, and a planned spiral's `curveType` is `InCurve` or `OutCurve`. Directions are Civil API radians (clockwise from north), not Cartesian headings; a Cartesian heading theta maps to `Math.PI / 2 - theta`. Coordinates and lengths use drawing units without coordinate-system conversion.

The plan must already be bounded and independently checked. This template deliberately limits the first reusable case to a starting station of `0`, no station equations, no superelevation, no design-criteria/check-set state, no profiles, and no corridor baseline using the alignment. The supplied audit assertions default to `false`; setting them true states independently verified prerequisites, not an automatic detector. The geometry audit alone does not prove absence of dependent alignments or superelevation. Do not infer those assertions from its empty warnings list.

Reading this skill grants no write permission. Before an approved execution, follow the write order of the usage guide (`civil3d_skills` with `action: "guide"`, topic `writing`): the drawing guard with the full drawing filename and fingerprint, the clean-drawing check and the backup through the call's own inputs, and `saveDrawing: true`. Independently read the saved drawing back and require `DBMOD=0`. This template does not call `SaveAs`, `QSAVE`, or `WBLOCK`.

## Code Template

```csharp
var alignmentHandle = "ALIGNMENT_HANDLE";
var tolerance = 0.001;
var directionTolerance = 0.000001;

// Copy these values from a fresh bounded alignment_geometry_audit.
// This recipe supports only the live-proven zero-start-station case.
var expectedName = "EXISTING_ALIGNMENT_NAME";
var expectedLayer = "EXISTING_LAYER_NAME";
var expectedStyle = "EXISTING_STYLE_NAME";
var expectedUseDesignSpeed = true;
var expectedStartX = double.NaN;
var expectedStartY = double.NaN;
var expectedEndX = double.NaN;
var expectedEndY = double.NaN;
var auditVerifiedPlainIndependentCentreline = false;
var auditVerifiedNoStationEquations = false;
var auditVerifiedNoSuperelevation = false;
var preserveEndpoints = true;

// Every audited design-speed record; empty when the alignment has none.
var expectedSpeedRecords = new (double station, double value, string comment)[] { };

// Every prior primitive, in the audit's connected order. Fields a kind does not
// use are 0, false or "". A tangent (infinite) spiral radius is written as 0.
var expectedExistingPrimitives = new (string kind, double startX, double startY, double endX, double endY, double length, double radius, bool clockwise, double lineDirection, double startDirection, double endDirection, string spiralDirection, string curveType, double radiusIn, double radiusOut)[] { };

// An already-calculated replacement, not solver input. Keep it connected: each
// item's start equals the preceding item's end within tolerance. A spiral's pi
// is its independently calculated spiral PI/control point, its curveType is
// InCurve or OutCurve, and a tangent (infinite) spiral radius is written as 0.
var plannedPrimitives = new (string kind, double startX, double startY, double middleX, double middleY, double endX, double endY, double piX, double piY, double length, double radius, double transitionLength, double radiusIn, double radiusOut, double startDirection, double endDirection, string curveType, bool clockwise)[] { };

// The rows as points and typed values for the checks below; no host access.
var expectedStart = new Point2d(expectedStartX, expectedStartY);
var expectedEnd = new Point2d(expectedEndX, expectedEndY);
var expectedItems = expectedExistingPrimitives.Select(row => new {
    kind = row.kind,
    start = new Point2d(row.startX, row.startY), end = new Point2d(row.endX, row.endY),
    length = row.length, radius = row.radius, clockwise = row.clockwise,
    lineDirection = row.lineDirection, startDirection = row.startDirection, endDirection = row.endDirection,
    spiralDirection = row.spiralDirection ?? "", curveType = row.curveType ?? "",
    radiusIn = SpiralRadius(row.radiusIn), radiusOut = SpiralRadius(row.radiusOut)
}).ToArray();
var plannedItems = plannedPrimitives.Select(row => new {
    kind = row.kind,
    start = new Point2d(row.startX, row.startY), middle = new Point2d(row.middleX, row.middleY),
    end = new Point2d(row.endX, row.endY), pi = new Point2d(row.piX, row.piY),
    length = row.length, radius = row.radius, transitionLength = row.transitionLength,
    radiusIn = SpiralRadius(row.radiusIn), radiusOut = SpiralRadius(row.radiusOut),
    startDirection = row.startDirection, endDirection = row.endDirection,
    curveType = SpiralCurveTypeOf(row.curveType), clockwise = row.clockwise
}).ToArray();

// A tangent spiral end has an infinite radius, which a bound number cannot carry.
double SpiralRadius(double radius)
{
    return radius == 0.0 ? double.PositiveInfinity : radius;
}

SpiralCurveType? SpiralCurveTypeOf(string text)
{
    if (text == "InCurve") return SpiralCurveType.InCurve;
    if (text == "OutCurve") return SpiralCurveType.OutCurve;
    return null;
}

bool IsFinite(double value)
{
    return !double.IsNaN(value) && !double.IsInfinity(value);
}

bool IsFinitePoint(Point2d point)
{
    return IsFinite(point.X) && IsFinite(point.Y);
}

bool SamePoint(Point2d left, Point2d right)
{
    return left.GetDistanceTo(right) <= tolerance;
}

bool SameAlignmentPoint(Point3d left, Point2d right)
{
    return SamePoint(new Point2d(left.X, left.Y), right);
}

bool SameRadius(double left, double right)
{
    return (left == double.PositiveInfinity && right == double.PositiveInfinity)
        || (IsFinite(left) && IsFinite(right) && Math.Abs(left - right) <= tolerance);
}

bool IsSpiralRadius(double radius)
{
    return radius == double.PositiveInfinity || (IsFinite(radius) && radius > tolerance);
}

bool SameDirection(double left, double right)
{
    return Math.Abs(Math.Atan2(Math.Sin(left - right), Math.Cos(left - right))) <= directionTolerance;
}

if (string.IsNullOrWhiteSpace(alignmentHandle)
    || !System.Text.RegularExpressions.Regex.IsMatch(alignmentHandle, "^[0-9A-Fa-f]{1,16}$"))
{
    return RejectWrite("alignmentHandle must be a non-empty hexadecimal handle.");
}

if (!IsFinite(tolerance) || tolerance < 0.000001 || tolerance > 1.0)
{
    return RejectWrite("tolerance must be finite and between 0.000001 and 1.0 drawing units.");
}

if (!IsFinite(directionTolerance) || directionTolerance < 0.000000001 || directionTolerance > 0.01)
{
    return RejectWrite("directionTolerance must be finite and between 1e-9 and 0.01 radians.");
}

if (!auditVerifiedPlainIndependentCentreline
    || !auditVerifiedNoStationEquations
    || !auditVerifiedNoSuperelevation)
{
    return RejectWrite(
        "This first recipe requires a fresh audit explicitly confirming a plain independent centreline with no station equations or superelevation.");
}

if (expectedItems.Length < 1 || expectedItems.Length > 64
    || plannedItems.Length < 1 || plannedItems.Length > 64
    || expectedSpeedRecords.Length > 32)
{
    return RejectWrite("The audited baseline, replacement plan, or design-speed records exceed this recipe's bounded limits.");
}

if (!IsFinitePoint(expectedStart) || !IsFinitePoint(expectedEnd))
{
    return RejectWrite("The audited start and end points must be finite.");
}

for (var index = 0; index < expectedSpeedRecords.Length; index++)
{
    var speed = expectedSpeedRecords[index];
    if (!IsFinite(speed.station) || !IsFinite(speed.value) || speed.comment == null)
        return RejectWrite("Each expected design-speed record needs finite station/value and a non-null comment.", new { index });
}

for (var index = 0; index < expectedItems.Length; index++)
{
    var primitive = expectedItems[index];
    if (!IsFinitePoint(primitive.start) || !IsFinitePoint(primitive.end)
        || !IsFinite(primitive.length) || primitive.length <= tolerance)
        return RejectWrite("Each expected baseline primitive must have finite non-zero geometry.", new { index });
    if (primitive.kind == "line" && !IsFinite(primitive.lineDirection))
        return RejectWrite("Each expected baseline line needs a finite direction.", new { index });
    if (primitive.kind == "curve" && (!IsFinite(primitive.radius) || primitive.radius <= tolerance))
        return RejectWrite("Each expected baseline curve needs a finite positive radius.", new { index });
    if (primitive.kind == "spiral" && (!IsFinite(primitive.startDirection) || !IsFinite(primitive.endDirection)
        || string.IsNullOrWhiteSpace(primitive.spiralDirection) || string.IsNullOrWhiteSpace(primitive.curveType)
        || !IsSpiralRadius(primitive.radiusIn) || !IsSpiralRadius(primitive.radiusOut)))
        return RejectWrite("Each expected baseline spiral needs audited radii, directions, and type fields.", new { index });
    if (primitive.kind != "line" && primitive.kind != "curve" && primitive.kind != "spiral")
        return RejectWrite("Expected baseline primitive kind must be line, curve, or spiral.", new { index });
    if (index > 0 && !SamePoint(expectedItems[index - 1].end, primitive.start))
        return RejectWrite("Expected baseline primitives are not connected in audit order.", new { index });
}

for (var index = 0; index < plannedItems.Length; index++)
{
    var primitive = plannedItems[index];
    if ((primitive.kind != "line" && primitive.kind != "curve" && primitive.kind != "spiral")
        || !IsFinitePoint(primitive.start) || !IsFinitePoint(primitive.end)
        || !IsFinitePoint(primitive.middle) || !IsFinitePoint(primitive.pi)
        || !IsFinite(primitive.length) || primitive.length <= tolerance
        || !IsFinite(primitive.radius) || !IsFinite(primitive.transitionLength)
        || !IsFinite(primitive.startDirection) || !IsFinite(primitive.endDirection)
        || primitive.start.GetDistanceTo(primitive.end) <= tolerance)
        return RejectWrite("Each planned primitive must be a finite line, curve, or spiral with distinct start/end points.", new { index });
    if (index > 0 && !SamePoint(plannedItems[index - 1].end, primitive.start))
        return RejectWrite("Planned primitives are not connected.", new { index });
    if (index > 0 && !SameDirection(plannedItems[index - 1].endDirection, primitive.startDirection))
        return RejectWrite("Planned primitives are not tangent-continuous.", new { index });
    if (primitive.kind == "curve" && (!IsFinite(primitive.radius) || primitive.radius <= tolerance
        || primitive.start.GetDistanceTo(primitive.middle) <= tolerance
        || primitive.middle.GetDistanceTo(primitive.end) <= tolerance))
        return RejectWrite("A fixed curve needs distinct start, middle, and end points.", new { index });
    if (primitive.kind == "spiral" && (primitive.radius <= tolerance || primitive.transitionLength <= tolerance
        || Math.Abs(primitive.length - primitive.transitionLength) > tolerance
        || !IsSpiralRadius(primitive.radiusIn) || !IsSpiralRadius(primitive.radiusOut)))
        return RejectWrite("A fixed spiral needs audited radii, directions, and matching positive length/transitionLength.", new { index });
    if (primitive.kind == "spiral" && !(
        (primitive.curveType == SpiralCurveType.InCurve && primitive.radiusIn == double.PositiveInfinity && SameRadius(primitive.radiusOut, primitive.radius))
        || (primitive.curveType == SpiralCurveType.OutCurve && SameRadius(primitive.radiusIn, primitive.radius) && primitive.radiusOut == double.PositiveInfinity)))
        return RejectWrite("Only a consistent tangent-to-circle or circle-to-tangent clothoid is supported.", new { index });
    if (index == 0 && primitive.kind != "line")
        return RejectWrite("The fixed-primitive replacement must begin with a line; fixed curves and spirals need a preceding entity.", new { index });
}

var plannedLength = plannedItems.Sum(primitive => primitive.length);
if (!IsFinite(plannedLength) || expectedSpeedRecords.Any(speed => speed.station < 0 || speed.station > plannedLength))
    return RejectWrite("The planned length must be finite and retain the domain of every design-speed station.");

if (preserveEndpoints && (!SamePoint(plannedItems[0].start, expectedStart)
    || !SamePoint(plannedItems[plannedItems.Length - 1].end, expectedEnd)))
{
    return RejectWrite("The replacement plan does not preserve the audited endpoints.");
}

// Host access starts here.
ObjectId alignmentId;
try
{
    alignmentId = Database.GetObjectId(false, new Handle(System.Convert.ToInt64(alignmentHandle, 16)), 0);
}
catch
{
    return RejectWrite("alignmentHandle does not resolve to an object in this drawing.", new { alignmentHandle });
}

var alignment = Transaction.GetObject(alignmentId, OpenMode.ForRead) as Alignment;
if (alignment == null || alignment.IsErased || !alignment.Handle.ToString().Equals(alignmentHandle, StringComparison.OrdinalIgnoreCase))
    return RejectWrite("alignmentHandle must identify the audited existing Alignment.", new { alignmentHandle });
if (alignment.IsReferenceObject || !alignment.SiteId.IsNull || alignment.GetProfileIds().Count != 0
    || alignment.AlignmentType.ToString() != "Centerline")
    return RejectWrite("Only a non-reference siteless plain centreline alignment without profiles is supported.");
if (Math.Abs(alignment.StartingStation) > 1e-9 || alignment.StationEquations.Count != 0)
    return RejectWrite("This first recipe supports only actual zero starting station with no station equations.");
if (alignment.UseDesignCriteriaFile || alignment.UseDesignCheckSet)
    return RejectWrite("Design-criteria-file and design-check-set state are outside this recipe.");
// 16 alone on the Model tab is a zoom or a pan; requireClean lets it through too.
var dbmod = System.Convert.ToInt32(Application.GetSystemVariable("DBMOD"));
if (dbmod != 0 && !(dbmod == 16 && System.Convert.ToInt32(Application.GetSystemVariable("TILEMODE")) == 1))
    return RejectWrite("Drawing must have no unsaved content at the approved backup/guard baseline before mutation.");
if (alignment.Entities.Count < 1 || alignment.Entities.Count > 64)
    return RejectWrite("The existing alignment exceeds this recipe's bounded entity traversal limit.");

foreach (ObjectId corridorId in CivilDoc.CorridorCollection)
{
    try
    {
        var corridor = Transaction.GetObject(corridorId, OpenMode.ForRead) as Corridor;
        if (corridor == null)
            return RejectWrite("A corridor could not be inspected for alignment dependencies.");
        foreach (Baseline baseline in corridor.Baselines)
        {
            if (!baseline.IsFeatureLineBased())
            {
                var axis = baseline.AlignmentId;
                if (axis.IsNull) return RejectWrite("Unknown corridor axis.", new { corridor = corridor.Name, baseline = baseline.Name });
                if (axis == alignmentId)
                    return RejectWrite("A corridor baseline uses this alignment.", new { corridor = corridor.Name, baseline = baseline.Name });
            }
            // Even feature-line baselines can have alignment targets.
            foreach (BaselineRegion region in baseline.BaselineRegions)
            {
                foreach (OffsetBaseline offset in region.OffsetBaselines)
                {
                    if (offset.IsFeatureLineBased()) continue;
                    var axis = offset.AlignmentId;
                    if (axis.IsNull || axis == alignmentId)
                        return RejectWrite("An offset baseline uses this alignment or has an unknown axis.",
                            new { corridor = corridor.Name, baseline = baseline.Name, region = region.Name, offset = offset.Name });
                }
                foreach (SubassemblyTargetInfo target in region.GetTargets())
                {
                    foreach (ObjectId targetId in target.TargetIds)
                    {
                        if (targetId == alignmentId)
                            return RejectWrite("A corridor region targets this alignment.",
                                new { corridor = corridor.Name, baseline = baseline.Name, region = region.Name, target = target.LogicalName });
                    }
                }
            }
        }
    }
    catch (System.Exception ex) when (ex is not OperationCanceledException)
    {
        return RejectWrite("Corridor dependencies could not be verified.",
            new { corridor = corridorId.Handle.ToString(), readError = ex.GetType().Name });
    }
}

if (alignment.Name != expectedName || alignment.Layer != expectedLayer
    || alignment.StyleName != expectedStyle
    || !SameAlignmentPoint(alignment.StartPoint, expectedStart) || !SameAlignmentPoint(alignment.EndPoint, expectedEnd)
    || alignment.UseDesignSpeed != expectedUseDesignSpeed)
{
    return RejectWrite("Alignment metadata, endpoint, or design-speed baseline no longer matches the fresh audit.");
}

var existingPrimitives = new List<AlignmentSubEntity>();
for (var order = 0; order < alignment.Entities.Count; order++)
{
    var entity = alignment.Entities.GetEntityByOrder(order);
    if (entity == null) return RejectWrite("Audit baseline has disconnected alignment entities.");
    if (entity.SubEntityCount < 1 || existingPrimitives.Count + entity.SubEntityCount > 64)
        return RejectWrite("The existing alignment exceeds this recipe's bounded primitive traversal limit.");
    for (var child = 0; child < entity.SubEntityCount; child++) existingPrimitives.Add(entity[child]);
}
if (existingPrimitives.Count != expectedItems.Length)
    return RejectWrite("Primitive count no longer matches the fresh audit.");

for (var index = 0; index < existingPrimitives.Count; index++)
{
    var actual = existingPrimitives[index];
    var expected = expectedItems[index];
    if (!SamePoint(actual.StartPoint, expected.start) || !SamePoint(actual.EndPoint, expected.end)
        || Math.Abs(actual.Length - expected.length) > tolerance)
        return RejectWrite("A baseline primitive no longer matches the fresh audit.", new { index });
    if (expected.kind == "line")
    {
        var line = actual as AlignmentSubEntityLine;
        if (line == null || !SameDirection(line.Direction, expected.lineDirection))
            return RejectWrite("Baseline line differs from the fresh audit.", new { index });
    }
    else if (expected.kind == "curve")
    {
        var arc = actual as AlignmentSubEntityArc;
        if (arc == null || Math.Abs(arc.Radius - expected.radius) > tolerance || arc.Clockwise != expected.clockwise)
            return RejectWrite("Baseline curve differs from the fresh audit.", new { index });
    }
    else if (expected.kind == "spiral")
    {
        var spiral = actual as AlignmentSubEntitySpiral;
        if (spiral == null || spiral.SpiralDefinition != SpiralType.Clothoid
            || spiral.CurveType.ToString() != expected.curveType
            || spiral.Direction.ToString() != expected.spiralDirection
            || !SameRadius(spiral.RadiusIn, expected.radiusIn)
            || !SameRadius(spiral.RadiusOut, expected.radiusOut)
            || !SameDirection(spiral.StartDirection, expected.startDirection)
            || !SameDirection(spiral.EndDirection, expected.endDirection))
            return RejectWrite("Baseline spiral differs from the fresh audit.", new { index });
    }
    else
    {
        return RejectWrite("Expected baseline primitive kind must be line, curve, or spiral.", new { index });
    }
}

var savedSpeeds = alignment.DesignSpeeds.Cast<DesignSpeed>()
    .Select(speed => new { station = speed.Station, value = speed.Value, comment = speed.Comment })
    .OrderBy(speed => speed.station)
    .ThenBy(speed => speed.value)
    .ThenBy(speed => speed.comment, StringComparer.Ordinal)
    .ToArray();
if (savedSpeeds.Length != expectedSpeedRecords.Length)
    return RejectWrite("Design-speed count no longer matches the fresh audit.");
for (var index = 0; index < savedSpeeds.Length; index++)
{
    var actual = savedSpeeds[index];
    var expected = expectedSpeedRecords.OrderBy(speed => speed.station).ThenBy(speed => speed.value).ThenBy(speed => speed.comment, StringComparer.Ordinal).ElementAt(index);
    if (Math.Abs(actual.station - expected.station) > tolerance
        || Math.Abs(actual.value - expected.value) > tolerance
        || actual.comment != expected.comment)
        return RejectWrite("Design-speed record no longer matches the fresh audit.", new { index });
}

// No return after this point: any mismatch must throw so the host transaction aborts.
var originalHandle = alignment.Handle.ToString();
var originalName = alignment.Name;
var originalLayer = alignment.Layer;
var originalStyleId = alignment.StyleId;
var originalDescription = alignment.Description;
var originalStartingStation = alignment.StartingStation;

double StartDirectionOf(AlignmentSubEntity primitive)
{
    if (primitive is AlignmentSubEntityLine line) return line.Direction;
    if (primitive is AlignmentSubEntityArc arc) return arc.StartDirection;
    if (primitive is AlignmentSubEntitySpiral spiral) return spiral.StartDirection;
    throw new InvalidOperationException("Unsupported constructed primitive type.");
}

double EndDirectionOf(AlignmentSubEntity primitive)
{
    if (primitive is AlignmentSubEntityLine line) return line.Direction;
    if (primitive is AlignmentSubEntityArc arc) return arc.EndDirection;
    if (primitive is AlignmentSubEntitySpiral spiral) return spiral.EndDirection;
    throw new InvalidOperationException("Unsupported constructed primitive type.");
}

int VerifyReplacementGeometry()
{
    if (alignment.Entities.Count != plannedItems.Length)
        throw new InvalidOperationException("Top-level entity count differs from the bounded replacement plan.");

    AlignmentSubEntity previous = null;
    var verifiedCount = 0;
    var directPairs = 0;
    for (var order = 0; order < alignment.Entities.Count; order++)
    {
        var entity = alignment.Entities.GetEntityByOrder(order);
        if (entity == null || entity.SubEntityCount != 1)
            throw new InvalidOperationException("Replacement is not a one-to-one connected primitive chain at index " + order + ".");

        var actual = entity[0];
        var planned = plannedItems[verifiedCount];
        if (!SamePoint(actual.StartPoint, planned.start) || !SamePoint(actual.EndPoint, planned.end)
            || Math.Abs(actual.Length - planned.length) > tolerance
            || !SameDirection(StartDirectionOf(actual), planned.startDirection)
            || !SameDirection(EndDirectionOf(actual), planned.endDirection))
            throw new InvalidOperationException("Constructed primitive geometry or direction mismatch at index " + verifiedCount + ".");

        if (planned.kind == "line")
        {
            if (!(actual is AlignmentSubEntityLine))
                throw new InvalidOperationException("Constructed primitive is not the planned line at index " + verifiedCount + ".");
        }
        else if (planned.kind == "curve")
        {
            var arc = actual as AlignmentSubEntityArc;
            if (arc == null || Math.Abs(arc.Radius - planned.radius) > tolerance || arc.Clockwise != planned.clockwise)
                throw new InvalidOperationException("Constructed primitive is not the planned curve at index " + verifiedCount + ".");
        }
        else
        {
            var spiral = actual as AlignmentSubEntitySpiral;
            if (spiral == null || spiral.SpiralDefinition != SpiralType.Clothoid
                || spiral.CurveType != planned.curveType
                || !SameRadius(spiral.RadiusIn, planned.radiusIn)
                || !SameRadius(spiral.RadiusOut, planned.radiusOut))
                throw new InvalidOperationException("Constructed primitive is not the planned clothoid at index " + verifiedCount + ".");
            if (previous is AlignmentSubEntitySpiral) directPairs++;
        }

        if (previous != null && (!SamePoint(previous.EndPoint, actual.StartPoint)
            || !SameDirection(EndDirectionOf(previous), StartDirectionOf(actual))))
            throw new InvalidOperationException("Constructed chain is not position- and tangent-continuous at index " + verifiedCount + ".");
        previous = actual;
        verifiedCount++;
    }
    if (verifiedCount != plannedItems.Length)
        throw new InvalidOperationException("Replacement primitive enumeration is incomplete.");
    return directPairs;
}

void VerifyRetainedState()
{
    if (alignment.Handle.ToString() != originalHandle || alignment.Name != originalName
        || alignment.Layer != originalLayer || alignment.StyleId != originalStyleId
        || alignment.Description != originalDescription
        || Math.Abs(alignment.StartingStation - originalStartingStation) > tolerance
        || Math.Abs(alignment.StartingStation) > 1e-9
        || alignment.StationEquations.Count != 0
        || alignment.AlignmentType.ToString() != "Centerline"
        || alignment.UseDesignSpeed != expectedUseDesignSpeed)
        throw new InvalidOperationException("Alignment identity, metadata, station state, type, or design-speed mode changed during replacement.");
    if (preserveEndpoints && (!SameAlignmentPoint(alignment.StartPoint, expectedStart)
        || !SameAlignmentPoint(alignment.EndPoint, expectedEnd)))
        throw new InvalidOperationException("Endpoint-preservation check failed after replacement.");
}

alignment.UpgradeOpen();
var entities = alignment.Entities;
entities.Clear();
var hasPreviousEntity = false;
var previousEntityId = 0;

for (var index = 0; index < plannedItems.Length; index++)
{
    var planned = plannedItems[index];
    AlignmentEntity created;
    if (planned.kind == "line")
    {
        created = hasPreviousEntity
            ? entities.AddFixedLine(previousEntityId, new Point3d(planned.start.X, planned.start.Y, 0.0), new Point3d(planned.end.X, planned.end.Y, 0.0))
            : entities.AddFixedLine(new Point3d(planned.start.X, planned.start.Y, 0.0), new Point3d(planned.end.X, planned.end.Y, 0.0));
    }
    else if (planned.kind == "curve")
    {
        created = entities.AddFixedCurve(previousEntityId, new Point3d(planned.start.X, planned.start.Y, 0.0), new Point3d(planned.middle.X, planned.middle.Y, 0.0), new Point3d(planned.end.X, planned.end.Y, 0.0));
    }
    else
    {
        created = entities.AddFixedSpiral(previousEntityId, new Point3d(planned.start.X, planned.start.Y, 0.0), new Point3d(planned.pi.X, planned.pi.Y, 0.0), planned.radius, planned.transitionLength, planned.curveType.Value, planned.clockwise, SpiralType.Clothoid);
    }
    if (created == null)
        throw new InvalidOperationException("Fixed primitive construction returned null at index " + index + ".");
    previousEntityId = created.EntityId;
    hasPreviousEntity = true;
}

var directSpiralPairCount = VerifyReplacementGeometry();
VerifyRetainedState();

for (var index = alignment.DesignSpeeds.Count - 1; index >= 0; index--)
    alignment.DesignSpeeds.Remove(index);
if (alignment.DesignSpeeds.Count != 0)
    throw new InvalidOperationException("Could not clear design-speed records for scalar restoration.");
foreach (var speed in savedSpeeds)
{
    var restored = alignment.DesignSpeeds.Add(speed.station, speed.value);
    restored.Comment = speed.comment;
}
var restoredSpeeds = alignment.DesignSpeeds.Cast<DesignSpeed>()
    .Select(speed => new { station = speed.Station, value = speed.Value, comment = speed.Comment })
    .OrderBy(speed => speed.station)
    .ThenBy(speed => speed.value)
    .ThenBy(speed => speed.comment, StringComparer.Ordinal)
    .ToArray();
if (restoredSpeeds.Length != savedSpeeds.Length)
    throw new InvalidOperationException("Design-speed count changed during restoration.");
for (var index = 0; index < restoredSpeeds.Length; index++)
{
    if (Math.Abs(restoredSpeeds[index].station - savedSpeeds[index].station) > tolerance
        || Math.Abs(restoredSpeeds[index].value - savedSpeeds[index].value) > tolerance
        || restoredSpeeds[index].comment != savedSpeeds[index].comment)
        throw new InvalidOperationException("Design-speed scalar restoration mismatch at index " + index + ".");
}
directSpiralPairCount = VerifyReplacementGeometry();
VerifyRetainedState();

return new {
    success = true,
    alignment = new {
        handle = alignment.Handle.ToString(), name = alignment.Name, layer = alignment.Layer,
        style = alignment.StyleName,
        startStation = alignment.StartingStation, endStation = alignment.EndingStation
    },
    replacement = new { primitiveCount = plannedItems.Length, directSpiralPairCount, endpointsPreserved = preserveEndpoints },
    designSpeeds = new { restored = true, count = restoredSpeeds.Length },
    standardCompliance = "not_evaluated",
    liveVerification = "unverified_pending_guarded_save_and_independent_reopen"
};
```

## Native editing behavior and limits

- The direct corridor dependency check visits main and offset axes and mapped target IDs in
  this drawing. Feature-line branches have no alignment axis but can still contain targets.
  An incomplete scan refuses this whole-alignment replacement. Verify other dependencies and
  references in external drawings separately.

- The replacement clears and rebuilds the target's complete horizontal entity collection in the same alignment object. Its handle, name, style, layer, description, and starting station are checked after construction, but top-level entity identities and original constraint relationships are not preserved.
- The template uses native `AddFixedLine`, `AddFixedCurve`, and `AddFixedSpiral` calls. It verifies every constructed primitive's type, endpoint, length, radius/direction where relevant, and tangent continuity using a separate angular tolerance. For a reverse S-C-S-S-C-S group, place the out-spiral and in-spiral next to each other in the plan with the same joined endpoint; do not insert an artificial tangent. The template never invents unplanned geometry.
- A successful live case also used `AddFreeSCS` for an independently planned initial SCS between two fixed tangents. That is a separate, constraint-driven prefix operation: a whole-chain fixed replacement does not preserve that free-SCS constraint. Do not substitute either failed free-SCSSCS solver variant as this recipe's default.
- Design-speed wrappers showed station drift when retained across geometry replacement in the exercised case. The internal cause is **Unverified**. This template therefore captures only station/value/comment scalars, removes records by reverse index after all geometry is built, adds them again, restores comments, and verifies the result.
- **Input form (2026-12-02):** the audit baseline and plan became bindable rows so the recipe runs by name. The template turns them into the same points and values the earlier form held; the checks, construction and verification below are unchanged. **Proven live (2026-12-02, run by name):** a one-line siteless alignment with two design speeds was replaced by the eight-primitive L-S-C-S-S-C-S-L chain with backup and save; the saved file, read without opening it, held the planned geometry, spiral types and both speeds with comments, and a stale audit was refused (`docs/validation/fixed-primitive-run-by-name-27dfca4-2026-12-02.md`).
- **Proven in one scoped live case (2026-09-03, earlier input form):** the unchanged template body, bound to a fresh audited independent synthetic centreline, built an eight-primitive `L-S-C-S-S-C-S-L` chain on its first execution in Civil 3D 2025 Hungary. Geometry, endpoints, source, alignment identity/metadata and two scalar speed records survived a guarded save and independent close/reopen; the reopened compact readback kept `DBMOD=0`. This is not proof for every valid input or a time/token-saving benchmark. Non-zero or equation stations, superelevation, design criteria, dependent objects, live rollback rejection paths and standards compliance remain unsupported or **Unverified** as scoped above.
- **Dirty-state caution:** the fuller baseline audit and first post-write inspection observed a dirty drawing flag in that test. A guarded no-geometry save restored clean state before replacement and before reopen; the exact source of the flag remains **Unverified**. Recheck `DBMOD` and use the authorized save/reconciliation workflow rather than ignoring a dirty result, repeating geometry writes, or assuming all read-only getters are side-effect-free.
