---
name: corridor_elevation_check
category: corridors
description: Compare the built height of one coded edge with its elevation target (profile, 3D polyline or feature line) at every built station of a region, and find sections still built on an old target height
requires_write: false
aliases: ["magasságcél ellenőrzése a felépült nyomtervben", "burkolatszél magassága a célvonalhoz képest", "elavult célmagasság a korridorban", "corridor elevation target check", "built edge height against target profile", "corridor still holds old 3D polyline heights", "elevation target coverage along region"]
workflow_tags: ["geometry_query", "audit", "target_mapping"]
tested_civil_version: "2025"
validation_summary: "Live 2025.2.6: a lane edge against 3D polylines, feature lines without arcs and profiles agreed; a moved line showed as -0.25 until the rebuild. Targets with spirals and feature lines with arcs are answered as incompleteTargets. Surfaces unverified live."
parameters:
  - name: corridorHandle
    type: string
    required: true
    description: One corridor handle
  - name: regionGuid
    type: string
    required: true
    description: Exact region GUID from road_context or corridor_target_audit
  - name: regionSlot
    type: int
    required: true
    description: Zero-based Elevation slot within this region, as listed by corridor_target_audit
  - name: edgeCode
    type: string
    required: true
    description: Point code of the edge that the target drives, on the same subassembly
  - name: expectedLogicalName
    type: string
    required: false
    description: Recheck the logical parameter name from the target audit before sampling
  - name: exactCodes
    type: bool
    required: false
    description: Match the code verbatim, including case and spaces (default false)
  - name: tolerance
    type: double
    required: false
    description: Largest height difference that still agrees, in drawing units (default 0.001)
  - name: startStation
    type: double
    required: false
    accepts_station_key: true
    description: Inclusive raw start, default region start
  - name: endStation
    type: double
    required: false
    accepts_station_key: true
    description: Inclusive raw end, default region end
  - name: stationOffset
    type: int
    required: false
    description: Skip this many built stations in the window, default 0
  - name: maxStations
    type: int
    required: false
    description: Stations to inspect on this page, 1 to 2000, default 250
  - name: view
    type: string
    required: false
    description: exceptions (default) or rows for all inspected stations
  - name: limit
    type: int
    required: false
    description: Maximum rows and runs to display, 1 to 200, default 20
---

## Code Template

```csharp
var corridorHandle = "CORRIDOR_HANDLE";
var regionGuid = "REGION_GUID";
var regionSlot = -1;
var edgeCode = "POINT_CODE";
var expectedLogicalName = "";
var exactCodes = false;
var tolerance = 0.001;
var startStation = double.NaN;
var endStation = double.NaN;
var stationOffset = 0;
var maxStations = 250;
var view = "exceptions";
var limit = 20;

var compare = StringComparer.OrdinalIgnoreCase;
view = (view ?? "").Trim().ToLowerInvariant();
edgeCode = exactCodes ? edgeCode ?? "" : (edgeCode ?? "").Trim();
if (view != "exceptions" && view != "rows") return new { success = false, error = "Choose exceptions or rows." };
if (edgeCode.Length == 0 || edgeCode == "POINT_CODE") return new { success = false, error = "Give the point code of the edge that the target drives." };
if (double.IsInfinity(startStation) || double.IsInfinity(endStation) || endStation < startStation
    || !double.IsFinite(tolerance) || tolerance < 0 || stationOffset < 0 || maxStations < 1 || maxStations > 2000
    || limit < 1 || limit > 200 || regionSlot < 0)
    return new { success = false, error = "Use an ordered station window, a finite nonnegative tolerance and a valid page and slot." };
if (!Guid.TryParse(regionGuid, out var guid) || guid == Guid.Empty)
    return new { success = false, error = "Use a region GUID from road_context or corridor_target_audit." };
// Host access starts here.
if (!long.TryParse((corridorHandle ?? "").Trim(), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var value)
    || value <= 0 || !Database.TryGetObjectId(new Handle(value), out var corridorId) || corridorId.IsErased
    || !(Transaction.GetObject(corridorId, OpenMode.ForRead) is Corridor corridor))
    return new { success = false, error = "Use a corridor handle in this drawing." };

var found = new List<(Baseline b, BaselineRegion r)>();
foreach (Baseline b in corridor.Baselines)
    foreach (BaselineRegion r in b.BaselineRegions)
        if (r.RegionGUID == guid) found.Add((b, r));
if (found.Count != 1) return new { success = false, error = "Expected exactly one matching region.", matches = found.Count };
var (baseline, region) = found[0];
var mappings = region.GetTargets();
if (mappings.Count == 0 && DrawingFile != null)
    return new { success = false, error = "The targets of a region cannot be read from a file. Run this check in the open drawing." };
if (regionSlot >= mappings.Count) return new { success = false, error = "The slot is outside this region.", slots = mappings.Count };
var info = mappings[regionSlot];
var type = info.TargetType.ToString();
if (type != "Elevation" || (!string.IsNullOrWhiteSpace(expectedLogicalName) && !compare.Equals(expectedLogicalName.Trim(), info.LogicalName)))
    return new { success = false, error = "Select the intended Elevation parameter from corridor_target_audit.", logicalName = info.LogicalName, type };
var identity = new { corridor = corridor.Handle.ToString(), baseline = baseline.Name, regionGuid = guid, region = region.Name, regionSlot,
    logicalName = info.LogicalName, group = info.AssemblyGroupName, subassembly = info.SubassemblyName };
if (info.TargetIds.Count == 0)
    return new { success = true, status = "unassigned", identity, note = "An optional elevation target can be empty. Check the subassembly design." };
if (baseline.IsFeatureLineBased()) return new { success = true, status = "unsupportedBaseline", identity };
var axis = Transaction.GetObject(baseline.AlignmentId, OpenMode.ForRead) as Alignment;
var assembly = Transaction.GetObject(region.AssemblyId, OpenMode.ForRead) as Autodesk.Civil.DatabaseServices.Assembly;
if (axis == null || assembly == null) return new { success = false, error = "No horizontal alignment or assembly.", identity };
var parts = new List<ObjectId>();
foreach (AssemblyGroup group in assembly.Groups)
{
    if (!compare.Equals(info.AssemblyGroupName, group.Name)) continue;
    foreach (ObjectId partId in group.GetSubassemblyIds())
        if (Transaction.GetObject(partId, OpenMode.ForRead) is Autodesk.Civil.DatabaseServices.Subassembly sub && compare.Equals(sub.Name, info.SubassemblyName)) parts.Add(partId);
}
if (parts.Count != 1)
    return new { success = true, status = "unresolvedPart", identity, matches = parts.Count, note = "The slot must belong to one subassembly of a main assembly group." };

// Each source gives heights where a cross-section line meets it. An unreadable one can never prove a difference.
Civil3DMcpPlugin.OffsetPath Plan(Alignment alignment)
{
    var path = Road.OffsetPath();
    for (var i = 0; i < alignment.Entities.Count; i++)
    {
        var entity = alignment.Entities.GetEntityByOrder(i);
        for (var j = 0; j < entity.SubEntityCount; j++)
        {
            var seg = entity[j];
            if (seg is AlignmentSubEntityArc arc)
                path.Arc(seg.StartPoint.X, seg.StartPoint.Y, seg.EndPoint.X, seg.EndPoint.Y, arc.CenterPoint.X, arc.CenterPoint.Y, arc.Clockwise);
            else if (seg is AlignmentSubEntityLine) path.Line(seg.StartPoint.X, seg.StartPoint.Y, seg.EndPoint.X, seg.EndPoint.Y);
            else throw new NotSupportedException("The target profile's alignment has a spiral.");
        }
    }
    return path;
}
var sources = new List<(string handle, string type, string error, List<Point3d> line, Profile profile, Alignment other, Civil3DMcpPlugin.OffsetPath path)>();
foreach (ObjectId id in info.TargetIds)
{
    var handle = id.IsNull ? null : id.Handle.ToString();
    string kind = null;
    try
    {
        var obj = Transaction.GetObject(id, OpenMode.ForRead);
        kind = obj.GetType().Name;
        if (obj is Autodesk.Civil.DatabaseServices.Entity entity && entity.IsReferenceObject && (!entity.IsReferenceValid || entity.IsReferenceStale))
            throw new InvalidOperationException("Stale or invalid reference.");
        if (obj is Profile profile)
        {
            var other = profile.AlignmentId == baseline.AlignmentId ? null : (Alignment)Transaction.GetObject(profile.AlignmentId, OpenMode.ForRead);
            sources.Add((handle, kind, null, null, profile, other, other == null ? null : Plan(other)));
            continue;
        }
        var line = new List<Point3d>();
        if (obj is Polyline3d spatial)
        {
            if (spatial.PolyType != Poly3dType.SimplePoly) throw new NotSupportedException("Fitted 3D polyline.");
            foreach (ObjectId item in spatial) line.Add(((PolylineVertex3d)Transaction.GetObject(item, OpenMode.ForRead)).Position);
            if (spatial.Closed && line.Count > 0) line.Add(line[0]);
        }
        else if (obj is FeatureLine feature)
        {
            if (feature.CurvesCount > 0) throw new NotSupportedException("Feature line with arcs.");
            foreach (Point3d p in feature.GetPoints(Autodesk.Civil.FeatureLinePointType.AllPoints)) line.Add(p);
            // A closed feature line may not repeat its first point: its own plan length tells.
            double PlanLength() => line.Skip(1).Select((p, i) => Math.Sqrt((p.X - line[i].X) * (p.X - line[i].X) + (p.Y - line[i].Y) * (p.Y - line[i].Y))).Sum();
            var full = feature.Length2D;
            var eps = Math.Max(1e-6, full * 1e-10);
            if (line.Count > 2 && PlanLength() + eps < full) line.Add(line[0]);
            if (!double.IsFinite(full) || Math.Abs(PlanLength() - full) > eps) throw new NotSupportedException("Feature line geometry could not be reproduced.");
        }
        else throw new NotSupportedException("Unsupported elevation target type.");
        if (line.Count < 2) throw new InvalidOperationException("Empty target line.");
        sources.Add((handle, kind, null, line, null, null, null));
    }
    catch (System.Exception ex) when (ex is not OperationCanceledException) { sources.Add((handle, kind, ex.Message, null, null, null, null)); }
}
var unreadable = sources.Count(s => s.error != null);

// Section line: from the axis point (x, y) along the unit normal (dx, dy), positive offset to the right.
// "along" collects the height ranges of target sides that run on the section line itself: any height between their ends can be the target there.
List<(int source, double? offset, double height)> Heights(double raw, double x, double y, double dx, double dy, List<(double low, double high)> along)
{
    var list = new List<(int, double?, double)>();
    for (var s = 0; s < sources.Count; s++)
    {
        var source = sources[s];
        if (source.error != null) continue;
        if (source.profile != null)
        {
            if (source.path == null)
            {
                if (raw >= source.profile.StartingStation - 1e-6 && raw <= source.profile.EndingStation + 1e-6)
                    list.Add((s, null, source.profile.ElevationAt(Math.Min(Math.Max(raw, source.profile.StartingStation), source.profile.EndingStation))));
                continue;
            }
            var hits = source.path.Intersect(x, y, dx, dy);
            // A piece of the target's alignment lies on the section line: its heights there stay open.
            if (hits.Overlap) along.Add((double.NegativeInfinity, double.PositiveInfinity));
            foreach (var offset in hits.Offsets)
            {
                double station = 0, off = 0;
                source.other.StationOffset(x + offset * dx, y + offset * dy, ref station, ref off);
                if (station >= source.profile.StartingStation && station <= source.profile.EndingStation)
                    list.Add((s, offset, source.profile.ElevationAt(station)));
            }
            continue;
        }
        for (var i = 1; i < source.line.Count; i++)
        {
            var (a, b) = (source.line[i - 1], source.line[i]);
            // Signed distances of the two ends from the section line; a crossing has opposite signs.
            var da = (a.X - x) * dy - (a.Y - y) * dx;
            var db = (b.X - x) * dy - (b.Y - y) * dx;
            if (Math.Abs(da) <= 1e-6 && Math.Abs(db) <= 1e-6)
            {
                foreach (var p in new[] { a, b }) list.Add((s, (p.X - x) * dx + (p.Y - y) * dy, p.Z));
                along.Add((Math.Min(a.Z, b.Z), Math.Max(a.Z, b.Z)));
                continue;
            }
            if (da == db || (da > 0 && db > 0) || (da < 0 && db < 0) || (da == 0 && i > 1)) continue;
            var t = da / (da - db);
            list.Add((s, (a.X + t * (b.X - a.X) - x) * dx + (a.Y + t * (b.Y - a.Y) - y) * dy, a.Z + t * (b.Z - a.Z)));
        }
    }
    return list;
}

var from = double.IsNaN(startStation) ? region.StartStation : Math.Max(startStation, region.StartStation);
var to = double.IsNaN(endStation) ? region.EndStation : Math.Min(endStation, region.EndStation);
var built = Road.Stations(corridor.IsReferenceObject ? region.AppliedAssemblies.Stations() : region.SortedStations());
var requested = from > to ? Array.Empty<double>() : built.Between(from, to).ToArray();
var first = Math.Min(requested.Length, stationOffset);
var last = first + Math.Min(requested.Length - first, maxStations);
var otherRanges = baseline.BaselineRegions.Cast<BaselineRegion>().Where(r => r.RegionGUID != guid).Select(r => (lo: r.StartStation, hi: r.EndStation)).ToArray();
var counts = new Dictionary<string, int>();
var labels = new HashSet<string>(StringComparer.Ordinal);
var rows = new List<object>();
var runs = new List<(string status, string first, string last, int count, double? worst)>();
int unknown = 0, exceptions = 0, previous = -2;
double? worst = null;
string worstStation = null;
void Report(int i, string status, double? offset, double? height, double? target, int? source, int crossings, string reason = null)
{
    var key = Road.StationKey(requested[i]);
    var delta = height - target;
    counts[status] = counts.TryGetValue(status, out var n) ? n + 1 : 1;
    if (status != "agrees" && status != "differs" && status != "noTarget") unknown++;
    if (delta.HasValue && (!worst.HasValue || Math.Abs(delta.Value) > Math.Abs(worst.Value))) { worst = delta; worstStation = key; }
    if (status != "agrees")
    {
        exceptions++;
        if (previous == i - 1 && runs[^1].status == status)
            runs[^1] = (status, runs[^1].first, key, runs[^1].count + 1, runs[^1].worst.HasValue && !(Math.Abs(delta ?? 0) > Math.Abs(runs[^1].worst.Value)) ? runs[^1].worst : delta);
        else runs.Add((status, key, key, 1, delta));
        previous = i;
    }
    if ((status != "agrees" || view == "rows") && rows.Count < limit)
        rows.Add(new { stationKey = key, status, edgeOffset = offset, builtHeight = height, targetHeight = target, delta, targetIndex = source, crossings, reason });
}
for (var i = first; i < last; i++)
{
    var raw = requested[i];
    if (otherRanges.Any(r => raw >= r.lo && raw <= r.hi)) { Report(i, "sharedStation", null, null, null, null, 0); continue; }
    try
    {
        var applied = baseline.GetAppliedAssemblyAtStation(raw);
        if (applied == null || applied.AssemblyId != region.AssemblyId) { Report(i, "assemblyMismatch", null, null, null, null, 0); continue; }
        var edges = new List<(double offset, double height)>();
        var occurrences = 0;
        foreach (AppliedSubassembly item in applied.GetAppliedSubassemblies())
        {
            if (item.SubassemblyId != parts[0]) continue;
            occurrences++;
            foreach (CalculatedPoint p in item.Points)
            {
                var codes = p.CorridorCodes;
                for (var c = 0; c < codes.Count; c++)
                {
                    if (!string.Equals(exactCodes ? codes[c] : codes[c]?.Trim(), edgeCode, exactCodes ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase)) continue;
                    labels.Add(codes[c]);
                    var edge = (p.StationOffsetElevationToBaseline.Y, p.XYZ.Z);
                    if (!edges.Any(e => Math.Abs(e.offset - edge.Y) <= 1e-9 && Math.Abs(e.height - edge.Z) <= 1e-9)) edges.Add(edge);
                }
            }
        }
        if (occurrences != 1) { Report(i, "unresolvedPart", null, null, null, null, 0); continue; }
        if (edges.Count != 1) { Report(i, edges.Count == 0 ? "missingCode" : "ambiguousCode", null, null, null, null, 0); continue; }
        var (offset, height) = edges[0];
        if (!double.IsFinite(offset) || !double.IsFinite(height)) throw new InvalidOperationException("Non-finite built point.");
        double x = 0, y = 0, rx = 0, ry = 0;
        axis.PointLocation(raw, 0, ref x, ref y);
        axis.PointLocation(raw, 1, ref rx, ref ry);
        var length = Math.Sqrt((rx - x) * (rx - x) + (ry - y) * (ry - y));
        if (!double.IsFinite(length) || Math.Abs(length - 1) > 1e-5) throw new InvalidOperationException("Cannot construct the unit section normal.");
        var along = new List<(double low, double high)>();
        var heights = Heights(raw, x, y, rx - x, ry - y, along);
        if (heights.Any(h => !double.IsFinite(h.height))) throw new InvalidOperationException("Non-finite target height.");
        if (heights.Count == 0) { Report(i, unreadable > 0 ? "incompleteTargets" : along.Count > 0 ? "targetAlongSection" : "noTarget", offset, height, null, null, 0); continue; }
        var nearest = heights.OrderBy(h => Math.Abs(h.height - height)).First();
        var agrees = Math.Abs(nearest.height - height) <= tolerance;
        var between = along.Any(range => height > range.low && height < range.high);
        Report(i, agrees ? "agrees" : unreadable > 0 ? "incompleteTargets" : between ? "targetAlongSection" : "differs", offset, height, nearest.height, nearest.source, heights.Count);
    }
    catch (System.Exception ex) when (ex is not OperationCanceledException) { Report(i, "readError", null, null, null, null, 0, ex.Message); }
}
var stale = corridor.IsOutOfDate || (corridor.IsReferenceObject && (corridor.IsReferenceStale || !corridor.IsReferenceValid));
var inspected = last - first;
var differs = counts.TryGetValue("differs", out var bad) ? bad : 0;
return new
{
    success = true,
    status = inspected == 0 ? "empty" : unknown > 0 || inspected < requested.Length ? "partial" : exceptions > 0 ? "differences" : "agrees",
    identity,
    drawing = new { databaseFilename = Database.Filename, fingerprintGuid = Database.FingerprintGuid, storage = DrawingFile == null ? "active" : "saved" },
    units = CivilDoc.Settings.DrawingSettings.UnitZoneSettings.DrawingUnits.ToString(),
    corridorOutOfDate = stale, rebuildEnabled = baseline.NeedsProcessing && region.NeedsProcessing,
    edgeCode, exactCodes, mergedCodes = !exactCodes && labels.Count > 1 ? labels.OrderBy(c => c, StringComparer.Ordinal).ToArray() : null, tolerance,
    targets = sources.Take(limit).Select((s, i) => new { index = i, s.handle, s.type, s.error }).ToList(), assigned = sources.Count, unreadable,
    builtInWindow = requested.Length, stationOffset = first, inspected, unknown, counts,
    worstDifference = worst, worstStation,
    nextStationOffset = last < requested.Length ? (int?)last : null,
    runCount = runs.Count, runs = runs.Take(limit).Select(r => new { r.status, firstKey = r.first, lastKey = r.last, r.count, worstDifference = r.worst }).ToList(),
    rowsComplete = rows.Count == (view == "rows" ? inspected : exceptions), rows,
    note = differs > 0 ? "The built edge is not at the target height there. Rebuild the corridor and check again; if it stays, the subassembly does not follow this target at those stations." : null
};
```

## Usage Notes

- Take `regionGuid`, `regionSlot` and `expectedLogicalName` from `corridor_target_audit`. `edgeCode` is the point the elevation target drives, for example the outer pavement edge; list the codes with `corridor_code_inventory`. Plan position of width targets belongs to `corridor_offset_check`.
- `differs` means that the edge was built at another height than the target has now. Typical reasons: the target line was changed after the last rebuild without the corridor being marked out of date, the subassembly holds a slope or width instead of the target, or another subassembly drives this code. Rebuild with `rebuild_corridors`, then run the check again.
- Heights come from: a profile on the baseline's own alignment at the same station; a profile on another alignment where the cross-section line meets that alignment (lines and arcs); straight 3D polylines and feature lines where they cross the section line. Feature lines with arcs, spirals and stale references are listed with an `error` and never lead to `differs`.
- With several targets a station agrees when any of them has the built height. The check does not know which one Civil 3D chose.
- `noTarget`: no target reaches this station, so the subassembly used its own default there. `sharedStation` is a region boundary where the applied assembly belongs to either region. `targetAlongSection`: the target runs along the cross-section line there, so no single target height can be named. For a 3D polyline or feature line it is reported only when the built height lies between the two ends of that side.
- The recipe only reads. `status` is `partial` when a station could not be judged or the page ended before the window did; continue with `nextStationOffset`.
