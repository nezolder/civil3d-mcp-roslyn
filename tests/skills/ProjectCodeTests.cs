using System.Text.Json.Nodes;
using Autodesk.Civil.DatabaseServices;
using Autodesk.Civil.DatabaseServices.Styles;
using static Autodesk.Civil.DatabaseServices.Styles.SubassemblySubentityStyleType;
using static Autodesk.Civil.DatabaseServices.Styles.CodeSetStyleItemType;

namespace RecipeFixtures;

internal static partial class Cases
{
  private const string InventoryRecipe = "corridors/corridor_code_inventory";
  private const string Shared = "Út/道 — θ";
  private const string Edge = " B-ή,右 ";

  private static void ProjectCodes(Recipes recipes)
  {
    StyleCodes(recipes);
    DefinitionCodes(recipes);
    BuiltCodes(recipes);
    ShapeBoundaries();
    RenameCodes(recipes);
    ExactFilters(recipes);
    Console.WriteLine("PASS project codes across surface definitions, layout, built geometry, three namespaces and exact filters");
  }

  private static void StyleCodes(Recipes recipes)
  {
    var model = recipes.Create("corridors/code_set_style_inventory");
    var input = model.Inputs;
    Check((int?)model.Read()["total"] == 0, "blank drawing can have no code set styles");
    var style = new CodeSetStyle { Name = "記号 / θ", Items = {
      new(MarkerType, NormalItemType, Shared), new(LinkType, NormalItemType, Shared),
      new(ShapeType, NormalItemType, Shared), new(LinkType, NormalItemType, Edge, "és", "χ"),
      new(LinkType, DefaultItemType, Shared), new(LinkType, NoCodeItemType, Shared),
    } };
    model.CivilDoc.CodeSetStyles.Add(model.Database.Add(0x1af, style));
    var other = model.Database.Add(0xFB, new DbObject());
    var list = model.Read();
    Check((string?)list["view"] == "styles" && (string?)list["rows"]![0]![0] == "1AF" &&
      (string?)list["rows"]![0]![1] == "記号 / θ" && (string?)list["coverage"] == "complete", "template only");
    model.CivilDoc.CodeSetStyles.Add(other);
    Check((string?)model.Read()["coverage"] == "partial", "unreadable list entries have partial coverage");
    input["kind"] = "link";
    Check(!(bool)model.Read()["success"]!, "item filters need a style");
    foreach (var handle in new[] { "fb", "ac", "wrong" })
    {
      input["styleHandle"] = handle;
      Check(!(bool)model.Read()["success"]!, "wrong type, absent or invalid style handle");
    }
    input["styleHandle"] = "1af";
    var result = model.Read();
    Check((string?)result["coverage"] == "visibleOnly" && (string?)result["selector"] == "LinkType" &&
      result["visibleKinds"]!.AsArray().Count == 3 && (int?)result["total"] == 4 &&
      (string?)result["rows"]![1]![3] == "és" && (string?)result["rows"]![1]![4] == "χ" &&
      result["rows"]![2]![1] == null && result["rows"]![3]![1] == null,
      "default and uncoded display rules are separate from typed names");
    input["codes"] = new[] { Shared, Edge.Trim() };
    Check((int?)model.Read()["total"] == 1, "exact style labels only");
    input.Remove("kind");
    input["rowOffset"] = 1;
    input["limit"] = 1;
    var page = model.Read();
    Check((int?)page["total"] == 3 && (int?)page["nextRowOffset"] == 2 &&
      (string?)page["rows"]![0]![0] == "link" && !(bool)page["rowsComplete"]!, "paged per-item style types");
    input["kind"] = "shape";
    style.Items.RemoveAll(item => item.StyleType != LinkType);
    var hidden = model.Read();
    Check((int?)hidden["total"] == 0 && (string?)hidden["coverage"] == "visibleOnly" &&
      hidden["visibleKinds"]!.AsArray().Count == 1 && model.Transaction.WriteOpens == 0,
      "partial selector visibility in a drawing with no corridors, never open for write");
  }

  private static void DefinitionCodes(Recipes recipes)
  {
    var model = recipes.Create(InventoryRecipe);
    var input = model.Inputs;
    Check((bool?)model.Read()["success"] == false, "do not guess a drawing object");
    var corridor = AddCorridor(model);
    corridor.PointLabels = [Shared, "A", "a", " A", Shared, "e\u0301", "é"];
    corridor.LinkLabels = [Shared, "__proto__", "a,b", "a", "b"];
    corridor.ShapeLabels = [Shared, "a", "Граница"];
    corridor.CorridorSurfaces.Add(new("Design", ObjectId.Null)
    {
      LinkLabels = [Shared, "defined only here"], FeatureLabels = ["A"], PointLabels = ["A", "a"]
    });
    corridor.CorridorSurfaces.Add(new("Lower", new ObjectId(new Handle(0x1af))) { LinkLabels = [Shared], IsBuild = false });
    var data = model.Read();
    var rows = data["rows"]!.AsArray();
    Check((string?)data["view"] == "catalog" && (int?)data["total"] == 15 &&
      (string?)data["coverage"] == "complete", "native codes are separate from physical observations");
    Check(rows.Count(row => (string?)row![1] == Shared) == 3 && rows.Count(row => (string?)row![0] == "point") == 6,
      "exact ordinal spelling within each of three independent namespaces");
    JsonNode Entry(string type, string code) => rows.Single(r => (string?)r![0] == type && (string?)r[1] == code)!;
    Check(Entry("link", Shared)[3]!.ToJsonString() == "[0,1]" && Entry("point", Shared)[3]!.AsArray().Count == 0 &&
      Entry("point", "A")[3]!.ToJsonString() == "[0]" && Entry("point", "A")[4]!.ToJsonString() == "[0]" &&
      Entry("point", "a")[4]!.AsArray().Count == 0 && !(bool)Entry("link", "defined only here")[2]! &&
      (string?)data["surfaces"]![1]!["surfaceHandle"] == "1AF" && !(bool)data["surfaces"]![1]!["isBuild"]!,
      "surface associations retain their type and distinguish undeclared references");
    input["limit"] = 3;
    input["rowOffset"] = 12;
    var last = model.Read();
    Check(last["nextRowOffset"] == null && (bool?)last["rowsComplete"] == false &&
      JsonNode.DeepEquals(last["rows"]![0], rows[12]) && last["surfaces"]!.AsArray().Count == 0, "deterministic last code page");
    input.Remove("rowOffset");
    input["codes"] = new[] { "a" };
    input["kind"] = "link";
    corridor.ShapeCodeError = new InvalidOperationException("Bad source");
    data = model.Read();
    Check((int?)data["total"] == 1 && (string?)data["rows"]![0]![1] == "a" && (int?)data["issueCount"] == 0,
      "kind selection does not read other namespaces");
    input.Remove("kind");
    data = model.Read();
    Check((int?)data["total"] == 2 && (string?)data["coverage"] == "partial" && (int?)data["issueCount"] == 1,
      "source failure is not proof of an absent label");
    corridor.ShapeCodeError = new OperationCanceledException();
    try { model.Read(); throw new InvalidOperationException("Catalog swallowed cancellation."); }
    catch (OperationCanceledException) { }
    input["assemblyHandle"] = "32";
    Check((bool?)model.Read()["success"] == false, "reject competing sources");
    input.Clear();
    var main = new Subassembly { Name = "Primary", Points = { new(Shared, "A", "A"), new() },
      Links = { new(Shared) }, Shapes = { new(Shared, "Σ") } };
    var part = model.Database.Add(0x20, main);
    var other = model.Database.Add(0x21, new Subassembly { Name = "Spur", Points = { new(Edge) } });
    var assembly = new Assembly { Name = "Layout", Groups = { new("First", [part]) } };
    assembly.OffsetAssemblies.Add(new OffsetAssembly { Groups = { new("Side", [other]) } });
    model.Database.Add(0x32, assembly);
    input["assemblyHandle"] = "32";
    data = model.Read();
    Check((string?)data["view"] == "layout" && (int?)data["total"] == 5 && (int?)data["partsRead"] == 2
      && (bool?)data["parts"]![1]!["offset"] == true && data["rows"]![0]![1]!.AsArray().Count == 2
      && data["rows"]![1]![1]!.AsArray().Count == 0, "offset assembly and uncoded layout item, no corridor required");
    input["rowOffset"] = 4;
    var end = model.Read();
    Check((int?)end["total"] == 5 && end["parts"]!.AsArray().Count == 1 && (int?)end["rows"]![0]![2] == 0 &&
      (string?)end["parts"]![0]!["handle"] == "21", "layout index follows a small page without unrelated parts");
    input.Remove("rowOffset");
    input["subassemblyHandle"] = "021";
    input["codes"] = new[] { Edge };
    data = model.Read();
    Check((int?)data["total"] == 1 && (string?)data["rows"]![0]![1]![0] == Edge && model.Transaction.WriteOpens == 0,
      "read-only layout filter preserves whitespace, punctuation and non-Latin text");
    input["stations"] = new[] { 1d };
    Check((bool?)model.Read()["success"] == false, "layout cannot assert built station use");
  }

  private static void BuiltCodes(Recipes recipes)
  {
    var model = recipes.Create(InventoryRecipe);
    var input = model.Inputs;
    var corridor = AddCorridor(model);
    var assembly = model.Database.Add(0x32, new Assembly());
    var partId = model.Database.Add(0x35, new Subassembly());
    var baseline = new Baseline { Built = [10, 20, 30, 40, 50, 60, 70] };
    var first = new BaselineRegion { EndStation = 30, AssemblyId = assembly };
    var next = new BaselineRegion { StartStation = 30, NeedsProcessing = false, AssemblyId = assembly };
    first.AppliedAssemblies.Values.AddRange([10, 20, 30]);
    next.AppliedAssemblies.Values.AddRange([30, 40, 50, 60, 70]);
    baseline.BaselineRegions.AddRange([first, next]);
    corridor.Baselines.AddRange([new(), baseline]);
    input["view"] = "built";
    Check(model.Read()["baselineChoices"]!.AsArray().Count == 2, "same names need baseline identity");
    input["baselineGuid"] = baseline.BaselineGuid.ToString();
    foreach (var station in baseline.Built)
    {
      var built = new AppliedAssembly { AssemblyId = assembly };
      var strip = new AppliedSubassembly { SubassemblyId = partId };
      strip.Points.AddRange([new(0, 0, Shared), new(-3, -0.06, Edge), new(-3, -0.26)]);
      var surface = new CalculatedLink(station == 20 ? "u" : Shared,
        station == 20 ? strip.Points[0] : strip.Points[1], station == 20 ? strip.Points[1] : strip.Points[0]);
      surface.CorridorCodes.Add(station == 20 ? Shared : "u");
      strip.Links.Add(surface);
      strip.Links.Add(new("", strip.Points[1], strip.Points[2]));
      strip.Shapes.Add(new(station == 20 ? 0.5 : 0.6, Shared, "A,B")
        { CalculatedLinks = { surface, strip.Links[1] } });
      if (station == 20) strip.Shapes.Add(new(0.7, "A,B", Shared) { CalculatedLinks = { surface, strip.Links[1] } });
      if (station == 50) strip.Shapes.Add(new(double.NaN, "bad"));
      if (station == 60) strip.Shapes.Add(new(1, "A", "B", Shared) { CalculatedLinks = { surface, strip.Links[1] } });
      built.Subs.Add(strip);
      baseline.Applied[station] = station == 70 ? null : built;
    }
    input["stations"] = new[] { 20.0, 10.0, 20.0 };
    var result = model.Read();
    JsonNode One(JsonNode data, string kind) => data["rows"]!.AsArray().Single(r =>
      (string?)r![0] == kind && r[1]!.AsArray().Any(c => (string?)c == Shared))!;
    Check((int?)result["stationsRequested"] == 2 && (int?)result["duplicateRequests"] == 1 &&
      (int?)result["total"] == 6 && (int?)result["items"] == 13 && (int?)result["uncoded"] == 4 &&
      (string?)result["coverage"] == "complete" && (string?)result["contexts"]![0]!["subassemblyHandle"] == "35",
      "physical observations count once even with many labels or repeated station requests");
    var link = One(result, "link");
    Check((string?)link[3] == "left" && (int?)link[4] == 2 && (string?)link[7] == "10" && (string?)link[8] == "20"
      && (string?)link[10]!["firstPointCodes"]![0] == Shared && (string?)link[10]!["lastPointCodes"]![0] == Edge,
      "reversed endpoints with reversed tag order group identically on the left");
    var shape = One(result, "shape");
    Check((int?)shape[4] == 2 && (int?)shape[5] == 3 && (int?)shape[6] == 2 &&
      (double?)shape[10]!["area"]![0] == 0.5 && (double?)shape[10]!["area"]![1] == 0.7 &&
      (int?)shape[10]!["uncodedLinks"] == 1 && shape[10]!["boundaryCodes"]![1]!.AsArray().Any(c => (string?)c == Shared) &&
      (double?)shape[9]![0] == -3 && (double?)shape[9]![2] == -0.26, "range, multiplicity, area and actual boundary membership");
    input["kind"] = "shape";
    input["codes"] = new[] { Shared };
    input["stations"] = new[] { 20.0, 30, 40, 50, 60, 70, 70.00000000001 };
    input["limit"] = 1;
    input["maxStations"] = 3;
    result = model.Read();
    Check((int?)result["total"] == 3 && (int?)result["uncertainRegions"] == 1 &&
      (int?)result["rebuildDisabledStations"] == 1 && (int?)result["nextRowOffset"] == 1 &&
      (int?)result["nextStationOffset"] == 3 && (string?)result["coverage"] == "partial", "independent row and station pages");
    input["rowOffset"] = 1;
    result = model.Read();
    Check(result["contexts"]!.AsArray().Count == 1 && (int?)result["rows"]![0]![2] == 0 &&
      result["contexts"]![0]!["regionGuids"]!.AsArray().Count == 2 && result["contexts"]![0]!["rebuildEnabled"] == null,
      "context indices refer only to this page, preserve both regions at a boundary");
    input["stationOffset"] = 3;
    input.Remove("rowOffset");
    input.Remove("limit");
    input.Remove("codes");
    input.Remove("maxStations");
    result = model.Read();
    Check((int?)result["issueCount"] == 3 && (int?)result["stationsRead"] == 1 && (int?)result["items"] == 2 &&
      (int?)result["total"] == 2 && (string?)result["issues"]![1]!["reason"] == "noAssembly" &&
      (string?)result["issues"]![2]!["reason"] == "notBuilt", "late failure contributes no items, comma-separated names are not keys");
    input.Remove("stationOffset");
    input.Remove("stations");
    corridor.IsReferenceObject = true;
    corridor.IsReferenceStale = true;
    baseline.Built = null;
    input["kind"] = "point";
    input["codes"] = new[] { "never" };
    input["startStation"] = 20d;
    input["endStation"] = 50d;
    result = model.Read();
    Check((bool?)result["referenceStale"] == true && (int?)result["stationsWithoutMatch"] == 4 &&
      (int?)result["stationsRead"] == 4 && (int?)result["items"] == 0 && (string?)result["coverage"] == "complete" &&
      model.Transaction.WriteOpens == 0, "DREF, empty selection and stale data are distinct from an incomplete read");
  }

  // Every ordered pair names the same geometry. A label that identifies a
  // point and a shape also identifies the upper link. The other point's
  // label identifies the lower link. Name changes must not change a result.
  private static void RenameCodes(Recipes recipes)
  {
    string[] vocabulary = ["A", "a", " A", "A ", "é", "e\u0301", "I", "ı", "İ", "道", "كتف", "🛣️",
      "A,B", "a|b", "0", "Top", "Tető", "__proto__", "x\"\\y", "A\u00a0"];
    var trials = 0;
    foreach (var first in vocabulary)
    foreach (var last in vocabulary)
    {
      if (first == last) continue;
      trials++;
      var axis = new Baseline { Built = [25], BaselineRegions = { new() } };
      var strip = new AppliedSubassembly { SubassemblyId = new ObjectId(new Handle(0xAB)) };
      strip.Points.AddRange([new(0, 0, first), new(3, -0.06, last), new(3, -0.26), new(0, -0.2)]);
      strip.Links.Add(new(first, strip.Points[1], strip.Points[0]));
      strip.Links.Add(new(last, strip.Points[3], strip.Points[2]));
      strip.Shapes.Add(new(0.6, first, "also") { CalculatedLinks = {
        strip.Links[0], new("", strip.Points[1], strip.Points[2]), strip.Links[1], new("", strip.Points[3], strip.Points[0])
      } });
      axis.Applied[25] = new AppliedAssembly { Subs = { strip }, AssemblyId = new ObjectId(new Handle(0xAC)) };
      Model Prepare(string name)
      {
        var m = recipes.Create("corridors/" + name);
        AddCorridor(m).Baselines.Add(axis);
        m.Database.Add(0xAB, new Subassembly());
        if (name != "corridor_code_inventory") m.Inputs["exactCodes"] = true;
        return m;
      }
      var index = Prepare("corridor_code_inventory");
      index.Inputs["view"] = "built";
      index.Inputs["codes"] = new[] { first };
      var rows = index.Read()["rows"]!.AsArray();
      var ends = rows.Single(r => (string?)r![0] == "link")![10]!;
      Check(rows.Count == 3 && (string?)ends["firstPointCodes"]![0] == first &&
        (string?)ends["lastPointCodes"]![0] == last, "exact point/link/shape roles after renaming");
      var grade = Prepare("road_section");
      grade.Inputs["side"] = "right";
      grade.Inputs["linkCode"] = first;
      var link = grade.Read();
      grade.Inputs["innerCode"] = first;
      grade.Inputs["outerCode"] = last;
      var pair = grade.Read();
      Check((int?)pair["measured"] == 1 && Math.Abs((double)pair["statistics"]![0]!["minSlope"]!["percent"]! + 2) < 1e-10 &&
        JsonNode.DeepEquals(link["statistics"], pair["statistics"]), "grade invariant under exact renaming of " + first + " / " + last);
      var areas = Prepare("corridor_points_by_code");
      areas.Inputs["shapeCodes"] = new[] { first, "also" };
      var data = areas.Read();
      Check((int?)data["itemsListed"] == 3 && (double?)data["rows"]![0]!["shapes"]![0]!["area"] == 0.6 &&
        (int?)data["stationsByShapeCode"]![first] == 1, "one area for two matching labels");
      var audit = Prepare("corridor_section_check");
      audit.Inputs["overlapLinkCodes"] = new[] { first };
      audit.Inputs["requiredShapeCodes"] = new[] { first };
      audit.Inputs["minLinkLength"] = 0d;
      var result = audit.Read();
      Check((string?)result["coverage"] == "complete" && (int?)result["findingCount"] == 0 &&
        (int?)result["linkCodeCount"] == 2, "independent exact rules after renaming");
    }
    Console.WriteLine($"PASS {trials} code renamings preserve endpoint identity, slope by both methods, area and audit");
  }

  private static void ShapeBoundaries()
  {
    var index = new Civil3DMcpPlugin.CorridorCodeIndex();
    var section = new Civil3DMcpPlugin.CorridorCodeIndex.Section();
    void Shape(params string[][] labels) => section.Shape("F", ["α"], 1.0, labels, [(0, 0), (1, 0), (1, -1)]);
    Shape(["A", "B"], ["C"], ["C"], []);
    Shape(["C"], [], ["C"], ["B", "A", "B"]);
    Shape(["C"], ["B"], ["A", "C"], []);
    Shape(["C"], ["A", "B"], ["A", "B"], []);
    index.Add(section, "1", [], true, null);
    var rows = index.Page(0, 10).rows;
    Check(index.Items == 4 && rows.Length == 3 && (int)rows[0][5]! == 2,
      "shape boundaries retain co-labels and edge multiplicity regardless of order");
  }

  private static void ExactFilters(Recipes recipes)
  {
    foreach (var name in new[] { "corridor_applied_section", "corridor_points_by_code", "corridor_section_check", "road_section" })
    {
      var m = recipes.Create("corridors/" + name);
      var axis = new Baseline { Built = [25], BaselineRegions = { new() } };
      AddCorridor(m).Baselines.Add(axis);
      var input = m.Inputs;
      var lane = new AppliedSubassembly { SubassemblyId = m.Database.Add(0xAB, new Subassembly()) };
      lane.Points.AddRange([new(0, 0, "A"), new(3.6, -0.072, "a", Edge), new(3.6, -0.6, "a ")]);
      lane.Links.Add(new("A", lane.Points[0], lane.Points[1]));
      lane.Links[0].CorridorCodes.Add("A");
      lane.Links.Add(new("a", lane.Points[0], lane.Points[2]));
      lane.Shapes.Add(new(0.7, "a", "Ω"));
      lane.Shapes.Add(new(0.5, "A"));
      axis.Applied[25] = new AppliedAssembly { Subs = { lane } };
      input["exactCodes"] = true;
      if (name == "corridor_section_check")
      {
        input["minLinkLength"] = 0d;
        var off = m.Read();
        Check((bool?)off["overlapEnabled"] == false && (string?)off["coverage"] == "complete" && off["coverageNote"] != null &&
          off["ruleCoverage"]!.AsArray().Count == 0, "no implicit English overlap rule");
        input["overlapLinkCodes"] = new[] { "A", "a" };
        input["requiredShapeCodes"] = new[] { "a", "A", "a " };
        var audit = m.Read();
        Check((int?)audit["findingCount"] == 1 && (string?)audit["shapeCodesNotSeen"]![0] == "a "
          && audit["codesNotSeen"]!.AsArray().Count == 0 && audit["coverageNote"] == null && (int?)audit["stationsByShapeCode"]!["Ω"] == 1 &&
          (int?)audit["linkCodesSeen"]!["A"] == 1 && audit["ruleCoverage"]!.AsArray().Count == 5, "no false overlap or case-folded shape matches");
        input["exactCodes"] = false;
        Check((int?)m.Read()["findingCounts"]!["OVERLAPPING_LINKS"] == 1, "legacy case-insensitive audit still available");
      }
      if (name == "corridor_points_by_code")
      {
        input["pointCodes"] = new[] { Edge };
        input["shapeCodes"] = new[] { "a" };
        var data = m.Read();
        Check((int?)data["itemsListed"] == 2 && (double?)data["rows"]![0]!["shapes"]![0]!["area"] == 0.7 &&
          data["stationsByShapeCode"]!["A"] == null && (int?)data["stationsByShapeCode"]!["Ω"] == 1,
          "exact shape selection enables shape reading and keeps multi-label items whole");
      }
      if (name == "corridor_applied_section")
      {
        input["station"] = 25d;
        input["codeFilter"] = new[] { "A" };
        foreach (var kind in new[] { "point", "link", "shape" })
        {
          input["kind"] = kind;
          var data = m.Read();
          Check((int?)data["itemsListed"] == 1 && data["subassemblies"]![0]![kind + "s"]!.AsArray().Count == 1 &&
            (int?)data["codesAtStation"]!["A"] == 1, "isolate " + kind + " despite identical labels in three namespaces");
        }
        input["kind"] = "all";
        var combined = m.Read();
        var counts = combined["sharedCodes"]!.AsArray().Single(r => (string?)r!["code"] == "A")!;
        Check((int?)combined["codesAtStation"]!["A"] == 3 && (int?)counts["points"] == 1 &&
          (int?)counts["links"] == 1 && (int?)counts["shapes"] == 1, "typed counts are independent of repeated tags");
        input["kind"] = "other";
        Check((bool?)m.Read()["success"] == false, "reject unrecognised code kind");
      }
      if (name == "road_section")
      {
        input["side"] = "right";
        input["innerCode"] = "A";
        input["outerCode"] = "a";
        input["subassemblyHandle"] = "ab";
        input["linkCode"] = "A";
        var data = m.Read();
        Check((int?)data["measured"] == 1 && Math.Abs((double)data["statistics"]![0]!["minSlope"]!["percent"]! + 2) < 1e-8,
          "case-distinct point pair and link without changing hexadecimal handle comparison");
        input["outerCode"] = Edge;
        Check((int?)m.Read()["measured"] == 1, "verbatim code with spaces");
        input["linkCode"] = "a";
        Check((int?)m.Read()["measured"] == 0, "a different layer cannot establish connectivity");
        input.Remove("outerCode");
        Check((bool?)m.Read()["success"] == false, "never silently ignore one supplied point selector");
        input.Remove("innerCode");
        input["linkCode"] = "A";
        lane.Points.Clear();
        lane.Links[0].CalculatedPoints[0].CorridorCodes.Clear();
        lane.Links[0].CalculatedPoints[1].CorridorCodes.Clear();
        var byLink = m.Read();
        Check((bool?)byLink["linkOnly"] == true && (int?)byLink["measured"] == 1 &&
          Math.Abs((double)byLink["statistics"]![0]!["minSlope"]!["percent"]! + 2) < 1e-8,
          "one unambiguous coded link suffices without point codes");
        lane.Links.Add(new("A", lane.Links[0].CalculatedPoints));
        Check((int?)m.Read()["issueCounts"]?["ambiguous"] == 1, "coincident links are still ambiguous");
        input.Remove("linkCode");
        Check((bool?)m.Read()["success"] == false, "no default code or implicit layer");
      }
    }
  }
}
