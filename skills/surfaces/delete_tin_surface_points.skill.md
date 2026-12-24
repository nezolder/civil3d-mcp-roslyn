---
name: delete_tin_surface_points
category: surfaces
description: Delete chosen TIN surface points in one definition operation, by XY position or inside a boundary with an optional elevation filter; can list the matches first
requires_write: true
aliases: ["TIN felület hibás pontjainak törlése", "delete TIN surface points or vertices", "terepfelület pontok törlése egy definíciós művelettel", "felületi pont eltávolítása kiugró magasság szerint"]
workflow_tags: ["modeling", "source_state"]
tested_civil_version: "2025"
validation_summary: "Live 2025 on a copy (2026-11-24) covered listOnly, boundary with elevation filters (2 of 25), one XY point, refusals (data reference, no match, maxPoints); saved and read back. API compilation and selection by name and handle tested offline only."
verify_after: "Compare point counts in `list_surfaces`. Check deleted vertices and retained neighbours directly on the TIN after rebuilding."
parameters:
  - name: surfaceName
    type: string
    required: true
    description: Exact name of the TIN surface to edit
  - name: surfaceHandle
    type: string
    required: false
    description: Optional hex handle from list_surfaces or listOnly. When set, the exact surface name and this handle must both agree (default "")
  - name: points
    type: array
    required: false
    description: Up to 1000 (x, y) rows; each must match exactly one surface point within tolerance (default none)
  - name: tolerance
    type: double
    required: false
    description: Search half-width around each (x, y) row in drawing units, 0.0001 to 1 (default 0.01)
  - name: boundary
    type: array
    required: false
    description: Closed boundary as at least 3 (x, y) rows; every surface point inside it is a candidate (default none). Not combined with points
  - name: deleteBelowElevation
    type: double
    required: false
    description: With boundary, keep only candidates lower than this elevation; NaN means no lower filter (default NaN)
  - name: deleteAboveElevation
    type: double
    required: false
    description: With boundary, keep only candidates higher than this elevation; NaN means no upper filter. With both filters a point outside either limit is deleted (default NaN)
  - name: maxPoints
    type: int
    required: false
    description: Refuse when more points match, 1 to 10000 (default 200)
  - name: listOnly
    type: bool
    required: false
    description: true lists the matching points and changes nothing (default false)
---

## Code Template

```csharp
var surfaceName = "";
var surfaceHandle = "";
var points = new (double x, double y)[] { };
var tolerance = 0.01;
var boundary = new (double x, double y)[] { };
var deleteBelowElevation = double.NaN;
var deleteAboveElevation = double.NaN;
var maxPoints = 200;
var listOnly = false;

bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);

if (string.IsNullOrWhiteSpace(surfaceName))
    return RejectWrite("surfaceName is required.");
points ??= new (double x, double y)[] { };
boundary ??= new (double x, double y)[] { };
if ((points.Length > 0) == (boundary.Length > 0))
    return RejectWrite("Give either points or boundary, not both and not neither.");
if (points.Length > 1000)
    return RejectWrite("points must hold at most 1000 rows.");
if (!Finite(tolerance) || tolerance < 0.0001 || tolerance > 1.0)
    return RejectWrite("tolerance must be between 0.0001 and 1 drawing unit.");
if (maxPoints < 1 || maxPoints > 10000)
    return RejectWrite("maxPoints must be between 1 and 10000.");
if (boundary.Length > 0 && boundary.Length < 3)
    return RejectWrite("boundary needs at least 3 rows.");
if (boundary.Length == 0 && (!double.IsNaN(deleteBelowElevation) || !double.IsNaN(deleteAboveElevation)))
    return RejectWrite("The elevation filters work with boundary only.");
if (double.IsInfinity(deleteBelowElevation) || double.IsInfinity(deleteAboveElevation))
    return RejectWrite("Elevation filters must be finite numbers or NaN.");
for (var i = 0; i < points.Length; i++)
    if (!Finite(points[i].x) || !Finite(points[i].y))
        return RejectWrite($"points[{i}] must have finite x and y.");
for (var i = 0; i < boundary.Length; i++)
    if (!Finite(boundary[i].x) || !Finite(boundary[i].y))
        return RejectWrite($"boundary[{i}] must have finite x and y.");

long expectedHandle = 0;
if (surfaceHandle == null || (surfaceHandle.Length != 0 &&
    (!long.TryParse(surfaceHandle, System.Globalization.NumberStyles.AllowHexSpecifier,
        System.Globalization.CultureInfo.InvariantCulture, out expectedHandle) || expectedHandle == 0)))
    return RejectWrite("Supply a hexadecimal surfaceHandle or omit it.");
var surfaceMatches = new List<Autodesk.Civil.DatabaseServices.Surface>();
foreach (ObjectId id in CivilDoc.GetSurfaceIds())
{
    var candidate = Transaction.GetObject(id, OpenMode.ForRead) as Autodesk.Civil.DatabaseServices.Surface;
    if (candidate != null && string.Equals(candidate.Name, surfaceName, StringComparison.OrdinalIgnoreCase))
        surfaceMatches.Add(candidate);
}
if (surfaceMatches.Count > 1 && surfaceMatches.Any(item => item.Name == surfaceName))
    surfaceMatches.RemoveAll(item => item.Name != surfaceName);
if (surfaceHandle.Length != 0)
{
    surfaceMatches.RemoveAll(item => item.Name != surfaceName || item.Handle.Value != expectedHandle);
    if (surfaceMatches.Count == 0)
        return RejectWrite("The exact surface name and handle do not agree. Read list_surfaces again.");
}
if (surfaceMatches.Count == 0)
    return RejectWrite($"No surface named '{surfaceName}'.");
if (surfaceMatches.Count > 1)
    return RejectWrite("Ambiguous surface name. Specify the exact name and surfaceHandle from list_surfaces.",
        new { matches = surfaceMatches.Count, candidates = surfaceMatches.Take(10).Select(item => new { name = item.Name, handle = item.Handle.ToString() }).ToArray() });
if (!(surfaceMatches[0] is TinSurface surface) || surfaceMatches[0] is TinVolumeSurface)
    return RejectWrite($"'{surfaceMatches[0].Name}' is not an editable TIN surface ({surfaceMatches[0].GetType().Name}).");
if (surface.IsReferenceObject)
    return RejectWrite("The surface is a data reference; edit it in its source drawing.");

Point3dCollection Square(double x, double y, double half)
{
    var square = new Point3dCollection();
    square.Add(new Point3d(x - half, y - half, 0));
    square.Add(new Point3d(x + half, y - half, 0));
    square.Add(new Point3d(x + half, y + half, 0));
    square.Add(new Point3d(x - half, y + half, 0));
    square.Add(new Point3d(x - half, y - half, 0));
    return square;
}

// Collect every vertex first, from one surface state, then delete them in one call.
var selected = new List<TinSurfaceVertex>();
var seen = new HashSet<string>();
string Key(Point3d p) => p.X.ToString("R", System.Globalization.CultureInfo.InvariantCulture)
    + "|" + p.Y.ToString("R", System.Globalization.CultureInfo.InvariantCulture);

if (points.Length > 0)
{
    for (var i = 0; i < points.Length; i++)
    {
        var found = surface.GetVerticesInsideBorder(Square(points[i].x, points[i].y, tolerance))
            .Where(v => Math.Abs(v.Location.X - points[i].x) <= tolerance
                     && Math.Abs(v.Location.Y - points[i].y) <= tolerance)
            .ToList();
        if (found.Count != 1)
            return RejectWrite($"points[{i}] matches {found.Count} surface points within {tolerance}; it must match exactly one. Nothing was changed.", new { row = i, matches = found.Select(v => new { x = v.Location.X, y = v.Location.Y, z = v.Location.Z }).Take(5).ToList() });
        if (seen.Add(Key(found[0].Location))) selected.Add(found[0]);
    }
}
else
{
    var border = new Point3dCollection();
    foreach (var row in boundary) border.Add(new Point3d(row.x, row.y, 0));
    if (boundary[0].x != boundary[boundary.Length - 1].x || boundary[0].y != boundary[boundary.Length - 1].y)
        border.Add(new Point3d(boundary[0].x, boundary[0].y, 0));
    var useBelow = !double.IsNaN(deleteBelowElevation);
    var useAbove = !double.IsNaN(deleteAboveElevation);
    foreach (var vertex in surface.GetVerticesInsideBorder(border))
    {
        var z = vertex.Location.Z;
        var keep = (!useBelow && !useAbove) || (useBelow && z < deleteBelowElevation) || (useAbove && z > deleteAboveElevation);
        if (keep && seen.Add(Key(vertex.Location))) selected.Add(vertex);
    }
}

var listed = selected.Select(v => new { x = v.Location.X, y = v.Location.Y, z = v.Location.Z }).Take(200).ToList();
if (selected.Count > maxPoints)
    return RejectWrite($"{selected.Count} points match, more than maxPoints ({maxPoints}). Nothing was changed.", new { matched = selected.Count, points = listed });
if (selected.Count == 0)
    return new { success = true, surface = surface.Name, handle = surface.Handle.ToString(), deleted = 0, matched = 0, note = "No surface point matched. Nothing was changed." };

var pointsBefore = surface.GetGeneralProperties().NumberOfPoints;
if (listOnly)
    return new { success = true, listOnly = true, surface = surface.Name, handle = surface.Handle.ToString(), matched = selected.Count, pointsBefore, points = listed };

var operationsBefore = surface.Operations.Count;
surface.UpgradeOpen();
surface.DeleteVertices(selected);

// Postcondition: one new definition operation, and fewer points. Throwing rolls everything back.
var operationsAfter = surface.Operations.Count;
var lastOperation = operationsAfter > 0 ? surface.Operations[operationsAfter - 1] : null;
if (operationsAfter != operationsBefore + 1)
    throw new InvalidOperationException($"Expected one new surface operation, found {operationsAfter - operationsBefore}. Rolled back.");
int? pointsAfter = null;
try { pointsAfter = surface.GetGeneralProperties().NumberOfPoints; }
catch (InvalidOperationException) { } // Civil 3D has no count for a surface without points or triangles left.
if (pointsAfter >= pointsBefore)
    throw new InvalidOperationException($"The point count did not drop ({pointsBefore} -> {pointsAfter}). Rolled back.");

return new {
    success = true,
    surface = surface.Name,
    handle = surface.Handle.ToString(),
    deleted = selected.Count,
    pointsBefore,
    pointsAfter,
    operation = lastOperation?.GetType().Name,
    operationIndex = operationsAfter - 1,
    points = listed
};
```

## Usage Notes
- Pass the exact `surfaceName` and `surfaceHandle` returned as `surface` and `handle` by `listOnly` for the write on the same drawing. If no handle is supplied, exact spelling takes priority, followed by a unique case-insensitive match. Ambiguity stops before vertex selection.
- Run with `listOnly: true` first and check the listed points; then run again without it. The write is one entry in the surface definition (`SurfaceOperationDeleteMultipleTinVertices`, also for a single point). To take it back, remove that entry or switch it off in the definition; do not use Undo, which can end Civil 3D 2025 after a change of a surface.
- `points` mode refuses the whole call when any row matches no point or more than one point within `tolerance`; nothing is deleted then.
- `boundary` mode without an elevation filter deletes every point inside the boundary; `maxPoints` caps it.
- A deleted point comes back if the surface is rebuilt with the operation disabled or removed. Points that come from a later definition item (a point group or a file added after this operation) are not affected.
- Vertex objects read before this call are stale afterwards; look them up again.
- A data reference surface is refused: edit the source drawing.
