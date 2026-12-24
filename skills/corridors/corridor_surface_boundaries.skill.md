---
name: corridor_surface_boundaries
category: corridors
description: Read the boundaries and masks of corridor surfaces - what each one is made from, inside or outside, and its outline in parts with points, area and extents - and name the surfaces that have no boundary
requires_write: false
aliases: ["nyomtervfelület határvonalai", "nyomtervfelület határ és kitakarás", "nyomterv kiterjedés mint határ", "corridor surface boundaries and masks", "corridor extents as outer boundary", "corridor surface outline"]
workflow_tags: ["audit", "source_state"]
tested_civil_version: "2025"
validation_summary: "Live 2025.2.6: corridor extents, a polygon with a mask and one with an inside boundary, against the areas of the built surfaces, also from the saved file; all boundaries of a designed model read without an error."
parameters:
  - name: corridorHandle
    type: string
    required: false
    description: Hex handle of one corridor (default "" for every corridor)
  - name: surfaceName
    type: string
    required: false
    description: Only corridor surfaces with this exact name, compared without case (default "")
  - name: view
    type: string
    required: false
    description: summary for one row per boundary, parts for one row per closed part of an outline as well (default "summary")
  - name: smallPartArea
    type: double
    required: false
    description: Parts below this area in square drawing units are counted as small, for example slivers of the corridor extents (default 1.0)
  - name: outlines
    type: bool
    required: false
    description: Read the outline of each boundary; false lists only what there is, which is quick on a large corridor (default true)
  - name: savePoints
    type: bool
    required: false
    description: Also save the points of every part to a result file (default false)
  - name: offset
    type: int
    required: false
    description: First part to return, largest first (default 0)
  - name: limit
    type: int
    required: false
    description: Maximum parts to return, 1 to 500 (default 50)
---

## Code Template

```csharp
var corridorHandle = "";
var surfaceName = "";
var view = "summary";
var smallPartArea = 1.0;
var outlines = true;
var savePoints = false;
var offset = 0;
var limit = 50;

view = (view ?? "").Trim().ToLowerInvariant();
surfaceName = (surfaceName ?? "").Trim();
corridorHandle = (corridorHandle ?? "").Trim();
if (view != "summary" && view != "parts") return new { success = false, error = "view must be summary or parts." };
if (!outlines && (savePoints || view == "parts")) return new { success = false, error = "Parts and points need outlines: true." };
if (offset < 0 || limit < 1 || limit > 500) return new { success = false, error = "Use a nonnegative offset and a limit of 1 to 500." };
if (!double.IsFinite(smallPartArea) || smallPartArea < 0) return new { success = false, error = "smallPartArea must be zero or more." };

// Host access starts here.
var corridorIds = new List<ObjectId>();
if (corridorHandle.Length > 0)
{
    if (!long.TryParse(corridorHandle, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var number)
        || number <= 0 || !Database.TryGetObjectId(new Handle(number), out var one) || one.IsErased || !(Transaction.GetObject(one, OpenMode.ForRead) is Corridor))
        return new { success = false, error = "corridorHandle does not resolve to a corridor in this drawing." };
    corridorIds.Add(one);
}
else foreach (ObjectId id in CivilDoc.CorridorCollection) corridorIds.Add(id);

double Area(List<Point3d> points)
{
    double sum = 0;
    // Relative to the first point: the products of map coordinates would eat the last digits.
    for (var i = 1; i + 1 < points.Count; i++)
        sum += (points[i].X - points[0].X) * (points[i + 1].Y - points[0].Y) - (points[i + 1].X - points[0].X) * (points[i].Y - points[0].Y);
    return Math.Abs(sum / 2);
}
double[] Box(IEnumerable<Point3d> points)
{
    var box = new[] { double.PositiveInfinity, double.PositiveInfinity, double.NegativeInfinity, double.NegativeInfinity };
    foreach (var p in points) box = new[] { Math.Min(box[0], p.X), Math.Min(box[1], p.Y), Math.Max(box[2], p.X), Math.Max(box[3], p.Y) };
    return double.IsInfinity(box[0]) ? null : box;
}

var parts = new List<(string corridor, string surface, string kind, string name, int part, int points, double area, double[] box)>();
var saved = new List<object>();
var corridors = new List<object>();
var withoutBoundary = new List<object>();
var unreadable = new List<object>();
int surfaceCount = 0, boundaryCount = 0, maskCount = 0;

object Describe(string corridor, string surface, string kind, CorridorSurfaceBaseMask item)
{
    string name = null, type = null, source = null;
    try
    {
        name = item.Name;
        var boundary = item as CorridorSurfaceBoundary;
        type = boundary?.BoundaryType.ToString();
        var fromExtents = boundary != null && boundary.IsCorridorExtents;
        source = fromExtents ? "corridorExtents" : item.IsDefinedFromPolygon ? "polygon" : "featureLines";
        if (!outlines) return new { name, type, source, description = item.Description };
        // Only the corridor extents can have several parts; every other outline is one.
        var read = fromExtents ? boundary.GetExtentsBoundaries() : new[] { item.PolygonPoints() };
        var own = new List<(int part, List<Point3d> points, double area)>();
        for (var i = 0; i < (read?.Length ?? 0); i++)
        {
            var points = (read[i] ?? new Point3d[0]).Cast<Point3d>().ToList();
            if (points.Count > 0) own.Add((i, points, Area(points)));
        }
        foreach (var (part, points, area) in own)
        {
            parts.Add((corridor, surface, kind, name, part, points.Count, area, Box(points)));
            // A list of more than 1000 items is cut in the file, so a long outline goes on in the next row.
            for (var from = 0; savePoints && from < points.Count; from += 1000)
                saved.Add(new { corridor, surface, kind, name, type, part, area, from, points = points.Skip(from).Take(1000).Select(p => new[] { p.X, p.Y, p.Z }).ToList() });
        }
        return new
        {
            name, type, source, description = item.Description, parts = own.Count, points = own.Sum(p => p.points.Count),
            largestPart = own.Count > 0 ? own.Max(p => p.area) : (double?)null, smallestPart = own.Count > 0 ? own.Min(p => p.area) : (double?)null,
            smallParts = own.Count(p => p.area < smallPartArea), box = Box(own.SelectMany(p => p.points)), empty = own.Count == 0
        };
    }
    catch (System.Exception ex) when (ex is not OperationCanceledException)
    {
        unreadable.Add(new { corridor, surface, kind, name, source, error = ex.Message });
        return new { name, type, source, error = ex.Message };
    }
}

foreach (var id in corridorIds)
{
    var corridor = (Corridor)Transaction.GetObject(id, OpenMode.ForRead);
    var (corridorName, handle) = (corridor.Name, corridor.Handle.ToString());
    var surfaces = new List<object>();
    foreach (CorridorSurface surface in corridor.CorridorSurfaces)
    {
        var name = surface.Name;
        if (surfaceName.Length > 0 && !string.Equals(name, surfaceName, StringComparison.OrdinalIgnoreCase)) continue;
        surfaceCount++;
        List<object> boundaries = null, masks = null;
        try
        {
            boundaries = new List<object>();
            foreach (CorridorSurfaceBoundary item in surface.Boundaries) boundaries.Add(Describe(corridorName, name, "boundary", item));
            masks = new List<object>();
            foreach (CorridorSurfaceMask item in surface.Masks) masks.Add(Describe(corridorName, name, "mask", item));
        }
        catch (System.Exception ex) when (ex is not OperationCanceledException)
        {
            unreadable.Add(new { corridor = corridorName, surface = name, kind = masks == null ? "boundaries" : "masks", name = (string)null, source = (string)null, error = ex.Message });
        }
        boundaryCount += boundaries.Count;
        maskCount += masks?.Count ?? 0;
        if (boundaries.Count == 0 && masks != null) withoutBoundary.Add(new { corridor = corridorName, surface = name });
        surfaces.Add(new { surface = name, surfaceHandle = surface.SurfaceId.IsNull ? null : surface.SurfaceId.Handle.ToString(), built = surface.IsBuild, boundaries, masks });
    }
    if (surfaces.Count > 0 || corridorHandle.Length > 0)
        corridors.Add(new { corridor = corridorName, handle, outOfDate = corridor.IsOutOfDate, dataReference = corridor.IsReferenceObject, surfaces });
}
if (surfaceName.Length > 0 && surfaceCount == 0) return new { success = false, error = "No corridor surface has this name.", surfaceName };

object file = null;
string note = null;
if (savePoints)
{
    if (ResultFilesEnabled) file = SaveTable("corridor-surface-outlines", saved, compact: true);
    else note = "Result files are switched off, so the points were not saved.";
}
var page = view == "parts" ? parts.OrderByDescending(p => p.area).Skip(offset).Take(limit).ToList() : null;
return new
{
    success = true, corridorsRead = corridorIds.Count, surfaces = surfaceCount, boundaries = boundaryCount, masks = maskCount,
    withoutBoundaryCount = withoutBoundary.Count, withoutBoundary = withoutBoundary.Take(limit).ToList(),
    unreadableCount = unreadable.Count, unreadable = unreadable.Take(limit).ToList(), corridors,
    partCount = outlines ? parts.Count : (int?)null, smallPartCount = outlines ? parts.Count(p => p.area < smallPartArea) : (int?)null,
    parts = page?.Select(p => new { p.corridor, p.surface, p.kind, p.name, p.part, p.points, p.area, p.box }).ToList(),
    nextOffset = page != null && offset + page.Count < parts.Count ? offset + page.Count : (int?)null,
    points = file, note
};
```

## Usage Notes

- A surface in `withoutBoundary` has no boundary at all: Civil 3D then joins the outermost points across bends, gaps between regions and junctions, which makes areas and volumes too large there. Boundaries are added in the corridor's properties, usually the corridor extents as outer boundary.
- `source` says what an outline comes from: `corridorExtents` follows the corridor by itself, `polygon` was drawn or picked once and does not follow a change of the road, `featureLines` runs along coded lines of the corridor.
- A mask only hides a part of the surface: Civil 3D still counts it in the area and gives heights in it. What has to be left out needs a boundary of the type `InsideBoundary`.
- The corridor extents have one part per separate piece of the corridor. Many parts, or `smallParts` below `smallPartArea`, point to gaps between regions or to slivers. A part can also be a hole in another one, so the areas are not added up; read the area of the finished surface from the surface itself.
- The outlines are those of the last build. With `outOfDate: true` rebuild first (`rebuild_corridors`) and read again.
- Civil 3D works the corridor extents out at each read, on a large corridor for half a minute (34 s for one of 248 parts). `outlines: false` lists the surfaces, boundaries and sources at once.
- `savePoints: true` writes one row per part with its points as `[x, y, z]`; a part of more than 1000 points goes on in further rows, `from` being the number of the row's first point. Read them with `civil3d_skills` action `result`, or compare the file with an earlier one to see what a change of the corridor moved.
- This recipe changes nothing. After adding a boundary the corridor needs a rebuild before its surface shows it.
