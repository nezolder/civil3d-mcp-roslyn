using System.Text.Json.Nodes;
using Autodesk.Civil.DatabaseServices;

namespace Autodesk.Civil.DatabaseServices
{
  public enum SuperelevationType { NotSupported = 1, Superelevation, Cant }
  public enum SuperelevationCrossSegmentType
  {
    LeftOutShoulderCrossSlope, LeftOutLaneCrossSlope, LeftInShoulderCrossSlope, LeftInLaneCrossSlope,
    RightOutShoulderCrossSlope = 256, RightOutLaneCrossSlope, RightInShoulderCrossSlope, RightInLaneCrossSlope
  }
  public enum SuperelevationCriticalStationType { BeginAlignment, EndNormalCrown, LevelCrown, ReverseCrown, BeginFullSuper, EndFullSuper, BeginNormalCrown, EndAlignment }
  public sealed record SuperelevationCurve(string Name, double StartStation, double EndStation);
  public sealed class SuperelevationCriticalStation
  {
    public double Station { get; init; }
    public SuperelevationCriticalStationType StationType { get; init; }
    public string TransitionRegionType => "In";
    public string SuperelevationCurveName { get; init; } = "";
    // Ratios as in Civil. A segment that is not here throws, like an unset slope.
    public Dictionary<SuperelevationCrossSegmentType, double> Slopes { get; } = new();
    public double GetSlope(SuperelevationCrossSegmentType type) =>
      Slopes.TryGetValue(type, out var slope) ? slope : throw new InvalidOperationException();
    public bool IsGradeBreak(SuperelevationCrossSegmentType type) => false;
  }
  public partial class Alignment
  {
    public SuperelevationType SuperelevationType { get; set; } = SuperelevationType.Superelevation;
    public List<SuperelevationCurve> SuperelevationCurves { get; } = new();
    public List<SuperelevationCriticalStation> SuperelevationCriticalStations { get; } = new();
    public Func<double, SuperelevationCrossSegmentType, double>? CrossSlopes { get; set; }
    public double GetCrossSlopeAtStation(double station, SuperelevationCrossSegmentType type, bool applySmoothing) =>
      station < StartingStation || station > EndingStation ? throw new ArgumentException("station")
        : CrossSlopes != null && !applySmoothing ? CrossSlopes(station, type) : throw new InvalidOperationException();
  }
}

namespace RecipeFixtures
{
  internal static partial class Cases
  {
    private static void Superelevation(Recipes recipes)
    {
      const SuperelevationCrossSegmentType Left = SuperelevationCrossSegmentType.LeftOutLaneCrossSlope,
        Right = SuperelevationCrossSegmentType.RightOutLaneCrossSlope, Shoulder = SuperelevationCrossSegmentType.LeftOutShoulderCrossSlope;
      var model = recipes.Create("alignments/superelevation_audit");
      var axis = new Alignment { Name = "Road", EndingStation = 500 };
      var axisId = model.Database.Add(0x10, axis);
      model.Database.Add(0x20, new Profile { Name = "Design", AlignmentId = axisId, EndingStation = 500, Grade = 0.003 });
      SuperelevationCriticalStation Add(double station, SuperelevationCriticalStationType type, double? left, double? right)
      {
        var item = new SuperelevationCriticalStation { Station = station, StationType = type };
        if (left.HasValue) item.Slopes[Left] = left.Value;
        if (right.HasValue) item.Slopes[Right] = right.Value;
        axis.SuperelevationCriticalStations.Add(item);
        return item;
      }
      // A right-hand curve: the left lane turns from -2.5 % through zero to +5 %.
      // Written independently of the recipe's own interpolation.
      static double Slope(double s, SuperelevationCrossSegmentType type) => type switch
      {
        Left => s <= 100 ? -0.025 : s < 190 ? -0.025 + 0.075 * (s - 100) / 90 : s <= 300 ? 0.05 : s < 390 ? 0.05 - 0.075 * (s - 300) / 90 : -0.025,
        Right => s <= 160 ? -0.025 : s < 190 ? -0.025 - 0.025 * (s - 160) / 30 : s <= 300 ? -0.05 : s < 330 ? -0.05 + 0.025 * (s - 300) / 30 : -0.025,
        _ => throw new InvalidOperationException()
      };
      model.Inputs["alignmentHandle"] = "10";

      Add(500, SuperelevationCriticalStationType.EndAlignment, null, null);
      Add(0, SuperelevationCriticalStationType.BeginAlignment, null, null);
      var none = model.Read();
      Check((string?)none["status"] == "noSuperelevation" && !(bool)none["superelevationConfigured"]!
        && (int?)none["criticalTotal"] == 2, "an alignment without superelevation is a clear answer, not an error");
      // A new alignment as Civil 3D 2025 makes it: a curve for the bend and the two ends with zero slopes.
      axis.SuperelevationCriticalStations.Clear();
      axis.SuperelevationCurves.Add(new("Curve.1", 100, 390));
      Add(0, SuperelevationCriticalStationType.BeginAlignment, 0, 0);
      Add(500, SuperelevationCriticalStationType.EndAlignment, 0, 0);
      model.Inputs["flatCrossSlopePercent"] = 0.5;
      model.Inputs["maxCrossSlopePercent"] = 4.0;
      none = model.Read();
      Check((string?)none["status"] == "noSuperelevation" && !(bool)none["superelevationConfigured"]! && (int?)none["findingTotal"] == 0
        && (int?)none["curveCount"] == 1, "the entries that Civil makes by itself are not a superelevation");
      model.Inputs.Remove("flatCrossSlopePercent");
      model.Inputs.Remove("maxCrossSlopePercent");
      axis.SuperelevationCurves.Clear();

      axis.SuperelevationCriticalStations.Clear();
      axis.CrossSlopes = Slope;
      axis.SuperelevationCurves.Add(new("Curve.1", 100, 390));
      Add(500, SuperelevationCriticalStationType.EndAlignment, -0.025, -0.025);
      Add(0, SuperelevationCriticalStationType.BeginAlignment, -0.025, -0.025);
      Add(100, SuperelevationCriticalStationType.EndNormalCrown, -0.025, -0.025);
      Add(130, SuperelevationCriticalStationType.LevelCrown, 0, null);
      Add(160, SuperelevationCriticalStationType.ReverseCrown, 0.025, -0.025);
      Add(190, SuperelevationCriticalStationType.BeginFullSuper, 0.05, -0.05);
      Add(300, SuperelevationCriticalStationType.EndFullSuper, 0.05, -0.05);
      Add(330, SuperelevationCriticalStationType.ReverseCrown, 0.025, -0.025);
      Add(390, SuperelevationCriticalStationType.BeginNormalCrown, -0.025, -0.025);
      var plain = model.Read();
      Check((string?)plain["status"] == "inspection" && (int?)plain["issueCount"] == 0 && (int?)plain["criticalTotal"] == 9
        && plain["segmentColumns"]!.ToJsonString() == "[\"leftOutsideLane\",\"rightOutsideLane\"]"
        && (string?)plain["criticalStations"]![0]!["stationKey"] == "0" && plain["criticalStations"]![2]!["slopes"]![1] == null
        && (double?)plain["criticalStations"]![2]!["slopes"]![0] == 0, "stations sorted, unset slope stays null and is not zero");
      Check((int?)plain["transitionTotal"] == 7 && (int?)plain["midpointsChecked"] == 15
        && Math.Abs((double)plain["largestLaneSlopes"]!["leftOutsideLane"]!["percent"]! - 5) < 1e-9,
        "seven changing stretches, every midpoint compared with Civil");
      Check((string?)plain["transitions"]![4]!["zeroKey"] == "360", "zero crossing inside one long transition");
      Check((string?)plain["transitions"]![0]!["zeroKey"] == "130" && (string?)plain["transitions"]![1]!["zeroKey"] == "130"
        && plain["transitions"]![2]!["zeroKey"] == null, "a level station between two transitions is named in both");

      model.Inputs["flatCrossSlopePercent"] = 0.5;
      model.Inputs["rotatedWidth"] = 3.5;
      model.Inputs["minEdgeSlopePercent"] = 0.3;
      model.Inputs["maxEdgeSlopePercent"] = 0.5;
      model.Inputs["maxCrossSlopePercent"] = 4.0;
      var checkedOnce = model.Read();
      JsonNode[] Findings(JsonNode data, string kind) => data["findings"]!.AsArray().Where(f => (string?)f!["kind"] == kind).ToArray()!;
      var flat = Findings(checkedOnce, "flatZone");
      Check((string?)checkedOnce["status"] == "findings" && flat.Length == 2
        && Math.Abs(double.Parse((string)flat[0]["startKey"]!, System.Globalization.CultureInfo.InvariantCulture) - 124) < 1e-6
        && Math.Abs((double)flat[0]["length"]! - 12) < 1e-6 && (double?)flat[0]["detail"]!["flattestPercent"] == 0
        && Math.Abs((double)flat[1]["length"]! - 12) < 1e-6, "one flat zone across the level station, one inside a transition");
      // 2.5 points over 30 with 3.5 wide: 0.29 %, below the smallest allowed 0.3 %.
      Check(Findings(checkedOnce, "edgeSlopeLow").Length == 7 && Findings(checkedOnce, "edgeSlopeHigh").Length == 0
        && Math.Abs((double)checkedOnce["transitions"]![0]!["edgeSlopePercent"]! - 2.5 * 3.5 / 30) < 1e-9, "relative slope of the edge");
      Check((int?)checkedOnce["findingCounts"]!["crossSlope"] == 4, "both lanes at both ends of full superelevation");
      // Lanes that the road does not have read as 0 at every station (Civil 3D 2025).
      const SuperelevationCrossSegmentType Inside = SuperelevationCrossSegmentType.LeftInLaneCrossSlope;
      foreach (var item in axis.SuperelevationCriticalStations) item.Slopes[Inside] = 0;
      var withInside = model.Read();
      Check(withInside["zeroSegments"]!.ToJsonString() == "[\"leftInsideLane\"]"
        && withInside["segmentColumns"]!.ToJsonString() == plain["segmentColumns"]!.ToJsonString()
        && withInside["findingCounts"]!.ToJsonString() == checkedOnce["findingCounts"]!.ToJsonString()
        && checkedOnce["zeroSegments"]!.AsArray().Count == 0, "a lane at 0 everywhere is named and not called flat");
      foreach (var item in axis.SuperelevationCriticalStations) item.Slopes.Remove(Inside);
      model.Inputs["minEdgeSlopePercent"] = 0.2;
      model.Inputs["maxCrossSlopePercent"] = 5.0;
      model.Inputs["flatCrossSlopePercent"] = double.NaN;
      Check((string?)model.Read()["status"] == "withinLimits", "exact limits pass");

      model.Inputs["profileHandle"] = "20";
      model.Inputs["minResultantSlopePercent"] = 0.5;
      var wet = model.Read();
      var low = Findings(wet, "resultantSlope");
      // With 0.3 % along the road the cross slope must be at least 0.4 %: 4.8 before and after each zero, on a 5 m grid.
      Check(low.Length == 2 && (string?)low[0]["startKey"] == "130" && (string?)low[1]["startKey"] == "360"
        && Math.Abs((double)low[0]["detail"]!["lowestPercent"]! - 0.3) < 1e-9 && (double?)low[0]["detail"]!["crossPercent"] == 0,
        "resultant uses both slopes");
      model.Inputs["sampleStep"] = 1.0;
      Check((double?)Findings(model.Read(), "resultantSlope")[0]["length"] == 8, "a finer grid shows the length of the zone");
      model.Inputs["startStation"] = 200.0;
      model.Inputs["endStation"] = 290.0;
      Check((string?)model.Read()["status"] == "withinLimits", "checks stay inside the requested range");
      // No critical station lies between 200 and 290, and the lanes are at 5 % all along.
      model.Inputs["maxCrossSlopePercent"] = 4.0;
      var inside = model.Read();
      Check(Findings(inside, "crossSlope").Length == 4
        && (string?)Findings(inside, "crossSlope")[0]["startKey"] == "200"
        && Math.Abs((double)inside["largestLaneSlopes"]!["leftOutsideLane"]!["percent"]! - 5) < 1e-9, "a part without critical stations is checked at its ends");
      model.Inputs["startStation"] = 145.0;
      model.Inputs["endStation"] = 181.0;
      var rising = model.Read();
      Check(Findings(rising, "crossSlope").Length == 2 && (string?)Findings(rising, "crossSlope")[0]["startKey"] == "181"
        && Math.Abs((double)Findings(rising, "crossSlope")[0]["detail"]!["percent"]! - 4.25) < 1e-9, "slope at the end of the part, inside a transition");
      model.Inputs["maxCrossSlopePercent"] = 5.0;
      model.Inputs["minEdgeSlopePercent"] = 0.3;
      model.Inputs["startStation"] = 190.0;
      model.Inputs["endStation"] = 300.0;
      var full = model.Read();
      Check((int?)full["transitionTotal"] == 0 && (string?)full["status"] == "withinLimits", "transitions that only touch the part are left out");
      model.Inputs["endStation"] = 301.0;
      Check(Findings(model.Read(), "edgeSlopeLow").Length == 2, "a transition that reaches into the part is checked");
      model.Inputs["minEdgeSlopePercent"] = 0.2;
      foreach (var key in new[] { "startStation", "endStation", "sampleStep", "profileHandle", "minResultantSlopePercent" }) model.Inputs.Remove(key);

      model.Inputs["stations"] = new[] { 145.0, 600 };
      var asked = model.Read();
      Check(Math.Abs((double)asked["requested"]![0]!["slopes"]![0]! - 1.25) < 1e-9 && asked["requested"]![1]!["slopes"]![0] == null
        && (string?)asked["status"] == "partial", "asked stations read from Civil, outside is unknown");
      model.Inputs.Remove("stations");
      axis.CrossSlopes = (s, type) => s > 330 && s < 390 ? 0 : Slope(s, type);
      var bent = model.Read();
      Check((string?)bent["status"] == "partial" && (string?)bent["issues"]![0]!["kind"] == "notLinear", "a slope that is not linear is not judged silently");
      axis.CrossSlopes = Slope;
      Add(300, SuperelevationCriticalStationType.ReverseCrown, 0.02, null).Slopes[Shoulder] = -0.04;
      var jump = model.Read();
      Check(Findings(jump, "slopeJump").Length == 1 && jump["segmentColumns"]!.AsArray().Count == 3, "a step at one station is a finding, shoulders are listed");

      model.Inputs["profileHandle"] = "20";
      ((Profile)model.Database.Objects[new(new(0x20))]).AlignmentId = ObjectId.Null;
      Check(!(bool)model.Read()["success"]!, "a profile of another alignment is refused");
      model.Inputs.Remove("profileHandle");
      foreach (var (key, value) in new (string, object)[] { ("maxCrossSlopePercent", -1.0), ("rotatedWidth", double.NaN), ("minEdgeSlopePercent", 9.0), ("limit", 0), ("minResultantSlopePercent", 1.0) })
      {
        var had = model.Inputs.TryGetValue(key, out var old);
        model.Inputs[key] = value;
        Check(!(bool)model.Read()["success"]!, "refused input " + key);
        if (had) model.Inputs[key] = old!; else model.Inputs.Remove(key);
      }
      axis.SuperelevationType = SuperelevationType.Cant;
      Check(!(bool)model.Read()["success"]! && model.Transaction.WriteOpens == 0, "rail cant refused, nothing opened for write");
      Console.WriteLine("PASS superelevation table, transitions, flat zones, edge and resultant slopes, jumps and incomplete values");
    }
  }
}
