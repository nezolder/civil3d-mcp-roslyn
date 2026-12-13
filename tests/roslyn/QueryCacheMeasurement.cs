using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Civil3DMcpPlugin;

/// <summary>Optional local measurement driven by measure-query-cache.mjs.</summary>
internal static class QueryCacheMeasurement
{
  internal static async Task Run(string mode)
  {
    if (mode is not ("literal" or "prepared" or "repeat")) throw new ArgumentException("Unknown mode.");
    var queries = JsonSerializer.Deserialize<string[]>(Console.In.ReadToEnd())!;
    if (queries.Length != 100) throw new InvalidOperationException("Expected 100 bound station queries.");
    var trace = InternalBenchmarkMeasurement.TryCreate(JsonNode.Parse("""
      {"_benchmarkMeasurement":{"schemaVersion":"civil3d-mcp-internal-measurement/v1","correlationId":"run-0123456789abcdef0123456789abcdef"}}
      """)!.AsObject())!;
    await RoslynExecutor.ExecuteAsync("return 1 + Value;", new());
    RoslynExecutor.ClearCache();
    var allocated = GC.GetTotalAllocatedBytes(true);
    var timer = Stopwatch.StartNew();
    for (var i = 0; i < queries.Length; i++)
    {
      var index = mode == "repeat" ? 0 : i;
      var globals = new ScriptContext
      {
        QueryNames = mode == "prepared" ? ["station", "alignmentName", "offset"] : null,
      };
      var result = await RoslynExecutor.ExecuteAsync(queries[index], globals, trace, readOnly: true);
      var row = ResultSerializer.Serialize(result)!;
      if ((double?)row["x"] != 1000.125 + index || (double?)row["y"] != (index % 2 == 0 ? 1997.25 : 2002.75))
        throw new InvalidOperationException($"Unexpected coordinates at row {index}: {row}");
    }
    timer.Stop();
    var bytes = GC.GetTotalAllocatedBytes(true) - allocated;
    Console.WriteLine(JsonSerializer.Serialize(new
    {
      mode, queries = queries.Length, attempts = trace.CompilationAttempts, errors = trace.CompilationErrors,
      hits = trace.CacheHits, cacheSize = RoslynExecutor.CachedScriptCount,
      elapsedMs = timer.Elapsed.TotalMilliseconds, allocatedMiB = bytes / 1048576d,
    }));
  }
}
