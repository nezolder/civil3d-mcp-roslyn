---
name: create_corridor
category: corridors
description: Create a corridor from any number of baselines (alignment with profile, or feature line) and regions with existing assemblies, with section spacing and corridor surfaces when asked, build it and list its regions and empty target slots
requires_write: true
aliases: ["nyomterv létrehozása", "korridor létrehozása nyomvonalból és mintakeresztszelvényből", "nyomterv bázisvonalakkal és régiókkal", "nyomterv felület létrehozása", "create corridor", "new corridor with baselines and regions", "corridor surface from link codes"]
workflow_tags: ["modeling"]
tested_civil_version: "2025"
validation_summary: "Live 2025.2.6 on a generated drawing: alignment and feature line baselines, regions with a gap, spacing, surfaces, styles, preview, undo and the saved file measured without a recipe; wrong inputs refused. Composer parts, offset assemblies and large models unverified."
verify_after: "Read `corridor_region_inventory` for ranges, gaps and sections, `corridor_target_audit` for targets, and check the built shape with `road_section`."
parameters:
  - name: name
    type: string
    required: true
    description: Name of the new corridor
  - name: baselines
    type: array
    required: true
    description: Rows of name, source and profile. source is the hex handle of an alignment or a feature line; profile the handle of a profile of that alignment, "" for a feature line
  - name: regions
    type: array
    required: true
    description: Rows of baseline (its name), name, assembly (hex handle), from, to and spacing, in station order on each baseline. from and to are raw stations as text; "" means the end of the region before (or the start of the baseline) and the end of the baseline. spacing 0 leaves the drawing's default
  - name: surfaces
    type: array
    required: false
    description: Rows of name, linkCodes and featureLineCodes (comma separated, either may be ""), overhang (top, bottom or "") and outerBoundary (true adds the corridor extents as outside boundary)
  - name: layer
    type: string
    required: false
    description: Existing layer for the corridor; empty leaves the drawing's setting (default "")
  - name: codeSetStyle
    type: string
    required: false
    description: Exact name of a code set style for the corridor; empty leaves the drawing's setting (default "")
  - name: surfaceStyle
    type: string
    required: false
    description: Exact name of a surface style for the new corridor surfaces; empty leaves the drawing's setting (default "")
---

## Code Template

```csharp
var name = "CORRIDOR_NAME";
var baselines = new (string name, string source, string profile)[] { };
var regions = new (string baseline, string name, string assembly, string from, string to, double spacing)[] { };
var surfaces = new (string name, string linkCodes, string featureLineCodes, string overhang, bool outerBoundary)[] { };
var layer = "";
var codeSetStyle = "";
var surfaceStyle = "";

var names = StringComparer.OrdinalIgnoreCase;
var invariant = System.Globalization.CultureInfo.InvariantCulture;
string Clean(string text) => (text ?? "").Trim();
List<string> Codes(string text) => Clean(text).Split(',').Select(c => c.Trim()).Where(c => c.Length > 0).Distinct().ToList();
name = Clean(name);
layer = Clean(layer);
codeSetStyle = Clean(codeSetStyle);
surfaceStyle = Clean(surfaceStyle);
if (name.Length == 0 || name == "CORRIDOR_NAME") return RejectWrite("Give the new corridor a name.");
if (baselines == null || baselines.Length == 0 || regions == null || regions.Length == 0) return RejectWrite("Give at least one baseline and one region.");
surfaces ??= new (string name, string linkCodes, string featureLineCodes, string overhang, bool outerBoundary)[] { };
if (baselines.Any(b => Clean(b.name).Length == 0) || baselines.GroupBy(b => Clean(b.name), names).Any(g => g.Count() > 1))
    return RejectWrite("Every baseline needs a name of its own.");
if (regions.Any(r => Clean(r.name).Length == 0) || regions.GroupBy(r => Clean(r.baseline) + "\n" + Clean(r.name), names).Any(g => g.Count() > 1))
    return RejectWrite("Every region needs a name of its own on its baseline.");
foreach (var r in regions)
{
    if (!baselines.Any(b => names.Equals(Clean(b.name), Clean(r.baseline)))) return RejectWrite("A region names a baseline that is not in baselines.", new { region = r.name, r.baseline });
    if (!double.IsFinite(r.spacing) || r.spacing < 0) return RejectWrite("spacing must be zero or greater.", new { region = r.name });
}
var without = baselines.Where(b => !regions.Any(r => names.Equals(Clean(r.baseline), Clean(b.name)))).Select(b => b.name).ToList();
if (without.Count > 0) return RejectWrite("These baselines have no region.", new { baselines = without });
if (surfaces.Any(s => Clean(s.name).Length == 0) || surfaces.GroupBy(s => Clean(s.name), names).Any(g => g.Count() > 1))
    return RejectWrite("Every surface needs a name of its own.");
foreach (var s in surfaces)
{
    if (Codes(s.linkCodes).Count + Codes(s.featureLineCodes).Count == 0) return RejectWrite("A surface needs at least one code.", new { surface = s.name });
    if (!new[] { "", "top", "bottom" }.Contains(Clean(s.overhang).ToLowerInvariant())) return RejectWrite("overhang must be top, bottom or empty.", new { surface = s.name });
}

// Host access starts here.
ObjectId Resolve(string text) =>
    long.TryParse(Clean(text), System.Globalization.NumberStyles.HexNumber, invariant, out var value)
        && value > 0 && Database.TryGetObjectId(new Handle(value), out var id) && !id.IsErased ? id : ObjectId.Null;
T Find<T>(string text) where T : class => Resolve(text) is var id && id.IsNull ? null : Transaction.GetObject(id, OpenMode.ForRead) as T;

foreach (ObjectId id in CivilDoc.CorridorCollection)
    if (names.Equals(((Corridor)Transaction.GetObject(id, OpenMode.ForRead)).Name, name)) return RejectWrite("A corridor with this name exists.", new { name });
foreach (ObjectId id in CivilDoc.GetSurfaceIds())
{
    var present = ((Autodesk.Civil.DatabaseServices.Surface)Transaction.GetObject(id, OpenMode.ForRead)).Name;
    if (surfaces.Any(s => names.Equals(Clean(s.name), present))) return RejectWrite("A surface with this name exists.", new { surface = present });
}
if (layer.Length > 0 && !((LayerTable)Transaction.GetObject(Database.LayerTableId, OpenMode.ForRead)).Has(layer)) return RejectWrite("The layer does not exist.", new { layer });
ObjectId Style(IEnumerable<ObjectId> ids, string wanted) => ids.FirstOrDefault(id => names.Equals(((Autodesk.Civil.DatabaseServices.Styles.StyleBase)Transaction.GetObject(id, OpenMode.ForRead)).Name, wanted));
var codeSetStyleId = codeSetStyle.Length == 0 ? ObjectId.Null : Style(CivilDoc.Styles.CodeSetStyles.Cast<ObjectId>(), codeSetStyle);
if (codeSetStyle.Length > 0 && codeSetStyleId.IsNull) return RejectWrite("The code set style does not exist.", new { codeSetStyle });
var surfaceStyleId = surfaceStyle.Length == 0 ? ObjectId.Null : Style(CivilDoc.Styles.SurfaceStyles.Cast<ObjectId>(), surfaceStyle);
if (surfaceStyle.Length > 0 && surfaceStyleId.IsNull) return RejectWrite("The surface style does not exist.", new { surfaceStyle });

// Where each baseline can have sections: on an alignment as far as its profile goes, on a feature line along its whole length.
var bases = new List<(string name, ObjectId source, ObjectId profile, double start, double end)>();
foreach (var b in baselines)
{
    if (Find<Alignment>(b.source) is Alignment alignment)
    {
        var profile = Find<Profile>(b.profile);
        if (profile == null || profile.AlignmentId != alignment.ObjectId) return RejectWrite("profile does not resolve to a profile of this baseline's alignment.", new { baseline = b.name, b.profile });
        var (start, end) = (Math.Max(alignment.StartingStation, profile.StartingStation), Math.Min(alignment.EndingStation, profile.EndingStation));
        if (end - start <= 1e-6) return RejectWrite("The alignment and the profile have no stations in common.", new { baseline = b.name });
        bases.Add((Clean(b.name), alignment.ObjectId, profile.ObjectId, start, end));
    }
    else if (Find<FeatureLine>(b.source) is FeatureLine line)
    {
        if (Clean(b.profile).Length > 0) return RejectWrite("A feature line baseline takes its heights from the line. Leave profile empty.", new { baseline = b.name });
        bases.Add((Clean(b.name), line.ObjectId, ObjectId.Null, 0, line.Length2D));
    }
    else return RejectWrite("source does not resolve to an alignment or a feature line.", new { baseline = b.name, b.source });
}

// Civil 3D builds a subassembly without any point when it cannot find its file, and gives no error for it.
var missingSubassemblyFiles = new SortedSet<string>(names);
var plan = new List<(string baseline, string name, ObjectId assembly, double start, double end, double spacing)>();
var gaps = new List<object>();
foreach (var b in bases)
{
    var last = double.NaN;
    foreach (var r in regions.Where(r => names.Equals(Clean(r.baseline), b.name)))
    {
        var assembly = Find<Autodesk.Civil.DatabaseServices.Assembly>(r.assembly);
        if (assembly == null) return RejectWrite("assembly does not resolve to an assembly.", new { region = r.name, r.assembly });
        var parts = assembly.Groups.Cast<AssemblyGroup>().Concat(assembly.OffsetAssemblies.Cast<OffsetAssembly>().SelectMany(side => side.Groups.Cast<AssemblyGroup>()))
            .SelectMany(group => group.GetSubassemblyIds().Cast<ObjectId>()).Select(id => (Autodesk.Civil.DatabaseServices.Subassembly)Transaction.GetObject(id, OpenMode.ForRead)).ToList();
        if (parts.Count == 0) return RejectWrite("The assembly has no subassembly.", new { region = r.name, assembly = assembly.Name });
        foreach (var part in parts)
            if (part.Status == SubassemblyStatus.FileNotFound) missingSubassemblyFiles.Add(part.GeometryGenerator?.ProjectOrAssemblyName ?? part.Name);
        var (start, end) = (double.IsNaN(last) ? b.start : last, b.end);
        if (Clean(r.from).Length > 0 && !double.TryParse(Clean(r.from), System.Globalization.NumberStyles.Float, invariant, out start)
            || Clean(r.to).Length > 0 && !double.TryParse(Clean(r.to), System.Globalization.NumberStyles.Float, invariant, out end))
            return RejectWrite("from and to must be raw stations, such as 312.5, or empty.", new { region = r.name, r.from, r.to });
        // A boundary shared with the region before, or with an end of the baseline, must be the same number to the last digit.
        if (Math.Abs(start - last) <= 1e-6) start = last;
        if (Math.Abs(start - b.start) <= 1e-6) start = b.start;
        if (Math.Abs(end - b.end) <= 1e-6) end = b.end;
        if (!(start >= b.start && end <= b.end)) return RejectWrite("The region reaches past its baseline (on an alignment, past its profile).", new { region = r.name, start, end, baselineStart = b.start, baselineEnd = b.end });
        if (!(end - start > 1e-3)) return RejectWrite("The region has no length.", new { region = r.name, start, end });
        if (start < last) return RejectWrite("Regions of one baseline must be given in station order and must not overlap.", new { region = r.name, start, previousEnd = last });
        if (start > last) gaps.Add(new { baseline = b.name, nextRegion = Clean(r.name), from = last, to = start, length = Math.Round(start - last, 4) });
        plan.Add((b.name, Clean(r.name), assembly.ObjectId, start, end, r.spacing));
        last = end;
    }
}
if (missingSubassemblyFiles.Count > 0)
    return RejectWrite("Civil 3D cannot find the files of subassemblies in these assemblies and would build them without any point. Make the files reachable (network drive, VPN, country kit) and open the drawing again.", new { missingSubassemblyFiles });
var mostSections = plan.Where(p => p.spacing > 0).Sum(p => (p.end - p.start) / p.spacing);
if (mostSections > 20000) return RejectWrite("The spacing could make more than 20000 sections.", new { mostSections = Math.Round(mostSections) });

var corridorId = CivilDoc.CorridorCollection.Add(name);
var corridor = (Corridor)Transaction.GetObject(corridorId, OpenMode.ForWrite);
if (layer.Length > 0) corridor.Layer = layer;
if (!codeSetStyleId.IsNull) corridor.CodeSetStyleId = codeSetStyleId;
foreach (var b in bases)
{
    var baseline = b.profile.IsNull ? corridor.Baselines.Add(b.name, b.source) : corridor.Baselines.Add(b.name, b.source, b.profile);
    foreach (var p in plan.Where(p => p.baseline == b.name))
    {
        var region = baseline.BaselineRegions.Add(p.name, p.assembly, p.start, p.end);
        if (p.spacing <= 0) continue;
        var setting = region.AppliedAssemblySetting;
        setting.CorridorAlongCurvesOption = CorridorAlongCurveOption.CurveAtIncrement;
        setting.FrequencyAlongTangents = setting.FrequencyAlongCurves = setting.FrequencyAlongSpirals = setting.FrequencyAlongProfileCurves = p.spacing;
    }
}
corridor.Rebuild();
if (surfaces.Length > 0)
{
    // The codes exist only after the first build.
    var linkCodes = corridor.GetLinkCodes();
    var lineCodes = corridor.GetPointCodes();
    foreach (var s in surfaces)
    {
        var unknown = Codes(s.linkCodes).Where(c => !linkCodes.Contains(c)).Concat(Codes(s.featureLineCodes).Where(c => !lineCodes.Contains(c))).ToList();
        if (unknown.Count > 0) return RejectWrite("The built corridor does not have these codes; nothing was created.", new { surface = s.name, unknown, linkCodes, pointCodes = lineCodes });
        var made = surfaceStyleId.IsNull ? corridor.CorridorSurfaces.Add(Clean(s.name)) : corridor.CorridorSurfaces.Add(Clean(s.name), surfaceStyleId);
        foreach (var code in Codes(s.linkCodes)) made.AddLinkCode(code, true);
        foreach (var code in Codes(s.featureLineCodes)) made.AddFeatureLineCode(code);
        var overhang = Clean(s.overhang).ToLowerInvariant();
        if (overhang.Length > 0) made.OverhangCorrection = overhang == "top" ? OverhangCorrectionType.TopLinks : OverhangCorrectionType.BottomLinks;
        if (s.outerBoundary) made.Boundaries.AddCorridorExtentsBoundary(Clean(s.name));
    }
    corridor.Rebuild();
}

// Read back what was built; a region without sections or with other stations than asked for keeps nothing.
var built = new List<object>();
var slots = new List<(string assembly, string group, string subassembly, string logicalName, string type)>();
foreach (var p in plan)
{
    var region = corridor.Baselines[p.baseline].BaselineRegions[p.name];
    var sections = region.SortedStations().Length;
    if (sections == 0 || Math.Abs(region.StartStation - p.start) > 1e-6 || Math.Abs(region.EndStation - p.end) > 1e-6)
        throw new InvalidOperationException($"Region '{p.name}' was not built as asked: {sections} sections from {region.StartStation.ToString("R", invariant)} to {region.EndStation.ToString("R", invariant)}; nothing was created.");
    var assembly = ((Autodesk.Civil.DatabaseServices.Assembly)Transaction.GetObject(p.assembly, OpenMode.ForRead)).Name;
    built.Add(new { p.baseline, region = region.Name, regionGuid = region.RegionGUID, assembly, start = region.StartStation, end = region.EndStation,
        startRaw = region.StartStation.ToString("R", invariant), endRaw = region.EndStation.ToString("R", invariant), sections });
    foreach (SubassemblyTargetInfo t in region.GetTargets())
        if (t.TargetIds.Count == 0) slots.Add((assembly, t.AssemblyGroupName, t.SubassemblyName, t.LogicalName, t.TargetType.ToString()));
}
var empty = slots.Distinct().ToList();
return new
{
    success = true, corridor = corridor.Name, corridorHandle = corridor.Handle.ToString(), corridor.Layer, codeSetStyle = corridor.CodeSetStyleName,
    corridorOutOfDate = corridor.IsOutOfDate, automaticRebuild = corridor.RebuildAutomatic,
    baselines = bases.Select(b => new { b.name, availableStart = b.start, availableEnd = b.end }).ToList(),
    regions = built, gaps,
    surfaces = corridor.CorridorSurfaces.Cast<CorridorSurface>().Select(s => new { s.Name, surfaceHandle = s.SurfaceId.IsNull ? null : s.SurfaceId.Handle.ToString(), boundaries = s.Boundaries.Count }).ToList(),
    emptyTargetSlots = empty.Count,
    emptyTargets = empty.Take(100).Select(t => new { t.assembly, t.group, t.subassembly, t.logicalName, t.type }).ToList()
};
```

## Usage Notes

- The recipe prescribes no way of modelling. How a road or junction is split into corridors, baselines, regions and assemblies is up to the design; it only builds what is given and refuses what would damage the corridor or leave it empty.
- `assembly_inventory` lists the assemblies with their handles, `list_alignments` and `list_profiles` the baselines. The recipe creates no assembly.
- Regions of one baseline follow each other in station order. Leave `from` empty to begin exactly where the region before ends, or copy a raw station (`endRaw`, `stationKey`) as text. A gap that is meant is fine; every gap is listed in `gaps`.
- `spacing` sets one distance along tangents, curves, spirals and vertical curves, and the curve rule to that distance. Finer settings: `set_corridor_region_frequency`. A region left at the drawing's default can show another curve rule until the drawing is opened again (seen live: by curvature in the open drawing, at an increment in the file).
- `emptyTargets` lists the target slots of the assemblies that have no object, once per assembly. Not every slot needs one. Assign them with `set_corridor_region_targets`, then rebuild.
- Surface codes are checked against the built corridor. A code that only appears once a target is assigned (a daylight slope, for example) is refused before that; the refusal lists the codes that are there. Codes of stock subassemblies follow the language of the installation.
- The corridor is built in this call, twice when it has surfaces. Give a large one a `timeoutSeconds` that fits, and after a timeout find out what happened before sending anything again. Do not change a profile in the same script, see topic `corridors` of the usage guide.
- Read the full `Database.Filename` and `FingerprintGuid` first and follow the write order of the usage guide (`civil3d_skills` with `action: "guide"`, topic `writing`): send the write once with the matching `expectedDrawing` and `saveDrawing: true`.
