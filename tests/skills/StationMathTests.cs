namespace RecipeFixtures;

internal static partial class Cases
{
  private static void StationMath()
  {
    var road = new Civil3DMcpPlugin.RoadMath();
    var key = road.ComparisonKey(["ő|x", ""]);
    Check(key.Length == 64 && key == road.ComparisonKey(["ő|x", ""]) &&
      key != road.ComparisonKey(["ő|x", null]) && key != road.ComparisonKey(["ő", "x|"])
      && key != road.ComparisonKey(["", "ő|x"]), "ordered comparison keys preserve text, boundaries and nulls");
    var raw = new[] { 10.1, -3.0, 0.1, 0.3, 10.1, -0.0, 0.0, 0.2999999999 };
    var index = road.Stations(raw);
    raw[0] = 100;
    Check(index.Count == 6 && index.Values.SequenceEqual(new[] { -3.0, 0.0, 0.1, 0.2999999999, 0.3, 10.1 }),
      "station snapshot is sorted and deduplicated without rounding");
    Check(index.Between(0.1, 0.2999999999).SequenceEqual(new[] { 0.1, 0.2999999999 })
      && index.Between(0.3, 0.3).Single() == 0.3 && !index.Between(11, double.PositiveInfinity).Any(),
      "closed range does not include neighbouring stations");
    Check(index.Locate(0.3, 1) is { Status: "exact", Built: 0.3, Before: 0.2999999999, After: 10.1 },
      "exact station wins even with very close neighbours");
    Check(index.Locate(-4, 1) is { Status: "snapped", Built: -3, Before: null, After: -3 }
      && index.Locate(-4, Math.BitDecrement(1)) is { Status: "notBuilt", Built: null },
      "tolerance is inclusive but never widened");
    Check(index.Locate(0.21, 0.2) is { Status: "snapped", Built: 0.2999999999 },
      "closer of two candidates inside tolerance");
    Check(index.Locate(11) is { Status: "notBuilt", Before: 10.1, After: null }
      && road.Stations(Array.Empty<double>()).Locate(1) is { Status: "notBuilt", Before: null, After: null },
      "outside and empty bounds");
    var pair = road.Stations(new[] { 0.1, 0.3 });
    Check(pair.Locate(0.2, 0.11) is { Status: "ambiguous", Built: null, Before: 0.1, After: 0.3 }
      && pair.Locate(0.2, 0.05).Status == "notBuilt", "binary representation must not break midpoint ties");
    const double precise = 12345678.123456789;
    Check(road.StationKey(precise).Contains('.') && double.Parse(road.StationKey(precise),
      System.Globalization.CultureInfo.InvariantCulture) == precise && road.StationKey(-0.0) == "0",
      "invariant round-trip station key");

    void Invalid(Action act)
    {
      try { act(); }
      catch (ArgumentException) { return; }
      throw new InvalidOperationException("Invalid raw station or tolerance was accepted.");
    }
    Invalid(() => road.Stations(new[] { 1.0, double.NaN }));
    Invalid(() => road.StationKey(double.PositiveInfinity));
    Invalid(() => index.Locate(double.NegativeInfinity));
    Invalid(() => index.Locate(0, double.NaN));
    Invalid(() => index.Locate(0, -0.1));
    Invalid(() => index.Between(10, -5).ToList());
    // Check binary lookup against an independent full scan, using exact decimal fractions.
    var random = new Random(743);
    var built = Enumerable.Range(0, 300).Select(_ => random.Next(-10000, 10000) / 8.0).Distinct().ToArray();
    var many = road.Stations(built);
    for (var i = 0; i < 2000; i++)
    {
      var requested = random.Next(-10200, 10200) / 8.0;
      var tolerance = random.Next(0, 200) / 8.0;
      var distance = built.Min(v => Math.Abs(requested - v));
      var nearest = built.Where(v => Math.Abs(v - requested) == distance && distance <= tolerance).ToArray();
      var match = many.Locate(requested, tolerance);
      var lo = requested - tolerance;
      var hi = requested + tolerance;
      Check(many.CountBetween(lo, hi) == built.Count(x => x >= lo && x <= hi), "closed count agrees with full scan");
      var status = nearest.Length switch { 0 => "notBuilt", 1 => distance == 0 ? "exact" : "snapped", _ => "ambiguous" };
      Check(match.Status == status && match.Built == (nearest.Length == 1 ? nearest[0] : (double?)null),
        "station index agrees with the full scan");
    }
    Console.WriteLine("Raw station index passed precision, ambiguity, invalid input and 2000 full-scan comparisons.");
  }
}
