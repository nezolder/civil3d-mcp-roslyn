using Autodesk.Civil.DatabaseServices;
using Civil3DMcpPlugin;

namespace RecipeFixtures;

internal static partial class Cases
{
  private static void VerticalChecks(Recipes recipes)
  {
    var road = new RoadMath();
    (double, double, double)[] points = [(0, 100, 0), (100, 102, 40), (200, 100, 0)];
    (double, double, double)[] byK = [(0, 100, 0), (100, 102, 10), (200, 100, 0)];
    var crest = road.ProfileDesign(points);
    var same = road.ProfileDesign(byK, true);
    static bool Near(double a, double b) => Math.Abs(a - b) < 1e-9;
    Check(crest.Controls.SequenceEqual([0, 80, 100, 120, 200]) && same.Controls.SequenceEqual(crest.Controls)
      && crest.Points[1].K == 10 && same.Points[1].Length == 40
      && Near(crest.ElevationAt(80), 101.6) && Near(crest.ElevationAt(120), 101.6)
      && Near(crest.ElevationAt(100), 101.8) && Near(same.ElevationAt(150), 101),
      "K, curve length, PVI and actual crest elevations");
    var sag = road.ProfileDesign([(0, 102, 0), (100, 100, 60), (200, 101, 0)]);
    Check(Near(sag.Points[1].Extremum!.Value, 110) && Near(sag.ElevationAt(110), 100.2)
      && sag.Controls.Any(s => Near(s, 110)), "internal low point away from the intersection");
    var doubleCurve = road.ProfileDesign([(-100, 102, 0), (0, 100, 60), (100, 101, 40), (200, 99, 0)]);
    Check(Near(doubleCurve.ElevationAt(-5), sag.ElevationAt(95))
      && Near(doubleCurve.ElevationAt(40), 100.4) && Near(doubleCurve.ElevationAt(170), 99.6),
      "both curve halves and tangents between curves across station zero");

    foreach ((double, double, double)[] bad in new (double, double, double)[][] {
      [], [(0, 0, 0)], [(0, 1, 0), (0, 2, 0)], [(0, 0, 1), (10, 1, 0)],
      [(0, 1, 0), (10, 1, 2), (20, 1, 0)], [(0, 1, 0), (10, 2, 20), (20, 1, 0)],
      [(0, 1, 0), (20, 2, 12), (30, 0, 8), (40, 0, 0)], [(0, 1, 0), (1, double.NaN, 0)] })
    {
      try { road.ProfileDesign(bad); Check(false, "accepted invalid PVI sequence"); }
      catch (ArgumentException) { }
    }
    try { crest.ElevationAt(201); Check(false, "extrapolated beyond the design"); }
    catch (ArgumentOutOfRangeException) { }

    var rng = new Random(2319);
    for (int i = 0; i < 1000; i++)
    {
      // Evaluate a quadratic Bezier whose controls are the two curve ends
      // and the intersection. Its horizontal parameter is linear in station.
      var z = rng.NextDouble() * 200;
      var a = rng.NextDouble() * 0.1 - 0.05;
      var b = rng.NextDouble() * 0.1 - 0.05;
      var len = rng.Next(1, 150);
      var d = road.ProfileDesign([(0, z - a * 100, 0), (100, z, len), (260, z + b * 160, 0)]);
      var t = rng.NextDouble();
      var u = 1 - t;
      var expected = u * u * (z - a * len / 2) + 2 * t * u * z + t * t * (z + b * len / 2);
      Check(Near(d.ElevationAt(100 + (t - 0.5) * len), expected), "quadratic elevation");
    }

    var model = recipes.Create("profiles/profile_design_check");
    var axis = new Alignment { Name = "A" };
    var profile = new Profile { AlignmentId = model.Database.Add(0x10, axis), Name = "FG" };
    model.Database.Add(0x21, profile);
    var curve = new ProfileParabolaSymmetric { StartStation = 80, EndStation = 120, K = 10 };
    profile.PVIs.AddRange([new(0, 100), new(100, 102, ProfileEntityType.ParabolaSymmetric, curve), new(200, 100)]);
    static double Actual(double s) => Math.Abs(s - 100) <= 20
      ? 101.8 - Math.Pow(s - 100, 2) / 2000 : 102 - Math.Abs(s - 100) / 50;
    profile.Elevations = Actual;
    model.Inputs["profileHandle"] = "21";
    var result = model.Read();
    var key = (string)result["geometryKey"]!;
    Check((string?)result["status"] == "inspection" && (int?)result["checkedHeights"] == 0
      && (string?)result["profile"]?["alignmentHandle"] == "10", "without expectations this is only an inspection");
    model.Inputs["expectedAlignmentHandle"] = "A0";
    Check((bool?)model.Read()["success"] == false, "refuse mismatched parent");
    model.Inputs["expectedAlignmentHandle"] = "10";
    model.Inputs["pviData"] = byK;
    model.Inputs["curveMode"] = "k";
    model.Inputs["expectedGeometryKey"] = key;
    model.Inputs["stations"] = new[] { 95.125, 100 };
    model.Inputs["limit"] = 1;
    model.DrawingFile = model.Database.Filename;
    result = model.Read();
    Check((string?)result["status"] == "verified" && (string?)result["keyStatus"] == "same"
      && (int?)result["checkedHeights"] == 6 && (int?)result["nextOffset"] == 1
      && result["heights"]!.AsArray().Count == 1 && (string?)result["drawing"]?["storage"] == "saved",
      "compare both the key and design across all controls despite paging");
    profile.Elevations = s => Actual(s) - (s == 95.125 ? 0.1 : 0);
    model.Inputs["curveMode"] = "length";
    model.Inputs["pviData"] = points;
    result = model.Read();
    Check((string?)result["status"] == "differences" && (string?)result["keyStatus"] == "same"
      && (int?)result["differences"] == 1 && (string?)result["worstStation"] == "95.125"
      && Near((double)result["worstDifference"]!, -0.1) && (string?)result["issues"]?[0]?["kind"] == "elevation",
      "same PVI key but changed actual height between controls");
    curve.EndStation++;
    result = model.Read();
    Check((int?)result["differences"] == 3 && (string?)result["keyStatus"] == "changed", "extent changed, same PVI count");
    model.Inputs["detailOffset"] = 1;
    result = model.Read();
    Check((string?)result["issues"]?[0]?["kind"] == "geometryKey"
      && (bool?)result["pvis"]?[0]?["matches"] == false, "later issue and PVI are independently retrievable");
    curve.EndStation--;
    model.Inputs.Remove("detailOffset");
    model.Inputs["stations"] = new[] { -5.0, 95.125 };
    result = model.Read();
    Check((string?)result["status"] == "partial" && (int?)result["unavailable"] == 1
      && (int?)result["differences"] == 1, "an unavailable station cannot suppress an observed deviation");
    profile.Elevations = s => s == 80 ? throw new InvalidOperationException() : Actual(s);
    profile.PVIs[1] = profile.PVIs[1] with { PVIType = ProfileEntityType.Circular };
    axis.StationEquations.Add(new(100, 100, 120, StationEquationType.Increasing));
    profile.IsReferenceObject = true;
    profile.IsReferenceStale = true;
    result = model.Read();
    Check((string?)result["keyStatus"] == "unknown" && result["geometryKey"] == null
      && (int?)result["unavailable"] == 5 && (int?)result["checkedHeights"] == 5
      && model.Transaction.WriteOpens == 0, "station equations, stale sources, other curves and read failures leave gaps");
    Console.WriteLine("PASS 1000 independent quadratic controls, K, low points, incomplete and changed design profile reads");
  }
}
