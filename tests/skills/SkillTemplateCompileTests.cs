using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

var repositoryRoot = FindRepositoryRoot(AppContext.BaseDirectory);
string? singleCodePath = null;
Civil3DMcpPlugin.ScriptCallKind? singleCodeKind = null;
if (args.Length > 0)
{
  var kindIsValid = args.Length == 2;
  if (args.Length == 4 && string.Equals(args[2], "--as", StringComparison.Ordinal)
      && args[3].All(char.IsAsciiLetter)
      && Enum.TryParse<Civil3DMcpPlugin.ScriptCallKind>(args[3], ignoreCase: true, out var kind))
  {
    singleCodeKind = kind;
    kindIsValid = true;
  }
  if (!kindIsValid || !string.Equals(args[0], "--code", StringComparison.Ordinal)
      || !Path.IsPathFullyQualified(args[1])
      || !string.Equals(Path.GetExtension(args[1]), ".cs", StringComparison.OrdinalIgnoreCase))
  {
    Console.Error.WriteLine("Usage: Civil3dMcp.SkillTests [--code <absolute .cs body file> [--as query|preview|write]]");
    Environment.ExitCode = 2;
    return;
  }

  singleCodePath = Path.GetFullPath(args[1]);
  if (!File.Exists(singleCodePath))
  {
    Console.Error.WriteLine($"C# code file was not found: {singleCodePath}");
    Environment.ExitCode = 2;
    return;
  }
}

var civilReferenceDirectory = Path.Combine(repositoryRoot, "C_References");
var civilReferencePaths = new[]
{
  "accoremgd.dll",
  "AcDbMgd.dll",
  "acmgd.dll",
  "AecBaseMgd.dll",
  "AeccDbMgd.dll",
  "AecPropDataMgd.dll",
}.Select(name => Path.Combine(civilReferenceDirectory, name)).ToArray();

var missingCivilReferences = civilReferencePaths.Where(path => !File.Exists(path)).ToArray();
if (missingCivilReferences.Length > 0)
{
  Console.Error.WriteLine(
    "Civil 3D metadata compilation cannot run because references are missing: " +
    string.Join(", ", missingCivilReferences.Select(Path.GetFileName))
  );
  Environment.ExitCode = 2;
  return;
}

var trustedPlatformAssemblies = ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES"))?
  .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
  ?? Array.Empty<string>();
var platform = trustedPlatformAssemblies
  // Keep the host-free test doubles out of real Autodesk API compilation.
  .Where(path => path != typeof(RecipeFixtures.Model).Assembly.Location)
  .Concat(civilReferencePaths)
  .Distinct(StringComparer.OrdinalIgnoreCase)
  .Select(path => MetadataReference.CreateFromFile(path))
  .ToArray();
// Expose the actual script helper without referencing the assembly containing Civil doubles.
var supportPath = Path.Combine(repositoryRoot, "tests", "skills", "obj", "Civil3dRecipeSupport.dll");
byte[] supportImage;
if (typeof(Compilation).Assembly.GetName().Version < new Version(4, 8))
{
  // The Roslyn of Civil 3D 2025 compiles scripts there, not the plugin, whose C# is newer than it can read.
  if (!File.Exists(supportPath)) throw new InvalidOperationException("Run the recipe tests with the default Roslyn first: they leave the script helpers in " + supportPath);
  supportImage = File.ReadAllBytes(supportPath);
}
else
{
  var helperTrees = new[] { "RoadMath.cs", "SectionGeometry.cs", "CorridorCodeIndex.cs", "SlopeSchedule.cs", "OffsetPath.cs", "DrawingDependencies.cs", "VerticalDesign.cs", "AlignmentStationing.cs" }
    .Select(name => Path.Combine(repositoryRoot, "plugin", "Civil3dMcpPlugin", name))
    .Select(path => CSharpSyntaxTree.ParseText(File.ReadAllText(path), path: path));
  var support = CSharpCompilation.Create("Civil3dRecipeSupport",
    helperTrees,
    platform, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
  using var image = new MemoryStream();
  var emitted = support.Emit(image);
  if (!emitted.Success) throw new InvalidOperationException(string.Join(Environment.NewLine, emitted.Diagnostics));
  supportImage = image.ToArray();
  File.WriteAllBytes(supportPath, supportImage);
}
var references = platform.Append(MetadataReference.CreateFromImage(supportImage)).ToArray();

if (singleCodePath is not null)
{
  Environment.ExitCode = SingleCodeCheck.Run(File.ReadAllText(singleCodePath), singleCodePath, references, singleCodeKind);
  return;
}

var codeBlockPattern = new Regex(
  "```csharp\\s*\\r?\\n([\\s\\S]*?)\\r?\\n```",
  RegexOptions.Compiled | RegexOptions.CultureInvariant
);
var syntaxTrees = new List<SyntaxTree>();
var scriptFailures = new List<string>();
var blockCount = 0;
var preparedCount = 0;

foreach (var skillPath in Directory.EnumerateFiles(
  Path.Combine(repositoryRoot, "skills"),
  "*.skill.md",
  SearchOption.AllDirectories
).OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
{
  var relativePath = Path.GetRelativePath(repositoryRoot, skillPath);
  var markdown = File.ReadAllText(skillPath);
  var matches = codeBlockPattern.Matches(markdown);

  for (var index = 0; index < matches.Count; index++)
  {
    blockCount++;
    var code = matches[index].Groups[1].Value;

    // A method wrapper alone misses script-specific name binding and aliases.
    // Also check each submission with the same globals as an individual probe.
    // The write guard sees a read recipe as a query and a write recipe as its preview,
    // or as the write when the recipe says that it cannot be previewed.
    var sentAs = markdown.Contains("requires_write: false", StringComparison.Ordinal)
      ? Civil3DMcpPlugin.ScriptCallKind.Query
      : Regex.IsMatch(markdown[..matches[0].Index], "(?m)^no_preview: ")
        ? Civil3DMcpPlugin.ScriptCallKind.Write
        : Civil3DMcpPlugin.ScriptCallKind.Preview;
    if (SingleCodeCheck.Check(code, $"{relativePath}#csharp-{index + 1}", references, out var diagnostic, sentAs) != 0)
      scriptFailures.Add(diagnostic);
    if (index == 0 && markdown.Contains("requires_write: false", StringComparison.Ordinal))
    {
      var names = Regex.Matches(markdown[..matches[0].Index], @"(?m)^  - name: (\w+)\s*$")
        .Select(match => match.Groups[1].Value).ToArray();
      if (names.Length > 0)
      {
        // A supplied double uses a finite literal in place of its NaN sentinel.
        var bound = Regex.Replace(code, @"(?m)^((?:var|double) \w+ = )double\.NaN;", "${1}0.5d;");
        var plan = Civil3DMcpPlugin.QueryParameters.Prepare(bound, names);
        if (plan == null || plan.Value.Values.Length != names.Length)
          scriptFailures.Add($"Could not prepare every input of {relativePath}");
        else if (SingleCodeCheck.Check(plan.Value.Code, $"{relativePath}#prepared", references, out diagnostic) != 0)
          scriptFailures.Add(diagnostic);
        else preparedCount++;
      }
    }
    var className = $"SkillTemplate{blockCount}";
    var source = $$"""
      #nullable disable
      using System;
      using System.Linq;
      using System.Collections.Generic;
      using System.Text;
      using Autodesk.AutoCAD.ApplicationServices;
      using Autodesk.AutoCAD.DatabaseServices;
      using Autodesk.AutoCAD.EditorInput;
      using Autodesk.AutoCAD.Geometry;
      using Autodesk.AutoCAD.Runtime;
      using Autodesk.Civil;
      using Autodesk.Civil.ApplicationServices;
      using Autodesk.Civil.DatabaseServices;
      using Autodesk.Civil.Settings;

      public static class {{className}}
      {
        // Stand-ins for the script helpers of the plugin (ScriptContext).
        static object ImageFile(string path) => path;
        static Civil3DMcpPlugin.RoadMath Road = new();
        static object RejectWrite(string reason, object details = null) => new { success = false, error = reason, details };
        static string NewImagePath(string extension = "png") => extension;
        static bool ResultFilesEnabled => true;
        static Dictionary<string, object> SaveTable(string name, System.Collections.IEnumerable rows, bool compact = false) => null;
        static string DrawingFile = null;
        static string ActivateDrawingAfterCall(string path, bool openReadOnly = true) => path;

        public static object Run(
          Document Document,
          CivilDocument CivilDoc,
          Database Database,
          Transaction Transaction,
          Editor Editor)
        {
      {{code}}
        }
      }
      """;

    syntaxTrees.Add(CSharpSyntaxTree.ParseText(
      source,
      new CSharpParseOptions(LanguageVersion.Latest),
      $"{relativePath}#csharp-{index + 1}"
    ));
  }
}

if (blockCount == 0)
  throw new InvalidOperationException("No C# skill templates were found.");

if (scriptFailures.Count != 0)
{
  Console.Error.WriteLine($"Failed Roslyn script checks for {scriptFailures.Count} template(s).");
  Console.Error.WriteLine(string.Join(Environment.NewLine, scriptFailures));
  Environment.ExitCode = 1;
  return;
}
Console.WriteLine($"All {blockCount} recipe blocks compiled as Roslyn scripts with the plugin imports and globals.");
Console.WriteLine($"Also compiled {preparedCount} parameterized named reads against the same references.");

var compilation = CSharpCompilation.Create(
  "Civil3dSkillTemplateChecks",
  syntaxTrees,
  references,
  new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
);
var errors = compilation.GetDiagnostics()
  .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
  .ToArray();

if (errors.Length > 0)
{
  Console.Error.WriteLine(string.Join(Environment.NewLine, errors.Select(error => error.ToString())));
  Environment.ExitCode = 1;
  return;
}

Console.WriteLine($"Civil 3D 2025 metadata compilation passed for {blockCount} C# skill templates.");

// A recipe the plugin's guard refuses could never run; catch that here, not in Civil 3D.
if (Civil3DMcpPlugin.ScriptSandbox.FindViolation(compilation) is { } violation)
{
  Console.Error.WriteLine(
    $"A skill template uses '{violation.Name}', which the script guard refuses: {violation.Reason}.");
  Environment.ExitCode = 1;
  return;
}
Console.WriteLine("No skill template uses a type or member the script guard refuses.");

// An API note or a refusal keyed to a misspelled type or member would never fire.
var unknownNotes = Civil3DMcpPlugin.ApiNotes.NotedMembers.Concat(Civil3DMcpPlugin.ScriptSandbox.CivilMembers)
  .Where(noted => compilation.GetTypeByMetadataName(noted.Type) is not { } type
    || !type.GetMembers(noted.Member).Any(member => member.DeclaredAccessibility == Accessibility.Public))
  .Select(noted => noted.Type + "." + noted.Member)
  .ToArray();
if (unknownNotes.Length > 0)
{
  Console.Error.WriteLine("API notes or the script guard name members the Civil 3D 2025 assemblies do not have: " + string.Join(", ", unknownNotes));
  Environment.ExitCode = 1;
  return;
}
Console.WriteLine($"All {Civil3DMcpPlugin.ApiNotes.NotedMembers.Count()} API notes name public members of the Civil 3D 2025 assemblies.");
try
{
  FixedPrimitiveInputTests.Run(repositoryRoot,
    trustedPlatformAssemblies.Select(path => MetadataReference.CreateFromFile(path)));
  SurfaceProfileInputTests.Run(repositoryRoot,
    trustedPlatformAssemblies.Select(path => MetadataReference.CreateFromFile(path)));
  EngineeringSkillInputTests.Run(repositoryRoot,
    trustedPlatformAssemblies.Select(path => MetadataReference.CreateFromFile(path)));
  RecipeFixtures.Cases.Run(repositoryRoot, trustedPlatformAssemblies);
  SingleCodeCheck.SelfTest(references);
  CivilWriteGuardTests.Run(references);
  SingleCodeCheck.CheckLiveSmokeScripts(repositoryRoot, references);
  SingleCodeCheck.CheckLiveGuardScripts(repositoryRoot, references);
}
catch (Exception error)
{
  Console.Error.WriteLine(error);
  Environment.ExitCode = 1;
}

static string FindRepositoryRoot(string startPath)
{
  for (var directory = new DirectoryInfo(startPath); directory is not null; directory = directory.Parent)
  {
    if (Directory.Exists(Path.Combine(directory.FullName, "skills"))
        && Directory.Exists(Path.Combine(directory.FullName, "C_References")))
      return directory.FullName;
  }

  throw new DirectoryNotFoundException("Could not locate the repository root.");
}

namespace Civil3DMcpPlugin
{
  /// <summary>Same shape as the plugin's exception in PluginRuntime.cs; ScriptSandbox.cs needs it to compile.</summary>
  public sealed class JsonRpcDispatchException : Exception
  {
    public JsonRpcDispatchException(string code, string message) : base(message) => Code = code;
    public string Code { get; }
  }
}
