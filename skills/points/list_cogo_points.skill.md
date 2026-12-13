---
name: list_cogo_points
category: points
description: List COGO points in the drawing with a configurable result limit
requires_write: false
aliases: ["COGO pontok listázása a rajzban", "list existing COGO points with a result limit", "pontleltár Civil rajzból", "COGO raw description code inventory", "felmérési pontok nyers kódjainak gyakorisága"]
workflow_tags: ["source_state"]
tested_civil_version: "2025"
validation_summary: "Offline: 2025 API compilation. Recipe-specific live coverage is not recorded here; verify the required case before use."
parameters:
  - name: limit
    type: int
    required: false
    description: Max points or distinct raw codes to return (default 500). For a compact inventory use 20.
  - name: view
    type: string
    required: false
    description: points for point details (default), codes for frequencies of complete raw descriptions without point coordinates
  - name: rowOffset
    type: int
    required: false
    description: Skip this many matching points or distinct codes on the same unchanged source (default 0)
  - name: codes
    type: array
    required: false
    description: Exact nonblank raw descriptions. Keep case, spaces and punctuation. Empty means all.
---

## Code Template

```csharp
var limit = 500;
var view = "points";
var rowOffset = 0;
var codes = new string[] { };
if (view != "points" && view != "codes")
    return new { success = false, error = "Use view points or codes." };
if (limit < 1 || rowOffset < 0 || codes == null || codes.Any(string.IsNullOrWhiteSpace))
    return new { success = false, error = "Use a positive limit, a nonnegative rowOffset and nonblank codes." };

var selected = new HashSet<string>(codes, StringComparer.Ordinal);
var total = CivilDoc.CogoPoints.Count;
var tally = new Dictionary<string, (long count, string example)>(StringComparer.Ordinal);
var points = new List<object>();
long matched = 0, withoutCode = 0;
var more = false;
foreach (ObjectId id in CivilDoc.CogoPoints)
{
    if (view == "points" && selected.Count == 0 && matched < rowOffset) { matched++; continue; }
    var pt = Transaction.GetObject(id, OpenMode.ForRead) as CogoPoint;
    if (pt == null) return new { success = false, error = "COGO point unavailable.", handle = id.Handle.ToString() };
    var raw = pt.RawDescription;
    if (string.IsNullOrWhiteSpace(raw)) withoutCode++;
    if (selected.Count > 0 && !selected.Contains(raw)) continue;
    if (view == "codes")
    {
        if (string.IsNullOrWhiteSpace(raw)) continue;
        matched++;
        tally[raw] = tally.TryGetValue(raw, out var group)
            ? (group.count + 1, group.example) : (1L, pt.Handle.ToString());
        continue;
    }
    if (matched++ < rowOffset) continue;
    if (points.Count == limit) { more = true; break; }
    points.Add(new {
        pointNumber = pt.PointNumber, handle = pt.Handle.ToString(),
        easting = pt.Easting, northing = pt.Northing, elevation = pt.Elevation,
        rawDescription = raw, fullDescription = pt.FullDescription
    });
}
if (view == "codes")
{
    var rows = tally.OrderByDescending(row => row.Value.count).ThenBy(row => row.Key, StringComparer.Ordinal)
        .Skip(rowOffset).Take(limit).Select(row => new { code = row.Key, count = row.Value.count, exampleHandle = row.Value.example }).ToArray();
    more = rowOffset < tally.Count - rows.Length;
    return new {
        view, total, matched, withoutCode, unique = tally.Count, count = rows.Length, rowOffset,
        nextOffset = more ? (int?)(rowOffset + rows.Length) : null, rows
    };
}
return new {
    view, count = points.Count, total, rowOffset,
    nextOffset = more ? (int?)checked(rowOffset + points.Count) : null, points
};
```

## Usage Notes
- Start with `view: "codes", limit: 20`. It scans all COGO points and groups complete, nonblank `RawDescription` strings by exact spelling. `total` and `withoutCode` refer to the whole collection. `matched` counts the nonblank points in the selection. `unique` counts their distinct raw values.
- Reuse the returned strings unchanged in `codes` here, in `survey_row_station_candidates` or in `create_breaklines_from_survey_strings`. For parameterized survey descriptions the full raw string may differ from the key pattern or from `FullDescription`. Point-group filtering is not included in this template.
- In either view, pass `nextOffset` as `rowOffset` on the same unchanged drawing. Null ends the list. The default point view opens only the page and a possible next point when no filter is given.
