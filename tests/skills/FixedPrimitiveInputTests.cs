using System.Globalization;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

// Execute only the skill's input-validation prefix. These small coordinate value
// stand-ins are NOT Civil mocks and cannot prove native construction or rollback.
// Inputs are the JSON parameters a caller sends to run the recipe by name.
internal static class FixedPrimitiveInputTests
{
  internal static void Run(string repositoryRoot, IEnumerable<MetadataReference> platformReferences)
  {
    var markdown = File.ReadAllText(Path.Combine(repositoryRoot, "skills", "alignments", "replace_alignment_with_fixed_primitives.skill.md"));
    var code = Regex.Match(markdown, "```csharp\\s*\\r?\\n([\\s\\S]*?)\\r?\\n```").Groups[1].Value;
    const string marker = "// Host access starts here.";
    var markerIndex = code.IndexOf(marker, StringComparison.Ordinal);
    if (markerIndex < 0) throw new InvalidOperationException("Missing explicit host-access boundary in fixed-primitive skill.");
    var prefix = code[..markerIndex];
    var source = """
      using System;
      using System.Linq;
      using System.Collections.Generic;
      public readonly record struct Point2d(double X, double Y)
      {
        public double GetDistanceTo(Point2d p) => Math.Sqrt((X-p.X)*(X-p.X)+(Y-p.Y)*(Y-p.Y));
      }
      public readonly record struct Point3d(double X, double Y, double Z);
      public enum SpiralCurveType { InCurve, OutCurve }
      public static class InputProbe
      {
        static object RejectWrite(string reason, object details = null) => new { success = false, error = reason, details };
        public static object Run()
        {
      """ + prefix + "\nreturn new { success = true };\n}}";

    var fixture = JsonNode.Parse(File.ReadAllText(Path.Combine(repositoryRoot, "tests", "skills", "fixtures", "fixed-primitive-params.json")))!;
    var simple = fixture["simple"]!.AsObject();
    var reverseChain = fixture["reverseChain"]!.AsObject();
    var none = new JsonObject();

    var cases = new (string Name, bool Expected, JsonObject Parameters, Func<JsonObject, JsonObject>? Edit, Dictionary<string, string>? Expressions)[]
    {
      ("unchanged placeholders refuse authoring", false, none, null, null),
      ("configured simple input reaches host boundary", true, simple, null, null),
      ("unknown superelevation refuses authoring", false, simple, p => Set(p, "auditVerifiedNoSuperelevation", false), null),
      ("invalid handle refuses authoring", false, simple, p => Set(p, "alignmentHandle", "not-a-handle"), null),
      ("NaN tolerance refuses authoring", false, simple, null, new() { ["tolerance"] = "double.NaN" }),
      ("infinite angular tolerance refuses authoring", false, simple, null, new() { ["directionTolerance"] = "double.PositiveInfinity" }),
      ("missing start point refuses authoring", false, simple, p => { p.Remove("expectedStartX"); return p; }, null),
      ("infinite endpoint refuses authoring", false, simple, null, new() { ["expectedEndX"] = "double.PositiveInfinity" }),
      ("empty plan refuses authoring", false, simple, p => Set(p, "plannedPrimitives", new JsonArray()), null),
      ("oversized plan refuses authoring", false, simple, p => Repeat(p, "plannedPrimitives", 65), null),
      ("disconnected plan refuses authoring", false, simple, p => Repeat(p, "plannedPrimitives", 2), null),
      ("missing baseline refuses authoring", false, simple, p => Set(p, "expectedExistingPrimitives", new JsonArray()), null),
      ("bounded speed records refuse excess input", false, simple, p => Repeat(p, "expectedSpeedRecords", 33), null),
      ("speed station outside replacement refuses authoring", false, simple,
        p => Set(p, "expectedSpeedRecords", new JsonArray(new JsonObject { ["station"] = 2.0, ["value"] = 80.0, ["comment"] = "outside" })), null),
      ("first planned primitive must be a line", false, reverseChain, p => { p["plannedPrimitives"]!.AsArray().RemoveAt(0); return p; }, null),
      ("synthetic reverse clothoid chain reaches host boundary", true, reverseChain, null, null),
      ("reverse chain with inconsistent join direction refuses authoring", false, reverseChain,
        p => { p["plannedPrimitives"]![4]!["startDirection"] = 0.8; return p; }, null),
      ("negative radius is not a tangent radius", false, reverseChain,
        p => { p["plannedPrimitives"]![1]!["radiusIn"] = -1.0; return p; }, null),
      ("spiral without in/out curve type refuses authoring", false, reverseChain,
        p => { p["plannedPrimitives"]![1]!["curveType"] = ""; return p; }, null),
    };

    for (var index = 0; index < cases.Length; index++)
    {
      var test = cases[index];
      var parameters = (JsonObject)test.Parameters.DeepClone();
      if (test.Edit != null) parameters = test.Edit(parameters);

      var syntax = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest)).GetRoot();
      var replacements = parameters.ToDictionary(pair => pair.Key, pair => (Func<string, string>)(original => Bind(original, pair.Value!)));
      foreach (var (name, expression) in test.Expressions ?? new())
        replacements[name] = _ => expression;
      foreach (var (name, replace) in replacements)
      {
        if (name.StartsWith('_')) continue;
        var variable = syntax.DescendantNodes().OfType<VariableDeclaratorSyntax>()
          .Single(node => node.Identifier.ValueText == name);
        var original = variable.Initializer?.Value ?? throw new InvalidOperationException("Missing initializer: " + name);
        syntax = syntax.ReplaceNode(original, SyntaxFactory.ParseExpression(replace(original.ToString())));
      }
      var compilation = CSharpCompilation.Create("FixedPrimitiveInputProbe" + index,
        new[] { CSharpSyntaxTree.Create((CompilationUnitSyntax)syntax) }, platformReferences,
        new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
      using var stream = new MemoryStream();
      var emitted = compilation.Emit(stream);
      if (!emitted.Success)
        throw new InvalidOperationException(test.Name + ": " + string.Join("\n", emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
      stream.Position = 0;
      var loadContext = new AssemblyLoadContext("fixed-input-" + index, isCollectible: true);
      try
      {
        var result = loadContext.LoadFromStream(stream).GetType("InputProbe")!
          .GetMethod("Run", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, null)!;
        var succeeded = (bool)result.GetType().GetProperty("success")!.GetValue(result)!;
        if (succeeded != test.Expected)
          throw new InvalidOperationException(test.Name + ": expected success=" + test.Expected + ", actual=" + succeeded);
      }
      finally { loadContext.Unload(); }
    }
    Console.WriteLine($"Fixed-primitive skill input validation passed {cases.Length} host-free cases (native Civil behavior not tested).");

    static JsonObject Set(JsonObject parameters, string name, JsonNode? value)
    {
      parameters[name] = value;
      return parameters;
    }

    static JsonObject Repeat(JsonObject parameters, string name, int count)
    {
      var first = parameters[name]![0]!;
      parameters[name] = new JsonArray(Enumerable.Range(0, count).Select(_ => first.DeepClone()).ToArray());
      return parameters;
    }
  }

  // The C# literal a run by name puts in place of the template default: rows go
  // into the declared tuple array in the declared field order.
  private static string Bind(string original, JsonNode value)
  {
    if (value is not JsonArray rows) return Literal(value);
    var fields = Regex.Match(original, @"^new \((.*)\)\[\] \{\s*\}$").Groups[1].Value
      .Split(',').Select(field => field.Trim().Split(' ')[1]).ToArray();
    if (fields.Length == 0) throw new InvalidOperationException("Not a row parameter: " + original);
    var bound = rows.Select(row =>
    {
      var item = row!.AsObject();
      if (item.Count != fields.Length || fields.Any(field => !item.ContainsKey(field)))
        throw new InvalidOperationException("Row fields differ from " + string.Join(", ", fields));
      return "(" + string.Join(", ", fields.Select(field => Literal(item[field]!))) + ")";
    });
    return original[..original.LastIndexOf('{')] + "{ " + string.Join(", ", bound) + " }";
  }

  private static string Literal(JsonNode value)
  {
    using var document = System.Text.Json.JsonDocument.Parse(value.ToJsonString());
    var element = document.RootElement;
    return element.ValueKind switch
    {
      System.Text.Json.JsonValueKind.String => SymbolDisplay.FormatLiteral(element.GetString()!, true),
      System.Text.Json.JsonValueKind.True => "true",
      System.Text.Json.JsonValueKind.False => "false",
      System.Text.Json.JsonValueKind.Number => element.GetDouble().ToString("R", CultureInfo.InvariantCulture) + "d",
      _ => throw new InvalidOperationException("Unsupported parameter value: " + value.ToJsonString()),
    };
  }
}
