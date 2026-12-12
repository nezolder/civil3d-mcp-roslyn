namespace RecipeFixtures;

public sealed partial class CivilDocument
{
  public readonly List<ObjectId> CorridorCollection = new();
}

public sealed class ObjectIdCollection : List<ObjectId> { }
public sealed class SubassemblyTargetInfoCollection : List<SubassemblyTargetInfo> { }
public sealed class SubassemblyTargetInfo
{
  public string LogicalName { get; set; } = "TargetWidth";
  public string DisplayName => LogicalName;
  public string TargetType => "Offset";
  public string TargetToOption => "Nearest";
  public string SubassemblyName => "Lane";
  public string AssemblyGroupName => "Right";
  public ObjectIdCollection? TargetIds { get; set; } = new();
}
public sealed partial class Corridor : DbObject
{
  public List<Baseline> Baselines { get; } = new();
  public CorridorSurfaces CorridorSurfaces { get; } = new();
  public bool IsOutOfDate { get; set; }
}
public sealed class CorridorSurfaces : List<CorridorSurface>
{
  public string[] SurfaceNames() => this.Select(s => s.Name).ToArray();
}
public sealed record CorridorSurface(string Name, ObjectId SurfaceId);
public sealed partial class Baseline
{
  public string Name { get; init; } = "Main";
  public Guid BaselineGuid { get; init; } = Guid.NewGuid();
  public List<BaselineRegion> BaselineRegions { get; } = new();
}
public sealed partial class BaselineRegion
{
  public string Name { get; init; } = "Start";
  public Guid RegionGUID { get; init; } = Guid.NewGuid();
  public double StartStation { get; init; }
  public double EndStation { get; init; } = 100;
  public SubassemblyTargetInfoCollection? Targets { get; set; } = new();
  public SubassemblyTargetInfoCollection GetTargets() => Targets ?? throw new InvalidOperationException("Not available");
}

internal static partial class Cases
{
  private static Corridor AddCorridor(Model model)
  {
    var corridor = new Corridor { Name = "Road A" };
    model.CivilDoc.CorridorCollection.Add(model.Database.Add(0x10, corridor));
    model.Inputs["corridorHandle"] = "10";
    return corridor;
  }

  private static void Targets(Recipes recipes)
  {
    var model = recipes.Create("corridors/corridor_target_audit");
    var corridor = AddCorridor(model);
    var baseline = new Baseline();
    var region = new BaselineRegion();
    corridor.Baselines.Add(baseline);
    baseline.BaselineRegions.Add(region);
    var ownSurface = model.Database.Add(0x20, new DbObject());
    corridor.CorridorSurfaces.Add(new("Top", ownSurface));
    var ordinary = model.Database.Add(0x21, new DbObject());
    var targets = region.Targets!;
    for (var i = 0; i < 100; i++)
      targets.Add(new() { TargetIds = new() { ordinary } });
    targets.Add(new() { LogicalName = "Late", TargetIds = new() { ordinary, ownSurface } });
    model.Inputs["targetObjectLimit"] = 1;
    var data = model.Read();
    Check((int?)data["targetMappingTotal"] == 101 && (int?)data["targetMappingsReturned"] == 100
      && (bool?)data["targetMappingsTruncated"] == true && (bool?)data["allMatchedTargetsInspected"] == true,
      "scan past the mapping display limit");
    Check((int?)data["targetIdsInspected"] == 102 && (int?)data["warningCount"] == 1
      && (int?)data["warnings"]![0]!["mappingIndex"] == 100 && (int?)data["warnings"]![0]!["objectIndex"] == 1,
      "self-surface warning located beyond both display limits");

    model.Inputs["targetOffset"] = 100;
    model.Inputs["targetObjectOffset"] = 1;
    var last = model.Read();
    var detail = last["targetMappings"]![0]!;
    Check((string?)detail["parameterLogicalName"] == "Late" && (int?)detail["targetObjectsInspected"] == 2
      && (string?)detail["targets"]![0]!["handle"] == "20"
      && (string?)detail["regionGuid"] == region.RegionGUID.ToString(),
      "paging can locate the last warning with its region and target identity");
    model.Inputs["regionNameFilter"] = "not here";
    var none = model.Read();
    Check((string?)none["status"] == "noMatch" && (bool?)none["allMatchedTargetsInspected"] == false,
      "zero matching regions cannot be a clean inspection");
    model.Inputs.Remove("regionNameFilter");
    model.Inputs["targetOffset"] = 0;
    model.Inputs["targetObjectOffset"] = 0;
    targets.Clear();
    var empty = model.Read();
    Check((string?)empty["status"] == "noMappings" && (bool?)empty["allMatchedTargetsInspected"] == false,
      "a matched empty region is distinguishable");
    targets.Add(new());
    Check((int?)model.Read()["unassignedMappings"] == 1, "an empty optional target is recorded");
    targets.Add(new() { TargetIds = null });
    targets.Add(new() { TargetIds = new() { ObjectId.Null, model.Database.Add(0x22, new DbObject { IsErased = true }) } });
    baseline.BaselineRegions.Add(new() { Targets = null });
    var partial = model.Read();
    Check((string?)partial["status"] == "partial" && (int?)partial["targetEnumerationErrorCount"] == 2
      && (int?)partial["targetObjectOpenErrorCount"] == 2 && (bool?)partial["allMatchedTargetsInspected"] == false,
      "bad region, mapping and mapped object ids keep separate counts");
    Console.WriteLine("PASS target scan beyond both limits, page positions and incomplete coverage");
  }
}
