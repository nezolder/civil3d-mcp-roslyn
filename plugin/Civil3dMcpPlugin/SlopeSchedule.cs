#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Civil3DMcpPlugin;

/// <summary>
/// A caller's independent design reference at raw stations, in outward percent.
/// No implied grade between spans or selection among overlapping definitions.
/// </summary>
public sealed class SlopeSchedule
{
  private enum Curve { Linear, BayTaper, CubicIn, CubicOut, ParabolicIn, ParabolicOut, ReverseParabolic }
  private sealed record Span(double Start, double End, double From, double To, Curve Shape);
  private readonly Span[] _left;
  private readonly Span[] _right;

  internal SlopeSchedule(IEnumerable<(string side, double start, double end,
    double fromPercent, double toPercent, string curve)> spans)
  {
    ArgumentNullException.ThrowIfNull(spans);
    var left = new List<Span>();
    var right = new List<Span>();
    int row = 0;
    foreach (var (side, start, end, from, to, curve) in spans)
    {
      var output = Side(side) == "left" ? left : right;
      if (!double.IsFinite(start) || !double.IsFinite(end) || start >= end || !double.IsFinite(end - start)
          || !double.IsFinite(from) || !double.IsFinite(to) || !double.IsFinite(to - from))
        throw new ArgumentException($"slopeSpans[{row}] needs finite percentages and a positive finite raw station interval.");
      var name = curve?.Trim();
      if (!Enum.TryParse<Curve>(name, true, out var shape)
          || !string.Equals(name, shape.ToString(), StringComparison.OrdinalIgnoreCase) || !Enum.IsDefined(shape))
        throw new ArgumentException($"Choose a curve for slopeSpans[{row}] from {string.Join(", ", Enum.GetNames<Curve>())}.");
      output.Add(new(start, end, from, to, shape));
      row++;
    }
    _left = Sorted("left", left);
    _right = Sorted("right", right);
  }

  private static string Side(string side) => side?.Trim().ToLowerInvariant() switch
  {
    "left" => "left",
    "right" => "right",
    _ => throw new ArgumentException("Use left or right for each slope span."),
  };

  private static Span[] Sorted(string side, List<Span> spans)
  {
    spans.Sort((a, b) => a.Start.CompareTo(b.Start));
    for (var i = 1; i < spans.Count; i++)
    {
      var a = spans[i - 1];
      var b = spans[i];
      if (a.End > b.Start || a.End == b.Start && a.To != b.From)
        throw new ArgumentException($"Overlapping or conflicting {side} slope spans at {Key(b.Start)}. Shared endpoints must agree.");
    }
    return spans.ToArray();
  }

  private static string Key(double n) => n == 0 ? "0" : n.ToString("R", CultureInfo.InvariantCulture);
  private Span[] Spans(string side) => Side(side) == "left" ? _left : _right;
  public int Count(string side) => Spans(side).Length;

  /// <summary>Stable definition for comparing two independent measurements.</summary>
  public IEnumerable<string> Definition()
  {
    foreach (var side in new[] { "left", "right" })
    foreach (var s in Spans(side))
    {
      yield return side;
      yield return Key(s.Start);
      yield return Key(s.End);
      yield return Key(s.From);
      yield return Key(s.To);
      yield return s.Shape.ToString();
    }
  }

  /// <summary>Evaluate at the actual built station, never at the pre-snap request.</summary>
  public double? At(string side, double station)
  {
    if (!double.IsFinite(station)) throw new ArgumentOutOfRangeException(nameof(station));
    var spans = Spans(side);
    int lo = 0, hi = spans.Length;
    while (lo < hi)
    {
      var i = lo + (hi - lo) / 2;
      if (spans[i].End < station) lo = i + 1;
      else hi = i;
    }
    if (lo == spans.Length || station < spans[lo].Start) return null;
    var span = spans[lo];
    if (station == span.Start) return span.From;
    if (station == span.End) return span.To;

    // Civil 3D 2025 Help, About Corridor Transitions, GUID-5322CBCB-4CE8-4087-8F58-406A68B90EAC.
    // Normalize station distance first. Preserve outward signs on both sides.
    var u = (station - span.Start) / (span.End - span.Start);
    var v = 1 - u;
    var f = span.Shape switch
    {
      Curve.Linear => u,
      Curve.BayTaper when u < 1d / 3 => 2.25 * u * u,
      Curve.BayTaper when u < 2d / 3 => 1.5 * u - 0.25,
      Curve.BayTaper => 1 - 2.25 * v * v,
      Curve.CubicIn => 1 - v * v * v,
      Curve.CubicOut => u * u * u,
      Curve.ParabolicIn => 1 - v * v,
      Curve.ParabolicOut => u * u,
      Curve.ReverseParabolic => u < 0.5 ? 2 * u * u : 1 - 2 * v * v,
      _ => throw new InvalidOperationException("Unknown transition shape."),
    };
    return span.From + f * (span.To - span.From);
  }
}
