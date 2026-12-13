---
name: section_inventory
category: sections
description: Inventory sample-line groups and return a bounded list of sample lines with section and view counts
requires_write: false
aliases: ["mintavonalak és keresztszelvény nézetek leltára", "cross section inventory with sample-line and view counts", "keresztszelvény darabszám nyomvonalanként"]
workflow_tags: ["source_state"]
tested_civil_version: "2025"
validation_summary: "Live 2025 on d67e5bc located the final line and ground section in a 20-line group. Multiple groups, paging and error handling tested offline. Native view counts remain unverified."
parameters:
  - name: alignmentName
    type: string
    required: false
    description: Optional exact alignment name filter
  - name: limit
    type: int
    required: false
    description: Maximum sample-line records (default 200). Use 0 for group discovery.
  - name: alignmentHandle
    type: string
    required: false
    description: Optional alignment hex handle in this drawing
  - name: groupHandle
    type: string
    required: false
    description: Optional sample line group hex handle. All supplied filters must match.
  - name: groupOffset
    type: int
    required: false
    description: Zero-based group position in the filtered inventory (default 0)
  - name: groupLimit
    type: int
    required: false
    description: Maximum group records (default 50). Use 0 for lines only.
  - name: lineOffset
    type: int
    required: false
    description: Zero-based line position across all filtered groups (default 0)
---

## Code Template

```csharp
var alignmentName = "";
var limit = 200;
var alignmentHandle = "";
var groupHandle = "";
var groupOffset = 0;
var groupLimit = 50;
var lineOffset = 0;
if (limit < 0 || groupLimit < 0 || lineOffset < 0 || groupOffset < 0)
    return new { success = false, error = "Use nonnegative group and line limits and offsets." };
var invariant = System.Globalization.CultureInfo.InvariantCulture;
string Key(string value)
{
    if (string.IsNullOrWhiteSpace(value)) return "";
    return long.TryParse(value.Trim(), System.Globalization.NumberStyles.HexNumber, invariant, out var h) && h > 0
        ? h.ToString("X", invariant) : null;
}
var axisKey = Key(alignmentHandle);
var groupKey = Key(groupHandle);
if (axisKey == null || groupKey == null)
    return new { success = false, error = "Use positive hex handles or omit the filter." };
var byName = !string.IsNullOrWhiteSpace(alignmentName);

var groups = new List<object>();
var sampleLines = new List<object>();
var groupTotal = 0;
var total = 0;
var groupErrors = 0;
var lineErrors = 0;
foreach (ObjectId alignmentId in CivilDoc.GetAlignmentIds())
{
    var axis = alignmentId.Handle.ToString();
    if (axisKey != "" && axis != axisKey) continue;
    var alignment = (Alignment)Transaction.GetObject(alignmentId, OpenMode.ForRead);
    if (byName && !alignment.Name.Equals(alignmentName, StringComparison.OrdinalIgnoreCase)) continue;
    foreach (ObjectId groupId in alignment.GetSampleLineGroupIds())
    {
        var key = groupId.Handle.ToString();
        if (groupKey != "" && key != groupKey) continue;
        var group = (SampleLineGroup)Transaction.GetObject(groupId, OpenMode.ForRead);
        var ids = group.GetSampleLineIds();
        var first = total;
        total = checked(total + ids.Count);
        if (groupTotal++ >= groupOffset && groups.Count < groupLimit)
        {
            int? views = null;
            string readError = null;
            try { views = group.SectionViewGroups.Count; }
            catch (System.Exception ex) when (ex is not OperationCanceledException)
            {
                groupErrors++;
                readError = ex.Message;
            }
            groups.Add(new {
                alignmentName = alignment.Name, alignmentHandle = axis, name = group.Name, handle = key,
                sampleLineCount = ids.Count, sectionViewGroupCount = views, firstLineOffset = first, readError
            });
        }

        // Count every group. Open only the lines on the selected page.
        if (sampleLines.Count >= limit || total <= lineOffset) continue;
        for (var i = Math.Max(0, lineOffset - first); i < ids.Count && sampleLines.Count < limit; i++)
        {
            var id = ids[i];
            try
            {
                var line = (SampleLine)Transaction.GetObject(id, OpenMode.ForRead);
                var station = line.Station;
                if (!double.IsFinite(station)) throw new InvalidOperationException("No finite station.");
                sampleLines.Add(new {
                    alignmentName = alignment.Name, alignmentHandle = axis, groupName = group.Name, groupHandle = key,
                    name = line.Name, handle = line.Handle.ToString(), station, stationKey = station.ToString("R", invariant),
                    style = line.StyleName, sectionCount = line.GetSectionIds().Count, sectionViewCount = line.GetSectionViewIds().Count
                });
            }
            catch (System.Exception ex) when (ex is not OperationCanceledException)
            {
                lineErrors++;
                sampleLines.Add(new { alignmentHandle = axis, groupHandle = key, index = first + i,
                    status = "readError", readError = ex.Message });
            }
        }
    }
}

var lineStart = Math.Min(lineOffset, total);
var groupStart = Math.Min(groupOffset, groupTotal);
var filtered = byName || axisKey != "" || groupKey != "";
return new {
    success = true, status = groupTotal == 0 ? (filtered ? "noMatch" : "empty")
        : lineErrors + groupErrors > 0 ? "partial" : "read",
    total, returned = sampleLines.Count, truncated = total > sampleLines.Count, limit, lineErrors,
    lineOffset = lineStart, nextLineOffset = limit > 0 && lineStart + sampleLines.Count < total ? lineStart + sampleLines.Count : (int?)null,
    groupTotal, groupsReturned = groups.Count, groupsTruncated = groupTotal > groups.Count, groupLimit, groupErrors,
    groupOffset = groupStart, nextGroupOffset = groupLimit > 0 && groupStart + groups.Count < groupTotal ? groupStart + groups.Count : (int?)null,
    alignmentNameFilter = byName ? alignmentName : null,
    groups, sampleLines
};
```

## Usage Notes
- Group and line pages are independent. `limit: 0` reads only group details. Pass a chosen handle as `groupHandle` for line details or to `material_list_inventory` for QTO lists.
- `total` counts line IDs across the filtered groups. Each group's `firstLineOffset` refers to this same scope. Changing the filters starts a new inventory. Use the same drawing state for later pages.
- A zero limit suppresses the corresponding page and its next offset. `truncated` and `groupsTruncated` indicate whether the returned arrays cover the entire selection. The two error counts apply to the requested details. Unreadable lines retain their positions. Missing counts are unknown.
