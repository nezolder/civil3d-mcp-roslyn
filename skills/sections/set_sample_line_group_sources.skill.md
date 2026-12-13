---
name: set_sample_line_group_sources
category: sections
description: Switch section sources of an existing sample line group on or off - surfaces, corridors, corridor surfaces - with an optional style for each, and list every source of the group with its sampled state
requires_write: true
aliases: ["mintavonal-csoport mintavételi forrásainak bekapcsolása", "sample more sources in a sample line group", "új nyomterv felület hozzáadása a keresztszelvényekhez", "set section sources sampled and style"]
workflow_tags: ["modeling", "source_state"]
tested_civil_version: "2025"
validation_summary: "Live 2025: sources listed in preview; corridor source switched on and off with save (one corridor section per sample line added, then removed); missing style and a section style for a corridor refused. Style selection and readback tested offline only."
verify_after: "Compare `section_inventory` section counts. List sources again in preview with no sources supplied. Check handles, sampled flags and styles."
parameters:
  - name: sampleLineGroupHandle
    type: string
    required: true
    description: Hex handle of the sample line group
  - name: sources
    type: array
    required: false
    description: (handle, styleName) rows of the sources to change, by the handle of the surface, corridor or other source object; an empty style keeps the current one; with no rows nothing is changed and the sources are only listed (default none)
  - name: sampled
    type: bool
    required: false
    description: true switches the listed sources on, false switches them off (default true)
---

## Code Template

```csharp
var sampleLineGroupHandle = "SAMPLE_LINE_GROUP_HANDLE";
var sources = new (string handle, string styleName)[] { };
var sampled = true;

sources ??= new (string handle, string styleName)[] { };

ObjectId? ResolveId(string text)
{
    if (long.TryParse((text ?? "").Trim(), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var value)
        && value > 0 && Database.TryGetObjectId(new Handle(value), out var id) && !id.IsErased)
        return id;
    return null;
}

var groupId = ResolveId(sampleLineGroupHandle);
var group = groupId.HasValue ? Transaction.GetObject(groupId.Value, OpenMode.ForRead) as SampleLineGroup : null;
if (group == null) return RejectWrite("sampleLineGroupHandle does not resolve to a sample line group in this drawing.");

var wanted = new Dictionary<ObjectId, string>();
foreach (var row in sources)
{
    var id = ResolveId(row.handle);
    if (!id.HasValue) return RejectWrite("A source handle does not resolve to an object in this drawing.", new { row.handle });
    if (wanted.ContainsKey(id.Value)) return RejectWrite("A source is listed twice.", new { row.handle });
    wanted[id.Value] = string.IsNullOrWhiteSpace(row.styleName) ? "" : row.styleName;
}

// GetSectionSources needs the group open for write, also for reading.
group.UpgradeOpen();
var all = new List<SectionSource>();
foreach (SectionSource source in group.GetSectionSources()) all.Add(source);

string StyleName(ObjectId styleId)
{
    if (styleId.IsNull || styleId.IsErased) return null;
    try { return (Transaction.GetObject(styleId, OpenMode.ForRead) as Autodesk.Civil.DatabaseServices.Styles.StyleBase)?.Name; }
    catch (System.Exception) { return null; }
}

// Everything is checked before the first change.
var plan = new List<(SectionSource source, ObjectId styleId)>();
foreach (var pair in wanted)
{
    var candidates = all.Where(s => s.SourceId == pair.Key).ToList();
    if (candidates.Count > 1)
        return RejectWrite("Ambiguous section source handle.", new { handle = pair.Key.Handle.ToString(),
            types = candidates.Select(s => s.SourceType.ToString()).ToArray() });
    if (candidates.Count == 0)
        return RejectWrite(
            "An object is not among the section sources of this sample line group.",
            new { handle = pair.Key.Handle.ToString(), available = all.Select(s => new { name = s.SourceName, type = s.SourceType.ToString(), handle = s.SourceId.IsNull ? null : s.SourceId.Handle.ToString() }).ToList() });
    var source = candidates[0];
    var styleId = ObjectId.Null;
    if (sampled && pair.Value != "")
    {
        // Civil 3D does not let the style of a pipe network or grading source be set.
        if (source.SourceType == SectionSourceType.PipeNetwork || source.SourceType == SectionSourceType.Grading)
            return RejectWrite(
                "The style of a pipe network or grading source cannot be set; leave its styleName empty.",
                new { source = source.SourceName, type = source.SourceType.ToString() });
        // A corridor and its surface belong to different style families.
        var isCorridor = source.SourceType == SectionSourceType.Corridor;
        try { styleId = isCorridor ? CivilDoc.Styles.CodeSetStyles[pair.Value] : CivilDoc.Styles.SectionStyles[pair.Value]; }
        catch (System.Exception ex) when (ex is not OperationCanceledException) { styleId = ObjectId.Null; }
        if (styleId.IsNull)
            return RejectWrite(
                isCorridor ? "The named code set style does not exist." : "The named section style does not exist.",
                new { styleName = pair.Value, family = isCorridor ? "codeSet" : "section", source = source.SourceName });
    }
    plan.Add((source, styleId));
}

var changed = new List<object>();
foreach (var item in plan)
{
    var before = item.source.IsSampled;
    var styleBefore = StyleName(item.source.StyleId);
    if (before != sampled) item.source.IsSampled = sampled;
    if (sampled && !item.styleId.IsNull && item.source.StyleId != item.styleId) item.source.StyleId = item.styleId;
    if (item.source.IsSampled != sampled || (!item.styleId.IsNull && item.source.StyleId != item.styleId))
        throw new InvalidOperationException("The section source did not retain the requested sampling state or style.");
    changed.Add(new
    {
        name = item.source.SourceName,
        type = item.source.SourceType.ToString(),
        handle = item.source.SourceId.Handle.ToString(),
        sampledBefore = before,
        sampledAfter = item.source.IsSampled,
        styleBefore,
        styleAfter = StyleName(item.source.StyleId)
    });
}

var listed = new List<object>();
foreach (var source in all)
{
    listed.Add(new
    {
        name = source.SourceName,
        type = source.SourceType.ToString(),
        handle = source.SourceId.IsNull ? null : source.SourceId.Handle.ToString(),
        sampled = source.IsSampled,
        style = StyleName(source.StyleId)
    });
}

return new
{
    success = true,
    group = new { name = group.Name, handle = group.Handle.ToString(), sampleLineCount = group.GetSampleLineIds().Count },
    changedCount = changed.Count(),
    changed,
    sources = listed
};
```

## Usage Notes

- Run it once with no `sources` (and `preview: true`) to list what the group can sample: each source with its type, handle, sampled state and style. Civil 3D gives the list only on a group opened for write, which is why listing needs `civil3d_execute` too.
- `sources` rows name each source by the handle that list shows for it. `sampled: false` switches the listed sources off; their style is then left as it is.
- Select `codeSet` in `road_design_readiness` for the corridor itself. Use `section` for a surface, including a corridor surface. A pipe network or grading source takes none: when sampling, leave the style empty. An empty name keeps the style the source has; a newly sampled source then gets Civil 3D's default.
- Switching a source on makes Civil 3D compute its sections at every sample line of the group, which can take long on a big group; give the call a `timeoutSeconds` that fits, and after a timeout find out what happened before sending anything again.
- Existing section views do not show a newly sampled source by themselves: the source has to be switched on in the section view group's display too (not done by this recipe).
- Civil 3D may mark the drawing modified again right after the save while it updates section views; that is not a failed write.
