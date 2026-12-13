using System.Text.Json.Nodes;
using Autodesk.Civil.DatabaseServices;

namespace RecipeFixtures;

internal static partial class Cases
{
  private static void StationEquations()
  {
    var road = new Civil3DMcpPlugin.RoadMath();
    var scale = road.Stationing(0, 400, 400, [(100d, 100d, 50d, true), (200d, 150d, 240d, false), (300d, 140d, 300d, true)]);
    Check(scale.RawCandidates(80).SequenceEqual([80, 130])
      && scale.RawCandidates(145).SequenceEqual([195, 295])
      && scale.RawCandidates(100).SequenceEqual([100, 150])
      && scale.RawCandidates(240).SequenceEqual([200])
      && scale.RawCandidates(270).Count == 0 && scale.RawCandidates(400).Single() == 400,
      "station jumps, both equation endpoints, decreasing station numbers and gaps");
    Check(road.Stationing(10, 20, 20, [(15, 15, 15, true)]).RawCandidates(15).Single() == 15,
      "one raw station for two equivalent segment ends");
    Check(road.StationRange(10, 10.3, 0.1, 4).SequenceEqual([10, 10.1, 10.2, 10.3])
      && road.StationRange(15, 27, 10, 3).SequenceEqual([15, 25, 27])
      && road.StationRange(1, 1, 2, 1).Single() == 1, "inclusive arithmetic grid without duplicates");
    static void Invalid(Action action)
    {
      try { action(); Check(false, "accepted an inconsistent stationing model or grid"); }
      catch (ArgumentException) { }
    }
    Invalid(() => road.Stationing(0, 200, 200, [(100, 100, 50, true)]));
    Invalid(() => road.Stationing(0, 200, 150, [(100, 99, 50, true)]));
    Invalid(() => road.Stationing(0, 200, 150, [(100, 100, 50, true), (100, 50, 50, true)]));
    Invalid(() => road.StationRange(1, 5, 0, 5));
    Invalid(() => road.StationRange(1, 5, 1, 4));
    Invalid(() => road.StationRange(100, 101, double.Epsilon, 4));

    var rng = new Random(550);
    for (var n = 0; n < 300; n++)
    {
      // Enumerate the actual printed number for each whole station in each
      // direction, including back and ahead at each equation.
      var equations = new List<(double, double, double, bool)>();
      var expected = new HashSet<(int raw, int label)>();
      int label = -10, dir = 1;
      for (int raw = -10; raw <= 100; raw++)
      {
        expected.Add((raw, label));
        if (rng.Next(10) == 1)
        {
          int after = rng.Next(-35, 115);
          dir = rng.Next(2) == 0 ? 1 : -1;
          equations.Add((raw, label, after, dir > 0));
          label = after;
          expected.Add((raw, label));
        }
        if (raw != 100) label += dir;
      }
      equations.Reverse();
      var model = road.Stationing(-10, 100, label, equations);
      for (var value = -80; value <= 160; value++)
        Check(model.RawCandidates(value).SequenceEqual(
          expected.Where(item => item.label == value).Select(item => (double)item.raw).Order()),
          "station inverse agrees with a full forward enumeration");
    }
    Console.WriteLine("PASS 300 generated station equation sequences and inclusive grids");
  }

  private static void RoadSamples(Recipes recipes)
  {
    StationEquations();
    var model = recipes.Create("alignments/road_samples");
    var axis = new Alignment { EndingStationWithEquations = 160 };
    axis.StationEquations.Add(new(100, 100, 60, StationEquationType.Increasing));
    var axisId = model.Database.Add(0x10, axis);
    int reads = 0;
    var profile = new Profile {
      Name = "Design", AlignmentId = axisId, EndingStation = 150,
      Elevations = s => { reads++; return 100 + 0.015 * s; }
    };
    model.Database.Add(0x20, profile);
    var terrain = new TinSurface {
      Name = "Ground", Elevations = (x, y) => y < 0 ? throw new Autodesk.Civil.PointNotOnEntityException() : 80 + x / 10 + y / 100
    };
    var top = new TinSurface { Name = "Road", Elevations = (x, y) => 81 + x / 10 + y / 100 };
    model.Database.Add(0xAB, terrain);
    model.Database.Add(0xAC, top);
    model.Inputs["alignmentHandle"] = "10";
    model.Inputs["profileHandle"] = "20";
    model.Inputs["surfaceHandles"] = new[] { "ab", "AC" };
    model.Inputs["offsets"] = new[] { -3d, 3 };
    model.Inputs["startStation"] = 0d;
    model.Inputs["endStation"] = 150d;
    model.Inputs["step"] = 50d;
    model.Inputs["limit"] = 2;
    var result = model.Read();
    static JsonNode? Value(JsonNode data, int index, string column)
    {
      var columns = data["columns"]!.AsArray().Select(c => (string)c!).ToList();
      return data["rows"]![index]![columns.IndexOf(column)];
    }
    static JsonNode Stats(JsonNode data, string column) =>
      data["statistics"]!.AsArray().Single(row => (string?)row!["column"] == column)!;
    Check(reads == 4 && (int?)result["totalRows"] == 8 && (int?)result["completeRows"] == 4
      && (int?)result["nextRowOffset"] == 2 && (int?)result["issueCounts"]?["outsideTIN:AB"] == 4
      && (string?)result["status"] == "partial", "one profile evaluation per station, all offsets and surfaces, tiny detail page");
    Check((double?)Value(result, 0, "axisProfileZ") == 100 && (double?)Value(result, 1, "axisProfileZ") == 100
      && (double?)Value(result, 1, "z:AB") == 80.03 && Value(result, 0, "z:AB") == null
      && (double?)Value(result, 1, "delta:AC-AB") == 1 && Value(result, 0, "delta:AC-AB") == null
      && (int?)Stats(result, "delta:AC-AB")["valid"] == 4 && (int?)Stats(result, "z:AC")["maxRow"] == 7,
      "TIN deltas require both surfaces, and axis profile is independent of offset");
    model.Inputs["view"] = "summary";
    var summary = model.Read();
    Check(JsonNode.DeepEquals(summary["statistics"], result["statistics"]) && summary["rows"]!.AsArray().Count == 0,
      "summary and table have identical measurement scope");
    model.Inputs["view"] = "archive";
    model.ResultFilesEnabled = false;
    var before = reads;
    Check((bool?)model.Read()["success"] == false && reads == before && model.StoredRows == null,
      "disabled file output is reported before measurements");
    model.ResultFilesEnabled = true;
    var saved = model.Read();
    Check((int?)saved["archive"]?["rows"] == 8 && (int?)saved["observedRows"] == 8 && reads - before == 4
      && saved["nextRowOffset"] == null && saved["rows"]!.AsArray().Count == 0
      && JsonNode.DeepEquals(saved["statistics"], summary["statistics"]) &&
      (int?)model.StoredRows![7]!["index"] == 7 && (string?)model.StoredRows[7]!["stationKey"] == "150"
      && (double?)model.StoredRows[7]!["delta:AC-AB"] == 1 && (string?)model.StoredRows[6]!["issues"]![0] == "outsideTIN:AB",
      "archive contains full named rows past the inline limit, including failed readings, without a second profile read");
    model.Inputs["view"] = "issues";
    model.Inputs["rowOffset"] = 2;
    result = model.Read();
    Check((int?)result["eligible"] == 4 && (int?)Value(result, 0, "index") == 4 && (int?)Value(result, 1, "index") == 6
      && result["nextRowOffset"] == null, "issues have their own ordinal and keep the original row index");
    foreach (var key in new[] { "step", "startStation", "endStation", "offsets", "limit", "rowOffset", "view" })
      model.Inputs.Remove(key);
    model.Inputs["reportedStations"] = new[] { 70d, 10, 170, 150 };
    result = model.Read();
    Check((string?)Value(result, 0, "candidateKeys")?[0] == "70" && (string?)Value(result, 0, "candidateKeys")?[1] == "110"
      && Value(result, 0, "stationKey") == null && Value(result, 0, "z:AC") == null
      && (string?)Value(result, 1, "stationKey") == "10" && (string?)Value(result, 2, "issues")?[0] == "noStation"
      && (string?)Value(result, 3, "stationKey") == "190" && Value(result, 3, "axisProfileZ") == null
      && (double?)Value(result, 3, "z:AC") == 100, "ambiguous labels cannot select a branch, partial profile still permits ground reads");
    axis.EndingStationWithEquations = 159;
    Check((bool?)model.Read()["success"] == false, "refuse inconsistent equations when resolving reported values");
    model.Inputs.Remove("reportedStations");
    model.Inputs["samplePoints"] = new (double, double)[] { (201, 0), (20, 3.5) };
    result = model.Read();
    Check((int?)result["rowsWithXY"] == 2 && (int?)result["rowsOnAlignment"] == 1
      && (int?)Stats(result, "z:AC")["valid"] == 2 && (double?)Value(result, 1, "offset") == 3.5,
      "original XY is independent evidence even when projection leaves the axis");
    model.Inputs.Remove("samplePoints");
    model.Inputs["stations"] = new[] { 20.25 };
    model.Inputs["offsets"] = new[] { 30d };
    result = model.Read();
    Check(Value(result, 0, "axisProfileZ") != null && Stats(result, "z:AB")["min"] == null
      && (int?)result["rowsWithXY"] == 0, "failed offset leaves the axis elevation and no false terrain zero");
    model.Inputs.Remove("offsets");
    terrain.IsReferenceObject = true;
    terrain.IsReferenceStale = true;
    top.IsOutOfDate = true;
    result = model.Read();
    Check((string?)result["status"] == "sourceWarning" && result["sourceWarnings"]!.AsArray().Count == 2,
      "complete coverage cannot hide stale inputs");
    model.Inputs["surfaceHandles"] = new[] { "AB", "0AB" };
    Check((bool?)model.Read()["success"] == false, "distinct text cannot name the same TIN twice");
    model.Inputs.Remove("surfaceHandles");
    profile.AlignmentId = ObjectId.Null;
    Check((bool?)model.Read()["success"] == false && model.Transaction.WriteOpens == 0, "wrong parent never sampled");
    Console.WriteLine("PASS station and XY batches, mixed TIN coverage, ambiguous labels, independent profile and surface heights");
  }
}
