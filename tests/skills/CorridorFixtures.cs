using Autodesk.Civil.DatabaseServices;

namespace RecipeFixtures;

public sealed partial class CivilDocument
{
  public readonly List<ObjectId> CorridorCollection = new();
  public readonly List<ObjectId> AssemblyCollection = new();
}

public sealed class ObjectIdCollection : List<ObjectId>
{
  public ObjectIdCollection() { }
  /// <summary>AutoCAD's own constructor takes the address of the first item, so an empty array throws.</summary>
  public ObjectIdCollection(ObjectId[] ids) : base(ids) => _ = ids[0];
}
public sealed class SubassemblyTargetInfoCollection : List<SubassemblyTargetInfo> { }
public sealed class SubassemblyTargetInfo
{
  public string LogicalName { get; set; } = "TargetWidth";
  public string DisplayName => LogicalName;
  public string TargetType { get; set; } = "Offset";
  public bool SameSide { get; set; } = true;
  public bool FailOptions { get; set; }
  public SubassemblyTargetToOption Option { get; set; } = SubassemblyTargetToOption.Nearest;
  public SubassemblyTargetToOption TargetToOption
  {
    get => TargetIds?.Count >= 2 && !FailOptions ? Option : throw new InvalidOperationException("Multiple-target policy unavailable");
    set => Option = TargetIds?.Count >= 2 ? value : throw new InvalidOperationException("Fewer than two targets");
  }
  public bool UseSameSideTarget
  {
    get => TargetIds?.Count >= 2 && TargetType == "Offset" && !FailOptions ? SameSide : throw new InvalidOperationException("Only offset with multiple targets");
    set => SameSide = TargetIds?.Count >= 2 && TargetType == "Offset" ? value : throw new InvalidOperationException("Only offset with multiple targets");
  }
  public string SubassemblyName { get; set; } = "Lane";
  public string AssemblyGroupName { get; set; } = "Right";
  public ObjectIdCollection? TargetIds { get; set; } = new();
  internal SubassemblyTargetInfo Copy() => new()
  {
    LogicalName = LogicalName, TargetType = TargetType, SameSide = SameSide, FailOptions = FailOptions, Option = Option,
    SubassemblyName = SubassemblyName, AssemblyGroupName = AssemblyGroupName, TargetIds = TargetIds == null ? null : [.. TargetIds]
  };
}
public enum SubassemblyTargetToOption { Nearest = 1, Farthest, Flattest, Steepest }
public sealed partial class Corridor : Entity
{
  public List<Baseline> Baselines { get; } = new();
  public CorridorSurfaces CorridorSurfaces { get; } = new();
  public bool IsOutOfDate { get; set; }
  public bool RebuildAutomatic { get; set; }
  public string CodeSetStyleName => "Codes";
  public string[] PointLabels { get; set; } = [];
  public string[] LinkLabels { get; set; } = [];
  public string[] ShapeLabels { get; set; } = [];
  public Exception? ShapeCodeError { get; set; }
  public string[] GetPointCodes() => PointLabels;
  public string[] GetLinkCodes() => LinkLabels;
  public string[] GetShapeCodes() => ShapeCodeError == null ? ShapeLabels : throw ShapeCodeError;
  public SubassemblyTargetInfoCollection GetTargets() => new();
  public Action? OnRebuild { get; set; }
  public int Rebuilds { get; private set; }
  public void Rebuild()
  {
    Rebuilds++;
    IsOutOfDate = false;
    OnRebuild?.Invoke();
  }
}
public sealed class CorridorSurfaces : List<CorridorSurface>
{
  public string[] SurfaceNames() => this.Select(s => s.Name).ToArray();
}
public sealed record CorridorSurface(string Name, ObjectId SurfaceId)
{
  public string[] PointLabels { get; init; } = [];
  public string[] LinkLabels { get; init; } = [];
  public bool IsBuild { get; init; } = true;
  public string[] FeatureLabels { get; init; } = [];
  public string[] PointCodes() => PointLabels;
  public string[] LinkCodes() => LinkLabels;
  public string[] FeatureLineCodes() => FeatureLabels;
  public List<CorridorSurfaceBoundary> Boundaries { get; init; } = new();
  public List<CorridorSurfaceMask> Masks { get; init; } = new();
}
public enum CorridorBaselineType { None, MainBaseline, OffsetBaseline, HardcodedOffsetBaseline }
public interface BaseBaseline
{
  Point3d StationOffsetElevationToXYZ(Point3d soe);
}
public sealed partial class Baseline : BaseBaseline
{
  /// <summary>The same drawing position as a CalculatedPoint of the main assembly has.</summary>
  public Point3d StationOffsetElevationToXYZ(Point3d soe) => new(100, 200 + soe.Y, 90 + soe.Z);
  public string Name { get; init; } = "Main";
  public bool NeedsProcessing { get; set; } = true;
  public Guid BaselineGuid { get; init; } = Guid.NewGuid();
  public List<BaselineRegion> BaselineRegions { get; } = new();
  public bool FeatureBased { get; init; }
  public bool IsFeatureLineBased() => FeatureBased;
  public string BaselineType => FeatureBased ? "Feature" : "Alignment";
  public ObjectId FeatureLine { get; set; }
  public ObjectId Alignment { get; set; }
  public ObjectId Profile { get; set; }
  public ObjectId FeatureLineId => FeatureBased ? FeatureLine : throw new InvalidOperationException("No feature line");
  public ObjectId AlignmentId => !FeatureBased ? Alignment : throw new InvalidOperationException("No alignment");
  public ObjectId ProfileId => !FeatureBased ? Profile : throw new InvalidOperationException("No profile");
  public double StartStation { get; set; }
  public double EndStation { get; set; } = 100;
  public double[]? Built { get; set; } = Array.Empty<double>();
  public double[] SortedStations() => Built ?? throw new InvalidOperationException("Stations unavailable");
}
public sealed partial class BaselineRegion
{
  public string Name { get; init; } = "Start";
  public Guid RegionGUID { get; init; } = Guid.NewGuid();
  private double _start;
  /// <summary>Each start that is set, with the start that Civil 3D keeps.</summary>
  public Func<double, double>? OnStartSet { get; set; }
  public double StartStation { get => _start; set => _start = OnStartSet?.Invoke(value) ?? value; }
  private double _end = 100;
  /// <summary>Each end that is set, with the end that Civil 3D keeps.</summary>
  public Func<double, double>? OnEndSet { get; set; }
  public double EndStation { get => _end; set => _end = OnEndSet?.Invoke(value) ?? value; }
  public ObjectId AssemblyId { get; set; }
  public bool IsProcessed => NeedsProcessing;
  public bool NeedsProcessing { get; set; } = true;
  public List<OffsetBaseline> OffsetBaselines { get; } = new();
  public AssemblySettings AppliedAssemblySetting { get; } = new();
  public AppliedAssemblyCollection AppliedAssemblies { get; } = new();
  public double[] SortedStations() => AppliedAssemblies.Stations().ToArray();
  public SubassemblyTargetInfoCollection? Targets { get; set; } = new();
  /// <summary>A copy, as in Civil 3D: a change of it reaches the region only through SetTargets.</summary>
  public SubassemblyTargetInfoCollection GetTargets()
  {
    var copy = new SubassemblyTargetInfoCollection();
    copy.AddRange((Targets ?? throw new InvalidOperationException("Not available")).Select(t => t.Copy()));
    return copy;
  }
  public Action<SubassemblyTargetInfoCollection>? OnSetTargets { get; set; }
  public int TargetWrites { get; private set; }
  public void SetTargets(SubassemblyTargetInfoCollection targets)
  {
    TargetWrites++;
    Targets = targets;
    OnSetTargets?.Invoke(targets);
  }
}
public sealed record OffsetBaseline(string Name, bool FeatureBased, ObjectId Axis) : BaseBaseline
{
  public CorridorBaselineType BaselineType { get; init; } = CorridorBaselineType.OffsetBaseline;
  public double Height { get; init; } = 95;
  public Point3d StationOffsetElevationToXYZ(Point3d soe) => BaselineType == CorridorBaselineType.OffsetBaseline
    ? new(100, 220 + soe.Y, Height + soe.Z) : throw new InvalidOperationException("eNullObjectId");
  public Guid OffsetGUID { get; } = Guid.NewGuid();
  public ObjectId FeatureLineId => FeatureBased ? Axis : throw new InvalidOperationException("No offset line");
  public ObjectId FeatureLineIdVertical => FeatureLineId;
  public ObjectId ProfileId => FeatureBased ? throw new InvalidOperationException("No offset profile") : Profile;
  public ObjectId Profile { get; init; }
  public bool IsFeatureLineBased() => FeatureBased;
  public ObjectId AlignmentId => FeatureBased ? throw new InvalidOperationException("No offset axis") : Axis;
}
public sealed class AppliedAssemblyCollection
{
  public List<double> Values { get; } = new();
  public List<double> Stations() => Values;
}
public enum CorridorAlongCurveOption { CurveAtIncrement, CurveByCurvature, CurveBoth }
public enum CorridorAlongOffsetTargetCurveOption { TargetCurveNone, TargetCurveAtIncrement, TargetCurveByCurvature }
public sealed record AdditionalAppliedAssemblyInfo(double Station, string Description);
public sealed class AssemblySettings
{
  public List<AdditionalAppliedAssemblyInfo> AdditionalAppliedAssemblies { get; } = new();
  public double FrequencyAlongTangents, FrequencyAlongCurves, FrequencyAlongSpirals,
    FrequencyAlongProfileCurves, FrequencyAlongTargetCurves, MODAlongTargetCurves;
  /// <summary>What a save keeps. In Civil 3D it can differ from what a new corridor shows, and the distance that is already shown is not written.</summary>
  public (CorridorAlongCurveOption Rule, double Distance) Saved { get; private set; }
  private CorridorAlongCurveOption _rule;
  private double _distance;
  public CorridorAlongCurveOption CorridorAlongCurvesOption
  {
    get => _rule;
    set { _rule = value; Saved = (value, Saved.Distance); }
  }
  public double MODAlongCurves
  {
    get => _distance;
    set { if (value != _distance) Saved = (Saved.Rule, value); _distance = value; }
  }
  /// <summary>As a corridor made in this session: shown, not yet in what is saved.</summary>
  public void Show(CorridorAlongCurveOption rule, double distance) => (_rule, _distance) = (rule, distance);
  public CorridorAlongOffsetTargetCurveOption TargetCurveOption;
  public bool AppliedAtHorizontalGeometryPoints, AppliedAtSuperelevationCriticalPoints,
    AppliedAtProfileGeometryPoints, AppliedAtProfileHighLowPoints, AppliedAtOffsetTargetGeometryPoints,
    AppliedAdjacentToOffsetTargetStartEnd;
}

internal static partial class Cases
{
  private static void DependencyGuard(Recipes recipes)
  {
    // Execute only the production scan between the existing audit checks.
    // The mutating portion of this recipe never runs in the fixture.
    var guard = recipes.Create("alignments/replace_alignment_with_fixed_primitives", code =>
    {
      var first = code.IndexOf("foreach (ObjectId corridorId in CivilDoc.CorridorCollection)", StringComparison.Ordinal);
      var end = code.IndexOf("if (alignment.Name != expectedName", StringComparison.Ordinal);
      return "var alignmentId = Input(\"axis\", ObjectId.Null);\n" + code[first..end] + "return new { success = true };";
    });
    var corridor = AddCorridor(guard);
    var axis = guard.Database.Add(0xAB, new Alignment());
    guard.Inputs["axis"] = axis;
    var feature = new Baseline { FeatureBased = true };
    var region = new BaselineRegion();
    region.OffsetBaselines.Add(new("Independent", true, ObjectId.Null));
    feature.BaselineRegions.Add(region);
    corridor.Baselines.Add(feature);
    Check((bool?)guard.Read()["success"] == true, "unrelated feature lines have no axis to inspect");
    region.Targets!.Add(new() { TargetIds = new() { axis } });
    Check((bool?)guard.Read()["success"] == false, "direct alignment target on a feature-line branch");
    region.Targets!.Clear();
    region.OffsetBaselines.Add(new("Side road", false, axis));
    Check((bool?)guard.Read()["success"] == false, "offset alignment dependency");
    region.OffsetBaselines.Clear();
    region.Targets = null;
    var failed = guard.Read();
    Check((bool?)failed["success"] == false && failed["details"]?["readError"] != null, "incomplete dependency scan");
    region.Targets = new();
    corridor.Baselines.Add(new() { Alignment = axis });
    Check((bool?)guard.Read()["success"] == false, "main axis dependency");
    Console.WriteLine("PASS alignment replacement dependency guard across main, offset and target roles");
  }

  private static void Inventory(Recipes recipes)
  {
    foreach (var recipe in new[] { "corridor_summary", "corridor_region_inventory" })
    {
      var model = recipes.Create("corridors/" + recipe);
      var corridor = AddCorridor(model);
      var feature = new Baseline { FeatureBased = true, Name = "Grading",
        FeatureLine = model.Database.Add(0xB0, new FeatureLine { Name = "Kerb" }) };
      var main = new Baseline { Alignment = model.Database.Add(0xA1, new Alignment { Name = "Axis" }),
        Profile = model.Database.Add(0xA2, new Profile { Name = "Grade" }) };
      corridor.Baselines.Add(feature);
      corridor.Baselines.Add(main);
      main.BaselineRegions.Add(new() { Name = "A", StartStation = 0, EndStation = 100 });
      main.BaselineRegions.Add(new() { Name = "Nested", StartStation = 10, EndStation = 20 });
      main.BaselineRegions.Add(new() { Name = "Next", StartStation = 100, EndStation = 200 });
      var result = model.Read();
      var rows = result["corridors"]![0]!["baselines"]!;
      Check((string?)rows[0]!["featureLineHandle"] == "B0" && (string?)rows[1]!["alignmentHandle"] == "A1"
        && (string?)rows[1]!["profileHandle"] == "A2" && (string?)rows[1]!["baselineGuid"] == main.BaselineGuid.ToString(),
        recipe + " keeps both feature-line and alignment identities");
      model.DrawingFile = model.Database.Filename;
      var filed = model.Read();
      model.DrawingFile = null;
      Check(recipe == "corridor_summary"
        ? (int?)result["corridors"]![0]!["targetGroupCount"] == 0 && filed["corridors"]![0]!["targetGroupCount"] == null && (int?)filed["readErrors"] == 0
        : (int?)result["regions"]![0]!["targetCount"] == 0 && (int?)result["regionsWithUnknownTargets"] == 0
          && filed["regions"]![0]!["targetCount"] == null && filed["regions"]![0]!["targetsWithoutObject"] == null
          && (int?)filed["regionsWithUnknownTargets"] == 3 && (int?)filed["findingCount"] == 1,
        recipe + " does not count the targets of a corridor read from a file as zero");
      if (recipe == "corridor_summary") continue;
      Check((int?)result["findingCount"] == 1 && (double?)result["findings"]![0]!["length"] == 10,
        "a nested region overlaps by its own length and creates no artificial gap");
      var items = main.BaselineRegions;
      items.Clear();
      for (var i = 0; i < 204; i++)
        items.Add(new() { StartStation = 2 * i, EndStation = 2 * i + 1 });
      items[0].Targets = null;
      model.Inputs["limit"] = 2;
      result = model.Read();
      Check((int?)result["findingCount"] == 203 && (int?)result["findingsListed"] == 200
        && (bool?)result["findingsTruncated"] == true, "all gaps count beyond the detail limit");
      Check((int?)result["regionTotal"] == 204 && (int?)result["readErrors"] == 1
        && (bool?)result["complete"] == false, "individual detail failures do not hide other ranges");
    }

    var assemblies = recipes.Create("corridors/assembly_inventory");
    var assembly = assemblies.Database.Add(0xA0, new Assembly { Name = "Shared" });
    assemblies.CivilDoc.AssemblyCollection.Add(assembly);
    var branch = new Baseline();
    AddCorridor(assemblies).Baselines.Add(branch);
    for (var i = 0; i < 103; i++) branch.BaselineRegions.Add(new() { AssemblyId = assembly });
    var use = assemblies.Read()["assemblies"]![0]!;
    Check((int?)use["usedByRegions"] == 103 && (int?)use["usedByReturned"] == 100
      && (bool?)use["usedByTruncated"] == true, "assembly usage counts all matching regions");

    var rebuild = recipes.Create("corridors/rebuild_corridors");
    var road = AddCorridor(rebuild);
    road.IsOutOfDate = true;
    road.Baselines.Add(new() { Built = null });
    road.Baselines.Add(new() { Built = new[] { 10d, 20d } });
    var rebuilt = rebuild.Read()["corridors"]![0]!;
    Check(rebuilt["builtStationsBefore"] == null && rebuilt["builtStationsAfter"] == null
      && (int?)rebuilt["stationReadErrorsAfter"] == 1, "an unreadable branch cannot report zero or a partial sum as total");
    var aimed = new BaselineRegion { Targets = [new() { TargetIds = new([rebuild.Database.Add(0x30, new Polyline3d())]) }] };
    road.Baselines[1].BaselineRegions.AddRange([aimed, new() { Name = "Open", Targets = [new()] },
      new() { Name = "Leftover", StartStation = 100, EndStation = 100, Targets = [new() { TargetIds = new([new ObjectId(new(0x30))]) }] }]);
    rebuild.Inputs["rereadTargets"] = true;
    var ends = new List<double>();
    aimed.OnEndSet = end => { ends.Add(end); road.IsOutOfDate = true; return end; };
    Check(((string?)rebuild.Read()["error"])!.Contains("onlyOutOfDate") && road.Rebuilds == 1, "targets read again only on request for every corridor");
    rebuild.Inputs["onlyOutOfDate"] = false;
    rebuilt = rebuild.Read()["corridors"]![0]!;
    Check((bool?)rebuilt["wasOutOfDate"] == false && (int?)rebuilt["regionsReread"] == 1 && aimed.TargetWrites == 0
      && ends.SequenceEqual([99.99, 100]) && road.Rebuilds == 2, "a region with targets is built anew, one without targets or length is not marked: " + rebuilt.ToJsonString());
    aimed.OnEndSet = end => { road.IsOutOfDate = true; return end - 1e-11; };
    try { rebuild.Read(); Check(false, "an inexact end passed"); }
    catch (InvalidOperationException ex) { Check(ex.Message.Contains("its own stations") && road.Rebuilds == 2, "an end that does not come back: " + ex.Message); }
    road.IsOutOfDate = false;
    aimed.OnEndSet = null;
    aimed.EndStation = 100;
    try { rebuild.Read(); Check(false, "a corridor that stayed up to date passed"); }
    catch (InvalidOperationException ex) { Check(ex.Message.Contains("kept the corridor up to date"), "a corridor that would not be built anew: " + ex.Message); }
    Console.WriteLine("PASS mixed baselines, nested regions, full finding and usage counts, unknown station totals");
  }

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
      && (string?)detail["targetToOption"] == "Nearest" && (bool?)detail["useSameSideTarget"] == true
      && (int?)detail["regionSlot"] == 100
      && (string?)detail["targets"]![0]!["handle"] == "20"
      && (string?)detail["regionGuid"] == region.RegionGUID.ToString(),
      "paging can locate the last warning with its region and target identity");
    targets.Last().TargetType = "Elevation";
    detail = model.Read()["targetMappings"]![0]!;
    Check((string?)detail["targetToOption"] == "Nearest" && detail["useSameSideTarget"] == null, "no offset rule on elevation");
    targets.Last().TargetType = "OffsetPipe";
    detail = model.Read()["targetMappings"]![0]!;
    Check(detail["useSameSideTarget"] == null, "no offset-side getter on pipe targets");
    targets.Last().FailOptions = true;
    model.Inputs["targetOffset"] = 0;
    var uncertain = model.Read();
    Check((string?)uncertain["status"] == "partial" && (int?)uncertain["optionReadErrors"] == 1
      && (int?)uncertain["targetIdsInspected"] == 102 && (bool?)uncertain["targetEnumerationComplete"] == true,
      "an option read error outside the detail page cannot hide ID coverage or produce a clean audit");
    targets.Last().FailOptions = false;
    var similarlyNamed = new Baseline();
    similarlyNamed.BaselineRegions.Add(new());
    corridor.Baselines.Add(similarlyNamed);
    model.Inputs["baselineGuid"] = baseline.BaselineGuid.ToString();
    model.Inputs["regionGuid"] = region.RegionGUID.ToString();
    var exact = model.Read();
    Check((int?)exact["baselineMatched"] == 1 && (int?)exact["regionMatched"] == 1
      && (int?)exact["targetMappingTotal"] == 101, "same names are separable by GUID");
    model.Inputs["baselineGuid"] = similarlyNamed.BaselineGuid.ToString();
    Check((string?)model.Read()["status"] == "noMatch", "guid filters do not fall back to a name");
    model.Inputs.Remove("baselineGuid");
    model.Inputs.Remove("regionGuid");
    corridor.Baselines.Remove(similarlyNamed);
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
    model.DrawingFile = model.Database.Filename;
    empty = model.Read();
    Check((string?)empty["status"] == "unknownFromFile" && (bool?)empty["allMatchedTargetsInspected"] == false && empty["note"] != null,
      "an empty list read from a file does not say that targets are missing");
    model.DrawingFile = null;
    targets.Add(new());
    var noId = model.Read();
    Check((int?)noId["unassignedMappings"] == 1 && (string?)noId["status"] == "unassigned"
      && noId["targetMappings"]![0]!["targetToOption"] == null, "empty targets need no choice");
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
