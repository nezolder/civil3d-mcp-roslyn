using Autodesk.Civil.DatabaseServices;

namespace RecipeFixtures;

internal static partial class Cases
{
  /// <summary>Seen live: Civil 3D builds a subassembly whose file it cannot find without points, and calls that a success.</summary>
  private static void MissingSubassemblyFiles(Recipes recipes)
  {
    const string file = @"X:\parts\Kerb.pkt";
    (Model model, Corridor corridor, BaselineRegion region, Subassembly part) Road(string recipe)
    {
      var model = recipes.Create("corridors/" + recipe);
      var corridor = AddCorridor(model);
      var part = new Subassembly { Name = "Kerb", Status = SubassemblyStatus.FileNotFound, GeometryGenerator = new("Subassembly.Kerb", file, "UseDotNet") };
      var stock = new Subassembly { Name = "Lane" };
      var assembly = new Assembly { Name = "Street" };
      assembly.Groups.Add(new("Right", [model.Database.Add(0xE1, stock), model.Database.Add(0xE2, part)]));
      model.CivilDoc.AssemblyCollection.Add(model.Database.Add(0xE0, assembly));
      var region = new BaselineRegion { AssemblyId = new(new(0xE0)), Targets = [new() { LogicalName = "Width" }] };
      var main = new Baseline { Alignment = model.Database.Add(0xE3, new Alignment()) };
      main.BaselineRegions.AddRange([region, new()]);
      corridor.Baselines.Add(main);
      return (model, corridor, region, part);
    }

    void Refused(string recipe, Model model, Corridor corridor, Subassembly part, string? readOnly)
    {
      var before = model.Transaction.WriteOpens;
      var answer = model.Read();
      Check((bool?)answer["success"] == false && answer.ToJsonString().Contains("Kerb.pkt") && model.Transaction.WriteOpens == before && corridor.Rebuilds == 0,
        recipe + " refuses and names the file: " + answer.ToJsonString());
      if (readOnly != null)
      {
        model.Inputs[readOnly] = true;
        answer = model.Read();
        Check((bool?)answer["success"] == true && (string?)answer["missingSubassemblyFiles"]?[0] == file, recipe + " still answers with " + readOnly);
        model.Inputs.Remove(readOnly);
      }
      model.Inputs["allowMissingSubassemblyFiles"] = true;
      Check((bool?)model.Read()["success"] == true && corridor.Rebuilds == 1, recipe + " goes on when told to");
      model.Inputs.Remove("allowMissingSubassemblyFiles");
      part.Status = SubassemblyStatus.UpToDate;
      corridor.IsOutOfDate = true;
      answer = model.Read();
      Check((bool?)answer["success"] == true && answer["missingSubassemblyFiles"]!.AsArray().Count == 0, recipe + " works with the file in place: " + answer.ToJsonString());
    }

    var (rebuild, road, _, kerb) = Road("rebuild_corridors");
    road.IsOutOfDate = true;
    Refused("rebuild_corridors", rebuild, road, kerb, null);

    var (frequency, frequencyRoad, _, frequencyPart) = Road("set_corridor_region_frequency");
    frequency.Inputs["regionNamePattern"] = "*";
    frequency.Inputs["alongTangents"] = 5.0;
    frequency.Inputs["rebuild"] = true;
    Refused("set_corridor_region_frequency", frequency, frequencyRoad, frequencyPart, "checkOnly");

    var (targets, targetRoad, targetRegion, targetPart) = Road("set_corridor_region_targets");
    targets.Database.Add(0x30, new Polyline3d());
    targets.Inputs["logicalName"] = "Width";
    targets.Inputs["regionGuids"] = new[] { targetRegion.RegionGUID.ToString() };
    targets.Inputs["targetHandles"] = new[] { "30" };
    targets.Inputs["rebuild"] = true;
    Refused("set_corridor_region_targets", targets, targetRoad, targetPart, null);

    var (summary, _, _, _) = Road("corridor_summary");
    var row = summary.Read()["corridors"]![0]!;
    Check(row["missingSubassemblyFiles"]!.ToJsonString().Contains("Kerb.pkt"), "the summary names the file: " + row.ToJsonString());
    var (inventory, _, _, _) = Road("assembly_inventory");
    inventory.Inputs["subassemblyLimit"] = 1;
    var parts = inventory.Read();
    Check((int?)parts["missingSubassemblyFiles"]?[0]?["subassemblies"] == 1 && parts["assemblies"]![0]!["subassemblies"]!.AsArray().Count == 1,
      "a subassembly beyond the listed ones counts too: " + parts.ToJsonString());

    var (check, checkRoad, _, checkPart) = Road("corridor_section_check");
    var baseline = checkRoad.Baselines[0];
    baseline.Built = [0, 10];
    foreach (var station in baseline.Built)
    {
      var applied = Lane();
      applied.Subs[0].SubassemblyId = new(new(0xE1));
      applied.Subs.Add(new() { SubassemblyId = new(new(0xE2)) });
      baseline.Applied[station] = applied;
    }
    var result = check.Read();
    var lost = result["subassembliesWithoutGeometry"]!.AsArray();
    Check(lost.Count == 1 && (string?)lost[0]!["subassembly"] == "Kerb" && (int?)lost[0]!["timesEmpty"] == 2 && (int?)lost[0]!["timesBuilt"] == 0
      && (bool?)lost[0]!["fileFound"] == false && (int?)result["findingCount"] == 0, "the emptied subassembly is named, the built one is not: " + lost.ToJsonString());
    checkPart.Status = SubassemblyStatus.UpToDate;
    baseline.Applied[10]!.Subs[1].Points.Add(new(3, 0, "Kerb"));
    lost = check.Read()["subassembliesWithoutGeometry"]!.AsArray();
    Check((int?)lost[0]!["timesBuilt"] == 1 && (bool?)lost[0]!["fileFound"] == true, "a conditional subassembly is told apart: " + lost.ToJsonString());
    Console.WriteLine("PASS subassemblies whose file is missing: refused before a build, named by the reads");
  }
}
