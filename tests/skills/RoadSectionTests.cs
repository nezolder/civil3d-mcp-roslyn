using Autodesk.Civil.DatabaseServices;
using Civil3DMcpPlugin;

namespace RecipeFixtures;

internal static partial class Cases
{
  private static void RoadSections(Recipes recipes)
  {
    var road = new RoadMath();
    var geometry = road.Section();
    var separate = geometry.AddPart("AA");
    separate.Inner(0, 100);
    var other = geometry.AddPart("AA");
    other.Outer(-3.5, 99.93);
    Check(geometry.Measure("left", true).Status == "differentParts", "same handle cannot join different occurrences");
    other.Inner(0, 100);
    other.Inner(0, 100);
    Check(geometry.Measure("left").Status == "noDirectLink" &&
      geometry.Measure("left", true) is { Direct: false, Width: 3.5 }, "an endpoint chord needs explicit selection");
    other.Link(-3.5, 99.93, 0, 100);
    var left = geometry.Measure("left");
    Check(left.Direct == true && Math.Abs(left.SlopePercent!.Value + 2) < 1e-10,
      "reversed link point order still measures falling outwards on the left");
    other.Outer(-6, 99.8);
    Check(geometry.Measure("left") == left && geometry.Measure("left", true).Status == "ambiguous",
      "direct evidence disambiguates a second code");
    other.Link(-6, 99.8, 0, 100);
    Check(geometry.Measure("left").Status == "ambiguous" && geometry.Measure("right").Status == "missingOuter",
      "two links on one side never manufacture a measurement");
    var invalid = road.Section();
    var inverted = invalid.AddPart(null);
    inverted.Inner(1, 100);
    inverted.Outer(0.5, 98);
    Check(invalid.Measure("right", true).Status == "reversed", "wrong ordering");
    inverted.Outer(1, 98);
    Check(invalid.Measure("right", true).Status == "zeroWidth", "vertical edge");
    try { inverted.Outer(1, double.NaN); throw new InvalidOperationException("Accepted NaN elevation"); }
    catch (ArgumentException) { }
    var planar = road.Section();
    var strip = planar.AddPart("AA");
    var start = new SectionGeometry.Point(0, 100, 0, 0);
    var edge = new SectionGeometry.Point(3, 99.94, 0, -3);
    strip.Inner(start);
    strip.Outer(edge);
    strip.Link(start, edge with { X = 1 });
    Check(planar.Measure("right").Status == "noDirectLink", "equal offset and Z do not imply coincident XY");
    strip.Link(edge, start with { X = 1e-10 });
    Check(planar.Measure("right") is { Direct: true, Width: 3 }, "allow small endpoint noise in plan");
    try { strip.Outer(edge with { Y = null }); throw new InvalidOperationException("Accepted a single ordinate"); }
    catch (ArgumentException) { }
    try { strip.Inner(start with { X = double.PositiveInfinity }); throw new InvalidOperationException("Accepted infinite X"); }
    catch (ArgumentException) { }
    SectionGeometry.Measurement LinkResult(params SectionGeometry.Point[] vertices)
    {
      var test = road.Section();
      test.AddPart("AA").CodedLink(vertices);
      return test.MeasureLink("right");
    }
    Check(LinkResult(start).Status == "incompleteLink" && LinkResult(start, start).Status == "zeroWidth"
      && LinkResult(edge, edge with { Offset = -1 }).Status == "crossing"
      && LinkResult(start, edge, edge with { Offset = 5 }).Status == "multiSegment"
      && LinkResult(start, edge with { Offset = -2 }).Status == "missingLink",
      "a measurement needs a whole link on the requested side");
    var shared = road.Section();
    foreach (var _ in new[] { 1, 2 }) shared.AddPart("AA").CodedLink([start, edge]);
    Check(shared.MeasureLink("right").Status == "ambiguous", "duplicate links are distinct physical items");
    var random = new Random(927);
    for (var i = 0; i < 1000; i++)
    {
      var test = road.Section();
      var lane = test.AddPart("A");
      var sign = i % 2 == 0 ? 1 : -1;
      var width = 0.5 + 6 * random.NextDouble();
      var grade = -10 + 20 * random.NextDouble();
      var inner = 2 * random.NextDouble();
      var z = 90 + random.NextDouble();
      var outer = inner + width;
      lane.Inner(sign * inner, z);
      lane.Outer(sign * outer, z + grade / 100 * width);
      lane.Link(sign * inner, z, sign * outer, z + grade / 100 * width);
      SectionGeometry.Point a = new(sign * inner, z), b = new(sign * outer, z + grade / 100 * width);
      lane.CodedLink((i & 2) == 0 ? [a, b] : [b, a]);
      var m = test.Measure(sign == 1 ? "right" : "left");
      Check(m == test.MeasureLink(sign == 1 ? "right" : "left"),
        "point-pair and whole-link measurements agree under either vertex order");
      Check(Math.Abs(m.Width!.Value - width) < 1e-10 && Math.Abs(m.SlopePercent!.Value - grade) < 1e-9,
        "known slope and width independent of side and inner offset");
    }

    var model = recipes.Create("corridors/road_section");
    var corridor = AddCorridor(model);
    var profile = new Profile { Entities = { new ProfileParabolaSymmetric() } };
    var baseline = new Baseline
    {
      Alignment = model.Database.Add(0x20, new Alignment()),
      Profile = model.Database.Add(0x21, profile),
      Built = [10, 20, 30, 40, 50, 60, 70, 80, 90]
    };
    corridor.Baselines.Add(baseline);
    baseline.BaselineRegions.Add(new() { EndStation = 70 });
    baseline.BaselineRegions.Add(new() { StartStation = 70 });
    var laneId = model.Database.Add(0x23, new Subassembly());
    var rightId = model.Database.Add(0x24, new Subassembly());
    var assembly = model.Database.Add(0x25, new Assembly());
    foreach (var station in baseline.Built)
    {
      var applied = new AppliedAssembly { AssemblyId = assembly };
      foreach (var direction in new[] { -1, 1 })
      {
        var sub = new AppliedSubassembly { SubassemblyId = direction < 0 ? laneId : rightId };
        var rise = direction < 0 || station == 10 ? -0.06 : station == 30 ? 0.12 : 0.03;
        sub.Points.AddRange([new(0, 0, "Crown"), new(direction * 3, rise, "ETW")]);
        sub.Links.Add(new("Top", sub.Points[1], sub.Points[0]));
        applied.Subs.Add(sub);
      }
      baseline.Applied[station] = applied;
    }
    var input = model.Inputs;
    input["innerCode"] = "Crown";
    input["outerCode"] = "etw";
    input["leftTargetPercent"] = -2.0;
    input["rightTargetPercent"] = -2.0;
    Check((bool?)model.Read()["success"] == false, "caller selects tolerance in points");
    input["tolerancePoints"] = 0.05;
    var result = model.Read();
    Check((string?)result["coverage"] == "complete" && (int?)result["measured"] == 18 && (int?)result["runCount"] == 3
      && (int?)result["statistics"]?[0]?["outside"] == 0 && (int?)result["statistics"]?[1]?["outside"] == 8,
      "only the right side deviates and the shared region endpoint breaks both runs");
    Check((string?)result["deviations"]?[0]?["first"] == "20" && (string?)result["deviations"]?[0]?["last"] == "60"
      && (string?)result["deviations"]?[0]?["worstKey"] == "30"
      && Math.Abs((double)result["deviations"]![0]!["deltaPoints"]! - 6) < 1e-9,
      "right-side extrema use measured minus reference in percentage points");
    input["view"] = "table";
    input["slopeSpans"] = new[] { ("right", 10d, 30d, -2d, 4d, "Linear") };
    input["stations"] = new[] { 10d, 20.001, 30, 40 };
    input.Remove("rightTargetPercent");
    var variable = model.Read();
    var schedule = variable["statistics"]![1]!["schedule"]!;
    Check((int?)schedule["compared"] == 3 && (int?)schedule["withoutTarget"] == 1 &&
      (int?)variable["issueCounts"]?["noReference"] == 1 && (string?)schedule["coverage"] == "partial" &&
      (string?)variable["coverage"] == "complete" && (int?)variable["runCount"] == 0 &&
      (double?)variable["rows"]?[1]?[4]?[1]?[7] == 1 && (string?)variable["rows"]?[3]?[4]?[1]?[1] == "measured",
      "compare at snapped raw stations, keep measured but untargeted gaps out of pass counts");
    input["stations"] = new[] { 40d };
    var offSchedule = model.Read();
    Check(offSchedule["statistics"]?[1]?["outside"] == null &&
      (string?)offSchedule["statistics"]?[1]?["schedule"]?["coverage"] == "unknown",
      "no references cannot give a clean result");
    input["side"] = "left";
    Check((bool?)model.Read()["success"] == false, "refuse spans on an unrequested side");
    input.Remove("side");
    input.Remove("slopeSpans");
    input["rightTargetPercent"] = -2.0;
    input["view"] = "detail";
    input["stations"] = new[] { 30.001, 30.002, 40, 50 };
    input["limit"] = 2;
    var details = model.Read();
    var design = details["rows"]![0]!["design"]!;
    Check((int?)details["stationsRead"] == 1 && (int?)details["duplicateRequests"] == 1 && (int?)details["nextStationOffset"] == 2
      && (double?)design["horizontal"]?["radius"] == 320 && (string?)design["display"] == "display-30"
      && (double?)design["profileElevation"] == 90 && (double?)design["profileEntities"]?[0]?["pviElevation"] == 90.5,
      "detail preserves measured profile separately from the tangent intersection and the display vs raw station");
    input["view"] = "table";
    input["stationOffset"] = 2;
    var table = model.Read();
    Check((string?)table["rows"]?[0]?[0] == "40" && (string?)table["rows"]?[0]?[4]?[1]?[1] == "outside"
      && table["columns"]!["sides"]!.AsArray().Count == table["rows"]![0]![4]![0]!.AsArray().Count,
      "table resumes at the next request and retains both sides");
    input.Remove("stationOffset");
    input["view"] = "exceptions";
    input["limit"] = 40;
    input["stations"] = new[] { 20.0, 40, 45, 50, 60 };
    baseline.Applied[50]!.Subs[1].Links.Clear();
    result = model.Read();
    Check((string?)result["coverage"] == "partial" && (int?)result["runCount"] == 3
      && (int?)result["issueCounts"]?["notBuilt"] == 1 && (int?)result["issueCounts"]?["noDirectLink"] == 1,
      "never bridge a skipped built index, unbuilt request or missing direct link");
    input["view"] = "archive";
    input["limit"] = 1;
    input["stations"] = new[] { 20.0, 40, 45, 50, 50.001, 60 };
    var archived = model.Read();
    var records = model.StoredRows!;
    Check((int?)archived["archive"]?["rows"] == 12 && (int?)archived["duplicateRequests"] == 1
      && (bool?)archived["runsComplete"] == false && (int?)archived["measured"] == (int?)result["measured"]
      && (string?)records[1]!["side"] == "right" && (string?)records[1]!["status"] == "outside"
      && (string?)records[4]!["status"] == "notBuilt" && (string?)records[4]!["beforeKey"] == "40"
      && (string?)records[7]!["status"] == "noDirectLink" && (string?)records[8]!["status"] == "duplicate"
      && (string?)records[11]!["stationKey"] == "60" && (int?)records[11]!["requestIndex"] == 5,
      "one row per requested side includes unavailable and duplicate observations beyond the inline limit");
    input["view"] = "exceptions";
    input["limit"] = 40;
    input.Remove("leftTargetPercent");
    input.Remove("rightTargetPercent");
    input.Remove("tolerancePoints");
    input["subassemblyHandle"] = "24";
    input["side"] = "right";
    input["stations"] = new[] { 50.0 };
    input["allowChord"] = true;
    var chord = model.Read();
    Check((int?)chord["statistics"]?[0]?["chords"] == 1 && chord["statistics"]?[0]?["outside"] == null
      && (int?)chord["runCount"] == 0, "a chord can be requested without imposing a design target");
    input["allowChord"] = false;
    input["linkCode"] = "Other";
    input["stations"] = new[] { 60.0 };
    var none = model.Read();
    Check((int?)none["measured"] == 0 && (string?)none["coverage"] == "unknown" &&
      none["statistics"]?[0]?["minSlope"] == null, "unmatched link code has no numeric extrema");
    Console.WriteLine("PASS 1000 known grades and road section deviation, geometry, ambiguity and coverage fixtures");
  }
}
