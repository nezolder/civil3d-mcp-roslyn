#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace Civil3DMcpPlugin;

/// <summary>Directed dependency links between handles in one drawing.</summary>
public sealed class DrawingDependencies
{
  private static readonly StringComparer Order = StringComparer.OrdinalIgnoreCase;
  private readonly Dictionary<string, HashSet<string>> _outputs = new(Order);

  public void Link(string source, string dependent)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(source);
    ArgumentException.ThrowIfNullOrWhiteSpace(dependent);
    if (!_outputs.TryGetValue(source, out var targets)) _outputs.Add(source, targets = new(Order));
    targets.Add(dependent);
  }

  public sealed record Impact(string[] Reached, string[][] Layers, string[][] Cycles, string[] Blocked);

  /// <summary>
  /// Follow changes downstream. Topologically order just the reachable subgraph.
  /// Cycles and the components they prevent from being scheduled are separate.
  /// </summary>
  public Impact Trace(IEnumerable<string> changed)
  {
    var reached = new HashSet<string>(Order);
    var queue = new Queue<string>();
    foreach (var source in changed)
    {
      ArgumentException.ThrowIfNullOrWhiteSpace(source);
      if (reached.Add(source)) queue.Enqueue(source);
    }

    var predecessors = new Dictionary<string, List<string>>(Order);
    while (queue.TryDequeue(out var source))
    {
      if (!_outputs.TryGetValue(source, out var targets)) continue;
      foreach (var target in targets)
      {
        if (reached.Add(target)) queue.Enqueue(target);
        if (!predecessors.TryGetValue(target, out var inputs)) predecessors.Add(target, inputs = new());
        inputs.Add(source);
      }
    }

    var remaining = predecessors.ToDictionary(kv => kv.Key, kv => kv.Value.Count, Order);
    var ready = reached.Where(v => !remaining.ContainsKey(v)).ToList();
    var layers = new List<string[]>();
    while (ready.Count > 0)
    {
      ready.Sort(Order);
      layers.Add(ready.ToArray());
      var next = new List<string>();
      foreach (var node in ready)
      {
        if (!_outputs.TryGetValue(node, out var targets)) continue;
        foreach (var target in targets)
          if (--remaining[target] == 0) next.Add(target);
      }
      ready = next;
    }

    var residual = remaining.Where(kv => kv.Value > 0).Select(kv => kv.Key).ToHashSet(Order);
    var cycles = FindCycles(residual, predecessors);
    var blocked = residual.Except(cycles.SelectMany(c => c), Order).OrderBy(n => n, Order).ToArray();
    return new(reached.OrderBy(n => n, Order).ToArray(), layers.ToArray(), cycles, blocked);
  }

  // Two iterative depth-first traversals keep long chains off the Civil main thread's stack.
  private string[][] FindCycles(HashSet<string> residual, Dictionary<string, List<string>> inputs)
  {
    var seen = new HashSet<string>(Order);
    var finish = new Stack<string>();
    var explore = new Stack<(string Node, bool Returning)>();
    foreach (var root in residual)
    {
      explore.Push((root, false));
      while (explore.TryPop(out var item))
      {
        if (item.Returning) { finish.Push(item.Node); continue; }
        if (!seen.Add(item.Node)) continue;
        explore.Push((item.Node, true));
        if (_outputs.TryGetValue(item.Node, out var targets))
          foreach (var target in targets)
            if (residual.Contains(target)) explore.Push((target, false));
      }
    }

    var cycles = new List<string[]>();
    seen.Clear();
    var pending = new Stack<string>();
    while (finish.TryPop(out var root))
    {
      if (!seen.Add(root)) continue;
      pending.Push(root);
      var component = new List<string>();
      while (pending.TryPop(out var node))
      {
        component.Add(node);
        foreach (var source in inputs[node])
          if (residual.Contains(source) && seen.Add(source)) pending.Push(source);
      }
      if (component.Count > 1 || (_outputs.TryGetValue(root, out var edges) && edges.Contains(root)))
        cycles.Add(component.OrderBy(n => n, Order).ToArray());
    }
    return cycles.OrderBy(c => c[0], Order).ToArray();
  }
}
