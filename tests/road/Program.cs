using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Civil3DMcpPlugin;

// Private child of run.mjs. Only the test driver writes to this stream.
Console.InputEncoding = new UTF8Encoding(false);
Console.OutputEncoding = new UTF8Encoding(false);
var json = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
if (Environment.GetEnvironmentVariable("CIVIL3D_FIXTURE_CULTURE") is { Length: > 0 } expected)
{
  // Linux must inherit the requested locale. Windows and macOS can ignore
  // POSIX locale variables, so set the culture only in this test child.
  if (!OperatingSystem.IsLinux())
  {
    CultureInfo.DefaultThreadCurrentCulture = CultureInfo.GetCultureInfo(expected);
    CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.GetCultureInfo(expected);
  }
  var current = CultureInfo.CurrentCulture;
  if (current.Name != expected) throw new InvalidOperationException($"Expected {expected}, got {current.Name}");
  Console.Error.WriteLine($"Road fixture .NET culture {current.Name} decimal {current.NumberFormat.NumberDecimalSeparator}");
}
var scratch = Directory.CreateTempSubdirectory("civil-road-fixture-");
Environment.SetEnvironmentVariable(ResultFiles.DirectoryEnvironmentVariable, scratch.FullName);
try
{
  while (await Console.In.ReadLineAsync() is { } line)
  {
    try
    {
      var message = JsonNode.Parse(line)!.AsObject();
      var request = message["request"]!;
      var data = request["params"]!.AsObject();
      var method = (string)request["method"]!;
      if (method == "readResultPage")
      {
        var result = await ResultPages.ReadAsync(data, default);
        Console.WriteLine(JsonSerializer.Serialize(new { result }, json));
        continue;
      }
      if (method != "executeCode" || (bool?)data["readOnly"] != true)
        throw new InvalidOperationException("The road fixture accepts reads only.");
      var globals = new ScriptContext((string)message["phase"]!)
      {
        QueryNames = data["queryParameters"]?.Deserialize<string[]>(),
        ResultFilesEnabled = (bool?)data["resultFiles"] == true,
      };
      var trace = InternalBenchmarkMeasurement.TryCreate(JsonNode.Parse("""
        {"_benchmarkMeasurement":{"schemaVersion":"civil3d-mcp-internal-measurement/v1","correlationId":"run-0123456789abcdef0123456789abcdef"}}
        """)!.AsObject())!;
      // This extra import exposes the fixture types in place of Autodesk's.
      var script = "using RecipeFixtures;\n" + (string)data["code"]!;
      var value = await RoslynExecutor.ExecuteAsync(script, globals, trace, readOnly: true);
      var serialized = ResultSerializer.Serialize(value, null, globals.ResultFilesEnabled, globals.Source);
      if (globals.Transaction.WriteOpens > 0) throw new InvalidOperationException("Unexpected write access.");
      Console.WriteLine(JsonSerializer.Serialize(new { result = serialized, trace.CacheHits, trace.CompilationAttempts }, json));
    }
    catch (Exception ex)
    {
      Console.WriteLine(JsonSerializer.Serialize(new { failure = ex.ToString() }, json));
    }
  }
}
finally
{
  scratch.Delete(recursive: true);
}
