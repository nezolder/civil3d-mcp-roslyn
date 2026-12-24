---
name: hatch_inventory
category: drawing
description: List the hatches of model space by layer with their areas, name the ones Civil 3D gives no area for and the ones drawn twice, and optionally save their outlines, also from a saved DWG with drawingFile
requires_write: false
aliases: ["sraffok területe fóliánként", "kitöltések listája és területe", "burkolatsraffok mennyisége", "hatch areas by layer", "hatch boundary loops and vertices", "duplicate hatches"]
workflow_tags: ["audit", "quantity_read"]
tested_civil_version: "2025"
validation_summary: "Live 2025.2.6: known areas with islands, arcs, a circle, an ellipse, a mirrored plane and copies, their outlines, a window, the saved file. On four designed drawings counts and areas equal an independent script. A self-crossing outline has no area in Civil 3D."
parameters:
  - name: layerFilter
    type: string
    required: false
    description: Layers to read, several separated by |, with * and ? as wildcards (default "" for every layer)
  - name: patternFilter
    type: string
    required: false
    description: Pattern names to read, written like layerFilter, for example SOLID (default "")
  - name: xMin
    type: double
    required: false
    description: West side of a window; a hatch counts when its extents touch the window. Give all four sides or none (default double.NaN)
  - name: yMin
    type: double
    required: false
    description: South side of the window (default double.NaN)
  - name: xMax
    type: double
    required: false
    description: East side of the window (default double.NaN)
  - name: yMax
    type: double
    required: false
    description: North side of the window (default double.NaN)
  - name: view
    type: string
    required: false
    description: summary for the layers only, hatches for one row per hatch as well (default "summary")
  - name: saveLoops
    type: bool
    required: false
    description: Also save every outline of the chosen hatches, with vertices and bulges, to a result file (default false)
  - name: offset
    type: int
    required: false
    description: First hatch to return in drawing order (default 0)
  - name: limit
    type: int
    required: false
    description: Maximum rows per list, 1 to 500 (default 50)
  - name: scanLimit
    type: int
    required: false
    description: Maximum model-space objects to look at, 1 to 1000000 (default 300000)
---

## Code Template

```csharp
var layerFilter = "";
var patternFilter = "";
var xMin = double.NaN;
var yMin = double.NaN;
var xMax = double.NaN;
var yMax = double.NaN;
var view = "summary";
var saveLoops = false;
var offset = 0;
var limit = 50;
var scanLimit = 300000;

view = (view ?? "").Trim().ToLowerInvariant();
if (view != "summary" && view != "hatches") return new { success = false, error = "view must be summary or hatches." };
if (offset < 0 || limit < 1 || limit > 500 || scanLimit < 1 || scanLimit > 1000000)
    return new { success = false, error = "Use a nonnegative offset, a limit of 1 to 500 and a scanLimit of 1 to 1000000." };
var sides = new[] { xMin, yMin, xMax, yMax };
var windowed = sides.Any(side => !double.IsNaN(side));
if (windowed && (sides.Any(side => !double.IsFinite(side)) || xMax <= xMin || yMax <= yMin))
    return new { success = false, error = "Give all four sides of the window, with xMin below xMax and yMin below yMax." };

Func<string, bool> Patterns(string text)
{
    var list = (text ?? "").Split('|').Select(p => p.Trim()).Where(p => p.Length > 0)
        .Select(p => new System.Text.RegularExpressions.Regex("^" + System.Text.RegularExpressions.Regex.Escape(p).Replace("\\*", ".*").Replace("\\?", ".") + "$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant)).ToArray();
    return name => list.Length == 0 || list.Any(p => p.IsMatch(name ?? ""));
}
var layerFits = Patterns(layerFilter);
var patternFits = Patterns(patternFilter);

// Bulge as in a polyline: the tangent of a quarter of the arc's angle, positive to the left. The area between chord and arc has its sign.
double SegmentArea(double chord, double bulge)
{
    if (bulge == 0) return 0;
    var angle = 4 * Math.Atan(Math.Abs(bulge));
    var radius = chord * (1 + bulge * bulge) / (4 * Math.Abs(bulge));
    return Math.Sign(bulge) * radius * radius / 2 * (angle - Math.Sin(angle));
}
double LoopArea(List<(double x, double y, double bulge)> points)
{
    double sum = 0;
    for (var i = 0; i < points.Count; i++)
    {
        var (a, b) = (points[i], points[(i + 1) % points.Count]);
        // Relative to the first corner: the products of map coordinates would eat the last digits.
        sum += ((a.x - points[0].x) * (b.y - points[0].y) - (b.x - points[0].x) * (a.y - points[0].y)) / 2;
        sum += SegmentArea(Math.Sqrt((b.x - a.x) * (b.x - a.x) + (b.y - a.y) * (b.y - a.y)), a.bulge);
    }
    return Math.Abs(sum);
}
// One outline in world X and Y. "exact" is false where an ellipse or a spline was replaced by short lines; "gap" is the largest distance between two edges.
(List<(double x, double y, double bulge)> points, bool exact, double gap) Outline(HatchLoop loop, double mirror)
{
    var points = new List<(double x, double y, double bulge)>();
    var exact = true;
    double gap = 0;
    double Apart((double x, double y, double bulge) a, (double x, double y, double bulge) b) => Math.Sqrt((a.x - b.x) * (a.x - b.x) + (a.y - b.y) * (a.y - b.y));
    (double x, double y, double bulge) At(Point2d at, double bulge) => (mirror * at.X, at.Y, mirror * bulge);
    if (loop.IsPolyline)
    {
        foreach (BulgeVertex vertex in loop.Polyline) points.Add(At(vertex.Vertex, vertex.Bulge));
        if (points.Count > 2 && Apart(points[0], points[^1]) <= 1e-9) points.RemoveAt(points.Count - 1);
        return (points, exact, gap);
    }
    var edges = new List<List<(double x, double y, double bulge)>>();
    foreach (Curve2d edge in loop.Curves)
    {
        var (start, end) = (edge.StartPoint, edge.EndPoint);
        var part = new List<(double x, double y, double bulge)>();
        if (edge is LineSegment2d) part.Add(At(start, 0));
        else if (edge is CircularArc2d arc)
        {
            var range = arc.GetInterval();
            var half = arc.EvaluatePoint((range.LowerBound + range.UpperBound) / 2);
            var (dx, dy) = (end.X - start.X, end.Y - start.Y);
            var chord = dx * dx + dy * dy;
            if (chord > 1e-16) part.Add(At(start, -2 * (dx * (half.Y - start.Y) - dy * (half.X - start.X)) / chord));
            else
            {
                // A whole circle has no chord: two half circles.
                var turn = arc.IsClockWise ? -1.0 : 1.0;
                part.Add(At(start, turn));
                part.Add(At(half, turn));
            }
        }
        else
        {
            exact = false;
            part.AddRange(edge.GetSamplePoints(33).Take(32).Select(at => At(at, 0)));
        }
        part.Add(At(end, 0));
        edges.Add(part);
    }
    List<(double x, double y, double bulge)> Reversed(List<(double x, double y, double bulge)> part) =>
        Enumerable.Range(0, part.Count).Select(i => (part[^(i + 1)].x, part[^(i + 1)].y, i + 1 < part.Count ? -part[^(i + 2)].bulge : 0)).ToList();
    // An edge can be stored against the direction of the outline.
    for (var i = 0; i < edges.Count; i++)
    {
        if (i == 0)
        {
            if (edges.Count > 1 && Math.Min(Apart(edges[0][0], edges[1][0]), Apart(edges[0][0], edges[1][^1])) < Math.Min(Apart(edges[0][^1], edges[1][0]), Apart(edges[0][^1], edges[1][^1])))
                edges[0] = Reversed(edges[0]);
        }
        else
        {
            if (Apart(edges[i - 1][^1], edges[i][^1]) < Apart(edges[i - 1][^1], edges[i][0])) edges[i] = Reversed(edges[i]);
            gap = Math.Max(gap, Apart(edges[i - 1][^1], edges[i][0]));
        }
        points.AddRange(edges[i].Take(edges[i].Count - 1));
    }
    if (edges.Count > 0) gap = Math.Max(gap, Apart(edges[^1][^1], edges[0][0]));
    return (points, exact, gap);
}

var layers = new Dictionary<string, (int count, int noArea, double area, SortedSet<string> patterns, bool hidden)>(StringComparer.OrdinalIgnoreCase);
var rows = new List<object>();
var withoutArea = new List<object>();
var unreadable = new List<object>();
var unlocated = new List<string>();
var loops = new List<object>();
var alike = new Dictionary<string, List<(string handle, double area)>>();
var blocks = new Dictionary<ObjectId, int>();
int scanned = 0, found = 0, matching = 0, noArea = 0, unreadableCount = 0, unlocatedCount = 0, tilted = 0, approximated = 0;
double total = 0;
var complete = true;
// Host access starts here.
var model = (BlockTableRecord)Transaction.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(Database), OpenMode.ForRead);
foreach (ObjectId id in model)
{
    if (scanned >= scanLimit) { complete = false; break; }
    scanned++;
    var item = Transaction.GetObject(id, OpenMode.ForRead);
    if (item is BlockReference insert)
    {
        blocks[insert.BlockTableRecord] = blocks.TryGetValue(insert.BlockTableRecord, out var times) ? times + 1 : 1;
        continue;
    }
    if (!(item is Hatch hatch)) continue;
    found++;
    var handle = hatch.Handle.ToString();
    try
    {
        var (layer, pattern) = (hatch.Layer, hatch.PatternName ?? "");
        if (!layerFits(layer) || !patternFits(pattern)) continue;
        double[] box = null;
        try
        {
            var extents = hatch.GeometricExtents;
            box = new[] { extents.MinPoint.X, extents.MinPoint.Y, extents.MaxPoint.X, extents.MaxPoint.Y };
        }
        catch (System.Exception ex) when (ex is not OperationCanceledException) { }
        if (windowed && box == null)
        {
            unlocatedCount++;
            if (unlocated.Count < limit) unlocated.Add(handle);
            continue;
        }
        if (windowed && (box[0] > xMax || box[2] < xMin || box[1] > yMax || box[3] < yMin)) continue;

        double? area = null;
        string reason = null;
        try { area = hatch.Area; }
        catch (System.Exception ex) when (ex is not OperationCanceledException) { reason = ex.Message; }
        if (area.HasValue && !double.IsFinite(area.Value)) (area, reason) = (null, "not a number");
        // Loop coordinates belong to the plane of the hatch. Seen from below, X runs the other way.
        var normal = hatch.Normal;
        var flat = Math.Abs(normal.X) < 1e-9 && Math.Abs(normal.Y) < 1e-9;
        var loopCount = hatch.NumberOfLoops;
        List<(string type, List<(double x, double y, double bulge)> points, bool exact, double gap)> outlines = null;
        if (!flat) tilted++;
        else if (saveLoops || !area.HasValue)
        {
            outlines = new List<(string type, List<(double x, double y, double bulge)> points, bool exact, double gap)>();
            for (var i = 0; i < loopCount; i++)
            {
                var loop = hatch.GetLoopAt(i);
                var (points, exact, gap) = Outline(loop, normal.Z < 0 ? -1 : 1);
                outlines.Add((loop.LoopType.ToString(), points, exact, gap));
            }
            if (outlines.Any(o => !o.exact)) approximated++;
        }

        // Counted only here, so that a hatch that could not be read is in no sum.
        var row = matching++;
        if (!layers.TryGetValue(layer, out var sum))
        {
            var state = (LayerTableRecord)Transaction.GetObject(hatch.LayerId, OpenMode.ForRead);
            sum = (0, 0, 0, new SortedSet<string>(StringComparer.OrdinalIgnoreCase), state.IsOff || state.IsFrozen);
        }
        sum.patterns.Add(pattern);
        layers[layer] = (sum.count + 1, sum.noArea + (area.HasValue ? 0 : 1), sum.area + (area ?? 0), sum.patterns, sum.hidden);
        if (area.HasValue) total += area.Value;
        else
        {
            noArea++;
            if (withoutArea.Count < limit)
                withoutArea.Add(new { handle, layer, pattern, reason, loopAreas = outlines?.Take(20).Select(o => Math.Round(LoopArea(o.points), 4)).ToList(), loops = loopCount });
        }
        if (box != null)
        {
            var key = layer.ToUpperInvariant() + "\n" + pattern.ToUpperInvariant() + "\n" + loopCount + "\n"
                + string.Join(" ", box.Append(area ?? -1).Select(v => Math.Round(v, 3).ToString("F3", System.Globalization.CultureInfo.InvariantCulture)));
            if (!alike.TryGetValue(key, out var same)) alike[key] = same = new List<(string handle, double area)>();
            same.Add((handle, area ?? 0));
        }
        if (saveLoops && outlines != null)
            for (var i = 0; i < outlines.Count; i++)
            {
                var (type, points, exact, gap) = outlines[i];
                // A list of more than 1000 items is cut in the file, so a long outline goes on in the next row.
                for (var from = 0; from == 0 || from < points.Count; from += 1000)
                    loops.Add(new
                    {
                        handle, layer, pattern, loop = i, type, exact, gap, area = LoopArea(points), elevation = hatch.Elevation * (normal.Z < 0 ? -1 : 1),
                        from, points = points.Skip(from).Take(1000).Select(p => new[] { p.x, p.y, p.bulge }).ToList()
                    });
            }
        if (view == "hatches" && row >= offset && rows.Count < limit)
            rows.Add(new { row, handle, layer, pattern, area, loops = loopCount, associative = hatch.Associative, box });
    }
    catch (System.Exception ex) when (ex is not OperationCanceledException)
    {
        unreadableCount++;
        if (unreadable.Count < limit) unreadable.Add(new { handle, error = ex.Message });
    }
}

// What this list leaves out: hatches inside blocks and in external references.
var inBlocks = new List<(string block, int inserts, int hatches)>();
var xrefs = 0;
foreach (var block in blocks)
{
    var record = (BlockTableRecord)Transaction.GetObject(block.Key, OpenMode.ForRead);
    if (record.IsFromExternalReference || record.IsFromOverlayReference) { xrefs++; continue; }
    var inside = 0;
    foreach (ObjectId id in record) if (Transaction.GetObject(id, OpenMode.ForRead) is Hatch) inside++;
    if (inside > 0) inBlocks.Add((record.Name, block.Value, inside));
}
var copies = alike.Values.Where(same => same.Count > 1).OrderByDescending(same => same[0].area).ToList();
object saved = null;
string note = null;
if (saveLoops)
{
    if (ResultFilesEnabled) saved = SaveTable("hatch-loops", loops, compact: true);
    else note = "Result files are switched off, so the outlines were not saved.";
}
return new
{
    success = true, complete, scanned, hatchesInModelSpace = found, matching, area = total, withoutAreaCount = noArea, withoutArea,
    copyCount = copies.Sum(same => same.Count - 1), copyArea = copies.Sum(same => same.Skip(1).Sum(one => one.area)),
    copies = copies.Take(limit).Select(same => new { handles = same.Take(10).Select(one => one.handle).ToList(), count = same.Count, area = same[0].area }).ToList(),
    unreadableCount, unreadable, unlocatedCount, unlocated, tiltedWithoutOutline = tilted, outlinesApproximated = approximated,
    layerCount = layers.Count,
    layers = layers.OrderBy(l => l.Key, StringComparer.OrdinalIgnoreCase).Take(500)
        .Select(l => new { layer = l.Key, hatches = l.Value.count, area = l.Value.area, withoutArea = l.Value.noArea, hidden = l.Value.hidden, patterns = l.Value.patterns.Take(10).ToList() }).ToList(),
    notRead = new { xrefs, blocksWithHatches = inBlocks.Count, blocks = inBlocks.OrderByDescending(b => b.inserts * b.hatches).Take(20).Select(b => new { b.block, b.inserts, b.hatches }).ToList() },
    hatches = view == "hatches" ? rows : null,
    nextOffset = view == "hatches" && offset + rows.Count < matching ? offset + rows.Count : (int?)null,
    loops = saved, note
};
```

## Usage Notes

- Areas are Civil 3D's own `Area` values in square drawing units, islands taken out as the hatch style says. `area` adds up only hatches that have one. `withoutArea` names the others: Civil 3D refuses an area for example for an outline that crosses itself. Their `loopAreas` are calculated here from each outline alone, without deciding what is an island; take a quantity from them only after looking at the hatch.
- `copies` are hatches of the same layer, pattern, extents, area and number of outlines, to 0.001. They count twice in `area`; `copyArea` is the surplus. Look at one before deleting anything: equal numbers are a strong sign, not proof.
- Only hatches directly in model space are read. `notRead` says how many external references there are and which blocks hold hatches of their own; run the recipe with `drawingFile` on an external reference's file.
- `hidden` layers are off or frozen. Their hatches are in the sums although a plot does not show them.
- `saveLoops: true` writes one row per outline: `points` are `[x, y, bulge]` in world coordinates, closed, the bulge belonging to the edge that starts at the point. An outline of more than 1000 points goes on in further rows, `from` being the number of the row's first point. `exact: false` marks an outline where an ellipse or a spline was replaced by 32 short lines per edge; `gap` is the largest distance between the end of an edge and the start of the next, above zero when Civil 3D holds an outline that does not close. A hatch in a tilted plane has no outline here (`tiltedWithoutOutline`). Read the rows with `civil3d_skills` action `result`.
- With a window a hatch counts whole as soon as its extents touch it, so `area` is not the area inside the window. `unlocated` hatches have no extents and are in no sum then.
