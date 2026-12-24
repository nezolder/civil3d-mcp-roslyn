---
name: corridor_offset_check
category: corridors
description: Check width or offset targets against built cross-sections, the applied attachment point, subassembly side and an optional edge code
requires_write: false
aliases: ["szélességcél lefedettség hibás oldal", "eltolási cél hol nem metszi a szelvényt", "nyomterv szélesítés célvonal burkolatszél", "missing width target intersections", "wrong side of attachment point", "offset target coverage along region", "which offset targets meet the built edge"]
workflow_tags: ["geometry_query", "audit", "target_mapping"]
tested_civil_version: "2025"
validation_summary: "Live 2025.2.6: a lane edge agreed with polylines, feature lines and alignments at every section but one on a shared boundary. Targets with spirals are answered as incompleteTargets. Offline: gaps, multiple candidates. Project corridors unverified."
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
    description: Zero-based Offset slot within this region, not a global mappingIndex
  - name: expectedLogicalName
    type: string
    required: false
    description: Recheck the logical parameter name from the target audit before sampling
  - name: subassemblyHandle
    type: string
    required: false
    description: Select one of several matching subassemblies in the region's main assembly
  - name: edgeCode
    type: string
    required: false
    description: Compare all offset intersections with this unique point on the same applied subassembly
  - name: exactCodes
    type: bool
    required: false
    description: Match project codes verbatim, including case and spaces. Use true with corridor_code_inventory (default false for existing clients).
  - name: edgeTolerance
    type: double
    required: false
    description: Absolute difference in drawing units for edge agreement, default 0.001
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
    description: exceptions (default) or rows for all inspected stations including controls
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
var expectedLogicalName = "";
var subassemblyHandle = "";
var edgeCode = "";
var exactCodes = false;
var edgeTolerance = 0.001;
var startStation = double.NaN;
var endStation = double.NaN;
var stationOffset = 0;
var maxStations = 250;
var view = "exceptions";
var limit = 20;

var culture = System.Globalization.CultureInfo.InvariantCulture;
var compare = StringComparer.OrdinalIgnoreCase;
view = (view ?? "").Trim().ToLowerInvariant();
edgeCode = exactCodes ? edgeCode ?? "" : (edgeCode ?? "").Trim();
var compareEdge = edgeCode.Length > 0;
if (view != "exceptions" && view != "rows")
    return new { success = false, error = "Choose exceptions or rows." };
if (double.IsInfinity(startStation) || double.IsInfinity(endStation) || endStation < startStation ||
    !double.IsFinite(edgeTolerance) || edgeTolerance < 0 || stationOffset < 0 || maxStations < 1 || maxStations > 2000 ||
    limit < 1 || limit > 200 || regionSlot < 0)
    return new { success = false, error = "Use an ordered station window, finite nonnegative tolerance and valid page and slot." };
if (!Guid.TryParse(regionGuid, out var guid) || guid == Guid.Empty)
    return new { success = false, error = "Use a region GUID from road_context or corridor_target_audit." };
if (!long.TryParse((corridorHandle ?? "").Trim(), System.Globalization.NumberStyles.HexNumber, culture, out var value)
    || value <= 0 || !Database.TryGetObjectId(new Handle(value), out var corridorId) || corridorId.IsErased
    || !(Transaction.GetObject(corridorId, OpenMode.ForRead) is Corridor corridor))
    return new { success = false, error = "Use a corridor handle in this drawing." };

var regions = new List<(Baseline b, BaselineRegion r)>();
foreach (Baseline b in corridor.Baselines)
    foreach (BaselineRegion r in b.BaselineRegions)
        if (r.RegionGUID == guid) regions.Add((b, r));
if (regions.Count != 1)
    return new { success = false, error = "Expected exactly one matching region.", matches = regions.Count };
var baseline = regions[0].b;
var region = regions[0].r;
var mappings = region.GetTargets();
if (mappings.Count == 0 && DrawingFile != null)
    return new { success = false, error = "The targets of a region cannot be read from a file. Run this check in the open drawing." };
if (regionSlot >= mappings.Count)
    return new { success = false, error = "The slot is outside this region.", slots = mappings.Count };
var info = mappings[regionSlot];
var logicalName = info.LogicalName;
var type = info.TargetType.ToString();
if (type != "Offset" || (!string.IsNullOrWhiteSpace(expectedLogicalName) && !compare.Equals(expectedLogicalName, logicalName)))
    return new { success = false, error = "Select the intended Offset parameter from corridor_target_audit.", logicalName, type };
var ids = info.TargetIds;
var assigned = ids.Count;
var identity = new { corridor = corridor.Handle.ToString(), baselineGuid = baseline.BaselineGuid,
    regionGuid = guid, regionSlot, logicalName, group = info.AssemblyGroupName, subassembly = info.SubassemblyName };
if (assigned == 0) return new { success = true, status = "unassigned", identity, assigned, inspected = 0,
    note = "An optional width target can be empty. Check the subassembly design." };
if (baseline.IsFeatureLineBased())
    return new { success = true, status = "unsupportedBaseline", identity, assigned, inspected = 0 };
var axis = Transaction.GetObject(baseline.AlignmentId, OpenMode.ForRead) as Alignment;
var assembly = Transaction.GetObject(region.AssemblyId, OpenMode.ForRead) as Autodesk.Civil.DatabaseServices.Assembly;
if (axis == null || assembly == null) return new { success = false, error = "No horizontal alignment or assembly.", identity };
var parts = new List<Autodesk.Civil.DatabaseServices.Subassembly>();
foreach (AssemblyGroup group in assembly.Groups)
{
    if (!compare.Equals(info.AssemblyGroupName, group.Name)) continue;
    foreach (ObjectId partId in group.GetSubassemblyIds())
    {
        var sub = Transaction.GetObject(partId, OpenMode.ForRead) as Autodesk.Civil.DatabaseServices.Subassembly;
        if (sub != null && compare.Equals(sub.Name, info.SubassemblyName)) parts.Add(sub);
    }
}
var candidates = parts.Where(p => string.IsNullOrWhiteSpace(subassemblyHandle)
    || compare.Equals(p.Handle.ToString(), subassemblyHandle.Trim())).ToList();
if (candidates.Count != 1)
    return new { success = true, status = "unresolvedPart", identity, assigned, inspected = 0,
        matchingGroupHandles = parts.Select(p => p.Handle.ToString()).ToArray(),
        note = "Check group and subassembly names. Only main assembly groups are supported." };
var part = candidates[0];
var side = part.HasSide ? part.Side.ToString() : null;
var sign = compare.Equals(side, "Left") ? -1 : compare.Equals(side, "Right") ? 1 : 0;
string choice = null;
bool? sameSide = null;
string optionError = null;
if (assigned >= 2)
{
    try { choice = info.TargetToOption.ToString(); sameSide = info.UseSameSideTarget; }
    catch (System.Exception ex) when (ex is not OperationCanceledException) { optionError = ex.GetType().Name; }
}

// Copy source geometry once per handle. A failed or unsupported source can
// never establish a gap, even if all the readable sources miss a station.
Civil3DMcpPlugin.OffsetPath Geometry(ObjectId id)
{
    var path = Road.OffsetPath();
    var obj = Transaction.GetObject(id, OpenMode.ForRead);
    if (obj is Autodesk.Civil.DatabaseServices.Entity entity &&
        entity.IsReferenceObject && (!entity.IsReferenceValid || entity.IsReferenceStale))
        throw new InvalidOperationException("Stale or invalid reference.");
    void Add(Point3d a, Point3d b, double bulge = 0) => path.Bulge(a.X, a.Y, b.X, b.Y, bulge);
    if (obj is Polyline line)
    {
        var z = line.Normal.Z;
        if (Math.Abs(Math.Abs(z) - 1) > 1e-12) throw new NotSupportedException("Inclined 2D polyline.");
        var n = line.NumberOfVertices;
        for (var i = 0; i < (line.Closed ? n : n - 1); i++)
            Add(line.GetPoint3dAt(i), line.GetPoint3dAt((i + 1) % n), Math.Sign(z) * line.GetBulgeAt(i));
    }
    else if (obj is Polyline2d legacy)
    {
        var z = legacy.Normal.Z;
        if (legacy.PolyType != Poly2dType.SimplePoly || Math.Abs(Math.Abs(z) - 1) > 1e-12)
            throw new NotSupportedException("Fitted or inclined 2D polyline.");
        var v = new List<(Point3d point, double bulge)>();
        foreach (ObjectId item in legacy)
        {
            var vertex = (Vertex2d)Transaction.GetObject(item, OpenMode.ForRead);
            v.Add((legacy.VertexPosition(vertex), vertex.Bulge * Math.Sign(z)));
        }
        for (var i = 0; i < (legacy.Closed ? v.Count : v.Count - 1); i++)
            Add(v[i].point, v[(i + 1) % v.Count].point, v[i].bulge);
    }
    else if (obj is Polyline3d spatial)
    {
        if (spatial.PolyType != Poly3dType.SimplePoly) throw new NotSupportedException("Fitted 3D polyline.");
        var v = new List<Point3d>();
        foreach (ObjectId item in spatial)
            v.Add(((PolylineVertex3d)Transaction.GetObject(item, OpenMode.ForRead)).Position);
        for (var i = 0; i < (spatial.Closed ? v.Count : v.Count - 1); i++) Add(v[i], v[(i + 1) % v.Count]);
    }
    else if (obj is FeatureLine feature)
    {
        var pi = feature.GetPoints(Autodesk.Civil.FeatureLinePointType.PIPoint);
        var length = feature.Length2D;
        var eps = Math.Max(1e-6, length * 1e-10);
        var curves = 0;
        void Segment(int i)
        {
            var bulge = feature.GetBulge(i);
            if (bulge != 0) curves++;
            Add(pi[i], pi[(i + 1) % pi.Count], bulge);
        }
        for (var i = 0; i + 1 < pi.Count; i++) Segment(i);
        // Some closed feature lines do not repeat the first PI in the list.
        if (pi.Count > 1 && path.Length + eps < length) Segment(pi.Count - 1);
        if (!double.IsFinite(length) || Math.Abs(path.Length - length) > eps || curves != feature.CurvesCount)
            throw new NotSupportedException("Feature line geometry could not be reproduced.");
    }
    else if (obj is Alignment align)
    {
        var entities = align.Entities;
        for (var i = 0; i < entities.Count; i++)
        {
            var e = entities.GetEntityByOrder(i);
            if (e.SubEntityCount < 1) throw new NotSupportedException("Missing alignment subentity.");
            for (var j = 0; j < e.SubEntityCount; j++)
            {
                var seg = e[j];
                var a = seg.StartPoint;
                var b = seg.EndPoint;
                if (seg is AlignmentSubEntityArc arc)
                    path.Arc(a.X, a.Y, b.X, b.Y, arc.CenterPoint.X, arc.CenterPoint.Y, arc.Clockwise);
                else if (seg is AlignmentSubEntityLine) path.Line(a.X, a.Y, b.X, b.Y);
                else throw new NotSupportedException("Non-circular target alignment geometry.");
            }
        }
        if (!double.IsFinite(align.Length) || Math.Abs(path.Length - align.Length) > Math.Max(1e-6, align.Length * 1e-10))
            throw new NotSupportedException("Alignment length does not match the extracted geometry.");
    }
    else throw new NotSupportedException("Unsupported offset target type.");
    if (path.Count == 0) throw new InvalidOperationException("Empty offset path.");
    return path;
}

var sources = new List<(string handle, Civil3DMcpPlugin.OffsetPath path, string error)>();
var paths = new Dictionary<ObjectId, Civil3DMcpPlugin.OffsetPath>();
foreach (ObjectId id in ids)
{
    string handle = null;
    try
    {
        if (id.IsNull) throw new InvalidOperationException("Null target ID.");
        handle = id.Handle.ToString();
        if (!paths.TryGetValue(id, out var path)) paths[id] = path = Geometry(id);
        sources.Add((handle, path, null));
    }
    catch (System.Exception ex) when (ex is not OperationCanceledException)
    {
        sources.Add((handle, null, ex.Message));
    }
}
if (sources.Count != assigned) return new { success = false, error = "Incomplete target list.", identity };
var unreadable = sources.Count(t => t.path == null);
var from = double.IsNaN(startStation) ? region.StartStation : Math.Max(startStation, region.StartStation);
var to = double.IsNaN(endStation) ? region.EndStation : Math.Min(endStation, region.EndStation);
var built = Road.Stations(corridor.IsReferenceObject ? region.AppliedAssemblies.Stations() : region.SortedStations());
var requested = from > to ? Array.Empty<double>() : built.Between(from, to).ToArray();
var first = Math.Min(requested.Length, stationOffset);
var last = first + Math.Min(requested.Length - first, maxStations);
var otherRanges = baseline.BaselineRegions.Cast<BaselineRegion>().Where(r => r.RegionGUID != guid)
    .Select(r => (lo: r.StartStation, hi: r.EndStation)).ToArray();
var rebuildEnabled = baseline.NeedsProcessing && region.NeedsProcessing;
var stale = corridor.IsOutOfDate ||
    (corridor.IsReferenceObject && (corridor.IsReferenceStale || !corridor.IsReferenceValid)) ||
    (axis.IsReferenceObject && (axis.IsReferenceStale || !axis.IsReferenceValid));
var summaries = new int[assigned, 5];
var rows = new List<object>();
var counts = new Dictionary<string, int>();
var edgeCounts = new Dictionary<string, int>();
var runs = new List<(string firstKey, string lastKey, int count, string status, string edge)>();
var exceptions = 0;
var unknown = 0;
var hitDetailsCut = false;
var labels = new HashSet<string>(StringComparer.Ordinal);
var previous = -2;
void Report(int i, string status, string edge, object detail, bool uncertain)
{
    if (uncertain) unknown++;
    counts[status] = counts.TryGetValue(status, out var n) ? n + 1 : 1;
    if (compareEdge) edgeCounts[edge] = edgeCounts.TryGetValue(edge, out var m) ? m + 1 : 1;
    var key = Road.StationKey(requested[i]);
    var attention = uncertain || status != "single" || (compareEdge && edge != "agrees");
    if (attention)
    {
        exceptions++;
        if (previous == i - 1 && runs.Last().status == status && runs.Last().edge == edge)
        {
            var run = runs.Last();
            runs[runs.Count - 1] = (run.firstKey, key, run.count + 1, status, edge);
        }
        else runs.Add((key, key, 1, status, edge));
        previous = i;
    }
    if ((attention || view == "rows") && rows.Count < limit)
        rows.Add(new { stationKey = key, status, edge, detail });
}
for (int i = first; i < last; i++)
{
    var raw = requested[i];
    if (otherRanges.Any(r => raw >= r.lo && raw <= r.hi))
    {
        Report(i, "sharedStation", "unknown", null, true);
        continue;
    }
    try
    {
        var applied = baseline.GetAppliedAssemblyAtStation(raw);
        if (applied == null || applied.AssemblyId != region.AssemblyId)
        {
            Report(i, "assemblyMismatch", "unknown", null, true);
            continue;
        }
        var found = new List<AppliedSubassembly>();
        foreach (AppliedSubassembly item in applied.GetAppliedSubassemblies())
            if (item.SubassemblyId == part.ObjectId) found.Add(item);
        if (found.Count != 1)
        {
            Report(i, "unresolvedPart", "unknown", new { occurrences = found.Count }, true);
            continue;
        }
        var sub = found[0];
        var origin = sub.OriginStationOffsetElevationToBaseline.Y;
        var edgeOffsets = new HashSet<double>();
        if (compareEdge)
        {
            foreach (CalculatedPoint p in sub.Points)
            {
                var codes = p.CorridorCodes;
                for (var c = 0; c < codes.Count; c++)
                    if (string.Equals(codes[c], edgeCode, exactCodes ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase))
                    {
                        edgeOffsets.Add(p.StationOffsetElevationToBaseline.Y);
                        labels.Add(codes[c]);
                    }
            }
        }
        double? observed = edgeOffsets.Count == 1 ? edgeOffsets.Single() : null;
        if (!double.IsFinite(origin) || (observed.HasValue && !double.IsFinite(observed.Value)))
            throw new InvalidOperationException("Non-finite applied offset.");
        double x = 0, y = 0, rx = 0, ry = 0;
        axis.PointLocation(raw, 0, ref x, ref y);
        axis.PointLocation(raw, 1, ref rx, ref ry);
        var dx = rx - x;
        var dy = ry - y;
        var length = Math.Sqrt(dx * dx + dy * dy);
        if (!double.IsFinite(length) || Math.Abs(length - 1) > 1e-5)
            throw new InvalidOperationException("Cannot construct the unit section normal.");
        var hits = new List<(int target, double offset, double relative, double? delta)>();
        var overlaps = false;
        var tested = new List<(int index, bool overlap, int count, int same, int edges)>();
        for (var j = 0; j < assigned; j++)
        {
            var path = sources[j].path;
            if (path == null) continue;
            var hit = path.Intersect(x, y, dx, dy);
            overlaps |= hit.Overlap;
            var matching = 0;
            var edges = 0;
            foreach (var offset in hit.Offsets)
            {
                var relative = offset - origin;
                if (sign * relative > 1e-8) matching++;
                var delta = observed - offset;
                if (delta.HasValue && Math.Abs(delta.Value) <= edgeTolerance) edges++;
                hits.Add((j, offset, relative, delta));
            }
            tested.Add((j, hit.Overlap, hit.Offsets.Length, matching, edges));
        }
        foreach (var item in tested)
        {
            summaries[item.index, 0]++;
            if (item.overlap) summaries[item.index, 1]++;
            if (item.count > 0) summaries[item.index, 2]++;
            if (item.same > 0) summaries[item.index, 3]++;
            if (item.edges > 0) summaries[item.index, 4]++;
        }
        var same = hits.Count(h => sign * h.relative > 1e-8);
        var opposite = hits.Count(h => sign * h.relative < -1e-8);
        var coincident = hits.Count(h => Math.Abs(h.relative) <= 1e-8);
        var edgeMatches = hits.Count(h => h.delta.HasValue && Math.Abs(h.delta.Value) <= edgeTolerance);
        var unresolved = unreadable > 0 || overlaps;
        var status = unreadable > 0 ? "incompleteTargets" : overlaps ? "overlap"
            : hits.Count == 0 ? "gap" : coincident == hits.Count ? "atAttachment"
            : opposite == hits.Count ? "oppositeOnly" : hits.Count > 1 ? "multiple" : "single";
        var edge = !compareEdge ? null : edgeOffsets.Count == 0 ? "missingCode" : edgeOffsets.Count > 1 ? "ambiguousCode"
            : unresolved ? "unknown" : edgeMatches == 0 ? "noAgreement" : edgeMatches > 1 ? "severalMatches" : "agrees";
        var show = rows.Count < limit && (view == "rows" || status != "single" || (compareEdge && edge != "agrees"));
        object details = null;
        if (show)
        {
            hitDetailsCut |= hits.Count > 20;
            details = new { origin, observed, intersections = hits.Count, overlap = overlaps,
                sameSide = sign == 0 ? (int?)null : same, oppositeSide = sign == 0 ? (int?)null : opposite, coincident,
                edgeMatches = observed.HasValue ? (int?)edgeMatches : null,
                hits = hits.Take(20).Select(h => new object[] { h.target, h.offset, h.relative, h.delta }).ToArray() };
        }
        Report(i, status, edge, details, unresolved || (compareEdge && !observed.HasValue));
    }
    catch (System.Exception ex) when (ex is not OperationCanceledException)
    {
        Report(i, "readError", "unknown", new { reason = ex.Message }, true);
    }
}
var inspected = last - first;
return new
{
    success = true, status = inspected == 0 ? "empty" : unknown > 0 || unreadable > 0 || optionError != null
        || inspected < requested.Length || stale || !rebuildEnabled ? "partial" : "complete",
    identity, drawing = new { databaseFilename = Database.Filename, fingerprintGuid = Database.FingerprintGuid,
        storage = DrawingFile == null ? "active" : "saved" },
    units = CivilDoc.Settings.DrawingSettings.UnitZoneSettings.DrawingUnits.ToString(), stale, rebuildEnabled,
    subassemblyHandle = part.Handle.ToString(), side, choice, useSameSideTarget = sameSide, optionError,
    assigned, unreadable, targetsComplete = assigned <= limit,
    targets = sources.Take(limit).Select((s, j) => new { index = j, handle = s.handle, error = s.error,
        checkedStations = summaries[j, 0], overlapStations = summaries[j, 1], hitStations = summaries[j, 2],
        sameSideStations = sign == 0 ? (int?)null : summaries[j, 3], edgeMatches = !compareEdge ? (int?)null : summaries[j, 4] }).ToList(),
    builtInWindow = requested.Length, stationOffset = first, inspected, unknown,
    nextStationOffset = last < requested.Length ? (int?)last : null,
    counts, edgeCode, exactCodes, mergedCodes = !exactCodes && labels.Count > 1 ? labels.OrderBy(c => c, StringComparer.Ordinal).ToArray() : null, edgeTolerance, edgeCounts, exceptions, hitDetailsCut,
    hitColumns = new[] { "targetIndex", "baselineOffset", "fromAttachment", "edgeMinusTarget" },
    runsComplete = runs.Count <= limit, runCount = runs.Count,
    runs = runs.Take(limit).Select(r => new { r.firstKey, r.lastKey, r.count, r.status, r.edge }).ToList(),
    rowsComplete = rows.Count == (view == "rows" ? inspected : exceptions), rows,
    note = "These are plan intersections at built stations. A matching edge alone cannot identify Civil's chosen target."
};
```

## Usage Notes

- Read `corridor_target_audit` for `regionGuid`, the region-local `regionSlot` and `parameterLogicalName`. Pass the latter as `expectedLogicalName` to catch a changed slot. A global `mappingIndex` is a position in an audit, not a local slot.
- Checks one Offset mapping in a main assembly group on an alignment-based baseline. A unique subassembly must match the group and subassembly names. When there are several, inspect `matchingGroupHandles` and the applied section before selecting the intended handle. No parameters or overrides are read from applied subassemblies.
- At each built station the positive direction comes from two alignment points at offsets 0 and 1. Offsets are signed along the infinite normal. Left and right for the subassembly are relative to its applied attachment point, which may be well away from the alignment. A missing Side parameter leaves side counts null. `oppositeOnly` reports geometry, not a design failure. See the [2025 target selection rules](https://help.autodesk.com/view/CIV3D/2025/ENU/?guid=GUID-1D60B4B8-622F-4889-98A4-4B5EE82B1658), including the possible first-target fallback.
- `gap` means all supported paths missed this sampled normal. `multiple` means several intersections, including repeated hits on a single path. `overlap` marks a target running along the section. Duplicate endpoints are merged per object within 1e-8 drawing units. Closed regions can have shared endpoints. The check leaves ambiguous region membership, changed assemblies, unreadable sources and missing or repeated applied instances unresolved.
- Optional `edgeCode` must identify a unique offset in that applied subassembly. The comparison uses the observed offset minus each target offset in drawing units. `agrees` means one geometric match. A match, a gap or multiple hits cannot establish which target Civil selected, whether it extrapolated, or whether the corridor is acceptable. Compare with `road_section` and `corridor_transition_audit` before editing.
- `mergedCodes` lists labels that differ only in upper and lower case and were treated as one code because `exactCodes` is false. If they are different edges or layers, repeat with `exactCodes: true`.
- Supports horizontal 2D polylines with bulges, simple 3D polylines, feature lines with reproducible PI, length and curve counts, and connected target alignments of lines and circular arcs. A spiral or a failed geometry check leaves the target unresolved. No terrain, profile or pipe targets are evaluated. A stale baseline or corridor leaves a partial result. An excluded baseline or region also leaves a partial result (`rebuildEnabled: false`), even if the corridor reports a current build. There is no interpolation between built stations.
- Counts include every visited station on this page. `limit` only shortens the summaries, runs and rows. Each detail row lists the first 20 isolated hits. For more detail, request `view: "rows"` on a smaller range. Keep selection inputs fixed with `nextStationOffset`. Inspect `status`, `unknown`, `stale`, `optionError`, `unreadable`, row and hit limits and the serializer's truncation flags separately.
