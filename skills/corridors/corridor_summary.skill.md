---
name: corridor_summary
category: corridors
description: Summarize corridors, baselines, regions, surfaces, targets, and rebuild state with bounded details
requires_write: false
aliases: ["nyomterv baseline régió felület és target állapot", "corridor summary with rebuild state and targets", "nyomterv állapotösszegzés", "nyomterv újraépítési állapota", "korridor frissítés szükségessége", "elavult nyomtervek listázása", "list stale corridors and baseline status"]
workflow_tags: ["source_state"]
tested_civil_version: "2025"
validation_summary: "Live 2025.2.6: a designed model with ten corridors; missing subassembly files named in the open drawing and from the file. Offline: a mixed alignment and feature-line fixture. Referenced corridors unverified live."
parameters:
  - name: corridorName
    type: string
    required: false
    description: Optional exact corridor name filter
  - name: limit
    type: int
    required: false
    description: Maximum corridors to return (default 20)
  - name: baselineLimit
    type: int
    required: false
    description: Maximum baseline summaries per corridor (default 20)
---

## Code Template

```csharp
var corridorName = "";
var limit = 20;
var baselineLimit = 20;
if (limit < 1 || baselineLimit < 1) return new { error = "limits must be at least 1" };

var corridors = new List<object>();
var total = 0;
var readErrors = 0;
string Hex(ObjectId id) => id.IsNull ? null : id.Handle.ToString();
string Raw(double? station) => station?.ToString("R", System.Globalization.CultureInfo.InvariantCulture);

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

foreach (ObjectId corridorId in CivilDoc.CorridorCollection)
{
    var corridor = Transaction.GetObject(corridorId, OpenMode.ForRead) as Corridor;
    if (corridor == null) continue;
    if (!string.IsNullOrWhiteSpace(corridorName)
        && !corridor.Name.Equals(corridorName, StringComparison.OrdinalIgnoreCase))
        continue;

    total++;
    if (corridors.Count >= limit) continue;

    var baselines = new List<object>();
    int? totalRegions = 0;

    foreach (Baseline baseline in corridor.Baselines)
    {
        int? regionCount = null;
        try
        {
            regionCount = baseline.BaselineRegions.Count;
            totalRegions += regionCount;
            if (baselines.Count >= baselineLimit) continue;
            var feature = baseline.IsFeatureLineBased();
            var alignmentId = feature ? ObjectId.Null : baseline.AlignmentId;
            var profileId = feature ? ObjectId.Null : baseline.ProfileId;
            var featureId = feature ? baseline.FeatureLineId : ObjectId.Null;
            var alignment = alignmentId.IsNull ? null : Transaction.GetObject(alignmentId, OpenMode.ForRead) as Alignment;
            var profile = profileId.IsNull ? null : Transaction.GetObject(profileId, OpenMode.ForRead) as Profile;
            double? startStation = null;
            double? endStation = null;
            foreach (BaselineRegion region in baseline.BaselineRegions)
            {
                if (!startStation.HasValue || region.StartStation < startStation.Value)
                    startStation = region.StartStation;
                if (!endStation.HasValue || region.EndStation > endStation.Value)
                    endStation = region.EndStation;
            }

            baselines.Add(new {
                name = baseline.Name,
                baselineGuid = baseline.BaselineGuid.ToString(),
                type = baseline.BaselineType.ToString(),
                featureLineBased = feature,
                featureLineHandle = Hex(featureId),
                alignmentName = alignment?.Name,
                alignmentHandle = Hex(alignmentId),
                profileName = profile?.Name,
                profileHandle = Hex(profileId),
                startStation,
                endStation,
                startRaw = Raw(startStation),
                endRaw = Raw(endStation),
                regionCount
            });
        }
        catch (System.Exception ex) when (ex is not OperationCanceledException)
        {
            readErrors++;
            if (regionCount == null) totalRegions = null;
            if (baselines.Count < baselineLimit)
                baselines.Add(new { name = baseline.Name, regionCount, readError = ex.GetType().Name });
        }
    }

    var surfaceNames = corridor.CorridorSurfaces.SurfaceNames()
        .Cast<string>()
        .Take(baselineLimit)
        .ToList();
    int? targetGroupCount = null;
    // Read from a file, every corridor answers an empty list, also one that has targets.
    try { targetGroupCount = corridor.GetTargets().Count; if (targetGroupCount == 0 && DrawingFile != null) targetGroupCount = null; }
    catch (System.Exception ex) when (ex is not OperationCanceledException) { readErrors++; }

    List<string> missingSubassemblyFiles = null;
    try { missingSubassemblyFiles = MissingFiles(corridor); }
    catch (System.Exception ex) when (ex is not OperationCanceledException) { readErrors++; }

    corridors.Add(new {
        name = corridor.Name,
        handle = corridor.Handle.ToString(),
        layer = corridor.Layer,
        style = corridor.StyleName,
        codeSetStyle = corridor.CodeSetStyleName,
        isOutOfDate = corridor.IsOutOfDate,
        isReference = corridor.IsReferenceObject,
        isReferenceStale = corridor.IsReferenceStale,
        baselineTotal = corridor.Baselines.Count,
        baselineReturned = baselines.Count,
        baselineTruncated = corridor.Baselines.Count > baselines.Count,
        totalRegions,
        targetGroupCount,
        missingSubassemblyFiles,
        surfaceCount = corridor.CorridorSurfaces.Count,
        surfaceNamesReturned = surfaceNames.Count,
        surfaceNamesTruncated = corridor.CorridorSurfaces.Count > surfaceNames.Count,
        surfaceNames,
        baselines
    });
}

return new {
    total,
    readErrors,
    returned = corridors.Count,
    truncated = total > corridors.Count,
    limit,
    baselineLimit,
    corridorNameFilter = string.IsNullOrWhiteSpace(corridorName) ? null : corridorName,
    corridors
};
```

## Usage Notes
- `isOutOfDate` is a warning that the corridor needs attention; this query does not rebuild it
- `missingSubassemblyFiles` lists subassembly files that this Civil 3D cannot find (Subassembly Composer packages on a network drive, a country kit). Do not change or rebuild such a corridor: its next build leaves those subassemblies without points, without an error or an out-of-date mark. Make the files reachable and open the drawing again. `corridor_section_check` finds sections that were already built so
- Region details and surface names are sampled to keep the response compact
- Use the baseline GUID and the appropriate source handles. A feature-line baseline has no
  alignment or profile handle. `startRaw` and `endRaw` preserve full station precision.
- A failed baseline read leaves a marked row. An unreadable count is null. Check `readErrors`.
- With `drawingFile` a null `targetGroupCount` is no read error: Civil 3D answers empty target lists for a corridor read from a file. Read targets in the open drawing.
- Target count is an inventory value, not proof that every target assignment is valid
- Offset baselines (an assembly with an offset assembly) are not listed here; `corridor_region_inventory` names them per region.
