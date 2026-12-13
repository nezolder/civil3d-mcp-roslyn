using Civil3DMcpPlugin;

namespace RecipeFixtures;

internal static partial class Cases
{
  private static void OffsetMath()
  {
    var road = new RoadMath();
    var semicircle = road.OffsetPath();
    semicircle.Bulge(-5, 0, 5, 0, 1);
    var two = semicircle.Intersect(0, -3, 10, 0);
    Check(two.Offsets.SequenceEqual(new[] { -4d, 4 }) && !two.Overlap, "both branches on one target");
    Check(semicircle.Intersect(0, 3, 1, 0).Offsets.Length == 0, "ignore the absent half of the circle");
    Check(semicircle.Intersect(0, -5, 1, 0).Offsets.SequenceEqual(new[] { 0d }), "tangent returns a single point");
    semicircle.Bulge(-5, 0, 5, 0, -1);
    Check(semicircle.Intersect(0, 0, 1, 0).Offsets.SequenceEqual(new[] { -5d, 5 }),
      "shared endpoints occur once, adding arcs invalidates the index");
    var line = road.OffsetPath();
    line.Line(5, 6, 5, 2);
    Check(line.Intersect(5, 0, 0, -1).Overlap && line.Intersect(6, 0, 0, 1).Offsets.Length == 0,
      "positive length overlap is not an isolated intersection");
    line.Line(-1, 8, 1, 8);
    Check(line.Intersect(0, 0, 0, -2).Offsets.SequenceEqual(new[] { -8d }),
      "normal points toward positive station offset");
    var random = new Random(62771);
    for (var i = 0; i < 2000; i++)
    {
      // Generate an independent circular control in projected coordinates.
      // The line from the center through a point on the arc can include the
      // antipodal point only when the sweep also contains its angle.
      var x = 660000 + 900 * random.NextDouble();
      var y = 230000 + 1200 * random.NextDouble();
      var radius = 2 + 600 * random.NextDouble();
      var angle = random.NextDouble() * 2 * Math.PI;
      var sweep = 0.02 + (2 * Math.PI - 0.04) * random.NextDouble();
      var sign = i % 2 == 0 ? 1 : -1;
      var fraction = 0.01 + 0.98 * random.NextDouble();
      var crossing = angle + sign * fraction * sweep;
      var end = angle + sign * sweep;
      var path = road.OffsetPath();
      path.Bulge(x + radius * Math.Cos(angle), y + radius * Math.Sin(angle),
        x + radius * Math.Cos(end), y + radius * Math.Sin(end), Math.Tan(sign * sweep / 4));
      var hits = path.Intersect(x, y, Math.Cos(crossing), Math.Sin(crossing));
      var gap = 0.25 * radius * (i % 3 == 0 ? 1 : -1);
      var radial = radius + sign * gap;
      var foot = path.Project(x + radial * Math.Cos(crossing), y + radial * Math.Sin(crossing), radius);
      Check(!foot.Indeterminate && foot.Feet.Length == 1 && Math.Abs(foot.Feet[0].Offset - gap) < 1e-7
        && Math.Abs(foot.Feet[0].Along - radius * sweep * fraction) < 1e-6,
        "station and signed offset recovered from independent radial point");
      var antipode = Math.Max(fraction, 1 - fraction) * sweep > Math.PI;
      Check(!hits.Overlap && hits.Offsets.Length == (antipode ? 2 : 1)
        && Math.Abs(hits.Offsets.Last() - radius) < 1e-7
        && (!antipode || Math.Abs(hits.Offsets.First() + radius) < 1e-7)
        && Math.Abs(path.Length - sweep * radius) < 1e-6, "signed circular sweep at projected coordinates");
    }
    // Many consecutive segments exercise branches pruned by the box index.
    var profile = road.OffsetPath();
    for (var i = 0; i < 10000; i++) profile.Line(i, Math.Sin(i), i + 1, Math.Sin(i + 1));
    for (var i = 0; i < 10000; i++)
    {
      var t = i % 3 == 0 ? 0 : random.NextDouble();
      var crossing = profile.Intersect(i + t, 3, 0, 1);
      Check(!crossing.Overlap && crossing.Offsets.Length == 1 &&
        Math.Abs(crossing.Offsets[0] - ((1 - t) * Math.Sin(i) + t * Math.Sin(i + 1) - 3)) < 1e-7,
        "an indexed polyline crossing agrees with direct interpolation");
    }
    Console.WriteLine("PASS 2000 signed target arcs and XY projections, 10000 indexed polyline crossings");
  }
}
