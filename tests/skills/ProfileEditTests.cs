using Autodesk.Civil.DatabaseServices;
using RecipeFixtures;

namespace Autodesk.Civil.DatabaseServices
{
  public enum ProfileEntityConstraintType { Fixed, FloatOnPrev, FloatOnNext, Free }
  public enum EntityVerticalConstraintType { CurveLength, KValue, Radius, PassThroughPt }

  public record ProfilePVI(double RawStation, double Elevation, ProfileEntityType PVIType = ProfileEntityType.None,
    ProfileEntity? VerticalCurve = null)
  {
    private double _station = RawStation, _elevation = Elevation;
    internal ProfilePVICollection? Host { get; init; }
    public double RawStation { get => _station; init => _station = value; }
    public double Station { get => _station; set { Host!.Changing(); _station = value; Host.Settle(); } }
    public double Elevation { get => _elevation; set { Host!.Changing(); if (!Host.IgnoreElevations) _elevation = value; Host.Settle(); } }
    public ProfileEntityType PVIType { get; set; } = PVIType;
    public ProfileEntity? VerticalCurve { get; set; } = VerticalCurve;
  }

  /// <summary>
  /// The PVI edits of a layout profile as measured on Civil 3D 2025 in a throwaway drawing: a PVI added inside
  /// a curve is silently left out, one moved past a neighbour silently changes the order, and the ends stay.
  /// </summary>
  public sealed class ProfilePVICollection(Profile owner) : List<ProfilePVI>
  {
    public bool IgnoreElevations { get; set; }
    public void AddPVI(double station, double elevation)
    {
      Changing();
      if (this.Any(p => p.VerticalCurve is { } c && station > c.StartStation && station < c.EndStation)) return;
      Add(new(station, elevation) { Host = this });
      Settle();
    }
    public new void Remove(ProfilePVI pvi)
    {
      Changing();
      if (ReferenceEquals(pvi, this[0]) || ReferenceEquals(pvi, this[^1]))
        throw new InvalidOperationException("Cound not remove the first or the last PVI.");
      RemoveAll(p => ReferenceEquals(p, pvi));
      Settle();
    }
    internal void Changing()
    {
      if (!owner.OpenForWrite) throw new InvalidOperationException("eNotOpenForWrite");
    }
    internal void Settle()
    {
      Sort((a, b) => a.Station.CompareTo(b.Station));
      // Harsher than Civil 3D: no state in between may hold a curve without room or without two grades.
      for (var i = 1; i < Count; i++)
        if ((this[i - 1].VerticalCurve?.EndStation ?? this[i - 1].Station) > (this[i].VerticalCurve?.StartStation ?? this[i].Station) + 1e-6)
          throw new InvalidOperationException($"No room between {this[i - 1].Station} and {this[i].Station}.");
    }
    internal double Grade(int i) => (this[i + 1].Elevation - this[i].Elevation) / (this[i + 1].Station - this[i].Station);
    internal double Change(ProfilePVI pvi)
    {
      var i = FindIndex(p => ReferenceEquals(p, pvi));
      return Math.Abs(Grade(i) - Grade(i - 1)) * 100;
    }
    /// <summary>Height of the layout from the two curve ends and the PVI (a quadratic Bezier).</summary>
    public double Height(double station)
    {
      for (var i = 1; i < Count - 1; i++)
        if (this[i].VerticalCurve is { } c && station >= c.StartStation && station <= c.EndStation)
        {
          var (half, t) = ((c.EndStation - c.StartStation) / 2, (station - c.StartStation) / (c.EndStation - c.StartStation));
          var (a, b) = (this[i].Elevation - Grade(i - 1) * half, this[i].Elevation + Grade(i) * half);
          return (1 - t) * (1 - t) * a + 2 * t * (1 - t) * this[i].Elevation + t * t * b;
        }
      var at = FindLastIndex(p => p.Station <= station);
      if (at < 0 || station > this[^1].Station) throw new ArgumentException("Value does not fall within the expected range.");
      return at == Count - 1 ? this[at].Elevation : this[at].Elevation + Grade(at) * (station - this[at].Station);
    }
  }

  /// <summary>A curve on a PVI. One set by length keeps the length, one set by K keeps K when the tangents change.</summary>
  public sealed class LayoutCurve(ProfilePVICollection host, ProfilePVI pvi, double value) : ProfileParabolaSymmetric
  {
    private bool ByLength => Constraint2 == EntityVerticalConstraintType.CurveLength;
    private double Length => ByLength ? value : value * host.Change(pvi);
    public override double StartStation => pvi.Station - Length / 2;
    public override double EndStation => pvi.Station + Length / 2;
    public override double K => ByLength ? value / host.Change(pvi) : value;
  }

  public sealed class ProfileEntityCollection(Profile owner) : List<ProfileEntity>
  {
    public new void Remove(ProfileEntity curve)
    {
      owner.PVIs.Changing();
      var pvi = owner.PVIs.Single(p => ReferenceEquals(p.VerticalCurve, curve));
      (pvi.VerticalCurve, pvi.PVIType) = (null, ProfileEntityType.None);
    }
    public ProfileEntity AddFreeSymmetricParabolaByPVIAndCurveLength(ProfilePVI pvi, double length) => Make(pvi, length, EntityVerticalConstraintType.CurveLength);
    public ProfileEntity AddFreeSymmetricParabolaByPVIAndK(ProfilePVI pvi, double k) => Make(pvi, k, EntityVerticalConstraintType.KValue);
    private ProfileEntity Make(ProfilePVI pvi, double value, EntityVerticalConstraintType kind)
    {
      owner.PVIs.Changing();
      if (pvi.VerticalCurve != null) throw new InvalidOperationException("The PVI has a curve.");
      var curve = new LayoutCurve(owner.PVIs, pvi, value) { Constraint2 = kind };
      (pvi.VerticalCurve, pvi.PVIType) = (curve, ProfileEntityType.ParabolaSymmetric);
      try { owner.PVIs.Settle(); }
      catch (InvalidOperationException) { throw new ArgumentException("Value does not fall within the expected range."); }
      return curve;
    }
  }
}

namespace RecipeFixtures
{
  internal static partial class Cases
  {
    /// <summary>A live layout profile 0x21 on alignment 0x12; a positive third value is a curve length, a negative one a K-value.</summary>
    private static Profile AddLayout(Model model, params (double station, double elevation, double curve)[] pvis)
    {
      var axis = model.Database.Add(0x12, new Alignment { Name = "Axis", EndingStation = 1000 });
      var profile = new Profile { AlignmentId = axis, Name = "Design", Live = true, OpenForWrite = true };
      model.Database.Add(0x21, profile);
      profile.Elevations = profile.PVIs.Height;
      foreach (var p in pvis) profile.PVIs.AddPVI(p.station, p.elevation);
      for (var i = 0; i < pvis.Length; i++)
        if (pvis[i].curve > 0) profile.Entities.AddFreeSymmetricParabolaByPVIAndCurveLength(profile.PVIs[i], pvis[i].curve);
        else if (pvis[i].curve < 0) profile.Entities.AddFreeSymmetricParabolaByPVIAndK(profile.PVIs[i], -pvis[i].curve);
      profile.OpenForWrite = false;
      model.Inputs["profileHandle"] = "21";
      return profile;
    }

    private static void ProfileEdits(Recipes recipes)
    {
      const string recipe = "profiles/edit_design_profile_pvis";
      static bool Near(double? a, double b) => a.HasValue && Math.Abs(a.Value - b) < 1e-6;
      (double, double, double)[] layout = [(0, 100, 0), (60, 102, 30), (120, 101, 0), (200, 105, -5), (260, 103, 0), (320, 106, 0)];
      (Model model, Profile profile) New()
      {
        var model = recipes.Create(recipe);
        return (model, AddLayout(model, layout));
      }

      // The values of this case were measured in Civil 3D 2025.
      var (one, road) = New();
      var corridor = AddCorridor(one);
      corridor.Baselines.Add(new() { Name = "Main", Alignment = road.AlignmentId, Profile = road.ObjectId });
      // A second corridor carries the profile only on an offset baseline of one region.
      var side = new Corridor { Name = "Side" };
      one.CivilDoc.CorridorCollection.Add(one.Database.Add(0x18, side));
      side.Baselines.Add(new() { Name = "Edge", BaselineRegions = { new() { OffsetBaselines = { new("Lane line", true, default), new("Kerb", false, default) { Profile = road.ObjectId } } } } });
      var untouched = road.PVIs[1].VerticalCurve;
      var remade = road.PVIs[3].VerticalCurve;
      one.Inputs["movePvis"] = new (double, double, double)[] { (120.0004, 120, 101.2) };
      one.Inputs["expectedAlignmentHandle"] = "12";
      var data = one.Read();
      Check((bool?)data["success"] == true && Near(road.PVIs[2].Elevation, 101.2) && ReferenceEquals(untouched, road.PVIs[1].VerticalCurve)
        && !ReferenceEquals(remade, road.PVIs[3].VerticalCurve) && Near(road.PVIs[3].VerticalCurve!.StartStation, 179.791666667),
        "a raise keeps the curve set by length in place and makes the one set by K again: " + data.ToJsonString());
      var changes = data["changes"]!.AsArray();
      Check(changes.Count == 2 && (string?)changes[0]!["change"] == "raised" && (string?)changes[1]!["change"] == "curve"
        && Near((double?)changes[1]!["before"]!["curveLength"], 41.6666666667) && Near((double?)changes[1]!["curveLength"], 40.4166666667)
        && (string?)changes[1]!["curveKeeps"] == "k", "the neighbour curve whose length follows from K is listed");
      Check(Near((double?)data["heightChange"]!["from"], 45) && Near((double?)data["heightChange"]!["to"], 220.8333333333)
        && Near((double?)data["heightChange"]!["largestRaise"]!["station"], 120) && Near((double?)data["heightChange"]!["largestRaise"]!["value"], 0.2)
        && data["heightChange"]!["largestLowering"] == null, "exact range and size of the height change: " + data["heightChange"]!.ToJsonString());
      Check((string?)data["corridorsToRebuild"]![0]!["uses"]![0] == "baseline Main"
        && data["corridorsToRebuild"]!.AsArray().Count == 2 && (string?)data["corridorsToRebuild"]![1]!["uses"]![0] == "offset baseline on Edge" && (int?)data["corridorReadErrors"] == 0,
        "corridors on the profile are named: " + data["corridorsToRebuild"]!.ToJsonString());

      // A corridor that Civil 3D rebuilds by itself, with a subassembly whose file is missing.
      var assembly = new Assembly();
      assembly.Groups.Add(new("Right", [one.Database.Add(0xE2, new Subassembly { Status = SubassemblyStatus.FileNotFound, GeometryGenerator = new("Kerb", "Kerb.pkt", "UseDotNet") })]));
      side.Baselines.Clear();
      side.Baselines.Add(new() { BaselineRegions = { new() { AssemblyId = one.Database.Add(0xE0, assembly) } } });
      side.RebuildAutomatic = true;
      one.Inputs["movePvis"] = new (double, double, double)[] { (120, 120, 101.3) };
      data = one.Read();
      Check((bool?)data["success"] == false && data.ToJsonString().Contains("Kerb.pkt") && Near(road.PVIs[2].Elevation, 101.2),
        "refused before the edit, also where the profile can only be a hidden target: " + data.ToJsonString());
      side.RebuildAutomatic = false;
      data = one.Read();
      Check((bool?)data["success"] == true && Near(road.PVIs[2].Elevation, 101.3) && (string?)data["corridorsToRebuild"]![1]!["missingSubassemblyFiles"]![0] == "Kerb.pkt",
        "edited, with the file named for the rebuild: " + data["corridorsToRebuild"]?.ToJsonString());

      // Two PVIs within one tolerance: the nearest one gets the curve, not the first.
      var (close, pair) = New();
      close.Inputs["addPvis"] = new (double, double, double)[] { (120.5, 101.1, 0) };
      Check((bool?)close.Read()["success"] == true, "a PVI beside another");
      close.Inputs.Remove("addPvis");
      close.Inputs["stationTolerance"] = 1.0;
      close.Inputs["setCurves"] = new (double, double)[] { (120.5, 0.4) };
      var set = close.Read();
      Check((bool?)set["success"] == true && pair.PVIs[2].VerticalCurve == null && Near(pair.PVIs[3].VerticalCurve!.EndStation, 120.7), "the curve goes to the nearest PVI: " + set.ToJsonString());

      // What the recipe returns must be what the check recipe verifies.
      var check = recipes.Create("profiles/profile_design_check");
      check.Database.Objects.Clear();
      foreach (var item in one.Database.Objects) check.Database.Objects.Add(item.Key, item.Value);
      check.Inputs["profileHandle"] = "21";
      check.Inputs["pviData"] = data["pviData"]!.AsArray().Select(p => ((double)p!["station"]!, (double)p["elevation"]!, (double)p["curveLength"]!)).ToArray();
      var verified = check.Read();
      Check((bool?)data["pviDataForCheck"] == true && (string?)verified["status"] == "verified", "returned layout verified by profile_design_check: " + verified.ToJsonString());

      object Refused(string what, Action<Dictionary<string, object>> set, string reason)
      {
        var (model, profile) = New();
        set(model.Inputs);
        var before = profile.PVIs.Select(p => (p.Station, p.Elevation)).ToArray();
        var answer = model.Read();
        Check((bool?)answer["success"] == false && ((string?)answer["error"])!.Contains(reason) && model.Transaction.WriteOpens == 0
          && before.SequenceEqual(profile.PVIs.Select(p => (p.Station, p.Elevation))), what + ": " + answer.ToJsonString());
        return answer;
      }
      (double, double, double)[] three(double a, double b, double c) => [(a, b, c)];
      Refused("no edit", i => { }, "at least one edit");
      Refused("both ways", i => { i["pviData"] = layout[..3]; i["raiseBy"] = 1.0; }, "complete new list");
      Refused("remove the first PVI", i => i["removeStations"] = new[] { 0.0 }, "move them instead");
      Refused("unknown station", i => i["removeStations"] = new[] { 61.0 }, "No PVI");
      Refused("move past a neighbour", i => i["movePvis"] = three(120, 210, 101), "pass its neighbour");
      Refused("add inside a curve", i => i["addPvis"] = three(50, 101, 0), "do not fit");
      Refused("add on a PVI", i => i["addPvis"] = three(60, 101, 0), "already a PVI");
      Refused("curve too long", i => i["setCurves"] = new (double, double)[] { (120, 95) }, "do not fit");
      Refused("curve on straight tangents", i => { i["addPvis"] = three(90, 101.5, 10); }, "same grade");
      Refused("shorter than the minimum", i => { i["movePvis"] = three(120, 120, 101.2); i["minCurveLength"] = 41.0; }, "shorter than minCurveLength");
      Refused("outside the alignment", i => i["addPvis"] = three(1001, 105, 0), "leave the alignment");
      Refused("raised and moved", i => { i["movePvis"] = three(120, 121, 101); i["raiseBy"] = 0.1; }, "both moved and raised");
      Refused("another alignment", i => { i["expectedAlignmentHandle"] = "11"; i["raiseBy"] = 0.1; }, "another alignment");
      Refused("nothing new", i => i["setCurves"] = new (double, double)[] { (60, 30) }, "nothing to change");
      Refused("curve on the end", i => i["setCurves"] = new (double, double)[] { (320, 30) }, "first and the last PVI");

      var (fixedCurve, other) = New();
      ((ProfileParabolaSymmetric)other.PVIs[1].VerticalCurve!).Constraint2 = EntityVerticalConstraintType.PassThroughPt;
      fixedCurve.Inputs["movePvis"] = three(120, 120, 101.2);
      Check(((string?)fixedCurve.Read()["error"])!.Contains("setCurves"), "a curve through a point next to the edit is not recalculated");

      // A silently ignored change must not pass.
      var (broken, stuck) = New();
      stuck.PVIs.IgnoreElevations = true;
      broken.Inputs["raiseBy"] = 0.5;
      try { broken.Read(); Check(false, "an ignored elevation passed the readback"); }
      catch (InvalidOperationException ex) { Check(ex.Message.Contains("reads back"), "readback names the difference: " + ex.Message); }

      // Random edits towards a layout drawn first. It either fits by the test's own rule, or the recipe must refuse it.
      var random = new Random(20261224);
      int done = 0, refused = 0;
      for (var round = 0; round < 1500; round++)
      {
        var start = RandomLayout(random, random.Next(2, 9));
        var model = recipes.Create(recipe);
        if (!Fits(start)) continue;
        var profile = AddLayout(model, start.Select(p => (p.station, p.elevation, p.byK ? -p.curve : p.curve)).ToArray());
        var goal = new List<(double station, double elevation, double curve, bool byK)>();
        var byK = random.Next(2) == 0;
        if (random.Next(4) == 0)
        {
          goal = RandomLayout(random, random.Next(2, 9)).Select(p => (p.station, p.elevation, p.curve, byK && p.curve > 0)).ToList();
          model.Inputs["pviData"] = goal.Select(p => (p.station, p.elevation, p.curve)).ToArray();
        }
        else
        {
          var moves = new List<(double, double, double)>();
          var adds = new List<(double, double, double)>();
          var removes = new List<double>();
          var curves = new List<(double, double)>();
          for (var i = 0; i < start.Count; i++)
          {
            var p = start[i];
            var end = i == 0 || i == start.Count - 1;
            var dice = random.Next(7);
            if (dice == 0 && !end) { removes.Add(p.station); continue; }
            var next = p;
            if (dice is 1 or 2) next = p with { station = p.station + (dice == 1 ? random.Next(-60, 61) : 0), elevation = p.elevation + random.Next(-20, 21) / 10.0 };
            if (dice is 1 or 2) moves.Add((p.station, next.station, next.elevation));
            if (random.Next(5) == 0 && !end)
            {
              next = next with { curve = random.Next(3) == 0 ? 0 : byK ? random.Next(1, 20) : random.Next(5, 80), byK = byK };
              curves.Add((next.station, next.curve));
            }
            goal.Add(next);
          }
          var ordered = goal.Zip(goal.Skip(1)).All(p => p.Second.station > p.First.station);
          for (var i = random.Next(3); i > 0 && ordered; i--)
          {
            var p = (station: random.Next(0, 900) + 0.5, elevation: 100 + random.Next(-50, 51) / 10.0, curve: (double)(random.Next(2) == 0 ? 0 : random.Next(5, 40)), byK);
            if (goal.Any(g => Math.Abs(g.station - p.station) < 0.01) || p.station < goal[0].station || p.station > goal[^1].station) continue;
            goal.Add(p);
            goal.Sort((a, b) => a.station.CompareTo(b.station));
            adds.Add((p.station, p.elevation, p.curve));
          }
          if (moves.Count + adds.Count + removes.Count + curves.Count == 0) continue;
          (model.Inputs["movePvis"], model.Inputs["addPvis"]) = (moves.ToArray(), adds.ToArray());
          (model.Inputs["removeStations"], model.Inputs["setCurves"]) = (removes.ToArray(), curves.ToArray());
        }
        model.Inputs["curveMode"] = byK ? "k" : "length";
        var old = Enumerable.Range(0, 2001).Select(i => i / 2.0).ToDictionary(s => s, s => Height(profile, s));
        var answer = model.Read();
        var same = goal.Count == start.Count && goal.Zip(start).All(p => p.First with { byK = false } == p.Second with { byK = false }
          && (p.First.curve == 0 || p.First.byK == p.Second.byK));
        if (!Fits(goal) || same)
        {
          refused++;
          Check((bool?)answer["success"] == false && model.Transaction.WriteOpens == 0, $"round {round} must be refused: " + answer.ToJsonString());
          continue;
        }
        done++;
        Check((bool?)answer["success"] == true, $"round {round} must fit: " + answer.ToJsonString());
        Check(profile.PVIs.Count == goal.Count && profile.PVIs.Zip(goal).All(p => Near(p.First.Station, p.Second.station) && Near(p.First.Elevation, p.Second.elevation)
          && (p.First.VerticalCurve != null) == (p.Second.curve > 0)
          && (p.Second.curve == 0 || (p.First.VerticalCurve!.Constraint2 == EntityVerticalConstraintType.KValue) == p.Second.byK)
          && (p.Second.curve == 0 || Near(p.Second.byK ? ((LayoutCurve)p.First.VerticalCurve!).K : p.First.VerticalCurve!.EndStation - p.First.VerticalCurve.StartStation, p.Second.curve))),
          $"round {round} layout");
        // The reported extremes are at least what a fixed grid of stations sees, and nothing changes outside the range.
        double most = 0, least = 0;
        var common = answer["range"]!["common"];
        Check((common == null) == (Math.Min(start[^1].station, goal[^1].station) <= Math.Max(start[0].station, goal[0].station)), $"round {round}: common range");
        if (common == null) continue;
        foreach (var (s, was) in old)
        {
          var now = Height(profile, s);
          if (double.IsNaN(was) || double.IsNaN(now)) continue;
          (most, least) = (Math.Max(most, now - was), Math.Min(least, now - was));
          if (Math.Abs(now - was) > 1e-5)
            Check(answer["heightChange"] != null && s >= (double)answer["heightChange"]!["from"]! - 1e-6 && s <= (double)answer["heightChange"]!["to"]! + 1e-6, $"round {round}: change at {s} outside the reported range: {answer.ToJsonString()} from {string.Join(" ", start)}");
        }
        var raise = (double?)answer["heightChange"]?["largestRaise"]?["value"] ?? 0;
        var lower = (double?)answer["heightChange"]?["largestLowering"]?["value"] ?? 0;
        Check(raise >= most - 1e-5 && raise <= most + 0.2 && lower <= least + 1e-5 && lower >= least - 0.2, $"round {round}: extremes {raise} {lower} against {most} {least}");
      }
      Check(done > 200 && refused > 200, $"both outcomes covered: {done} done, {refused} refused");
      Console.WriteLine($"PASS profile PVI edits: measured case, refusals, ignored change, {done} random edits done and {refused} refused");

      static double Height(Profile profile, double s) => s < profile.StartingStation || s > profile.EndingStation ? double.NaN : profile.PVIs.Height(s);
      static List<(double station, double elevation, double curve, bool byK)> RandomLayout(Random random, int count)
      {
        var list = new List<(double station, double elevation, double curve, bool byK)>();
        double station = random.Next(0, 80);
        for (var i = 0; i < count; i++)
        {
          var curve = i == 0 || i == count - 1 || random.Next(3) == 0 ? 0 : random.Next(5, 70);
          var byK = curve > 0 && random.Next(2) == 0;
          list.Add((station, 100 + random.Next(-50, 51) / 10.0, byK ? curve / 4 + 1 : curve, byK));
          station += random.Next(40, 110);
        }
        return list;
      }
      // Independent of the recipe: order, range, two grades at a curve, and half lengths within the distance.
      static bool Fits(List<(double station, double elevation, double curve, bool byK)> p)
      {
        if (p.Count < 2 || p[0].station < 0 || p[^1].station > 1000 || p[0].curve > 0 || p[^1].curve > 0) return false;
        for (var i = 1; i < p.Count; i++) if (p[i].station <= p[i - 1].station + 1e-6) return false;
        var half = new double[p.Count];
        for (var i = 1; i < p.Count - 1; i++)
        {
          if (p[i].curve == 0) continue;
          var change = Math.Abs((p[i + 1].elevation - p[i].elevation) / (p[i + 1].station - p[i].station) - (p[i].elevation - p[i - 1].elevation) / (p[i].station - p[i - 1].station)) * 100;
          if (change < 1e-7) return false;
          half[i] = (p[i].byK ? p[i].curve * change : p[i].curve) / 2;
        }
        for (var i = 1; i < p.Count; i++) if (half[i - 1] + half[i] > p[i].station - p[i - 1].station + 1e-6) return false;
        return true;
      }
    }

    private static void GroundComparison(Recipes recipes)
    {
      var model = recipes.Create("profiles/compare_profile_to_surface");
      AddLayout(model, (0, 100, 0), (100, 110, 0), (200, 100, 0));
      var tin = new TinSurface { Name = "Terrain", Elevations = (x, y) => x > 180 ? throw new Autodesk.Civil.PointNotOnEntityException() : 104 + y };
      model.Database.Add(0x30, tin);
      model.Inputs["surfaceHandle"] = "30";
      model.Inputs["step"] = 7.0;
      var data = model.Read();
      var runs = data["runs"]!.AsArray();
      Check((string?)data["status"] == "complete" && runs.Count == 4 && string.Join(",", runs.Select(r => (string?)r!["kind"])) == "cut,fill,cut,noGround",
        "cut, fill, cut and the missing end: " + data.ToJsonString());
      static bool Close(double? a, double b, double t = 2e-3) => a.HasValue && Math.Abs(a.Value - b) <= t;
      Check(Close(double.Parse((string)runs[0]!["toKey"]!, System.Globalization.CultureInfo.InvariantCulture), 40) && Close((double?)runs[1]!["length"], 120)
        && Close((double?)runs[1]!["largest"], 6) && (string?)runs[1]!["largestAtKey"] == "100" && Close((double?)runs[0]!["area"], -80)
        && Close((double?)runs[1]!["area"], 360) && (int?)data["totals"]![0]!["crossings"] == 2, "crossings at 40 and 160, area under the tent");
      model.Inputs["offsets"] = new[] { 0.0, -2 };
      model.Inputs["designShift"] = -0.5;
      model.Inputs["view"] = "rows";
      model.Inputs["limit"] = 3;
      data = model.Read();
      Check((int?)data["delivered"] == 3 && (int?)data["nextRowOffset"] == 3 && Close((double?)data["rows"]![0]!["difference"], -4.5)
        && Close((double?)data["totals"]![1]!["highest"], 7.5), "shift and an offset to the left, paged");
      model.Inputs.Remove("offsets"); model.Inputs.Remove("designShift"); model.Inputs.Remove("view"); model.Inputs.Remove("surfaceHandle");
      var ground = new Profile { AlignmentId = new(new(0x12)), Name = "Ground", ProfileType = ProfileType.EG, StartingStation = 50, Elevations = s => s < 120 ? 90 : 107 };
      model.Database.Add(0x31, ground);
      model.Inputs["groundProfileHandle"] = "31";
      data = model.Read();
      Check(string.Join(",", data["runs"]!.AsArray().Select(r => (string?)r!["kind"])) == "noGround,fill,cut" || string.Join(",", data["runs"]!.AsArray().Select(r => (string?)r!["kind"])) == "noGround,fill,cut,noGround",
        "a ground profile that starts later: " + data["runs"]!.ToJsonString());
      Check(model.Transaction.WriteOpens == 0, "comparison opens nothing for write");
      model.Inputs["surfaceHandle"] = "30";
      Check((bool?)model.Read()["success"] == false, "one ground source only");
      Console.WriteLine("PASS profile against ground: runs, crossings, areas, offsets, missing ground");
    }
  }
}
