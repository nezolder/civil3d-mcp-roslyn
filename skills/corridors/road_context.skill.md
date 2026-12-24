---
name: road_context
category: corridors
description: Map a corridor station range to baseline sources, regions, assemblies, target assignments, offset bases, surfaces and other drawing uses of the same assembly
requires_write: false
aliases: ["útmodell kapcsolatai útszakasz függőségei", "nyomterv melyik mintakeresztszelvényt hol használjuk még", "road context corridor dependency graph", "what controls this section of road", "shared assembly impact and target changes", "assembly and target bindings where baseline regions meet", "két régió találkozásánál érvényes mintakeresztszelvények és célok", "nyomterv áttekintése szelvénynél tengely hossz-szelvény és célok"]
workflow_tags: ["source_state", "audit", "geometry_query"]
tested_civil_version: "2025"
validation_summary: "Live 2025.2.6: ten baselines of a designed model, missing subassembly files named; one baseline with 21 stations and matching assignment keys on active and saved data. Shared uses and changed targets tested offline."
parameters:
  - name: corridorHandle
    type: string
    required: true
    description: Hex handle in this drawing, from corridor_summary
  - name: baselineGuid
    type: string
    required: false
    description: Optional main baseline GUID. Without one each baseline uses its own raw stationing (default "")
  - name: startStation
    type: double
    required: false
    accepts_station_key: true
    description: Inclusive raw start, omit for all earlier stations (default NaN)
  - name: endStation
    type: double
    required: false
    accepts_station_key: true
    description: Inclusive raw end, use the same value as startStation for a single station (default NaN)
  - name: regionOffset
    type: int
    required: false
    description: Zero-based position in matching regions for a detail page (default 0)
  - name: regionLimit
    type: int
    required: false
    description: Regions to inspect on this page, 1 to 100 (default 12)
  - name: detailLimit
    type: int
    required: false
    description: Samples per detail list, including assignments, shared uses and diagnostic entries, 1 to 200 (default 24)
  - name: includeOtherUses
    type: bool
    required: false
    description: Scan all corridors in the drawing for other uses of the listed assemblies (default true)
  - name: expectedTargetKeys
    type: array
    required: false
    description: Optional pairs of regionGuid and targetKey from an earlier page to check ordered target assignments on the same regions
---

## Code Template

```csharp
var corridorHandle = "CORRIDOR_HANDLE";
var baselineGuid = "";
var startStation = double.NaN;
var endStation = double.NaN;
var regionOffset = 0;
var regionLimit = 12;
var detailLimit = 24;
var includeOtherUses = true;
var expectedTargetKeys = new (string regionGuid, string targetKey)[] { };

var culture = System.Globalization.CultureInfo.InvariantCulture;
var selected = Guid.Empty;
if (!string.IsNullOrWhiteSpace(baselineGuid) && (!Guid.TryParse(baselineGuid, out selected) || selected == Guid.Empty))
    return new { success = false, error = "Use a baseline GUID or omit it." };
if (double.IsInfinity(startStation) || double.IsInfinity(endStation) || endStation < startStation)
    return new { success = false, error = "Use an ordered, finite raw station range." };
if (regionOffset < 0 || regionLimit < 1 || regionLimit > 100 || detailLimit < 1 || detailLimit > 200)
    return new { success = false, error = "Use a nonnegative regionOffset, regionLimit 1 to 100 and detailLimit 1 to 200." };
var expected = new Dictionary<Guid, string>();
foreach (var entry in expectedTargetKeys)
{
    if (!Guid.TryParse(entry.regionGuid, out var guid) || guid == Guid.Empty || entry.targetKey == null
        || entry.targetKey.Length != 64 || !entry.targetKey.All(Uri.IsHexDigit) || !expected.TryAdd(guid, entry.targetKey))
        return new { success = false, error = "Use unique region GUIDs paired with full target keys." };
}
if (!long.TryParse((corridorHandle ?? "").Trim(), System.Globalization.NumberStyles.HexNumber, culture, out var value)
    || value <= 0 || !Database.TryGetObjectId(new Handle(value), out var corridorId) || corridorId.IsErased
    || !(Transaction.GetObject(corridorId, OpenMode.ForRead) is Corridor corridor))
    return new { success = false, error = "Use a corridor handle in this drawing." };

var from = double.IsNaN(startStation) ? double.NegativeInfinity : startStation;
var to = double.IsNaN(endStation) ? double.PositiveInfinity : endStation;
string Raw(double raw) => double.IsFinite(raw) ? Road.StationKey(raw) : null;
string Hex(ObjectId id) => id.IsNull ? null : id.Handle.ToString();
var problems = new List<object>();
var readErrors = 0;
void Unknown(string field, object key, string reason)
{
    readErrors++;
    if (problems.Count < detailLimit) problems.Add(new { field, key, reason });
}
var references = new List<object>();
var objectRows = new List<object>();
var seen = new HashSet<ObjectId>();
var referenceWarnings = 0;
string Inspect(ObjectId id)
{
    if (id.IsNull) return null;
    var handle = Hex(id);
    if (!seen.Add(id)) return handle;
    try
    {
        var obj = Transaction.GetObject(id, OpenMode.ForRead);
        var entity = obj as Autodesk.Civil.DatabaseServices.Entity;
        var name = entity?.Name;
        objectRows.Add(new { handle, type = obj.GetType().Name, name });
        if (entity != null && entity.IsReferenceObject)
        {
            var valid = entity.IsReferenceValid;
            var stale = entity.IsReferenceStale;
            var sourceAtOpen = entity.IsReferencedSourceExisting;
            if (!valid || stale || !sourceAtOpen) referenceWarnings++;
            references.Add(new { handle, valid, stale, sourceAtOpen });
        }
    }
    catch (System.Exception ex) when (ex is not OperationCanceledException) { Unknown("object", handle, ex.GetType().Name); }
    return handle;
}
var corridorKey = Inspect(corridorId);
var outputs = new List<object>();
var own = new HashSet<ObjectId>();
var outputsKnown = true;
try
{
    foreach (CorridorSurface surface in corridor.CorridorSurfaces)
    {
        var id = surface.SurfaceId;
        if (!id.IsNull) own.Add(id);
        outputs.Add(new { name = surface.Name, handle = Inspect(id) });
    }
}
catch (System.Exception ex) when (ex is not OperationCanceledException)
{
    outputsKnown = false;
    Unknown("outputs", corridorKey, ex.GetType().Name);
}

var targets = new List<object>();
var assigned = 0;
var empty = 0;
var selfTargets = 0;
var unreadableTargets = 0;
var targetsCut = false;
var offsets = new List<object>();
var offsetCount = 0;
var keys = new Dictionary<Guid, string>();
var duplicateRegions = new HashSet<Guid>();

object TargetState(BaselineRegion region, Guid baselineId, Guid regionId, int row)
{
    var fields = new List<string> { "targets-v2", Database.FingerprintGuid, corridorKey, baselineId.ToString(), regionId.ToString() };
    int count = 0, unassigned = 0;
    string key = null;
    try
    {
        var mappings = region.GetTargets();
        foreach (SubassemblyTargetInfo info in mappings)
        {
            var ids = info.TargetIds;
            var sub = info.SubassemblyName;
            var group = info.AssemblyGroupName;
            var parameter = info.LogicalName;
            var type = info.TargetType.ToString();
            var choice = ids.Count >= 2 ? info.TargetToOption.ToString() : null;
            bool? sameSide = ids.Count >= 2 && type == "Offset" ? info.UseSameSideTarget : null;
            fields.AddRange(new[] { sub, group, parameter, type, choice, sameSide?.ToString(), ids.Count.ToString(culture) });
            var handles = new List<string>();
            var inspected = 0;
            foreach (ObjectId id in ids)
            {
                if (id.IsNull) throw new InvalidOperationException("Null target ID.");
                var handle = Inspect(id);
                inspected++;
                fields.Add(handle);
                if (handles.Count < detailLimit) handles.Add(handle);
                if (own.Contains(id)) selfTargets++;
            }
            if (inspected != ids.Count) throw new InvalidOperationException("Incomplete assignment list.");
            if (handles.Count < inspected) targetsCut = true;
            if (ids.Count == 0) { empty++; unassigned++; }
            else
            {
                assigned++;
                if (targets.Count < detailLimit)
                    targets.Add(new { row, slot = count, sub, group, parameter, type, choice, useSameSideTarget = sameSide,
                        total = ids.Count, handles });
            }
            count++;
        }
        if (count != mappings.Count) throw new InvalidOperationException("Incomplete mapping list.");
        if (count > 0 || DrawingFile == null) key = Road.ComparisonKey(fields);
        else
        {
            // Read from a file, every region answers an empty list, also one that has targets.
            unreadableTargets++;
            Unknown("targets", regionId, "notReadableFromFile");
        }
    }
    catch (System.Exception ex) when (ex is not OperationCanceledException)
    {
        unreadableTargets++;
        Unknown("targets", regionId, ex.GetType().Name);
    }
    if (!keys.TryAdd(regionId, key))
    {
        duplicateRegions.Add(regionId);
        Unknown("regionGuid", regionId, "duplicate");
    }
    return new { slots = key == null ? (int?)null : count, unassigned = key == null ? (int?)null : unassigned, targetKey = key };
}

object BuiltState(BaselineRegion region, Guid regionId, double lo, double hi)
{
    try
    {
        var index = Road.Stations(corridor.IsReferenceObject ? region.AppliedAssemblies.Stations() : region.SortedStations());
        var values = index.Between(Math.Max(from, lo), Math.Min(to, hi)).ToArray();
        return new { count = values.Length, first = values.Length > 0 ? Raw(values[0]) : null,
            last = values.Length > 0 ? Raw(values[values.Length - 1]) : null };
    }
    catch (System.Exception ex) when (ex is not OperationCanceledException)
    {
        Unknown("builtStations", regionId, ex.GetType().Name);
        return null;
    }
}

void ReadOffsets(BaselineRegion region, Guid regionId, int row)
{
    try
    {
        foreach (var offset in region.OffsetBaselines.Cast<OffsetBaseline>())
        {
            offsetCount++;
            try
            {
                var feature = offset.IsFeatureLineBased();
                var horizontal = Inspect(feature ? offset.FeatureLineId : offset.AlignmentId);
                var vertical = Inspect(feature ? offset.FeatureLineIdVertical : offset.ProfileId);
                if (offsets.Count < detailLimit)
                    offsets.Add(new { row, guid = offset.OffsetGUID, name = offset.Name, feature, horizontal, vertical });
            }
            catch (System.Exception ex) when (ex is not OperationCanceledException) { Unknown("offset", regionId, ex.GetType().Name); }
        }
    }
    catch (System.Exception ex) when (ex is not OperationCanceledException) { Unknown("offsets", regionId, ex.GetType().Name); }
}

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
catch (System.Exception ex) when (ex is not OperationCanceledException) { Unknown("subassemblies", corridorKey, ex.GetType().Name); }

var baselines = new List<object>();
var regions = new List<object>();
var assemblies = new HashSet<ObjectId>();
var onPage = new HashSet<(Guid baseline, Guid region)>();
int matched = 0, intersecting = 0, needsProcessing = 0, rebuildDisabled = 0;
foreach (Baseline b in corridor.Baselines)
{
    try
    {
        var guid = b.BaselineGuid;
        if (selected != Guid.Empty && guid != selected) continue;
        matched++;
        var baselineIndex = -1;
        foreach (BaselineRegion r in b.BaselineRegions)
        {
            try
            {
                var regionId = r.RegionGUID;
                var lo = r.StartStation;
                var hi = r.EndStation;
                if (!double.IsFinite(lo) || !double.IsFinite(hi) || hi < lo)
                {
                    Unknown("range", regionId, "invalid");
                    continue;
                }
                // A shared endpoint belongs to both regions.
                if (hi < from || lo > to) continue;
                var index = intersecting++;
                if (index < regionOffset || index - regionOffset >= regionLimit) continue;
                if (baselineIndex < 0)
                {
                    baselineIndex = baselines.Count;
                    string alignment = null, profile = null, featureLine = null;
                    try
                    {
                        if (b.IsFeatureLineBased()) featureLine = Inspect(b.FeatureLineId);
                        else { alignment = Inspect(b.AlignmentId); profile = Inspect(b.ProfileId); }
                    }
                    catch (System.Exception ex) when (ex is not OperationCanceledException)
                    { Unknown("source", guid, ex.GetType().Name); }
                    baselines.Add(new { baselineGuid = guid, name = b.Name, alignment, profile, featureLine, needsProcessing = b.NeedsProcessing });
                }
                var assemblyId = r.AssemblyId;
                if (assemblyId.IsNull) Unknown("assembly", regionId, "none");
                else assemblies.Add(assemblyId);
                var assembly = Inspect(assemblyId);
                var selectedForRebuild = r.NeedsProcessing;
                var rebuildEnabled = b.NeedsProcessing && selectedForRebuild;
                if (selectedForRebuild) needsProcessing++;
                if (!rebuildEnabled) rebuildDisabled++;
                var row = regions.Count;
                var name = r.Name;
                var built = BuiltState(r, regionId, lo, hi);
                var mapping = TargetState(r, guid, regionId, row);
                ReadOffsets(r, regionId, row);
                onPage.Add((guid, regionId));
                regions.Add(new { row, baselineIndex, regionGuid = regionId, name, from = Raw(lo), to = Raw(hi),
                    assembly, processed = r.IsProcessed, needsProcessing = selectedForRebuild, rebuildEnabled, built, mapping });
            }
            catch (System.Exception ex) when (ex is not OperationCanceledException)
            { Unknown("region", guid, ex.GetType().Name); }
        }
    }
    catch (System.Exception ex) when (ex is not OperationCanceledException)
    { Unknown("baseline", corridorKey, ex.GetType().Name); }
}

var otherUses = new List<object>();
var usesByAssembly = new Dictionary<string, int>();
int otherUseCount = 0, scanErrors = 0, scannedCorridors = 0;
if (includeOtherUses && assemblies.Count > 0)
{
    foreach (ObjectId id in CivilDoc.CorridorCollection)
    {
        try
        {
            var other = Transaction.GetObject(id, OpenMode.ForRead) as Corridor;
            if (other == null) { scanErrors++; Unknown("otherUses", Hex(id), "missing"); continue; }
            foreach (Baseline b in other.Baselines)
                foreach (BaselineRegion r in b.BaselineRegions)
                {
                    var assembly = r.AssemblyId;
                    if (!assemblies.Contains(assembly) || (id == corridorId && onPage.Contains((b.BaselineGuid, r.RegionGUID)))) continue;
                    otherUseCount++;
                    var handle = Hex(assembly);
                    usesByAssembly[handle] = usesByAssembly.TryGetValue(handle, out var n) ? n + 1 : 1;
                    if (otherUses.Count < detailLimit)
                        otherUses.Add(new { assembly = handle, corridor = Hex(id), baselineGuid = b.BaselineGuid,
                            regionGuid = r.RegionGUID, from = Raw(r.StartStation), to = Raw(r.EndStation) });
                }
            scannedCorridors++;
        }
        catch (System.Exception ex) when (ex is not OperationCanceledException)
        {
            scanErrors++;
            Unknown("otherUses", Hex(id), ex.GetType().Name);
        }
    }
}

var differences = new List<object>();
var unchanged = 0;
var changed = 0;
foreach (var pair in expected)
{
    var status = duplicateRegions.Contains(pair.Key) ? "ambiguous"
        : !keys.TryGetValue(pair.Key, out var actual) ? "outsidePageOrMissing"
        : actual == null ? "unknown"
        : string.Equals(actual, pair.Value, StringComparison.OrdinalIgnoreCase) ? "same" : "changed";
    if (status == "same") unchanged++;
    else
    {
        if (status == "changed") changed++;
        if (differences.Count < detailLimit) differences.Add(new { regionGuid = pair.Key, status });
    }
}
var nextOffset = regionOffset < intersecting - regionLimit ? regionOffset + regionLimit : (int?)null;
var statusText = readErrors > 0 || scanErrors > 0 ? "partial" : matched == 0 ? "noBaseline"
    : intersecting == 0 ? "noRegion" : regions.Count == 0 ? "emptyPage" : regions.Count != intersecting ? "partialPage" : "complete";
return new
{
    success = true, status = statusText,
    drawing = new { databaseFilename = Database.Filename, fingerprintGuid = Database.FingerprintGuid,
        storage = DrawingFile == null ? "active" : "saved", units = CivilDoc.Settings.DrawingSettings.UnitZoneSettings.DrawingUnits.ToString() },
    corridor = new { handle = corridorKey, name = corridor.Name, outOfDate = corridor.IsOutOfDate, reference = corridor.IsReferenceObject, missingSubassemblyFiles },
    coverage = new { startKey = Raw(from), endKey = Raw(to), matchedBaselines = matched, intersectingRegions = intersecting,
        regionOffset, returnedRegions = regions.Count, nextRegionOffset = nextOffset, readErrors, needsProcessing, rebuildDisabled, referenceWarnings },
    assignments = new { assigned, unassigned = empty, unreadableRegions = unreadableTargets,
        selfSurfaceTargets = outputsKnown && unreadableTargets == 0 && regions.Count > 0 ? selfTargets : (int?)null,
        detailComplete = assigned == targets.Count && !targetsCut && unreadableTargets == 0 },
    verification = expected.Count == 0 ? null : new { unchanged, changed, uncheckedCount = expected.Count - unchanged - changed, differences },
    shared = new { enabled = includeOtherUses, scannedCorridors, scanErrors, complete = includeOtherUses && assemblies.Count > 0 && scanErrors == 0,
        otherUseCount = includeOtherUses && assemblies.Count > 0 ? otherUseCount : (int?)null, usesByAssembly,
        detailsComplete = includeOtherUses && assemblies.Count > 0 && scanErrors == 0 && otherUses.Count == otherUseCount },
    baselines, regions,
    objectCount = objectRows.Count, objects = objectRows.Take(detailLimit * 3).ToList(),
    referenceCount = references.Count, references = references.Take(detailLimit).ToList(),
    outputsKnown, outputCount = outputs.Count, outputs = outputs.Take(detailLimit).ToList(),
    offsetCount, offsets, targets, otherUses, problems
};
```

## Usage Notes

- Start with a corridor handle in the identified drawing. Supply a baseline GUID to disambiguate stationing. Equal bounds keep both regions at a common endpoint. A gap can legitimately return no region. The same number on another baseline may refer to another location.
- `corridor.missingSubassemblyFiles` lists subassembly files that Civil 3D cannot find. The targets of those subassemblies are not among the assignments, and a rebuild after a change would leave them without points, see `rebuild_corridors`.
- Check `corridor.outOfDate` for current build state. `needsProcessing` is the native inclusion switch on each baseline and region. `coverage.needsProcessing` counts selected regions on the page. A region participates only with both switches on (`rebuildEnabled`). `coverage.rebuildDisabled` counts exclusions. The legacy `processed` field does not prove freshness.
- The window selects overlapping main regions. Region ranges and mappings refer to each whole selected region. Built counts and first/last keys are clipped to the window. `baselineIndex` and `row` are zero-based page links. Use GUIDs to reconnect pages. A surface listed under outputs belongs to the corridor as a whole.
- Every handle belongs to the drawing identity in this result. `storage` separates active memory from a saved-file read. Reference flags reflect what this drawing knows. `sourceAtOpen` records availability on open. The recipe does not open source drawings or check that they remain accessible.
- Each target row is a configured assignment. Actual target hits, the applied assembly and measured slopes require separate inspection. Empty slots may be optional. Counts are for the returned region page. Use `corridor_target_audit` for full mapping detail and `corridor_region_inventory` for gaps and overlaps.
- With `drawingFile` Civil 3D 2025 answers empty target lists, also for regions that have targets. Such a region is listed in `problems` (`notReadableFromFile`), has no `targetKey` and makes the result `partial`. Capture and compare target keys in the open drawing.
- The selection option applies only to multiple IDs. For multiple Offset targets the key also includes `useSameSideTarget`. A null field means the option was not read. Re-capture keys after updating to this version.
- For a before/after comparison pass `[regionGuid, mapping.targetKey]` pairs back in `expectedTargetKeys` with the same drawing, corridor and region scope. The digest covers drawing fingerprint, corridor, baseline and region identities, slot order, subassembly and group names, logical parameter, target type, selection option and ordered IDs. A difference may be a reordering. The key cannot detect changed geometry behind an unchanged handle. Unknown and out-of-scope regions cannot pass verification.
- `shared` counts direct uses of this page's assemblies by other main regions in this drawing, including in the same corridor outside the page. A failed scan leaves a lower bound. Counts and errors are independent of sample caps. Review `status`, reference warnings, build state and `truncated` separately. No rebuild or geometry edits are made.
