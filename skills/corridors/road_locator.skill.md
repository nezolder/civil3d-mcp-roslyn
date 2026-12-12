---
name: road_locator
category: corridors
description: Find possible corridor baselines and raw stations near one XY point, including several branches at a crossing or along a returning alignment
requires_write: false
aliases: ["melyik út és szelvény van a pont közelében", "koordináta alapján közeli nyomvonalak és nyomtervek", "kereszteződésnél több szelvény és útág", "nearest road branches at XY", "ambiguous projection near crossing alignments", "which corridor at these coordinates"]
workflow_tags: ["geometry_query", "coordinate_conversion", "source_state"]
tested_civil_version: "2025"
validation_summary: "Live 2025 on 174834f verified a tangent at +3 m offset. The exact projected key missed while nearBuiltKey identified 50. Arcs and multiple branches tested offline."
parameters:
  - name: x
    type: double
    required: true
    description: Easting in drawing coordinates
  - name: y
    type: double
    required: true
    description: Northing in drawing coordinates
  - name: radius
    type: double
    required: true
    description: Maximum absolute perpendicular offset in drawing units
  - name: corridorHandle
    type: string
    required: false
    description: Restrict the search to this corridor (default all main corridor baselines)
  - name: alignmentHandle
    type: string
    required: false
    description: Search a single full alignment independently of corridors, including a standalone axis
  - name: candidateOffset
    type: int
    required: false
    description: Zero-based position in candidates ordered by absolute offset (default 0)
  - name: limit
    type: int
    required: false
    description: Candidate page size from 1 to 100 (default 10)
---

## Code Template

```csharp
var x = double.NaN;
var y = double.NaN;
var radius = double.NaN;
var corridorHandle = "";
var alignmentHandle = "";
var candidateOffset = 0;
var limit = 10;
if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(radius) || radius < 0 ||
    candidateOffset < 0 || limit < 1 || limit > 100)
    return new { success = false, error = "Use finite XY, a nonnegative radius and candidateOffset, and limit 1 to 100." };
var standalone = !string.IsNullOrWhiteSpace(alignmentHandle);
var specific = !string.IsNullOrWhiteSpace(corridorHandle);
if (specific && standalone) return new { success = false, error = "Select a corridor or an independent alignment." };

// Host access starts here.
var culture = System.Globalization.CultureInfo.InvariantCulture;
var id = ObjectId.Null;
if ((specific || standalone) && (!long.TryParse((standalone ? alignmentHandle : corridorHandle).Trim(),
    System.Globalization.NumberStyles.HexNumber, culture, out var value) || value <= 0 ||
    !Database.TryGetObjectId(new Handle(value), out id) || id.IsErased))
    return new { success = false, error = "The selected handle must exist in this drawing." };
if (standalone && !(Transaction.GetObject(id, OpenMode.ForRead) is Alignment) ||
    specific && !(Transaction.GetObject(id, OpenMode.ForRead) is Corridor))
    return new { success = false, error = "The handle identifies a different kind of object." };

var diagnostics = new Dictionary<string, int>();
var examples = new List<object>();
void Issue(string issue, string handle)
{
    diagnostics.TryGetValue(issue, out var count);
    diagnostics[issue] = count + 1;
    if (examples.Count < 8) examples.Add(new { issue, handle });
}
bool Warning(Autodesk.Civil.DatabaseServices.Entity obj) => obj.IsReferenceObject &&
    (!obj.IsReferenceValid || !obj.IsReferencedSourceExisting || obj.IsReferenceStale);
string Key(double? s) => s.HasValue ? Road.StationKey(s.Value) : null;
string HandleOf(ObjectId objectId) => objectId.IsNull ? null : objectId.Handle.ToString();
var axes = new Dictionary<ObjectId, List<(Corridor corridor, Baseline baseline)>>();
var baselines = 0;
if (standalone) axes[id] = new List<(Corridor, Baseline)>();
else
{
    var selected = specific ? new[] { id } : CivilDoc.CorridorCollection.Cast<ObjectId>().ToArray();
    foreach (var corridorId in selected)
    {
        try
        {
            var c = (Corridor)Transaction.GetObject(corridorId, OpenMode.ForRead);
            if (Warning(c)) Issue("corridorReference", HandleOf(corridorId));
            foreach (Baseline b in c.Baselines)
            {
                baselines++;
                try
                {
                    if (b.IsFeatureLineBased()) { Issue("featureLineBaseline", HandleOf(corridorId)); continue; }
                    var axisId = b.AlignmentId;
                    if (axisId.IsNull) { Issue("missingAlignment", HandleOf(corridorId)); continue; }
                    if (!axes.TryGetValue(axisId, out var uses)) axes[axisId] = uses = new List<(Corridor, Baseline)>();
                    uses.Add((c, b));
                }
                catch (System.Exception ex) when (ex is not OperationCanceledException) { Issue("baselineRead", HandleOf(corridorId)); }
            }
        }
        catch (System.Exception ex) when (ex is not OperationCanceledException) { Issue("corridorRead", HandleOf(corridorId)); }
    }
}

var results = new List<(double distance, string axis, double station, string branch, object row)>();
var projected = 0;
foreach (var entry in axes)
{
    var handle = HandleOf(entry.Key);
    try
    {
        var axis = (Alignment)Transaction.GetObject(entry.Key, OpenMode.ForRead);
        var suspect = Warning(axis);
        if (suspect) Issue("alignmentReference", handle);
        var checks = new List<(double station, double offset, string method)>();
        var partial = false;
        var centre = false;
        void Unknown(string cause) { partial = true; Issue(cause, handle); }
        void Confirm(double raw, double offset, string method)
        {
            if (!double.IsFinite(raw) || !double.IsFinite(offset)) { Unknown("nonFinite"); return; }
            if (Math.Abs(offset) > radius + 1e-8) return;
            double backX = 0, backY = 0;
            axis.PointLocation(raw, offset, ref backX, ref backY);
            var error = Math.Sqrt((backX - x) * (backX - x) + (backY - y) * (backY - y));
            if (!double.IsFinite(error) || error > 1e-6) { Unknown("xyMismatch"); return; }
            checks.Add((raw, offset, method));
        }
        // Keep distinct normal feet on different parts of a returning axis.
        // Confirm every proposed station and signed offset against Civil.
        try
        {
            var entities = axis.Entities;
            var expected = axis.StartingStation;
            if (!double.IsFinite(expected) || !double.IsFinite(axis.EndingStation)) Unknown("invalidAxis");
            if (entities.Count == 0) Unknown("noEntities");
            for (var i = 0; i < entities.Count; i++)
            {
                var e = entities.GetEntityByOrder(i);
                if (e.SubEntityCount < 1) Unknown("missingPart");
                for (var j = 0; j < e.SubEntityCount; j++)
                {
                    try
                    {
                        var part = e[j];
                        var a = part.StartPoint;
                        var b = part.EndPoint;
                        var first = part.StartStation;
                        var last = part.EndStation;
                        if (!double.IsFinite(first) || !double.IsFinite(last) || last <= first)
                        { Unknown("invalidRange"); continue; }
                        if (Math.Abs(first - expected) > 1e-6) Unknown("stationGap");
                        expected = last;
                        var path = Road.OffsetPath();
                        if (part is AlignmentSubEntityArc arc)
                            path.Arc(a.X, a.Y, b.X, b.Y, arc.CenterPoint.X, arc.CenterPoint.Y, arc.Clockwise);
                        else if (part is AlignmentSubEntityLine) path.Line(a.X, a.Y, b.X, b.Y);
                        else { Unknown("unsupportedPart"); continue; }
                        if (Math.Abs(path.Length - (last - first)) > 1e-6)
                        { Unknown("stationLengthMismatch"); continue; }
                        var normal = path.Project(x, y, radius);
                        if (normal.Indeterminate) { centre = true; Unknown("arcCentre"); continue; }
                        foreach (var foot in normal.Feet)
                        {
                            var raw = foot.Along <= 1e-8 ? first : foot.Along >= path.Length - 1e-8 ? last : first + foot.Along;
                            Confirm(raw, foot.Offset, part is AlignmentSubEntityLine ? "line" : "arc");
                        }
                    }
                    catch (System.Exception ex) when (ex is not OperationCanceledException) { Unknown("partRead"); }
                }
            }
            if (Math.Abs(expected - axis.EndingStation) > 1e-6) Unknown("stationGap");
        }
        catch (System.Exception ex) when (ex is not OperationCanceledException) { Unknown("entityRead"); }
        if (partial && !centre)
        {
            try
            {
                double raw = 0, nativeOffset = 0;
                axis.StationOffset(x, y, ref raw, ref nativeOffset);
                Confirm(raw, nativeOffset, "native");
            }
            catch (Autodesk.Civil.PointNotOnEntityException) { }
            catch (System.Exception ex) when (ex is not OperationCanceledException) { Issue("nativeProjection", handle); }
        }
        var feet = new List<(double station, double offset, string method)>();
        foreach (var hit in checks.OrderBy(s => s.station))
        {
            if (feet.Count > 0 && Math.Abs(feet[feet.Count - 1].station - hit.station) < 1e-8
                && Math.Abs(feet[feet.Count - 1].offset - hit.offset) < 1e-8) continue;
            feet.Add(hit);
        }
        projected += feet.Count;
        if (feet.Count == 0) continue;
        var displays = new Dictionary<double, string>();
        foreach (var hit in feet)
        {
            try { displays[hit.station] = axis.GetStationStringWithEquations(hit.station); }
            catch (System.Exception ex) when (ex is not OperationCanceledException) { Issue("display", handle); }
            if (standalone) results.Add((Math.Abs(hit.offset), handle, hit.station, "", new {
                alignmentHandle = handle, alignment = axis.Name, stationKey = Key(hit.station),
                display = displays.GetValueOrDefault(hit.station), hit.offset, hit.method, referenceWarning = suspect
            }));
        }
        foreach (var (c, b) in entry.Value)
        {
            try
            {
                var branch = b.BaselineGuid.ToString();
                var start = b.StartStation;
                var end = b.EndStation;
                if (!double.IsFinite(start) || !double.IsFinite(end) || end < start || b.BaselineGuid == Guid.Empty)
                { Issue("invalidBaseline", c.Handle.ToString()); continue; }
                var matched = feet.Where(f => f.station >= start && f.station <= end).ToArray();
                if (matched.Length == 0) continue;
                Civil3DMcpPlugin.BuiltStationIndex built = null;
                try
                {
                    built = Road.Stations(c.IsReferenceObject
                        ? b.BaselineRegions.Cast<BaselineRegion>().SelectMany(r => r.AppliedAssemblies.Stations())
                        : b.SortedStations());
                }
                catch (System.Exception ex) when (ex is not OperationCanceledException) { Issue("builtStations", c.Handle.ToString()); }
                foreach (var hit in matched)
                {
                    var snap = built?.Locate(hit.station);
                    // Projection can differ from a built key by a few ULPs. Offer a
                    // single key for inspection without changing the exact lookup.
                    string nearBuiltKey = null;
                    if (snap?.Status == "notBuilt")
                    {
                        const double allowance = 1e-8;
                        var nearby = built.Between(Math.Max(start, hit.station - allowance), Math.Min(end, hit.station + allowance))
                            .Where(s => Math.Abs(s - hit.station) <= allowance).Take(2).ToArray();
                        if (nearby.Length == 1) nearBuiltKey = Key(nearby[0]);
                    }
                    var regions = b.BaselineRegions.Cast<BaselineRegion>()
                        .Where(r => hit.station >= r.StartStation && hit.station <= r.EndStation)
                        .Select(r => r.RegionGUID.ToString()).ToArray();
                    results.Add((Math.Abs(hit.offset), handle, hit.station, branch, new {
                        corridorHandle = c.Handle.ToString(), corridor = c.Name, baselineGuid = branch, baseline = b.Name,
                        alignmentHandle = handle, alignment = axis.Name, profileHandle = HandleOf(b.ProfileId),
                        stationKey = Key(hit.station), display = displays.GetValueOrDefault(hit.station), hit.offset, hit.method,
                        referenceWarning = suspect || Warning(c), outOfDate = c.IsOutOfDate, regions,
                        built = snap?.Status, nearBuiltKey, beforeKey = Key(snap?.Before), afterKey = Key(snap?.After)
                    }));
                }
            }
            catch (System.Exception ex) when (ex is not OperationCanceledException) { Issue("branchDetail", c.Handle.ToString()); }
        }
    }
    catch (System.Exception ex) when (ex is not OperationCanceledException) { Issue("axisRead", handle); }
}
var page = results.OrderBy(r => r.distance).ThenBy(r => r.axis, StringComparer.Ordinal).ThenBy(r => r.station)
    .ThenBy(r => r.branch, StringComparer.Ordinal).Skip(candidateOffset).Take(limit).Select(r => r.row).ToArray();
return new {
    success = true, scope = standalone ? "alignment" : "mainBaselines", x, y, radius,
    drawing = new { databaseFilename = Database.Filename, fingerprintGuid = Database.FingerprintGuid,
        storage = DrawingFile == null ? "active" : "saved", units = CivilDoc.Settings.DrawingSettings.UnitZoneSettings.DrawingUnits.ToString() },
    status = diagnostics.Count > 0 ? (results.Count == 0 ? "unknown" : "partial")
        : results.Count == 0 ? "noMatch" : "complete",
    baselines, axes = axes.Count, projected, total = results.Count,
    multiple = results.Count > 1 ? true : diagnostics.Count == 0 ? false : (bool?)null,
    candidateOffset, returned = page.Length,
    nextCandidateOffset = candidateOffset < results.Count - limit ? candidateOffset + limit : (int?)null,
    candidates = page, diagnostics, examples
};
```

## Usage Notes

- Supply XY in the drawing's coordinate system and a search radius in drawing units. With a corridor handle, search that corridor's main baselines. With neither handle, search main baselines across corridors. An alignment handle alone searches its full length without joining corridor uses.
- The result lists perpendicular feet on tangents and the nearer radial foot on each circular arc. Positive offset is to the right in increasing station order. End extensions, snapped endpoints, skew offsets, offset baselines and paths through an arc centre are excluded. The radius has a 1e-8 numeric allowance. Each returned pair agrees with the requested XY via PointLocation within 1e-6 drawing units.
- Shared tangent points are deduplicated at 1e-8. Distinct visits to the same XY retain separate raw station keys. Overlapping uses of an alignment by different main baselines remain separate candidates. Equal labels or distances cannot settle intent. Follow candidateOffset on an unchanged drawing. Check outer truncation.
- Feature-line baselines, unsupported parts such as spirals, unavailable properties and reference warnings make the scan incomplete. On incomplete plan geometry a single additional native projection may be available. A partial page or a single native match cannot establish uniqueness. At an arc centre the mapping is indeterminate.
- Pass the selected corridor handle, baseline GUID and raw station to `road_context`. The built status is an exact lookup only. A projection like `50.000000000000085` may return `built="notBuilt"` with `nearBuiltKey="50"`. This hint appears only for one distinct built key within 1e-8 drawing units on the same baseline. Verify its region and freshness before using it. The projected station and offset stay unchanged. Use `beforeKey` and `afterKey` with `road_section` to inspect nearby built stations. Projection alone cannot prove the pavement covers a point.
