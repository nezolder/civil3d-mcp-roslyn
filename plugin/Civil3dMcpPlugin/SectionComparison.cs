using System.Globalization;
using System.Text.Json;

namespace Civil3DMcpPlugin;

/// <summary>
/// A comparison of two detached road_section archive pages. Both were
/// sampled independently. Pair requested raw stations, then check the
/// actual built station, location in the model and quality of each pair.
/// </summary>
internal static class SectionComparison
{
  private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
  private sealed record Scope(string Format, string ScopeKey, string CorridorHandle, Guid BaselineGuid,
    string Units, string InnerCode, string OuterCode, string Side, bool? CorridorOutOfDate, bool? ReferenceStale,
    bool? ReferenceUnavailable, int Requests, int StartIndex, int EndExclusive, string? LinkCode, bool? ExactCodes)
  {
    internal bool Partial => StartIndex != 0 || EndExclusive != Requests;
    internal bool Stale => CorridorOutOfDate == true || ReferenceStale == true;
  }
  private sealed record Observation(int RequestIndex, string RequestedKey, string? StationKey, string Side, string Status,
    Guid[]? RegionGuids, bool? RebuildEnabled, string? AssemblyHandle, string? Subassembly, bool? Direct,
    string[]? Exact, Scope? SectionScope)
  {
    internal bool Measured => Status is "within" or "outside" or "measured";
  }
  private readonly record struct Key(double Requested, string Side, int Occurrence);
  private sealed record Page(Scope Scope, Dictionary<Key, Observation> Rows);
  internal sealed record Output(object Summary, IReadOnlyList<object> Rows);

  private static ArgumentException Invalid() =>
    new("Supply two complete files from road_section with view archive. Empty, incomplete or incompatible files cannot be compared.");

  private static double Number(string value) =>
    double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n)
      ? n : throw Invalid();

  private static Page Read(IEnumerable<JsonElement> items, CancellationToken token)
  {
    var rows = new Dictionary<Key, Observation>();
    Scope? scope = null;
    var counts = new Dictionary<(double, string), int>();
    foreach (var item in items)
    {
      token.ThrowIfCancellationRequested();
      var row = item.Deserialize<Observation>(Json) ?? throw Invalid();
      if (rows.Count == 0)
      {
        scope = row.SectionScope ?? throw Invalid();
        // Version 2 conflated rebuild selection and stale geometry. An old
        // "pending: false" cannot certify that a region took part in a rebuild.
        if (scope.Format == "road-section-v2")
          throw new ArgumentException("Version 2 archives cannot verify rebuild participation. " +
            "Capture both road_section measurements again with the current version. " +
            "If the earlier state is unavailable, the comparison remains unverified.");
        if (scope.Format != "road-section-v3" || scope.ScopeKey is not { Length: 64 } ||
          scope.BaselineGuid == Guid.Empty || string.IsNullOrEmpty(scope.CorridorHandle)
          || scope.Side is not ("both" or "left" or "right") || !scope.CorridorOutOfDate.HasValue
          || !scope.ReferenceUnavailable.HasValue || scope.StartIndex < 0
          || scope.StartIndex >= scope.EndExclusive || scope.EndExclusive > scope.Requests
          || scope.EndExclusive - scope.StartIndex > 2000) throw Invalid();
      }
      var sides = scope!.Side == "both" ? 2 : 1;
      if (row.RequestIndex != scope.StartIndex + rows.Count / sides ||
        row.Side != (sides == 1 ? scope.Side : rows.Count % 2 == 0 ? "left" : "right") ||
        string.IsNullOrEmpty(row.Status) || row.Measured && (row.Exact is not { Length: 10 } || row.StationKey == null))
        throw Invalid();
      var requested = Number(row.RequestedKey);
      var occurrence = counts.GetValueOrDefault((requested, row.Side));
      counts[(requested, row.Side)] = occurrence + 1;
      rows.Add(new(requested, row.Side, occurrence), row);
    }
    if (scope == null || rows.Count != (scope.EndExclusive - scope.StartIndex) * (scope.Side == "both" ? 2 : 1))
      throw Invalid();
    return new(scope, rows);
  }

  private static string? Reason(Observation? before, Observation? after, bool stale, bool referenceUnavailable)
  {
    if (before == null) return "added";
    if (after == null) return "removed";
    if (before.Status == "duplicate" && after.Status == "duplicate") return "duplicate";
    if (referenceUnavailable) return "referenceUnavailable";
    if (!before.Measured || !after.Measured) return "unmeasured";
    if (before.StationKey != after.StationKey) return "differentStation";
    if (stale) return "stale";
    if (before.RegionGuids is not [var prior] || after.RegionGuids is not [var current] ||
      prior == Guid.Empty || current == Guid.Empty) return "uncertainRegion";
    if (before.RebuildEnabled == null || after.RebuildEnabled == null) return "unknownRebuildState";
    if (before.RebuildEnabled == false || after.RebuildEnabled == false) return "rebuildDisabled";
    if (string.IsNullOrEmpty(before.AssemblyHandle) || string.IsNullOrEmpty(after.AssemblyHandle) ||
      string.IsNullOrEmpty(before.Subassembly) || string.IsNullOrEmpty(after.Subassembly) ||
      !before.Direct.HasValue || !after.Direct.HasValue) return "uncertainIdentity";
    if (prior != current || before.AssemblyHandle != after.AssemblyHandle ||
      before.Subassembly != after.Subassembly || before.Direct != after.Direct) return "differentSource";
    return null;
  }

  internal static Output Between(IEnumerable<JsonElement> prior, IEnumerable<JsonElement> current,
    double distanceTolerance, double slopeTolerancePoints, CancellationToken token = default)
  {
    var before = Read(prior, token);
    var after = Read(current, token);
    var scope = after.Scope;
    if (before.Scope.ScopeKey != scope.ScopeKey || before.Scope.BaselineGuid != scope.BaselineGuid ||
      before.Scope.CorridorHandle != scope.CorridorHandle || before.Scope.Units != scope.Units ||
      before.Scope.InnerCode != scope.InnerCode || before.Scope.OuterCode != scope.OuterCode ||
      before.Scope.Side != scope.Side)
      throw new ArgumentException("Re-read with the same corridor, baseline, codes, station selection, page and design criteria.");
    var rows = new List<object>();
    var reasons = new Dictionary<string, int>();
    var changed = 0;
    var movedInPlan = 0;
    var maxShift = 0d;
    var referenceUnavailable = before.Scope.ReferenceUnavailable == true || scope.ReferenceUnavailable == true;
    var reviewed = 0;
    var duplicates = 0;
    var nowOutside = 0;
    var nowWithin = 0;
    var stillOutside = 0;
    foreach (var key in before.Rows.Keys.Union(after.Rows.Keys)
      .OrderBy(k => k.Requested).ThenBy(k => k.Occurrence).ThenBy(k => k.Side, StringComparer.Ordinal))
    {
      token.ThrowIfCancellationRequested();
      var a = before.Rows.GetValueOrDefault(key);
      var b = after.Rows.GetValueOrDefault(key);
      var reason = Reason(a, b, before.Scope.Stale || scope.Stale, referenceUnavailable);
      bool? differs = null;
      bool? moved = null;
      object? delta = null;
      if (reason == "duplicate") duplicates++;
      else if (reason != null) reasons[reason] = reasons.GetValueOrDefault(reason) + 1;
      else
      {
        var values = b!.Exact!.Zip(a!.Exact!, (end, start) => Number(end) - Number(start)).ToArray();
        if (values.Any(v => !double.IsFinite(v))) throw Invalid();
        var innerShift = double.Hypot(values[6], values[7]);
        var outerShift = double.Hypot(values[8], values[9]);
        var shift = Math.Max(innerShift, outerShift);
        if (!double.IsFinite(shift)) throw Invalid();
        maxShift = Math.Max(maxShift, shift);
        moved = shift > distanceTolerance;
        if (moved.Value) movedInPlan++;
        differs = moved.Value || values.Take(5).Any(v => Math.Abs(v) > distanceTolerance)
          || Math.Abs(values[5]) > slopeTolerancePoints;
        reviewed++;
        if (differs.Value) changed++;
        if (a.Status == "within" && b.Status == "outside") nowOutside++;
        if (a.Status == "outside" && b.Status == "within") nowWithin++;
        if (a.Status == "outside" && b.Status == "outside") stillOutside++;
        delta = new { innerOffset = values[0], innerElevation = values[1], outerOffset = values[2],
          outerElevation = values[3], width = values[4], slopePoints = values[5],
          innerShift, outerShift, innerX = values[6], innerY = values[7], outerX = values[8], outerY = values[9] };
      }
      rows.Add(new
      {
        requestedKey = (b ?? a)!.RequestedKey, side = key.Side,
        beforeIndex = a?.RequestIndex, afterIndex = b?.RequestIndex,
        beforeStationKey = a?.StationKey, stationKey = b?.StationKey,
        beforeStatus = a?.Status, status = b?.Status,
        attention = reason != "duplicate" && (differs != false || a?.Status != b?.Status || b?.Status == "outside"),
        changed = differs, moved, reason, delta,
      });
    }
    var unknown = rows.Count - duplicates - reviewed;
    return new(new
    {
      corridorHandle = scope.CorridorHandle, baselineGuid = scope.BaselineGuid,
      units = scope.Units, innerCode = scope.InnerCode, outerCode = scope.OuterCode,
      linkCode = scope.LinkCode, exactCodes = scope.ExactCodes ?? false,
      distanceTolerance, slopeTolerancePoints,
      coverage = reviewed == 0 ? "unknown" :
        unknown != 0 || before.Scope.Partial || scope.Partial ? "partial" : "complete",
      beforeStale = before.Scope.Stale, afterStale = scope.Stale,
      referenceUnavailable, movedInPlan, maxPlanShift = reviewed == 0 ? (double?)null : maxShift,
      partialPage = before.Scope.Partial || scope.Partial,
      reviewed, changed, unchanged = reviewed - changed, unknown, reasons, duplicates, nowWithin, nowOutside, stillOutside,
    }, rows);
  }
}
