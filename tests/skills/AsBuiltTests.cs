using Autodesk.Civil.DatabaseServices;
using RecipeFixtures;

namespace Autodesk.Civil.DatabaseServices
{
  public sealed class GridSurface : Surface { }
}

namespace RecipeFixtures
{
  /// <summary>Only a shift; a real transform also turns and scales.</summary>
  // A move with a scale along Z only.
  public readonly record struct Matrix3d(double X, double Y, double Z, double Rise)
  {
    public static Matrix3d Identity => new(0, 0, 0, 1);
    public static Matrix3d operator *(Matrix3d a, Matrix3d b) => new(a.X + b.X, a.Y + b.Y, a.Z + a.Rise * b.Z, a.Rise * b.Rise);
  }
  public static class Moves
  {
    public static Point3d TransformBy(this Point3d at, Matrix3d by) => new(at.X + by.X, at.Y + by.Y, by.Z + by.Rise * at.Z);
  }
  public sealed class DBPoint : Autodesk.AutoCAD.DatabaseServices.Entity
  {
    public Point3d Position { get; init; }
  }
  public sealed class AttributeReference : DbObject
  {
    public string Tag { get; init; } = "";
    public string TextString { get; init; } = "";
  }
  public sealed class BlockReference : Autodesk.AutoCAD.DatabaseServices.Entity
  {
    public Point3d Position { get; init; }
    public double ScaleZ { get; init; } = 1;
    public ObjectId BlockTableRecord { get; init; }
    public bool IsDynamicBlock => false;
    public ObjectId DynamicBlockTableRecord => ObjectId.Null;
    public List<ObjectId> AttributeCollection { get; } = new();
    public Matrix3d BlockTransform => new(Position.X, Position.Y, Position.Z, ScaleZ);
  }
  public static class SymbolUtilityServices
  {
    public static ObjectId GetBlockModelSpaceId(Database db) => db.Objects.First(o => o.Value is BlockTableRecord && o.Value.Name == "*Model_Space").Key;
  }
  public sealed class PointGroup : DbObject
  {
    public uint[] Numbers { get; init; } = Array.Empty<uint>();
    public uint[] GetPointNumbers() => Numbers;
    public bool IsOutOfDate { get; init; }
  }
  public sealed partial class CivilDocument
  {
    public List<ObjectId> PointGroups { get; } = new();
  }

  internal static partial class Cases
  {
    private static void AsBuilt(Recipes recipes)
    {
      var model = recipes.Create("surfaces/as_built_check");
      var input = model.Inputs;
      long serial = 0x100;
      T Put<T>(Database db, ICollection<ObjectId> owner, T item) where T : DbObject
      {
        owner.Add(db.Add(serial++, item));
        return item;
      }
      BlockTableRecord Space(Database db)
      {
        var space = new BlockTableRecord { Name = "*Model_Space" };
        db.Add(serial++, space);
        return space;
      }
      // Design: 1 % rise along X at height 100, known for 0 <= X <= 100 only.
      var design = new TinSurface { Name = "Design", Elevations = (x, _) =>
        x is < 0 or > 100 ? throw new Autodesk.Civil.PointNotOnEntityException() : 100 + 0.01 * x };
      model.Database.Add(0x10, design);
      var axis = new Alignment { Name = "Axis", StartingStation = 1000, EndingStation = 1200, Origin = 1000 };
      model.Database.Add(0x11, axis);
      var space = Space(model.Database);
      void Point(double x, double y, double z, string layer = "ASBUILT") =>
        Put(model.Database, space.Records, new DBPoint { Position = new(x, y, z), Layer = layer });

      Check(!(bool)model.Read()["success"]!, "the design surface is required");
      input["designSurfaceHandle"] = "11";
      Check(((string?)model.Read()["error"])!.Contains("TIN"), "another object is refused");
      input["designSurfaceHandle"] = "10";
      input["groupBy"] = "station";
      Check(((string?)model.Read()["error"])!.Contains("alignmentHandle"), "stations need an alignment");
      input.Remove("groupBy");
      Check((string?)model.Read()["status"] == "nothingCompared", "no points is not a good result");

      Point(0, 1, 100.003); Point(10, 1, 100.115); Point(20, -1, 100.18); Point(60, 2, 100.61);
      Point(150, 0, 101.5); Point(30, 0, 0); Point(40, 0, 101.4); Point(50, 0, 100.5, "OTHER");
      input["layerFilter"] = "ASB*";
      var plain = model.Read();
      Check((string?)plain["status"] == "inspection" && (int?)plain["counts"]!["compared"] == 5 && (int?)plain["counts"]!["withoutHeight"] == 1 &&
        (int?)plain["counts"]!["outsideDesignSurface"] == 1 && plain["counts"]!["withinTolerance"] == null &&
        (double?)plain["rows"]![0]!["deviation"] == 1 && plain["rows"]![0]!["state"] == null, "statistics without tolerances");

      input["outlierLimit"] = 0.5;
      input["lowerTolerance"] = -0.01;
      input["upperTolerance"] = 0.01;
      var check = model.Read();
      var rows = check["rows"]!.AsArray();
      Check((string?)check["status"] == "findings" && (int?)check["counts"]!["compared"] == 4 && (int?)check["counts"]!["outliers"] == 1 &&
        (int?)check["counts"]!["above"] == 1 && (int?)check["counts"]!["below"] == 1 && (int?)check["counts"]!["withinTolerance"] == 2 &&
        (double?)check["counts"]!["withinPercent"] == 50, "a deviation at the limit is within, outliers stay apart");
      Check(rows.Count == 3 && (string?)rows[0]!["state"] == "outlier" && (string?)rows[1]!["state"] == "below" && (double?)rows[1]!["deviation"] == -0.02 &&
        (double?)rows[1]!["design"] == 100.2 && (string?)rows[2]!["state"] == "above", "largest deviations first");
      Check((double?)check["height"]!["mean"] == 0.002 && (double?)check["height"]!["max"] == 0.015 && (double?)check["height"]!["absolute95"] == 0.02,
        "statistics leave the outlier out");
      input["designShift"] = 0.01;
      Check((double?)model.Read()["height"]!["mean"] == -0.008, "design shift");
      input.Remove("designShift");
      input["view"] = "noDesign";
      Check((int?)model.Read()["rowTotal"] == 1, "points beside the surface can be listed");
      input["view"] = "all";
      input["limit"] = 2;
      input["rowOffset"] = 2;
      var page = model.Read();
      Check((int?)page["rowTotal"] == 5 && (int?)page["nextRowOffset"] == 4 && (string?)page["rows"]![1]!["state"] == "within", "pages");
      input["saveRows"] = true;
      Check((int?)model.Read()["saved"]!["rows"] == 5 && (string?)model.StoredRows![0]!["state"] == "outlier", "all rows saved");
      foreach (var key in new[] { "saveRows", "view", "limit", "rowOffset" }) input.Remove(key);

      // Stations, offsets and the plan position of an edge.
      input["alignmentHandle"] = "11";
      input["groupBy"] = "station";
      input["startStation"] = 1005.0;
      input["expectedOffset"] = 1.0;
      input["offsetTolerance"] = 0.5;
      input["sortBy"] = "station";
      var edge = model.Read();
      Check((int?)edge["counts"]!["outsideRange"] == 1 && (int?)edge["counts"]!["offsetOutOfTolerance"] == 2 && (int?)edge["groupCount"] == 2 &&
        (string?)edge["groups"]![0]!["group"] == "display-1000 - display-1050" && (int?)edge["groups"]![0]!["points"] == 2 &&
        (int?)edge["groups"]![1]!["offsetOutOfTolerance"] == 1, "station groups and range");
      Check((string?)edge["rows"]![1]!["state"] == "below+offset" && (double?)edge["rows"]![1]!["offsetDeviation"] == -2 &&
        (double?)edge["rows"]![1]!["rawStation"] == 1020, "both findings of a point in station order");
      foreach (var key in new[] { "alignmentHandle", "groupBy", "startStation", "expectedOffset", "offsetTolerance", "sortBy", "layerFilter", "outlierLimit" }) input.Remove(key);

      // A separate survey drawing: blocks with attributes, a point under a block, COGO points of a group.
      var survey = new Database { Filename = Path.ChangeExtension(Path.GetTempFileName(), ".dwg") };
      File.WriteAllText(survey.Filename, "");
      var other = Space(survey);
      var symbol = new BlockTableRecord { Name = "Mark" };
      survey.Add(serial++, symbol);
      var attached = new BlockTableRecord { Name = "Base", IsFromExternalReference = true };
      survey.Add(serial++, attached);
      void Block(double x, double y, string code, string height, string layer = "S")
      {
        var block = Put(survey, other.Records, new BlockReference { Position = new(x, y, 0), BlockTableRecord = symbol.ObjectId, Layer = layer });
        Put(survey, block.AttributeCollection, new AttributeReference { Tag = "CODE", TextString = code });
        Put(survey, block.AttributeCollection, new AttributeReference { Tag = "HEIGHT", TextString = height });
        Put(survey, block.AttributeCollection, new AttributeReference { Tag = "NO", TextString = "P" + x.ToString("0", System.Globalization.CultureInfo.InvariantCulture) });
      }
      Put(survey, other.Records, new DBPoint { Position = new(10, 0, 0), Layer = "S" });
      Block(10, 0, "EDGE", "100,12"); Block(20, 0, "EDGE", "100.205"); Block(30, 0, "K|?", "100.5"); Block(40, 0, "EDGE", "n/a");
      CivilDocument.Saved = new CivilDocument();
      void Cogo(uint number, double x, double z, string code) => Put(survey, CivilDocument.Saved!.CogoPoints,
        new CogoPoint { PointNumber = number, Easting = x, Northing = 5, Elevation = z, RawDescription = code });
      Cogo(1, 50, 100.5, "EDGE"); Cogo(2, 60, 100.65, "EDGE");
      Put(survey, CivilDocument.Saved.PointGroups, new PointGroup { Name = "Layer 1", Numbers = new uint[] { 2 }, IsOutOfDate = true });
      Database.Saved = survey;
      try
      {
        input["surveyDrawingPath"] = survey.Filename;
        input["codeAttributeTag"] = "code";
        input["elevationAttributeTag"] = "HEIGHT";
        input["nameAttributeTag"] = "NO";
        input["groupBy"] = "code";
        var all = model.Read();
        Check((string?)all["survey"]!["drawing"] == survey.Filename && (int?)all["survey"]!["duplicates"] == 1 && (int?)all["survey"]!["points"] == 6 &&
          (int?)all["counts"]!["compared"] == 5 && (int?)all["counts"]!["withoutHeight"] == 1, "attribute heights replace the bare point");
        Check((int?)all["groupCount"] == 2 && (string?)all["groups"]![1]!["group"] == "K|?" && (int?)all["groups"]![0]!["outOfTolerance"] == 2 &&
          (string?)all["rows"]![0]!["name"] == "P30", "groups by exact code, point names in the rows");
        input["codes"] = new[] { "EDGE" };
        input["pointGroupNames"] = new[] { "layer 1" };
        var some = model.Read();
        Check((int?)some["counts"]!["compared"] == 3 && (int?)some["counts"]!["above"] == 2 && ((string?)some["warnings"]![0])!.Contains("out of date"),
          "codes and point groups");
        input["pointGroupNames"] = new[] { "Layer 2" };
        Check((string?)model.Read()["available"]![0] == "Layer 1", "unknown point group");
        input.Remove("pointGroupNames");
        input["scanLimit"] = 3;
        Check((string?)model.Read()["status"] == "partial", "a cut reading is partial");
        input.Remove("scanLimit");
        var civil = CivilDocument.Saved;
        CivilDocument.Saved = null;
        Check((int?)model.Read()["counts"]!["compared"] == 2, "a plain AutoCAD survey has no COGO points");
        CivilDocument.Saved = civil;
        Put(survey, other.Records, new BlockReference { BlockTableRecord = attached.ObjectId });
        var missing = model.Read();
        Check((string?)missing["status"] == "partial" && ((string?)missing["warnings"]![0])!.Contains("Base"), "an attached drawing of the survey is reported");
      }
      finally
      {
        Database.Saved = null;
        CivilDocument.Saved = null;
        File.Delete(survey.Filename);
      }

      // Points inside an xref of the drawing.
      input.Clear();
      input["designSurfaceHandle"] = "10";
      input["layerFilter"] = "FIELD";
      var xref = new BlockTableRecord { Name = "Survey", IsFromExternalReference = true };
      model.Database.Add(serial++, xref);
      Put(model.Database, xref.Records, new DBPoint { Position = new(5, 0, 0.55), Layer = "Survey|FIELD" });
      Put(model.Database, space.Records, new BlockReference { BlockTableRecord = xref.ObjectId, Position = new(45, 0, 100) });
      var inXref = model.Read();
      Check((int?)inXref["counts"]!["compared"] == 1 && (double?)inXref["rows"]![0]!["deviation"] == 0.05 &&
        ((string?)inXref["rows"]![0]!["source"])!.StartsWith("Survey:"), "xref points are moved with the xref");
      // Written heights inside the xref move with it; a flat point stays without a height, however high the xref lies.
      model.Database.Add(serial++, symbol = new BlockTableRecord { Name = "Mark" });
      var mark = Put(model.Database, xref.Records, new BlockReference { Position = new(6, 0, 0), BlockTableRecord = symbol.ObjectId, Layer = "Survey|FIELD" });
      Put(model.Database, mark.AttributeCollection, new AttributeReference { Tag = "HEIGHT", TextString = "0,57" });
      Put(model.Database, xref.Records, new DBPoint { Position = new(7, 0, 0), Layer = "Survey|FIELD" });
      Check((int?)model.Read()["counts"]!["compared"] == 1 && (int?)model.Read()["counts"]!["withoutHeight"] == 2, "flat points of a raised xref");
      input["elevationAttributeTag"] = "HEIGHT";
      var written = model.Read();
      Check((int?)written["counts"]!["compared"] == 1 && (double?)written["rows"]![0]!["measured"] == 100.57 && written["warnings"]!.AsArray().Count == 0,
        "a written height moves with the xref: " + written.ToJsonString());
      Put(model.Database, space.Records, new BlockReference { BlockTableRecord = xref.ObjectId, Position = new(20, 0, 100), ScaleZ = 0.001 });
      Check(((string?)model.Read()["warnings"]![0])!.Contains("vertical scale: Survey"), "a scaled xref is reported");
      space.Records.RemoveAt(space.Records.Count - 1);
      input.Remove("elevationAttributeTag");

      // A bare point with a height comes before the COGO point on the same spot.
      void Pair(uint number, double x, double height, string code)
      {
        Point(x, 0, 100 + 0.01 * x, "FIELD");
        Put(model.Database, model.CivilDoc.CogoPoints, new CogoPoint { PointNumber = number, Easting = x, Northing = 0, Elevation = height, RawDescription = code, Layer = "FIELD" });
      }
      Pair(7, 70, 100.7, "EDGE");
      Pair(8, 80, 100.9, "TOP");
      input["groupBy"] = "code";
      input["view"] = "all";
      var paired = model.Read();
      var pairs = paired["rows"]!.AsArray().ToDictionary(r => (double)r!["x"]!, r => (string?)r!["name"] + "/" + (string?)r!["code"]);
      Check(pairs[70] == "7/EDGE" && pairs[80] == "/" && (int?)paired["survey"]!["duplicates"] == 2 &&
        paired["groups"]!.AsArray().Count(g => (string?)g!["group"] == "EDGE") == 1 && ((string?)paired["warnings"]![0])!.StartsWith("1 spots"),
        "name and code of the second object, unless its height is another: " + paired.ToJsonString());
      input.Remove("groupBy");
      xref.XrefStatus = XrefStatus.Unloaded;
      var unloaded = model.Read();
      Check((string?)unloaded["status"] == "partial" && ((string?)unloaded["warnings"]![0])!.Contains("not read: Survey"), "an unloaded xref makes the reading partial");
      xref.XrefStatus = XrefStatus.Resolved;
      // The fifth level is not read, and the result says so.
      var parent = xref;
      foreach (var level in new[] { "L2", "L3", "L4", "L5" })
      {
        var child = new BlockTableRecord { Name = level, IsFromExternalReference = true };
        model.Database.Add(serial++, child);
        Put(model.Database, parent.Records, new BlockReference { BlockTableRecord = child.ObjectId });
        if (level == "L4") Check((string?)model.Read()["status"] != "partial", "four levels are read");
        parent = child;
      }
      Check(((string?)model.Read()["warnings"]![0])!.Contains("not read: L5"), "an xref below the fourth level is reported");
      design.IsOutOfDate = true;
      Check(((string?)model.Read()["warnings"]![0])!.Contains("out of date"), "outdated design surface");
      Check(model.Transaction.WriteOpens == 0, "nothing opened for write");
      Console.WriteLine("PASS as-built points against a design surface: tolerances, outliers, codes, stations, offsets, xrefs and a separate survey file");
    }
  }
}
