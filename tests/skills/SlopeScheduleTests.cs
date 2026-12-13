using Civil3DMcpPlugin;

namespace RecipeFixtures;

internal static partial class Cases
{
  private static void SlopeReferences()
  {
    var road = new RoadMath();
    var profiles = new Dictionary<string, Func<double, double>> {
      ["Linear"] = x => x,
      ["CubicIn"] = x => x * (3 - 3 * x + x * x),
      ["CubicOut"] = x => Math.Pow(x, 3),
      ["ParabolicIn"] = x => x * (2 - x),
      ["ParabolicOut"] = x => x * x,
      ["ReverseParabolic"] = x => x <= 0.5 ? 2 * x * x : 4 * x - 2 * x * x - 1,
      ["BayTaper"] = x => 3 * x <= 1 ? Math.Pow(3 * x, 2) / 4 :
        3 * x <= 2 ? 0.25 + (3 * x - 1) / 2 : 1 - Math.Pow(3 - 3 * x, 2) / 4,
    };
    foreach (var (name, f) in profiles)
    {
      var plan = road.Slopes([("Right", -60, 540, 4, -2, name), ("left", -60, 540, -2, 4, name)]);
      Check(plan.At("right", Math.BitIncrement(540d)) == null && plan.At("left", Math.BitDecrement(-60d)) == null,
        "no extrapolation even by one representable step");
      for (int index = 0; index <= 600; index++)
      {
        var normalized = f(index / 600d);
        Check(Math.Abs(plan.At("right", index - 60)!.Value - (4 - 6 * normalized)) < 1e-12
          && Math.Abs(plan.At("left", index - 60)!.Value - (-2 + 6 * normalized)) < 1e-12,
          name + " independent increasing and decreasing controls");
      }
    }

    var spans = new[] { ("left", 60d, 70d, 1d, 2d, "Linear"), ("LEFT", 0d, 40d, 4d, 0d, "cubicout"),
      ("left", 40d, 50d, 0d, 0d, "BayTaper") };
    var schedule = road.Slopes(spans);
    Check(schedule.At("left", 40) == 0 && schedule.At("left", 55) == null && schedule.At("right", 45) == null
      && schedule.At("left", 65) == 1.5 && schedule.Definition().SequenceEqual(road.Slopes(spans.Reverse()).Definition()),
      "independent sides, equal endpoint, gap, canonical order");
    foreach (var extra in new[] {
      ("Left", 40d, 45d, 0d, 5d, "Linear"), ("left", 50d, 55d, 3d, 5d, "Linear"),
      ("both", 0d, 2d, 0d, 1d, "Linear"), ("left", 81d, 81d, 0d, 1d, "Linear"),
      ("right", 0d, 1d, double.NaN, 1d, "Linear"), ("right", 0d, 1d, 0d, 1d, "1"),
      ("left", 90d, 100d, 0d, 5d, "Cubic"), ("left", 80d, double.PositiveInfinity, 4d, 0d, "CubicIn")
    })
    {
      try { road.Slopes(spans.Append(extra)); throw new Exception("accepted ambiguous or invalid schedule"); }
      catch (ArgumentException) { }
    }
    Console.WriteLine("PASS 7 slope curves over 8414 signed controls, boundaries, conflicts and gaps");
  }
}
