---
name: corridor_applied_section
category: corridors
description: Read the built corridor section at one station of a baseline - region, assembly, and per applied subassembly its coded points, links with slope and length, and shapes with area, by offset and elevation
requires_write: false
aliases: ["korridor keresztszelvény pontjai linkjei egy szelvényben", "applied corridor section at a station points links shapes", "beépített szerelvény adott szelvényben", "corridor section geometry by code at station", "megépült keresztszelvény alakzatokkal", "built cross section at one chainage", "épített rétegek területe szelvényben", "section areas by shape code"]
workflow_tags: ["geometry_query", "source_state"]
tested_civil_version: "2025"
validation_summary: "Live 2025 on 174834f found eight points, eight links and two shapes on two stock lanes at 25 m; on 1342382 an offset assembly's edge equals the corridor's feature line. Shared boundaries, DREF and incomplete geometry tested offline."
parameters:
  - name: corridorHandle
    type: string
    required: true
    description: Hex handle of one corridor
  - name: baselineGuid
    type: string
    required: false
    description: Optional baseline GUID for exact selection, particularly when names repeat (default "")
  - name: baselineName
    type: string
    required: false
    description: Exact baseline name; may be empty when the corridor has one baseline (default "")
  - name: station
    type: double
    required: true
    accepts_station_key: true
    description: Station on the baseline's alignment, in drawing units
  - name: stationSnapTolerance
    type: double
    required: false
    description: The nearest built corridor station is read when it is this close to the given station, in drawing units (default 0.02)
  - name: kind
    type: string
    required: false
    description: Limit geometry and codeFilter to point, link or shape. All three are read by default (all).
  - name: codeFilter
    type: array
    required: false
    description: Codes to list in the chosen kind. Empty lists every coded item (default none).
  - name: exactCodes
    type: bool
    required: false
    description: Match project codes verbatim, including case and spaces. Use true with corridor_code_inventory (default false for existing clients).
  - name: includeUncoded
    type: bool
    required: false
    description: With empty codeFilter, also list items that carry no code (default false)
  - name: maxItems
    type: int
    required: false
    description: Whole section limit on matching points, links and shapes. Increase or narrow codeFilter if exceeded, 1 to 2000 (default 400)
---

## Code Template

```csharp
var corridorHandle = "CORRIDOR_HANDLE";
var baselineName = "";
var baselineGuid = "";
var station = double.NaN;
var stationSnapTolerance = 0.02;
var kind = "all";
var codeFilter = new string[] { };
var exactCodes = false;
var includeUncoded = false;
var maxItems = 400;

codeFilter ??= new string[] { };
kind = (kind ?? "").Trim().ToLowerInvariant();
if (kind != "all" && kind != "point" && kind != "link" && kind != "shape")
    return new { success = false, error = "Use all, point, link or shape." };
var codeComparer = exactCodes ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
if (!double.IsFinite(station)) return new { success = false, error = "station must be a finite number." };
if (!double.IsFinite(stationSnapTolerance) || stationSnapTolerance < 0 || stationSnapTolerance > 10)
    return new { success = false, error = "stationSnapTolerance must be between 0 and 10." };
if (maxItems < 1 || maxItems > 2000) return new { success = false, error = "maxItems must be between 1 and 2000." };

Corridor corridor = null;
if (long.TryParse((corridorHandle ?? "").Trim(), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var handleValue)
    && handleValue > 0 && Database.TryGetObjectId(new Handle(handleValue), out var corridorId) && !corridorId.IsErased)
    corridor = Transaction.GetObject(corridorId, OpenMode.ForRead) as Corridor;
if (corridor == null) return new { success = false, error = "corridorHandle does not resolve to a corridor in this drawing." };

var guid = Guid.Empty;
var byGuid = !string.IsNullOrWhiteSpace(baselineGuid);
if (byGuid && (!Guid.TryParse(baselineGuid, out guid) || guid == Guid.Empty))
    return new { success = false, error = "baselineGuid must be a non-empty GUID." };
var choices = corridor.Baselines.Cast<Baseline>().Select(b => new { baseline = b, name = b.Name, id = b.BaselineGuid }).ToList();
var matching = choices.Where(b => (!byGuid || b.id == guid)
    && (string.IsNullOrWhiteSpace(baselineName) || string.Equals(b.name, baselineName.Trim(), StringComparison.OrdinalIgnoreCase))).ToList();
if (matching.Count != 1)
    return new
    {
        success = false, error = matching.Count == 0 ? "No matching baseline." : "Several baselines match. Select one by baselineGuid.",
        baselines = choices.Select(b => b.name).ToList(),
        baselineChoices = choices.Select(b => new { b.name, baselineGuid = b.id }).ToList()
    };
var baseline = matching[0].baseline;
Civil3DMcpPlugin.BuiltStationIndex built;
try
{
    built = Road.Stations(corridor.IsReferenceObject
        ? baseline.BaselineRegions.Cast<BaselineRegion>().SelectMany(r => r.AppliedAssemblies.Stations())
        : baseline.SortedStations());
}
catch (System.Exception ex) when (ex is not OperationCanceledException)
{
    return new { success = false, error = "Cannot read the built stations.", readError = ex.Message, baselineGuid = baseline.BaselineGuid };
}
if (built.Count == 0) return new { success = false, error = "The baseline has no built stations.", corridorOutOfDate = corridor.IsOutOfDate };

var match = built.Locate(station, stationSnapTolerance);
if (!match.Built.HasValue)
    return new
    {
        success = false, status = match.Status, requestedStationKey = Road.StationKey(station),
        error = match.Status == "ambiguous" ? "Two built stations are equally near." : "No built station within stationSnapTolerance.",
        stationBefore = match.Before, stationAfter = match.After,
        beforeKey = match.Before.HasValue ? Road.StationKey(match.Before.Value) : null,
        afterKey = match.After.HasValue ? Road.StationKey(match.After.Value) : null,
        hint = "Select an exact neighbour or review the build and frequency settings."
    };
var nearest = match.Built.Value;
var regions = baseline.BaselineRegions.Cast<BaselineRegion>()
    .Where(r => nearest >= r.StartStation && nearest <= r.EndStation)
    .Select(r => new { name = r.Name, regionGuid = r.RegionGUID }).ToList();
var regionName = regions.Count == 1 ? regions[0].name : null;
AppliedAssembly applied;
try { applied = baseline.GetAppliedAssemblyAtStation(nearest); }
catch (System.ArgumentException ex) when (ex is not ArgumentOutOfRangeException) { applied = null; }
catch (System.Exception ex) when (ex is not OperationCanceledException)
{
    return new { success = false, error = "Failed to read the applied assembly.", readError = ex.Message, stationKey = Road.StationKey(nearest), regions };
}
if (applied == null) return new { success = false, error = "No assembly is applied at this station (Station not processed).",
    station = Math.Round(nearest, 4), stationKey = Road.StationKey(nearest), region = regionName, regions };

string assemblyHandle = null, assemblyName = null;
try
{
    var appliedId = applied.AssemblyId;
    if (!appliedId.IsNull)
    {
        assemblyHandle = appliedId.Handle.ToString();
        assemblyName = (Transaction.GetObject(appliedId, OpenMode.ForRead) as Autodesk.Civil.DatabaseServices.Assembly)?.Name;
    }
}
catch (System.Exception ex) when (ex is not OperationCanceledException) { assemblyName = null; }

// Civil 3D answers "Cannot get adjusted elevation" at many stations (seen live); it is optional.
double? adjustedElevation = null;
try { adjustedElevation = Math.Round(applied.AdjustedElevation, 4); }
catch (System.Exception ex) when (ex is not OperationCanceledException) { adjustedElevation = null; }

List<string> Codes(CorridorCodeCollection codes)
{
    var list = new List<string>();
    for (var i = 0; i < codes.Count; i++)
        if (!string.IsNullOrWhiteSpace(codes[i])) list.Add(codes[i]);
    return list;
}
bool Wanted(List<string> codes)
{
    if (codes.Count == 0) return includeUncoded && codeFilter.Length == 0;
    return codeFilter.Length == 0 || codes.Any(c => codeFilter.Any(f => codeComparer.Equals(f, c)));
}

// Civil 3D gives the XYZ of a point of an offset assembly in that assembly's own system: X is the
// station and Z the height above its baseline. Its station, offset and height count from the main
// baseline, or from the offset baseline when that one follows its own alignment or feature line.
var offsetParts = new SortedDictionary<string, object>(StringComparer.Ordinal);
Func<CalculatedPoint, Point3d> Placer(AppliedAssembly applied, AppliedSubassembly sub, double at)
{
    List<BaseBaseline> sources = null;
    return point =>
    {
        var soe = point.StationOffsetElevationToBaseline;
        var xyz = point.XYZ;
        if (Math.Abs(xyz.X - soe.X) > 1e-6) return xyz;
        if (sources == null)
        {
            string assemblyOffset = null;
            if (!sub.SubassemblyId.IsNull && Transaction.GetObject(sub.SubassemblyId, OpenMode.ForRead) is Autodesk.Civil.DatabaseServices.Subassembly part && part.AttachedToOffsetAssembly)
                assemblyOffset = part.OffsetAssemblyName;
            var own = assemblyOffset == null ? new List<OffsetBaseline>() : baseline.BaselineRegions.Cast<BaselineRegion>()
                .Where(r => r.AssemblyId == applied.AssemblyId && at >= r.StartStation - 1e-6 && at <= r.EndStation + 1e-6)
                .SelectMany(r => r.OffsetBaselines.Cast<OffsetBaseline>())
                .Where(o => o.Name == assemblyOffset && o.BaselineType == CorridorBaselineType.OffsetBaseline).ToList();
            sources = own.Count > 0 ? own.Cast<BaseBaseline>().ToList() : new List<BaseBaseline> { baseline };
            if (assemblyOffset != null)
                offsetParts[sub.SubassemblyId.Handle.ToString()] = new { subassemblyHandle = sub.SubassemblyId.Handle.ToString(), offsetAssembly = assemblyOffset,
                    measuredFrom = own.Count > 0 ? "offsetBaseline" : "mainBaseline" };
        }
        var places = sources.Select(b => b.StationOffsetElevationToXYZ(soe)).ToList();
        // Two regions that meet here can carry different offset baselines; without one answer there is none.
        return places.All(p => p.DistanceTo(places[0]) < 0.001) ? places[0] : new Point3d(double.NaN, double.NaN, double.NaN);
    };
}

var matchedItems = 0;
var incompleteLinks = 0;
var invalidPoints = 0;
var invalidShapes = 0;
var codeCounts = new Dictionary<string, int[]>(codeComparer);
var labels = new HashSet<string>(StringComparer.Ordinal);
void Count(List<string> codes, int type)
{
    labels.UnionWith(codes);
    foreach (var code in codes.Distinct(codeComparer))
    {
        if (!codeCounts.TryGetValue(code, out var counts)) codeCounts.Add(code, counts = new int[3]);
        counts[type]++;
    }
}
bool Room() => ++matchedItems <= maxItems;

var subassemblies = new List<object>();
foreach (AppliedSubassembly sub in applied.GetAppliedSubassemblies())
{
    string subName = null;
    try { subName = (Transaction.GetObject(sub.SubassemblyId, OpenMode.ForRead) as Autodesk.Civil.DatabaseServices.Subassembly)?.Name; }
    catch (System.Exception ex) when (ex is not OperationCanceledException) { subName = null; }

    var place = Placer(applied, sub, nearest);
    var points = new List<object>();
    if (kind == "all" || kind == "point")
    foreach (CalculatedPoint point in sub.Points)
    {
        var codes = Codes(point.CorridorCodes);
        Count(codes, 0);
        if (!Wanted(codes) || !Room()) continue;
        var soe = point.StationOffsetElevationToBaseline;
        var xyz = place(point);
        if (!double.IsFinite(soe.Y) || !double.IsFinite(soe.Z)
            || !double.IsFinite(xyz.Z) || !double.IsFinite(xyz.X) || !double.IsFinite(xyz.Y)) { invalidPoints++; continue; }
        points.Add(new
        {
            codes,
            offset = Math.Round(soe.Y, 4),
            elevation = Math.Round(xyz.Z, 4),
            elevationToBaseline = Math.Round(soe.Z, 4),
            x = Math.Round(xyz.X, 4),
            y = Math.Round(xyz.Y, 4)
        });
    }

    var links = new List<object>();
    if (kind == "all" || kind == "link")
    foreach (CalculatedLink link in sub.Links)
    {
        var codes = Codes(link.CorridorCodes);
        Count(codes, 1);
        if (!Wanted(codes)) continue;
        var pts = new List<Point3d>();
        var absolute = new List<double>();
        foreach (CalculatedPoint p in link.CalculatedPoints) { pts.Add(p.StationOffsetElevationToBaseline); absolute.Add(place(p).Z); }
        if (pts.Count < 2 || pts.Any(p => !double.IsFinite(p.Y) || !double.IsFinite(p.Z)) || absolute.Any(z => !double.IsFinite(z)))
        { incompleteLinks++; continue; }
        if (!Room()) continue;
        double length = 0;
        for (var i = 1; i < pts.Count; i++)
            length += Math.Sqrt(Math.Pow(pts[i].Y - pts[i - 1].Y, 2) + Math.Pow(pts[i].Z - pts[i - 1].Z, 2));
        // Slope from the end nearer the baseline to the end farther out: negative falls outward.
        var firstIsInner = Math.Abs(pts[0].Y) <= Math.Abs(pts[pts.Count - 1].Y);
        var inner = firstIsInner ? pts[0] : pts[pts.Count - 1];
        var outer = firstIsInner ? pts[pts.Count - 1] : pts[0];
        var run = Math.Abs(outer.Y - inner.Y);
        var oneSide = !pts.Any(p => p.Y < 0) || !pts.Any(p => p.Y > 0);
        var rise = firstIsInner ? absolute.Last() - absolute.First() : absolute.First() - absolute.Last();
        links.Add(new
        {
            codes,
            startOffset = Math.Round(pts[0].Y, 4),
            startElevation = Math.Round(absolute[0], 4),
            endOffset = Math.Round(pts[pts.Count - 1].Y, 4),
            endElevation = Math.Round(absolute[absolute.Count - 1], 4),
            pointCount = pts.Count,
            length = Math.Round(length, 4),
            slopeOutwardPercent = oneSide && run > 1e-9 ? Math.Round(rise / run * 100, 3) : (double?)null
        });
    }

    var shapes = new List<object>();
    if (kind == "all" || kind == "shape")
    foreach (CalculatedShape shape in sub.Shapes)
    {
        var codes = Codes(shape.CorridorCodes);
        Count(codes, 2);
        if (!Wanted(codes) || !Room()) continue;
        var area = shape.Area;
        if (!double.IsFinite(area)) { invalidShapes++; continue; }
        shapes.Add(new { codes, area = Math.Round(area, 4) });
    }

    var origin = sub.OriginStationOffsetElevationToBaseline;
    subassemblies.Add(new
    {
        name = subName,
        handle = sub.SubassemblyId.IsNull ? null : sub.SubassemblyId.Handle.ToString(),
        originOffset = Math.Round(origin.Y, 4),
        originElevationToBaseline = Math.Round(origin.Z, 4),
        points,
        links,
        shapes
    });
}

// Never present a fragment of a section as the complete geometry.
var cut = matchedItems > maxItems;
var geometryComplete = !cut && incompleteLinks + invalidPoints + invalidShapes == 0;
if (!geometryComplete) subassemblies.Clear();
var orderedCodes = codeCounts.OrderBy(p => p.Key, StringComparer.Ordinal).ToArray();
return new
{
    success = true,
    corridor = corridor.Name,
    corridorOutOfDate = corridor.IsOutOfDate,
    baseline = baseline.Name,
    baselineGuid = baseline.BaselineGuid,
    requestedStation = station,
    requestedStationKey = Road.StationKey(station),
    stationKey = Road.StationKey(nearest),
    stationDelta = nearest - station,
    station = Math.Round(nearest, 4),
    snapped = match.Status == "snapped",
    region = regionName,
    regions,
    assembly = assemblyName,
    assemblyHandle,
    adjustedElevation,
    kind, codeFilter, exactCodes,
    mergedCodes = exactCodes ? null : labels.GroupBy(c => c, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.OrderBy(c => c, StringComparer.Ordinal).ToArray()).ToArray(),
    itemsMatched = matchedItems,
    itemsListed = geometryComplete ? matchedItems : 0,
    geometryComplete,
    incompleteLinks, invalidPoints, invalidShapes,
    hint = cut ? "Narrow codeFilter or increase maxItems to include the whole section." : null,
    itemLimitReached = cut,
    codesAtStation = orderedCodes.ToDictionary(p => p.Key, p => p.Value.Sum()),
    sharedCodes = orderedCodes.Where(p => p.Value.Count(n => n > 0) > 1)
        .Select(p => new { code = p.Key, points = p.Value[0], links = p.Value[1], shapes = p.Value[2] }).ToArray(),
    offsetAssemblyParts = offsetParts.Count > 0 ? offsetParts.Values.ToList() : null,
    subassemblies
};
```

## Usage Notes

- Read-only: it reads the corridor as last built and changes nothing. With `corridorOutOfDate` true the section is not a fresh build (after a profile change the points can already sit at the new profile's elevation); ask the user to rebuild first.
- Use `baselineGuid` to resolve same-name baselines. At shared boundaries, `regions` lists all closed intervals and `region` is null. The assembly comes from the actual applied assembly and can be unknown. A link crossing the baseline has no unique outward direction.
- The raw `stationKey` preserves precision. Equal-distance candidates remain unresolved. When `itemLimitReached` is true the geometry is withheld as a unit. Check for transport `truncated` as well. Limit by code and repeat if present.
- The section is read at a built corridor station. A station within `stationSnapTolerance` of one is read there (`snapped: true`); otherwise the reply names the built stations before and after. `add_sample_line_stations_to_corridor` adds a station to the regions.
- `offset` is measured from the baseline: negative is left. `elevation`, `startElevation` and `endElevation` are drawing elevations; `elevationToBaseline` and `originElevationToBaseline` are relative to the baseline's profile point at that station. `x` and `y` of a point are drawing coordinates. A link's `slopeOutwardPercent` runs from its end nearer the baseline to the end farther out, so a negative value falls away from the baseline; a vertical link has none.
- `offsetAssemblyParts` names the subassemblies of an offset assembly. With `measuredFrom: "mainBaseline"` (the constant offset of the assembly) their offsets count from this baseline like the others. With `"offsetBaseline"` the offset assembly follows its own alignment and profile or feature line, and offsets, `elevationToBaseline` and the outward direction of a slope count from that one. Elevations, `x` and `y` are in the drawing in both cases.
- `adjustedElevation` is `null` where Civil 3D cannot give it ("Cannot get adjusted elevation", seen live on a plain corridor along a design profile).
- `mergedCodes` lists labels that differ only in upper and lower case and were treated as one code because `exactCodes` is false. If they are different edges or layers, repeat with `exactCodes: true`.
- `codesAtStation` is a legacy total across the requested kinds, including codes omitted by `codeFilter`. `sharedCodes` splits names that occur on multiple kinds into physical item counts. Use `kind` to isolate point, link or shape and `exactCodes: true` for verbatim labels. Use `corridor_code_inventory` for separate namespaces, co-occurring codes and their geometry across stations. Uncoded items are omitted unless `includeUncoded` is true.
- The parameter values applied at the station (`AppliedSubassembly.Parameters`) are deliberately not read: reading them where a parameter is overridden for a station range has crashed Civil 3D in field use. The geometry here is what those values produced.
- `corridor_section_check` checks many stations for repeated codes, overlaps, missing shapes and short links; this recipe shows one station in full.
