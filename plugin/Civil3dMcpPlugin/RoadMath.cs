#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Civil3DMcpPlugin;

/// <summary>Road calculations for scripts. No drawing or station state survives a call.</summary>
public sealed class RoadMath
{
  /// <summary>A single measured section. Keep one part per applied subassembly occurrence.</summary>
  public SectionGeometry Section() => new();

  /// <summary>A fresh index of the selected built stations of one baseline.</summary>
  public CorridorCodeIndex Codes() => new();

  /// <summary>Independent outward crossfall reference by side and raw station interval.</summary>
  public SlopeSchedule Slopes(IEnumerable<(string side, double start, double end,
    double fromPercent, double toPercent, string curve)> spans) => new(spans);

  /// <summary>Plan geometry of one width or offset target.</summary>
  public OffsetPath OffsetPath() => new();

  /// <summary>A fresh, drawing-local dependency graph for a single call.</summary>
  public DrawingDependencies Dependencies() => new();

  /// <summary>Tangent intersections and symmetric parabolas in drawing units.</summary>
  public VerticalDesign ProfileDesign(IEnumerable<(double station, double elevation, double curveLength)> pvis, bool useK = false)
    => new(pvis, useK);

  /// <summary>A raw station that survives the result serializer's significant-digit limit.</summary>
  public string StationKey(double station)
  {
    if (!double.IsFinite(station)) throw new ArgumentOutOfRangeException(nameof(station));
    return station == 0 ? "0" : station.ToString("R", CultureInfo.InvariantCulture);
  }

  /// <summary>Build once per baseline, then reuse the index for all requests.</summary>
  public BuiltStationIndex Stations(IEnumerable<double> stations) => new(stations);

  /// <summary>Map a numeric station value to all possible raw stations.</summary>
  public AlignmentStationing Stationing(double start, double end, double endWithEquations,
    IEnumerable<(double raw, double before, double after, bool increasing)> equations) =>
    new(start, end, endWithEquations, equations);

  /// <summary>Closed range with an exact final control and no accumulated step drift.</summary>
  public double[] StationRange(double start, double end, double step, int maxCount) =>
    AlignmentStationing.Grid(start, end, step, maxCount);

  /// <summary>
  /// Deterministic comparison key for a caller-defined sequence of model fields.
  /// Null, empty strings, embedded separators and field order are all significant.
  /// This is a digest of those fields only. It confers no drawing or write authority.
  /// </summary>
  public string ComparisonKey(IEnumerable<string?> fields)
  {
    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    Span<byte> length = stackalloc byte[4];
    foreach (var field in fields)
    {
      var bytes = field == null ? null : Encoding.UTF8.GetBytes(field);
      System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(length, bytes?.Length ?? -1);
      hash.AppendData(length);
      if (bytes != null) hash.AppendData(bytes);
    }
    return Convert.ToHexString(hash.GetHashAndReset());
  }
}

public readonly record struct StationMatch(
  string Status, double Requested, double? Built, double? Before, double? After);

/// <summary>Exact raw station values, including shared region endpoints only once.</summary>
public sealed class BuiltStationIndex
{
  private readonly double[] _stations;
  public IReadOnlyList<double> Values { get; }
  public int Count => _stations.Length;
  public int IndexOf(double station)
  {
    var index = Array.BinarySearch(_stations, station);
    return index < 0 ? -1 : index;
  }

  internal BuiltStationIndex(IEnumerable<double> values)
  {
    ArgumentNullException.ThrowIfNull(values);
    _stations = values.Distinct().ToArray();
    if (_stations.Any(s => !double.IsFinite(s)))
      throw new ArgumentException("A built station is not finite.", nameof(values));
    Array.Sort(_stations);
    Values = Array.AsReadOnly(_stations);
  }

  /// <summary>Closed interval. A snap tolerance for a point never widens a range.</summary>
  public IEnumerable<double> Between(double from, double to)
  {
    var (first, end) = Bounds(from, to);
    for (var i = first; i < end; i++) yield return _stations[i];
  }

  /// <summary>Count a closed interval with two binary searches.</summary>
  public int CountBetween(double from, double to)
  {
    var (first, end) = Bounds(from, to);
    return end - first;
  }

  private (int First, int End) Bounds(double from, double to)
  {
    if (double.IsNaN(from) || double.IsNaN(to) || to < from)
      throw new ArgumentException("Expected an ordered station interval.");
    var first = Array.BinarySearch(_stations, from);
    var last = Array.BinarySearch(_stations, to);
    return (first < 0 ? ~first : first, last < 0 ? ~last : last + 1);
  }

  /// <summary>Find a unique nearest built station within tolerance, with strict neighbours.</summary>
  public StationMatch Locate(double requested, double tolerance = 0)
  {
    if (!double.IsFinite(requested)) throw new ArgumentOutOfRangeException(nameof(requested));
    if (!double.IsFinite(tolerance) || tolerance < 0) throw new ArgumentOutOfRangeException(nameof(tolerance));
    var index = Array.BinarySearch(_stations, requested);
    var exact = index >= 0;
    var left = (exact ? index : ~index) - 1;
    var right = exact ? index + 1 : ~index;
    double? before = left >= 0 ? _stations[left] : null;
    double? after = right < Count ? _stations[right] : null;
    if (exact) return new("exact", requested, _stations[index], before, after);

    var lower = before.HasValue ? requested - before.Value : double.PositiveInfinity;
    var upper = after.HasValue ? after.Value - requested : double.PositiveInfinity;
    if (Math.Min(lower, upper) > tolerance)
      return new("notBuilt", requested, null, before, after);
    if (Math.Max(lower, upper) <= tolerance)
    {
      // Decimal midpoints such as 0.2 between 0.1 and 0.3 need not be exact
      // in binary. Scale the tie test to the raw coordinates, never a drawing unit.
      var scale = Math.Max(Math.Abs(before!.Value), Math.Abs(after!.Value));
      var ulp = scale - Math.BitDecrement(scale);
      if (Math.Abs(lower - upper) <= ulp)
        return new("ambiguous", requested, null, before, after);
    }
    return new("snapped", requested, lower < upper ? before : after, before, after);
  }
}
