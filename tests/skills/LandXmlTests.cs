using System.Xml.Linq;
using Autodesk.Civil.DatabaseServices;
using RecipeFixtures;

namespace Autodesk.Civil.DatabaseServices
{
  public enum SpiralType { Clothoid, SineHalfWave, JapaneseCubic, Bloss, CubicParabola, Sinusoidal, BiQuadratic, OffsetClothoid }
  public enum SpiralCurveType { InCurve, OutCurve }
  public enum SpiralDirectionType { DirectionRight, DirectionLeft }
  public record AlignmentSubEntitySpiral(Point2d A, Point2d B) : AlignmentSubEntity(A, B)
  {
    public SpiralType SpiralDefinition { get; init; }
    public SpiralCurveType CurveType { get; init; }
    public SpiralDirectionType Direction { get; init; }
    public bool Compound { get; init; }
    public double RadiusIn { get; init; }
    public double RadiusOut { get; init; }
    public Point2d SPIPoint { get; init; }
  }
  public sealed class ProfileParabolaAsymmetric : ProfileEntity
  {
    public double AsymmetricLength1 { get; init; }
    public double AsymmetricLength2 { get; init; }
  }
  public sealed class ProfileCircular : ProfileEntity
  {
    public double Radius { get; init; }
  }
  public sealed record TinSurfaceTriangle(TinSurfaceVertex Vertex1, TinSurfaceVertex Vertex2, TinSurfaceVertex Vertex3);
}

namespace RecipeFixtures
{
  internal static partial class Cases
  {
    private static void LandXml(Recipes recipes)
    {
      var model = recipes.Create("gis/export_landxml");
      var input = model.Inputs;
      var folder = Directory.CreateTempSubdirectory("landxml").FullName;
      var path = Path.Combine(folder, "road.xml");
      XNamespace ns = "http://www.landxml.org/schema/LandXML-1.2";
      try
      {
        // A line, a quarter circle to the left and two transitions on a straight, so that the points are easy to follow.
        var quarter = Math.PI * 25;
        var bend = 100 + quarter;
        var axis = new Alignment { Name = "Fő út <1>", Description = "5 & 6", Length = bend + 60, StartingStation = 0, EndingStation = bend + 60 };
        axis.PlanPoint = (s, _) => s <= 100 ? new(1000 + s, 2000) : s >= bend ? new(1150, 2050 + s - bend)
          : new(1100 + 50 * Math.Sin((s - 100) / 50), 2050 - 50 * Math.Cos((s - 100) / 50));
        axis.Components.Add(new() { Parts = {
          new AlignmentSubEntityLine(new(1000, 2000), new(1100, 2000)) { EndStation = 100, Length = 100 },
          new AlignmentSubEntityArc(new(1100, 2000), new(1150, 2050), new(1100, 2050), false) { StartStation = 100, EndStation = bend, Length = quarter },
          new AlignmentSubEntitySpiral(new(1150, 2050), new(1150, 2080)) { StartStation = bend, EndStation = bend + 30, Length = 30,
            CurveType = SpiralCurveType.OutCurve, RadiusIn = 50, RadiusOut = 1234, SPIPoint = new(1150, 2070) } } });
        axis.Components.Add(new() { Parts = {
          new AlignmentSubEntitySpiral(new(1150, 2080), new(1150, 2110)) { StartStation = bend + 30, EndStation = bend + 60, Length = 30,
            SpiralDefinition = SpiralType.OffsetClothoid, CurveType = SpiralCurveType.InCurve, RadiusOut = 200 } } });
        axis.StationEquations.Add(new(50, 50, 1050, StationEquationType.Increasing));
        axis.SuperelevationCurves.Add(new("Curve.1", 100, 150));
        axis.SuperelevationCriticalStations.Add(new() { Station = 0, StationType = SuperelevationCriticalStationType.BeginAlignment });
        axis.SuperelevationCriticalStations.Add(new() { Station = 110, StationType = SuperelevationCriticalStationType.LevelCrown });
        model.CivilDoc.Alignments.Add(model.Database.Add(0x20, axis));
        var design = new Profile { Name = "Design", ProfileType = ProfileType.FG };
        design.PVIs.AddRange([new(0, 100), new(50, 101, ProfileEntityType.ParabolaSymmetric, new ProfileParabolaSymmetric { Length = 40 }),
          new(100, 101, ProfileEntityType.None, new ProfileParabolaAsymmetric { Length = 30, AsymmetricLength1 = 10, AsymmetricLength2 = 20 }),
          new(150, 103, ProfileEntityType.Circular, new ProfileCircular { Length = 20, Radius = -500 }), new(200, 103)]);
        // Heights on the curves: 0.02 * 40 / 8, 0.04 * 10 * 20 / 60 and 0.04 * 20 / 8 from the PVI.
        design.Elevations = s => s switch { 0 => 100, 50 => 100.9, 100 => 101 + 0.04 * 200 / 60, 150 => 102.9, 200 => 103, _ => throw new InvalidOperationException() };
        axis.Profiles.Add(model.Database.Add(0x21, design));
        var ground = new Profile { Name = "Ground", ProfileType = ProfileType.EG, Elevations = _ => 99 };
        ground.PVIs.AddRange([new(0, 99), new(200, 99)]);
        axis.Profiles.Add(model.Database.Add(0x22, ground));

        var tin = new TinSurface { Name = "Terrain" };
        TinSurfaceVertex Vertex(double x, double y, double z) => new(new Point3d(x, y, z));
        tin.Triangles.Add(new(Vertex(0, 0, 10), Vertex(10, 0, 11), Vertex(10, 10, 12.00006)));
        tin.Triangles.Add(new(Vertex(0, 0, 10), Vertex(0, 10, 13), Vertex(10, 10, 12.00006)));
        model.CivilDoc.Surfaces.Add(model.Database.Add(0x23, tin));
        model.CivilDoc.Surfaces.Add(model.Database.Add(0x24, new GridSurface { Name = "Grid" }));
        var points = (List<ObjectId>)model.CivilDoc.CogoPoints;
        points.Add(model.Database.Add(0x30, new CogoPoint { PointNumber = 1, PointName = "K1", Easting = 5, Northing = 7, Elevation = 9.5, RawDescription = "EDGE" }));
        points.Add(model.Database.Add(0x31, new CogoPoint { PointNumber = 2, Easting = 6, Northing = 8, Elevation = double.NaN }));
        points.Add(model.Database.Add(0x32, new CogoPoint { PointNumber = 3 }));
        model.CivilDoc.PointGroups.Add(model.Database.Add(0x33, new PointGroup { Name = "Stakes", Numbers = new uint[] { 1, 2 } }));

        input["outputPath"] = "road.xml";
        Check(!(bool)model.Read()["success"]!, "a full path is required");
        input["outputPath"] = path;
        var list = model.Read();
        Check(!(bool)list["success"]! && (string?)list["alignments"]![0]!["handle"] == "20" && list["surfaces"]!.AsArray().Count == 1 &&
          (string?)list["pointGroups"]![0] == "Stakes", "nothing chosen lists the drawing");
        input["surfaceHandles"] = new[] { "24" };
        Check(((string?)model.Read()["error"])!.Contains("TIN") && !File.Exists(path), "other surfaces are refused");
        input["surfaceHandles"] = new[] { "23" };
        input["maxFaces"] = 1;
        Check(((string?)model.Read()["error"])!.Contains("maxFaces") && !File.Exists(path), "a refusal writes no file");
        input.Remove("maxFaces");

        input["alignmentHandles"] = new[] { "20", "20" };
        input["pointGroupNames"] = new[] { "Stakes" };
        input["profiles"] = "all";
        input["epsg"] = 23700;
        var result = model.Read();
        Check((bool)result["success"]!, "export: " + (string?)result["error"]);
        var axisReport = result["alignments"]![0]!;
        Check(result["alignments"]!.AsArray().Count == 1 && (double?)axisReport["largestDifference"] == 0 && (double?)axisReport["elementLengthDifference"] == 0 &&
          (int?)axisReport["spiralsAsLines"] == 1 && (double?)axisReport["profiles"]![1]!["largestDifference"] == 0, "written numbers agree with the drawing");
        Check((double?)axisReport["spiralStationShift"] == 0 && (double?)axisReport["spiralLinesBeside"] == 0, "even stations on a straight");
        Check(result["warnings"]!.AsArray().Count == 2, "short lines and superelevation are reported: " + result["warnings"]);

        var root = XDocument.Load(path).Root!;
        Check(root.Name == ns + "LandXML" && string.Join(",", root.Elements().Select(e => e.Name.LocalName)) ==
          "Units,CoordinateSystem,Project,Application,Alignments,CgPoints,Surfaces" && (string?)root.Attribute("version") == "1.2", "order of the parts");
        var alignment = root.Element(ns + "Alignments")!.Element(ns + "Alignment")!;
        Check((string?)alignment.Attribute("name") == "Fő út <1>" && string.Join(",", alignment.Elements().Select(e => e.Name.LocalName)) == "CoordGeom,StaEquation,Profile",
          "names are escaped, parts of an alignment in order");
        var geometry = alignment.Element(ns + "CoordGeom")!;
        var curve = geometry.Element(ns + "Curve")!;
        Check((string?)curve.Attribute("rot") == "ccw" && (string?)curve.Attribute("radius") == "50" && curve.Element(ns + "Start")!.Value == "2000 1100" &&
          curve.Element(ns + "Center")!.Value == "2050 1100", "northing comes first");
        var spiral = geometry.Element(ns + "Spiral")!;
        Check((string?)spiral.Attribute("radiusStart") == "50" && (string?)spiral.Attribute("radiusEnd") == "INF" && (string?)spiral.Attribute("spiType") == "clothoid" &&
          (string?)spiral.Attribute("rot") == "cw", "a simple spiral ends straight");
        var lines = geometry.Elements(ns + "Line").Skip(1).ToList();
        Check(lines.Count == 24 && lines[^1].Element(ns + "End")!.Value == "2110 1150" && lines[0].Element(ns + "End")!.Value == "2081.25 1150",
          "a spiral without a type becomes short lines");
        Check((string?)alignment.Element(ns + "StaEquation")!.Attribute("staInternal") == "50" && (string?)alignment.Element(ns + "StaEquation")!.Attribute("staAhead") == "1050", "station equation");
        var profile = alignment.Element(ns + "Profile")!;
        Check(profile.Element(ns + "ProfSurf")!.Element(ns + "PntList2D")!.Value == "0 99 200 99" &&
          string.Join(",", profile.Element(ns + "ProfAlign")!.Elements().Select(e => e.Name.LocalName)) == "PVI,ParaCurve,UnsymParaCurve,CircCurve,PVI" &&
          (string?)profile.Descendants(ns + "UnsymParaCurve").Single().Attribute("lengthOut") == "20" &&
          (string?)profile.Descendants(ns + "CircCurve").Single().Attribute("radius") == "500", "profile elements");
        var surface = root.Element(ns + "Surfaces")!.Element(ns + "Surface")!;
        Check(string.Join("|", surface.Descendants(ns + "P").Select(e => e.Value)) == "0 0 10|0 10 11|10 10 12.0001|10 0 13" &&
          string.Join("|", surface.Descendants(ns + "F").Select(e => e.Value)) == "1 2 3|1 3 4" &&
          (string?)surface.Element(ns + "Definition")!.Attribute("area2DSurf") == "100", "shared corners once, faces counterclockwise");
        var marks = root.Element(ns + "CgPoints")!.Elements().ToList();
        Check(marks.Count == 2 && marks[0].Value == "7 5 9.5" && (string?)marks[0].Attribute("name") == "K1" && (string?)marks[0].Attribute("code") == "EDGE" &&
          marks[1].Value == "8 6" && (string?)marks[1].Attribute("name") == "2", "points of the group, height left out when unknown");
        Check((string?)root.Element(ns + "CoordinateSystem")!.Attribute("epsgCode") == "23700", "EPSG code");

        Check(((string?)model.Read()["error"])!.Contains("exists"), "an existing file stays");
        input["overwrite"] = true;
        input["profiles"] = "design";
        design.Elevations = _ => 100;
        var again = model.Read();
        Check((bool)again["replaced"]! && again["elements"]!["ProfSurf"] == null && again["warnings"]!.AsArray().Any(w => ((string?)w)!.Contains("heights differ")),
          "a profile that does not match is reported");
        // Two PVIs at one station: the drawing gives one of the two heights, or one between them.
        design.Elevations = _ => 100;
        ground.PVIs.InsertRange(1, [new(80, 99), new(80.00004, 99.5), new(120, 99.5), new(120, 99.004)]);
        ground.PVIs[^1] = new(200, 99.004);
        ground.Elevations = s => s switch { <= 80 => 99, < 120 => 99.5, 120 => 99.25, _ => 99.004 };
        input["profiles"] = "all";
        System.Text.Json.Nodes.JsonNode Sampled() => model.Read()["alignments"]![0]!["profiles"]!.AsArray().Single(p => (string?)p!["name"] == "Ground")!;
        var stepped = Sampled();
        Check((int?)stepped["verticalSteps"] == 2 && (double?)stepped["highestVerticalStep"] == 0.5 && (double?)stepped["largestDifference"] == 0, "vertical steps are no difference: " + stepped.ToJsonString());
        ground.Elevations = s => s switch { <= 80 => 98.9, < 120 => 99.5, _ => 99.004 };
        Check((double?)Sampled()["largestDifference"] == 0.1, "a height outside the step still is one");
        input["profiles"] = "design";
        model.DrawingFile = model.Database.Filename;
        Check((bool)model.Read()["success"]! && (string?)XDocument.Load(path).Root!.Element(ns + "Project")!.Attribute("name") == Path.GetFileNameWithoutExtension(model.Database.Filename),
          "a drawing that is read from disk, without a document");
        model.DrawingFile = null;
        // Stations that do not run evenly along an offset spiral, and a curve that lies 0.4 mm beside each short line.
        var even = axis.PlanPoint;
        axis.PlanPoint = (s, o) =>
        {
          var u = (s - bend - 30) / 30;
          return u <= 0 ? even(s, o) : new(1150 + 0.0004 * Math.Pow(Math.Sin(24 * Math.PI * u), 2), 2080 + 30 * (u + 0.02 * u * (1 - u)));
        };
        axis.SuperelevationCriticalStations.RemoveAt(1);
        var uneven = model.Read();
        var unevenAxis = uneven["alignments"]![0]!;
        Check((double?)unevenAxis["spiralStationShift"] == 0.15 && (double?)unevenAxis["spiralLinesBeside"] == 0.0004 && (double?)unevenAxis["largestDifference"] == 0
          && uneven["warnings"]!.AsArray().Any(w => ((string?)w)!.Contains("by up to 0.15.")), "station shift inside an offset spiral: " + unevenAxis.ToJsonString());
        Check(!uneven["warnings"]!.AsArray().Any(w => ((string?)w)!.Contains("superelevation")), "the listed ends alone are no superelevation");
        // Corners closer together than the written digits: two triangles collapse, a thin one would turn over.
        var fine = new TinSurface { Name = "Fine" };
        var (near1, near2) = (Vertex(0.004, 0, 10), Vertex(0, 0.004, 10));
        fine.Triangles.Add(new(Vertex(0, 0, 10), near1, near2));
        fine.Triangles.Add(new(near1, Vertex(10, 0, 11), near2));
        fine.Triangles.Add(new(near2, Vertex(10, 0, 11), Vertex(0, 10, 12)));
        fine.Triangles.Add(new(Vertex(0, 20, 1), Vertex(10, 20.006, 1), Vertex(5, 20.004, 1)));
        fine.Triangles.Add(new(Vertex(20, 0, 1), Vertex(20.004, 0, 1), Vertex(20, 1000, 1)));
        model.CivilDoc.Surfaces.Add(model.Database.Add(0x25, fine));
        input["surfaceHandles"] = new[] { "25" };
        input.Remove("alignmentHandles");
        input.Remove("pointGroupNames");
        var exact = model.Read();
        Check((int?)exact["surfaces"]![0]!["triangles"] == 5 && (int?)exact["surfaces"]![0]!["collapsedTriangles"] == 0 && exact["warnings"]!.AsArray().Count == 0, "all triangles keep an area at four decimals");
        input["surfaceDecimals"] = 2;
        var coarse = model.Read();
        var written = XDocument.Load(path).Root!.Element(ns + "Surfaces")!;
        Check((bool)coarse["success"]! && (int?)coarse["surfaces"]![0]!["triangles"] == 1 && (int?)coarse["surfaces"]![0]!["collapsedTriangles"] == 4
          && ((string?)coarse["warnings"]!.AsArray().Single())!.Contains("4 triangles")
          // The left out strip of 0.004 by 1000 has an area of 2 in the drawing, the other three about 0.02.
          && (double?)coarse["surfaces"]![0]!["area2D"] == 50 && Math.Abs((double)coarse["surfaces"]![0]!["areaDifference"]! + 2.005) < 0.03
          && (string?)written.Descendants(ns + "Definition").Single().Attribute("area2DSurf") == "50"
          && string.Join("|", written.Descendants(ns + "P").Select(e => e.Value)) == "0 0 10|0 10 11|10 0 12" && written.Descendants(ns + "F").Single().Value == "1 2 3",
          "triangles without an area at the written precision are left out and reported");
        fine.Triangles.RemoveAt(2);
        Check(((string?)model.Read()["error"])!.Contains("surfaceDecimals"), "a surface that collapses completely is refused");
        // Nothing at all, then points without a triangle.
        fine.Triangles.Clear();
        var none = model.Read();
        Check(((string?)none["error"])!.Contains("no visible triangles") && ((string?)none["detail"])!.Contains("no point"), "an empty surface is refused before its triangles are read");
        fine.Vertices.Add(new(new(0, 0, 10)));
        none = model.Read();
        Check(((string?)none["error"])!.Contains("no visible triangles") && none["detail"] == null, "a surface of points alone, too");
        File.WriteAllText(path, "<Other/>");
        Check(((string?)model.Read()["error"])!.Contains("not a LandXML") && File.ReadAllText(path) == "<Other/>", "another file is never replaced");
        Check(model.Transaction.WriteOpens == 0, "nothing opened for write");
      }
      finally { Directory.Delete(folder, true); }
      Console.WriteLine("PASS LandXML export of alignment, spirals, profiles, surface and points, read back from the file");
    }
  }
}
