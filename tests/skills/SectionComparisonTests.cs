using Autodesk.Civil.DatabaseServices;
using Civil3DMcpPlugin;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace RecipeFixtures;

internal static partial class Cases
{
  private static void CompareSections(Recipes recipes)
  {
    var model = recipes.Create("corridors/road_section");
    var corridor = AddCorridor(model);
    var baseline = new Baseline { Built = Enumerable.Range(0, 101).Select(i => i * 10d).ToArray() };
    corridor.Baselines.Add(baseline);
    var region = new BaselineRegion { EndStation = 1000 };
    baseline.BaselineRegions.Add(region);
    var assembly = model.Database.Add(0x20, new Assembly());
    var left = model.Database.Add(0x21, new Subassembly());
    var right = model.Database.Add(0x22, new Subassembly());
    var other = model.Database.Add(0x23, new Subassembly());
    void Set(double station, double rightGrade = -2.5, double leftGrade = -2.5, double z = 0, bool swap = false)
    {
      var applied = new AppliedAssembly { AssemblyId = assembly };
      foreach (int dir in new[] { -1, 1 })
      {
        var sub = new AppliedSubassembly { SubassemblyId = dir < 0 ? left : swap ? other : right };
        var rise = 3.5 * (dir < 0 ? leftGrade : rightGrade) / 100;
        sub.Points.AddRange([new(0, z, "Crown"), new(dir * 3.5, z + rise, "ETW")]);
        sub.Links.Add(new("Top", sub.Points[1], sub.Points[0]));
        applied.Subs.Add(sub);
      }
      baseline.Applied[station] = applied;
    }
    foreach (var station in baseline.Built) Set(station, station is >= 570 and <= 590 ? -0.8 : -2.5);
    var input = model.Inputs;
    input["innerCode"] = "Crown";
    input["outerCode"] = "ETW";
    input["view"] = "archive";
    input["leftTargetPercent"] = input["rightTargetPercent"] = -2.5;
    input["tolerancePoints"] = 0.2;
    JsonElement[] Capture()
    {
      Check((bool?)model.Read()["success"] == true, "section archive capture");
      return model.StoredRows!.Select(item => JsonSerializer.SerializeToElement(item)).ToArray();
    }
    var prior = Capture();
    var initial = model.Read();
    input["slopeSpans"] = new[] { ("right", 560d, 570d, -2.5, -0.8, "Linear"),
      ("right", 570d, 590d, -0.8, -0.8, "Linear"), ("right", 590d, 600d, -0.8, -2.5, "Linear") };
    var variable = Capture();
    Check((int?)model.Read()["runCount"] == 0, "the design can require a flatter section");
    input["slopeSpans"] = new[] { ("right", 560d, 570d, -2.5, -0.8, "CubicIn"),
      ("right", 570d, 590d, -0.8, -0.8, "Linear"), ("right", 590d, 600d, -0.8, -2.5, "Linear") };
    var changedCurve = Capture();
    foreach (var modified in new[] { prior, changedCurve })
    {
      try { SectionComparison.Between(variable, modified, 0, 0); throw new Exception("incompatible reference"); }
      catch (ArgumentException) { }
    }
    input.Remove("slopeSpans");
    Check((int?)initial["runCount"] == 1 && (string?)initial["deviations"]?[0]?["side"] == "right" &&
      (string?)initial["deviations"]?[0]?["first"] == "570" && (string?)initial["deviations"]?[0]?["last"] == "590",
      "localize three flatter right-hand measurements");
    for (var station = 570; station <= 590; station += 10) Set(station);
    var corrected = Capture();
    JsonNode Summary(SectionComparison.Output diff) => JsonSerializer.SerializeToNode(diff.Summary)!;
    var diff = SectionComparison.Between(prior, corrected, 0, 0);
    var summary = Summary(diff);
    var changes = diff.Rows.Select(item => JsonSerializer.SerializeToNode(item)!).Where(item => (bool?)item["changed"] == true).ToArray();
    Check((string?)summary["coverage"] == "complete" && (int?)summary["reviewed"] == 202 &&
      (int?)summary["nowWithin"] == 3 && (int?)summary["unchanged"] == 199 && changes.Length == 3 &&
      changes.All(row => (string?)row["side"] == "right" && Math.Abs((double)row["delta"]!["slopePoints"]! + 1.7) < 1e-10),
      "repair three right-hand measurements, preserve left and neighbouring controls");
    Set(600, leftGrade: 1.5);
    Set(610, swap: true);
    Set(620, z: 1e-9);
    var collateral = Capture();
    summary = Summary(SectionComparison.Between(corrected, collateral, 0, 0));
    Check((int?)summary["changed"] == 3 && (int?)summary["nowOutside"] == 1 &&
      (int?)summary["reasons"]!["differentSource"] == 1 && (string?)summary["coverage"] == "partial",
      "detect a changed neighbour, an identity change and two sub-rounding elevation changes");
    summary = Summary(SectionComparison.Between(corrected, collateral, 0.0001, 0.001));
    Check((int?)summary["changed"] == 1 && (int?)summary["nowOutside"] == 1, "caller controls the two tolerances");
    Set(600); Set(610); Set(620);
    // Both endpoints move together. Their station, offsets, Z, width and
    // slope remain unchanged, but they no longer occupy the same XY.
    foreach (var point in baseline.Applied[600]!.Subs[0].Points)
    {
      point.East += 0.003;
      point.North += 0.004;
    }
    var moved = Capture();
    diff = SectionComparison.Between(corrected, moved, 0.0045, 0);
    summary = Summary(diff);
    Check((int?)summary["changed"] == 1 && (int?)summary["movedInPlan"] == 1 &&
      (int?)summary["unchanged"] == 201 && (int?)summary["nowOutside"] == 0,
      "detect an XY-only shift even when neither component exceeds the tolerance");
    var shifted = diff.Rows.Select(item => JsonSerializer.SerializeToNode(item)!).Single(row => (bool?)row["moved"] == true);
    Check((string?)shifted["stationKey"] == "600" && (string?)shifted["side"] == "left" &&
      Math.Abs((double)shifted["delta"]!["outerShift"]! - 0.005) < 1e-10,
      "report plan distance independently of the slope");
    Check((int?)Summary(SectionComparison.Between(corrected, moved, 0.0051, 0))["changed"] == 0,
      "respect caller plan tolerance");
    Set(600);
    corridor.IsReferenceObject = true;
    region.AppliedAssemblies.Values.AddRange(baseline.Built);
    corridor.IsReferencedSourceExisting = false;
    summary = Summary(SectionComparison.Between(corrected, Capture(), 0, 0));
    Check((int?)summary["reviewed"] == 0 && (int?)summary["reasons"]!["referenceUnavailable"] == 202,
      "missing DREF source can leave plausible local geometry");
    corridor.IsReferencedSourceExisting = true;
    corridor.IsReferenceValid = false;
    summary = Summary(SectionComparison.Between(corrected, Capture(), 0, 0));
    Check((int?)summary["reviewed"] == 0 && (string?)summary["coverage"] == "unknown", "invalid DREF");
    corridor.IsReferenceValid = true;
    corridor.IsReferenceObject = false;
    corridor.IsOutOfDate = true;
    summary = Summary(SectionComparison.Between(corrected, Capture(), 0, 0));
    Check((int?)summary["reviewed"] == 0 && (int?)summary["reasons"]!["stale"] == 202 &&
      (string?)summary["coverage"] == "unknown", "matching values do not verify an out-of-date corridor");
    corridor.IsOutOfDate = false;
    region.NeedsProcessing = true;
    summary = Summary(SectionComparison.Between(corrected, Capture(), 0, 0));
    Check((int?)summary["reasons"]!["pending"] == 202, "processing status is independent of geometry");
    region.NeedsProcessing = false;
    Set(565);
    baseline.Built = baseline.Built.Where(s => s != 580).Append(565d).Order().ToArray();
    summary = Summary(SectionComparison.Between(corrected, Capture(), 0, 0));
    Check((int?)summary["reasons"]!["removed"] == 2 && (int?)summary["reasons"]!["added"] == 2
      && (int?)summary["unchanged"] == 200, "align by station and side, never by row number");
    input["stations"] = new[] { 565d, 565.001, 585 };
    var explicitBefore = Capture();
    Set(565.002);
    baseline.Built = baseline.Built.Select(s => s == 565 ? 565.002 : s).ToArray();
    summary = Summary(SectionComparison.Between(explicitBefore, Capture(), 0, 0));
    Check((int?)summary["duplicates"] == 2 && (int?)summary["reasons"]!["differentStation"] == 2 &&
      (int?)summary["reasons"]!["unmeasured"] == 2, "a nearest match moving between two observations is unresolved");
    input.Remove("stations");
    input["maxStations"] = 10;
    var limited = Capture();
    summary = Summary(SectionComparison.Between(limited, Capture(), 0, 0));
    Check((string?)summary["coverage"] == "partial" && (bool?)summary["partialPage"] == true,
      "matching pages do not cover the full range");
    input.Remove("maxStations");
    input["tolerancePoints"] = 0.3;
    foreach (var incompatible in new[] { Capture(), limited, explicitBefore, prior[..^1] })
    {
      try { SectionComparison.Between(corrected, incompatible, 0, 0); throw new Exception("incompatible definition"); }
      catch (ArgumentException) { }
    }
    Console.WriteLine("PASS 202 side measurements before/after, adjacent change, stale and moved controls, incomplete coverage");
  }
}
