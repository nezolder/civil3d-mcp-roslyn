using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

/// <summary>
/// Checks one code body the way the plugin compiles it (RoslynExecutor): as a
/// script with the same imports and default type aliases, so a body may start
/// with its own using lines and declare classes. Then the plugin's await rule
/// and script guard. Nothing is run. Returns the process exit code.
/// </summary>
internal static class SingleCodeCheck
{
  // Same list as RoslynExecutor.BuildOptions.
  private static readonly string[] Imports =
  {
    "System",
    "System.Linq",
    "System.Collections.Generic",
    "System.Text",
    "Autodesk.AutoCAD.ApplicationServices",
    "Autodesk.AutoCAD.DatabaseServices",
    "Autodesk.AutoCAD.EditorInput",
    "Autodesk.AutoCAD.Geometry",
    "Autodesk.AutoCAD.Runtime",
    "Autodesk.Civil",
    "Autodesk.Civil.ApplicationServices",
    "Autodesk.Civil.DatabaseServices",
    "Autodesk.Civil.Settings",
  };

  // Same list as RoslynExecutor.DefaultTypeAliases.
  private static readonly (string Name, string Target)[] DefaultTypeAliases =
  {
    ("DBObject", "Autodesk.AutoCAD.DatabaseServices.DBObject"),
    ("Entity", "Autodesk.AutoCAD.DatabaseServices.Entity"),
    ("ErrorStatus", "Autodesk.AutoCAD.Runtime.ErrorStatus"),
    ("Exception", "System.Exception"),
    ("Section", "Autodesk.Civil.DatabaseServices.Section"),
    ("Surface", "Autodesk.Civil.DatabaseServices.Surface"),
  };

  // Stand-ins for the plugin's script globals (ScriptContext). A later script
  // submission sees them like the globals the plugin passes.
  private const string GlobalsPrelude = """
    Document Document = null;
    CivilDocument CivilDoc = null;
    Database Database = null;
    Transaction Transaction = null;
    Editor Editor = null;
    Civil3DMcpPlugin.RoadMath Road = new();
    object ImageFile(string path) => path;
    object RejectWrite(string reason, object details = null) => new { success = false, error = reason, details };
    string NewImagePath(string extension = "png") => extension;
    bool ResultFilesEnabled = true;
    T QueryInput<T>(int index) => default;
    System.Collections.Generic.Dictionary<string, object> SaveTable(string name, System.Collections.IEnumerable rows, bool compact = false) => null;
    string DrawingFile = null;
    string ActivateDrawingAfterCall(string path, bool openReadOnly = true) => path;
    """;

  private static readonly CSharpParseOptions ScriptParse =
    new(LanguageVersion.Latest, kind: SourceCodeKind.Script);

  public static int Run(
    string code,
    string path,
    IReadOnlyList<MetadataReference> references,
    Civil3DMcpPlugin.ScriptCallKind? kind = null)
  {
    var exitCode = Check(code, path, references, out var message, kind);
    if (exitCode == 0) Console.WriteLine(message);
    else Console.Error.WriteLine(message);
    return exitCode;
  }

  /// <summary>
  /// Cases the check must keep telling apart; run with the catalog checks, so
  /// that a change of the stand-in is noticed without Civil 3D.
  /// </summary>
  public static void SelfTest(IReadOnlyList<MetadataReference> references)
  {
    var cases = new (string Name, string Code, int Expected, string Expect)[]
    {
      ("plain body", "return Database.Filename;", 0, "passed"),
      ("road stations", "return Road.StationKey(Road.Stations(new[] { 10.1 }).Locate(10.1).Built.Value);", 0, "passed"),
      ("own using line and record",
        "using Autodesk.Civil.DatabaseServices.Styles;\nrecord Row(string Name);\nSurfaceStyle style = null;\nreturn new Row(\"a\");",
        0, "passed"),
      ("default names", "Surface s = null; Section x = null; Entity e = null; Exception ex = null;\nreturn s == null;", 0, "passed"),
      ("picture helpers", "return ImageFile(NewImagePath());", 0, "passed"),
      ("table helper", "var t = SaveTable(\"rows\", new[] { new { a = 1 } });\nreturn new { rows = t[\"rows\"] };", 0, "passed"),
      ("top-level using var", "using var tr = Database.TransactionManager.StartTransaction();\nreturn 1;", 1, "error"),
      ("await", "await System.Threading.Tasks.Task.Delay(1);\nreturn 1;", 1, "MCP0001"),
      ("script guard", "System.IO.File.Delete(\"x\");\nreturn 1;", 1, "script guard"),
      ("no enumerator", "var s = (Surface)null;\nforeach (var op in s.Operations) { }\nreturn 1;", 1, "CS1579"),
    };
    foreach (var c in cases)
    {
      var exitCode = Check(c.Code, $"selftest-{c.Name}.cs", references, out var message);
      if (exitCode != c.Expected || !message.Contains(c.Expect, StringComparison.Ordinal))
        throw new InvalidOperationException(
          $"Single code-body check, case '{c.Name}': expected exit {c.Expected} with '{c.Expect}', got {exitCode}: {message}");
    }
    Console.WriteLine($"Single code-body check passed {cases.Length} host-free cases (compile only).");
  }

  /// <summary>
  /// Checks the C# bodies the live smoke test sends (scripts/live-smoke/csharp)
  /// like any other script body, so they are known to compile before a run.
  /// </summary>
  public static void CheckLiveSmokeScripts(string repositoryRoot, IReadOnlyList<MetadataReference> references)
  {
    var directory = Path.Combine(repositoryRoot, "scripts", "live-smoke", "csharp");
    var paths = Directory.EnumerateFiles(directory, "*.cs")
      .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
      .ToArray();
    if (paths.Length == 0)
      throw new InvalidOperationException($"No live smoke test scripts were found in {directory}.");
    foreach (var path in paths)
    {
      if (Check(File.ReadAllText(path), path, references, out var message) != 0)
        throw new InvalidOperationException("A live smoke test script does not pass the check: " + message);
    }
    Console.WriteLine($"The {paths.Length} live smoke test scripts pass the single code check.");
  }

  /// <summary>
  /// Checks the C# bodies of the live checks that can write them out: each is
  /// refused by the write guard, or passes without a note, as its file name
  /// says. So a rule that a live run would find broken fails here first.
  /// </summary>
  public static void CheckLiveScripts(string repositoryRoot, IReadOnlyList<MetadataReference> references)
  {
    foreach (var script in new[]
    {
      "write-guard-and-plot.mjs",
      "blocking-window-and-undo.mjs",
      "profile-and-region-edits.mjs",
      "file-read-leftovers.mjs",
      "preview-survivors.mjs",
      "undo-leftovers.mjs",
      "surface-undo.mjs",
      "empty-surface-reads.mjs",
      "design-checks.mjs",
      "corridor-target-kinds.mjs",
      "large-design-checks.mjs",
      "real-model-checks.mjs",
      "missing-subassembly-files.mjs",
      "style-components.mjs",
      "automatic-corridors.mjs",
      "field-log-gaps.mjs",
      "create-corridor.mjs",
      "view-only-changes.mjs",
    })
    {
      CheckBodiesOf(script, repositoryRoot, references);
    }
  }

  private static void CheckBodiesOf(string script, string repositoryRoot, IReadOnlyList<MetadataReference> references)
  {
    var directory = Directory.CreateTempSubdirectory("c3dmcp-guard-bodies-");
    try
    {
      var start = new System.Diagnostics.ProcessStartInfo("node") { UseShellExecute = false, RedirectStandardOutput = true };
      start.ArgumentList.Add(Path.Combine(repositoryRoot, "scripts", "live-checks", script));
      start.ArgumentList.Add("--bodies");
      start.ArgumentList.Add(directory.FullName);
      using (var node = System.Diagnostics.Process.Start(start)!)
      {
        node.StandardOutput.ReadToEnd();
        node.WaitForExit();
        if (node.ExitCode != 0) throw new InvalidOperationException($"The live check {script} could not write its scripts.");
      }
      var files = directory.GetFiles("*.cs").OrderBy(file => file.Name, StringComparer.Ordinal).ToArray();
      if (files.Length == 0) throw new InvalidOperationException($"The live check {script} wrote no scripts.");
      foreach (var file in files)
      {
        var parts = file.Name.Split('.');
        // The script guard may refuse one as well; only a body that does not compile is an error here.
        Check(File.ReadAllText(file.FullName), file.Name, references, out var message, out var compilation, null);
        if (compilation is null) throw new InvalidOperationException(message);
        var sentAs = Enum.Parse<Civil3DMcpPlugin.ScriptCallKind>(parts[0], ignoreCase: true);
        var violation = Civil3DMcpPlugin.ScriptSandbox.FindViolation(compilation)
          ?? (sentAs == Civil3DMcpPlugin.ScriptCallKind.Query ? Civil3DMcpPlugin.ScriptSandbox.FindQueryViolation(compilation) : null);
        var report = Civil3DMcpPlugin.CivilWriteGuard.Inspect(compilation, sentAs);
        var verdict = report.Failure ?? (violation is not null || report.Refused is not null ? "refused" : report.Unsure.Count > 0 ? "note" : "passes");
        if (verdict != parts[2]) throw new InvalidOperationException($"The write guard misjudged a script of {script}, {file.Name}: {verdict}");
      }
      Console.WriteLine($"The {files.Length} scripts of {script} are judged as the live check expects.");
    }
    finally
    {
      directory.Delete(recursive: true);
    }
  }

  /// <summary>The compiled body, for checks that look at what it resolved to; throws when it does not compile.</summary>
  internal static Compilation CompileBody(string code, string path, IReadOnlyList<MetadataReference> references)
    => Check(code, path, references, out var message, out var compilation, null) == 0
      ? compilation!
      : throw new InvalidOperationException(message);

  /// <param name="kind">How the body will be sent; null checks only what every call refuses.</param>
  internal static int Check(
    string code,
    string path,
    IReadOnlyList<MetadataReference> references,
    out string message,
    Civil3DMcpPlugin.ScriptCallKind? kind = null)
    => Check(code, path, references, out message, out _, kind);

  private static int Check(
    string code,
    string path,
    IReadOnlyList<MetadataReference> references,
    out string message,
    out Compilation? compiled,
    Civil3DMcpPlugin.ScriptCallKind? kind)
  {
    compiled = null;
    if (string.IsNullOrWhiteSpace(code))
    {
      message = $"C# code file is empty: {path}";
      return 1;
    }

    if (Civil3DMcpPlugin.ScriptInstrumentation.FindAwait(code) is { } awaitPosition)
    {
      message =
        $"{path}({awaitPosition.Line},{awaitPosition.Column}): error MCP0001: 'await' is not supported; " +
        "scripts run synchronously on the Civil 3D main thread.";
      return 1;
    }

    var options = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
      .WithUsings(Imports)
      .WithNullableContextOptions(NullableContextOptions.Disable);

    // Like the plugin: with the default aliases first, and without them when
    // an error involves an aliased name.
    Compilation? reported = null;
    foreach (var withAliases in new[] { true, false })
    {
      var prelude = (withAliases
          ? string.Join("\n", DefaultTypeAliases.Select(a => $"using {a.Name} = global::{a.Target};")) + "\n"
          : "") + GlobalsPrelude;
      var preludeCompilation = CSharpCompilation.CreateScriptCompilation(
        "Civil3dSingleCodePrelude",
        CSharpSyntaxTree.ParseText(prelude, ScriptParse),
        references,
        options);
      if (HasErrors(preludeCompilation.GetDiagnostics()))
      {
        message = "The script stand-in did not compile:" + Environment.NewLine +
          Format(preludeCompilation.GetDiagnostics());
        return 2;
      }

      var compilation = CSharpCompilation.CreateScriptCompilation(
        "Civil3dSingleCodeProbe",
        CSharpSyntaxTree.ParseText(code, ScriptParse, path),
        references,
        options,
        preludeCompilation,
        typeof(object));
      var diagnostics = compilation.GetDiagnostics();
      if (!HasErrors(diagnostics))
      {
        compiled = compilation;
        if (Civil3DMcpPlugin.ScriptSandbox.FindViolation(compilation) is { } violation)
        {
          message = $"{path}({violation.Line}): the script guard refuses '{violation.Name}': {violation.Reason}.";
          return 1;
        }
        if (kind == Civil3DMcpPlugin.ScriptCallKind.Query && Civil3DMcpPlugin.ScriptSandbox.FindQueryViolation(compilation) is { } inQuery)
        {
          message = $"{path}({inQuery.Line}): the script guard refuses '{inQuery.Name}' in a query: {inQuery.Reason}.";
          return 1;
        }
        if (kind is { } sentAs)
        {
          var report = Civil3DMcpPlugin.CivilWriteGuard.Inspect(compilation, sentAs);
          if (report.Refused is { } refused)
          {
            message = $"{path}({refused.Line}): {Civil3DMcpPlugin.CivilWriteGuard.Describe(refused, sentAs)}";
            return 1;
          }
          if (report.Failure is { } failure)
          {
            message = $"{path}: the write guard broke off: {failure}";
            return 1;
          }
          if (report.Unsure.Count > 0)
          {
            var first = report.Unsure[0];
            message = first.Rule == Civil3DMcpPlugin.CivilWriteGuard.Rule.KeptSetting
              ? $"{path}({first.Line}): Civil 3D may keep '{first.Name}' after a preview."
              : $"{path}({first.Line}): the write guard cannot tell how the owner of '{first.Name}' was opened.";
            return 1;
          }
        }
        message = $"Civil 3D single C# code-body compilation passed: {path}";
        return 0;
      }

      reported ??= compilation;
      if (!withAliases || !MentionsDefaultAlias(diagnostics)) break;
    }

    message = Format(reported!.GetDiagnostics());
    return 1;
  }

  private static bool HasErrors(IEnumerable<Diagnostic> diagnostics)
    => diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error);

  private static bool MentionsDefaultAlias(IEnumerable<Diagnostic> diagnostics)
    => diagnostics
      .Where(d => d.Severity == DiagnosticSeverity.Error)
      .Select(d => d.GetMessage())
      .Any(message => DefaultTypeAliases.Any(a => message.Contains($"'{a.Name}'", StringComparison.Ordinal)));

  private static string Format(IEnumerable<Diagnostic> diagnostics)
    => string.Join(Environment.NewLine, diagnostics
      .Where(d => d.Severity == DiagnosticSeverity.Error)
      .Select(d => d.ToString()));
}
