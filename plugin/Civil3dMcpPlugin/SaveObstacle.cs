using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.Civil.ApplicationServices;

namespace Civil3DMcpPlugin;

/// <summary>
/// Finds what would stop a save at an error window before the save is tried.
///
/// Seen live: a script created a corridor in a Civil 3D that had built none of
/// its subassemblies yet, and did not build it. After the commit nobody could
/// open that corridor any more (eAtMaxReaders), and every save of the drawing,
/// also by hand, stopped at "Error writing/closing file". Nothing but taking
/// the corridor out of the drawing helped.
/// </summary>
internal static class SaveObstacle
{
  private const string LockedForReading = "eAtMaxReaders";

  /// <summary>Main thread, for the active drawing. Null when nothing is known against the save; never throws.</summary>
  internal static string? Find(Database database)
  {
    try
    {
      if (CivilApplication.ActiveDocument is not { } civilDocument) return null;
      List<string>? locked = null;
      foreach (ObjectId id in civilDocument.CorridorCollection)
      {
        if (IsLocked(database, id)) (locked ??= new()).Add(id.Handle.ToString());
      }
      if (locked == null) return null;
      return $"Civil 3D lets nobody read corridor {string.Join(", ", locked)} (handle) any more ({LockedForReading}), and a save, " +
        "also by hand, would stop at an error window and leave the file as it was. This comes from creating a corridor " +
        "without building it. Take that write back with undoWriteId or erase the corridor, then create it again and call " +
        "its Rebuild() at the end of the same script.";
    }
    catch (System.Exception)
    {
      return null;
    }
  }

  private static bool IsLocked(Database database, ObjectId id)
  {
    try
    {
      using var reader = database.TransactionManager.StartTransaction();
      reader.GetObject(id, OpenMode.ForRead);
      reader.Commit();
      return false;
    }
    catch (System.Exception ex)
    {
      // Any other failure is no reason to refuse a save.
      return ex.Message.Contains(LockedForReading, StringComparison.Ordinal);
    }
  }
}
