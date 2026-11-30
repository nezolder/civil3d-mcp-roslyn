using System.Diagnostics;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.Civil.ApplicationServices;

namespace Civil3DMcpPlugin;

/// <summary>
/// A saved drawing file read into a database of its own, without opening it
/// in the editor: the target of a read call with drawingFile. The file is read
/// completely and closed again at once, so it is not locked while the script
/// runs, and nothing is ever written back. Main thread only.
///
/// Seen live in Civil 3D 2025 (generated test drawing): such a database gives
/// the same alignments, profiles, sample lines, sections, TIN surface and
/// corridor sections as the open drawing, and catalog read recipes return the
/// same results on it.
/// </summary>
internal sealed class SideDrawing : IDisposable
{
  internal Database Database { get; }
  internal Transaction Transaction { get; }
  internal CivilDocument CivilDocument { get; }
  internal DrawingFileInfo Info { get; }

  private SideDrawing(Database database, Transaction transaction, CivilDocument civilDocument, DrawingFileInfo info)
  {
    Database = database;
    Transaction = transaction;
    CivilDocument = civilDocument;
    Info = info;
  }

  internal static SideDrawing Open(string path)
  {
    var watch = Stopwatch.StartNew();
    DateTimeOffset? lastWrite = null;
    long? bytes = null;
    try
    {
      var file = new FileInfo(path);
      lastWrite = new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero);
      bytes = file.Length;
    }
    catch (Exception)
    {
      // Facts for the reply only; the read below says whether the file is usable.
    }

    var database = new Database(false, true);
    try
    {
      database.ReadDwgFile(path, FileOpenMode.OpenForReadAndAllShare, true, null);
      database.CloseInput(true);
      var civilDocument = CivilDocument.GetCivilDocument(database);
      var transaction = database.TransactionManager.StartTransaction();
      var info = new DrawingFileInfo(path, database.FingerprintGuid, lastWrite, bytes, watch.ElapsedMilliseconds);
      return new SideDrawing(database, transaction, civilDocument, info);
    }
    catch (Exception ex)
    {
      database.Dispose();
      throw new JsonRpcDispatchException(
        "CIVIL3D.DRAWING_FILE_UNREADABLE",
        $"The drawing file could not be read, so the script did not run: {ex.Message} ({path})"
      );
    }
  }

  public void Dispose()
  {
    // The transaction is never committed: a read keeps nothing.
    Transaction.Dispose();
    Database.Dispose();
  }
}
