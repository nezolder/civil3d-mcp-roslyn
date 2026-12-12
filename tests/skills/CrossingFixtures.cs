using Autodesk.Civil.DatabaseServices;

namespace RecipeFixtures;

public enum FileOpenMode { OpenForReadAndAllShare }
public sealed partial class Database : IDisposable
{
  public Database() { }
  public Database(bool defaults, bool noDocument) { }
  public string Filename { get; set; } = Path.GetFullPath("active.dwg");
  public string FingerprintGuid { get; set; } = Guid.NewGuid().ToString("B");
  public Database TransactionManager => this;
  public Transaction StartOpenCloseTransaction() => new(this);
  internal static Database? Saved;
  public void ReadDwgFile(string path, FileOpenMode mode, bool allowConversion, string? password)
  {
    if (Saved == null || Saved.Filename != path) throw new InvalidOperationException("Unexpected file");
    Filename = path;
    FingerprintGuid = Saved.FingerprintGuid;
    foreach (var item in Saved.Objects) Objects.Add(item.Key, item.Value);
  }
  public void CloseInput(bool flag) { }
  public void Dispose() { }
}

public sealed partial class SampleLine
{
  public sealed record Vertex(Point2d Location);
  public List<Vertex> Vertices { get; } = new();
}

public sealed partial class BaselineRegion
{
  private readonly List<double> _added = new();
  public double[] AdditionalStations() => _added.ToArray();
  public void AddStation(double station, string description)
  {
    if (station < StartStation || station > EndStation) throw new ArgumentOutOfRangeException(nameof(station));
    _added.Add(station);
  }
}

internal static partial class Cases
{
  private static void CrossingPlans(Recipes recipes)
  {
    var model = recipes.Create("corridors/add_sample_line_stations_to_corridor");
    var corridor = AddCorridor(model);
    // Same handle, different drawing. The synthetic side database uses an
    // existing file path for the path check. No file is opened by the stub.
    model.Database.Add(0x20, new SampleLineGroup { Name = "Unrelated" });
    var saved = new Database { Filename = typeof(Model).Assembly.Location };
    var group = new SampleLineGroup { Name = "Sections" };
    saved.Add(0x20, group);
    var line = new SampleLine(901) { Name = "L01" };
    line.Vertices.AddRange([new(new(25.125, -5)), new(new(25.125, 5))]);
    group.Lines.Add(saved.Add(0x21, line));
    model.Inputs["sampleLineGroupHandle"] = "20";
    model.Inputs["sampleLineDrawingPath"] = saved.Filename;
    model.Inputs["planOnly"] = true;
    model.Inputs["planLimit"] = 1;
    model.Inputs["rebuild"] = true;
    corridor.IsOutOfDate = true;
    var main = new Baseline { Alignment = model.Database.Add(0x30, new Alignment()) };
    var side = new Baseline { Alignment = model.Database.Add(0x31, new Alignment { Origin = 50 }) };
    main.BaselineRegions.Add(new() { EndStation = 25.125 });
    main.BaselineRegions.Add(new() { StartStation = 25.125 });
    side.BaselineRegions.Add(new());
    corridor.Baselines.AddRange([main, side, new() { FeatureBased = true }]);
    main.BaselineRegions[0].AppliedAssemblies.Values.Add(25.12);
    Database.Saved = saved;
    try
    {
      var first = model.Read();
      Check((int?)first["stationsPlanned"] == 2 && (int?)first["stationsAdded"] == 0 && (int?)first["stationPlanCount"] == 2
        && (int?)first["nextPlanOffset"] == 1 && (bool?)first["stationPlanComplete"] == false && model.Transaction.WriteOpens == 0
        && corridor.IsOutOfDate, "planning includes already-present crossings without opening for write or rebuilding");
      Check((string?)first["source"]?["fingerprintGuid"] == saved.FingerprintGuid
        && (string?)first["target"]?["fingerprintGuid"] == model.Database.FingerprintGuid
        && (string?)first["sampleLineHandlesByRow"]?[0]?[0] == "21", "source identity travels separately from the target");
      model.Inputs["planOffset"] = 1;
      var last = model.Read();
      Check(last["nextPlanOffset"] == null && (string?)last["stationPlan"]?[0]?["baselineGuid"] != (string?)first["stationPlan"]?[0]?["baselineGuid"],
        "readback plan page selection");
      model.Inputs["planOnly"] = false;
      Check((bool?)model.Read()["success"] == false && model.Transaction.WriteOpens == 0, "a later page cannot apply a partial plan");
      model.Inputs.Remove("planOffset");
      model.Inputs.Remove("planLimit");
      var applied = model.Read();
      Check((int?)applied["stationsAdded"] == 2 && (bool?)applied["rebuilt"] == true && !corridor.IsOutOfDate
        && main.BaselineRegions[0].AdditionalStations().Length == 0 && main.BaselineRegions[1].AdditionalStations().Single() == 25.125
        && side.BaselineRegions[0].AdditionalStations().Single() == 75.125,
        "shared region endpoint and same-name baselines use the right GUID and region");
      var repeated = model.Read();
      Check((int?)repeated["stationsAdded"] == 0 && (int?)repeated["stationPlanCount"] == 2 && model.Transaction.WriteOpens == 1,
        "a repeated plan contains both stations but opens no additional objects for write");
      var readback = recipes.Create("corridors/corridor_section_check");
      var target = AddCorridor(readback);
      target.Baselines.AddRange([main, side]);
      main.Built = [25.125];
      main.Applied[25.125] = Lane();
      side.Built = [75.125];
      side.Applied[75.125] = Lane();
      readback.Inputs["stationPlan"] = repeated["stationPlan"]!.AsArray()
        .Select(row => ((string)row!["baselineGuid"]!, (string)row["stationKey"]!)).ToArray();
      var checkedPlan = readback.Read();
      Check((string?)checkedPlan["coverage"] == "complete" && (int?)checkedPlan["stationsChecked"] == 2
        && main.ReadAt.Single() == 25.125 && side.ReadAt.Single() == 75.125,
        "the exact plan passes directly to the check without any sample line group in the target database");
    }
    finally { Database.Saved = null; }
    Console.WriteLine("PASS sample-line plans and independent readback on same-name baselines in separate drawing fixtures");
  }
}
