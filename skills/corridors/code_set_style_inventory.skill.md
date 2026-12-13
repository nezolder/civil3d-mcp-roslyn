---
name: code_set_style_inventory
category: corridors
description: List code set styles in a drawing or template, then inspect the point, link and shape entries exposed by one style, including descriptions and display styles
requires_write: false
aliases: ["kódkészletstílusok listája", "sablon kódkészlet stílusai", "pont kapcsolódás alak kódok stílusának leírása", "list code set styles in a drawing template", "code set style descriptions", "inspect code style items without a corridor"]
workflow_tags: ["style_check", "source_state"]
tested_civil_version: "2025"
validation_summary: "Live 2025 on 174834f listed eight styles. One exposed only point entries, although the section contained links and shapes too. Check the built geometry separately."
parameters:
  - name: styleHandle
    type: string
    required: false
    description: Empty lists code set styles. Supply one listed handle to read the currently exposed item collection.
  - name: kind
    type: string
    required: false
    description: Filter visible items by point, link, shape or all (default)
  - name: codes
    type: array
    required: false
    description: Filter visible named items by exact labels (default empty)
  - name: rowOffset
    type: int
    required: false
    description: Skip rows on unchanged inputs (default 0)
  - name: limit
    type: int
    required: false
    description: Rows to return, 1 to 200 (default 40)
---

## Code Template

```csharp
var styleHandle = "";
var kind = "all";
var codes = new string[] { };
var rowOffset = 0;
var limit = 40;

kind = (kind ?? "").Trim().ToLowerInvariant();
codes ??= Array.Empty<string>();
if (kind != "all" && kind != "point" && kind != "link" && kind != "shape")
    return new { success = false, error = "Use all, point, link or shape." };
if (rowOffset < 0 || limit < 1 || limit > 200 || codes.Any(c => string.IsNullOrWhiteSpace(c)))
    return new { success = false, error = "Use a nonnegative rowOffset, limit 1 to 200 and nonblank labels." };
var list = string.IsNullOrWhiteSpace(styleHandle);
var key = 0L;
if (list && (kind != "all" || codes.Length != 0))
    return new { success = false, error = "Select a styleHandle before filtering its items." };
if (!list && (!long.TryParse(styleHandle.Trim(), System.Globalization.NumberStyles.HexNumber,
    System.Globalization.CultureInfo.InvariantCulture, out key) || key <= 0))
    return new { success = false, error = "Use a hexadecimal styleHandle." };

var selected = new HashSet<string>(codes, StringComparer.Ordinal);
var rows = new List<object[]>();
var total = 0;
void Row(params object[] values)
{
    if (total++ >= rowOffset && rows.Count < limit) rows.Add(values);
}
var errors = 0;
var visibleKinds = new HashSet<string>(StringComparer.Ordinal);
string name = null;
string selector = null;

// Host access starts here.
if (list)
{
    foreach (ObjectId styleId in CivilDoc.Styles.CodeSetStyles)
    {
        try
        {
            var entry = Transaction.GetObject(styleId, OpenMode.ForRead) as Autodesk.Civil.DatabaseServices.Styles.CodeSetStyle;
            if (entry == null) { errors++; continue; }
            Row(styleId.Handle.ToString(), entry.Name);
        }
        catch (System.Exception ex) when (ex is not OperationCanceledException) { errors++; }
    }
}
else
{
    var handle = new Handle(key);
    if (!Database.TryGetObjectId(handle, out var id) || id.IsErased ||
        !(Transaction.GetObject(id, OpenMode.ForRead) is Autodesk.Civil.DatabaseServices.Styles.CodeSetStyle style))
        return new { success = false, error = "The handle does not identify a code set style in this drawing." };
    styleHandle = handle.ToString();
    name = style.Name;
    selector = style.SubentityStyleType.ToString();
    // Read the collection that Civil makes available without setting a property
    // on the source style. Never treat a missing row as an absent project code.
    foreach (var item in style)
    {
        try
        {
            var type = item.StyleType switch
            {
                Autodesk.Civil.DatabaseServices.Styles.SubassemblySubentityStyleType.MarkerType => "point",
                Autodesk.Civil.DatabaseServices.Styles.SubassemblySubentityStyleType.LinkType => "link",
                Autodesk.Civil.DatabaseServices.Styles.SubassemblySubentityStyleType.ShapeType => "shape",
                _ => "unknown"
            };
            visibleKinds.Add(type);
            if (kind != "all" && kind != type) continue;
            var role = item.ItemType;
            var label = role == Autodesk.Civil.DatabaseServices.Styles.CodeSetStyleItemType.NormalItemType ? item.Code : null;
            if (selected.Count > 0 && (label == null || !selected.Contains(label))) continue;
            string description = null, display = null;
            try { description = item.Description; }
            catch (System.Exception ex) when (ex is not OperationCanceledException) { errors++; }
            try { display = item.CodeStyleName; }
            catch (System.Exception ex) when (ex is not OperationCanceledException) { errors++; }
            Row(type, label, role.ToString(), description, display);
        }
        catch (System.Exception ex) when (ex is not OperationCanceledException) { errors++; }
    }
}
return new
{
    success = true, view = list ? "styles" : "visibleItems", styleHandle, name, selector,
    coverage = errors > 0 ? "partial" : list ? "complete" : "visibleOnly",
    visibleKinds = list ? null : visibleKinds.OrderBy(t => t, StringComparer.Ordinal).ToArray(),
    errors, total, rowOffset, rowsComplete = rowOffset == 0 && rows.Count == total,
    nextRowOffset = rowOffset < total - rows.Count ? rowOffset + rows.Count : (int?)null,
    columns = list ? new[] { "handle", "name" } : new[] { "kind", "code", "itemType", "description", "codeStyle" },
    rows
};
```

## Usage Notes

- In a drawing created from a template, list styles first. Supply a returned `styleHandle` for the entries of one style. This works independently of the local language and needs no assembly or corridor.
- The item view reports `visibleOnly` because Civil can expose a selected subentity type. It never switches the style's selector. `visibleKinds` covers the collection seen before filtering. `rowsComplete` only concerns matching rows in that collection. An absent row leaves the code unknown. A null code on a default or no-code item is a display rule.
- The descriptions can help interpret names. To verify actual use, supply an assembly or corridor handle to `corridor_code_inventory` and inspect the built section. A style alone cannot identify geometry or establish a design or material requirement.
