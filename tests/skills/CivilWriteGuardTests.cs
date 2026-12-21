using Civil3DMcpPlugin;
using Microsoft.CodeAnalysis;

/// <summary>
/// The write guard against the real Civil 3D 2025 metadata: which changes a
/// query, a preview and a write are refused, and which look alike and pass.
/// Compile only; what Civil 3D itself does is a live question.
/// </summary>
internal static class CivilWriteGuardTests
{
  private const string Pick = "var id = CivilDoc.GetAlignmentIds()[0];\n";

  // Expected result per kind of call: "" passes, "note" passes with a preview
  // note, anything else is the rule that refuses.
  private static readonly (string Name, string Code, string Query, string Preview, string Write)[] Cases =
  {
    ("grade point added through a read profile",
      "var p = (Profile)Transaction.GetObject(ObjectId.Null, OpenMode.ForRead);\np.PVIs.AddPVI(10, 100);\nreturn 1;",
      "QueryChange:2", "OpenedForRead:2", "OpenedForRead:2"),
    ("grade point added through a write profile",
      "var p = (Profile)Transaction.GetObject(ObjectId.Null, OpenMode.ForWrite);\np.PVIs.AddPVI(10, 100);\nreturn 1;",
      "QueryChange:2", "", ""),
    ("grade point height set in a loop over a read profile",
      "var p = Transaction.GetObject(ObjectId.Null, OpenMode.ForRead) as Profile;\nforeach (ProfilePVI pvi in p.PVIs) pvi.Elevation += 0.1;\nreturn 1;",
      "QueryChange:2", "OpenedForRead:2", "OpenedForRead:2"),
    ("description set on a read alignment",
      Pick + "if (Transaction.GetObject(id, OpenMode.ForRead) is Alignment a)\n  a.Description = \"x\";\nreturn 1;",
      "QueryChange:3", "OpenedForRead:3", "OpenedForRead:3"),
    ("negated pattern and conditional access",
      Pick + "if (id.GetObject(OpenMode.ForRead) is not Alignment a) return 0;\na?.Entities?.Clear();\nreturn 1;",
      "QueryChange:3", "OpenedForRead:3", "OpenedForRead:3"),
    ("upgraded before the change",
      Pick + "var a = (Alignment)Transaction.GetObject(id, OpenMode.ForRead);\na.UpgradeOpen();\na.Entities.Clear();\nreturn 1;",
      "QueryChange:4", "", ""),
    ("the same id opened for write elsewhere",
      Pick + "var a = (Alignment)Transaction.GetObject(id, OpenMode.ForRead);\nTransaction.GetObject(id, OpenMode.ForWrite);\na.Entities.Clear();\nreturn 1;",
      "QueryChange:4", "", ""),
    ("an alias of it is upgraded",
      Pick + "var a = (Alignment)Transaction.GetObject(id, OpenMode.ForRead);\nvar b = a;\nb.UpgradeOpen();\na.Description = \"x\";\nreturn 1;",
      "QueryChange:5", "", ""),
    ("found with LINQ among read objects",
      "var a = CivilDoc.GetAlignmentIds().Cast<ObjectId>()\n  .Select(i => Transaction.GetObject(i, OpenMode.ForRead) as Alignment)\n  .Where(x => x != null).First(x => x.Name == \"A\");\na.Entities.Clear();\nreturn 1;",
      "QueryChange:4", "OpenedForRead:4", "OpenedForRead:4"),
    ("kept in a list",
      "var all = new List<Alignment>();\nforeach (ObjectId i in CivilDoc.GetAlignmentIds()) all.Add((Alignment)Transaction.GetObject(i, OpenMode.ForRead));\nall[0].Description = \"x\";\nreturn 1;",
      "QueryChange:3", "OpenedForRead:3", "OpenedForRead:3"),
    ("kept in a list of tuples",
      "var all = new List<(string name, Alignment axis)>();\nforeach (ObjectId i in CivilDoc.GetAlignmentIds()) { var x = (Alignment)Transaction.GetObject(i, OpenMode.ForRead); all.Add((x.Name, x)); }\nforeach (var (name, axis) in all) axis.Entities.Clear();\nreturn 1;",
      "QueryChange:3", "OpenedForRead:3", "OpenedForRead:3"),
    ("kept in anonymous objects",
      "var all = CivilDoc.GetAlignmentIds().Cast<ObjectId>().Select(i => new { axis = (Alignment)Transaction.GetObject(i, OpenMode.ForRead) }).ToList();\nforeach (var row in all) row.axis.Entities.Clear();\nreturn 1;",
      "QueryChange:2", "OpenedForRead:2", "OpenedForRead:2"),
    ("opened by the script's own function",
      Pick + "T Read<T>(ObjectId i) where T : Autodesk.AutoCAD.DatabaseServices.DBObject => (T)Transaction.GetObject(i, OpenMode.ForRead);\nvar a = Read<Alignment>(id);\na.Entities.Clear();\nreturn 1;",
      "QueryChange:4", "OpenedForRead:4", "OpenedForRead:4"),
    ("changed by the script's own function",
      Pick + "void Clear(Alignment x) { x.Entities.Clear(); }\nvar a = (Alignment)Transaction.GetObject(id, OpenMode.ForRead);\nClear(a);\nreturn 1;",
      "QueryChange:2", "OpenedForRead:2", "OpenedForRead:2"),
    ("opened with a computed mode",
      "var write = true;\nvar p = (Profile)Transaction.GetObject(ObjectId.Null, write ? OpenMode.ForWrite : OpenMode.ForRead);\np.PVIs.AddPVI(10, 100);\nreturn 1;",
      "QueryChange:3", "note", ""),
    ("read in one branch, written in the other",
      Pick + "Alignment a = null;\nif (id.IsNull) a = (Alignment)Transaction.GetObject(id, OpenMode.ForRead); else a = (Alignment)Transaction.GetObject(CivilDoc.GetAlignmentIds()[1], OpenMode.ForWrite);\na.Entities.Clear();\nreturn 1;",
      "QueryChange:4", "", ""),
    ("point added to the document's collection",
      "CivilDoc.CogoPoints.Add(new Point3d(0, 0, 0), false);\nreturn 1;",
      "QueryChange:1", "", ""),
    ("drawing setting changed",
      "CivilDoc.Settings.DrawingSettings.UnitZoneSettings.DrawingScale = 500;\nreturn 1;",
      "QueryChange:1", "note", ""),
    ("change behind a delegate",
      "var p = (Profile)Transaction.GetObject(ObjectId.Null, OpenMode.ForRead);\nAction<int> cut = p.PVIs.RemoveAt;\nreturn 1;",
      "QueryChange:2", "OpenedForRead:2", "OpenedForRead:2"),
    ("creation",
      "var s = TinSurface.Create(Database, \"EG\");\nreturn 1;",
      "QueryChange:1", "", ""),
    ("reads, own Add and Set, options object",
      "var a = (Alignment)Transaction.GetObject(ObjectId.Null, OpenMode.ForRead);\nvar rows = new List<string>();\nrows.Add(a.Name);\nvoid AddRow(string t) => rows.Add(t);\nAddRow(\"x\");\nvar o = new SurfacePointOutputOptions { GridSpacingX = 1 };\no.GridSpacingY = 2;\nvar station = a.StartingStation;\nstation += 5;\nreturn rows;",
      "", "", ""),
    ("the word in a comment, a string and another type",
      "// p.PVIs.AddPVI(1, 2)\nvar t = \"alignment.Description = x\";\nvar d = new Dictionary<string, int> { [\"AddPVI\"] = 1 };\nd.Remove(\"AddPVI\");\nreturn t;",
      "", "", ""),
    ("AutoCAD entity opened for write",
      "var line = (Line)Transaction.GetObject(ObjectId.Null, OpenMode.ForWrite);\nline.Layer = \"0\";\nreturn 1;",
      "", "", ""),
    ("write in a transaction of its own",
      "using (var tr = Database.TransactionManager.StartOpenCloseTransaction())\n{\n  var a = (Alignment)tr.GetObject(ObjectId.Null, OpenMode.ForWrite);\n  tr.Commit();\n}\nreturn 1;",
      "OwnTransaction:3", "OwnTransaction:3", ""),
    ("the same with a hidden type",
      "using (Transaction tr = Database.TransactionManager.StartOpenCloseTransaction())\n{\n  tr.GetObject(ObjectId.Null, OpenMode.ForWrite);\n  tr.Commit();\n}\nreturn 1;",
      "OwnTransaction:3", "OwnTransaction:3", ""),
    ("an id opened for write by itself",
      "#pragma warning disable CS0618\nvar o = ObjectId.Null.Open(OpenMode.ForWrite);\nreturn 1;",
      "OwnTransaction:2", "OwnTransaction:2", ""),
    ("read in a transaction of its own",
      "using (var tr = Database.TransactionManager.StartOpenCloseTransaction())\n{\n  tr.GetObject(ObjectId.Null, OpenMode.ForRead);\n  tr.Commit();\n}\nreturn 1;",
      "", "", ""),
    ("a nested transaction committed",
      "using (var tr = Database.TransactionManager.StartTransaction())\n{\n  tr.GetObject(ObjectId.Null, OpenMode.ForWrite);\n  tr.Commit();\n}\nreturn 1;",
      "", "", ""),
    ("the call's transaction committed",
      "var tr = Transaction;\ntr.Commit();\nreturn 1;",
      "Commit:2", "Commit:2", "Commit:2"),
    ("the drawing saved from the script",
      "Database.SaveAs(Database.Filename, DwgVersion.Current);\nreturn 1;",
      "Save:1", "Save:1", ""),
    ("the top transaction committed",
      "Database.TransactionManager.TopTransaction.Commit();\nreturn 1;",
      "Commit:1", "Commit:1", "Commit:1"),
  };

  public static void Run(IReadOnlyList<MetadataReference> references)
  {
    var failures = new List<string>();
    foreach (var item in Cases)
    {
      var compilation = SingleCodeCheck.CompileBody(item.Code, $"guard-{item.Name}.cs", references);
      foreach (var (kind, expected) in new[]
      {
        (ScriptCallKind.Query, item.Query),
        (ScriptCallKind.Preview, item.Preview),
        (ScriptCallKind.Write, item.Write),
      })
      {
        var report = CivilWriteGuard.Inspect(compilation, kind);
        var actual = report.Refused is { } refused
          ? $"{refused.Rule}:{refused.Line}"
          : kind == ScriptCallKind.Preview && report.UnknownOwners.Count > 0 ? "note" : "";
        if (actual != expected) failures.Add($"{item.Name} as {kind}: expected '{expected}', got '{actual}'");
      }
    }
    if (failures.Count > 0)
      throw new InvalidOperationException("The write guard misjudged:" + Environment.NewLine + string.Join(Environment.NewLine, failures));
    Console.WriteLine($"PASS the write guard judges {Cases.Length} script shapes as query, preview and write against the Civil 3D 2025 metadata");
  }
}
