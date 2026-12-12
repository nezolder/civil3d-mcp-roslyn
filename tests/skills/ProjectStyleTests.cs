using Autodesk.Civil.DatabaseServices.Styles;

namespace Autodesk.AutoCAD.ApplicationServices
{
  public static class Application
  {
    public static object GetSystemVariable(string name) =>
      name == "DBMOD" ? 4 : throw new InvalidOperationException(name);
  }
}

namespace RecipeFixtures
{
  public sealed partial class CivilDocument
  {
    public CivilDocument LabelSetStyles => this;
    public readonly List<ObjectId> AlignmentStyles = new(), AlignmentLabelSetStyles = new(),
      ProfileStyles = new(), ProfileLabelSetStyles = new(), ProfileViewStyles = new(),
      ProfileViewBandSetStyles = new(), AssemblyStyles = new(), CorridorStyles = new(),
      SampleLineStyles = new(), SectionStyles = new(), SectionViewStyles = new(),
      SectionViewBandSetStyles = new(), GroupPlotStyles = new(), SurfaceStyles = new(),
      PartsListSet = new(), SuperelevationViewStyles = new();
  }

  internal static partial class Cases
  {
    private static void ProjectStyles(Recipes recipes)
    {
      var model = recipes.Create("workflows/road_design_readiness");
      var input = model.Inputs;
      var doc = model.CivilDoc;
      long serial = 10;
      void Add(List<ObjectId> family, params string[] names)
      {
        foreach (var name in names) family.Add(model.Database.Add(serial++, new StyleBase { Name = name }));
      }

      var empty = model.Read();
      Check(empty["groups"]!.AsObject().Count == 17 && empty["overallReady"] == null &&
        (int?)empty["dbmod"] == 4 && (string?)empty["mode"] == "inventory", "empty active drawing stays neutral");
      model.DrawingFile = "template.dwt";
      Add(doc.AlignmentStyles, "軸", "i", "İ", "I", "ı", "I|A");
      Add(doc.AlignmentLabelSetStyles, "ívek");
      Add(doc.ProfileStyles, "I", "Ív");
      Add(doc.ProfileLabelSetStyles, "平面");
      Add(doc.ProfileViewStyles, "長断");
      Add(doc.ProfileViewBandSetStyles, "A α");
      Add(doc.SectionViewBandSetStyles, "B");
      Add(doc.GroupPlotStyles, "B");
      input["families"] = new[] { "alignment", "alignment" };
      input["limit"] = 2;
      var inventory = model.Read();
      var a = inventory["groups"]!["alignment"]!;
      Check(inventory["dbmod"] == null && (string?)inventory["storage"] == "saved" &&
        (bool)inventory["complete"]! && inventory["groups"]!.AsObject().Count == 1 &&
        (int?)a["total"] == 6 && (int?)a["nextOffset"] == 2 && (string?)a["sample"]![0] == "I" &&
        (string?)a["sample"]![1] == "I|A", "saved style names preserve case, delimiters and ordinal order");
      input["rowOffset"] = 4;
      input["requiredStyles"] = new[] { ("alignment", "I"), ("profile", "Ív"), ("profile", "Ív") };
      var match = model.Read();
      Check((bool)match["overallReady"]! && (int?)match["groups"]!["profile"]!["required"] == 1 &&
        match["groups"]!["alignment"]!["nextOffset"] == null &&
        (string?)match["groups"]!["alignment"]!["sample"]![1] == "軸", "requirements check beyond the page");
      input["requiredStyles"] = new[] { ("alignment", "ívek"), ("profile", "i"), ("profile", "I\u0301v") };
      var different = model.Read();
      Check(!(bool)different["overallReady"]! && different["groups"]!["profile"]!["missing"]!.AsArray().Count == 2 &&
        (string?)different["groups"]!["alignment"]!["missing"]![0] == "ívek", "family, case and normalization are exact");
      input["families"] = new[] { "bad" };
      Check(!(bool)model.Read()["success"]!, "unknown family rejected");
      input.Clear();

      foreach (var preset in new[] { "HU", "MT_2025" })
      {
        input["preset"] = preset;
        if (preset == "MT_2025") input["families"] = new[] { "profile" };
        Check(!(bool)model.Read()["success"]!, "unrecognized or mixed preset rejected");
      }
      input.Remove("families");
      Check(!(bool)model.Read()["overallReady"]!, "explicit historical preset can fail");
      Add(doc.AlignmentStyles, "Tervező");
      Add(doc.ProfileStyles, "Terep", "Tervező");
      Add(doc.ProfileViewStyles, "Út");
      Add(doc.AssemblyStyles, "Szabványos");
      Add(doc.CodeSetStyles, "Nyomterv tervező", "Nyomterv KSZ nyomtatás");
      Add(doc.SampleLineStyles, "Út mintavonal");
      Add(doc.SectionStyles, "Meglévő terep", "Tervezett pálya");
      Add(doc.SectionViewStyles, "Út keresztszelvény rajz");
      Add(doc.SurfaceStyles, "Szabványos");
      Add(doc.PartsListSet, "Szabványos");
      Add(doc.SuperelevationViewStyles, "abc");
      Check(!(bool)model.Read()["overallReady"]!, "empty required corridor family");
      Add(doc.CorridorStyles, "abc");
      var baseline = model.Read();
      Check((bool)baseline["overallReady"]! && baseline["groups"]!.AsObject().Count == 12, "historical 12-family baseline");
      input.Clear();

      doc.GroupPlotStyles.Add(ObjectId.Null);
      doc.GroupPlotStyles.Add(model.Database.Add(serial++, new DbObject()));
      input["requiredStyles"] = new[] { ("groupPlot", "A") };
      var partial = model.Read();
      var problem = partial["groups"]!["groupPlot"]!;
      Check(!(bool)partial["complete"]! && partial["overallReady"] == null && problem["missing"] == null &&
        problem["total"] == null && (int?)problem["errors"] == 2 && (string?)problem["unresolved"]![0] == "A",
        "unreadable entries do not prove absence");
      input["requiredStyles"] = new[] { ("groupPlot", "A"), ("assembly", "A") };
      Check(!(bool)model.Read()["overallReady"]!, "known missing name fails even with a separate unknown");
      input["requiredStyles"] = new[] { ("groupPlot", "B") };
      Check((bool)model.Read()["overallReady"]!, "observed presence survives unrelated errors");
      input["requiredStyles"] = new[] { ("sectionViewBandSet", "B") };
      Check((bool)model.Read()["complete"]!, "unrequested families are not scanned");
      Check(model.Transaction.WriteOpens == 0, "inventory never opens styles for write");
      Console.WriteLine("PASS 17 drawing/template style families, exact optional standards, pages, unresolved reads and explicit MT_2025");
    }
  }
}
