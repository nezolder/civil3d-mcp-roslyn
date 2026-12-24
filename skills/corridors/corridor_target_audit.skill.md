---
name: corridor_target_audit
category: corridors
description: Audit target mappings for one corridor handle with optional baseline and region name filters
requires_write: false
aliases: ["nyomterv targetkapcsolatok auditja", "corridor target mapping audit by baseline and region", "corridor target object mapping review", "célhozzárendelések nyomtervi régiónként", "corridor targets", "hiányzó célhozzárendelések, szélességcél és magasságcél", "missing width or elevation target assignment"]
workflow_tags: ["audit"]
tested_civil_version: "2025"
validation_summary: "Live 2025.2.6: polylines, feature lines, alignments, profiles and surfaces as targets, options, projection; missing subassembly files named; none from a file; an empty corridor left DBMOD unchanged. Offline: paging beyond 100 mappings. Self-surface dependencies unverified live."
parameters:
  - name: corridorHandle
    type: string
    required: true
    description: Hex handle of one existing Corridor
  - name: baselineNameFilter
    type: string
    required: false
    description: Optional exact baseline name filter
  - name: regionNameFilter
    type: string
    required: false
    description: Optional exact region name filter within matching baselines
  - name: baselineGuid
    type: string
    required: false
    description: Optional baseline GUID from road_context. Combined with the name filters.
  - name: regionGuid
    type: string
    required: false
    description: Optional region GUID from road_context to inspect only that region
  - name: targetLimit
    type: int
    required: false
    description: Maximum target mappings to return (default 100, 1-100)
  - name: targetObjectLimit
    type: int
    required: false
    description: Maximum target objects to show per mapping (default 20, 1-25). The audit inspects all.
  - name: targetOffset
    type: int
    required: false
    description: First matching mapping to show, zero-based. Use mappingIndex from a warning.
  - name: targetObjectOffset
    type: int
    required: false
    description: First target to show within each mapping, zero-based. Use objectIndex from a warning.
  - name: projectTargets
    type: bool
    required: false
    description: Also project the listed offset and elevation targets to the baseline alignment and report their station and offset range in the region (default false)
---

## Code Template

```csharp
string corridorHandle = "CORRIDOR_HANDLE";
string baselineNameFilter = "";
string regionNameFilter = "";
string baselineGuid = "";
string regionGuid = "";
int targetLimit = 100;
int targetObjectLimit = 20;
int targetOffset = 0;
int targetObjectOffset = 0;
bool projectTargets = false;

if (string.IsNullOrWhiteSpace(corridorHandle)
    || !System.Text.RegularExpressions.Regex.IsMatch(corridorHandle, "^[0-9A-Fa-f]{1,16}$")
    || !long.TryParse(corridorHandle, System.Globalization.NumberStyles.HexNumber,
        System.Globalization.CultureInfo.InvariantCulture, out var parsedHandle) || parsedHandle <= 0)
    return new { success = false, error = "corridorHandle must be a positive hexadecimal handle." };
if (targetLimit < 1 || targetLimit > 100 || targetObjectLimit < 1 || targetObjectLimit > 25)
    return new { success = false, error = "targetLimit must be 1-100 and targetObjectLimit must be 1-25." };
if (targetOffset < 0 || targetObjectOffset < 0)
    return new { success = false, error = "Offsets must be non-negative." };
if (baselineNameFilter == null || regionNameFilter == null
    || baselineNameFilter.Length > 256 || regionNameFilter.Length > 256)
    return new { success = false, error = "Name filters must be strings no longer than 256 characters." };
var byBaseline = !string.IsNullOrWhiteSpace(baselineGuid);
var byRegion = !string.IsNullOrWhiteSpace(regionGuid);
var baselineId = Guid.Empty;
var regionId = Guid.Empty;
if ((byBaseline && (!Guid.TryParse(baselineGuid, out baselineId) || baselineId == Guid.Empty))
    || (byRegion && (!Guid.TryParse(regionGuid, out regionId) || regionId == Guid.Empty)))
    return new { success = false, error = "Use non-empty GUIDs for baselineGuid and regionGuid." };

// Host access starts here.
ObjectId corridorId;
try
{
    corridorId = Database.GetObjectId(false, new Handle(System.Convert.ToInt64(corridorHandle, 16)), 0);
}
catch
{
    return new { success = false, error = "corridorHandle does not resolve to an object in this drawing.", corridorHandle };
}
if (corridorId.IsNull)
    return new { success = false, error = "corridorHandle does not resolve to an object in this drawing.", corridorHandle };

Corridor corridor;
try
{
    corridor = Transaction.GetObject(corridorId, OpenMode.ForRead) as Corridor;
}
catch (System.Exception error)
{
    return new { success = false, error = "corridorHandle could not be opened in this drawing.", errorType = error.GetType().Name, corridorHandle };
}
if (corridor == null || corridor.IsErased)
    return new { success = false, error = "corridorHandle must identify an existing Corridor.", corridorHandle };

var ownSurfaceIds = new HashSet<ObjectId>();
var ownSurfaceCount = 0;
var selfSurfaceCheckStatus = "complete";
try
{
    var ownSurfaces = corridor.CorridorSurfaces;
    ownSurfaceCount = ownSurfaces.Count;
    foreach (CorridorSurface ownSurface in ownSurfaces)
    {
        if (!ownSurface.SurfaceId.IsNull)
            ownSurfaceIds.Add(ownSurface.SurfaceId);
    }
}
catch (System.Exception error)
{
    selfSurfaceCheckStatus = "unknown";
}

var targetMappings = new List<object>();
var diagnostics = new List<object>();
var warnings = new List<object>();
var diagnosticCount = 0;
var warningCount = 0;
var targetMappingTotal = 0;
var targetIdsInReturnedMappings = 0;
var targetIdsInspectedInReturnedMappings = 0;
var targetIdsInspected = 0;
var targetObjectOpenErrorCount = 0;
var targetEnumerationErrorCount = 0;
var optionReadErrors = 0;
var unassignedMappings = 0;
var warningCounts = new Dictionary<string, int>(StringComparer.Ordinal);

void Warn(string code, string baselineName, string regionName, int? mappingIndex = null, int? objectIndex = null)
{
    warningCount++;
    warningCounts[code] = warningCounts.TryGetValue(code, out var previous) ? previous + 1 : 1;
    if (warnings.Count < 50)
        warnings.Add(new { code, baselineName, regionName, mappingIndex, objectIndex });
}

void Unavailable(string code, string baselineName, string regionName, System.Exception error, int? mappingIndex = null)
{
    targetEnumerationErrorCount++;
    diagnosticCount++;
    if (diagnostics.Count < 50)
        diagnostics.Add(new { code, baselineName, regionName, mappingIndex, errorType = error.GetType().Name });
}

if (selfSurfaceCheckStatus == "unknown")
    Warn("CORRIDOR_SURFACE_SCAN_FAILED", corridor.Name, null);

var baselineTotal = corridor.Baselines.Count;
var baselineMatched = 0;
var regionsInMatchedBaselines = 0;
var regionMatched = 0;

// The same target often recurs across regions. Open it once per transaction,
// count each assignment, and keep only detached data in the cache.
var cache = new Dictionary<ObjectId, (string handle, string type, string name, string error)>();
(string handle, string type, string name, string error) ReadTarget(ObjectId id)
{
    if (id.IsNull) return (null, null, null, "NullObjectId");
    if (cache.TryGetValue(id, out var cached)) return cached;
    string handle = null;
    try
    {
        handle = id.Handle.ToString();
        var obj = Transaction.GetObject(id, OpenMode.ForRead);
        var entity = obj as Autodesk.Civil.DatabaseServices.Entity;
        return cache[id] = (handle, obj.GetType().FullName, entity?.Name, null);
    }
    catch (System.Exception error) when (error is not OperationCanceledException)
    {
        return cache[id] = (handle, null, null, error.GetType().Name);
    }
}

// Stations and offsets of a target along one alignment, from up to about 400 points on it. A sampled range, not exact coverage.
var projected = new Dictionary<(ObjectId, ObjectId), (List<(double station, double offset)> points, string error)>();
(List<(double station, double offset)> points, string error) Project(ObjectId targetId, ObjectId alignmentId)
{
    if (projected.TryGetValue((targetId, alignmentId), out var known)) return known;
    var points = new List<(double station, double offset)>();
    string error = null;
    try
    {
        var axis = (Alignment)Transaction.GetObject(alignmentId, OpenMode.ForRead);
        var obj = Transaction.GetObject(targetId, OpenMode.ForRead);
        var line = new List<Point3d>();
        void Along(Alignment other, double from, double to)
        {
            for (var i = 0; i <= 200; i++)
            {
                double x = 0, y = 0;
                other.PointLocation(from + (to - from) * i / 200, 0, ref x, ref y);
                line.Add(new Point3d(x, y, 0));
            }
        }
        if (obj is Profile own && own.AlignmentId == alignmentId)
        {
            points.Add((own.StartingStation, 0));
            points.Add((own.EndingStation, 0));
        }
        else if (obj is Profile profile) Along((Alignment)Transaction.GetObject(profile.AlignmentId, OpenMode.ForRead), profile.StartingStation, profile.EndingStation);
        else if (obj is Alignment other) Along(other, other.StartingStation, other.EndingStation);
        else if (obj is Autodesk.AutoCAD.DatabaseServices.Curve curve && !(obj is Autodesk.Civil.DatabaseServices.Entity))
        {
            var length = curve.GetDistanceAtParameter(curve.EndParam);
            // An old-style 2D polyline has no point at its own full length, so the last one is the end point.
            for (var i = 0; i < 400; i++) line.Add(curve.GetPointAtDist(length * i / 400));
            line.Add(curve.EndPoint);
        }
        else if (obj is FeatureLine feature)
        {
            // Straight and curved sides; the bulge is the tangent of a quarter of the arc's angle, positive to the left.
            var vertices = feature.GetPoints(Autodesk.Civil.FeatureLinePointType.PIPoint).Cast<Point3d>().ToList();
            var perSide = Math.Max(1, 400 / Math.Max(1, vertices.Count - 1));
            double length = 0;
            void Side(int i)
            {
                var (a, b, bulge) = (vertices[i], vertices[(i + 1) % vertices.Count], feature.GetBulge(i));
                var (dx, dy, angle) = (b.X - a.X, b.Y - a.Y, 4 * Math.Atan(bulge));
                var chord = Math.Sqrt(dx * dx + dy * dy);
                var shift = bulge == 0 ? 0 : (1 - bulge * bulge) / (4 * bulge);
                var (cx, cy) = ((a.X + b.X) / 2 - dy * shift, (a.Y + b.Y) / 2 + dx * shift);
                length += bulge == 0 ? chord : chord / (2 * Math.Abs(Math.Sin(angle / 2))) * Math.Abs(angle);
                var parts = bulge == 0 ? perSide : Math.Max(8, perSide);
                for (var j = 0; j <= parts; j++)
                {
                    var t = (double)j / parts;
                    var (sin, cos) = (Math.Sin(angle * t), Math.Cos(angle * t));
                    line.Add(bulge == 0 ? new Point3d(a.X + dx * t, a.Y + dy * t, 0)
                        : new Point3d(cx + (a.X - cx) * cos - (a.Y - cy) * sin, cy + (a.X - cx) * sin + (a.Y - cy) * cos, 0));
                }
            }
            for (var i = 0; i + 1 < vertices.Count; i++) Side(i);
            var full = feature.Length2D;
            var eps = Math.Max(1e-6, full * 1e-10);
            // A closed feature line may not repeat its first point.
            if (vertices.Count > 1 && length + eps < full) Side(vertices.Count - 1);
            if (!double.IsFinite(full) || Math.Abs(length - full) > eps) throw new NotSupportedException("Feature line geometry could not be reproduced.");
        }
        else error = "Not a line, alignment or profile.";
        (double station, double offset)? At(Point3d p)
        {
            double station = 0, offset = 0;
            try { axis.StationOffset(p.X, p.Y, ref station, ref offset); }
            catch (System.Exception ex) when (ex is not OperationCanceledException) { return null; } // beyond the ends of the alignment
            return (station, offset);
        }
        (double station, double offset)? last = null;
        for (var i = 0; i < line.Count; i++)
        {
            var now = At(line[i]);
            // Where the target passes an end of the alignment, find the place itself, not only the next sample.
            if (i > 0 && now.HasValue != last.HasValue)
            {
                var (on, off) = now.HasValue ? (line[i], line[i - 1]) : (line[i - 1], line[i]);
                for (var round = 0; round < 40; round++)
                {
                    var middle = new Point3d((on.X + off.X) / 2, (on.Y + off.Y) / 2, 0);
                    if (At(middle).HasValue) on = middle; else off = middle;
                }
                points.Add(At(on).Value);
            }
            if (now.HasValue) points.Add(now.Value);
            last = now;
        }
        if (error == null && points.Count == 0) error = "No point of the target projects to the alignment.";
    }
    catch (System.Exception ex) when (ex is not OperationCanceledException) { error = ex.GetType().Name; }
    return projected[(targetId, alignmentId)] = (points, error);
}

void AuditMapping(Baseline baseline, BaselineRegion region, SubassemblyTargetInfo info, int mappingIndex, int regionSlot)
{
    var show = mappingIndex >= targetOffset && mappingIndex - targetOffset < targetLimit;
    var ids = info.TargetIds ?? throw new InvalidOperationException("TargetIds unavailable");
    var objects = show ? new List<object>() : null;
    var codes = show ? new HashSet<string>(StringComparer.Ordinal) : null;
    if (ids.Count == 0) unassignedMappings++;
    if (selfSurfaceCheckStatus != "complete") codes?.Add("SELF_SURFACE_CHECK_UNKNOWN");
    var inspected = 0;
    var type = info.TargetType.ToString();
    var seen = new HashSet<ObjectId>();
    foreach (ObjectId id in ids)
    {
        var index = inspected++;
        targetIdsInspected++;
        if (!id.IsNull && !seen.Add(id))
        {
            const string twice = "DUPLICATE_TARGET_OBJECT";
            codes?.Add(twice);
            Warn(twice, baseline.Name, region.Name, mappingIndex, index);
        }
        var target = ReadTarget(id);
        bool? own = ownSurfaceIds.Contains(id) ? true : selfSurfaceCheckStatus == "complete" ? false : null;
        if (own == true)
        {
            const string self = "POTENTIAL_SELF_CORRIDOR_SURFACE_TARGET";
            codes?.Add(self);
            Warn(self, baseline.Name, region.Name, mappingIndex, index);
        }
        if (target.error != null)
        {
            targetObjectOpenErrorCount++;
            var warning = id.IsNull ? "NULL_TARGET_OBJECT_ID" : "TARGET_OBJECT_OPEN_FAILED";
            codes?.Add(warning);
            Warn(warning, baseline.Name, region.Name, mappingIndex, index);
        }
        if (!show || index < targetObjectOffset || objects.Count >= targetObjectLimit) continue;
        object inRegion = null;
        if (projectTargets && target.error == null && (type == "Offset" || type == "Elevation"))
        {
            if (baseline.IsFeatureLineBased()) inRegion = new { error = "The baseline is a feature line." };
            else
            {
                var (points, error) = Project(id, baseline.AlignmentId);
                var ownProfile = points.Count == 2 && points.All(p => p.offset == 0);
                var inside = points.Where(p => p.station >= region.StartStation && p.station <= region.EndStation).ToList();
                var crosses = points.Count > 0 && points.Min(p => p.station) <= region.EndStation && points.Max(p => p.station) >= region.StartStation;
                inRegion = error != null ? new { error } : (object)new
                {
                    fromStation = points.Min(p => p.station), toStation = points.Max(p => p.station),
                    reachesRegion = crosses,
                    spansRegion = points.Min(p => p.station) <= region.StartStation + 1e-6 && points.Max(p => p.station) >= region.EndStation - 1e-6,
                    minOffset = ownProfile || inside.Count == 0 ? (double?)null : inside.Min(p => p.offset),
                    maxOffset = ownProfile || inside.Count == 0 ? (double?)null : inside.Max(p => p.offset)
                };
                if (error == null && !crosses)
                {
                    const string away = "TARGET_OUTSIDE_REGION";
                    codes.Add(away);
                    Warn(away, baseline.Name, region.Name, mappingIndex, index);
                }
            }
        }
        objects.Add(new {
            objectIndex = index,
            handle = target.handle,
            objectType = target.type,
            name = target.name,
            matchesOwnCorridorSurface = own,
            openErrorType = target.error,
            projection = inRegion
        });
    }
    if (inspected != ids.Count) throw new InvalidOperationException("Incomplete TargetIds enumeration");
    string choice = null;
    bool? sameSide = null;
    var options = "notApplicable";
    if (ids.Count >= 2)
    {
        try
        {
            choice = info.TargetToOption.ToString();
            if (type == "Offset") sameSide = info.UseSameSideTarget;
            options = "read";
        }
        catch (System.Exception ex) when (ex is not OperationCanceledException)
        {
            options = "unavailable";
            optionReadErrors++;
            const string code = "TARGET_OPTIONS_UNAVAILABLE";
            codes?.Add(code);
            Warn(code, baseline.Name, region.Name, mappingIndex);
        }
    }
    if (!show) return;
    targetMappings.Add(new {
        mappingIndex, regionSlot,
        baselineName = baseline.Name,
        baselineGuid = baseline.BaselineGuid.ToString(),
        regionName = region.Name,
        regionGuid = region.RegionGUID.ToString(),
        startStation = region.StartStation,
        endStation = region.EndStation,
        parameterLogicalName = info.LogicalName,
        parameterDisplayName = info.DisplayName,
        targetType = type,
        targetToOption = choice,
        useSameSideTarget = sameSide,
        optionStatus = options,
        subassemblyName = info.SubassemblyName,
        assemblyGroupName = info.AssemblyGroupName,
        targetIdCount = ids.Count,
        targetObjectsInspected = inspected,
        targetObjectsReturned = objects.Count,
        targetObjectsTruncated = ids.Count > objects.Count,
        nextObjectOffset = ids.Count - targetObjectOffset > objects.Count ? (int?)(targetObjectOffset + objects.Count) : null,
        warningCodes = codes.OrderBy(c => c, StringComparer.Ordinal).ToList(),
        targets = objects
    });
    targetIdsInReturnedMappings += ids.Count;
    targetIdsInspectedInReturnedMappings += inspected;
}

foreach (Baseline baseline in corridor.Baselines)
{
    if (byBaseline && baseline.BaselineGuid != baselineId) continue;
    var baselineName = baseline.Name;
    if (!string.IsNullOrWhiteSpace(baselineNameFilter)
        && !string.Equals(baselineName, baselineNameFilter, StringComparison.OrdinalIgnoreCase))
        continue;
    baselineMatched++;

    foreach (BaselineRegion region in baseline.BaselineRegions)
    {
        regionsInMatchedBaselines++;
        if (byRegion && region.RegionGUID != regionId) continue;
        var regionName = region.Name;
        if (!string.IsNullOrWhiteSpace(regionNameFilter)
            && !string.Equals(regionName, regionNameFilter, StringComparison.OrdinalIgnoreCase))
            continue;
        regionMatched++;
        try
        {
            var infos = region.GetTargets();
            var slot = 0;
            foreach (SubassemblyTargetInfo info in infos)
            {
                var index = targetMappingTotal++;
                var localIndex = slot++;
                try { AuditMapping(baseline, region, info, index, localIndex); }
                catch (System.Exception error) when (error is not OperationCanceledException)
                {
                    Unavailable("TARGET_MAPPING_UNAVAILABLE", baselineName, regionName, error, index);
                }
            }
            if (slot != infos.Count) throw new InvalidOperationException("Incomplete target enumeration.");
        }
        catch (System.Exception error) when (error is not OperationCanceledException)
        {
            Unavailable("REGION_TARGETS_UNAVAILABLE", baselineName, regionName, error);
        }
    }
}

if ((byBaseline || !string.IsNullOrWhiteSpace(baselineNameFilter)) && baselineMatched == 0)
    Warn("BASELINE_FILTER_NO_MATCH", baselineNameFilter, null);
else if ((byRegion || !string.IsNullOrWhiteSpace(regionNameFilter)) && regionMatched == 0)
    Warn("REGION_FILTER_NO_MATCH", baselineNameFilter, regionNameFilter);

// Civil 3D builds a subassembly without any point when it cannot find its file, and gives no error and no out-of-date mark for it.
List<string> MissingFiles(Corridor c)
{
    var files = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
    if (c.IsReferenceObject) return files.ToList();
    foreach (var assemblyId in c.Baselines.Cast<Baseline>().SelectMany(b => b.BaselineRegions.Cast<BaselineRegion>()).Select(r => r.AssemblyId).Where(id => !id.IsNull).Distinct().ToList())
    {
        var made = (Autodesk.Civil.DatabaseServices.Assembly)Transaction.GetObject(assemblyId, OpenMode.ForRead);
        var groups = made.Groups.Cast<AssemblyGroup>().Concat(made.OffsetAssemblies.Cast<OffsetAssembly>().SelectMany(side => side.Groups.Cast<AssemblyGroup>()));
        foreach (var id in groups.SelectMany(group => group.GetSubassemblyIds().Cast<ObjectId>()))
            if (Transaction.GetObject(id, OpenMode.ForRead) is Autodesk.Civil.DatabaseServices.Subassembly part && part.Status == SubassemblyStatus.FileNotFound)
                files.Add(part.GeometryGenerator?.ProjectOrAssemblyName ?? part.Name);
    }
    return files.ToList();
}
List<string> missingSubassemblyFiles = null;
try { missingSubassemblyFiles = MissingFiles(corridor); }
catch (System.Exception error) when (error is not OperationCanceledException) { Unavailable("SUBASSEMBLY_READ_FAILED", null, null, error); }

var status = regionMatched == 0 ? "noMatch"
    : targetEnumerationErrorCount > 0 || targetObjectOpenErrorCount > 0 || optionReadErrors > 0 || selfSurfaceCheckStatus != "complete" ? "partial"
    : DrawingFile == null && missingSubassemblyFiles.Count > 0 ? "missingSubassemblyFiles"
    : targetMappingTotal == 0 ? DrawingFile == null ? "noMappings" : "unknownFromFile"
    : targetIdsInspected == 0 ? "unassigned" : "complete";

return new
{
    success = true,
    corridorName = corridor.Name,
    corridorHandle = corridor.Handle.ToString(),
    baselineNameFilter = string.IsNullOrWhiteSpace(baselineNameFilter) ? null : baselineNameFilter,
    regionNameFilter = string.IsNullOrWhiteSpace(regionNameFilter) ? null : regionNameFilter,
    baselineGuid = byBaseline ? baselineId.ToString() : null,
    regionGuid = byRegion ? regionId.ToString() : null,
    baselineCount = baselineTotal,
    baselineMatched,
    regionsInMatchedBaselines,
    regionMatched,
    targetMappingTotal,
    targetMappingsReturned = targetMappings.Count,
    targetMappingsTruncated = targetMappingTotal > targetMappings.Count,
    targetIdsInReturnedMappings,
    targetIdsInspectedInReturnedMappings,
    targetIdsUninspectedInReturnedMappings = targetIdsInReturnedMappings - targetIdsInspectedInReturnedMappings,
    targetObjectOpenErrorCount,
    optionReadErrors,
    status,
    note = status == "unknownFromFile" ? "Civil 3D answers empty target lists for a corridor read from a file, also when it has targets. Open the drawing to read them."
        : status == "missingSubassemblyFiles" ? "Civil 3D cannot find these files and does not list the targets of the subassemblies that need them, also when they have some. Make the files reachable and open the drawing again to read them." : null,
    missingSubassemblyFiles,
    corridorOutOfDate = corridor.IsOutOfDate,
    unassignedMappings,
    targetIdsInspected,
    distinctTargets = cache.Count,
    warningObjectScope = "All mapped IDs in all matching regions, independent of the detail page",
    allMatchedTargetsInspected = status == "complete",
    targetOffset,
    targetObjectOffset,
    nextTargetOffset = targetMappingTotal - targetOffset > targetLimit ? (int?)(targetOffset + targetLimit) : null,
    targetLimit,
    targetObjectLimit,
    targetEnumerationErrorCount,
    targetEnumerationComplete = targetEnumerationErrorCount == 0,
    ownCorridorSurfaceCount = ownSurfaceCount,
    selfSurfaceCheckStatus,
    warningCount,
    warningCounts,
    warningsReturned = warnings.Count,
    warningsTruncated = warningCount > warnings.Count,
    warnings,
    diagnosticCount,
    diagnosticsReturned = diagnostics.Count,
    diagnosticsTruncated = diagnosticCount > diagnostics.Count,
    diagnostics,
    targetMappings
};
```

## Usage Notes
- Pass one freshly verified corridor handle; the template resolves that handle and refuses any object that is not a Corridor.
- Select the exact baseline and region by GUID, especially for repeated names. Name filters are exact, compared without case sensitivity. All supplied filters must match. `mappingIndex` counts across matching regions. `regionSlot` is the zero-based slot in that region, as in `road_context`.
- The query reads target mappings from each matching `BaselineRegion.GetTargets()` result and reads mapped objects with `OpenMode.ForRead`. It does not call `SetTargets()` or `Rebuild()`.
- The Civil 3D 2025 API documents exceptions on selection properties with fewer than two IDs. This query reads `TargetToOption` only with multiple IDs and `UseSameSideTarget` only for multiple `Offset` targets. A null flag is distinct from false. A failed applicable option read leaves IDs visible and increments `optionReadErrors`. The detail page does not limit that check.
- Same-side selection refers to the attachment point and the subassembly's Side setting. It can fall back to the first target. The mapping alone cannot tell which target Civil actually used. See [Civil 3D 2025 width or offset targets](https://help.autodesk.com/view/CIV3D/2025/ENU/?guid=GUID-1D60B4B8-622F-4889-98A4-4B5EE82B1658).
- Run it before and after a profile is swapped or the corridor is rebuilt, and compare the two results. In field use (Civil 3D 2025, reported, not reproduced here) target mappings came back empty after such a change, once 64 at a time, and 3D polylines were not taken as targets by themselves.
- With `projectTargets: true` each listed offset or elevation target gets a `projection`: the station range it covers along the baseline alignment, whether it reaches and spans the region, and its smallest and largest offset inside the region (left negative). `TARGET_OUTSIDE_REGION` marks a target that does not reach the region at all. The range comes from about 400 points on the object, so a gap inside it does not show; `corridor_offset_check` and `corridor_elevation_check` answer that at every built station. Only the listed page is projected.
- `DUPLICATE_TARGET_OBJECT`: the same object is in one slot twice.
- To change a mapping, use `set_corridor_region_targets` with the `parameterLogicalName` and region GUIDs from here.
- A `POTENTIAL_SELF_CORRIDOR_SURFACE_TARGET` warning means a target ObjectId matches a surface produced by this same corridor. Treat it as a dependency to review; the warning alone does not prove a build cycle.
- The audit checks every mapped ID in the selected regions. The two limits control details only.
  Use the zero-based `mappingIndex` and `objectIndex` of a warning as `targetOffset` and
  `targetObjectOffset`. Narrow by baseline and region first, then keep those filters unchanged.
  Recheck identities after an edit. Indexes refer to the current enumeration only.
- Read targets in the open drawing. Civil 3D 2025 answers an empty list for every region of a
  corridor read with `drawingFile`, also where the open drawing has targets. The status is then
  `unknownFromFile`: neither proof that targets are missing nor that they were saved.
- `missingSubassemblyFiles` lists subassembly files of the corridor that Civil 3D cannot find. The
  targets of those subassemblies are not in the list at all, also when they are set (seen live).
  The status is then `missingSubassemblyFiles`, the rows are those of the other subassemblies.
- Read `status` with the counts. `noMatch` means no matching region, `noMappings` a matched
  scope without mappings in the open drawing, `unassigned` no target IDs, `partial` incomplete inspection and
  `complete` all IDs inspected. Completion is independent of warnings and corridor freshness.
  An empty optional target is not automatically a fault. Use the actual build for geometry.
- The read-only audit idea was informed by `DataShortcutCommands.cs` at [Joshua8-AI/Civil3D-mcp, pinned commit 8d1d19249b4245957330acd8af1af90d27b9c0a9](https://github.com/Joshua8-AI/Civil3D-mcp/tree/8d1d19249b4245957330acd8af1af90d27b9c0a9) and `CorridorEditingCommands.cs` at [Jjo37/new-acad, pinned commit 2085394be8dc15a885d97bc8572efc5745441290](https://github.com/Jjo37/new-acad/tree/2085394be8dc15a885d97bc8572efc5745441290); both are MIT-licensed. This skill independently uses the local Civil 3D 2025 API and ports only read-only audit concepts.
- **Proven offline and on an empty Civil 3D 2025 corridor (2026-10-01):** the exact corridor and its baseline were read successfully, zero matching regions/targets were reported, and `DBMOD` stayed 0. Populated target mappings, self-surface warnings and real dependency behavior remain **Unverified live**. An empty result does not establish the correctness of a work model.
