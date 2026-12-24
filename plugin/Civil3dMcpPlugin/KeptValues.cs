using System.Text.Json.Nodes;

namespace Civil3DMcpPlugin;

/// <summary>Groups of values that Civil 3D neither takes back with a rolled back transaction nor with its Undo.</summary>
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
/// <param name="Part">Which part, in a way that a new name or another region beside it does not change; null for the object itself.</param>
/// <param name="Place">The same for a reader: "baseline 1, region 2 (Main)".</param>
/// <param name="Value">The handles of a list of targets, else one text.</param>
internal sealed record KeptValue(
  string Handle, string? Name, string? Part, string? Place, string Setting, IReadOnlyList<string> Value, bool IsList = false)
{
  internal (string Handle, string? Part, string Setting) Key => (Handle, Part, Setting);
}

/// <summary>What became of such values after a preview, a failed script or an Undo.</summary>
/// <param name="SetBack">Values that Civil 3D had left changed and that are the old ones again.</param>
/// <param name="Left">Values that are still as the write set them, with what they were.</param>
/// <param name="Unread">Not all of them could be read, so they were not all compared.</param>
internal sealed record KeptOutcome(int SetBack, IReadOnlyList<(KeptValue Before, KeptValue Now)> Left, bool Unread)
{
  internal const int MaxListed = 20;

  internal bool Clean => Left.Count == 0 && !Unread;

  /// <summary>The fields for the receipt; none when there was nothing to do.</summary>
  internal void AddTo(JsonObject json)
  {
    if (SetBack > 0) json["valuesSetBack"] = SetBack;
    if (Left.Count > 0)
    {
      var rows = new JsonArray();
      foreach (var (before, now) in Left.Take(MaxListed))
      {
        var row = new JsonObject { ["handle"] = before.Handle, ["name"] = before.Name };
        if (before.Place != null) row["place"] = before.Place;
        row["setting"] = before.Setting;
        row["before"] = Show(before);
        row["now"] = Show(now);
        rows.Add(row);
      }
      json["notRestored"] = rows;
      if (Left.Count > MaxListed) json["notRestoredCount"] = Left.Count;
    }
    if (Unread) json["valuesUnread"] = true;
  }

  private static JsonNode? Show(KeptValue item)
    => item.IsList ? new JsonArray(item.Value.Select(value => (JsonNode?)value).ToArray()) : item.Value.FirstOrDefault();
}

/// <summary>
/// The values of a drawing that Civil 3D leaves changed when a write is taken
/// back, read before a write that may change one. After a preview, a failed
/// script and an Undo the plugin sets them back itself and reports what it
/// could not. Seen live on Civil 3D 2025.2.6 (undo-leftovers.mjs and
/// preview-survivors.mjs in scripts/live-checks): the built corridor is the
/// old one again and its target is not, and a save writes that to the file.
/// Holds no Autodesk object.
/// </summary>
/// <param name="Complete">False when some could not be read, or reading took too long.</param>
internal sealed record KeptValues(KeptKinds Kinds, IReadOnlyList<KeptValue> Items, bool Complete)
{
  /// <summary>
  /// What such a value belongs to or is changed with; a rebuild alone can move
  /// the mid-ordinate distances. A name in a comment only costs a reading.
  /// </summary>
  private static readonly (string Name, KeptKinds Kind)[] Names =
  {
    ("Corridor", KeptKinds.CorridorRegions),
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

  /// <param name="found">The first reading after the write was taken back.</param>
  /// <param name="now">The reading after the values were set back.</param>
  internal static KeptOutcome Outcome(KeptValues before, KeptValues found, KeptValues now)
  {
    var left = Differences(before, now);
    return new KeptOutcome(Math.Max(0, Differences(before, found).Count - left.Count), left, !(before.Complete && now.Complete));
  }
}
