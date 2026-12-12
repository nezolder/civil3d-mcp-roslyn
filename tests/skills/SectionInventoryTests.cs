using Autodesk.Civil.DatabaseServices;

namespace RecipeFixtures;

internal static partial class Cases
{
  private static void SectionInventory(Recipes recipes)
  {
    var model = recipes.Create("sections/section_inventory");
    var db = model.Database;
    var doc = model.CivilDoc;
    var first = new Alignment { Name = "Main" };
    var second = new Alignment { Name = "Branch" };
    doc.Alignments.Add(db.Add(0x10, first));
    doc.Alignments.Add(db.Add(0x20, second));
    // Group names repeat across alignments. Only the last group has views.
    SampleLine? missing = null;
    for (var i = 0; i < 51; i++)
    {
      var axis = i < 50 ? first : second;
      var group = new SampleLineGroup { Name = "Group " + (i % 50), ParentAlignmentId = axis.ObjectId };
      axis.Groups.Add(db.Add(0x30 + i, group));
      if (i == 50) group.SectionViewGroups.Add(new());
      for (var j = 0; j < 5; j++)
      {
        var line = new SampleLine(10 * j + 0.000000000123) { Name = "Line " + j };
        if (i == 50 && j == 4) { line.Views.Add(default); line.Sections.Add(default); }
        if (i == 0 && j == 2) missing = line;
        group.Lines.Add(db.Add(0x100 + i * 5 + j, line));
      }
    }
    var page = model.Read();
    Check((int?)page["groupTotal"] == 51 && (int?)page["total"] == 255 &&
      (int?)page["nextGroupOffset"] == 50 && (int?)page["nextLineOffset"] == 200,
      "both inventory pages can continue");
    var p = model.Inputs;
    p["groupOffset"] = 50;
    p["limit"] = 0;
    missing!.IsErased = true;
    page = model.Read();
    Check((int?)page["returned"] == 0 && page["nextLineOffset"] == null &&
      (int?)page["groupsReturned"] == 1 && (string?)page["groups"]?[0]?["handle"] == "62" &&
      (string?)page["groups"]?[0]?["alignmentHandle"] == "20" &&
      (int?)page["groups"]?[0]?["sectionViewGroupCount"] == 1,
      "group-only scope does not open any lines");
    p.Clear();
    p["groupLimit"] = 0;
    p["lineOffset"] = 249;
    p["limit"] = 2;
    page = model.Read();
    Check((int?)page["nextLineOffset"] == 251 &&
      (string?)page["sampleLines"]?[0]?["groupHandle"] == "61" &&
      (string?)page["sampleLines"]?[1]?["groupHandle"] == "62", "line page spans group and axis boundaries");
    p.Clear();
    p["alignmentHandle"] = "20";
    p["groupHandle"] = "62";
    p["lineOffset"] = 4;
    page = model.Read();
    var last = page["sampleLines"]?[0];
    Check((int?)page["total"] == 5 && (int?)page["groupTotal"] == 1 && page["nextLineOffset"] == null &&
      (string?)last?["stationKey"] == "40.000000000123" && (int?)last?["sectionCount"] == 1 &&
      (int?)last?["sectionViewCount"] == 1 && (string?)last?["alignmentHandle"] == "20",
      "check last group at exact raw station");
    p["alignmentName"] = "Main";
    Check((string?)model.Read()["status"] == "noMatch", "filters must agree");
    p.Clear();
    p["limit"] = 5;
    page = model.Read();
    Check((int?)page["lineErrors"] == 1 && (string?)page["sampleLines"]?[2]?["status"] == "readError" &&
      page["sampleLines"]?[2]?["sectionCount"] == null && (int?)page["nextLineOffset"] == 5,
      "missing line is an unknown row and retains its position");
    p["groupHandle"] = "xx";
    Check((bool?)model.Read()["success"] == false, "invalid handle cannot broaden the inventory");
    p.Clear();
    p["lineOffset"] = -1;
    Check((bool?)model.Read()["success"] == false && model.Transaction.WriteOpens == 0, "offset and read-only inventory");
    Console.WriteLine("PASS 51 groups and 255 lines, exact scoped keys, separate pages and missing lines");
  }
}
