using System.Diagnostics;
using System.Globalization;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.Civil.ApplicationServices;
using Autodesk.Civil.DatabaseServices;

namespace Civil3DMcpPlugin;

/// <summary>Reads and sets back <see cref="KeptValues"/> in the open drawing, on Civil 3D's main thread.</summary>
internal static class KeptValueReader
{
  /// <summary>A write must not wait long for what only its taking back would need.</summary>
  private static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);

  /// <summary>Never throws: what cannot be read makes the result incomplete.</summary>
  internal static KeptValues Read(Database database, CivilDocument civilDocument, KeptKinds kinds)
  {
    var reading = new Reading();
    try
    {
      using var transaction = database.TransactionManager.StartTransaction();
      Visit(civilDocument, transaction, kinds, reading, only: null);
      // Nothing was changed; ending a reading this way is quicker than taking it back.
      transaction.Commit();
    }
    catch (Exception)
    {
      reading.Complete = false;
    }
    return new KeptValues(kinds, reading.Items, reading.Complete);
  }

  /// <summary>
  /// Sets the values that differ from an earlier reading back, and says what
  /// is left. The transaction is abandoned on purpose: these values stay all
  /// the same, and everything else that setting them touches (the corridor's
  /// out-of-date mark, the Undo list) is as before. Never throws.
  /// </summary>
  internal static KeptOutcome SetBack(Database database, CivilDocument civilDocument, KeptValues before)
  {
    var found = Read(database, civilDocument, before.Kinds);
    var now = found;
    // Which of several targets counts can only be set once there are several again.
    for (var round = 0; round < 2; round++)
    {
      var wanted = KeptValues.Differences(before, now).ToDictionary(item => item.Before.Key, item => item.Before);
      if (wanted.Count == 0) break;
      try
      {
        using var transaction = database.TransactionManager.StartTransaction();
        Visit(civilDocument, transaction, before.Kinds, new Reading { Wanted = wanted, Database = database },
          only: wanted.Keys.Select(key => key.Handle).ToHashSet(StringComparer.Ordinal));
      }
      catch (Exception)
      {
        // The reading below tells what was not set back.
      }
      now = Read(database, civilDocument, before.Kinds);
    }
    return KeptValues.Outcome(before, found, now);
  }

  /// <param name="only">The objects to open for write; null reads all of them.</param>
  private static void Visit(
    CivilDocument civilDocument, Transaction transaction, KeptKinds kinds, Reading reading, IReadOnlySet<string>? only)
  {
    T? Open<T>(ObjectId id) where T : Autodesk.AutoCAD.DatabaseServices.DBObject
      => only == null ? (T)transaction.GetObject(id, OpenMode.ForRead)
        : only.Contains(id.Handle.ToString()) ? (T)transaction.GetObject(id, OpenMode.ForWrite) : null;

    if (kinds.HasFlag(KeptKinds.CorridorRegions))
    {
      foreach (ObjectId id in civilDocument.CorridorCollection)
      {
        reading.Try(() => { if (Open<Corridor>(id) is { } corridor) VisitCorridor(corridor, reading); });
      }
    }
    if ((kinds & (KeptKinds.SampleLines | KeptKinds.AlignmentEntities)) == 0) return;
    foreach (ObjectId id in civilDocument.GetAlignmentIds())
    {
      if (kinds.HasFlag(KeptKinds.AlignmentEntities))
      {
        reading.Try(() => { if (Open<Alignment>(id) is { } alignment) VisitEntities(alignment, reading); });
      }
      if (!kinds.HasFlag(KeptKinds.SampleLines)) continue;
      reading.Try(() =>
      {
        var alignment = (Alignment)transaction.GetObject(id, OpenMode.ForRead);
        foreach (ObjectId groupId in alignment.GetSampleLineGroupIds())
        {
          var group = (SampleLineGroup)transaction.GetObject(groupId, OpenMode.ForRead);
          foreach (ObjectId lineId in group.GetSampleLineIds())
          {
            reading.Try(() =>
            {
              if (Open<SampleLine>(lineId) is not { } line) return;
              reading.One(line, null, null, "LockToStation", line.LockToStation, value => line.LockToStation = value == bool.TrueString);
            });
          }
        }
      });
    }
  }

  private static void VisitCorridor(Corridor corridor, Reading reading)
  {
    var baselineNumber = 0;
    foreach (Baseline baseline in corridor.Baselines)
    {
      baselineNumber++;
      var regionNumber = 0;
      foreach (BaselineRegion region in baseline.BaselineRegions)
      {
        regionNumber++;
        reading.Try(() => VisitRegion(corridor, region,
          string.Create(CultureInfo.InvariantCulture, $"baseline {baselineNumber}, region {regionNumber} ({region.Name})"), reading));
      }
    }
  }

  private static void VisitRegion(Corridor corridor, BaselineRegion region, string place, Reading reading)
  {
    var guid = region.RegionGUID.ToString();
    // The targets and the distances apart: when one fails, the other is still set back.
    reading.Try(() => VisitTargets(corridor, region, guid, place, reading));
    reading.Try(() =>
    {
      var spacing = region.AppliedAssemblySetting;
      // The curve rule was seen to change only together with the distances, so it comes first.
      reading.One(corridor, guid, place, "CorridorAlongCurvesOption", spacing.CorridorAlongCurvesOption,
        value => spacing.CorridorAlongCurvesOption = Enum.Parse<Autodesk.Civil.CorridorAlongCurveOption>(value));
      reading.One(corridor, guid, place, "MODAlongCurves", spacing.MODAlongCurves, value => spacing.MODAlongCurves = Number(value));
      reading.One(corridor, guid, place, "MODAlongTargetCurves", spacing.MODAlongTargetCurves, value => spacing.MODAlongTargetCurves = Number(value));
    });
  }

  private static void VisitTargets(Corridor corridor, BaselineRegion region, string guid, string place, Reading reading)
  {
    var slots = region.GetTargets();
    var slotNumber = 0;
    var changed = false;
    foreach (SubassemblyTargetInfo slot in slots)
    {
      slotNumber++;
      var part = string.Create(CultureInfo.InvariantCulture, $"{guid}/{slotNumber}/{slot.SubassemblyName}/{slot.TargetType}");
      var where = string.Create(CultureInfo.InvariantCulture, $"{place}, slot {slotNumber} ({slot.SubassemblyName}, {slot.TargetType})");
      changed |= reading.Visit(corridor, part, where, "targets", slot.TargetIds.Cast<ObjectId>().Select(id => id.Handle.ToString()).ToList(),
        isList: true, handles => slot.TargetIds = reading.Objects(handles));
      // Which of several targets counts. With fewer than two the API throws, also when the list was cut just now.
      if (slot.TargetIds.Count < 2) continue;
      changed |= reading.One(corridor, part, where, "targetToOption", slot.TargetToOption,
        value => slot.TargetToOption = Enum.Parse<SubassemblyTargetToOption>(value));
      if (slot.TargetType != SubassemblyLogicalNameType.Offset) continue;
      changed |= reading.One(corridor, part, where, "useSameSideTarget", slot.UseSameSideTarget,
        value => slot.UseSameSideTarget = value == bool.TrueString);
    }
    if (changed) region.SetTargets(slots);
  }

  private static void VisitEntities(Alignment alignment, Reading reading)
  {
    foreach (AlignmentEntity entity in alignment.Entities)
    {
      reading.Try(() =>
      {
        // Only these three kinds have the two names, and give them for the whole entity.
        switch (entity)
        {
          case AlignmentLine line:
            Names(() => line.CurveGroupIndex, value => line.CurveGroupIndex = value,
              () => line.CurveGroupSubEntityIndex, value => line.CurveGroupSubEntityIndex = value);
            break;
          case AlignmentArc arc:
            Names(() => arc.CurveGroupIndex, value => arc.CurveGroupIndex = value,
              () => arc.CurveGroupSubEntityIndex, value => arc.CurveGroupSubEntityIndex = value);
            break;
          case AlignmentSpiral spiral:
            Names(() => spiral.CurveGroupIndex, value => spiral.CurveGroupIndex = value,
              () => spiral.CurveGroupSubEntityIndex, value => spiral.CurveGroupSubEntityIndex = value);
            break;
        }
      });

      void Names(Func<string> group, Action<string> setGroup, Func<string> part, Action<string> setPart)
      {
        var number = entity.EntityId.ToString(CultureInfo.InvariantCulture);
        reading.One(alignment, number, $"entity {number}", "CurveGroupIndex", group(), setGroup);
        reading.One(alignment, number, $"entity {number}", "CurveGroupSubEntityIndex", part(), setPart);
      }
    }
  }

  private static double Number(string text) => double.Parse(text, CultureInfo.InvariantCulture);

  /// <summary>One pass over the values: it lists them, or sets the wanted ones.</summary>
  private sealed class Reading
  {
    private readonly long _start = Stopwatch.GetTimestamp();

    internal List<KeptValue> Items { get; } = new();
    internal bool Complete { get; set; } = true;
    internal IReadOnlyDictionary<(string, string?, string), KeptValue>? Wanted { get; init; }
    internal Database? Database { get; init; }

    /// <summary>One part; a part that fails, or comes too late, is left out.</summary>
    internal void Try(Action read)
    {
      if (Wanted == null && Stopwatch.GetElapsedTime(_start) > Limit)
      {
        Complete = false;
        return;
      }
      try
      {
        read();
      }
      catch (Exception)
      {
        Complete = false;
      }
    }

    internal bool One(Autodesk.AutoCAD.DatabaseServices.Entity owner, string? part, string? place, string setting, object? value, Action<string> set)
      => Visit(owner, part, place, setting, new[] { Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty },
        isList: false, values => set(values[0]));

    /// <summary>True when the value was set.</summary>
    internal bool Visit(
      Autodesk.AutoCAD.DatabaseServices.Entity owner, string? part, string? place, string setting,
      IReadOnlyList<string> value, bool isList, Action<IReadOnlyList<string>> set)
    {
      var item = new KeptValue(owner.Handle.ToString(), NameOf(owner), part, place, setting, value, isList);
      if (Wanted == null)
      {
        Items.Add(item);
        return false;
      }
      if (!Wanted.TryGetValue(item.Key, out var wanted)) return false;
      set(wanted.Value);
      return true;
    }

    /// <summary>The objects of a list of targets; one that is gone for good cannot be a target again.</summary>
    internal ObjectIdCollection Objects(IReadOnlyList<string> handles)
    {
      var ids = new ObjectIdCollection();
      foreach (var handle in handles)
      {
        if (Database!.TryGetObjectId(new Handle(Convert.ToInt64(handle, 16)), out var id) && !id.IsErased) ids.Add(id);
      }
      return ids;
    }

    private static string? NameOf(Autodesk.AutoCAD.DatabaseServices.Entity owner) => (owner as Autodesk.Civil.DatabaseServices.Entity)?.Name;
  }
}
