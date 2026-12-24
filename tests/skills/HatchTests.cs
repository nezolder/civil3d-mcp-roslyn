using System.Text.Json.Nodes;

namespace RecipeFixtures;

public sealed record BulgeVertex(Point2d Vertex, double Bulge);
public sealed record Interval(double LowerBound, double UpperBound);
public abstract record Curve2d(Point2d StartPoint, Point2d EndPoint)
{
  public virtual Point2d[] GetSamplePoints(int count) => throw new InvalidOperationException("Only for an edge that is no line or arc");
}
public sealed record LineSegment2d(Point2d A, Point2d B) : Curve2d(A, B);
/// <summary>From one angle to another about a centre; a smaller end angle runs clockwise.</summary>
public sealed record CircularArc2d(Point2d Center, double Radius, double From, double To) : Curve2d(At(Center, Radius, From), At(Center, Radius, To))
{
  public bool IsClockWise => To < From;
  public Interval GetInterval() => new(0, Math.Abs(To - From));
  public Point2d EvaluatePoint(double parameter) => At(Center, Radius, From + (IsClockWise ? -parameter : parameter));
  private static Point2d At(Point2d c, double r, double angle) => new(c.X + r * Math.Cos(angle), c.Y + r * Math.Sin(angle));
}
public sealed record EllipticalArc2d(Point2d Center, double A, double B) : Curve2d(new(Center.X + A, Center.Y), new(Center.X + A, Center.Y))
{
  public override Point2d[] GetSamplePoints(int count) => Enumerable.Range(0, count).Select(i => 2 * Math.PI * i / (count - 1))
    .Select(t => new Point2d(Center.X + A * Math.Cos(t), Center.Y + B * Math.Sin(t))).ToArray();
}
public sealed class HatchLoop
{
  public BulgeVertex[]? Polyline { get; init; }
  public Curve2d[]? Curves { get; init; }
  public bool IsPolyline => Polyline != null;
  public string LoopType => IsPolyline ? "Polyline" : "External";
}
public sealed class Hatch : Autodesk.AutoCAD.DatabaseServices.Entity
{
  public string? PatternName { get; init; } = "SOLID";
  public double? Size { get; init; }
  public double Area => Size ?? throw new InvalidOperationException("eNotApplicable");
  public Extents3d? Box { get; init; }
  public Extents3d GeometricExtents => Box ?? throw new InvalidOperationException("eNullExtents");
  public Vector3d Normal { get; init; } = new(0, 0, 1);
  public double Elevation { get; init; }
  public bool Associative => false;
  public ObjectId LayerId { get; init; }
  public List<HatchLoop> Loops { get; init; } = new();
  public bool Broken { get; init; }
  public int NumberOfLoops => Broken ? throw new InvalidOperationException("eWasErased") : Loops.Count;
  public HatchLoop GetLoopAt(int index) => Loops[index];
}

internal static partial class Cases
{
  private static void Hatches(Recipes recipes)
  {
    var model = recipes.Create("drawing/hatch_inventory");
    var (db, input) = (model.Database, model.Inputs);
    var space = new BlockTableRecord { Name = "*Model_Space" };
    db.Add(1, space);
    var paving = db.Add(2, new LayerTableRecord { Name = "Paving" });
    var off = db.Add(3, new LayerTableRecord { Name = "Old paving", IsOff = true });
    long serial = 0x100;
    string Put(DbObject item)
    {
      space.Records.Add(db.Add(serial, item));
      return (serial++).ToString("X");
    }
    static Extents3d Box(double x0, double y0, double x1, double y1) => new(new(x0, y0, 0), new(x1, y1, 0));
    static HatchLoop Ring(params (double x, double y, double bulge)[] corners) => new() { Polyline = corners.Select(c => new BulgeVertex(new(c.x, c.y), c.bulge)).ToArray() };
    static HatchLoop Edges(params Curve2d[] edges) => new() { Curves = edges };
    Hatch Paving(double? size, Extents3d? box, params HatchLoop[] loops) => new() { Layer = "Paving", LayerId = paving, Size = size, Box = box, Loops = [.. loops] };

    Check((int?)model.Read()["matching"] == 0 && (bool?)model.Read()["complete"] == true, "a drawing without a hatch");
    const double e = 650000, n = 240000;
    var square = Ring((e, n, 0), (e + 10, n, 0), (e + 10, n + 10, 0), (e, n + 10, 0));
    var first = Put(Paving(100, Box(e, n, e + 10, n + 10), square));
    var twin = Put(Paving(100, Box(e, n, e + 10, n + 10), square));
    Put(Paving(50, Box(e, n, e + 10, n + 10), square));
    // Crosses itself: Civil 3D gives no area. The first corner is repeated at the end.
    var crossed = Put(Paving(null, Box(e + 20, n, e + 30, n + 10), Ring((e + 20, n, 0), (e + 30, n, 0), (e + 30, n + 10, 0), (e + 20, n + 10, 0), (e + 20, n, 0))));
    var hidden = Put(new Hatch { Layer = "Old paving", LayerId = off, PatternName = "ANSI31", Size = 7, Box = Box(0, 0, 5, 5), Loops = [Ring((0, 0, 0), (5, 0, 0), (0, 5, 0))] });
    var broken = Put(new Hatch { Layer = "Paving", LayerId = paving, Size = 1000, Broken = true });
    var nowhere = Put(Paving(3, null, square));
    Put(new DBPoint());
    var symbol = new BlockTableRecord { Name = "Symbol" };
    symbol.Records.Add(db.Add(0x90, new Hatch()));
    var (symbolId, plain, xref) = (db.Add(0x91, symbol), db.Add(0x92, new BlockTableRecord { Name = "Plain" }), db.Add(0x93, new BlockTableRecord { Name = "Site", IsFromExternalReference = true }));
    foreach (var block in new[] { symbolId, symbolId, plain, xref }) Put(new BlockReference { BlockTableRecord = block });

    var data = model.Read();
    static JsonNode Layer(JsonNode answer, string name) => answer["layers"]!.AsArray().Single(l => (string?)l!["layer"] == name)!;
    Check((int?)data["hatchesInModelSpace"] == 7 && (int?)data["matching"] == 6 && (double?)data["area"] == 260 && (int?)data["withoutAreaCount"] == 1
      && (int?)data["unreadableCount"] == 1 && (string?)data["unreadable"]![0]!["handle"] == broken && data["hatches"] == null,
      "a hatch that breaks off is in no sum, one without an area is counted: " + data.ToJsonString());
    Check((double?)Layer(data, "Paving")["area"] == 253 && (int?)Layer(data, "Paving")["withoutArea"] == 1 && (bool?)Layer(data, "Old paving")["hidden"] == true
      && (bool?)Layer(data, "Paving")["hidden"] == false, "sums by layer, a switched off layer is marked");
    Check((string?)data["withoutArea"]![0]!["handle"] == crossed && (string?)data["withoutArea"]![0]!["reason"] == "eNotApplicable"
      && (double?)data["withoutArea"]![0]!["loopAreas"]![0] == 100, "the reason and the outline's own area: " + data["withoutArea"]!.ToJsonString());
    Check((int?)data["copyCount"] == 1 && (double?)data["copyArea"] == 100 && data["copies"]![0]!["handles"]!.ToJsonString() == $"[\"{first}\",\"{twin}\"]",
      "the same hatch twice, not one with another area: " + data["copies"]!.ToJsonString());
    Check((int?)data["notRead"]!["xrefs"] == 1 && (int?)data["notRead"]!["blocksWithHatches"] == 1 && (int?)data["notRead"]!["blocks"]![0]!["inserts"] == 2,
      "hatches in blocks and external references are named as not read: " + data["notRead"]!.ToJsonString());

    input["layerFilter"] = "old*|none";
    data = model.Read();
    Check((int?)data["matching"] == 1 && (int?)data["layerCount"] == 1 && (int?)data["hatchesInModelSpace"] == 7, "layer names with wildcards");
    input["patternFilter"] = "solid";
    Check((int?)model.Read()["matching"] == 0, "both filters hold");
    input.Clear();
    (input["xMin"], input["yMin"], input["xMax"]) = (e + 15, n, e + 40);
    Check((bool?)model.Read()["success"] == false, "three sides are no window");
    input["yMax"] = n + 5;
    data = model.Read();
    Check((int?)data["matching"] == 1 && data["unlocated"]!.ToJsonString() == $"[\"{broken}\",\"{nowhere}\"]" && (double?)data["area"] == 0,
      "a window; a hatch without extents is not judged: " + data.ToJsonString());
    input.Clear();
    (input["view"], input["offset"], input["limit"]) = ("hatches", 4, 1);
    data = model.Read();
    Check(data["hatches"]!.AsArray().Count == 1 && (string?)data["hatches"]![0]!["handle"] == hidden && (int?)data["nextOffset"] == 5, "one page of rows");
    input["offset"] = 5;
    Check(model.Read()["nextOffset"] == null, "the last page");
    input.Clear();
    input["scanLimit"] = 2;
    Check((bool?)model.Read()["complete"] == false, "a cut scan says so");
    input.Clear();

    // Outlines: circles in both directions, an edge stored the other way round, a mirrored plane, an ellipse, an open one.
    space.Records.Clear();
    var circle = Paving(null, Box(0, 0, 1, 1), Edges(new CircularArc2d(new(e, n), 2, 0, 2 * Math.PI)), Edges(new CircularArc2d(new(e, n), 1, 2 * Math.PI, 0)));
    // A 10 by 4 rectangle with a half circle on its right side; the top edge is stored from left to right.
    var half = Paving(null, Box(0, 0, 1, 1), Edges(new LineSegment2d(new(0, 0), new(10, 0)), new CircularArc2d(new(10, 2), 2, -Math.PI / 2, Math.PI / 2),
      new LineSegment2d(new(0, 4), new(10, 4)), new LineSegment2d(new(0, 4), new(0, 0))));
    var mirrored = new Hatch { Layer = "Paving", LayerId = paving, Normal = new(0, 0, -1), Elevation = -5, Box = Box(0, 0, 1, 1), Loops = [Ring((-10, 0, 1), (-14, 0, 0), (-14, -4, 0), (-10, -4, 0))] };
    var ellipse = Paving(null, Box(0, 0, 1, 1), Edges(new EllipticalArc2d(new(0, 0), 4, 2)));
    var open = Paving(null, Box(0, 0, 1, 1), Edges(new LineSegment2d(new(0, 0), new(4, 0)), new LineSegment2d(new(4, 1), new(0, 4)), new LineSegment2d(new(0, 4), new(0, 0))));
    var tilted = new Hatch { Layer = "Paving", LayerId = paving, Normal = new(0, 1, 0), Loops = [square] };
    foreach (var hatch in new[] { circle, half, mirrored, ellipse, open, tilted }) Put(hatch);
    input["saveLoops"] = true;
    data = model.Read();
    var saved = model.StoredRows!;
    double Size(int row) => (double)saved[row]!["area"]!;
    Check(saved.Count == 6 && Math.Abs(Size(0) - 4 * Math.PI) < 1e-9 && Math.Abs(Size(1) - Math.PI) < 1e-9 && (double?)saved[1]!["points"]![0]![2] == -1,
      "whole circles at map coordinates: " + saved.ToJsonString());
    Check(Math.Abs(Size(2) - (40 + 2 * Math.PI)) < 1e-9 && (double?)saved[2]!["gap"] < 1e-9 && Math.Abs((double)saved[2]!["points"]![1]![2]! - 1) < 1e-9
      && saved[2]!["points"]!.AsArray().Count == 4, "an edge against the direction is turned: " + saved[2]!.ToJsonString());
    // Seen from above the corners lie at x = 10 and 14 and the arc bulges away from the square.
    Check((double?)saved[3]!["points"]![1]![0] == 14 && (double?)saved[3]!["points"]![0]![2] == -1 && (double?)saved[3]!["elevation"] == 5
      && Math.Abs(Size(3) - (16 + 2 * Math.PI)) < 1e-9, "a hatch seen from below: " + saved[3]!.ToJsonString());
    Check((bool?)saved[4]!["exact"] == false && Math.Abs(Size(4) - 8 * Math.PI) < 0.2 && (int?)data["outlinesApproximated"] == 1 && (bool?)saved[2]!["exact"] == true,
      "an ellipse is marked as replaced by lines");
    Check((double?)saved[5]!["gap"] == 1 && (int?)data["tiltedWithoutOutline"] == 1 && (int?)data["withoutAreaCount"] == 6, "an open outline and a tilted hatch: " + data.ToJsonString());
    space.Records.Clear();
    Put(Paving(1, Box(0, 0, 1, 1), Ring(Enumerable.Range(0, 1001).Select(i => ((double)i, (double)(i % 2), 0.0)).ToArray()), square));
    model.Read();
    Check(model.StoredRows!.Select(row => ((int)row!["loop"]!, (int)row["from"]!, row["points"]!.AsArray().Count)).SequenceEqual([(0, 0, 1000), (0, 1000, 1), (1, 0, 4)]),
      "a long outline goes on in the next row");
    model.ResultFilesEnabled = false;
    data = model.Read();
    Check(data["loops"] == null && ((string?)data["note"])!.Contains("not saved") && model.Transaction.WriteOpens == 0, "no file when they are switched off");
    Console.WriteLine("PASS hatches: areas by layer, missing areas, copies, outlines with arcs, mirrored and tilted planes");
  }
}
