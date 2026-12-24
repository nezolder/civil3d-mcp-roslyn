using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.Civil.ApplicationServices;
using Autodesk.Civil.DatabaseServices;

namespace Civil3DMcpPlugin;

/// <summary>Whether Civil 3D may rebuild a corridor of the open drawing by itself. On its main thread.</summary>
internal static class AutomaticCorridors
{
  /// <summary>Never throws: a corridor that cannot be read counts as one that rebuilds.</summary>
  internal static bool Exist(CivilDocument civilDocument, Transaction transaction)
  {
    try
    {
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
