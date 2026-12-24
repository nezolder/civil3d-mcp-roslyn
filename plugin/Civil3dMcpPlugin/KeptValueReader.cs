using System.Diagnostics;
using System.Globalization;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.Civil.ApplicationServices;
using Autodesk.Civil.DatabaseServices;

namespace Civil3DMcpPlugin;

/// <summary>Reads <see cref="KeptValues"/> from the open drawing, on Civil 3D's main thread.</summary>
internal static class KeptValueReader
{
  /// <summary>A write must not wait long for what only its Undo would need.</summary>
  private static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);

  /// <summary>Never throws: what cannot be read makes the result incomplete.</summary>
  internal static KeptValues Read(Database database, CivilDocument civilDocument, KeptKinds kinds)
  {
    var reading = new Reading();
    try
    {
      using var transaction = database.TransactionManager.StartTransaction();
      if (kinds.HasFlag(KeptKinds.CorridorRegions))
      {
        foreach (ObjectId id in civilDocument.CorridorCollection) reading.Try(() => ReadCorridor((Corridor)transaction.GetObject(id, OpenMode.ForRead), reading));
      }
      if ((kinds & (KeptKinds.SampleLines | KeptKinds.AlignmentEntities)) != 0)
      {
        foreach (ObjectId id in civilDocument.GetAlignmentIds())
        {
          reading.Try(() =>
          {
            var alignment = (Alignment)transaction.GetObject(id, OpenMode.ForRead);
            if (kinds.HasFlag(KeptKinds.AlignmentEntities)) ReadEntities(alignment, reading);
            if (kinds.HasFlag(KeptKinds.SampleLines)) ReadSampleLines(alignment, transaction, reading);
          });
        }
      }
      // Nothing was changed; ending a reading this way is quicker than taking it back.
      transaction.Commit();
    }
    catch (Exception)
    {
      reading.Complete = false;
    }
    return new KeptValues(kinds, reading.Items, reading.Complete);
  }

  private static void ReadCorridor(Corridor corridor, Reading reading)
  {
    var handle = corridor.Handle.ToString();
    var baselineNumber = 0;
    foreach (Baseline baseline in corridor.Baselines)
    {
      baselineNumber++;
      var regionNumber = 0;
      foreach (BaselineRegion region in baseline.BaselineRegions)
      {
        regionNumber++;
        reading.Try(() =>
        {
          var place = string.Create(CultureInfo.InvariantCulture, $"baseline {baselineNumber}, region {regionNumber} ({region.Name})");
          void Add(string? part, string setting, IReadOnlyList<string> value, bool list = false)
            => reading.Items.Add(new KeptValue(handle, corridor.Name, part == null ? place : $"{place}, {part}", setting, value, list));
          var spacing = region.AppliedAssemblySetting;
          Add(null, "MODAlongCurves", One(spacing.MODAlongCurves));
          Add(null, "MODAlongTargetCurves", One(spacing.MODAlongTargetCurves));
          // The option has not been seen to stay by itself: it follows the distance.
          Add(null, "CorridorAlongCurvesOption", One(spacing.CorridorAlongCurvesOption));
          var slotNumber = 0;
          foreach (SubassemblyTargetInfo slot in region.GetTargets())
          {
            slotNumber++;
            var part = string.Create(CultureInfo.InvariantCulture, $"slot {slotNumber} ({slot.SubassemblyName}, {slot.TargetType})");
            var ids = slot.TargetIds.Cast<ObjectId>().ToList();
            Add(part, "targets", ids.Select(id => id.Handle.ToString()).ToList(), list: true);
            // Which of several targets counts; Civil 3D has the choice only then.
            if (ids.Count > 1) Add(part, "targetToOption", One(slot.TargetToOption));
          }
        });
      }
    }
  }

  private static void ReadEntities(Alignment alignment, Reading reading)
  {
    var handle = alignment.Handle.ToString();
    foreach (AlignmentEntity entity in alignment.Entities)
    {
      reading.Try(() =>
      {
        for (var index = 0; index < entity.SubEntityCount; index++)
        {
          var part = entity[index];
          var place = string.Create(CultureInfo.InvariantCulture, $"entity {entity.EntityId}, part {index + 1}");
          reading.Items.Add(new KeptValue(handle, alignment.Name, place, "CurveGroupIndex", One(part.CurveGroupIndex)));
          reading.Items.Add(new KeptValue(handle, alignment.Name, place, "CurveGroupSubEntityIndex", One(part.CurveGroupSubEntityIndex)));
        }
      });
    }
  }

  private static void ReadSampleLines(Alignment alignment, Transaction transaction, Reading reading)
  {
    foreach (ObjectId groupId in alignment.GetSampleLineGroupIds())
    {
      var group = (SampleLineGroup)transaction.GetObject(groupId, OpenMode.ForRead);
      foreach (ObjectId id in group.GetSampleLineIds())
      {
        reading.Try(() =>
        {
          var line = (SampleLine)transaction.GetObject(id, OpenMode.ForRead);
          reading.Items.Add(new KeptValue(line.Handle.ToString(), line.Name, null, "LockToStation", One(line.LockToStation)));
        });
      }
    }
  }

  private static string[] One(object? value) => new[] { Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty };

  private sealed class Reading
  {
    private readonly long _start = Stopwatch.GetTimestamp();

    internal List<KeptValue> Items { get; } = new();
    internal bool Complete { get; set; } = true;

    /// <summary>One part; a part that fails, or comes too late, is left out.</summary>
    internal void Try(Action read)
    {
      if (Stopwatch.GetElapsedTime(_start) > Limit)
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
  }
}
