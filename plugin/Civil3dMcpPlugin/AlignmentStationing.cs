#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace Civil3DMcpPlugin;

/// <summary>Numeric station equations, independent of Civil display formatting.</summary>
public sealed class AlignmentStationing
{
  private readonly List<Span> _spans = new();
  private sealed record Span(double Start, double End, double LabelFrom, double LabelTo, int Direction);

  internal AlignmentStationing(double start, double end, double endWithEquations,
    IEnumerable<(double raw, double before, double after, bool increasing)> equations)
  {
    if (!double.IsFinite(start) || !double.IsFinite(end) || end < start || !double.IsFinite(end - start))
      throw new ArgumentException("Invalid raw alignment range.");
    var from = start;
    var label = start;
    var direction = 1;

    void Add(double to, double back)
    {
      var predicted = label + direction * (to - from);
      if (!double.IsFinite(to) || !double.IsFinite(back) || !double.IsFinite(predicted)
        || to < from || to > end || !Agrees(predicted, back)
        || (to > from && direction * (back - label) <= 0))
        throw new ArgumentException("Station equations disagree with the reported back or end station.");
      _spans.Add(new Span(from, to, label, back, direction));
    }

    foreach (var eq in equations.OrderBy(item => item.raw))
    {
      if (!double.IsFinite(eq.after) || (_spans.Count != 0 && eq.raw == from))
        throw new ArgumentException("A station equation is incomplete or shares its raw station.");
      Add(eq.raw, eq.before);
      from = eq.raw;
      label = eq.after;
      direction = eq.increasing ? 1 : -1;
    }
    Add(end, endWithEquations);
  }

  /// <summary>
  /// Both numeric labels at a jump may describe the same physical station.
  /// A repeated number can mean several distinct locations. A gap has none.
  /// </summary>
  public IReadOnlyList<double> RawCandidates(double reportedStation)
  {
    if (!double.IsFinite(reportedStation)) throw new ArgumentOutOfRangeException(nameof(reportedStation));
    var candidates = new List<double>();
    foreach (var span in _spans)
    {
      if (reportedStation < Math.Min(span.LabelFrom, span.LabelTo)
        || reportedStation > Math.Max(span.LabelFrom, span.LabelTo)) continue;
      var raw = reportedStation == span.LabelFrom ? span.Start
        : reportedStation == span.LabelTo ? span.End
        : span.Start + span.Direction * (reportedStation - span.LabelFrom);
      if (!double.IsFinite(raw) || raw < span.Start || raw > span.End)
        throw new ArithmeticException("The station cannot be represented within the selected span.");
      if (candidates.Count == 0 || raw != candidates[^1]) candidates.Add(raw);
    }
    return candidates.AsReadOnly();
  }

  // This tolerance validates Civil totals. Never widen a label interval or merge candidate stations.
  private static bool Agrees(double measured, double reported) =>
    Math.Abs(measured - reported) <= Math.Max(1e-8, Math.Abs(measured) * 2e-14);

  internal static double[] Grid(double start, double end, double step, int maxCount)
  {
    if (!double.IsFinite(start) || !double.IsFinite(end) || !double.IsFinite(step)
      || step <= 0 || end < start || maxCount < 1)
      throw new ArgumentException("Use a finite increasing range, positive step and positive count limit.");
    if (start == end) return new[] { start };
    var result = new List<double> { start };
    for (var index = 1; index < maxCount; index++)
    {
      // Evaluate from the origin each time. Include the exact end once, even
      // when the step is a decimal fraction or the final interval is shorter.
      var raw = Math.FusedMultiplyAdd(step, index, start);
      var scale = Math.Max(Math.Abs(start), Math.Abs(end));
      var rounding = Math.Min(step / 4, (scale - Math.BitDecrement(scale)) * 4);
      if (raw >= end || end - raw <= rounding)
      {
        result.Add(end);
        return result.ToArray();
      }
      if (raw <= result[^1]) throw new ArgumentException("The step is too small at these stations.");
      result.Add(raw);
    }
    throw new ArgumentException("The station range exceeds the requested sample budget. Split it or increase the step.");
  }
}
