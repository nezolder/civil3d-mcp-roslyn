---
name: road_design_readiness
category: workflows
description: List actual style, label set and band set names in a drawing or template, or check an explicit project standard
requires_write: false
aliases: ["rajzi stílusok listája", "nyomvonal feliratkészlet és hossz-szelvény sávcsoport stílusok", "sablon stílusneveinek lekérdezése", "find alignment and profile styles in a DWT", "list section view band sets and group plot styles", "check MT_2025 Hungary baseline road-design styles"]
workflow_tags: ["style_check", "source_state"]
tested_civil_version: "2025"
validation_summary: "Live 2025 on 174834f verified six requested style names on a stock metric drawing. Other families and Unicode comparisons tested offline. Inspect actual labels and bands separately."
parameters:
  - name: families
    type: array
    required: false
    description: Choose alignment, alignmentLabelSet, profile, profileLabelSet, profileView, profileViewBandSet, assembly, codeSet, corridor, sampleLine, section, sectionView, sectionViewBandSet, groupPlot, surface, partsList or superelevationView. Empty uses all, or those in requiredStyles.
  - name: requiredStyles
    type: array
    required: false
    description: Optional (family, name) pairs to verify by exact spelling in the whole collection, independent of paging.
  - name: preset
    type: string
    required: false
    description: Empty by default. MT_2025 explicitly checks the historical Hungarian baseline on its own.
  - name: rowOffset
    type: int
    required: false
    description: Names to skip in each selected family (default 0)
  - name: limit
    type: int
    required: false
    description: Number of names to show per selected family, 1 to 50 (default 3)
---

## Code Template

```csharp
var families = new string[] { };
var requiredStyles = new (string family, string name)[] { };
var preset = "";
var rowOffset = 0;
var limit = 3;

if (limit < 1 || limit > 50 || rowOffset < 0)
    return new { success = false, error = "Use limit 1..50 and a nonnegative rowOffset." };
if (families == null || requiredStyles == null || families.Any(string.IsNullOrWhiteSpace)
    || requiredStyles.Any(r => string.IsNullOrWhiteSpace(r.family) || string.IsNullOrWhiteSpace(r.name)))
    return new { success = false, error = "Use nonblank families and (family, name) pairs." };
if (preset != "" && (preset != "MT_2025" || families.Length != 0 || requiredStyles.Length != 0))
    return new { success = false, error = "Omit preset for project choices, or use MT_2025 on its own." };

// Keep getters lazy. An unavailable family must not invalidate an unrelated request.
var sources = new Dictionary<string, Func<System.Collections.IEnumerable>>(StringComparer.Ordinal) {
    ["alignment"] = () => CivilDoc.Styles.AlignmentStyles,
    ["alignmentLabelSet"] = () => CivilDoc.Styles.LabelSetStyles.AlignmentLabelSetStyles,
    ["profile"] = () => CivilDoc.Styles.ProfileStyles,
    ["profileLabelSet"] = () => CivilDoc.Styles.LabelSetStyles.ProfileLabelSetStyles,
    ["profileView"] = () => CivilDoc.Styles.ProfileViewStyles,
    ["profileViewBandSet"] = () => CivilDoc.Styles.ProfileViewBandSetStyles,
    ["assembly"] = () => CivilDoc.Styles.AssemblyStyles,
    ["codeSet"] = () => CivilDoc.Styles.CodeSetStyles,
    ["corridor"] = () => CivilDoc.Styles.CorridorStyles,
    ["sampleLine"] = () => CivilDoc.Styles.SampleLineStyles,
    ["section"] = () => CivilDoc.Styles.SectionStyles,
    ["sectionView"] = () => CivilDoc.Styles.SectionViewStyles,
    ["sectionViewBandSet"] = () => CivilDoc.Styles.SectionViewBandSetStyles,
    ["groupPlot"] = () => CivilDoc.Styles.GroupPlotStyles,
    ["surface"] = () => CivilDoc.Styles.SurfaceStyles,
    ["partsList"] = () => CivilDoc.Styles.PartsListSet,
    ["superelevationView"] = () => CivilDoc.Styles.SuperelevationViewStyles
};
var minimum = Array.Empty<string>();
if (preset == "MT_2025")
{
    requiredStyles = new[] {
        ("alignment", "Tervező"), ("profile", "Terep"), ("profile", "Tervező"),
        ("profileView", "Út"), ("assembly", "Szabványos"), ("codeSet", "Nyomterv tervező"),
        ("codeSet", "Nyomterv KSZ nyomtatás"), ("sampleLine", "Út mintavonal"),
        ("section", "Meglévő terep"), ("section", "Tervezett pálya"),
        ("sectionView", "Út keresztszelvény rajz"), ("surface", "Szabványos"), ("partsList", "Szabványos")
    };
    minimum = new[] { "corridor", "superelevationView" };
}
var selected = families.Concat(requiredStyles.Select(r => r.family)).Concat(minimum).Distinct(StringComparer.Ordinal).ToList();
if (selected.Count == 0) selected.AddRange(sources.Keys);
var invalid = selected.Where(f => !sources.ContainsKey(f)).ToArray();
if (invalid.Length > 0) return new { success = false, error = "Unknown style family.", invalid, available = sources.Keys.ToArray() };

// Host access starts here.
bool fromFile;
try { fromFile = Document == null; }
catch (InvalidOperationException) { fromFile = true; }
int? dbmod = fromFile ? (int?)null : Convert.ToInt32(Autodesk.AutoCAD.ApplicationServices.Application.GetSystemVariable("DBMOD"));
var groups = new Dictionary<string, object>(StringComparer.Ordinal);
var complete = true;
var checking = requiredStyles.Length != 0;
bool? overallReady = checking ? true : null;
foreach (var family in selected)
{
    var names = new List<string>();
    var errors = 0;
    try
    {
        foreach (ObjectId id in sources[family]())
        {
            try
            {
                var style = Transaction.GetObject(id, OpenMode.ForRead) as Autodesk.Civil.DatabaseServices.Styles.StyleBase;
                var name = style?.Name;
                if (string.IsNullOrWhiteSpace(name)) errors++;
                else names.Add(name);
            }
            catch (System.Exception ex) when (ex is not OperationCanceledException) { errors++; }
        }
    }
    catch (System.Exception ex) when (ex is not OperationCanceledException) { errors++; }

    var expected = requiredStyles.Where(r => r.family == family).Select(r => r.name).Distinct(StringComparer.Ordinal).ToArray();
    var minimumOnly = minimum.Contains(family);
    var required = minimumOnly ? 1 : expected.Length;
    var absent = expected.Except(names, StringComparer.Ordinal).ToList();
    if (minimumOnly && names.Count == 0) absent.Add("at least one style");
    var readable = errors == 0;
    complete &= readable;
    bool? ready = required == 0 ? null : absent.Count == 0 ? true : readable ? false : null;
    if (ready == false) overallReady = false;
    else if (required > 0 && !ready.HasValue && overallReady == true) overallReady = null;

    names.Sort(StringComparer.Ordinal);
    var sample = names.Skip(rowOffset).Take(limit).ToArray();
    var more = rowOffset < names.Count - sample.Length;
    groups.Add(family, new {
        total = readable ? (int?)names.Count : null, errors,
        sample, truncated = rowOffset > 0 || more, nextOffset = more ? (int?)(rowOffset + sample.Length) : null,
        required, ready, missing = readable ? absent : null, unresolved = readable ? null : absent
    });
}
return new {
    success = true, storage = fromFile ? "saved" : "active", dbmod,
    mode = !checking ? "inventory" : preset == "" ? "project" : preset,
    complete, overallReady, groups
};
```

## Usage Notes

- Start with `families: ["alignment","alignmentLabelSet"]` or `["profile","profileLabelSet","profileView","profileViewBandSet"]`. Reuse names unchanged from the intended drawing. For another page pass just that family and its `nextOffset` as `rowOffset` on the same unchanged source.
- Other families are `assembly`, `codeSet`, `corridor`, `sampleLine`, `section`, `sectionView`, `sectionViewBandSet`, `groupPlot`, `surface`, `partsList` and `superelevationView`. Use `code_set_style_inventory` to inspect code set entries. `drawingFile` reads a saved DWG or DWT with no active DBMOD.
- `requiredStyles: [["alignment","Axis A"],["profile","EG"]]` checks exact project names across all pages. Extra `families` only extend the listing. Inventory alone has no pass/fail verdict. With read errors, missing names stay unresolved. A confirmed absence fails the check even if a different requirement is unresolved.
- `preset: "MT_2025"` selects only the historical baseline. The report checks names and minimum counts. Review actual style contents, labels and band sources separately. No styles are chosen or changed.
