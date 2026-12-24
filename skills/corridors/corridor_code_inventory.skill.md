---
name: corridor_code_inventory
category: corridors
description: Discover project point, link and shape codes in a corridor or assembly. Relate actual labels to surfaces, built sides, subassemblies, link endpoints and shape boundaries without a naming convention
requires_write: false
aliases: ["nyomterv pontkódok kapcsolódáskódok alakkódok", "milyen kódokat használ a nyomterv", "mintakeresztszelvény kódok sablon alkotóelem", "csatolás és alakzatkódok listája", "corridor code set point link shape inventory", "discover custom subassembly codes in a template", "which codes define a corridor surface", "built link endpoints shape boundary codes"]
workflow_tags: ["geometry_query", "source_state"]
tested_civil_version: "2025"
validation_summary: "Live 2025 on 174834f verified catalog, assembly and built views at 25 m with shared codes and four uncoded links. Other naming conventions tested offline."
parameters:
  - name: corridorHandle
    type: string
    required: false
    description: One corridor handle. Supply this or assemblyHandle.
  - name: assemblyHandle
    type: string
    required: false
    description: One assembly handle for layout codes before a corridor exists
  - name: view
    type: string
    required: false
    description: auto uses catalog for a corridor, layout for an assembly and built for baseline or station filters. Use built to scan a single baseline.
  - name: baselineGuid
    type: string
    required: false
    description: Main baseline GUID for built geometry. Required when more than one exists.
  - name: stations
    type: array
    required: false
    accepts_station_key: true
    description: Exact built raw keys or numbers. Omit for a range.
  - name: startStation
    type: double
    required: false
    accepts_station_key: true
    description: First raw station inclusive (default no lower bound)
  - name: endStation
    type: double
    required: false
    accepts_station_key: true
    description: Last raw station inclusive (default no upper bound)
  - name: kind
    type: string
    required: false
    description: point, link, shape or all (default)
  - name: codes
    type: array
    required: false
    description: Any of these exact labels, preserving case, punctuation and spaces. Empty includes uncoded items.
  - name: subassemblyHandle
    type: string
    required: false
    description: Restrict built or layout observations to this part
  - name: stationOffset
    type: int
    required: false
    description: Skip this many sorted distinct requests (default 0)
  - name: maxStations
    type: int
    required: false
    description: Built requests per scan, 1 to 500 (default 50)
  - name: rowOffset
    type: int
    required: false
    description: Skip this many groups on the same scan (default 0)
  - name: limit
    type: int
    required: false
    description: Groups to list, 1 to 200 (default 40)
---

## Code Template

```csharp
var corridorHandle = "";
var assemblyHandle = "";
var view = "auto";
var baselineGuid = "";
var stations = new double[] { };
var startStation = double.NaN;
var endStation = double.NaN;
var kind = "all";
var codes = new string[] { };
var subassemblyHandle = "";
var stationOffset = 0;
var maxStations = 50;
var rowOffset = 0;
var limit = 40;

view = (view ?? "").Trim().ToLowerInvariant();
kind = (kind ?? "").Trim().ToLowerInvariant();
stations ??= Array.Empty<double>();
codes ??= Array.Empty<string>();
var layout = !string.IsNullOrWhiteSpace(assemblyHandle);
var byGuid = !string.IsNullOrWhiteSpace(baselineGuid);
var byPart = !string.IsNullOrWhiteSpace(subassemblyHandle);
var range = !double.IsNaN(startStation) || !double.IsNaN(endStation);
var selecting = byGuid || range || stations.Length != 0 || stationOffset != 0;
if (layout == !string.IsNullOrWhiteSpace(corridorHandle))
    return new { success = false, error = "Supply exactly one corridorHandle or assemblyHandle." };
if (view == "auto") view = layout ? "layout" : selecting || byPart ? "built" : "catalog";
if ((view != "catalog" && view != "built" && view != "layout") || (view == "layout") != layout
    || (view != "built" && selecting) || (view == "catalog" && byPart))
    return new { success = false, error = "Use catalog for a corridor, layout for an assembly or built for a baseline and stations." };
if (kind != "all" && kind != "point" && kind != "link" && kind != "shape")
    return new { success = false, error = "Use all, point, link or shape." };
if (codes.Any(c => string.IsNullOrWhiteSpace(c)))
    return new { success = false, error = "Use nonblank exact codes or an empty array." };
if (stationOffset < 0 || maxStations < 1 || maxStations > 500 || rowOffset < 0 || limit < 1 || limit > 200)
    return new { success = false, error = "Offsets must be nonnegative. Use maxStations 1 to 500 and limit 1 to 200." };
if ((range && stations.Length > 0) || double.IsInfinity(startStation) || double.IsInfinity(endStation)
    || startStation > endStation || stations.Any(s => !double.IsFinite(s)))
    return new { success = false, error = "Use an ordered raw range or a list of finite station keys." };

var culture = System.Globalization.CultureInfo.InvariantCulture;
bool Hex(string id, out long key) => long.TryParse((id ?? "").Trim(), System.Globalization.NumberStyles.HexNumber,
    culture, out key) && key > 0;
var partKey = 0L;
if (byPart && !Hex(subassemblyHandle, out partKey))
    return new { success = false, error = "Use a hexadecimal subassemblyHandle." };
if (!Hex(layout ? assemblyHandle : corridorHandle, out var value))
    return new { success = false, error = "Use a hexadecimal handle." };
var guid = Guid.Empty;
if (byGuid && (!Guid.TryParse(baselineGuid, out guid) || guid == Guid.Empty))
    return new { success = false, error = "Use a nonempty baseline GUID." };

// Host access starts here.
if (!Database.TryGetObjectId(new Handle(value), out var id) || id.IsErased)
    return new { success = false, error = "Use a handle in this drawing." };
var entity = Transaction.GetObject(id, OpenMode.ForRead);
var selected = new HashSet<string>(codes, StringComparer.Ordinal);
bool ReadKind(string type) => kind == "all" || kind == type;
bool Wanted(string[] names) => selected.Count == 0 || names.Any(selected.Contains);
string[] Labels(IEnumerable<string> names) => names.Where(c => !string.IsNullOrWhiteSpace(c))
    .Distinct(StringComparer.Ordinal).OrderBy(c => c, StringComparer.Ordinal).ToArray();
string[] Calculated(CorridorCodeCollection names)
{
    var list = new List<string>();
    for (var i = 0; i < names.Count; i++)
        if (!string.IsNullOrWhiteSpace(names[i])) list.Add(names[i]);
    return list.ToArray();
}
var issues = new List<object>();
var issueCount = 0;
void Issue(string source, string reason)
{
    issueCount++;
    if (issues.Count < 12) issues.Add(new { source, reason });
}
var settings = CivilDoc.Settings.DrawingSettings.UnitZoneSettings;
var units = settings.DrawingUnits.ToString();
string StyleName(Func<string> get)
{
    try { return get(); }
    catch (System.Exception ex) when (ex is not OperationCanceledException) { Issue("codeSetStyle", ex.Message); return null; }
}
int? Next(int total) => rowOffset < total - limit ? rowOffset + limit : (int?)null;
bool AllRows(int total) => rowOffset == 0 && total <= limit;

if (layout)
{
    var assembly = entity as Autodesk.Civil.DatabaseServices.Assembly;
    if (assembly == null) return new { success = false, error = "assemblyHandle must identify an assembly." };
    var seen = new HashSet<ObjectId>();
    var parts = new List<object>();
    var rows = new List<object[]>();
    var partsRead = 0;
    var total = 0;
    void Group(Autodesk.Civil.DatabaseServices.AssemblyGroup group, bool offset)
    {
        foreach (ObjectId partId in group.GetSubassemblyIds())
        {
            if (partId.IsNull || partId.IsErased) { Issue("layout", "Missing subassembly."); continue; }
            if ((byPart && partId.Handle.Value != partKey) || !seen.Add(partId)) continue;
            try
            {
                var part = Transaction.GetObject(partId, OpenMode.ForRead) as Autodesk.Civil.DatabaseServices.Subassembly;
                if (part == null) throw new InvalidOperationException("Missing subassembly.");
                var items = new List<(string type, string[] labels)>();
                if (ReadKind("point")) foreach (var point in part.Points) items.Add(("point", Labels(point.Codes)));
                if (ReadKind("link")) foreach (var link in part.Links) items.Add(("link", Labels(link.Codes)));
                if (ReadKind("shape")) foreach (var shape in part.Shapes) items.Add(("shape", Labels(shape.Codes)));
                var partInfo = new { handle = partId.Handle.ToString(), name = part.Name, group = group.Name, offset, items = items.Count };
                partsRead++;
                var index = parts.Count;
                foreach (var item in items)
                {
                    if (!Wanted(item.labels) || total++ < rowOffset || rows.Count == limit) continue;
                    if (index == parts.Count) parts.Add(partInfo);
                    rows.Add(new object[] { item.type, item.labels, index });
                }
            }
            catch (System.Exception ex) when (ex is not OperationCanceledException) { Issue(partId.Handle.ToString(), ex.Message); }
        }
    }
    foreach (var group in assembly.Groups) Group(group, false);
    foreach (Autodesk.Civil.DatabaseServices.OffsetAssembly offset in assembly.OffsetAssemblies)
        foreach (var group in offset.Groups) Group(group, true);
    return new
    {
        success = true, view, kind, assembly = assembly.Name, assemblyHandle = assembly.Handle.ToString(),
        codeSetStyle = StyleName(() => assembly.CodeSetStyleName), partsRead,
        coverage = issueCount > 0 ? "partial" : partsRead == 0 ? "empty" : "complete",
        issueCount, issues, total, rowOffset, rowsComplete = AllRows(total), nextRowOffset = Next(total),
        columns = new[] { "kind", "codes", "part" }, parts, rows
    };
}

var corridor = entity as Corridor;
if (corridor == null) return new { success = false, error = "corridorHandle must identify a corridor." };
var handle = corridor.Handle.ToString();
var corridorOutOfDate = corridor.IsOutOfDate;
bool? referenceStale = null;
var referenceUnavailable = false;
if (corridor.IsReferenceObject)
{
    try
    {
        referenceUnavailable = !corridor.IsReferenceValid || !corridor.IsReferencedSourceExisting;
        if (!referenceUnavailable) referenceStale = corridor.IsReferenceStale;
    }
    catch (System.Exception ex) when (ex is not OperationCanceledException) { referenceUnavailable = true; }
}
if (view == "catalog")
{
    // Keep definitions and surface inputs distinct from measured use.
    var names = new HashSet<(string type, string label)>();
    var inputs = new Dictionary<(string type, string label), List<int>>();
    var featureLines = new Dictionary<(string type, string label), List<int>>();
    var definitions = new List<object>();
    void Collect(string type, Func<string[]> get, int surface = -1, bool feature = false)
    {
        if (!ReadKind(type)) return;
        try
        {
            foreach (var label in Labels(get()))
            {
                if (selected.Count != 0 && !selected.Contains(label)) continue;
                var key = (type, label);
                if (surface < 0) names.Add(key);
                else
                {
                    var lookup = feature ? featureLines : inputs;
                    if (!lookup.TryGetValue(key, out var refs)) lookup.Add(key, refs = new List<int>());
                    if (!refs.Contains(surface)) refs.Add(surface);
                }
            }
        }
        catch (System.Exception ex) when (ex is not OperationCanceledException)
        { Issue((surface < 0 ? "corridor" : "surface " + surface) + " " + type, ex.Message); }
    }
    Collect("point", () => corridor.GetPointCodes());
    Collect("link", () => corridor.GetLinkCodes());
    Collect("shape", () => corridor.GetShapeCodes());
    if (kind != "shape")
    {
        try
        {
            foreach (CorridorSurface surface in corridor.CorridorSurfaces)
            {
                var index = definitions.Count;
                string name = null, surfaceHandle = null;
                bool? isBuild = null;
                try
                {
                    name = surface.Name;
                    isBuild = surface.IsBuild;
                    var surfaceId = surface.SurfaceId;
                    if (!surfaceId.IsNull && !surfaceId.IsErased) surfaceHandle = surfaceId.Handle.ToString();
                }
                catch (System.Exception ex) when (ex is not OperationCanceledException) { Issue("surface " + index, ex.Message); }
                definitions.Add(new { name, surfaceHandle, isBuild });
                Collect("link", () => surface.LinkCodes(), index);
                Collect("point", () => surface.PointCodes(), index);
                Collect("point", () => surface.FeatureLineCodes(), index, true);
            }
        }
        catch (System.Exception ex) when (ex is not OperationCanceledException) { Issue("surfaces", ex.Message); }
    }
    var order = new[] { "point", "link", "shape" };
    var keys = names.Union(inputs.Keys).Union(featureLines.Keys).OrderBy(k => Array.IndexOf(order, k.type))
        .ThenBy(k => k.label, StringComparer.Ordinal).ToArray();
    // Keep references local to the delivered rows so narrower pages also
    // bound the cost of very large assemblies and surface lists.
    var indices = new Dictionary<int, int>();
    var surfaces = new List<object>();
    int Local(int original)
    {
        if (!indices.TryGetValue(original, out var index))
        {
            indices.Add(original, index = surfaces.Count);
            surfaces.Add(definitions[original]);
        }
        return index;
    }
    var rows = keys.Skip(rowOffset).Take(limit).Select(k => new object[]
    {
        k.type, k.label, names.Contains(k),
        inputs.TryGetValue(k, out var refs) ? refs.Select(Local).ToArray() : Array.Empty<int>(),
        featureLines.TryGetValue(k, out var edges) ? edges.Select(Local).ToArray() : Array.Empty<int>()
    }).ToArray();
    return new
    {
        success = true, view, kind, corridor = corridor.Name, corridorHandle = handle, codeSetStyle = StyleName(() => corridor.CodeSetStyleName),
        corridorOutOfDate, referenceStale, referenceUnavailable,
        coverage = issueCount == 0 ? "complete" : "partial", issueCount, issues,
        total = keys.Length, rowOffset, rowsComplete = AllRows(keys.Length), nextRowOffset = Next(keys.Length),
        columns = new[] { "kind", "code", "inCorridor", "surfaceIndices", "featureLineSurfaceIndices" }, surfaces, rows
    };
}

var choices = corridor.Baselines.Cast<Baseline>().ToArray();
var matches = choices.Where(b => !byGuid || b.BaselineGuid == guid).ToArray();
if (matches.Length != 1)
    return new { success = false, error = "Select one main baseline by baselineGuid.",
        baselineChoices = choices.Select(b => new { name = b.Name, baselineGuid = b.BaselineGuid }).ToArray() };
var baseline = matches[0];
var regions = baseline.BaselineRegions.Cast<BaselineRegion>().Select(r =>
    (guid: r.RegionGUID, start: r.StartStation, end: r.EndStation, enabled: r.NeedsProcessing)).ToArray();
var baselineRebuildEnabled = baseline.NeedsProcessing;
var built = Road.Stations(corridor.IsReferenceObject
    ? baseline.BaselineRegions.Cast<BaselineRegion>().SelectMany(r => r.AppliedAssemblies.Stations())
    : baseline.SortedStations());
var requested = stations.Length != 0 ? stations.Distinct().OrderBy(v => v).ToArray() :
    built.Between(double.IsNaN(startStation) ? double.NegativeInfinity : startStation,
        double.IsNaN(endStation) ? double.PositiveInfinity : endStation).ToArray();
var first = Math.Min(stationOffset, requested.Length);
var end = first + Math.Min(maxStations, requested.Length - first);
var indexOfCodes = Road.Codes();
var read = 0;
var withoutMatch = 0;
var disabled = 0;
var uncertain = 0;
var missingHandles = 0;
for (var pos = first; pos < end; pos++)
{
    var raw = requested[pos];
    var stationKey = Road.StationKey(raw);
    if (built.IndexOf(raw) < 0) { Issue(stationKey, "notBuilt"); continue; }
    try
    {
        AppliedAssembly applied;
        try { applied = baseline.GetAppliedAssemblyAtStation(raw); }
        catch (System.ArgumentException ex) when (ex is not ArgumentOutOfRangeException) { applied = null; }
        if (applied == null) { Issue(stationKey, "noAssembly"); continue; }
        var actual = applied.AssemblyId;
        var unknownHandle = actual.IsNull;
        var section = new Civil3DMcpPlugin.CorridorCodeIndex.Section();
        foreach (AppliedSubassembly sub in applied.GetAppliedSubassemblies())
        {
            var partId = sub.SubassemblyId;
            if (partId.IsNull) unknownHandle = true;
            if (byPart && (partId.IsNull || partId.Handle.Value != partKey)) continue;
            var part = partId.IsNull ? null : partId.Handle.ToString();
            if (ReadKind("point"))
            {
                foreach (CalculatedPoint point in sub.Points)
                {
                    var labels = Calculated(point.CorridorCodes);
                    if (!Wanted(labels)) continue;
                    var p = point.StationOffsetElevationToBaseline;
                    section.Point(part, labels, p.Y, p.Z);
                }
            }
            if (ReadKind("link"))
            {
                foreach (CalculatedLink link in sub.Links)
                {
                    var labels = Calculated(link.CorridorCodes);
                    if (!Wanted(labels)) continue;
                    var vertices = new List<(double offset, double relative, string[] codes)>();
                    foreach (CalculatedPoint point in link.CalculatedPoints)
                    {
                        var p = point.StationOffsetElevationToBaseline;
                        vertices.Add((p.Y, p.Z, Calculated(point.CorridorCodes)));
                    }
                    section.Link(part, labels, vertices);
                }
            }
            if (ReadKind("shape"))
            {
                foreach (CalculatedShape shape in sub.Shapes)
                {
                    var labels = Calculated(shape.CorridorCodes);
                    if (!Wanted(labels)) continue;
                    var boundary = new List<string[]>();
                    var vertices = new List<(double offset, double relative)>();
                    foreach (CalculatedLink edge in shape.CalculatedLinks)
                    {
                        boundary.Add(Calculated(edge.CorridorCodes));
                        var previous = vertices.Count;
                        foreach (CalculatedPoint point in edge.CalculatedPoints)
                        {
                            var p = point.StationOffsetElevationToBaseline;
                            vertices.Add((p.Y, p.Z));
                        }
                        if (vertices.Count - previous < 2) throw new InvalidOperationException("Incomplete shape boundary link.");
                    }
                    section.Shape(part, labels, shape.Area, boundary, vertices);
                }
            }
        }
        // Never contribute a prefix from a failed station. Preserve all closed
        // intervals at a shared boundary and the assembly Civil actually used.
        var candidates = regions.Where(r => raw >= r.start && raw <= r.end).ToArray();
        bool? enabled = candidates.Length == 1 ? baselineRebuildEnabled && candidates[0].enabled : null;
        var before = indexOfCodes.Items;
        indexOfCodes.Add(section, stationKey, candidates.Select(r => r.guid).ToArray(), enabled,
            actual.IsNull ? null : actual.Handle.ToString());
        if (indexOfCodes.Items == before) withoutMatch++;
        if (unknownHandle) missingHandles++;
        if (enabled == null) uncertain++;
        if (enabled == false) disabled++;
        read++;
    }
    catch (System.Exception ex) when (ex is not OperationCanceledException) { Issue(stationKey, ex.Message); }
}
var page = indexOfCodes.Page(rowOffset, limit);
return new
{
    success = true, view, kind, corridor = corridor.Name, corridorHandle = handle, units,
    corridorOutOfDate, referenceStale, referenceUnavailable,
    baseline = baseline.Name, baselineGuid = baseline.BaselineGuid, baselineRebuildEnabled,
    stationSource = stations.Length > 0 ? "listed" : "range", stationsRequested = requested.Length,
    duplicateRequests = stations.Length > 0 ? stations.Length - requested.Length : 0,
    stationOffset = first, stationsProcessed = end - first, stationsRead = read,
    stationsWithoutMatch = withoutMatch, uncertainRegions = uncertain, rebuildDisabledStations = disabled, missingHandles,
    coverage = requested.Length == 0 ? "empty" : read == 0 ? "unknown" : read == requested.Length ? "complete" : "partial",
    issueCount, issues, nextStationOffset = end < requested.Length ? end : (int?)null,
    items = indexOfCodes.Items, uncoded = indexOfCodes.Uncoded, total = indexOfCodes.Count, rowOffset,
    rowsComplete = AllRows(indexOfCodes.Count), nextRowOffset = Next(indexOfCodes.Count),
    columns = new[] { "kind", "codes", "context", "side", "stations", "items", "maxAtStation",
        "firstKey", "lastKey", "bounds", "geometry" },
    contexts = page.contexts, rows = page.rows
};
```

## Usage Notes

- Start with a corridor handle. `catalog` separates point, link and shape labels returned by Civil. `surfaceIndices` lists direct point or link inputs. `featureLineSurfaceIndices` gives feature line references separately on point rows. Both index the current page's `surfaces` from zero. Check the name, handle and build setting. A null handle leaves the surface identity unresolved. A code can be present in a surface definition only. Check `issues` for an unreadable source. An occurrence in a definition does not establish a built layer.
- With `assemblyHandle` alone, `layout` reads the points, links and shapes currently available on main and offset assembly groups. `part` indexes the current page's `parts`. `partsRead` counts all parts read within the selected scope, including empty ones. Each row represents one layout item. Layout can be empty or conditional. The query never runs an assembly, changes a code set style or reads applied parameters. A style by itself has no built geometry.
- For example use `{"corridorHandle":"A1","view":"built","stations":["25","50"]}` with real handles and keys. Pick a main `baselineGuid` for a branch. Stations are exact, sorted and deduplicated. Omit them to scan a range. Inspect `corridorOutOfDate`, reference flags and rebuild participation independently of read coverage.
- `built` groups items by kind, exact set of labels, context, side and connectivity. `context` indexes the current page's `contexts`. Region GUIDs include all closed intervals at a boundary. `stations` counts distinct observed sections, `items` counts physical occurrences, and `maxAtStation` greater than one signals multiplicity. First and last keys do not imply continuity. `bounds` holds min and max offset then min and max elevation relative to the baseline in drawing units.
- Link endpoint codes run nearer to farther on one side. Crossing links keep traversal order. More than two vertices can include breaks. Shape `area` gives minimum and maximum section area in squared drawing units. `boundaryCodes` holds a sorted list of label sets, one per boundary link including repetitions and empty sets. Its order does not describe the polygon. A missing boundary gives unknown side and null bounds. Code overlap alone cannot prove a particular layer, adjacency to a particular item, or a material quantity.
- Empty `codes` on an item means uncoded. Input `codes` matches any exact label in `kind`, preserving other labels on the same item. Use `exactCodes: true` in the geometry and audit recipes. Preserve case, accents, spaces and punctuation. A label can exist on more than one kind or layer. Select the intended surface and confirm an exact station with `corridor_applied_section` before measuring with `road_section`. Use separate sides and subassembly handles when appropriate.
- Offsets of an offset assembly's items count from the main baseline, or from the offset baseline when that one follows its own alignment or feature line. `corridor_applied_section` says which (`offsetAssemblyParts`).
- Page through `nextRowOffset` with the same station filters before using `nextStationOffset` and resetting `rowOffset`. Keep the drawing unchanged. Counts are local to the station page. `coverage` measures reads. `rowsComplete` measures delivery. An empty match on a partial, stale or failed read cannot establish absence. At most 12 issues are shown. Narrow the scan to inspect failures.
