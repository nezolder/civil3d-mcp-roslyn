using System.Text.Json.Nodes;

namespace Civil3DMcpPlugin;

/// <summary>Groups of values that Civil 3D's Undo leaves as the undone write set them.</summary>
[Flags]
internal enum KeptKinds
{
  None = 0,
  /// <summary>Targets and mid-ordinate distances of corridor regions.</summary>
  CorridorRegions = 1,
  /// <summary>Whether a sample line is locked to its station.</summary>
  SampleLines = 2,
  /// <summary>The two curve group names of alignment entities.</summary>
  AlignmentEntities = 4,
}

/// <summary>One such value.</summary>
/// <param name="Handle">The object it belongs to, or whose part it belongs to.</param>
/// <param name="Place">Which part: "baseline 1, region 2 (Main)"; null for the object itself.</param>
/// <param name="Value">The handles of a list of targets, else one text.</param>
internal sealed record KeptValue(
  string Handle, string? Name, string? Place, string Setting, IReadOnlyList<string> Value, bool IsList = false)
{
  internal (string, string?, string) Key => (Handle, Place, Setting);
}

/// <summary>
/// The values of a drawing that an Undo does not bring back, read before a
/// write that may change one and again after its Undo. Seen live on Civil 3D
/// 2025.2.6 (scripts/live-checks/undo-leftovers.mjs and preview-survivors.mjs
/// --undo yes): the built corridor is the old one again, its target is not,
/// and the next rebuild builds the undone target. Holds no Autodesk object.
/// </summary>
/// <param name="Complete">False when some could not be read, or reading took too long.</param>
internal sealed record KeptValues(KeptKinds Kinds, IReadOnlyList<KeptValue> Items, bool Complete)
{
  internal const int MaxListed = 20;

  /// <summary>What changes such a value. A name in a comment only costs a reading.</summary>
  private static readonly (string Name, KeptKinds Kind)[] Names =
  {
    ("SetTargets", KeptKinds.CorridorRegions),
    ("MODAlongCurves", KeptKinds.CorridorRegions),
    ("MODAlongTargetCurves", KeptKinds.CorridorRegions),
    ("LockToStation", KeptKinds.SampleLines),
    ("CurveGroupIndex", KeptKinds.AlignmentEntities),
    ("CurveGroupSubEntityIndex", KeptKinds.AlignmentEntities),
  };

  /// <summary>The groups a script may change, by the names in its text, so that reflection counts too.</summary>
  internal static KeptKinds KindsIn(string code)
    => Names.Where(item => code.Contains(item.Name, StringComparison.Ordinal))
      .Aggregate(KeptKinds.None, (kinds, item) => kinds | item.Kind);

  /// <summary>The values that are not what they were, with both; a part that is in one reading only is not compared.</summary>
  internal static IReadOnlyList<(KeptValue Before, KeptValue Now)> Differences(KeptValues before, KeptValues now)
  {
    var later = new Dictionary<(string, string?, string), KeptValue>();
    foreach (var item in now.Items) later[item.Key] = item;
    return before.Items
      .Where(item => later.TryGetValue(item.Key, out var other) && !item.Value.SequenceEqual(other.Value))
      .Select(item => (item, later[item.Key]))
      .ToList();
  }

  internal static JsonArray ToJson(IEnumerable<(KeptValue Before, KeptValue Now)> differences)
  {
    var rows = new JsonArray();
    foreach (var (before, now) in differences.Take(MaxListed))
    {
      var row = new JsonObject { ["handle"] = before.Handle, ["name"] = before.Name };
      if (before.Place != null) row["place"] = before.Place;
      row["setting"] = before.Setting;
      row["before"] = Show(before);
      row["now"] = Show(now);
      rows.Add(row);
    }
    return rows;
  }

  private static JsonNode? Show(KeptValue item)
    => item.IsList ? new JsonArray(item.Value.Select(value => (JsonNode?)value).ToArray()) : item.Value.FirstOrDefault();
}
