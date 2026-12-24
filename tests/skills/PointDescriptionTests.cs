namespace RecipeFixtures;

public sealed class CogoPoint : DbObject
{
  public uint PointNumber { get; set; }
  public string Layer { get; set; } = "0";
  public string PointName { get; set; } = "";
  public double Easting { get; set; }
  public double Northing { get; set; }
  public double Elevation { get; set; }
  public string RawDescription { get; set; } = "";
  public string FullDescription { get; private set; } = "";
  // Only test dispatch and raw/full separation. The host resolves actual keys.
  public void ApplyDescriptionKeys() => FullDescription = "expanded";
}

public sealed class PointList : List<ObjectId>
{
  public Database Database { get; set; } = null!;
  public ObjectId Add(Point3d p, bool _)
  {
    var id = Database.Add(0x30 + Count, new CogoPoint {
      PointNumber = (uint)Count + 1, Easting = p.X, Northing = p.Y, Elevation = p.Z
    });
    base.Add(id);
    return id;
  }
}

public sealed partial class CivilDocument
{
  public PointList CogoPoints { get; } = new();
}

internal static partial class Cases
{
  private static void PointDescriptions(Recipes recipes)
  {
    var raw = new[] { "天", "K|?", "k|?", "K|?", " K|? ", "", "K|? 30" };
    var create = recipes.Create("points/create_cogo_points");
    create.CivilDoc.CogoPoints.Database = create.Database;
    create.Inputs["points"] = raw.Select((code, index) => ((double)index, 20d, 30d, code)).ToArray();
    var plain = create.Read();
    Check((int?)plain["descriptionKeyCalls"] == 0 && (string?)plain["created"]![0]!["rawDescription"] == "天",
      "description processing is opt-in");
    create.Inputs["applyDescriptionKeys"] = true;
    var keys = create.Read();
    Check((int?)keys["descriptionKeyCalls"] == 6 && (string?)keys["created"]![2]!["fullDescription"] == "expanded"
      && (string?)keys["created"]![5]!["fullDescription"] == "", "explicit call on each nonblank description");

    var list = recipes.Create("points/list_cogo_points");
    foreach (var id in create.CivilDoc.CogoPoints.Skip(raw.Length))
    {
      list.CivilDoc.CogoPoints.Add(id);
      list.Database.Objects.Add(id, create.Database.Objects[id]);
    }
    var input = list.Inputs;
    input["view"] = "codes";
    input["limit"] = 2;
    var first = list.Read();
    Check((int?)first["unique"] == 5 && (int?)first["withoutCode"] == 1 && (int?)first["matched"] == 6
      && (int?)first["nextOffset"] == 2 && (string?)first["rows"]![0]!["code"] == "K|?"
      && (int?)first["rows"]![0]!["count"] == 2 && (string?)first["rows"]![1]!["code"] == " K|? ",
      "raw codes keep literal punctuation, spaces, case and trailing parameters");
    input["rowOffset"] = 4;
    var tail = list.Read();
    Check((int?)tail["count"] == 1 && tail["nextOffset"] == null && (string?)tail["rows"]![0]!["code"] == "天",
      "last inventory page");
    input.Clear();
    input["codes"] = new[] { "K|?" };
    input["limit"] = 1;
    var page = list.Read();
    Check((int?)page["nextOffset"] == 1 && (string?)page["points"]![0]!["handle"] == (string?)first["rows"]![0]!["exampleHandle"]
      && (string?)page["points"]![0]!["fullDescription"] == "expanded", "filter exact raw value independently of full description");
    input["rowOffset"] = 1;
    page = list.Read();
    Check(page["nextOffset"] == null && (double?)page["points"]![0]!["easting"] == 3, "filtered detail pages");
    input.Remove("codes");
    Check((double?)list.Read()["points"]![0]!["easting"] == 1, "unfiltered detail page");
    input["codes"] = new[] { " " };
    Check((bool?)list.Read()["success"] == false && list.Transaction.WriteOpens == 0, "blank code selection refused");
    Console.WriteLine("PASS COGO raw description counts, point detail pages and explicit description key dispatch");
  }
}
