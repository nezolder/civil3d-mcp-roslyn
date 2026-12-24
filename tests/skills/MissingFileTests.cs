using System.Text.Json.Nodes;
using Autodesk.Civil.DatabaseServices;

namespace RecipeFixtures;

internal static partial class Cases
{
  /// <summary>Seen live: Civil 3D builds a subassembly whose file it cannot find without points, and calls that a success.</summary>
  private static void MissingSubassemblyFiles(Recipes recipes)
  {
    const string file = @"X:\parts\Kerb.pkt";
    (Model model, Corridor corridor, BaselineRegion region, Subassembly part) Road(string recipe, bool onOffsetAssembly = false)
    {
      var model = recipes.Create("corridors/" + recipe);
      var corridor = AddCorridor(model);
      var part = new Subassembly { Name = "Kerb", Status = SubassemblyStatus.FileNotFound, GeometryGenerator = new("Subassembly.Kerb", file, "UseDotNet") };
      var stock = new Subassembly { Name = "Lane" };
      var assembly = new Assembly { Name = "Street" };
      var (stockId, partId) = (model.Database.Add(0xE1, stock), model.Database.Add(0xE2, part));
      assembly.Groups.Add(new("Right", onOffsetAssembly ? [stockId] : [stockId, partId]));
      if (onOffsetAssembly) assembly.OffsetAssemblies.Add(new OffsetAssembly { Groups = { new("Path", [partId]) } });
      model.CivilDoc.AssemblyCollection.Add(model.Database.Add(0xE0, assembly));
      var region = new BaselineRegion { AssemblyId = new(new(0xE0)), Targets = [new() { LogicalName = "Width" }] };
      var main = new Baseline { Alignment = model.Database.Add(0xE3, new Alignment()) };
      main.BaselineRegions.AddRange([region, new()]);
      corridor.Baselines.Add(main);
      return (model, corridor, region, part);
    }

    void Refused(string recipe, Model model, Corridor corridor, Subassembly part, string? readOnly, bool canGoOn = true)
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
      if (canGoOn)
      {
        model.Inputs["allowMissingSubassemblyFiles"] = true;
        Check((bool?)model.Read()["success"] == true && corridor.Rebuilds == 1, recipe + " goes on when told to");
        model.Inputs.Remove("allowMissingSubassemblyFiles");
      }
      part.Status = SubassemblyStatus.UpToDate;
      corridor.IsOutOfDate = true;
      answer = model.Read();
      Check((bool?)answer["success"] == true && answer["missingSubassemblyFiles"]?.AsArray().Count is null or 0, recipe + " works with the file in place: " + answer.ToJsonString());
    }

    var (rebuild, road, _, kerb) = Road("rebuild_corridors");
    road.IsOutOfDate = true;
    Refused("rebuild_corridors", rebuild, road, kerb, null);
    kerb.Status = SubassemblyStatus.FileNotFound;
    road.IsOutOfDate = false;
    var skipped = rebuild.Read();
    Check((bool?)skipped["success"] == true && (int?)skipped["rebuiltCount"] == 0 && (string?)skipped["missingSubassemblyFiles"]?[0]?["files"]?[0] == file,
      "an up-to-date corridor is skipped, its files are named: " + skipped.ToJsonString());
    kerb.Status = SubassemblyStatus.UpToDate;
    rebuild.Inputs["buildAnew"] = true;
    Check(((string?)rebuild.Read()["error"])!.Contains("onlyOutOfDate"), "building anew is for every corridor");
    rebuild.Inputs["onlyOutOfDate"] = false;
    foreach (var region in road.Baselines[0].BaselineRegions) region.OnEndSet = end => { road.IsOutOfDate = true; return end; };
    var (builds, anew) = (road.Rebuilds, rebuild.Read()["corridors"]![0]!);
    Check((int?)anew["regionsReread"] == 2 && road.Rebuilds == builds + 1 && road.Baselines[0].BaselineRegions.All(r => r.EndStation == 100), "every region is built anew: " + anew.ToJsonString());

    // Seen in a designed model: a region whose next one in the list lies before it. Civil 3D takes no end for it, but a start.
    var stuck = road.Baselines[0].BaselineRegions[1];
    var (from, starts) = (stuck.StartStation, new List<double>());
    road.IsOutOfDate = false;
    stuck.OnEndSet = _ => throw new ArgumentException("The station: 0+100.00m is out of valid range of 0+050.00m to 0+020.00m");
    stuck.OnStartSet = start => { starts.Add(start); road.IsOutOfDate = true; return start; };
    anew = rebuild.Read()["corridors"]![0]!;
    Check((int?)anew["regionsReread"] == 2 && starts.Count == 2 && Math.Abs(starts[0] - from - 0.01) < 1e-9 && stuck.StartStation == from && stuck.EndStation == 100,
      "a region whose end cannot be set is marked by its start: " + anew.ToJsonString());
    stuck.OnStartSet = _ => throw new ArgumentException("out of valid range");
    builds = road.Rebuilds;
    var stopped = "";
    try { rebuild.Read(); } catch (InvalidOperationException ex) { stopped = ex.Message; }
    Check(stopped.Contains("out of valid range") && road.Rebuilds == builds, "a region that takes neither stops the call: " + stopped);
    (stuck.OnStartSet, stuck.OnEndSet, rebuild.Inputs["buildAnew"]) = (null, null, false);

    // Civil 3D rebuilds automatic corridors after the call; a garbage collection in the middle of that crashed it.
    bool Held() => (bool)rebuild.Read()["garbageCollectionHeld"]!;
    static bool Quiet() => System.Runtime.GCSettings.LatencyMode == System.Runtime.GCLatencyMode.NoGCRegion;
    var other = new Corridor { Name = "Automatic", RebuildAutomatic = true, IsReferenceObject = true };
    rebuild.CivilDoc.CorridorCollection.Add(rebuild.Database.Add(0xF0, other));
    rebuild.Inputs["corridorHandles"] = new[] { "10" };
    Check(!Held() && !Quiet(), "nothing is held for a referenced corridor");
    other.IsReferenceObject = false;
    try
    {
      Check(Held() && Quiet() && Held() && Quiet(), "the collection is held for an automatic corridor, and again in the next call");
    }
    finally { if (Quiet()) GC.EndNoGCRegion(); }
    Check(other.Rebuilds == 0 && other.RebuildAutomatic, "the automatic corridor itself is left alone");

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
    Refused("set_corridor_region_targets", targets, targetRoad, targetPart, null, canGoOn: false);

    var (summary, _, _, _) = Road("corridor_summary");
    var row = summary.Read()["corridors"]![0]!;
    Check(row["missingSubassemblyFiles"]!.ToJsonString().Contains("Kerb.pkt"), "the summary names the file: " + row.ToJsonString());
    var (audit, _, _, _) = Road("corridor_target_audit");
    row = audit.Read();
    Check((string?)row["status"] == "missingSubassemblyFiles" && (string?)row["missingSubassemblyFiles"]?[0] == file && (bool?)row["allMatchedTargetsInspected"] == false,
      "the target audit does not call its list complete: " + row.ToJsonString());
    foreach (var (recipe, find) in new (string, Func<JsonNode, JsonNode?>)[] { ("corridor_region_inventory", d => d["corridors"]?[0]), ("road_context", d => d["corridor"]) })
    {
      var (read, _, _, _) = Road(recipe);
      var data = read.Read();
      Check((string?)find(data)?["missingSubassemblyFiles"]?[0] == file, recipe + " names the file: " + data.ToJsonString());
    }
    var (inventory, _, _, _) = Road("assembly_inventory");
    inventory.Inputs["subassemblyLimit"] = 1;
    var parts = inventory.Read();
    Check((int?)parts["missingSubassemblyFiles"]?[0]?["subassemblies"] == 1 && parts["assemblies"]![0]!["subassemblies"]!.AsArray().Count == 1,
      "a subassembly beyond the listed ones counts too: " + parts.ToJsonString());

    foreach (var recipe in new[] { "rebuild_corridors", "set_corridor_region_frequency", "set_corridor_region_targets", "corridor_summary",
      "corridor_target_audit", "corridor_region_inventory", "road_context", "assembly_inventory" })
    {
      var (side, sideRoad, _, _) = Road(recipe, onOffsetAssembly: true);
      sideRoad.IsOutOfDate = true;
      if (recipe is "set_corridor_region_frequency") (side.Inputs["regionNamePattern"], side.Inputs["alongTangents"]) = ("*", 5.0);
      if (recipe is "set_corridor_region_targets") (side.Inputs["regionNamePattern"], side.Inputs["logicalName"], side.Inputs["targetHandles"]) = ("*", "Width", new[] { "E3" });
      var data = side.Read();
      Check(data.ToJsonString().Contains("Kerb.pkt") && sideRoad.Rebuilds == 0, recipe + " sees a part of an offset assembly: " + data.ToJsonString());
    }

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
