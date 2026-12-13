---
name: create_cogo_points
category: points
description: Create COGO points from coordinates with optional descriptions
requires_write: true
aliases: ["COGO pontok létrehozása koordinátákból", "create COGO points from coordinates and descriptions", "mérési pontok felvétele koordinátákkal"]
workflow_tags: ["modeling"]
tested_civil_version: "2025"
validation_summary: "Offline: 2025 API compilation. Recipe-specific live coverage is not recorded here; verify the required case before use."
verify_after: "Query created point handles for coordinates and raw descriptions. Compare the total with the input row count, including points beyond the sample."
parameters:
  - name: points
    type: array
    required: true
    description: 1 to 1000 (easting, northing, elevation, description) rows in drawing units; a blank description leaves the raw description unset
  - name: applyDescriptionKeys
    type: bool
    required: false
    description: Explicitly run the current drawing's ApplyDescriptionKeys on each nonblank description (default false). Check the resulting points and styles in a preview.
---

## Code Template

```csharp
var points = new (double easting, double northing, double elevation, string description)[] { };
var applyDescriptionKeys = false;

if (points == null || points.Length < 1 || points.Length > 1000)
    return RejectWrite("points must hold 1 to 1000 rows.");
for (var index = 0; index < points.Length; index++)
{
    var row = points[index];
    if (double.IsNaN(row.easting) || double.IsInfinity(row.easting)
        || double.IsNaN(row.northing) || double.IsInfinity(row.northing)
        || double.IsNaN(row.elevation) || double.IsInfinity(row.elevation))
        return RejectWrite($"points[{index}] must have finite easting, northing and elevation.");
    if (row.description != null && row.description.Length > 255)
        return RejectWrite($"points[{index}].description must be at most 255 characters.");
}

const int detailLimit = 200;
var created = new List<object>();
var createdCount = 0;
var descriptionKeyCalls = 0;
foreach (var row in points)
{
    var pointId = CivilDoc.CogoPoints.Add(new Point3d(row.easting, row.northing, row.elevation), false);
    var point = (CogoPoint)Transaction.GetObject(pointId, OpenMode.ForWrite);
    if (!string.IsNullOrWhiteSpace(row.description))
    {
        point.RawDescription = row.description;
        if (applyDescriptionKeys)
        {
            point.ApplyDescriptionKeys();
            descriptionKeyCalls++;
        }
    }
    createdCount++;
    if (created.Count < detailLimit)
    {
        created.Add(new {
            pointNumber = point.PointNumber,
            handle = point.Handle.ToString(),
            easting = point.Easting,
            northing = point.Northing,
            elevation = point.Elevation,
            rawDescription = point.RawDescription,
            fullDescription = point.FullDescription
        });
    }
}

return new {
    success = true,
    createdCount, descriptionKeyCalls,
    createdReturned = created.Count,
    createdTruncated = createdCount > created.Count,
    created
};
```

## Usage Notes
- Point numbers are assigned by Civil 3D; read them from the result
- By default the recipe sets `RawDescription`. Use `applyDescriptionKeys: true` for an explicit pass through Civil's project keys. This may change presentation and layer. `descriptionKeyCalls` counts requests, not successful matches.
- Check raw and full descriptions, point groups and styles in this drawing. Group names, keys, overrides and symbols can vary across templates.
- The result lists the first 200 created points; `createdCount` is the number actually created
