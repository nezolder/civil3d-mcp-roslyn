using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.Civil.ApplicationServices;
using Autodesk.Civil.DatabaseServices;

namespace Civil3DMcpPlugin;

/// <summary>
/// Whether Civil 3D may build subassemblies of the open drawing by itself once
/// a script has ended: for a corridor that rebuilds automatically, and also in
/// a drawing without one, after a script had imported subassemblies and set
/// their parameters (reported). On its main thread.
/// </summary>
internal static class SubassemblyBuilds
{
  /// <summary>Never throws: what cannot be read counts as something that is built.</summary>
  internal static bool CanFollow(CivilDocument civilDocument, Transaction transaction)
  {
    try
    {
      if (civilDocument.SubassemblyCollection.Count > 0) return true;
      foreach (ObjectId id in civilDocument.CorridorCollection)
      {
        if (transaction.GetObject(id, OpenMode.ForRead) is Corridor { IsReferenceObject: false, RebuildAutomatic: true }) return true;
      }
      return false;
    }
    catch (System.Exception)
    {
      return true;
    }
  }
}
