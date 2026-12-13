namespace RecipeFixtures;

public sealed partial class Baseline
{
  public List<CorridorTransitionSet>? Transitions { get; set; } = new();
  public List<CorridorTransitionSet> getTransitions() => Transitions ?? throw new InvalidOperationException("Unavailable");
}
public sealed class CorridorTransitionSet
{
  public List<CorridorTransition?> Items { get; } = new();
  public int TransitionCount => Items.Count;
  public string Name { get; init; } = "Transition";
  public string SubassemblyName { get; init; } = "Lane";
  public string NameType { get; init; } = "Subassembly";
  public bool StationLocked { get; init; }
  public CorridorTransition GetTransitionAt(int i) => Items[i] ?? throw new InvalidOperationException("Unreadable transition");
}
public sealed record CorridorTransition(double? Start, double? End, string? Direction = "Right", string ParameterName = "Width")
{
  public bool HasStartStation => Start.HasValue;
  public bool HasEndStation => End.HasValue;
  public double StartStation => Start ?? throw new InvalidOperationException("Start absent");
  public double EndStation => End ?? throw new InvalidOperationException("End absent");
  public bool HasSide => Direction != null;
  public string Side => Direction ?? throw new InvalidOperationException("No side");
  public object? StartValue { get; init; } = 3.5;
  public object? EndValue { get; init; } = 4;
  public string TransitionType => "Linear";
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
