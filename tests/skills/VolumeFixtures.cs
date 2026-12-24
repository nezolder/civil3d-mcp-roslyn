namespace RecipeFixtures;

public readonly record struct Point3d(double X, double Y, double Z)
{
  public double DistanceTo(Point3d other) =>
    Math.Sqrt(Math.Pow(X - other.X, 2) + Math.Pow(Y - other.Y, 2) + Math.Pow(Z - other.Z, 2));
  public static Vector3d operator -(Point3d a, Point3d b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
  public static Point3d operator +(Point3d p, Vector3d v) => new(p.X + v.X, p.Y + v.Y, p.Z + v.Z);
}
public readonly record struct Vector3d(double X, double Y, double Z)
{
  public static Vector3d operator *(Vector3d v, double factor) => new(v.X * factor, v.Y * factor, v.Z * factor);
}
public readonly record struct Point2d(double X, double Y)
{
  public double GetDistanceTo(Point2d other) => Math.Sqrt(Math.Pow(X - other.X, 2) + Math.Pow(Y - other.Y, 2));
}
public sealed class Point3dCollection(params Point3d[] points) : List<Point3d>(points);
public sealed class Polyline(params Point3d[] points) : Autodesk.AutoCAD.DatabaseServices.Curve
{
  public override double Length => points.Skip(1).Zip(points, (b, a) => a.DistanceTo(b)).Sum();
  public override Point3d EndPoint => points[^1];
  /// <summary>Its full length is no distance on it, as for an old-style 2D polyline in Civil 3D.</summary>
  public override Point3d GetPointAtDist(double distance)
  {
    if (distance >= Length) throw new ArgumentOutOfRangeException(nameof(distance));
    for (var i = 1; i < points.Length; i++)
    {
      var part = points[i - 1].DistanceTo(points[i]);
      if (distance <= part || i == points.Length - 1) return points[i - 1] + (points[i] - points[i - 1]) * (distance / part);
      distance -= part;
    }
    return points[0];
  }
  public Point3d Normal { get; set; } = new(0, 0, 1);
  public double[] Bulges { get; set; } = Array.Empty<double>();
  public bool Closed { get; set; } = true;
  public int NumberOfVertices => points.Length;
  public Point2d GetPoint2dAt(int i) => new(points[i].X, points[i].Y);
  public Point3d GetPoint3dAt(int i) => points[i];
  public double GetBulgeAt(int i) => i < Bulges.Length ? Bulges[i] : 0;
  public Point3d GetPointAtParameter(double value) => throw new NotSupportedException();
}
public enum Poly2dType { SimplePoly, FitCurvePoly }
public enum Poly3dType { SimplePoly, QuadSplinePoly }
public sealed class Vertex2d(Point3d point, double bulge) : DbObject
{
  public Point3d Position => point;
  public double Bulge => bulge;
}
public sealed class Polyline2d : Autodesk.AutoCAD.DatabaseServices.Curve
{
  public Poly2dType PolyType { get; set; }
  public bool Closed { get; set; }
  public Point3d Normal { get; set; } = new(0, 0, 1);
  public List<ObjectId> Vertices { get; } = new();
  public IEnumerator<ObjectId> GetEnumerator() => Vertices.GetEnumerator();
  public Point3d VertexPosition(Vertex2d v) => v.Position;
}
public sealed class Polyline3d : Autodesk.AutoCAD.DatabaseServices.Curve
{
  public Poly3dType PolyType { get; set; }
  public bool Closed { get; set; } = true;
  public List<ObjectId> Vertices { get; } = new();
  public IEnumerator<ObjectId> GetEnumerator() => Vertices.GetEnumerator();
}
public sealed class PolylineVertex3d : DbObject
{
  public Point3d Position { get; set; }
}
public sealed record SurfaceVolumeInfo(double Cut, double Fill, double Net);
public sealed class TinVolumeSurface : Autodesk.Civil.DatabaseServices.TinSurface
{
  public double CutFactor { get; init; } = 1.2;
  public double FillFactor { get; init; } = 0.9;
  public ObjectId BaseSurface { get; init; }
  public ObjectId ComparisonSurface { get; init; }
  public SurfaceVolumeInfo Info { get; set; } = new(120, 80, -40);
  public double UnadjustedCutVolume => Info.Cut;
  public double UnadjustedFillVolume => Info.Fill;
  public double UnadjustedNetVolume => Info.Net;
  public double AdjustedCutVolume => Info.Cut * CutFactor;
  public double AdjustedFillVolume => Info.Fill * FillFactor;
  public double AdjustedNetVolume => AdjustedFillVolume - AdjustedCutVolume;
  public TinVolumeSurface GetVolumeProperties() => this;
  public int Calls { get; private set; }
  public SurfaceVolumeInfo GetBoundedVolumes(Point3dCollection polygon)
  {
    Calls++;
    if (polygon[0] != polygon[^1]) throw new InvalidOperationException("Open polygon");
    return Info;
  }
}

internal static partial class Cases
{
  private static void Volumes(Recipes recipes)
  {
    static TinVolumeSurface AddSurface(Model model)
    {
      var volume = new TinVolumeSurface {
        Name = "Balance",
        BaseSurface = model.Database.Add(0xB1, new DbObject { Name = "Ground" }),
        ComparisonSurface = model.Database.Add(0xB2, new DbObject { Name = "Road" }),
      };
      model.CivilDoc.Surfaces.Add(model.Database.Add(0xAB, volume));
      return volume;
    }

    var planes = recipes.Create("surfaces/compare_surface_elevations");
    var ground = new Autodesk.Civil.DatabaseServices.TinSurface {
      Name = "Ground", Elevations = (x, y) => 100 + (x - 1000) * 0.015 + (y - 2000) * 0.02,
    };
    var comparison = new Autodesk.Civil.DatabaseServices.TinSurface {
      Name = "Comparison", Elevations = (x, y) => ground.Elevations(x, y) + (x - 1220) / 100,
    };
    planes.Database.Add(0xB1, ground);
    planes.Database.Add(0xB2, comparison);
    planes.Inputs["surfaceAHandle"] = "B1";
    planes.Inputs["surfaceBHandle"] = "B2";
    planes.Inputs["samplePoints"] = new (double x, double y)[] { (1100, 2050), (1220, 2050), (1300, 2050) };
    planes.Inputs["tolerance"] = 0.001;
    planes.Inputs["detailLimit"] = 3;
    var checkPlanes = planes.Read();
    var samples = checkPlanes["samples"]!;
    Check((int?)checkPlanes["valid"] == 3 && (bool?)checkPlanes["truncated"] == false
      && (string?)checkPlanes["surfaceA"]?["handle"] == "B1" && (string?)checkPlanes["surfaceB"]?["handle"] == "B2"
      && Math.Abs((double)samples[0]!["difference"]! + 1.2) < 1e-8 && (double?)samples[1]?["difference"] == 0
      && Math.Abs((double)samples[2]!["difference"]! - 0.8) < 1e-8, "compare the generated planes before V2");
    foreach (var (a, b) in new[] { (true, false), (false, true), (true, true), (false, false) })
    {
      ground.IsOutOfDate = a;
      comparison.IsOutOfDate = b;
      var read = planes.Read();
      Check((bool?)read["surfaceA"]?["isOutOfDate"] == a && (bool?)read["surfaceB"]?["isOutOfDate"] == b
        && ground.IsOutOfDate == a && comparison.IsOutOfDate == b, "expose each stale TIN without refreshing it");
    }

    var whole = recipes.Create("surfaces/surface_volume");
    var surface = AddSurface(whole);
    whole.Inputs["surfaceName"] = "balance";
    foreach (var (cut, fill, balance) in new[] {
      (120d, 80d, -40d), (40d, 0d, -40d), (0d, 50d, 50d), (0d, 0d, 0d),
    })
    {
      // Deliberately conflicting native net. Never infer the sign convention.
      surface.Info = new(cut, fill, -balance);
      var data = whole.Read();
      Check((double?)data["fillMinusCut"] == balance && (double?)data["netVolume"] == -balance,
        "explicit fill minus cut and untouched native net");
      Check((double?)data["adjustedFillMinusCut"] == fill * 0.9 - cut * 1.2, "independent adjusted balance");
      Check((string?)data["baseSurfaceHandle"] == "B1" && (string?)data["comparisonSurfaceHandle"] == "B2"
        && (string?)data["drawingUnits"] == "Meters", "ordered sources and drawing units");
    }
    surface.IsOutOfDate = true;
    Check((bool?)whole.Read()["isOutOfDate"] == true, "stale quantities are marked on the whole surface");

    var bounded = recipes.Create("surfaces/bounded_volumes");
    var source = AddSurface(bounded);
    source.IsOutOfDate = true;
    source.Info = new(120, 80, 40);
    bounded.Inputs["volumeSurfaceHandle"] = "AB";
    var db = bounded.Database;
    db.Add(0xC1, new Polyline(new(650000, 210000, 0), new(650020, 210000, 0), new(650020, 210010, 0)));
    db.Add(0xC2, new Polyline { IsErased = true });
    db.Add(0xC3, new Polyline(new(1, 0, 0), new(2, 0, 0), new(3, 0, 0)));
    bounded.Inputs["boundaries"] = new[] { ("C2", "erased"), ("C1", "valid"), ("C3", "line") };
    var page = bounded.Read();
    Check((int?)page["measured"] == 1 && (int?)page["failed"] == 2 && (bool?)page["complete"] == false
      && source.Calls == 1, "failed boundary isolated, zero area rejected, partial totals marked");
    var row = page["boundaries"]![1]!;
    Check((double?)row["boundaryArea"] == 100 && (double?)row["net"] == 40
      && (double?)row["fillMinusCut"] == -40 && (double?)row["adjustedFillMinusCut"] == -72,
      "bounded plan area, raw native field and explicit signs");
    Check((double?)page["totals"]!["fillMinusCut"] == -40 && (bool?)page["volumeSurface"]!["isOutOfDate"] == true,
      "partial sum and stale flag");
    bounded.Inputs["boundaries"] = new[] { ("00C1", "alias"), ("c1", "same handle") };
    Check((bool?)bounded.Read()["success"] == false && source.Calls == 1, "numeric duplicate handle rejected");
    bounded.Inputs["boundaries"] = new[] { ("DD", "missing") };
    var none = bounded.Read();
    Check((bool?)none["success"] == false && none["totals"] == null, "no coverage is unknown, never zero");
    source.Info = new(double.NaN, 20, 1);
    bounded.Inputs["boundaries"] = new[] { ("C1", "bad data") };
    Check(bounded.Read()["totals"] == null, "non-finite quantities cannot enter measured totals");
    source.Info = new(0, 0, 0);
    var flat = bounded.Read();
    Check((bool?)flat["complete"] == true && (double?)flat["totals"]?["fillMinusCut"] == 0,
      "zero on a measured, flat boundary stays zero");
    Console.WriteLine("PASS whole and bounded TIN volume recipe fixtures");
  }
}
