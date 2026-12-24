---
name: create_tin_surface
category: surfaces
description: Create a new TIN surface and optionally add 3D points to it
requires_write: true
aliases: ["TIN felület készítése megadott 3D pontokból", "create TIN surface from 3D points", "új terepfelület létrehozása koordinátákból", "terepmodell létrehozása felmérési pontokból"]
workflow_tags: ["modeling"]
tested_civil_version: "2025"
validation_summary: "Offline: 2025 API compilation. Recipe-specific live coverage is not recorded here; verify the required case before use."
verify_after: "Check the returned handle and point count in `list_surfaces`. Use `surface_elevation` for controls inside the triangulation."
parameters:
  - name: surfaceName
    type: string
    required: true
    description: Name for the new surface
  - name: points
    type: array
    required: false
    description: Up to 5000 (x, y, z) rows in drawing units to add as vertices (default none)
  - name: description
    type: string
    required: false
    description: Surface description; empty leaves it unset (default "")
---

## Code Template

```csharp
var surfaceName = "";
var points = new (double x, double y, double z)[] { };
var description = "";

if (string.IsNullOrWhiteSpace(surfaceName) || surfaceName != surfaceName.Trim() || surfaceName.Length > 255)
    return RejectWrite("surfaceName must be a name without leading or trailing spaces.");
if (points == null || points.Length > 5000)
    return RejectWrite("points must hold at most 5000 rows.");
if (points.Length == 1 || points.Length == 2)
    return RejectWrite("Give at least 3 points, or none for an empty surface.");
for (var index = 0; index < points.Length; index++)
{
    var point = points[index];
    if (double.IsNaN(point.x) || double.IsInfinity(point.x)
        || double.IsNaN(point.y) || double.IsInfinity(point.y)
        || double.IsNaN(point.z) || double.IsInfinity(point.z))
        return RejectWrite($"points[{index}] must have finite x, y and z.");
}
foreach (ObjectId existingId in CivilDoc.GetSurfaceIds())
{
    var existing = Transaction.GetObject(existingId, OpenMode.ForRead) as Autodesk.Civil.DatabaseServices.Surface;
    if (existing != null && existing.Name.Equals(surfaceName, StringComparison.OrdinalIgnoreCase))
        return RejectWrite("A surface with this name already exists.");
}

// Create the TIN surface
var surfaceId = TinSurface.Create(Database, surfaceName);
var surface = (TinSurface)Transaction.GetObject(surfaceId, OpenMode.ForWrite);
if (!string.IsNullOrWhiteSpace(description)) surface.Description = description;

if (points.Length > 0)
{
    var vertices = new Point3dCollection();
    foreach (var point in points) vertices.Add(new Point3d(point.x, point.y, point.z));
    surface.AddVertices(vertices);
}

var pointCount = 0;
if (points.Length > 0)
{
    // Civil 3D has no statistics for a surface without triangles, and keeps none of the points either.
    try { pointCount = surface.GetGeneralProperties().NumberOfPoints; }
    catch (InvalidOperationException error)
    {
        throw new InvalidOperationException("The points make no triangle, so no surface was created: " + error.Message);
    }
}

return new {
    success = true,
    name = surface.Name,
    handle = surface.Handle.ToString(),
    style = surface.StyleName,
    pointCount
};
```

## Usage Notes
- Surface name must be unique in the drawing
- Points should be in the drawing's coordinate system
- Give at least 3 points that are not on one line, or none for an empty surface; with fewer nothing is created
- The surface gets the drawing's default surface style; another style can be set afterwards via surface.StyleId
