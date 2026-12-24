using Autodesk.Civil.DatabaseServices;

namespace RecipeFixtures;

public abstract class CorridorSurfaceBaseMask
{
  public string Name { get; init; } = "";
  public string Description => "";
  public Point3d[]? Polygon { get; init; }
  public bool FromPolygon { get; init; }
  public virtual bool IsDefinedFromPolygon => FromPolygon;
  public virtual Point3d[] PolygonPoints() => Polygon ?? throw new InvalidOperationException("Not built");
}
public enum CorridorSurfaceBoundaryType { InsideBoundary, OutsideBoundary }
public sealed class CorridorSurfaceBoundary : CorridorSurfaceBaseMask
{
  public CorridorSurfaceBoundaryType BoundaryType { get; init; } = CorridorSurfaceBoundaryType.OutsideBoundary;
  public Point3d[][]? Extents { get; init; }
  public bool IsCorridorExtents => Extents != null;
  public Point3d[][] GetExtentsBoundaries() => Extents ?? throw new InvalidOperationException("This boundary is not the corridor extents");
  // Seen in the field: Civil 3D refuses the polygon of the extents and names a method that does not exist.
  public override Point3d[] PolygonPoints() => IsCorridorExtents ? throw new InvalidOperationException("use ExtentsBoundariesPoints() instead") : base.PolygonPoints();
}
public sealed class CorridorSurfaceMask : CorridorSurfaceBaseMask { }

internal static partial class Cases
{
  private static void SurfaceBoundaries(Recipes recipes)
  {
    var model = recipes.Create("corridors/corridor_surface_boundaries");
    var input = model.Inputs;
    Check((int?)model.Read()["surfaces"] == 0 && (bool?)model.Read()["success"] == true, "a drawing without corridors");
    var road = AddCorridor(model);
    static Point3d[] Square(double x, double y, double side) => [new(x, y, 100), new(x + side, y, 100), new(x + side, y + side, 101), new(x, y + side, 101)];
    var top = new CorridorSurface("Top", model.Database.Add(0x70, new TinSurface()));
    top.Boundaries.Add(new() { Name = "Edge", Extents = [Square(650000, 240000, 0.5), Square(650010, 240000, 20), []] });
    top.Boundaries.Add(new() { Name = "Island", BoundaryType = CorridorSurfaceBoundaryType.InsideBoundary, Polygon = Square(650015, 240005, 4), FromPolygon = true });
    top.Masks.Add(new() { Name = "Bridge", Polygon = [.. Square(0, 0, 3), new(0, 0, 100)] });
    road.CorridorSurfaces.Add(top);
    road.CorridorSurfaces.Add(new("Datum", ObjectId.Null) { IsBuild = false });

    var data = model.Read();
    var rows = data["corridors"]![0]!["surfaces"]![0]!;
    var edge = rows["boundaries"]![0]!;
    Check((string?)edge["source"] == "corridorExtents" && (string?)edge["type"] == "OutsideBoundary" && (int?)edge["parts"] == 2 && (int?)edge["points"] == 8
      && (double?)edge["largestPart"] == 400 && (double?)edge["smallestPart"] == 0.25 && (int?)edge["smallParts"] == 1
      && edge["box"]!.ToJsonString() == "[650000,240000,650030,240020]", "the extents in parts, an empty one is none: " + edge.ToJsonString());
    Check((string?)rows["boundaries"]![1]!["source"] == "polygon" && (string?)rows["boundaries"]![1]!["type"] == "InsideBoundary" && (double?)rows["boundaries"]![1]!["largestPart"] == 16
      && (string?)rows["masks"]![0]!["source"] == "featureLines" && (double?)rows["masks"]![0]!["largestPart"] == 9 && rows["masks"]![0]!["type"] == null,
      "a drawn inner boundary, and a mask whose first point is repeated: " + rows.ToJsonString());
    Check((int?)data["withoutBoundaryCount"] == 1 && (string?)data["withoutBoundary"]![0]!["surface"] == "Datum" && data["corridors"]![0]!["surfaces"]![1]!["surfaceHandle"] == null
      && (int?)data["partCount"] == 4 && (int?)data["smallPartCount"] == 1 && data["parts"] == null, "the surface without a boundary is named: " + data.ToJsonString());

    (input["view"], input["limit"]) = ("parts", 3);
    data = model.Read();
    Check((double?)data["parts"]![0]!["area"] == 400 && (int?)data["parts"]![0]!["part"] == 1 && (int?)data["nextOffset"] == 3, "largest part first: " + data["parts"]!.ToJsonString());
    input["offset"] = 3;
    data = model.Read();
    Check(data["parts"]!.AsArray().Count == 1 && (double?)data["parts"]![0]!["area"] == 0.25 && data["nextOffset"] == null, "the last page");
    input.Clear();
    (input["surfaceName"], input["savePoints"]) = ("top", true);
    data = model.Read();
    Check((int?)data["surfaces"] == 1 && model.StoredRows!.Count == 4 && (double?)model.StoredRows[1]!["points"]![2]![2] == 101, "points of one surface by name");
    top.Boundaries[1] = new() { Name = "Long", FromPolygon = true, Polygon = Enumerable.Range(0, 2500).Select(i => new Point3d(i, i % 2, 0)).ToArray() };
    model.Read();
    var lengths = model.StoredRows!.Where(row => (string?)row!["name"] == "Long").Select(row => ((int)row!["from"]!, row["points"]!.AsArray().Count));
    Check(lengths.SequenceEqual([(0, 1000), (1000, 1000), (2000, 500)]), "a long outline goes on in further rows");
    input["outlines"] = false;
    Check((bool?)model.Read()["success"] == false, "no points without outlines");
    input.Remove("savePoints");
    data = model.Read();
    Check(data["corridors"]![0]!["surfaces"]![0]!["boundaries"]!.ToJsonString().StartsWith("[{\"name\":\"Edge\",\"type\":\"OutsideBoundary\",\"source\":\"corridorExtents\",\"description\":\"\"}")
      && data["partCount"] == null && (int?)data["boundaries"] == 2, "the quick list has no outline: " + data.ToJsonString());
    input.Remove("outlines");
    top.Boundaries[1] = new() { Name = "Island", BoundaryType = CorridorSurfaceBoundaryType.InsideBoundary, Polygon = Square(650015, 240005, 4), FromPolygon = true };
    input["surfaceName"] = "None";
    Check((bool?)model.Read()["success"] == false, "an unknown name");
    input.Clear();
    input["corridorHandle"] = "70";
    Check((bool?)model.Read()["success"] == false, "another object is no corridor");

    // An outline that Civil 3D cannot give, and a surface whose list breaks off, do not hide the rest.
    input["corridorHandle"] = "10";
    top.Boundaries.Insert(0, new() { Name = "Lost" });
    road.CorridorSurfaces.Add(new("Broken", ObjectId.Null) { Boundaries = null! });
    data = model.Read();
    Check((int?)data["unreadableCount"] == 2 && (string?)data["unreadable"]![0]!["name"] == "Lost" && (string?)data["unreadable"]![0]!["error"] == "Not built"
      && (string?)data["unreadable"]![1]!["kind"] == "boundaries" && (int?)data["partCount"] == 4 && (int?)data["withoutBoundaryCount"] == 1
      && model.Transaction.WriteOpens == 0, "what cannot be read is named: " + data.ToJsonString());
    Console.WriteLine("PASS corridor surface boundaries: extents in parts, polygons, masks, none at all, unreadable ones");
  }
}
