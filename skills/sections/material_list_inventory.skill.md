---
name: material_list_inventory
category: sections
description: List existing quantity takeoff material lists of a sample line group with GUIDs, counts and volume method
requires_write: false
aliases: ["mintavonalcsoport anyaglistái azonosítókkal", "meglévő QTO anyaglista GUID lekérdezése", "sample line group material list GUIDs", "inventory quantity takeoff lists"]
workflow_tags: ["quantity_read", "source_state"]
tested_civil_version: "2025"
validation_summary: "Offline 2025 compilation and synthetic material lists with identical names, paging and no lists. Native material-list availability remains unverified."
parameters:
  - name: groupHandle
    type: string
    required: true
    description: Sample line group hex handle from section_inventory
  - name: listOffset
    type: int
    required: false
    description: Zero-based position in this group's material lists (default 0)
  - name: limit
    type: int
    required: false
    description: Up to 200 rows per page (default 50)
---

## Code Template

```csharp
var groupHandle = "SAMPLE_LINE_GROUP_HANDLE";
var listOffset = 0;
var limit = 50;
if (!long.TryParse((groupHandle ?? "").Trim(), System.Globalization.NumberStyles.HexNumber,
    System.Globalization.CultureInfo.InvariantCulture, out var value) || value <= 0)
    return new { success = false, error = "Use a positive sample line group hex handle." };
if (listOffset < 0 || limit < 1 || limit > 200)
    return new { success = false, error = "Use a nonnegative listOffset and limit from 1 to 200." };

// Host access starts here.
if (!Database.TryGetObjectId(new Handle(value), out var id) || id.IsErased
    || !(Transaction.GetObject(id, OpenMode.ForRead) is SampleLineGroup group))
    return new { success = false, error = "An existing sample line group is required." };
var lists = new List<object>();
var collection = group.MaterialLists;
var total = collection.Count;
var offset = Math.Min(listOffset, total);
var index = 0;
foreach (QTOMaterialList list in collection)
{
    if (index++ < offset) continue;
    if (lists.Count >= limit) break;
    lists.Add(new { name = list.Name, guid = list.Guid.ToString(), materialCount = list.Count });
}
var axis = group.ParentAlignmentId;
return new
{
    success = true, groupHandle = group.Handle.ToString(), groupName = group.Name,
    alignmentHandle = axis.IsNull ? null : axis.Handle.ToString(),
    sampleLines = group.GetSampleLineIds().Count, total, listOffset = offset, limit, returned = lists.Count,
    truncated = lists.Count < total,
    calculationMethod = total > 0 ? collection.VolumeCalculationMethodType.ToString() : null,
    nextListOffset = lists.Count > 0 && offset + lists.Count < total ? offset + lists.Count : (int?)null,
    materialLists = lists
};
```

## Usage Notes

- Select an existing list by its GUID and group handle in the same drawing. Names can repeat. Pass the chosen GUID as `materialListGuid` to `material_quantity_report`.
- Check page counts and `truncated` before advancing on an unchanged group. Listing a material does not prove that the calculation matches the present design, sources, factors or sampling.
