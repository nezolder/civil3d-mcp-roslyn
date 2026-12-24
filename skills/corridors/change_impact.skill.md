---
name: change_impact
category: corridors
description: Trace affected corridors from drawing handles through baselines, profiles, assembly uses, targets and output surfaces, with suggested rebuild order, cycles and manual checks
requires_write: false
aliases: ["mire hat a módosítás útmodell függőségek", "melyik nyomtervet kell újraépíteni milyen sorrendben", "hossz-szelvény változás hatásvizsgálata", "change impact dependency graph", "corridor rebuild order and cycles", "downstream effects of profile or surface edits", "módosítás által érintett objektumok és újraépítésük sorrendje"]
workflow_tags: ["audit", "source_state"]
tested_civil_version: "2025"
validation_summary: "Civil 2025 on d67e5bc mapped one profile to one generated corridor. Synthetic graph and cycle tests offline. Completeness and actual propagation across drawings remain unverified."
parameters:
  - name: sourceHandles
    type: array
    required: true
    description: One or more source object handles in this drawing, such as a profile, alignment, surface, subassembly, corridor or target
  - name: includeVolumes
    type: bool
    required: false
    description: Also inspect the drawing's TIN volume surfaces for direct base and comparison links (default true)
  - name: expectedDependencyKey
    type: string
    required: false
    description: Optional dependencyKey from the same drawing, source handles and scope to compare observed relationships (default "")
  - name: edgeOffset
    type: int
    required: false
    description: First relationship to return in this scan, zero-based (default 0)
  - name: limit
    type: int
    required: false
    description: Maximum entries per detail list, 1 to 500 (default 50)
---

## Code Template

```csharp
var sourceHandles = new string[] { };
var includeVolumes = true;
var expectedDependencyKey = "";
var edgeOffset = 0;
var limit = 50;

var culture = System.Globalization.CultureInfo.InvariantCulture;
var compare = StringComparer.OrdinalIgnoreCase;
if (edgeOffset < 0 || limit < 1 || limit > 500) return new { success = false, error = "Use nonnegative edgeOffset and limit between 1 and 500." };
if (sourceHandles == null || sourceHandles.Length == 0) return new { success = false, error = "Select at least one source handle." };
expectedDependencyKey = (expectedDependencyKey ?? "").Trim();
if (expectedDependencyKey.Length > 0 && (expectedDependencyKey.Length != 64 || !expectedDependencyKey.All(Uri.IsHexDigit)))
    return new { success = false, error = "Use the full dependency key from a previous scan." };

var graph = Road.Dependencies();
var pending = new Queue<ObjectId>();
var known = new HashSet<ObjectId>();
var sources = new SortedSet<string>(compare);
var links = new List<(string source, string dependent, string role, Guid? baseline, Guid? region, string detail)>();
var objects = new Dictionary<string, object>(compare);
var manual = new HashSet<string>(compare);
var staticProfiles = new HashSet<string>(compare);
var stale = new HashSet<string>(compare);
var locals = new HashSet<string>(compare);
var corridorKeys = new HashSet<string>(compare);
var errors = 0;
var problems = new List<object>();
string Key(ObjectId id) => id.IsNull ? null : id.Handle.ToString();
void Problem(string field, string key, string reason)
{
    errors++;
    if (problems.Count < limit) problems.Add(new { field, key, reason });
}
void Enqueue(ObjectId id)
{
    if (!id.IsNull && known.Add(id)) pending.Enqueue(id);
}
void Edge(ObjectId source, ObjectId dependent, string role, Guid? baseline = null, Guid? region = null, string detail = null)
{
    if (source.IsNull || dependent.IsNull) return;
    var left = Key(source);
    var right = Key(dependent);
    graph.Link(left, right);
    links.Add((left, right, role, baseline, region, detail));
    Enqueue(source);
    Enqueue(dependent);
}

foreach (var text in sourceHandles)
{
    if (!long.TryParse((text ?? "").Trim(), System.Globalization.NumberStyles.HexNumber, culture, out var value) || value <= 0
        || !Database.TryGetObjectId(new Handle(value), out var id) || id.IsErased)
        return new { success = false, error = "Unknown source handle in this drawing.", handle = text };
    sources.Add(Key(id));
    Enqueue(id);
}
// Only one pass over registered corridors, even if an assembly occurs in many regions.
foreach (ObjectId id in CivilDoc.CorridorCollection) Enqueue(id);
if (includeVolumes) foreach (ObjectId id in CivilDoc.GetSurfaceIds()) Enqueue(id);

void Region(BaselineRegion region, ObjectId corridor, Guid baseline)
{
    var guid = region.RegionGUID;
    Edge(region.AssemblyId, corridor, "assembly", baseline, guid);
    try
    {
        foreach (OffsetBaseline offset in region.OffsetBaselines)
        {
            var detail = offset.OffsetGUID.ToString();
            if (offset.IsFeatureLineBased())
            {
                Edge(offset.FeatureLineId, corridor, "offsetFeature", baseline, guid, detail);
                Edge(offset.FeatureLineIdVertical, corridor, "offsetVertical", baseline, guid, detail);
            }
            else
            {
                Edge(offset.AlignmentId, corridor, "offsetAlignment", baseline, guid, detail);
                Edge(offset.ProfileId, corridor, "offsetProfile", baseline, guid, detail);
            }
        }
    }
    catch (System.Exception ex) when (ex is not OperationCanceledException)
    { Problem("offset", guid.ToString(), ex.GetType().Name); }
    try
    {
        var slot = 0;
        foreach (SubassemblyTargetInfo info in region.GetTargets())
        {
            var position = 0;
            foreach (ObjectId target in info.TargetIds)
            {
                if (target.IsNull) Problem("target", guid.ToString(), "null");
                else Edge(target, corridor, "target", baseline, guid, slot.ToString(culture) + "/" +
                    position.ToString(culture) + "/" + info.LogicalName);
                position++;
            }
            slot++;
        }
        // Read from a file, every region answers an empty list, also one that has targets.
        if (slot == 0 && DrawingFile != null) Problem("targets", guid.ToString(), "notReadableFromFile");
    }
    catch (System.Exception ex) when (ex is not OperationCanceledException)
    { Problem("targets", guid.ToString(), ex.GetType().Name); }
}

void ScanCorridor(Corridor c)
{
    var id = c.ObjectId;
    var key = Key(id);
    corridorKeys.Add(key);
    if (!c.IsReferenceObject) locals.Add(key);
    try
    {
        foreach (CorridorSurface surface in c.CorridorSurfaces)
            Edge(id, surface.SurfaceId, "outputSurface");
    }
    catch (System.Exception ex) when (ex is not OperationCanceledException)
    { Problem("outputs", key, ex.GetType().Name); }
    foreach (Baseline b in c.Baselines)
    {
        try
        {
            var guid = b.BaselineGuid;
            try
            {
                if (b.IsFeatureLineBased()) Edge(b.FeatureLineId, id, "featureLine", guid);
                else
                {
                    Edge(b.AlignmentId, id, "alignment", guid);
                    Edge(b.ProfileId, id, "profile", guid);
                }
            }
            catch (System.Exception ex) when (ex is not OperationCanceledException)
            { Problem("baselineSource", guid.ToString(), ex.GetType().Name); }
            foreach (BaselineRegion r in b.BaselineRegions)
            {
                try { Region(r, id, guid); }
                catch (System.Exception ex) when (ex is not OperationCanceledException)
                { Problem("region", guid.ToString(), ex.GetType().Name); }
            }
        }
        catch (System.Exception ex) when (ex is not OperationCanceledException)
        { Problem("baseline", key, ex.GetType().Name); }
    }
}

void ScanProfile(Profile profile)
{
    var id = profile.ObjectId;
    Edge(profile.AlignmentId, id, "profileAxis");
    var kind = profile.ProfileType;
    if (kind == ProfileType.OffsetProfile)
    {
        Edge(profile.OffsetParameters.ParentProfileId, id, "parentProfile");
        Edge(profile.OffsetParameters.ParentAlignmentId, id, "parentAlignment");
    }
    else if (kind == ProfileType.EG || kind == ProfileType.Superimposed || kind == ProfileType.CorridorFeature)
    {
        var source = profile.DataSourceId;
        if (source.IsNull) Problem("profileSource", Key(id), "missing");
        else
        {
            if (profile.UpdateMode == ProfileUpdateType.Static) staticProfiles.Add(Key(id));
            Edge(source, id, "profileSource", detail: profile.UpdateMode.ToString());
        }
    }
}

while (pending.Count > 0)
{
    var id = pending.Dequeue();
    var key = Key(id);
    try
    {
        var obj = Transaction.GetObject(id, OpenMode.ForRead);
        var entity = obj as Autodesk.Civil.DatabaseServices.Entity;
        var reference = entity != null && entity.IsReferenceObject;
        var check = reference && (!entity.IsReferenceValid || entity.IsReferenceStale || !entity.IsReferencedSourceExisting);
        if (reference) manual.Add(key);
        bool? outOfDate = obj is Corridor c ? c.IsOutOfDate : obj is Autodesk.Civil.DatabaseServices.Surface s ? s.IsOutOfDate : null;
        if (check || outOfDate == true) stale.Add(key);
        objects[key] = new { handle = key, type = obj.GetType().Name, name = entity?.Name, reference, referenceProblem = check, outOfDate };
        if (obj is Corridor corridor) ScanCorridor(corridor);
        else if (obj is Profile profile) ScanProfile(profile);
        else if (obj is Alignment a && a.AlignmentType == AlignmentType.Offset)
            Edge(a.OffsetAlignmentInfo.ParentAlignmentId, id, "parentAlignment");
        else if (obj is Autodesk.Civil.DatabaseServices.Assembly assembly)
        {
            foreach (AssemblyGroup group in assembly.Groups)
                foreach (ObjectId part in group.GetSubassemblyIds()) Edge(part, id, "subassembly");
            foreach (OffsetAssembly offset in assembly.OffsetAssemblies)
                foreach (AssemblyGroup group in offset.Groups)
                    foreach (ObjectId part in group.GetSubassemblyIds()) Edge(part, id, "offsetSubassembly");
        }
        else if (includeVolumes && obj is TinVolumeSurface volume)
        {
            var props = volume.GetVolumeProperties();
            Edge(props.BaseSurface, id, "volumeBase");
            Edge(props.ComparisonSurface, id, "volumeComparison");
        }
    }
    catch (System.Exception ex) when (ex is not OperationCanceledException) { Problem("object", key, ex.GetType().Name); }
}

var impact = graph.Trace(sources);
var reached = impact.Reached.ToHashSet(compare);
var affected = links.Where(e => reached.Contains(e.source))
    .OrderBy(e => e.source, compare).ThenBy(e => e.dependent, compare).ThenBy(e => e.role, StringComparer.Ordinal)
    .ThenBy(e => e.baseline).ThenBy(e => e.region).ThenBy(e => e.detail, StringComparer.Ordinal).ToList();
var upstream = links.Where(e => reached.Contains(e.dependent) && !reached.Contains(e.source) && stale.Contains(e.source))
    .Select(e => e.source).Distinct(compare).OrderBy(k => k, compare).ToList();
var references = impact.Reached.Where(manual.Contains).ToList();
var staticChecks = impact.Reached.Where(staticProfiles.Contains).ToList();
var related = impact.Reached.Where(corridorKeys.Contains).ToList();
var order = impact.Layers.SelectMany(layer => layer).Where(locals.Contains).ToList();
var fields = new List<string> { "impact-v1", Database.FingerprintGuid, includeVolumes.ToString(), sources.Count.ToString(culture) };
fields.AddRange(sources);
foreach (var e in affected)
    fields.AddRange(new[] { e.source, e.dependent, e.role, e.baseline?.ToString(), e.region?.ToString(), e.detail });
var dependencyKey = errors == 0 ? Road.ComparisonKey(fields) : null;
var verification = expectedDependencyKey.Length == 0 ? null : dependencyKey == null ? "unknown"
    : compare.Equals(expectedDependencyKey, dependencyKey) ? "same" : "changed";
var status = errors > 0 ? "partial" : impact.Cycles.Length > 0 ? "cycle"
    : references.Count > 0 || upstream.Count > 0 || staticChecks.Count > 0 ? "review" : affected.Count == 0 && related.Count == 0 ? "noKnownConsumer" : "mapped";
return new
{
    success = true, status,
    drawing = new { databaseFilename = Database.Filename, fingerprintGuid = Database.FingerprintGuid,
        storage = DrawingFile == null ? "active" : "saved" },
    sources = sources.ToArray(), includeVolumes, inspectedObjects = known.Count, inspectedCorridors = corridorKeys.Count,
    errors, problems, dependencyKey, verification,
    reachedCount = reached.Count, affectedCorridorCount = related.Count, affectedCorridors = related.Take(limit).ToList(),
    referenceCount = references.Count, manualReferences = references.Take(limit).ToList(),
    staticProfileCount = staticChecks.Count, staticProfiles = staticChecks.Take(limit).ToList(),
    staleInputsOutsideChange = upstream.Take(limit).ToList(), staleInputCount = upstream.Count,
    cycleCount = impact.Cycles.Length, cycles = impact.Cycles.Take(limit).ToList(),
    blockedCount = impact.Blocked.Length, blocked = impact.Blocked.Take(limit).ToList(),
    orderedLocalCount = order.Count, suggestedLocalOrder = order.Take(limit).ToList(),
    orderComplete = errors == 0 && impact.Cycles.Length == 0 && order.Count <= limit && references.Count == 0
        && upstream.Count == 0 && staticChecks.Count == 0,
    edgeCount = affected.Count, edgeOffset, nextEdgeOffset = edgeOffset < affected.Count - limit ? edgeOffset + limit : (int?)null,
    edges = affected.Skip(edgeOffset).Take(limit).Select(e => new { e.source, e.dependent, e.role, e.baseline, e.region, e.detail }).ToList(),
    objects = impact.Reached.Where(objects.ContainsKey).Take(limit).Select(key => objects[key]).ToList()
};
```

## Usage Notes

- Select objects in one drawing. Link direction is source to potential dependent. The scan starts from registered corridors, their baseline and offset sources, profiles, assemblies, subassemblies, assigned targets and output surfaces. With includeVolumes it also inspects TIN volume inputs. It follows profile sources and offset parents found along these links. Static profile sources describe provenance and may need manual recreation.
- Run it in the open drawing. With `drawingFile` Civil 3D 2025 answers empty target lists, also for regions that have targets; each such region is a problem (`notReadableFromFile`) and the result `partial`.
- This is a conservative drawing-local impact estimate. It does not open other drawings, traverse all possible profile or surface operations, or inspect labels, sample sources, networks, view dependencies, solids or custom code. Absence of a known consumer is scoped to these links.
- A cycle lists the members of a strongly connected component. Blocked objects lie downstream of cycles. The suggested order includes only reachable, schedulable local corridors. It does not rebuild them. Review references, other stale inputs and partial scans first. Recheck status between stages. Multiple branches in one layer need no specific relative order for the observed links.
- Use the dependency key with the same drawing, input handles and includeVolumes setting. It compares observed downstream links only. It excludes drawing geometry and unrelated layer changes. Unavailable links make comparison unknown. Use `road_context` for exact region assignments and `road_section` for independent measurements.
- Counts include all known links beyond the returned page. Results are lower bounds if reads failed. Review any `truncated` marker. The recipe never measures actual effects or changes a drawing.
