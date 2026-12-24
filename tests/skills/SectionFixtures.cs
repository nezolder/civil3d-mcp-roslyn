namespace RecipeFixtures;

public sealed partial class Baseline
{
  public Dictionary<double, AppliedAssembly?> Applied { get; } = new();
  public List<double> ReadAt { get; } = new();
  public AppliedAssembly? GetAppliedAssemblyAtStation(double station)
  {
    ReadAt.Add(station);
    return Applied.TryGetValue(station, out var assembly) ? assembly : throw new ArgumentException("Station not processed");
  }
}

public sealed partial class SampleLineGroup : Autodesk.Civil.DatabaseServices.Entity
{
  public ObjectId ParentAlignmentId { get; set; }
  public List<object> SectionViewGroups { get; } = new();
  public List<ObjectId> Lines { get; } = new();
  public List<ObjectId> GetSampleLineIds() => Lines;
}
public sealed partial class SampleLine(double station) : Autodesk.Civil.DatabaseServices.Entity
{
  public double Station => station;
  public List<ObjectId> Sections { get; } = new();
  public List<ObjectId> Views { get; } = new();
  public List<ObjectId> GetSectionIds() => Sections;
  public List<ObjectId> GetSectionViewIds() => Views;
}
public sealed class CorridorCodeCollection(params string[] codes) : List<string>(codes);
public sealed class CalculatedPoint(double offset, double relative, params string[] codes)
{
  public CorridorCodeCollection CorridorCodes { get; } = new(codes);
  public Point3d StationOffsetElevationToBaseline => Local?.Soe ?? new(0, offset, relative);
  /// <summary>A point of an offset assembly: Civil 3D gives its XYZ in the assembly's own system.</summary>
  public (Point3d Soe, Point3d Xyz)? Local { get; set; }
  public double East { get; set; } = 100;
  public double North { get; set; } = 200 + offset;
  public Point3d XYZ => Local?.Xyz ?? new(East, North, 90 + relative);
}
public sealed class CalculatedLink(string code, params CalculatedPoint[] points)
{
  public CorridorCodeCollection CorridorCodes { get; } = new(code);
  public CalculatedPoint[] CalculatedPoints => points;
}
public sealed class CalculatedShape(double area, params string[] codes)
{
  public CorridorCodeCollection CorridorCodes { get; } = new(codes);
  public double Area => area;
  public List<CalculatedLink> CalculatedLinks { get; } = new();
}
public sealed class AppliedSubassembly
{
  public ObjectId SubassemblyId { get; set; }
  public Point3d OriginStationOffsetElevationToBaseline { get; set; }
  public List<CalculatedPoint> Points { get; } = new();
  public List<CalculatedLink> Links { get; } = new();
  public List<CalculatedShape> Shapes { get; } = new();
}
public sealed class AppliedAssembly
{
  public ObjectId AssemblyId { get; set; }
  public double AdjustedElevation => throw new InvalidOperationException("No adjusted elevation");
  public List<AppliedSubassembly> Subs { get; } = new();
  public List<AppliedSubassembly> GetAppliedSubassemblies() => Subs;
  public Exception? ShapeError { get; set; }
  public IEnumerable<CalculatedShape> Shapes => ShapeError is null ? Subs.SelectMany(s => s.Shapes) : throw ShapeError;
}

internal static partial class Cases
{
  private static AppliedAssembly Lane()
  {
    var applied = new AppliedAssembly();
    var lane = new AppliedSubassembly();
    lane.Points.AddRange([new(0, 0, "Crown"), new(3, -0.06, "ETW"), new(-3, -0.06, "ETW")]);
    lane.Links.Add(new("Top", lane.Points[0], lane.Points[1]));
    lane.Links.Add(new("Top", lane.Points[0], lane.Points[2]));
    lane.Shapes.Add(new(0.6, "Pave"));
    applied.Subs.Add(lane);
    return applied;
  }

  private static void SectionChecks(Recipes recipes)
  {
    var model = recipes.Create("corridors/corridor_section_check");
    var corridor = AddCorridor(model);
    var group = new SampleLineGroup { ParentAlignmentId = new(new(0x20)) };
    model.Database.Add(0x30, group);
    model.Inputs["sampleLineGroupHandle"] = "30";
    model.Inputs["requiredShapeCodes"] = new[] { "Pave" };
    var main = new Baseline { Alignment = group.ParentAlignmentId, Built = [1, 2, 3, 4, 5, 6, 7, 8] };
    corridor.Baselines.Add(main);
    foreach (var station in main.Built) main.Applied[station] = Lane();
    main.Applied[8]!.ShapeError = new InvalidOperationException("Unreadable shape");
    void Samples(params double[] values)
    {
      group.Lines.Clear();
      foreach (var s in values) group.Lines.Add(model.Database.Add(0x100 + model.Database.Objects.Count, new SampleLine(s)));
    }
    Samples(1.001, 2, 3, 4, 5, 6, 7, 8, 9, 10);
    var result = model.Read();
    Check((int?)result["stationsAttempted"] == 10 && (int?)result["stationsChecked"] == 7
      && (int?)result["notCorridorStationCount"] == 2 && (int?)result["stationReadErrors"] == 1
      && (int?)result["sampleStationsSnapped"] == 1 && (int?)result["linkCodesSeen"]?["Top"] == 14
      && (string?)result["coverage"] == "partial", "a failed late read cannot contribute checks, codes or findings");

    main.Applied[8]!.ShapeError = null;
    corridor.Baselines.Insert(0, new() { FeatureBased = true, Name = "Tie" });
    Samples(1.001, 1.002, 2, 3.5, 7, 8);
    model.Inputs["stationSnapTolerance"] = 0.6;
    main.Applied[7] = null;
    main.Applied.Remove(8);
    main.ReadAt.Clear();
    result = model.Read();
    Check(main.ReadAt.SequenceEqual(new double[] { 1, 2, 7, 8 }) && (int?)result["stationsChecked"] == 2
      && (int?)result["duplicateRequests"] == 1 && (int?)result["ambiguousStations"] == 1
      && (string?)result["snaps"]?[1]?["stationKey"] == "1" && (bool?)result["snaps"]?[1]?["duplicate"] == true
      && (int?)result["stationsWithoutAssembly"] == 2 && result["baselines"]?[0]?["skipped"] != null,
      "mixed sources, duplicate snaps, ambiguous choice and unprocessed assemblies");

    model.Inputs["maxStations"] = 1;
    corridor.Baselines.Add(new() { Name = "Spur", Alignment = group.ParentAlignmentId, Built = [2] });
    result = model.Read();
    Check((int?)result["stationsEligible"] == 12 && (int?)result["stationsAttempted"] == 1
      && (int?)result["skippedByLimit"] == 11 && (bool?)result["stationLimitReached"] == true,
      "total includes later baselines after the budget runs out");
    corridor.Baselines.RemoveAt(2);
    model.Inputs["stationOffset"] = 1;
    main.ReadAt.Clear();
    result = model.Read();
    Check(main.ReadAt.Count == 0 && (int?)result["duplicateRequests"] == 1 && (int?)result["nextStationOffset"] == 2,
      "deduplicate on raw station across pages");
    model.Inputs.Remove("stationOffset");
    model.Inputs.Remove("maxStations");
    Samples(2);
    model.Inputs["overlapLinkCodes"] = new[] { "Unknown" };
    model.Inputs["minLinkLength"] = 0.0;
    result = model.Read();
    Check((int?)result["findingCount"] == 0 && (string?)result["coverage"] == "partial"
      && (string?)result["codesNotSeen"]?[0] == "Unknown" && (int?)result["ruleCoverage"]?[0]?["stationsEvaluated"] == 0,
      "an absent link code does not prove a clean section");

    model.Inputs["limit"] = 1;
    model.Inputs["overlapLinkCodes"] = new[] { "Top", "TOP" };
    model.Inputs["uniqueLinkCodes"] = new[] { "Curb" };
    model.Inputs["requiredShapeCodes"] = new[] { "Base" };
    model.Inputs["minLinkLength"] = 0.2;
    var lane = main.Applied[2]!.Subs[0];
    lane.Links.Add(new("Top", new CalculatedPoint(1, 0), new CalculatedPoint(2, 0)));
    lane.Links.Add(new("Curb", new CalculatedPoint(2, 0), new CalculatedPoint(2.1, 0)));
    lane.Links.Add(new("Curb", new CalculatedPoint(3, 0), new CalculatedPoint(4, 0)));
    result = model.Read();
    Check((int?)result["findingCount"] == 4 && (int?)result["findingsListed"] == 1 && (bool?)result["findingsComplete"] == false
      && (string?)result["coverage"] == "complete" && (int?)result["findingCounts"]?["OVERLAPPING_LINKS"] == 1
      && (int?)result["findingCounts"]?["SHORT_LINK"] == 1 && (int?)result["findingCounts"]?["MISSING_SHAPE_CODE"] == 1
      && (int?)result["findingCounts"]?["REPEATED_CODE_ON_ONE_SIDE"] == 1, "all finding kinds counted beyond detail cap");

    model.Inputs.Remove("minLinkLength");
    result = model.Read();
    Check((int?)result["findingCount"] == 3 && result["findingCounts"]?["SHORT_LINK"] == null
      && result["ruleCoverage"]!.AsArray().All(rule => (string?)rule!["rule"] != "length"), "no length check unless it is asked for");
    model.Inputs["shortLinkCodes"] = new[] { "Curb" };
    result = model.Read();
    Check((int?)result["findingCount"] == 4 && (int?)result["findingCounts"]?["SHORT_LINK"] == 1, "codes alone check for 0.30");
    model.Inputs.Remove("shortLinkCodes");
    model.Inputs["minLinkLength"] = 0.2;

    model.Inputs["findingOffset"] = 3;
    result = model.Read();
    Check((int?)result["findingCount"] == 4 && (int?)result["findingsListed"] == 1 && result["nextFindingOffset"] == null
      && (string?)result["findings"]?[0]?["finding"] == "SHORT_LINK", "last finding page");
    model.Inputs.Remove("findingOffset");
    main.Applied[2]!.ShapeError = new OperationCanceledException();
    try { model.Read(); throw new InvalidOperationException("Cancellation was swallowed."); }
    catch (OperationCanceledException) { }
    main.Applied[2]!.ShapeError = null;
    corridor.Baselines.RemoveAt(0);
    corridor.IsReferenceObject = true;
    main.Built = null;
    var region = new BaselineRegion();
    region.AppliedAssemblies.Values.AddRange([1, 2, 2]);
    main.BaselineRegions.Add(region);
    model.Inputs.Remove("sampleLineGroupHandle");
    result = model.Read();
    Check((int?)result["stationsChecked"] == 2, "DREF uses the applied assemblies without calling SortedStations");
    model.Inputs["stationPlan"] = new[] { (main.BaselineGuid.ToString(), "1.0000123456789"), (Guid.NewGuid().ToString(), "2") };
    result = model.Read();
    Check((int?)result["stationsChecked"] == 1 && (string?)result["coverage"] == "partial" && result["unmatchedPlan"]!.AsArray().Count == 1
      && (string?)result["snaps"]?[0]?["requested"] == "1.0000123456789", "plan needs an exact baseline and a round-trip key");
    model.Inputs["stationPlan"] = new[] { (main.BaselineGuid.ToString(), "1,23") };
    Check((bool?)model.Read()["success"] == false, "reject a locale-dependent raw station");
    model.Inputs.Remove("stationPlan");
    corridor.IsReferenceObject = false;
    result = model.Read();
    Check((int?)result["baselineReadErrors"] == 1 && (string?)result["coverage"] == "unknown",
      "an unreadable station list is not a verified empty selection");
    Console.WriteLine("PASS section coverage, individual failures, code evidence, ties, limits and DREF station selection");
  }
}
