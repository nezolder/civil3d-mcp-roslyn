---
name: rebuild_corridors
category: corridors
description: Rebuild corridors of the drawing - those that are out of date, or the listed ones - and optionally out-of-date surfaces, and report for each whether it was out of date before and after
requires_write: true
aliases: ["elavult nyomtervek újraépítése", "rebuild out of date corridors", "korridor újraépítés és elavult felületek frissítése", "rebuild corridor and surfaces"]
workflow_tags: ["modeling", "source_state"]
tested_civil_version: "2025"
validation_summary: "Live 2025.2.6: out-of-date and forced rebuilds, rereadTargets after a moved 3D polyline, refused without a part file; buildAnew on an emptied corridor, a large designed corridor and regions out of order; automatic corridors followed. With assigned targets unverified."
verify_after: "Check `road_context` for corridor freshness, rebuild exclusions and changed targets. Compare `road_section` at affected and neighbouring stations."
parameters:
  - name: corridorHandles
    type: array
    required: false
    description: Hex handles of the corridors to rebuild; empty takes every corridor of the drawing that passes the other filters (default none)
  - name: nameContains
    type: string
    required: false
    description: Only corridors whose name contains this text, ignoring case; used when corridorHandles is empty (default "")
  - name: onlyOutOfDate
    type: bool
    required: false
    description: Rebuild only corridors that Civil 3D marks out of date; false rebuilds every selected corridor (default true)
  - name: rereadTargets
    type: bool
    required: false
    description: Build every region that has targets anew, for a target line that was edited while Civil 3D kept the corridor up to date; needs onlyOutOfDate false (default false)
  - name: buildAnew
    type: bool
    required: false
    description: Build every region anew, also those that Civil 3D takes as unchanged, for a corridor that was once built without the files of its subassemblies; needs onlyOutOfDate false (default false)
  - name: rebuildOutOfDateSurfaces
    type: bool
    required: false
    description: After the corridors, also rebuild every surface of the drawing that is still out of date; reference surfaces are skipped (default false)
  - name: maxCorridors
    type: int
    required: false
    description: Refuse when more corridors than this would be rebuilt, 1 to 200 (default 20)
  - name: allowMissingSubassemblyFiles
    type: bool
    required: false
    description: Go on although Civil 3D cannot find the file of a subassembly (default false); such a subassembly loses its points, links and shapes at the next build
---

## Code Template

```csharp
var corridorHandles = new string[] { };
var nameContains = "";
var onlyOutOfDate = true;
var rereadTargets = false;
var buildAnew = false;
var rebuildOutOfDateSurfaces = false;
var maxCorridors = 20;
var allowMissingSubassemblyFiles = false;

corridorHandles ??= new string[] { };
nameContains = (nameContains ?? "").Trim();
if (maxCorridors < 1 || maxCorridors > 200) return RejectWrite("maxCorridors must be between 1 and 200.");
if ((rereadTargets || buildAnew) && onlyOutOfDate) return RejectWrite("rereadTargets and buildAnew are for corridors that are not marked out of date. Set onlyOutOfDate to false as well.");

var selected = new List<Corridor>();
if (corridorHandles.Length > 0)
{
    foreach (var text in corridorHandles)
    {
        Corridor found = null;
        if (long.TryParse((text ?? "").Trim(), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var value)
            && value > 0 && Database.TryGetObjectId(new Handle(value), out var id) && !id.IsErased)
            found = Transaction.GetObject(id, OpenMode.ForRead) as Corridor;
        if (found == null) return RejectWrite("A corridor handle does not resolve to a corridor in this drawing.", new { handle = text });
        if (!selected.Any(c => c.ObjectId == found.ObjectId)) selected.Add(found);
    }
}
else
{
    foreach (ObjectId id in CivilDoc.CorridorCollection)
    {
        if (id.IsNull || id.IsErased) continue;
        if (!(Transaction.GetObject(id, OpenMode.ForRead) is Corridor corridor)) continue;
        if (nameContains != "" && corridor.Name.IndexOf(nameContains, StringComparison.OrdinalIgnoreCase) < 0) continue;
        selected.Add(corridor);
    }
}

var plan = selected.Where(c => !onlyOutOfDate || c.IsOutOfDate).ToList();
var skippedUpToDate = selected.Where(c => onlyOutOfDate && !c.IsOutOfDate).Select(c => c.Name).ToList();
if (plan.Count > maxCorridors)
    return RejectWrite(
        "More corridors would be rebuilt than maxCorridors allows; narrow the selection or raise maxCorridors.",
        new { wouldRebuild = plan.Select(c => c.Name).ToList() });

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
var missing = selected.Select(c => new { corridor = c.Name, corridorHandle = c.Handle.ToString(), files = MissingFiles(c) }).Where(m => m.files.Count > 0).ToList();
if (!allowMissingSubassemblyFiles && missing.Any(m => plan.Any(c => c.Handle.ToString() == m.corridorHandle)))
    return RejectWrite(
        "Civil 3D cannot find the files of subassemblies in these corridors and would build them without any point. Make the files reachable (network drive, VPN, country kit) and open the drawing again, or leave these corridors out.",
        new { missingSubassemblyFiles = missing });

(int? total, int errors) BuiltStations(Corridor corridor)
{
    var count = 0;
    var errors = 0;
    foreach (Baseline baseline in corridor.Baselines)
    {
        try
        {
            count += corridor.IsReferenceObject
                ? baseline.BaselineRegions.Cast<BaselineRegion>()
                    .SelectMany(region => region.AppliedAssemblies.Stations()).Distinct().Count()
                : baseline.SortedStations().Length;
        }
        catch (System.Exception ex) when (ex is not OperationCanceledException) { errors++; }
    }
    return (errors == 0 ? count : (int?)null, errors);
}

// Civil 3D builds only regions that it takes as changed, and a moved target line does not always count. The same targets or
// the same frequency set again do not count either; an end station that moves a little and back does, and leaves both as they are.
int MarkRegions(Corridor corridor, bool all)
{
    var regions = 0;
    foreach (Baseline baseline in corridor.Baselines)
        foreach (BaselineRegion region in baseline.BaselineRegions)
        {
            if (!all && !region.GetTargets().Cast<SubassemblyTargetInfo>().Any(t => t.TargetIds.Count > 0)) continue;
            var (start, end) = (region.StartStation, region.EndStation);
            if (end - start < 1e-6) continue; // a leftover without length builds nothing
            var added = region.AdditionalStations();
            var step = Math.Min(0.01, (end - start) / 2);
            try
            {
                region.EndStation = end - step;
                region.EndStation = end;
            }
            catch (ArgumentException) when (region.EndStation == end)
            {
                // Civil 3D measures an end against the next region of its list, and refuses every value when that one lies
                // before this region. The start is free then.
                region.StartStation = start + step;
                region.StartStation = start;
            }
            if (region.StartStation != start || region.EndStation != end || !region.AdditionalStations().SequenceEqual(added))
                throw new InvalidOperationException($"Region '{region.Name}' did not come back to its own stations.");
            regions++;
        }
    if (regions > 0 && !corridor.IsOutOfDate) throw new InvalidOperationException("Civil 3D kept the corridor up to date, so its regions would not be built anew.");
    return regions;
}

// A failed rebuild throws, so nothing of this call is kept.
var corridors = new List<object>();
foreach (var corridor in plan)
{
    var wasOutOfDate = corridor.IsOutOfDate;
    var stationsBefore = BuiltStations(corridor);
    corridor.UpgradeOpen();
    var regionsReread = 0;
    try
    {
        if ((rereadTargets || buildAnew) && !corridor.IsReferenceObject) regionsReread = MarkRegions(corridor, buildAnew);
        corridor.Rebuild();
    }
    catch (System.Exception ex)
    {
        throw new InvalidOperationException($"Corridor '{corridor.Name}' could not be rebuilt: {ex.Message}", ex);
    }
    var stationsAfter = BuiltStations(corridor);
    corridors.Add(new
    {
        name = corridor.Name,
        handle = corridor.Handle.ToString(),
        wasOutOfDate,
        regionsReread,
        outOfDateAfter = corridor.IsOutOfDate,
        builtStationsBefore = stationsBefore.total,
        builtStationsAfter = stationsAfter.total,
        stationReadErrorsBefore = stationsBefore.errors,
        stationReadErrorsAfter = stationsAfter.errors
    });
}

var surfaces = new List<object>();
if (rebuildOutOfDateSurfaces)
{
    foreach (ObjectId id in CivilDoc.GetSurfaceIds())
    {
        if (id.IsNull || id.IsErased) continue;
        if (!(Transaction.GetObject(id, OpenMode.ForRead) is Autodesk.Civil.DatabaseServices.Surface surface)) continue;
        if (!surface.IsOutOfDate) continue;
        if (surface.IsReferenceObject)
        {
            surfaces.Add(new { name = surface.Name, handle = surface.Handle.ToString(), rebuilt = false, outOfDateAfter = true, reason = "Reference surface: synchronize it from its source drawing." });
            continue;
        }
        surface.UpgradeOpen();
        try { surface.Rebuild(); }
        catch (System.Exception ex)
        {
            throw new InvalidOperationException($"Surface '{surface.Name}' could not be rebuilt: {ex.Message}", ex);
        }
        surfaces.Add(new { name = surface.Name, handle = surface.Handle.ToString(), rebuilt = true, outOfDateAfter = surface.IsOutOfDate, reason = (string)null });
    }
}

var stillOutOfDate = new List<string>();
foreach (ObjectId id in CivilDoc.CorridorCollection)
{
    if (id.IsNull || id.IsErased) continue;
    if (Transaction.GetObject(id, OpenMode.ForRead) is Corridor corridor && corridor.IsOutOfDate) stillOutOfDate.Add(corridor.Name);
}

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
var garbageCollectionHeld = (corridors.Count > 0 || surfaces.Count > 0) && HoldGarbageCollection();
return new
{
    success = true,
    rebuiltCount = corridors.Count,
    corridors,
    missingSubassemblyFiles = missing,
    skippedUpToDate,
    surfaces,
    garbageCollectionHeld,
    corridorsStillOutOfDate = stillOutOfDate
};
```

## Usage Notes

- Selection: `corridorHandles` when given, otherwise every corridor of the drawing, narrowed by `nameContains`. With `onlyOutOfDate` (the default) a corridor that Civil 3D does not mark out of date is left alone and named in `skippedUpToDate`. Run it with `preview: true` first to see what would be rebuilt. Decide from the out-of-date mark, not from point elevations: a corridor left out of date by a profile change can already show its points at the new profile's elevation.
- A rebuild builds only what Civil 3D takes as changed. After a script had moved the vertices of a 3D polyline that a region targets, the corridor stayed marked up to date and a rebuild kept the old heights, also with `onlyOutOfDate: false`. `rereadTargets: true` (together with `onlyOutOfDate: false`) builds those regions anew; it moves the end station of each a hundredth back and forth for that, which leaves sections, frequency and targets as they are. A moved feature line, offset alignment or target profile was followed by a rebuild with `onlyOutOfDate: false` alone, although the corridor was not marked out of date either. `corridor_elevation_check` and `corridor_offset_check` tell whether the built edge is at its target.
- Corridors are rebuilt in the order given, or in drawing order. For shared dependencies, inspect `change_impact` first. Review incomplete links, cycles and manual inputs before choosing an order. Read back `corridorsStillOutOfDate` and the dependent objects after a stage. Rebuilding a producer can invalidate a previously rebuilt consumer.
- A rebuild can take long on a big corridor; give the call a `timeoutSeconds` that fits, and after a timeout find out what happened before sending anything again.
- **Missing subassembly files.** A subassembly from Subassembly Composer or a country kit refers to a file on this computer or a network drive. When Civil 3D cannot find it, a rebuild after any change leaves the subassembly without points, links and shapes along the whole baseline; the call succeeds, no dialog opens and the corridor is marked up to date. The recipe therefore refuses such corridors and lists the files; `missingSubassemblyFiles` in the result names them for skipped corridors too. `allowMissingSubassemblyFiles: true` builds them all the same.
- **After the file is back** open the drawing again first: Civil 3D remembers for the whole session, across drawings, that it did not find a file. A corridor that was built and saved without it stays empty then, and a plain rebuild does not change that. `buildAnew: true` with `onlyOutOfDate: false` builds every region again; it moves each region's end station (or its start, where Civil 3D refuses the end) a hundredth back and forth, like `rereadTargets`. Check with `corridor_section_check` (`subassembliesWithoutGeometry`).
- **Corridors with automatic rebuild.** When the call has ended, Civil 3D rebuilds the corridors that are set to rebuild automatically and that it takes as affected. In a large designed model it crashed or hung there in about one write of four, or left that corridor out of date, after own code as well as after a recipe: .NET collected garbage in the middle of the rebuild. With the collection held it went well 64 times out of 64, in several sessions. The recipes that build a corridor or change its profile therefore hold it at their end (`garbageCollectionHeld`), until Civil 3D has used 512 MB more; its memory use can stay that much higher for a while. Own code can do the same with `GC.TryStartNoGCRegion(512L * 1024 * 1024)` as its last step.
- A failed rebuild throws before commit. `builtStationsBefore` and `builtStationsAfter` count
  built stations across baselines. When any baseline cannot be read, the total is null and
  `stationReadErrorsBefore` or `stationReadErrorsAfter` records how many reads failed.
  Investigate a verified drop to zero and check the rebuilt sections directly.
- Corridor surfaces follow their corridor. `rebuildOutOfDateSurfaces` is for other surfaces that stayed out of date (for example a surface pasted from a corridor surface); a reference surface is only reported.
- Civil 3D may mark the drawing modified again right after the save while it updates objects that depend on the corridor (section views, sampled sections); that is not a failed write.
