---
name: set_corridor_region_targets
category: corridors
description: Assign, add, remove or clear the target objects of one subassembly parameter (width or offset, elevation, surface) in chosen corridor regions, leaving every other target mapping as it was
requires_write: true
aliases: ["korridorrégió célpontjainak beállítása", "szélességcél vagy magasságcél hozzárendelése régióhoz", "nyomterv célfelület cseréje", "set corridor region targets", "assign width or elevation target to corridor regions", "replace target surface of corridor regions", "clear corridor target mapping"]
workflow_tags: ["modeling", "target_mapping"]
tested_civil_version: "2025"
validation_summary: "Live 2025.2.6: 3D, 2D and old-style polylines, feature lines, alignments, profiles and surfaces as targets, the built edge or slope at the target; wrong kinds refused; an offset assembly's lane; other slots unchanged; refused with a missing part file. Pipe targets unverified."
verify_after: "Read `corridor_target_audit`; after the rebuild check the built edge with `corridor_offset_check` or `corridor_elevation_check`."
parameters:
  - name: corridorHandle
    type: string
    required: true
    description: Hex handle of one corridor of this drawing
  - name: logicalName
    type: string
    required: true
    description: Exact parameterLogicalName of the target slot from corridor_target_audit, compared without case
  - name: targetHandles
    type: array
    required: false
    description: Hex handles of the target objects. Required unless mode is clear.
  - name: mode
    type: string
    required: false
    description: replace (default) sets exactly the given objects, add keeps the present ones and adds, remove takes the given ones out, clear empties the slot
  - name: regionGuids
    type: array
    required: false
    description: Region GUIDs from corridor_target_audit or corridor_region_inventory. Supply these or regionNamePattern.
  - name: regionNamePattern
    type: string
    required: false
    description: Region name with * as wildcard, compared without case; "*" takes every region (default "")
  - name: baselineName
    type: string
    required: false
    description: Only regions of baselines with this exact name (default "")
  - name: targetType
    type: string
    required: false
    description: Only slots of this type - Surface, Offset or Elevation - when one logical name occurs with several (default "")
  - name: subassemblyName
    type: string
    required: false
    description: Only slots of the subassembly with this exact name, for example one side of a mirrored pair (default "")
  - name: assemblyGroupName
    type: string
    required: false
    description: Only slots of this exact assembly group (default "")
  - name: targetToOption
    type: string
    required: false
    description: With two or more targets - Nearest or Farthest (Offset), also Flattest or Steepest for Elevation; empty leaves the choice of Civil 3D (default "")
  - name: useSameSideTarget
    type: string
    required: false
    description: With two or more Offset targets - true or false; empty leaves it as it is (default "")
  - name: expectedMappings
    type: int
    required: false
    description: Refuse unless exactly this many slots match; 0 switches the check off (default 0)
  - name: rebuild
    type: bool
    required: false
    description: Rebuild the corridor in the same call. Leave false for a large corridor and use rebuild_corridors in the next call (default false)
---

## Code Template

```csharp
var corridorHandle = "CORRIDOR_HANDLE";
var logicalName = "PARAMETER_LOGICAL_NAME";
var targetHandles = new string[] { };
var mode = "replace";
var regionGuids = new string[] { };
var regionNamePattern = "";
var baselineName = "";
var targetType = "";
var subassemblyName = "";
var assemblyGroupName = "";
var targetToOption = "";
var useSameSideTarget = "";
var expectedMappings = 0;
var rebuild = false;

var names = StringComparer.OrdinalIgnoreCase;
mode = (mode ?? "").Trim().ToLowerInvariant();
logicalName = (logicalName ?? "").Trim();
regionNamePattern = (regionNamePattern ?? "").Trim();
baselineName = (baselineName ?? "").Trim();
targetType = (targetType ?? "").Trim();
subassemblyName = (subassemblyName ?? "").Trim();
assemblyGroupName = (assemblyGroupName ?? "").Trim();
targetToOption = (targetToOption ?? "").Trim();
useSameSideTarget = (useSameSideTarget ?? "").Trim().ToLowerInvariant();
targetHandles ??= new string[] { };
regionGuids ??= new string[] { };
if (mode != "replace" && mode != "add" && mode != "remove" && mode != "clear")
    return RejectWrite("mode must be replace, add, remove or clear.");
if (logicalName.Length == 0 || logicalName == "PARAMETER_LOGICAL_NAME")
    return RejectWrite("Give the parameterLogicalName that corridor_target_audit lists.");
if ((mode == "clear") != (targetHandles.Length == 0))
    return RejectWrite(mode == "clear" ? "Omit targetHandles with mode clear." : "Supply targetHandles, or use mode clear to empty the slot.");
if ((regionGuids.Length == 0) == (regionNamePattern.Length == 0))
    return RejectWrite("Select the regions with either regionGuids or regionNamePattern.");
if (targetType.Length > 0 && !names.Equals(targetType, "Surface") && !names.Equals(targetType, "Offset") && !names.Equals(targetType, "Elevation"))
    return RejectWrite("targetType must be Surface, Offset or Elevation.");
if (useSameSideTarget.Length > 0 && useSameSideTarget != "true" && useSameSideTarget != "false")
    return RejectWrite("useSameSideTarget must be true, false or empty.");
SubassemblyTargetToOption option = default;
if (targetToOption.Length > 0 && (!targetToOption.All(char.IsLetter) || !Enum.TryParse(targetToOption, true, out option)))
    return RejectWrite("targetToOption must be Nearest, Farthest, Flattest or Steepest.");
if (expectedMappings < 0) return RejectWrite("expectedMappings must not be negative.");
var wantedGuids = new HashSet<Guid>();
foreach (var text in regionGuids)
    if (!Guid.TryParse((text ?? "").Trim(), out var guid) || guid == Guid.Empty || !wantedGuids.Add(guid))
        return RejectWrite("regionGuids must be distinct non-empty GUIDs.", new { regionGuid = text });

// Host access starts here.
ObjectId Resolve(string text) =>
    long.TryParse((text ?? "").Trim(), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var value)
        && value > 0 && Database.TryGetObjectId(new Handle(value), out var id) && !id.IsErased ? id : ObjectId.Null;
string Hex(ObjectId id) => id.IsNull ? null : id.Handle.ToString();

var corridorId = Resolve(corridorHandle);
var corridor = corridorId.IsNull ? null : Transaction.GetObject(corridorId, OpenMode.ForRead) as Corridor;
if (corridor == null) return RejectWrite("corridorHandle does not resolve to a corridor in this drawing.");
if (corridor.IsReferenceObject) return RejectWrite("The corridor is a data reference; change it in its source drawing.");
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
var missingSubassemblyFiles = MissingFiles(corridor);
if (missingSubassemblyFiles.Count > 0)
    return RejectWrite("Civil 3D cannot find the files of subassemblies in this corridor and would build them without any point. Make the files reachable (network drive, VPN, country kit) and open the drawing again.", new { missingSubassemblyFiles });
var ownSurfaces = new HashSet<ObjectId>();
foreach (CorridorSurface own in corridor.CorridorSurfaces) if (!own.SurfaceId.IsNull) ownSurfaces.Add(own.SurfaceId);

var given = new List<(ObjectId id, string type, bool offset, bool elevation, bool surface)>();
foreach (var text in targetHandles)
{
    var id = Resolve(text);
    if (id.IsNull) return RejectWrite("A target handle does not resolve in this drawing.", new { handle = text });
    if (given.Any(g => g.id == id)) return RejectWrite("A target handle is given twice.", new { handle = text });
    if (ownSurfaces.Contains(id)) return RejectWrite("The target is a surface of this same corridor; it would depend on its own result.", new { handle = text });
    var obj = Transaction.GetObject(id, OpenMode.ForRead);
    // Width or offset: alignments, feature lines, survey figures and polylines. Elevation: profiles and lines with heights.
    var spatial = obj is Polyline3d || obj is FeatureLine || obj is SurveyFigure;
    given.Add((id, obj.GetType().Name, spatial || obj is Alignment || obj is Polyline || obj is Polyline2d,
        spatial || obj is Profile, obj is Autodesk.Civil.DatabaseServices.Surface && !(obj is TinVolumeSurface)));
}

bool NameFits(string name) => regionNamePattern.Length > 0
    && System.Text.RegularExpressions.Regex.IsMatch(name ?? "",
        "^" + System.Text.RegularExpressions.Regex.Escape(regionNamePattern).Replace("\\*", ".*") + "$",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant
            | System.Text.RegularExpressions.RegexOptions.Singleline);

// Read every mapping of the chosen regions first; nothing is written before the whole plan holds.
var plan = new List<(Guid baseline, Guid region, string baselineName, string regionName, int slot, string type,
    string subassembly, string group, List<ObjectId> before, List<ObjectId> after)>();
var state = new Dictionary<Guid, List<List<ObjectId>>>();
var slotsSeen = new SortedSet<string>(names);
var regionsMatched = 0;
foreach (Baseline baseline in corridor.Baselines)
{
    if (baselineName.Length > 0 && !names.Equals(baseline.Name, baselineName)) continue;
    foreach (BaselineRegion region in baseline.BaselineRegions)
    {
        if (!wantedGuids.Contains(region.RegionGUID) && !NameFits(region.Name)) continue;
        if (region.RegionGUID == Guid.Empty || state.ContainsKey(region.RegionGUID))
            return RejectWrite("A selected region has no unique GUID.", new { region = region.Name });
        regionsMatched++;
        var mappings = new List<List<ObjectId>>();
        foreach (SubassemblyTargetInfo info in region.GetTargets())
        {
            var before = info.TargetIds.Cast<ObjectId>().ToList();
            var slot = mappings.Count;
            mappings.Add(before);
            var type = info.TargetType.ToString();
            slotsSeen.Add(info.LogicalName + " (" + type + ")");
            if (!names.Equals(info.LogicalName, logicalName)
                || (targetType.Length > 0 && !names.Equals(type, targetType))
                || (subassemblyName.Length > 0 && !names.Equals(info.SubassemblyName, subassemblyName))
                || (assemblyGroupName.Length > 0 && !names.Equals(info.AssemblyGroupName, assemblyGroupName))) continue;
            if (type != "Surface" && type != "Offset" && type != "Elevation")
                return RejectWrite("Only Surface, Offset and Elevation targets are supported.", new { region = region.Name, slot, type });
            foreach (var g in given)
                if (mode != "remove" && !(type == "Surface" ? g.surface : type == "Offset" ? g.offset : g.elevation))
                    return RejectWrite($"A {g.type} cannot be a target of type {type}.", new { handle = Hex(g.id), region = region.Name, slot });
            var ids = given.Select(g => g.id).ToList();
            var after = mode == "clear" ? new List<ObjectId>()
                : mode == "replace" ? ids
                : mode == "add" ? before.Concat(ids.Where(id => !before.Contains(id))).ToList()
                : before.Where(id => !ids.Contains(id)).ToList();
            if (after.Count < 2 && (targetToOption.Length > 0 || useSameSideTarget.Length > 0))
                return RejectWrite("targetToOption and useSameSideTarget need at least two targets in the slot.", new { region = region.Name, slot, targets = after.Count });
            if (type == "Surface" && (after.Count > 1 || targetToOption.Length > 0 || useSameSideTarget.Length > 0))
                return RejectWrite("A surface slot takes one surface and no selection options.", new { region = region.Name, slot });
            if ((type != "Offset" && useSameSideTarget.Length > 0)
                || (type == "Offset" && (names.Equals(targetToOption, "Flattest") || names.Equals(targetToOption, "Steepest"))))
                return RejectWrite($"This selection option does not apply to a target of type {type}.", new { region = region.Name, slot });
            plan.Add((baseline.BaselineGuid, region.RegionGUID, baseline.Name, region.Name, slot, type,
                info.SubassemblyName, info.AssemblyGroupName, before, after));
        }
        state[region.RegionGUID] = mappings;
    }
}
if (regionsMatched == 0 || (wantedGuids.Count > 0 && wantedGuids.Count != regionsMatched))
    return RejectWrite("Not every requested region was found in this corridor.", new { regionsMatched, regionsRequested = wantedGuids.Count });
if (plan.Count == 0)
    return RejectWrite("No target slot matches in the selected regions.", new { regionsMatched, slots = slotsSeen.Take(60).ToList() });
if (expectedMappings > 0 && plan.Count != expectedMappings)
    return RejectWrite($"{plan.Count} slots match, not the expected {expectedMappings}.",
        new { matches = plan.Take(60).Select(p => new { baseline = p.baselineName, region = p.regionName, p.slot, p.type, p.subassembly, p.group }).ToList() });
if (plan.Select(p => p.type).Distinct().Count() > 1)
    return RejectWrite("The logical name occurs with several target types. Narrow it with targetType.", new { types = plan.Select(p => p.type).Distinct().ToList() });

var writeOptions = targetToOption.Length > 0 || useSameSideTarget.Length > 0;
var changes = plan.Where(p => writeOptions || !p.before.SequenceEqual(p.after)).ToList();
// An earlier call may have left the corridor out of date, so a requested rebuild does not depend on a change in this one.
var build = rebuild && (changes.Count > 0 || corridor.IsOutOfDate);
if (changes.Count > 0 || build)
{
    var writable = (Corridor)Transaction.GetObject(corridorId, OpenMode.ForWrite);
    BaselineRegion RegionOf(Guid baselineGuid, Guid regionGuid)
    {
        foreach (Baseline b in writable.Baselines)
        {
            if (b.BaselineGuid != baselineGuid) continue;
            foreach (BaselineRegion r in b.BaselineRegions) if (r.RegionGUID == regionGuid) return r;
        }
        throw new InvalidOperationException($"Region {regionGuid} is no longer in the corridor.");
    }
    foreach (var group in changes.GroupBy(p => (p.baseline, p.region)))
    {
        var region = RegionOf(group.Key.baseline, group.Key.region);
        var infos = region.GetTargets();
        if (infos.Count != state[group.Key.region].Count) throw new InvalidOperationException("The target list changed during planning.");
        foreach (var item in group)
        {
            var info = infos[item.slot];
            // One by one: the constructor that takes an array throws on an empty one.
            var ids = new ObjectIdCollection();
            foreach (var id in item.after) ids.Add(id);
            info.TargetIds = ids;
            if (targetToOption.Length > 0) info.TargetToOption = option;
            if (useSameSideTarget.Length > 0) info.UseSameSideTarget = useSameSideTarget == "true";
        }
        region.SetTargets(infos);
    }
    // Every slot of the changed regions must read back as planned, also the ones that were not meant to change.
    void CheckTargets(string when)
    {
        foreach (var group in changes.GroupBy(p => (p.baseline, p.region)))
        {
            var slot = 0;
            foreach (SubassemblyTargetInfo info in RegionOf(group.Key.baseline, group.Key.region).GetTargets())
            {
                if (slot >= state[group.Key.region].Count) throw new InvalidOperationException($"The number of target slots changed {when}; nothing was changed.");
                var planned = group.Where(p => p.slot == slot).Select(p => p.after).FirstOrDefault() ?? state[group.Key.region][slot];
                var actual = info.TargetIds.Cast<ObjectId>().ToList();
                if (actual.Count != planned.Count || actual.Any(id => !planned.Contains(id)))
                    throw new InvalidOperationException($"Target slot {slot} of region {group.Key.region} holds {actual.Count} objects {when}, expected {planned.Count}; nothing was changed.");
                slot++;
            }
            if (slot != state[group.Key.region].Count) throw new InvalidOperationException($"The number of target slots changed {when}; nothing was changed.");
        }
    }
    CheckTargets("after the edit");
    if (build)
    {
        writable.Rebuild();
        CheckTargets("after the rebuild");
    }
}

var result = (Corridor)Transaction.GetObject(corridorId, OpenMode.ForRead);
// After the call Civil 3D rebuilds the corridors that are set to rebuild automatically. In a large model it crashed or hung
// there in about one write of four, when .NET collected garbage meanwhile, and in none of 64 with the collection held.
// So none is collected until 512 MB more have been used.
bool HoldGarbageCollection()
{
    if (!CivilDoc.CorridorCollection.Cast<ObjectId>().Any(id => Transaction.GetObject(id, OpenMode.ForRead) is Corridor { IsReferenceObject: false, RebuildAutomatic: true })) return false;
    try
    {
        if (System.Runtime.GCSettings.LatencyMode == System.Runtime.GCLatencyMode.NoGCRegion) GC.EndNoGCRegion();
        return GC.TryStartNoGCRegion(512L * 1024 * 1024);
    }
    catch (System.Exception ex) when (ex is InvalidOperationException or ArgumentException) { return false; }
}
var garbageCollectionHeld = (changes.Count > 0 || build) && HoldGarbageCollection();
return new
{
    success = true, mode, logicalName, corridor = result.Name, corridorHandle = result.Handle.ToString(),
    regionsMatched, mappingsMatched = plan.Count, mappingsChanged = changes.Count,
    otherMappingsKept = state.Values.Sum(v => v.Count) - plan.Count,
    targets = given.Select(g => new { handle = Hex(g.id), g.type }).ToList(),
    rebuilt = build, corridorOutOfDate = result.IsOutOfDate, garbageCollectionHeld,
    mappingsListed = Math.Min(plan.Count, 100),
    mappings = plan.Take(100).Select(p => new
    {
        baseline = p.baselineName, baselineGuid = p.baseline, region = p.regionName, regionGuid = p.region, regionSlot = p.slot, targetType = p.type,
        subassembly = p.subassembly, assemblyGroup = p.group, changed = changes.Contains(p),
        before = p.before.Select(Hex).ToList(), after = p.after.Select(Hex).ToList()
    }).ToList()
};
```

## Usage Notes

- Read `corridor_target_audit` first: it gives the `parameterLogicalName`, the region GUIDs and what is assigned now. Run this recipe with `preview: true`, check `mappings` (every slot with `before` and `after`), then send the write with `expectedMappings` set to the reviewed number.
- One call changes one logical name. On a mirrored assembly the left and right lane usually have the same logical name; narrow with `subassemblyName` or `assemblyGroupName` when only one side is meant.
- Accepted objects: Offset takes alignments, feature lines, survey figures and 2D or 3D polylines; Elevation takes profiles, feature lines, survey figures and 3D polylines; Surface takes one TIN or grid surface. Pipe targets are not supported. A surface of the same corridor is refused, because the corridor would depend on its own result.
- With several targets in a slot Civil 3D chooses at each station. `targetToOption` and `useSameSideTarget` set the rule; the API allows them only with at least two targets.
- The recipe reads all slots of a changed region back and fails, keeping nothing, when any other slot lost its objects. With `rebuild: true` it reads them once more after the rebuild. In field use target mappings came back empty after other corridor changes, so compare `corridor_target_audit` again when the rebuild is a call of its own.
- The corridor stays out of date until it is rebuilt. `rebuild: true` builds it also when this call changed nothing but an earlier one left it out of date. Leave `rebuild` false for a large corridor and run `rebuild_corridors` in the next call. Then check the built edge with `corridor_offset_check`, or heights with `corridor_elevation_check`.
- Read the full `Database.Filename` and `FingerprintGuid` first and follow the write order of the usage guide (`civil3d_skills` with `action: "guide"`, topic `writing`): send the write once with the matching `expectedDrawing` and `saveDrawing: true`.
- `garbageCollectionHeld` is true when other corridors rebuild automatically after the call; see `rebuild_corridors` for the reason.
- A corridor with a subassembly whose file Civil 3D cannot find (`missingSubassemblyFiles`) is refused: Civil 3D does not list the targets of that subassembly then, so they could not be kept or checked, and the next build would leave it without points, see `rebuild_corridors`.
- Targets belong to a region. Splitting a region, adding one or exchanging its assembly needs a new check of its targets.
