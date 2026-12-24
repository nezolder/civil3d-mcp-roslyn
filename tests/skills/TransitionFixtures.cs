using Autodesk.Civil.DatabaseServices;

namespace RecipeFixtures;

public sealed partial class Baseline
{
  public List<CorridorTransitionSet>? Transitions { get; set; } = new();
  public int TransitionWrites { get; private set; }
  /// <summary>What Civil 3D keeps of the sets it is given.</summary>
  public Action<List<CorridorTransitionSet>>? OnSetTransitions { get; set; }
  /// <summary>Copies, as in Civil 3D: a change of them reaches the baseline only through SetTransitions.</summary>
  public List<CorridorTransitionSet> getTransitions() => (Transitions ?? throw new InvalidOperationException("Unavailable")).Select(s => s.Copy()).ToList();
  /// <summary>Seen live: an empty list is taken without a word and changes nothing.</summary>
  public void SetTransitions(IEnumerable<CorridorTransitionSet> sets)
  {
    TransitionWrites++;
    var kept = sets.Where(s => s.TransitionCount > 0).Select(s => s.Copy()).ToList();
    if (kept.Count == 0) return;
    OnSetTransitions?.Invoke(kept);
    Transitions = kept;
  }
}
public enum CorridorTransitionNameType { SubassemblyName, SubassemblyClassName }
public enum CorridorTransitionType { Linear, BayTaper, CubicIn, CubicOut, ParabolicIn, ParabolicOut, ReverseParabolic }
public sealed class CorridorTransitionSet
{
  private readonly BaselineRegion? _region;
  private readonly Subassembly? _part;
  public CorridorTransitionSet() { }
  /// <summary>The stand-in has no database behind an id, so a test says where the parts are.</summary>
  public static Func<ObjectId, Subassembly>? Parts { get; set; }
  public CorridorTransitionSet(string name, BaselineRegion region, ObjectId part, CorridorTransitionNameType nameType)
  {
    (Name, NameType, _region, _part) = (name, nameType, region, Parts!(part));
    SubassemblyName = _part.Name;
  }
  public List<CorridorTransition?> Items { get; init; } = new();
  public int TransitionCount => Items.Count;
  public string Name { get; init; } = "Transition";
  public string SubassemblyName { get; init; } = "Lane";
  public CorridorTransitionNameType NameType { get; init; }
  public bool StationLocked { get; set; }
  public string Comment { get; set; } = "";
  public CorridorTransition GetTransitionAt(int i) => Items[i] ?? throw new InvalidOperationException("Unreadable transition");
  public CorridorTransition AddTransition(string parameter)
  {
    if (!_part!.ParamsDouble.Any(p => p.Key == parameter)) throw new ArgumentException("Parameter name doesn't exist in subassembly.");
    if (Items.Count > 0 && Items[0]!.ParameterName != parameter) throw new ArgumentException("Parameter name is not unique.");
    var item = new CorridorTransition(null, null, _part.HasSide ? _part.Side : null, parameter) { Region = _region, StartValue = null, EndValue = null };
    Items.Add(item);
    return item;
  }
  public CorridorTransitionSet Copy() => new()
  {
    Name = Name, SubassemblyName = SubassemblyName, NameType = NameType, StationLocked = StationLocked, Comment = Comment,
    Items = Items.Select(i => i == null ? null : i with { }).ToList()
  };
}
public sealed record CorridorTransition(double? Start, double? End, string? Direction = "Right", string ParameterName = "Width")
{
  public BaselineRegion? Region { get; init; }
  private double? _start = Start, _end = End;
  public bool HasStartStation => _start.HasValue;
  public bool HasEndStation => _end.HasValue;
  public double StartStation { get => _start ?? throw new InvalidOperationException("Start absent"); set => _start = Inside(value); }
  public double EndStation
  {
    get => _end ?? throw new InvalidOperationException("End absent");
    set => _end = value < _start ? throw new ArgumentOutOfRangeException(nameof(value), "End station should not be less than start station.") : Inside(value);
  }
  private double Inside(double value) => Region != null && (value < Region.StartStation || value > Region.EndStation)
    ? throw new ArgumentOutOfRangeException(nameof(value), "Station is out of range of the transition set.") : value;
  public bool HasSide => Direction != null;
  public string Side => Direction ?? throw new InvalidOperationException("No side");
  public object? StartValue { get; set; } = 3.5;
  public object? EndValue { get; set; } = 4;
  public CorridorTransitionType TransitionType { get; set; }
}

internal static partial class Cases
{
  private static void Transitions(Recipes recipes)
  {
    var model = recipes.Create("corridors/corridor_transition_audit");
    var corridor = AddCorridor(model);
    var baseline = new Baseline { Built = [0, 10, 20, 30, 40, 50] };
    corridor.Baselines.Add(baseline);
    var group = new CorridorTransitionSet { StationLocked = true };
    baseline.Transitions!.AddRange([group, new()]);
    group.Items.AddRange([
      new(20, 30), new(10, 20), new(15, 25), new(15, 25, "Left"), new(15, 25, "Right", "Slope"),
      new(42, 43, null), new(25, null), new(31, 32) { EndValue = null }, null,
    ]);
    model.Inputs["limit"] = 1;
    var result = model.Read();
    Check((long?)result["candidateOverlaps"] == 2 && (int?)result["nextOverlapOffset"] == 1
      && (int?)result["nextTransitionOffset"] == 1 && (int?)result["matching"] == 8
      && (int?)result["inspected"] == 9 && (int?)result["emptySets"] == 1,
      "adjacency, side and parameter isolate overlap candidates while preserving total counts");
    Check((string?)result["status"] == "partial" && (int?)result["readErrors"] == 1 && (int?)result["incomplete"] == 2
      && (int?)result["unknownRange"] == 1 && (int?)result["noBuiltSample"] == 2,
      "absent station, missing value, inaccessible transition and missing sample are distinct");
    Check((string?)result["entries"]?[0]?["startKey"] == "20" && (bool?)result["entries"]?[0]?["locked"] == true
      && (double?)result["entries"]?[0]?["endValue"] == 4 && (string?)result["entries"]?[0]?["controlKeys"]?[0] == "10",
      "entry order follows the API and control keys include adjacent stations");
    model.Inputs["transitionOffset"] = 5;
    model.Inputs["overlapOffset"] = 1;
    result = model.Read();
    Check(result["entries"]?[0]?["side"] == null && (string?)result["entries"]?[0]?["startKey"] == "42"
      && (string?)result["overlaps"]?[0]?["startKey"] == "20" && result["nextOverlapOffset"] == null,
      "no Side access when HasSide is false and overlap detail is independently paged");
    model.Inputs.Remove("overlapOffset");
    model.Inputs.Remove("transitionOffset");
    model.Inputs["startStation"] = 100.0;
    group.Items.RemoveRange(6, 3);
    Check((string?)model.Read()["status"] == "noMatch", "legitimate empty range");
    model.Inputs.Remove("startStation");
    var random = new Random(991);
    group.Items.Clear();
    var intervals = Enumerable.Range(0, 200).Select(i =>
    {
      var lo = random.Next(0, 90);
      return (lo, hi: lo + random.Next(1, 10));
    }).ToList();
    foreach (var item in intervals) group.Items.Add(new(item.lo, item.hi));
    var pairs = intervals.Select((a, i) => intervals.Take(i).Count(b => Math.Max(a.lo, b.lo) < Math.Min(a.hi, b.hi))).Sum();
    Check((long?)model.Read()["candidateOverlaps"] == pairs, "sweep equals the independent all-pairs check");
    baseline.Built = null;
    result = model.Read();
    Check(result["noBuiltSample"] == null && result["stationError"] != null && (long?)result["candidateOverlaps"] == pairs,
      "configuration remains available without sampling evidence");
    baseline.Transitions = null;
    Check((string?)model.Read()["status"] == "partial" && model.Transaction.WriteOpens == 0,
      "no transition API cannot masquerade as an empty list");
    Console.WriteLine("PASS transition configuration, side/endpoint guards, native ordering, pages and 200-interval all-pairs check");
  }
}
