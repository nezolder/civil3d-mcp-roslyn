---
name: add_sample_line_stations_to_corridor
category: corridors
description: Add the stations where the sample lines of one group cross each corridor baseline as extra corridor stations, in every baseline region they fall into, so that corridor sections are built exactly at the sample lines
requires_write: true
aliases: ["mintavonal-szelvények hozzáadása a korridor alapvonalaihoz", "add sample line stations to corridor baselines", "korridor kiegészítő szelvények a mintavonalak metszésénél", "corridor frequency stations at sample lines", "épített keresztszelvények kiegészítése mintavonalakkal"]
workflow_tags: ["modeling"]
tested_civil_version: "2025"
validation_summary: "Earlier 2025 live test added two stations from another DWG. On d67e5bc preview reported 20 crossings, 13 planned additions and rejected a changed plan. Current multi-drawing write and rebuild remain unverified."
verify_after: "Use the complete stationPlan with `corridor_section_check` after rebuilding. Check all baseline GUIDs, misses and ties."
parameters:
  - name: corridorHandle
    type: string
    required: true
    description: Hex handle of one corridor
  - name: sampleLineGroupHandle
    type: string
    required: true
    description: Hex handle of the sample line group whose lines give the stations
  - name: sampleLineDrawingPath
    type: string
    required: false
    description: Full path of the saved drawing that holds the sample line group, when it is not this drawing (for example the cross section drawing that references this corridor); read in a side database, read only (default "")
  - name: baselineNameFilter
    type: string
    required: false
    description: Exact baseline name; empty uses every baseline the sample lines cross (default "")
  - name: baselineGuid
    type: string
    required: false
    description: Optional exact baseline GUID, useful for repeated names. Omit to include all matching alignment-based baselines.
  - name: descriptionPrefix
    type: string
    required: false
    description: Text put before the sample line name in each added station's description (default "")
  - name: stationTolerance
    type: double
    required: false
    description: A station closer than this to an existing corridor station of the region is not added, in drawing units (default 0.02; sample line and corridor stations often differ by a fraction of a millimetre)
  - name: rebuild
    type: bool
    required: false
    description: Rebuild the corridor in the same call after adding; leave false for a large corridor and rebuild in a separate call (default false)
  - name: planOnly
    type: bool
    required: false
    description: Calculate crossings without opening the corridor for write, applying or rebuilding. Use preview and omit saveDrawing for a planning call (default false)
  - name: expectedPlanKey
    type: string
    required: false
    description: Optional planKey from a previous planOnly call. Recompute and reject any mismatch or incomplete plan before opening for write.
  - name: planOffset
    type: int
    required: false
    description: Zero-based position in both stationPlan and planned. Later pages require planOnly (default 0)
  - name: planLimit
    type: int
    required: false
    description: Rows of stationPlan and addition details to return, 1 to 200 (default 50)
  - name: maxStations
    type: int
    required: false
    description: Refuse when more than this many stations would be added, 1 to 2000 (default 500)
  - name: allowMissingSubassemblyFiles
    type: bool
    required: false
    description: Go on although Civil 3D cannot find the file of a subassembly (default false); such a subassembly loses its points, links and shapes at the next build
---

## Code Template

```csharp
var corridorHandle = "CORRIDOR_HANDLE";
var sampleLineGroupHandle = "SAMPLE_LINE_GROUP_HANDLE";
var sampleLineDrawingPath = "";
var baselineNameFilter = "";
var baselineGuid = "";
var descriptionPrefix = "";
var stationTolerance = 0.02;
var rebuild = false;
var planOnly = false;
var expectedPlanKey = "";
var planOffset = 0;
var planLimit = 50;
var maxStations = 500;
var allowMissingSubassemblyFiles = false;

if (planOffset < 0 || planLimit < 1 || planLimit > 200)
    return RejectWrite("planOffset must be non-negative and planLimit must be between 1 and 200.");
if (planOffset > 0 && !planOnly)
    return RejectWrite("Use planOnly to read later pages. The write applies the entire plan.");
var selectedGuid = Guid.Empty;
if (!string.IsNullOrWhiteSpace(baselineGuid) &&
    (!Guid.TryParse(baselineGuid.Trim(), out selectedGuid) || selectedGuid == Guid.Empty))
    return RejectWrite("baselineGuid must be a non-empty GUID.");
expectedPlanKey = (expectedPlanKey ?? "").Trim();
if (expectedPlanKey.Length > 0 && (expectedPlanKey.Length != 64 || !expectedPlanKey.All(Uri.IsHexDigit)))
    return RejectWrite("Use a full planKey from the same crossing plan.");

if (!double.IsFinite(stationTolerance) || stationTolerance <= 0 || stationTolerance > 1)
    return RejectWrite("stationTolerance must be greater than 0 and at most 1.");
if (maxStations < 1 || maxStations > 2000) return RejectWrite("maxStations must be between 1 and 2000.");
descriptionPrefix ??= "";

ObjectId Resolve(string text)
{
    if (string.IsNullOrWhiteSpace(text)) return ObjectId.Null;
    if (!long.TryParse(text.Trim(), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var value) || value <= 0)
        return ObjectId.Null;
    return Database.TryGetObjectId(new Handle(value), out var id) && !id.IsErased ? id : ObjectId.Null;
}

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
if (missingSubassemblyFiles.Count > 0 && !planOnly && !allowMissingSubassemblyFiles)
    return RejectWrite("Civil 3D cannot find the files of subassemblies in this corridor and would build them without any point. Make the files reachable (network drive, VPN, country kit) and open the drawing again.", new { missingSubassemblyFiles });
// The plan polyline of every sample line, from this drawing or from a saved drawing read in a side database.
var lines = new List<(string name, string handle, List<Point2d> points)>();
var unreadableLines = 0;
string sourcePath = null, sourceFingerprint = null, groupHandle = null;
string groupName = null;
string ReadGroup(Database db, Transaction tr)
{
    if (!long.TryParse((sampleLineGroupHandle ?? "").Trim(), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var value) || value <= 0
        || !db.TryGetObjectId(new Handle(value), out var groupId) || groupId.IsErased)
        return "sampleLineGroupHandle does not resolve in the drawing that holds the sample lines.";
    var group = tr.GetObject(groupId, OpenMode.ForRead) as SampleLineGroup;
    if (group == null) return "sampleLineGroupHandle does not resolve to a sample line group.";
    groupName = group.Name;
    groupHandle = group.Handle.ToString();
    sourcePath = db.Filename;
    sourceFingerprint = db.FingerprintGuid;
    foreach (ObjectId id in group.GetSampleLineIds())
    {
        var line = tr.GetObject(id, OpenMode.ForRead) as SampleLine;
        if (line == null) { unreadableLines++; continue; }
        var pts = new List<Point2d>();
        for (var i = 0; i < line.Vertices.Count; i++) pts.Add(new Point2d(line.Vertices[i].Location.X, line.Vertices[i].Location.Y));
        if (pts.Count >= 2 && pts.All(p => double.IsFinite(p.X) && double.IsFinite(p.Y)))
            lines.Add((line.Name, line.Handle.ToString(), pts));
        else unreadableLines++;
    }
    return null;
}
string groupError;
var sideDrawing = string.IsNullOrWhiteSpace(sampleLineDrawingPath) ? null : sampleLineDrawingPath.Trim();
if (sideDrawing == null) groupError = ReadGroup(Database, Transaction);
else
{
    if (!System.IO.Path.IsPathRooted(sideDrawing) || !System.IO.File.Exists(sideDrawing))
        return RejectWrite("sampleLineDrawingPath must be the full path of an existing drawing.");
    if (string.Equals(System.IO.Path.GetFullPath(sideDrawing), System.IO.Path.GetFullPath(Database.Filename), StringComparison.OrdinalIgnoreCase))
        return RejectWrite("sampleLineDrawingPath is this drawing; leave it empty.");
    using (var side = new Database(false, true))
    {
        side.ReadDwgFile(sideDrawing, FileOpenMode.OpenForReadAndAllShare, true, null);
        side.CloseInput(true);
        using (var tr = side.TransactionManager.StartOpenCloseTransaction())
        {
            groupError = ReadGroup(side, tr);
            tr.Commit();
        }
    }
}
if (groupError != null) return RejectWrite(groupError);
if (lines.Count == 0) return RejectWrite("The sample line group has no sample lines.");

var failedProjections = 0;
// Where a sample line crosses an alignment: the offset changes sign along a segment; refine by halving.
(double station, double offset)? StationOffsetAt(Alignment alignment, Point2d p)
{
    try
    {
        double station = 0, offset = 0;
        alignment.StationOffset(p.X, p.Y, ref station, ref offset);
        if (double.IsFinite(station) && double.IsFinite(offset)) return (station, offset);
        failedProjections++;
        return null;
    }
    catch (System.Exception ex) when (ex is not OperationCanceledException) { failedProjections++; return null; }
}
List<double> Crossings(Alignment alignment, List<Point2d> pts)
{
    var result = new List<double>();
    for (var i = 1; i < pts.Count; i++)
    {
        var a = pts[i - 1];
        var b = pts[i];
        var sa = StationOffsetAt(alignment, a);
        var sb = StationOffsetAt(alignment, b);
        if (sa == null || sb == null) continue;
        if (Math.Abs(sa.Value.offset) < 1e-9) { result.Add(sa.Value.station); continue; }
        if (Math.Abs(sb.Value.offset) < 1e-9) { result.Add(sb.Value.station); continue; }
        if (Math.Sign(sa.Value.offset) == Math.Sign(sb.Value.offset)) continue;
        var low = a; var high = b; var lowOffset = sa.Value.offset;
        (double station, double offset)? mid = null;
        for (var k = 0; k < 60; k++)
        {
            var m = new Point2d((low.X + high.X) / 2, (low.Y + high.Y) / 2);
            mid = StationOffsetAt(alignment, m);
            if (mid == null) break;
            if (Math.Abs(mid.Value.offset) < 1e-7 || low.GetDistanceTo(high) < 1e-7) break;
            if (Math.Sign(mid.Value.offset) == Math.Sign(lowOffset)) { low = m; lowOffset = mid.Value.offset; } else high = m;
        }
        if (mid != null && Math.Abs(mid.Value.offset) < 1e-4) result.Add(mid.Value.station);
    }
    var last = StationOffsetAt(alignment, pts[pts.Count - 1]);
    if (last != null && Math.Abs(last.Value.offset) < 1e-9) result.Add(last.Value.station);
    return result.Distinct().ToList();
}

// Plan every addition first; nothing is written before the whole plan holds.
// Preserve the line order. It selects the description when crossings coincide.
IEnumerable<string> SourceFields()
{
    yield return sourcePath;
    yield return sourceFingerprint;
    yield return groupHandle;
    yield return sideDrawing == null ? "active" : "saved";
    foreach (var line in lines)
    {
        yield return line.handle;
        yield return line.name;
        yield return line.points.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        foreach (var p in line.points)
        {
            yield return Road.StationKey(p.X);
            yield return Road.StationKey(p.Y);
        }
    }
}
var evidence = new List<string> { "sample-crossings-v1", Database.Filename, Database.FingerprintGuid,
    corridor.Handle.ToString(), Road.ComparisonKey(SourceFields()), selectedGuid.ToString(),
    (baselineNameFilter ?? "").Trim(), descriptionPrefix, Road.StationKey(stationTolerance), rebuild.ToString() };
var missingAlignments = 0;
var missingRegionIdentity = false;
var plan = new List<(Guid guid, string baseline, int regionIndex, Guid regionGuid, string region, double station, string description, string line, string lineHandle)>();
var verification = new Dictionary<(Guid guid, double station), HashSet<string>>();
var matched = new HashSet<Guid>();
var report = new List<object>();
var offsetBaselines = new List<string>();
foreach (Baseline baseline in corridor.Baselines)
{
    if (!string.IsNullOrWhiteSpace(baselineNameFilter) && !string.Equals(baseline.Name, baselineNameFilter.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
    if (selectedGuid != Guid.Empty && baseline.BaselineGuid != selectedGuid) continue;
    if (baseline.IsFeatureLineBased()) { report.Add(new { baseline = baseline.Name, skipped = "feature line based" }); continue; }
    var alignment = Transaction.GetObject(baseline.AlignmentId, OpenMode.ForRead) as Alignment;
    if (alignment == null) { missingAlignments++; report.Add(new { baseline = baseline.Name, skipped = "no alignment" }); continue; }
    var guid = baseline.BaselineGuid;
    if (guid == Guid.Empty || !matched.Add(guid))
        return RejectWrite("Baseline identity is missing or duplicated.", new { baseline = baseline.Name, guid });
    evidence.AddRange(new[] { "baseline", guid.ToString(), alignment.Handle.ToString() });
    var added = 0; var existing = 0; var outside = 0;
    var regions = baseline.BaselineRegions;
    var indexes = new Dictionary<int, Civil3DMcpPlugin.BuiltStationIndex>();
    var additional = new Dictionary<int, List<double>>();
    foreach (var line in lines)
    {
        foreach (var station in Crossings(alignment, line.points))
        {
            evidence.AddRange(new[] { "crossing", line.handle, Road.StationKey(station) });
            var placed = false;
            for (var r = 0; r < regions.Count; r++)
            {
                var region = regions[r];
                if (station < region.StartStation - 1e-9 || station > region.EndStation + 1e-9) continue;
                placed = true;
                var key = (guid, station);
                if (!verification.TryGetValue(key, out var handles)) verification[key] = handles = new HashSet<string>();
                handles.Add(line.handle);
                for (var o = 0; o < region.OffsetBaselines.Count; o++)
                {
                    var name = region.OffsetBaselines[o].Name;
                    if (!offsetBaselines.Contains(baseline.Name + " / " + name)) offsetBaselines.Add(baseline.Name + " / " + name);
                }
                if (!indexes.TryGetValue(r, out var index))
                {
                    indexes[r] = index = Road.Stations(region.SortedStations().Concat(region.AdditionalStations()));
                    additional[r] = new List<double>();
                }
                // Preserve the original strict comparison for additions. A midpoint
                // still has a neighbour inside the tolerance, even when neither wins.
                var nearest = index.Locate(station, stationTolerance);
                missingRegionIdentity |= region.RegionGUID == Guid.Empty;
                evidence.AddRange(new[] { "region", region.RegionGUID.ToString(),
                    r.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    Road.StationKey(region.StartStation), Road.StationKey(region.EndStation),
                    nearest.Status, nearest.Built.HasValue ? Road.StationKey(nearest.Built.Value) : null,
                    station - nearest.Before < stationTolerance ? Road.StationKey(nearest.Before.Value) : null,
                    nearest.After - station < stationTolerance ? Road.StationKey(nearest.After.Value) : null });
                if (nearest.Status == "exact" || station - nearest.Before < stationTolerance || nearest.After - station < stationTolerance
                    || additional[r].Any(s => Math.Abs(s - station) < stationTolerance))
                { existing++; continue; }
                evidence.Add("add");
                plan.Add((guid, baseline.Name, r, region.RegionGUID, region.Name, station, (descriptionPrefix + line.name).Trim(), line.name, line.handle));
                additional[r].Add(station);
                added++;
            }
            if (!placed) outside++;
        }
    }
    report.Add(new { baseline = baseline.Name, baselineGuid = guid, alignment = alignment.Name, alignmentHandle = alignment.Handle.ToString(), toAdd = added, alreadyPresent = existing, crossingsOutsideRegions = outside });
}
if (matched.Count == 0) return RejectWrite("No matching alignment-based baseline.", new { baselines = report });
var identities = !string.IsNullOrWhiteSpace(sourcePath) && !string.IsNullOrWhiteSpace(Database.Filename)
    && Guid.TryParse(sourceFingerprint, out var fromId) && fromId != Guid.Empty
    && Guid.TryParse(Database.FingerprintGuid, out var toId) && toId != Guid.Empty;
var planKey = identities && failedProjections == 0 && unreadableLines == 0 && missingAlignments == 0 && !missingRegionIdentity
    ? Road.ComparisonKey(evidence) : null;
if (expectedPlanKey.Length > 0 && !string.Equals(expectedPlanKey, planKey, StringComparison.OrdinalIgnoreCase))
    return RejectWrite(planKey == null ? "The crossing plan is incomplete." : "The crossing plan changed. Review it again.",
        new { expectedPlanKey, planKey, identities, failedProjections, unreadableLines, missingAlignments, missingRegionIdentity,
            stationsPlanned = plan.Count });
if (!planOnly && plan.Count > maxStations)
    return RejectWrite($"{plan.Count} stations would be added, more than maxStations {maxStations}.", new { baselines = report });

if (!planOnly && plan.Count > 0)
{
    var writable = (Corridor)Transaction.GetObject(corridorId, OpenMode.ForWrite);
    BaselineRegion RegionOf(Guid guid, int index, Guid regionGuid)
    {
        foreach (Baseline b in writable.Baselines)
        {
            if (b.BaselineGuid != guid) continue;
            var region = b.BaselineRegions[index];
            if (region.RegionGUID == regionGuid) return region;
            break;
        }
        throw new InvalidOperationException($"Baseline {guid} or region {regionGuid} changed during planning.");
    }
    foreach (var item in plan) RegionOf(item.guid, item.regionIndex, item.regionGuid).AddStation(item.station, item.description);
    // Postcondition: every planned station is now an additional station of its region. SortedStations lists
    // the built stations and changes only when the corridor is rebuilt; AdditionalStations changes at once.
    foreach (var item in plan)
        if (!RegionOf(item.guid, item.regionIndex, item.regionGuid).AdditionalStations().Any(s => Math.Abs(s - item.station) < 1e-6))
            throw new InvalidOperationException($"Missing added station {Road.StationKey(item.station)} on {item.baseline}.");
    if (rebuild) writable.Rebuild();
}

// Include crossings that were already present. Paging has no effect on a write.
var page = verification.OrderBy(kv => kv.Key.guid).ThenBy(kv => kv.Key.station).Skip(planOffset).Take(planLimit).ToList();
var additions = plan.Skip(planOffset).Take(planLimit).ToList();
var stationPlan = page.Select(kv => new { baselineGuid = kv.Key.guid, stationKey = Road.StationKey(kv.Key.station) }).ToList();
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
var garbageCollectionHeld = !planOnly && rebuild && plan.Count > 0 && HoldGarbageCollection();
return new
{
    success = true,
    planOnly, planKey, planKeyStatus = planKey == null ? "incomplete" : expectedPlanKey.Length > 0 ? "same" : "captured",
    missingAlignments, missingRegionIdentity,
    target = new { databaseFilename = Database.Filename, fingerprintGuid = Database.FingerprintGuid,
        corridorHandle = corridor.Handle.ToString() },
    source = new { databaseFilename = sourcePath, fingerprintGuid = sourceFingerprint, sampleLineGroupHandle = groupHandle,
        storage = sideDrawing == null ? "active" : "saved" },
    stationPlanCount = verification.Count,
    stationPlanComplete = page.Count == verification.Count,
    nextPlanOffset = planOffset < verification.Count - page.Count ? planOffset + page.Count : (int?)null,
    stationPlan,
    sampleLineHandlesByRow = page.Select(kv => kv.Value.OrderBy(h => h, StringComparer.Ordinal).ToList()).ToList(),
    failedProjections, unreadableLines,
    corridor = corridor.Name,
    garbageCollectionHeld, missingSubassemblyFiles,
    sampleLineGroup = groupName,
    sampleLineDrawing = sideDrawing ?? "this drawing",
    sampleLines = lines.Count,
    stationsPlanned = plan.Count,
    stationsAdded = planOnly ? 0 : plan.Count,
    rebuilt = !planOnly && rebuild && plan.Count > 0,
    baselines = report,
    planned = additions.Select(p => new { baseline = p.baseline, baselineGuid = p.guid, region = p.region, p.regionGuid,
        station = Math.Round(p.station, 4), stationKey = Road.StationKey(p.station), sampleLine = p.line, sampleLineHandle = p.lineHandle }).ToList(),
    plannedComplete = plan.Count == additions.Count,
    nextAdditionOffset = planOffset < plan.Count - additions.Count ? planOffset + additions.Count : (int?)null,
    offsetBaselinesNotChanged = offsetBaselines
};
```

## Usage Notes

- For a plan without calling AddStation, use `planOnly: true`, `preview: true` and omit `saveDrawing`. Optional `baselineGuid` narrows the name filter to one baseline. A write recomputes all crossings in its own transaction.
- To keep the reviewed plan, pass its `planKey` as `expectedPlanKey` for later plan pages and the write. Keep both drawings, inputs and rebuild choice the same. A mismatch or incomplete read rejects that call before opening the corridor for write. The key compares source vertices, names, ordered handles, drawing identities, selected axes, crossing stations, affected regions, nearby station matches and planned additions. It says nothing about unrelated drawing changes, missed intersections or another process modifying the source after the read.
- `planLimit` controls detail only. `planOffset` pages both `planned` additions and `stationPlan` crossings. Use `nextAdditionOffset` and `nextPlanOffset` until both are null. One crossing can affect two regions. After adding stations the plan key can change. Preserve the verification rows before applying a large plan.
- The sample lines often live in the cross section drawing, which only references the corridor; the stations must be added in the corridor's source drawing. Run the recipe there with `sampleLineDrawingPath` set to the cross section drawing and `sampleLineGroupHandle` to the group's handle in that drawing. The saved file is read, so save the cross section drawing first when its sample lines changed.
- For every main baseline the station is where the sample line's plan polyline crosses the baseline's alignment, so side streets and other baselines get their own station, not the sample line's station number. A crossing is added to every region of that baseline that contains it, unless the region already has a station within `stationTolerance`.
- Offset baselines are listed in `offsetBaselinesNotChanged`: the .NET API has no call that adds a station to an offset baseline. Their sections follow the main baseline's stations in their region; check them in Civil 3D.
- The corridor is not rebuilt unless `rebuild` is true. For a large corridor rebuild in a separate call (or from the user interface), as the usage guide's topic `civil` advises for long operations. After rebuilding, verify the target file and fingerprint, then pass `corridorHandle` and the returned `stationPlan` rows to `corridor_section_check` in the corridor drawing. Match `stationSnapTolerance` to `stationTolerance`. A group handle belongs to its source drawing and only follows its own alignment.
- The verification plan lists each distinct in-region crossing once per baseline, including already present stations. The rows use raw station strings. `sampleLineHandlesByRow` identifies the contributing lines in the source drawing. Request later pages with `planOnly` and `planOffset = nextPlanOffset` on unchanged inputs. Check `truncated` before advancing a page. An empty plan means no discovered crossings, so skip the section check with that plan.
- Crossings come from offset sign changes on straight segments between sample vertices. Same-side double crossings, tangency, ambiguous projections and points outside the alignment can be missed. Inspect `failedProjections` and `unreadableLines`. Confirm that drawing units and coordinate systems agree.
- A crossing within `stationTolerance` of a built station (`SortedStations`) or of an additional station of the region counts as already present. Added stations appear in the region's `AdditionalStations` at once, but in `SortedStations` (and as sections) only after the corridor is rebuilt; the recipe checks the former. Seen live: sample line stations 0.1 to 15 mm from corridor stations that had been added earlier with rounded values.
- A corridor with a subassembly whose file Civil 3D cannot find (`missingSubassemblyFiles`) is refused: its next build would leave that subassembly without points, see `rebuild_corridors`. `planOnly` still answers.
- `garbageCollectionHeld` is true when other corridors rebuild automatically after the call; see `rebuild_corridors` for the reason.
- Feature line based baselines and data reference corridors are skipped or refused. The recipe changes nothing when every crossing is already present.
- In field use (Civil 3D 2025) sections between corridor stations did not match the sample lines until these stations were added to all affected baselines by hand or by ad hoc scripts.
