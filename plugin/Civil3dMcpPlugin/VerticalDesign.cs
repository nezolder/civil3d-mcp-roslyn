#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace Civil3DMcpPlugin;

/// <summary>Independent vertical geometry for the profile creation recipe's input model.</summary>
public sealed class VerticalDesign
{
  public sealed record Intersection(double Station, double Elevation, double Length, double? K,
    double? GradeIn, double? GradeOut, double? Extremum)
  {
    public double Start => Station - Length / 2;
    public double End => Station + Length / 2;
  }
  private readonly double[] _stations;
  public IReadOnlyList<Intersection> Points { get; }
  public IReadOnlyList<double> Controls { get; }

  internal VerticalDesign(IEnumerable<(double station, double elevation, double curveLength)> inputs, bool useK)
  {
    var values = inputs.ToArray();
    if (values.Length < 2) throw new ArgumentException("Supply at least two PVIs.");
    _stations = values.Select(p => p.station).ToArray();
    var grades = new double[values.Length - 1];
    for (var i = 0; i < values.Length; i++)
    {
      var (s, z, curve) = values[i];
      if (!double.IsFinite(s) || !double.IsFinite(z) || !double.IsFinite(curve) || curve < 0)
        throw new ArgumentException("Use finite PVI coordinates and nonnegative lengths or K values.");
      if ((i == 0 || i == values.Length - 1) && curve != 0)
        throw new ArgumentException("Endpoint PVIs cannot have vertical curves.");
      if (i == 0) continue;
      var span = s - values[i - 1].station;
      if (!double.IsFinite(span) || span <= 0)
        throw new ArgumentException("Raw PVI stations must increase strictly.");
      grades[i - 1] = (z - values[i - 1].elevation) / span;
      if (!double.IsFinite(grades[i - 1])) throw new ArgumentException("Invalid tangent grade.");
    }

    var points = new List<Intersection>();
    var controls = new SortedSet<double>(_stations);
    for (var i = 0; i < values.Length; i++)
    {
      var (s, z, value) = values[i];
      double? incoming = i == 0 ? null : grades[i - 1];
      double? outgoing = i == grades.Length ? null : grades[i];
      double? extremum = null, k = null;
      var length = 0.0;
      if (value > 0)
      {
        var change = outgoing!.Value - incoming!.Value;
        var percent = Math.Abs(change) * 100;
        if (!double.IsFinite(percent) || percent <= 1e-10)
          throw new ArgumentException("A parabola needs distinct finite grades.");
        length = useK ? value * percent : value;
        k = useK ? value : value / percent;
        if (!double.IsFinite(length) || !double.IsFinite(k.Value) || s - length / 2 >= s || s + length / 2 <= s)
          throw new ArgumentException("The curve length or K value cannot be represented.");
        var fraction = -incoming.Value / change;
        if (fraction > 0 && fraction < 1)
        {
          extremum = s + length * (fraction - 0.5);
          controls.Add(extremum.Value);
        }
      }
      var point = new Intersection(s, z, length, k, incoming, outgoing, extremum);
      if (i > 0 && points[^1].End >= point.Start)
        throw new ArgumentException("A symmetric curve touches or overlaps an adjacent curve or PVI.");
      points.Add(point);
      controls.Add(point.Start);
      controls.Add(point.End);
    }
    Points = points.AsReadOnly();
    Controls = Array.AsReadOnly(controls.ToArray());
  }

  public double ElevationAt(double rawStation)
  {
    if (!double.IsFinite(rawStation) || rawStation < _stations[0] || rawStation > _stations[^1])
      throw new ArgumentOutOfRangeException(nameof(rawStation));
    var position = Array.BinarySearch(_stations, rawStation);
    if (position >= 0 && Points[position].Length == 0) return Points[position].Elevation;
    var right = position >= 0 ? position : ~position;
    var left = right - 1;
    var curve = rawStation >= Points[right].Start ? Points[right] : Points[left];
    double z;
    if (curve.Length > 0 && rawStation >= curve.Start && rawStation <= curve.End)
    {
      var x = rawStation - curve.Start;
      var g = curve.GradeIn!.Value;
      z = curve.Elevation + g * (rawStation - curve.Station) +
        (curve.GradeOut!.Value - g) * (x / curve.Length) * x / 2;
    }
    else
    {
      var tangent = Points[left];
      z = tangent.Elevation + tangent.GradeOut!.Value * (rawStation - tangent.Station);
    }
    if (!double.IsFinite(z)) throw new ArithmeticException("The design elevation cannot be represented.");
    return z;
  }
}
