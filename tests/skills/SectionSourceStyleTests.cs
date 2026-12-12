using Autodesk.Civil.DatabaseServices.Styles;

namespace RecipeFixtures;

public sealed class NamedStyleIds : List<ObjectId>
{
  public readonly Dictionary<string, ObjectId> Names = new(StringComparer.Ordinal);
  public ObjectId this[string name] => Names[name];
}

public enum SectionSourceType { TinSurface, Grading, Corridor, CorridorSurface, PipeNetwork, Material, GridSurface }

public sealed class SectionSource(ObjectId id, SectionSourceType type)
{
  public ObjectId SourceId => id;
  public SectionSourceType SourceType => type;
  public string SourceName => "Shared";
  public bool IsSampled { get; set; }
  public bool IgnoreStyle { get; set; }
  private ObjectId _style;
  public ObjectId StyleId
  {
    get => _style;
    set
    {
      if (!IsSampled || type is SectionSourceType.PipeNetwork or SectionSourceType.Grading)
        throw new InvalidOperationException("Unsupported assignment");
      if (!IgnoreStyle) _style = value;
    }
  }
}

public sealed partial class SampleLineGroup
{
  public List<SectionSource> Sources { get; } = new();
  private bool _canAccessSources;
  public new void UpgradeOpen() => _canAccessSources = true;
  public List<SectionSource> GetSectionSources() => _canAccessSources ? Sources : throw new InvalidOperationException("Not open for write");
}

internal static partial class Cases
{
  private static void SectionSources(Recipes recipes)
  {
    var create = recipes.Create("sections/create_sample_lines", code =>
    {
      // Run the deployed source selection and assignment blocks on an existing group.
      string Slice(string start, string end)
      {
        var i = code.IndexOf(start, StringComparison.Ordinal);
        return code[i..code.IndexOf(end, i, StringComparison.Ordinal)];
      }
      return """
        var sampledSources = Input("sampledSources", Array.Empty<(string handle, string sectionStyleName)>());
        var group = Input("group", new SampleLineGroup());
        """ + "\n" + Slice("ObjectId? ResolveId(", "var alignmentId =") + Slice("var wanted =", "var groupCreated =")
        + "group.UpgradeOpen();\n" + Slice("var all = new List<SectionSource>();", "var created =")
        + "return new { success = true };";
    });
    var update = recipes.Create("sections/set_sample_line_group_sources");
    foreach (var model in new[] { create, update })
    {
      var group = new SampleLineGroup();
      model.Database.Add(0x10, group);
      var parameter = model == create ? "sampledSources" : "sources";
      if (model == create) model.Inputs["group"] = group;
      else model.Inputs["sampleLineGroupHandle"] = "10";
      SectionSource Add(long id, SectionSourceType type)
      {
        var source = new SectionSource(model.Database.Add(id, new DbObject()), type);
        group.Sources.Add(source);
        return source;
      }
      var corridor = Add(0xA1, SectionSourceType.Corridor);
      var surface = Add(0xB1, SectionSourceType.CorridorSurface);
      var tin = Add(0xB2, SectionSourceType.TinSurface);
      var pipe = Add(0xC1, SectionSourceType.PipeNetwork);
      var grading = Add(0xC2, SectionSourceType.Grading);
      var codes = model.CivilDoc.CodeSetStyles.Names;
      var sections = model.CivilDoc.SectionStyles.Names;
      const string same = "舗装 β";
      codes[same] = model.Database.Add(0x71, new StyleBase { Name = same });
      sections[same] = model.Database.Add(0x72, new StyleBase { Name = same });
      sections["Seul"] = model.Database.Add(0x73, new StyleBase { Name = "Seul" });
      bool Sample(params (string, string)[] selected)
      {
        model.Inputs[parameter] = selected;
        return (bool)model.Read()["success"]!;
      }
      Check(!Sample(("A1","Seul")), "reject section style as corridor code set");
      Check(!Sample(("A1",same),("00a1",same)), "duplicate numeric source handle");
      Check(!Sample(("B1",same),("C1",same)) && !Sample(("C2",same)), "no source style for pipes or grading");
      group.Sources.Add(new SectionSource(corridor.SourceId, SectionSourceType.CorridorSurface));
      Check(!Sample(("A1",same)), "ambiguous source identity");
      group.Sources.RemoveAt(group.Sources.Count - 1);
      Check(!group.Sources.Any(s => s.IsSampled), "all source checks precede sampling");
      Check(Sample(("A1",same),("B1",same),("B2","Seul"),("C1",""),("C2","")), "valid source plan");
      Check(corridor.StyleId == codes[same] && surface.StyleId == sections[same] &&
        tin.StyleId == sections["Seul"] && pipe.StyleId.IsNull && grading.StyleId.IsNull,
        "distinct styles for corridor, its surface and terrain");
      if (model == update)
      {
        model.Inputs["sampled"] = false;
        Check(Sample(("C1","ignored"),("A1","ignored")) && !pipe.IsSampled && !corridor.IsSampled &&
          corridor.StyleId == codes[same], "switch off without style lookup or mutation");
        model.Inputs["sampled"] = true;
      }
      tin.IgnoreStyle = true;
      bool refused = false;
      try { Sample(("B2",same)); }
      catch (InvalidOperationException ex) when (ex.Message.Contains("did not retain")) { refused = true; }
      Check(refused, "unexpected style readback aborts write");
    }
    Console.WriteLine("PASS both sampling recipes distinguish same-named section and code set styles and check sampling readback");
  }
}
