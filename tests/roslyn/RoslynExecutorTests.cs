using Civil3DMcpPlugin;

if (args is ["--measure-queries", var mode])
{
  await QueryCacheMeasurement.Run(mode);
  return;
}

// Runs the real RoslynExecutor against stub globals. Host-independent: no
// Autodesk assemblies or Civil 3D process are needed.
var tests = new (string Name, Func<Task> Run)[]
{
  ("repeated script is served from the cache", RepeatedScriptIsCachedAsync),
  ("road stations can be indexed and matched in a script", RoadStationsAsync),
  ("named reads reuse compiled code with fresh typed arguments", QueryArgumentsAsync),
  ("query cache handles only supplied literals and keeps failures on the original line", QueryBoundariesAsync),
  ("a query compile fallback keeps the original diagnostics and executes at most once", QueryFallbackAsync),
  ("failed compilation is reported every time and never cached", FailedCompilationIsNotCachedAsync),
  ("cache stays bounded and keeps recent scripts", CacheIsBoundedAsync),
  ("runtime failure reports exception type and script line", RuntimeFailureLineAsync),
  ("failure inside a script method reports that line", RuntimeFailureInMethodAsync),
  ("failure inside framework code reports the calling script line", RuntimeFailureInFrameworkAsync),
  ("reflection invocation reports the inner exception", RuntimeFailureThroughReflectionAsync),
  ("misspelled instance member lists similar members", MissingInstanceMemberAsync),
  ("similar members include inherited ones and adjacent swaps", MissingInheritedMemberAsync),
  ("a member of a derived type names that type", MissingDerivedMemberAsync),
  ("a guessed member without a similar one lists the members there are", MissingUnlikeMemberAsync),
  ("misspelled static member lists similar members", MissingStaticMemberAsync),
  ("missing type names the namespace to import", MissingTypeAsync),
  ("missing static class names the namespace to import", MissingStaticClassAsync),
  ("unknown name without a match keeps the previous message exactly", UnknownNameAsync),
  ("hints are capped", HintsAreCappedAsync),
  ("instrumentation keeps every line break and leaves loop-free code alone", InstrumentationKeepsLinesAsync),
  ("loops still compute their normal results", LoopResultsAsync),
  ("runaway while, for, foreach and do loops stop at the timeout", RunawayLoopsStopAtTimeoutAsync),
  ("a call can raise or lower its own time limit", PerCallTimeLimitAsync),
  ("ambiguous type names get their documented default meaning", DefaultTypeAliasesAsync),
  ("a full name or the caller's own alias still selects the other type", AliasOverridesAsync),
  ("an ambiguous name without a default is still reported at the caller's position", UnaliasedAmbiguityAsync),
  ("caller cancellation stops a running loop", CallerCancellationStopsLoopAsync),
  ("caller cancellation discards the result of a loop-free script", CallerCancellationAfterLoopFreeScriptAsync),
  ("runtime line numbers are unchanged around loops", LoopRuntimeLineAsync),
  ("compile errors inside loops report the caller's column", LoopCompileErrorColumnAsync),
  ("a declaration as loop body stays a compile error", DeclarationLoopBodyAsync),
  ("await is refused with its position before compiling", AwaitIsRefusedAsync),
  ("an identifier named await in a synchronous method is allowed", AwaitIdentifierAllowedAsync),
  ("the guard refuses blocked types and members by what the compiler resolved", SandboxRefusesBlockedSymbolsAsync),
  ("the guard lets look-alike names, comments and strings through", SandboxAllowsLookAlikesAsync),
  ("a refused script runs nothing and is not cached", SandboxRefusalRunsNothingAsync),
  ("a query may not read section sources; a write may, cached or not", QueryRefusesSectionSourcesAsync),
  ("reads that ended Civil 3D are refused before anything runs", FatalReadsRefusedAsync),
  ("the triangles of a surface are not walked over unasked", UnaskedTrianglesRefusedAsync),
  ("the quantity report that ends Civil 3D is refused in every call", QuantityReportRefusedAsync),
  ("the query-only guard lets look-alike names through", QueryGuardAllowsLookAlikesAsync),
  ("a change that could outlive the call is refused by how the script was sent", WriteGuardAsync),
  ("scripts are compiled as optimized code and keep their line numbers", OptimizedScriptsAsync),
  ("API notes name noted members by what the compiler resolved and refuse nothing", ApiNotesFoundAsync),
  ("API notes skip look-alikes, comments, strings and failed compiles", ApiNotesSkipLookAlikesAsync),
  ("LINQ results serialize without ToList", LinqResultsAsync),
  ("dates and times serialize as ISO 8601 text", DateResultsAsync),
  ("tuples serialize as arrays", TupleResultsAsync),
  ("classes and records declared by the script serialize by member", ScriptTypeResultsAsync),
  ("long lists keep their first items and report the cut", TruncationAsync),
  ("an endless lazy sequence stops at the limit", EndlessSequenceAsync),
  ("a failing lazy query reports its exception and path", FailingSequenceAsync),
  ("a runaway loop inside a lazy result stops at the timeout", RunawayLazyResultAsync),
  ("unsupported values are still refused", UnsupportedResultsAsync),
};

Console.WriteLine($"Runtime: {System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}");
Console.WriteLine($"Roslyn: {typeof(Microsoft.CodeAnalysis.Compilation).Assembly.GetName().Version}");
foreach (var (name, run) in tests)
{
  await run();
  Console.WriteLine($"PASS {name}");
}

static ScriptContext Context() => new();

static async Task QueryArgumentsAsync()
{
  static string Code(int i) => $$"""
    var title = "F\u0151\u00fat \"{{i}}\"";
    var distance = -{{i}}.125d;
    var active = {{(i % 2 == 0 ? "true" : "false")}};
    var offset = -2147483648;
    var count = 9007199254740991L;
    var labels = new string[] { "A\n", "B" };
    var values = new double[] { {{i}}d, -0.75d };
    var samples = new (double raw, int side, string code, bool found)[] { {{(i == 0 ? "" : $"({i}d, -1, \"ETW\", false)")}} };
    var first = samples.Length == 0 ? "empty" : Road.StationKey(samples[0].raw) + samples[0].code;
    var point = (double)values[0];
    values[0] = 999;
    return new { title, distance, active, offset, count, label = labels[0], first, point, current = Value };
    """;
  var names = new[] { "labels", "samples", "distance", "title", "values", "count", "offset", "active" };
  var first = QueryParameters.Prepare(Code(0), names)!.Value;
  var second = QueryParameters.Prepare(Code(1), names.Reverse().ToArray())!.Value;
  Assert(first.Code == second.Code && !first.Code.Contains("2147483648", StringComparison.Ordinal) &&
    !first.Code.Contains("ETW", StringComparison.Ordinal), "compiled body depends on supplied values or declaration order");

  async Task<string> Run(int i, bool cache)
  {
    var globals = new ScriptContext { QueryNames = cache ? names : null, Value = 800 + i };
    var value = await RoslynExecutor.ExecuteAsync(Code(i), globals, null, readOnly: true);
    var row = ResultSerializer.Serialize(value)!;
    Assert((double?)row["point"] == i && (int?)row["current"] == 800 + i &&
      (string?)row["first"] == (i == 0 ? "empty" : i + "ETW"), "previous inputs or drawing state leaked into the result");
    return row.ToJsonString();
  }
  var expected = new List<string>();
  for (int i = 0; i < 6; i++) expected.Add(await Run(i, false));
  await Run(2, true); // load any remaining framework assemblies before comparing cache size
  RoslynExecutor.ClearCache();
  for (var i = 0; i < 24; i++)
    Assert(await Run(i % 6, true) == expected[i % 6], "typed values must serialize exactly like the caller's literals");
  Assert(RoslynExecutor.CachedScriptCount == 1, "same read schema and body should share one compiled script");
}

static async Task QueryBoundariesAsync()
{
  foreach (var literal in new[] { "1 + 2", "Value", "false ? 1 : 2", "new[] { 1, 2 }", "null", "-Value", "default(int)" })
    Assert(QueryParameters.Prepare($"var number = {literal}; return number;", ["number"]) == null,
      "do not rebind expressions, globals or untyped values");
  var body = "var number = 5; var other = 1; return number + other;";
  Assert(QueryParameters.Prepare(body, ["x"]) == null && QueryParameters.Prepare(body, ["number", "x"]) == null &&
    QueryParameters.Prepare(body, ["number", "number"]) == null, "unknown or duplicate declarations keep literal behavior");
  var partial = QueryParameters.Prepare(body, ["number"])!.Value;
  Assert(partial.Code.Contains("var other = 1;", StringComparison.Ordinal), "omitted defaults remain in the cache key");
  Assert(partial.Code != QueryParameters.Prepare(body.Replace("= 1;", "= 2;"), ["number"])!.Value.Code,
    "a change outside the supplied parameters must change the compiled body");
  var write = new ScriptContext { QueryNames = ["number"] };
  Assert(Equals(await RoslynExecutor.ExecuteAsync(body, write, null, readOnly: false), 6) &&
    write.QueryValues.Length == 0, "writes always keep exact source text");
  var error = "var number = 0;\nvar divisor = number;\nreturn Value / divisor;";
  try
  {
    await RoslynExecutor.ExecuteAsync(error, new ScriptContext { QueryNames = ["number"] }, null, readOnly: true);
    throw new Exception("expected divide by zero");
  }
  catch (JsonRpcDispatchException ex)
  {
    Assert(ex.Message.Contains("line 3", StringComparison.OrdinalIgnoreCase), "runtime line changed: " + ex.Message);
  }
  Assert(Equals(await RoslynExecutor.ExecuteAsync(error.Replace("= 0;", "= 2;"),
    new ScriptContext { QueryNames = ["number"] }, null, readOnly: true), 20), "a failed run cannot poison later values");
}

static async Task QueryFallbackAsync()
{
  static InternalBenchmarkMeasurement Trace() => InternalBenchmarkMeasurement.TryCreate(
    System.Text.Json.Nodes.JsonNode.Parse("""
    {"_benchmarkMeasurement":{"schemaVersion":"civil3d-mcp-internal-measurement/v1","correlationId":"run-0123456789abcdef0123456789abcdef"}}
    """)!.AsObject())!;
  RoslynExecutor.ClearCache();
  var trace = Trace();
  var globals = new ScriptContext { QueryNames = ["number"] };
  // The method shadows the generated expression. The caller's code is valid.
  const string conflict = "T QueryInput<T>(int i) => default;\nvar number = 6;\nValue++;\nreturn number + 1;";
  var answer = await RoslynExecutor.ExecuteAsync(conflict, globals, trace, readOnly: true);
  Assert(Equals(answer, 7) && globals.Value == 42 && globals.QueryValues.Length == 0,
    $"literal fallback must only run once and without generated arguments ({answer}, {globals.Value}, {globals.QueryValues.Length})");
  Assert(trace.CompilationAttempts == 1 && trace.CompilationErrors == 0, "avoid binding a different method");
  const string invalid = "var number = 1; return number + MissingValue_26;";
  var expected = await FailQueryAsync(invalid, Context());
  trace = Trace();
  try
  {
    await RoslynExecutor.ExecuteAsync(invalid, globals, trace, readOnly: true);
    throw new Exception("expected a compile error");
  }
  catch (JsonRpcDispatchException actual)
  {
    Assert(actual.Code == expected.Code && actual.Message == expected.Message, "compile positions must refer to the caller's code");
    Assert(trace.CompilationAttempts == 2 && trace.CompilationErrors == 2, "record the generated and original attempts");
  }
  const string refused = "var number = 4;\nValue++;\nreturn new SampleLineGroup().GetSectionSources().Count + number;";
  for (int i = 0; i < 2; i++)
  {
    var error = await FailQueryAsync(refused, globals);
    Assert(error.Code == "CIVIL3D.SANDBOX_VIOLATION" && error.Message.Contains("line 3.", StringComparison.Ordinal)
      && globals.Value == 42, "a cached read must keep query validation and line numbers");
  }
  var failed = await FailQueryAsync("var number = 7; Value++; throw new System.Exception(number.ToString());", globals);
  Assert(failed.Message.Contains("7", StringComparison.Ordinal) && globals.Value == 43,
    "a runtime exception may not trigger a retry");
}

static async Task RoadStationsAsync()
{
  var result = await RoslynExecutor.ExecuteAsync("""
    var index = Road.Stations(new[] { 4.0, 3.75, 4.0, 2.0 });
    var match = index.Locate(3.7501, 0.02);
    return match.Status + "/" + Road.StationKey(match.Built.Value) + "/" + index.Count;
    """, Context());
  Assert(Equals(result, "snapped/3.75/3"), "the Road helper must preserve raw station values");
}

static async Task<JsonRpcDispatchException> FailAsync(string code)
{
  try
  {
    await RoslynExecutor.ExecuteAsync(code, Context());
  }
  catch (JsonRpcDispatchException ex)
  {
    return ex;
  }
  throw new InvalidOperationException($"script was expected to fail: {code}");
}

static async Task RepeatedScriptIsCachedAsync()
{
  RoslynExecutor.ClearCache();
  Assert(Equals(await RoslynExecutor.ExecuteAsync("return Value + 1;", Context()), 42), "script must read globals");
  Assert(Equals(await RoslynExecutor.ExecuteAsync("return Value + 1;", Context()), 42), "repeat must return the same value");
  Assert(RoslynExecutor.CachedScriptCount == 1, "repeat must reuse the cached script");
}

static async Task FailedCompilationIsNotCachedAsync()
{
  RoslynExecutor.ClearCache();
  var first = await FailAsync("return NoSuchName_Cache;");
  var second = await FailAsync("return NoSuchName_Cache;");
  Assert(first.Code == "CIVIL3D.COMPILATION_ERROR" && first.Message == second.Message,
    "a repeated failing script must report the same compilation error");
  Assert(RoslynExecutor.CachedScriptCount == 0, "failed compilations must not be cached");
  Assert(Equals(await RoslynExecutor.ExecuteAsync("return Value + 2;", Context()), 43),
    "a valid script must compile after a failure");
}

static async Task CacheIsBoundedAsync()
{
  RoslynExecutor.ClearCache();
  for (var i = 0; i < RoslynExecutor.ScriptCacheCapacity + 6; i++)
  {
    await RoslynExecutor.ExecuteAsync($"return {i};", Context());
  }
  Assert(RoslynExecutor.CachedScriptCount == RoslynExecutor.ScriptCacheCapacity, "cache must stay at capacity");
  var last = RoslynExecutor.ScriptCacheCapacity + 5;
  Assert(Equals(await RoslynExecutor.ExecuteAsync($"return {last};", Context()), last),
    "a recent script must return its own value");
}

static async Task RuntimeFailureLineAsync()
{
  var error = await FailAsync("string s = null;\nvar x = 1;\nreturn s.Length + x;");
  Assert(error.Code == "CIVIL3D.TRANSACTION_FAILED", "runtime failures keep their existing code");
  Assert(error.Message == "Script threw System.NullReferenceException at script line 3: " +
    "Object reference not set to an instance of an object.", $"unexpected message: {error.Message}");
}

static async Task RuntimeFailureInMethodAsync()
{
  var error = await FailAsync("int F(int[] a) => a[5];\nreturn F(new int[1]);");
  Assert(error.Message.StartsWith("Script threw System.IndexOutOfRangeException at script line 1:", StringComparison.Ordinal),
    $"unexpected message: {error.Message}");
}

static async Task RuntimeFailureInFrameworkAsync()
{
  var error = await FailAsync("var t = \"x\";\n\nreturn int.Parse(t);");
  Assert(error.Message.StartsWith("Script threw System.FormatException at script line 3:", StringComparison.Ordinal),
    $"unexpected message: {error.Message}");
}

static async Task RuntimeFailureThroughReflectionAsync()
{
  var error = await FailAsync(
    "var parse = typeof(int).GetMethod(\"Parse\", new[] { typeof(string) });\n" +
    "return parse.Invoke(null, new object[] { \"x\" });");
  Assert(error.Message.StartsWith("Script threw System.FormatException at script line 2:", StringComparison.Ordinal),
    $"unexpected message: {error.Message}");
}

static async Task MissingInstanceMemberAsync()
{
  var error = await FailAsync("return new Alignment().Lenght;");
  Assert(error.Code == "CIVIL3D.COMPILATION_ERROR", "compile failures keep their existing code");
  Assert(error.Message.StartsWith("C# compilation failed:\n(1,24): error CS1061:", StringComparison.Ordinal),
    "the compiler error must stay first and unchanged");
  Assert(error.Message.EndsWith("\nHints:\n- Autodesk.Civil.DatabaseServices.Alignment has no member 'Lenght'. " +
    "Similar members, including inherited: Length.", StringComparison.Ordinal), $"unexpected message: {error.Message}");
}

static async Task MissingInheritedMemberAsync()
{
  var error = await FailAsync("return new Alignment().Nmae;");
  Assert(error.Message.Contains("Similar members, including inherited: Name.", StringComparison.Ordinal),
    $"unexpected message: {error.Message}");
}

static async Task MissingDerivedMemberAsync()
{
  var error = await FailAsync("AlignmentPart part = new AlignmentLinePart();\nreturn part.StartStation;");
  Assert(error.Message.EndsWith("Autodesk.Civil.DatabaseServices.AlignmentPart has no member 'StartStation', " +
    "but these derived types do: AlignmentArcPart, AlignmentLinePart. Cast to the one it is.", StringComparison.Ordinal),
    $"unexpected message: {error.Message}");
}

static async Task MissingUnlikeMemberAsync()
{
  var error = await FailAsync("return new BoundaryList().DrawingObjectIdentifier;");
  Assert(error.Message.EndsWith("Autodesk.Civil.DatabaseServices.BoundaryList has no member 'DrawingObjectIdentifier' or one like it. " +
    "Its members: Count, Title. It is a list of BoundaryPart.", StringComparison.Ordinal), $"unexpected message: {error.Message}");
  // The members of .NET types are known well enough; a list of them would only fill the reply.
  error = await FailAsync("return new System.Collections.Generic.List<int>().Perimeter;");
  Assert(!error.Message.Contains("Its members", StringComparison.Ordinal), $"unexpected message: {error.Message}");
}

static async Task MissingStaticMemberAsync()
{
  var error = await FailAsync("return Math.Sqroot(4.0);");
  Assert(error.Message.Contains("error CS0117", StringComparison.Ordinal)
    && error.Message.Contains("System.Math has no member 'Sqroot'. Similar members, including inherited: Sqrt.", StringComparison.Ordinal),
    $"unexpected message: {error.Message}");
}

static async Task MissingTypeAsync()
{
  var error = await FailAsync("return typeof(SurfaceStyle).Name;");
  Assert(error.Message.Contains("error CS0246", StringComparison.Ordinal)
    && error.Message.Contains("'SurfaceStyle' is a type in Autodesk.Civil.DatabaseServices.Styles. " +
      "Add a using line such as `using Autodesk.Civil.DatabaseServices.Styles;` or write the full name.", StringComparison.Ordinal),
    $"unexpected message: {error.Message}");
}

static async Task MissingStaticClassAsync()
{
  var error = await FailAsync("return Path.Combine(\"a\", \"b\");");
  Assert(error.Message.Contains("error CS0103", StringComparison.Ordinal)
    && error.Message.Contains("`using System.IO;`", StringComparison.Ordinal), $"unexpected message: {error.Message}");
}

static async Task UnknownNameAsync()
{
  var error = await FailAsync("return CacheProbeMissingSymbol_20261005;");
  Assert(error.Message == "C# compilation failed:\n(1,8): error CS0103: " +
    "The name 'CacheProbeMissingSymbol_20261005' does not exist in the current context", $"unexpected message: {error.Message}");
}

static async Task HintsAreCappedAsync()
{
  var lines = Enumerable.Range(0, ScriptDiagnostics.MaximumHints + 5)
    .Select(i => $"var v{i} = new Alignment().Lenght{i};");
  var error = await FailAsync(string.Join("\n", lines) + "\nreturn 0;");
  var hintCount = error.Message.Split('\n').Count(line => line.StartsWith("- ", StringComparison.Ordinal));
  Assert(hintCount == ScriptDiagnostics.MaximumHints, $"expected {ScriptDiagnostics.MaximumHints} hints, got {hintCount}");
}

static Task InstrumentationKeepsLinesAsync()
{
  var code = "var total = 0;\nfor (var i = 0; i < 3; i++)\n{\n  total += i;\n}\nwhile (total > 100) total--;\nreturn total;";
  var instrumented = ScriptInstrumentation.AddCancellationCheckpoints(code);
  Assert(instrumented != code, "loops must receive checkpoints");
  Assert(instrumented.Split('\n').Length == code.Split('\n').Length, "line count must not change");
  Assert(instrumented.Split("ScriptCancellation.ThrowIfCancellationRequested()").Length == 3,
    $"each loop must receive one checkpoint: {instrumented}");
  Assert(ScriptInstrumentation.AddCancellationCheckpoints("return 1;") == "return 1;", "loop-free code must be unchanged");
  Assert(ScriptInstrumentation.AddCancellationCheckpoints("while (true) {") == "while (true) {",
    "code that does not parse must be unchanged");
  return Task.CompletedTask;
}

static async Task LoopResultsAsync()
{
  var result = await RoslynExecutor.ExecuteAsync(
    "var s = 0;\n" +
    "for (var i = 0; i < 10; i++) s += i;\n" +
    "foreach (var (a, b) in new[] { (1, 2), (3, 4) }) s += a * b;\n" +
    "var n = 0; do n++; while (n < 5);\n" +
    "while (n < 8) { n++; if (n == 7) continue; }\n" +
    "IEnumerable<int> Three() { for (var k = 0; k < 3; k++) yield return k; }\n" +
    "return s + n + Three().Sum();", Context());
  Assert(Equals(result, 45 + 14 + 8 + 3), $"unexpected loop result: {result}");
}

static async Task RunawayLoopsStopAtTimeoutAsync()
{
  var previous = RoslynExecutor.Timeout;
  RoslynExecutor.Timeout = TimeSpan.FromMilliseconds(200);
  try
  {
    foreach (var code in new[]
    {
      "while (true) { }",
      "for (;;) ;",
      "IEnumerable<int> Forever() { while (true) yield return 1; }\nforeach (var x in Forever()) { }",
      "var i = 0;\ndo { i++; } while (true);",
      "void Spin() { while (true) { } }\nSpin();",
    })
    {
      var watch = System.Diagnostics.Stopwatch.StartNew();
      var error = await FailAsync(code).WaitAsync(TimeSpan.FromSeconds(10));
      Assert(error.Code == "CIVIL3D.TIMEOUT", $"runaway loop must time out: {code}");
      Assert(watch.Elapsed < TimeSpan.FromSeconds(5), $"timeout must stop the loop promptly: {code}");
    }
  }
  finally
  {
    RoslynExecutor.Timeout = previous;
  }
}

static async Task PerCallTimeLimitAsync()
{
  var previous = RoslynExecutor.Timeout;
  RoslynExecutor.Timeout = TimeSpan.FromMilliseconds(200);
  try
  {
    // A script without loops cannot be stopped midway, but once it outlives
    // the limit its result is refused, so the caller's transaction is not
    // committed after the caller was told about a timeout.
    const string slow = "System.Threading.Thread.Sleep(700); return 7;";
    var error = await FailAsync(slow).WaitAsync(TimeSpan.FromSeconds(10));
    Assert(error.Code == "CIVIL3D.TIMEOUT", $"unexpected code: {error.Code}");
    Assert(error.Message.Contains("timed out after 0.2s", StringComparison.Ordinal), error.Message);
    Assert(error.Message.Contains("not committed", StringComparison.Ordinal), error.Message);
    Assert(error.Message.Contains("timeoutSeconds", StringComparison.Ordinal), error.Message);

    // The same script completes when the call asks for more time.
    var result = await RoslynExecutor.ExecuteAsync(slow, Context(), null, null, default, TimeSpan.FromSeconds(30));
    Assert(Equals(result, 7), $"a longer per-call limit must let the script finish: {result}");
  }
  finally
  {
    RoslynExecutor.Timeout = previous;
  }

  // A call can also ask for less than the default.
  var watch = System.Diagnostics.Stopwatch.StartNew();
  try
  {
    await RoslynExecutor.ExecuteAsync("while (true) { }", Context(), null, null, default, TimeSpan.FromMilliseconds(200))
      .WaitAsync(TimeSpan.FromSeconds(10));
    throw new InvalidOperationException("a short per-call limit must stop the loop");
  }
  catch (JsonRpcDispatchException ex)
  {
    Assert(ex.Code == "CIVIL3D.TIMEOUT", $"unexpected code: {ex.Code}");
    Assert(watch.Elapsed < TimeSpan.FromSeconds(5), "the per-call limit must apply, not the default");
  }

  var serialization = RoslynExecutor.RunWithScriptCancellation(() => 5, default, TimeSpan.FromSeconds(1));
  Assert(serialization == 5, "result reading must accept the per-call limit");
}

static async Task DefaultTypeAliasesAsync()
{
  RoslynExecutor.ClearCache();
  var names = (string[])(await RoslynExecutor.ExecuteAsync(
    "return new[] { typeof(DBObject).FullName, typeof(Entity).FullName, typeof(Surface).FullName, " +
    "typeof(Section).FullName, typeof(Exception).FullName, typeof(ErrorStatus).FullName };", Context()))!;
  var expected = new[]
  {
    "Autodesk.AutoCAD.DatabaseServices.DBObject",
    "Autodesk.AutoCAD.DatabaseServices.Entity",
    "Autodesk.Civil.DatabaseServices.Surface",
    "Autodesk.Civil.DatabaseServices.Section",
    "System.Exception",
    "Autodesk.AutoCAD.Runtime.ErrorStatus",
  };
  Assert(names.SequenceEqual(expected), $"unexpected defaults: {string.Join(", ", names)}");

  // The usual shapes: a catch clause, a cast, a generic argument and a local type.
  var caught = await RoslynExecutor.ExecuteAsync(
    "try { throw new InvalidOperationException(\"boom\"); }\ncatch (Exception ex) { return ex.Message; }", Context());
  Assert(Equals(caught, "boom"), $"catch (Exception) must compile: {caught}");
  var count = await RoslynExecutor.ExecuteAsync(
    "object item = new Alignment();\nvar list = new List<Entity>();\nif (item is Entity entity) list.Add(entity);\nreturn list.Count;", Context());
  Assert(Equals(count, 1), $"Entity must accept every drawing entity: {count}");

  // Runtime and compile positions still refer to the caller's own lines.
  var runtime = await FailAsync("Surface surface = null;\nreturn surface.ToString();");
  Assert(runtime.Message.StartsWith("Script threw System.NullReferenceException at script line 2", StringComparison.Ordinal),
    runtime.Message);
  var compile = await FailAsync("Surface surface = null;\nreturn surface.NoSuchMember;");
  Assert(compile.Message.Contains("(2,16): error CS1061", StringComparison.Ordinal), compile.Message);
}

static async Task AliasOverridesAsync()
{
  var full = await RoslynExecutor.ExecuteAsync(
    "return typeof(Autodesk.AutoCAD.DatabaseServices.Surface).FullName;", Context());
  Assert(Equals(full, "Autodesk.AutoCAD.DatabaseServices.Surface"), $"full name must win: {full}");

  var own = await RoslynExecutor.ExecuteAsync(
    "using Surface = Autodesk.AutoCAD.DatabaseServices.Surface;\nreturn typeof(Surface).FullName;", Context());
  Assert(Equals(own, "Autodesk.AutoCAD.DatabaseServices.Surface"), $"the caller's alias must win: {own}");

  var same = await RoslynExecutor.ExecuteAsync(
    "using Exception = System.Exception;\nreturn typeof(Exception).FullName;", Context());
  Assert(Equals(same, "System.Exception"), $"repeating a default alias must stay valid: {same}");

  var declared = await RoslynExecutor.ExecuteAsync(
    "class Section { public int Number = 4; }\nreturn new Section().Number;", Context());
  Assert(Equals(declared, 4), $"a type the script declares must win: {declared}");

  var local = await RoslynExecutor.ExecuteAsync("var Entity = 5;\nreturn Entity + 1;", Context());
  Assert(Equals(local, 6), $"a local with an aliased name must stay valid: {local}");
}

static async Task UnaliasedAmbiguityAsync()
{
  var error = await FailAsync("var a = 1;\nTable table = null;\nreturn a;");
  Assert(error.Code == "CIVIL3D.COMPILATION_ERROR", $"unexpected code: {error.Code}");
  Assert(error.Message.Contains("(2,1): error CS0104", StringComparison.Ordinal), error.Message);
  Assert(error.Message.Contains("Autodesk.AutoCAD.DatabaseServices.Table", StringComparison.Ordinal)
    && error.Message.Contains("Autodesk.Civil.DatabaseServices.Table", StringComparison.Ordinal), error.Message);
}

static async Task CallerCancellationAfterLoopFreeScriptAsync()
{
  // The client gave up (Stop, or its own timeout) while a script without any
  // loop checkpoint was running: the finished result must not be returned for
  // commit, because nobody is left to learn that it was written.
  using var caller = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
  try
  {
    await RoslynExecutor.ExecuteAsync("System.Threading.Thread.Sleep(700); return 1;", Context(), null, null, caller.Token)
      .WaitAsync(TimeSpan.FromSeconds(10));
  }
  catch (OperationCanceledException) when (caller.IsCancellationRequested)
  {
    using var gone = new CancellationTokenSource();
    gone.Cancel();
    try
    {
      RoslynExecutor.RunWithScriptCancellation(() => 1, gone.Token);
    }
    catch (OperationCanceledException)
    {
      return;
    }
    throw new InvalidOperationException("reading a result for a client that is gone must be cancelled");
  }
  throw new InvalidOperationException("a loop-free script must not return a result after the caller cancelled");
}

static async Task CallerCancellationStopsLoopAsync()
{
  using var caller = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
  try
  {
    await RoslynExecutor.ExecuteAsync("while (true) { }", Context(), null, null, caller.Token)
      .WaitAsync(TimeSpan.FromSeconds(10));
  }
  catch (OperationCanceledException) when (caller.IsCancellationRequested)
  {
    Assert(ScriptCancellation.Token == default, "the checkpoint token must be reset after the run");
    return;
  }
  throw new InvalidOperationException("caller cancellation must surface as cancellation, not a reply");
}

static async Task LoopRuntimeLineAsync()
{
  var error = await FailAsync(
    "var items = new[] { 1, 2, 3 };\n" +
    "foreach (var item in items)\n" +
    "{\n" +
    "  if (item == 3) throw new InvalidOperationException(\"third\");\n" +
    "}\n" +
    "return 0;");
  Assert(error.Message == "Script threw System.InvalidOperationException at script line 4: third",
    $"unexpected message: {error.Message}");
}

static async Task LoopCompileErrorColumnAsync()
{
  var code = "for (var i = 0; i < 2; i++) { var y = Nope; }";
  var error = await FailAsync(code);
  var column = code.IndexOf("Nope", StringComparison.Ordinal) + 1;
  Assert(error.Message == $"C# compilation failed:\n(1,{column}): error CS0103: The name 'Nope' does not exist in the current context",
    $"unexpected message: {error.Message}");
}

static async Task DeclarationLoopBodyAsync()
{
  var error = await FailAsync("while (false) var z = 1;\nreturn 0;");
  Assert(error.Code == "CIVIL3D.COMPILATION_ERROR" && error.Message.Contains("CS1023", StringComparison.Ordinal),
    $"unexpected message: {error.Message}");
}

static async Task AwaitIsRefusedAsync()
{
  RoslynExecutor.ClearCache();
  foreach (var code in new[]
  {
    "var x = 1;\nawait System.Threading.Tasks.Task.Delay(1);\nreturn x;",
    "return await System.Threading.Tasks.Task.FromResult(1);",
    "async System.Threading.Tasks.Task<int> F() { return await System.Threading.Tasks.Task.FromResult(2); }\nreturn F().Result;",
    "async System.Collections.Generic.IAsyncEnumerable<int> G() { yield return 1; }\nvar n = 0;\nawait foreach (var i in G()) n += i;\nreturn n;",
  })
  {
    var lines = code.Split('\n');
    var line = Array.FindIndex(lines, text => text.Contains("await ", StringComparison.Ordinal)) + 1;
    var column = lines[line - 1].IndexOf("await ", StringComparison.Ordinal) + 1;
    var error = await FailAsync(code);
    Assert(error.Code == "CIVIL3D.COMPILATION_ERROR", $"await must be a compilation error: {code}");
    Assert(error.Message.StartsWith($"C# compilation failed:\n({line},{column}): error MCP0001: 'await' is not supported.",
      StringComparison.Ordinal), $"unexpected message: {error.Message}");
  }
  Assert(RoslynExecutor.CachedScriptCount == 0, "refused scripts must not be cached");
}

static async Task AwaitIdentifierAllowedAsync()
{
  var result = await RoslynExecutor.ExecuteAsync("int F() { var @await = 3; return @await; }\nreturn F();", Context());
  Assert(Equals(result, 3), $"unexpected result: {result}");
}

static async Task SandboxRefusesBlockedSymbolsAsync()
{
  // Scripts can only name types from assemblies that are loaded, as in Civil 3D.
  foreach (var type in new[]
  {
    typeof(System.Diagnostics.Process), typeof(System.Net.Http.HttpClient), typeof(System.Net.Sockets.TcpClient),
    typeof(System.Net.WebClient), typeof(Microsoft.Win32.Registry), typeof(System.Runtime.Loader.AssemblyLoadContext),
  })
  {
    Assert(type.Assembly.Location.Length > 0, $"{type.FullName} must come from a file");
  }

  var cases = new (string Code, string Name, int Line, string Reason)[]
  {
    ("using System.IO;\nFile.Delete(\"x\");", "System.IO.File.Delete", 2, "Deleting files or folders"),
    ("System.IO.Directory.Delete(\"x\", true);", "System.IO.Directory.Delete", 1, "Deleting files or folders"),
    ("var info = new System.IO.FileInfo(\"x\");\ninfo.Delete();", "System.IO.FileInfo.Delete", 2, "Deleting files or folders"),
    ("using System.Diagnostics;\nvar p = new Process();\nreturn 1;", "System.Diagnostics.Process", 2, "processes"),
    ("System.Diagnostics.Process.Start(\"notepad.exe\");", "System.Diagnostics.Process", 1, "processes"),
    ("using System.Diagnostics;\n\nProcessStartInfo info = new();", "System.Diagnostics.ProcessStartInfo", 3, "processes"),
    ("using P = System.Diagnostics.Process;\nreturn P.GetCurrentProcess().Id;", "System.Diagnostics.Process", 1, "processes"),
    ("return typeof(System.Diagnostics.Process).Name;", "System.Diagnostics.Process", 1, "processes"),
    ("var client = new System.Net.Http.HttpClient();", "System.Net.Http.HttpClient", 1, "HTTP"),
    ("var client = new System.Net.WebClient();", "System.Net.WebClient", 1, "HTTP"),
    ("using System.Net.Sockets;\nvar client = new TcpClient();", "System.Net.Sockets.TcpClient", 2, "Socket"),
    ("System.Reflection.Assembly.LoadFrom(\"x.dll\");", "System.Reflection.Assembly.LoadFrom", 1, "Loading assemblies"),
    ("Environment.Exit(0);", "System.Environment.Exit", 1, "Ending the Civil 3D process"),
    ("return Microsoft.Win32.Registry.CurrentUser.Name;", "Microsoft.Win32.Registry", 1, "Registry"),
    ("AppDomain.CreateDomain(\"x\");", "System.AppDomain.CreateDomain", 1, "AppDomains"),
    ("using System.Runtime.InteropServices;\n[DllImport(\"user32.dll\")] static extern bool MessageBeep(uint type);\nreturn 1;",
      "System.Runtime.InteropServices.DllImportAttribute", 2, "native code"),
    ("return System.Runtime.InteropServices.Marshal.SizeOf<int>();", "System.Runtime.InteropServices.Marshal", 1, "native code"),
    // Inside a loop the script is compiled with a checkpoint; the line is still the caller's.
    ("for (var i = 0; i < 1; i++)\n{\n  System.IO.File.Delete(\"x\");\n}", "System.IO.File.Delete", 3, "Deleting files or folders"),
  };

  foreach (var (code, name, line, reason) in cases)
  {
    var error = await FailAsync(code);
    Assert(error.Code == "CIVIL3D.SANDBOX_VIOLATION", $"{code}: unexpected code {error.Code}: {error.Message}");
    Assert(error.Message.Contains($"'{name}' at script line {line}.", StringComparison.Ordinal)
      && error.Message.Contains(reason, StringComparison.Ordinal)
      && error.Message.EndsWith("Nothing was run.", StringComparison.Ordinal),
      $"{code}: unexpected message: {error.Message}");
  }
}

static async Task SandboxAllowsLookAlikesAsync()
{
  // Each of these was refused when the guard matched text patterns.
  var result = await RoslynExecutor.ExecuteAsync(
    "class Region { public double StartStation = 5; }\n" +
    "var process = new Region();\n" +
    "var styleRegistry = new List<int>();\n" +
    "styleRegistry.Add(1);\n" +
    "// Process.Start(\"x\") and System.Net.Http are only mentioned here\n" +
    "var note = \"System.IO.File.Delete, Environment.Exit, AppDomain.CreateDomain\";\n" +
    "return process.StartStation + styleRegistry.Count + (note.Length > 0 ? 0 : 1);",
    Context());
  Assert(Equals(result, 6.0), $"unexpected result: {result}");

  // Neighbours of blocked names that scripts legitimately use.
  foreach (var code in new[]
  {
    "using System.Diagnostics;\nvar watch = Stopwatch.StartNew();\nreturn watch.ElapsedTicks >= 0;",
    "using System.IO;\nreturn File.Exists(Path.Combine(Path.GetTempPath(), \"no-such-file\")) == false;",
    "using System.Runtime.InteropServices;\ntry { return true; } catch (COMException) { return false; }",
    "return Environment.NewLine.Length > 0 && typeof(string).Assembly.GetName().Name != null;",
    "using System.Net;\nreturn IPAddress.Loopback.ToString() == \"127.0.0.1\";",
  })
  {
    Assert(Equals(await RoslynExecutor.ExecuteAsync(code, Context()), true), $"must run: {code}");
  }
}

static async Task SandboxRefusalRunsNothingAsync()
{
  RoslynExecutor.ClearCache();
  var context = Context();
  const string code = "Value = 99;\nSystem.IO.File.Delete(\"civil3d-mcp-no-such-file\");\nreturn Value;";
  for (var attempt = 0; attempt < 2; attempt++)
  {
    try
    {
      await RoslynExecutor.ExecuteAsync(code, context);
      throw new InvalidOperationException("the script was expected to be refused");
    }
    catch (JsonRpcDispatchException error)
    {
      Assert(error.Code == "CIVIL3D.SANDBOX_VIOLATION", $"unexpected code: {error.Code}");
    }
  }
  Assert(context.Value == 41, "no statement of a refused script may run");
  Assert(RoslynExecutor.CachedScriptCount == 0, "a refused script must not be cached");

  // An empty script is still refused before anything is compiled.
  try
  {
    await RoslynExecutor.ExecuteAsync("  ", context);
    throw new InvalidOperationException("empty code was expected to be refused");
  }
  catch (JsonRpcDispatchException error)
  {
    Assert(error.Code == "CIVIL3D.INVALID_INPUT", $"unexpected code: {error.Code}");
  }
}

static async Task<JsonRpcDispatchException> FailQueryAsync(string code, ScriptContext context)
{
  try
  {
    await RoslynExecutor.ExecuteAsync(code, context, null, readOnly: true);
  }
  catch (JsonRpcDispatchException error)
  {
    return error;
  }
  throw new InvalidOperationException($"the query was expected to be refused: {code}");
}

static async Task QueryRefusesSectionSourcesAsync()
{
  RoslynExecutor.ClearCache();
  var context = Context();
  const string code =
    "Value = 99;\n" +
    "var group = new SampleLineGroup();\n" +
    "return group.GetSectionSources().Count;";

  // Refused before anything runs, also when the text is not cached yet.
  var error = await FailQueryAsync(code, context);
  Assert(error.Code == "CIVIL3D.SANDBOX_VIOLATION", $"unexpected code: {error.Code}");
  Assert(error.Message.StartsWith("Script blocked in civil3d_query: ", StringComparison.Ordinal)
    && error.Message.Contains("'Autodesk.Civil.DatabaseServices.SampleLineGroup.GetSectionSources' at script line 3.", StringComparison.Ordinal)
    && error.Message.Contains("civil3d_execute", StringComparison.Ordinal)
    && error.Message.Contains("preview: true", StringComparison.Ordinal)
    && error.Message.EndsWith("Nothing was run.", StringComparison.Ordinal),
    $"unexpected message: {error.Message}");
  Assert(context.Value == 41, "no statement of a refused query may run");

  // The same text as a write runs, and is cached.
  Assert(Equals(await RoslynExecutor.ExecuteAsync(code, context), 2), "a write may read section sources");
  Assert(context.Value == 99, "the write ran");
  Assert(RoslynExecutor.CachedScriptCount == 1, "the write was cached");

  // A cached script is still checked when it comes back as a query.
  context.Value = 41;
  error = await FailQueryAsync(code, context);
  Assert(error.Code == "CIVIL3D.SANDBOX_VIOLATION", $"cached query: unexpected code {error.Code}");
  Assert(context.Value == 41, "a cached refused query runs nothing");

  // A method group, without a call, is refused too.
  error = await FailQueryAsync(
    "Func<List<string>> read = new SampleLineGroup().GetSectionSources;\nreturn read().Count;", context);
  Assert(error.Code == "CIVIL3D.SANDBOX_VIOLATION", $"method group: unexpected code {error.Code}");

  // A compile error is still reported as a compile error.
  error = await FailQueryAsync("return new SampleLineGroup().GetSectionSources().Count + missingName;", context);
  Assert(error.Code == "CIVIL3D.COMPILATION_ERROR", $"compile error: unexpected code {error.Code}");
}

// Reads that ended Civil 3D: one in a query, one of a profile in any call, and the same by the object's id.
static async Task FatalReadsRefusedAsync()
{
  var context = Context();
  var error = await FailQueryAsync("Value = 99;\nreturn new Autodesk.Civil.DatabaseServices.Point().IsHidden;", context);
  Assert(error.Message.StartsWith("Script blocked in civil3d_query: Point.IsHidden", StringComparison.Ordinal)
    && error.Message.Contains("at script line 2.", StringComparison.Ordinal), $"unexpected message: {error.Message}");
  Assert(Equals(await RoslynExecutor.ExecuteAsync("return new Autodesk.Civil.DatabaseServices.Point().IsHidden;", Context()), true), "a write may read it");

  foreach (var code in new[]
  {
    "Value = 99;\nreturn new Profile().IsEditable;",
    "Value = 99;\nreturn ((Feature)new Profile()).IsEditable;",
    "Value = 99;\nProfile profile = new();\nreturn profile?.IsEditable;",
    "Value = 99;\nreturn new Profile() is { IsEditable: true };",
    "Value = 99;\nreturn new[] { new Profile() }.Count(item => item.IsEditable);",
    // By its id every kind of object looks the same, also under the name of another kind.
    "Value = 99;\nreturn Feature.IsEditableFeature(new ObjectId());",
    "Value = 99;\nreturn Surveyed.IsEditableFeature(new ObjectId());",
    "Value = 99;\nFunc<ObjectId, bool> ask = Feature.IsEditableFeature;\nreturn ask(new ObjectId());",
  })
  {
    error = await FailQueryAsync(code, context);
    Assert(error.Code == "CIVIL3D.SANDBOX_VIOLATION" && error.Message.Contains("IsReferenceObject", StringComparison.Ordinal), $"{code}: {error.Code} {error.Message}");
    try
    {
      await RoslynExecutor.ExecuteAsync(code, context);
      throw new InvalidOperationException($"the write was expected to be refused: {code}");
    }
    catch (JsonRpcDispatchException refused)
    {
      Assert(refused.Code == "CIVIL3D.SANDBOX_VIOLATION", $"{code} as a write: {refused.Code}");
    }
  }
  Assert(context.Value == 41, "no statement of a refused script may run");

  // Another kind of object has the same property, and may have it read.
  Assert(Equals(await RoslynExecutor.ExecuteAsync("var item = new Surveyed();\nreturn item.IsEditable && new Surveyed() is { IsEditable: true };", Context(), null, readOnly: true), true),
    "the property of another object is allowed");
}

// It ended Civil 3D in every try, also in a drawing without pay items, so no kind of call may start it.
static async Task QuantityReportRefusedAsync()
{
  var context = Context();
  foreach (var code in new[]
  {
    "Value = 99;\nQTOUtility.GenerateXMLReport(\"report.xml\");",
    "Value = 99;\nAction<string> report = QTOUtility.GenerateXMLReport;\nreport(\"report.xml\");",
  })
  {
    foreach (var readOnly in new[] { true, false })
    {
      try
      {
        await RoslynExecutor.ExecuteAsync(code, context, null, readOnly: readOnly);
      }
      catch (JsonRpcDispatchException refused)
      {
        Assert(refused.Code == "CIVIL3D.SANDBOX_VIOLATION" && refused.Message.Contains("material_quantity_report", StringComparison.Ordinal),
          $"{code}: {refused.Code} {refused.Message}");
        continue;
      }
      throw new InvalidOperationException($"it was expected to be refused, readOnly {readOnly}: {code}");
    }
  }
  Assert(context.Value == 41, "no statement of a refused script may run");
  Assert(Equals(await RoslynExecutor.ExecuteAsync("return QTOUtility.Other();", Context(), null, readOnly: true), 7),
    "the other members of the class are allowed");
}

// Walking over the triangles of a surface without any ended Civil 3D; asking for their number did not.
static async Task UnaskedTrianglesRefusedAsync()
{
  var context = Context();
  foreach (var (code, line) in new[]
  {
    ("var n = 0;\nforeach (TinSurfaceTriangle item in new TinSurface().GetTriangles(false)) n++;\nreturn n;", 2),
    ("Value = 99;\nvar n = 0;\nforeach (TinSurfaceTriangle item in new TinSurface().Triangles) n++;\nreturn n;", 3),
    ("Value = 99;\nreturn new TinVolumeSurface().GetTriangles(true).Cast<TinSurfaceTriangle>().Count();", 2),
    ("Value = 99;\nvar surface = new TinSurface();\nreturn new[] { 1 }.Count() > 0 && surface.Triangles.OfType<object>().Any();", 3),
  })
  {
    var error = await FailQueryAsync(code, context);
    Assert(error.Code == "CIVIL3D.SANDBOX_VIOLATION" && error.Message.Contains("triangles.Count is greater than 0", StringComparison.Ordinal)
      && error.Message.Contains($"at script line {line}.", StringComparison.Ordinal), $"{code}: {error.Code} {error.Message}");
  }
  Assert(context.Value == 41, "no statement of a refused script may run");

  foreach (var code in new[]
  {
    "var list = new TinSurface().GetTriangles(false);\nvar n = 0;\nif (list.Count > 0) foreach (TinSurfaceTriangle item in list) n++;\nreturn n;",
    "return new TinSurface().Triangles.Count;",
    "var surface = new TinSurface();\ntry { surface.GetGeneralProperties(); } catch (InvalidOperationException) { return 0; }\nreturn surface.Triangles.Cast<object>().Count();",
    // A point of a surface has the triangles around it, so it is not of an empty one.
    "return new TinSurfaceVertex().Triangles.Cast<object>().Count();",
    "var note = \"surface.GetTriangles(false)\";\nreturn note.Length > 0 ? 0 : 1;",
  })
  {
    Assert(Equals(await RoslynExecutor.ExecuteAsync(code, Context(), null, readOnly: true), 0), $"allowed: {code}");
  }
}

static async Task QueryGuardAllowsLookAlikesAsync()
{
  var result = await RoslynExecutor.ExecuteAsync(
    "class Report { public int GetSectionSources() => 3; }\n" +
    "// SampleLineGroup.GetSectionSources() is only mentioned here\n" +
    "var note = \"group.GetSectionSources()\";\n" +
    "return new Report().GetSectionSources() + (note.Length > 0 ? 0 : 1);",
    Context(), null, readOnly: true);
  Assert(Equals(result, 3), $"unexpected result: {result}");
}

static async Task WriteGuardAsync()
{
  RoslynExecutor.ClearCache();
  static async Task<string?> RefusedAsync(string code, ScriptContext context, bool readOnly, bool preview, List<ApiNote>? notes = null)
  {
    try
    {
      await RoslynExecutor.ExecuteAsync(code, context, null, readOnly: readOnly, apiNotes: notes, preview: preview);
      return null;
    }
    catch (JsonRpcDispatchException error)
    {
      Assert(error.Code == "CIVIL3D.SANDBOX_VIOLATION", $"unexpected code {error.Code}: {error.Message}");
      Assert(error.Message.EndsWith("Nothing was run.", StringComparison.Ordinal), $"unexpected message: {error.Message}");
      return error.Message;
    }
  }
  static string Change(string mode) =>
    $"Value = 99;\nvar profile = Transaction.GetProfile(OpenMode.{mode});\nprofile.PVIs.AddPVI(10, 100);\nreturn profile.PVIs.Count;";
  const string member = "'Autodesk.Civil.DatabaseServices.ProfilePVICollection.AddPVI' at script line 3";

  // Opened for write: a write and a preview run it, a query does not, cached or not.
  var context = Context();
  Assert(await RefusedAsync(Change("ForWrite"), context, readOnly: false, preview: false) is null && context.Value == 99, "the write runs");
  Assert(RoslynExecutor.CachedScriptCount == 1, "the write was cached");
  Assert(await RefusedAsync(Change("ForWrite"), context, readOnly: false, preview: true) is null, "the preview runs");
  context.Value = 41;
  var query = await RefusedAsync(Change("ForWrite"), context, readOnly: true, preview: false);
  Assert(query is not null && query.StartsWith("Script blocked in civil3d_query: " + member, StringComparison.Ordinal)
    && query.Contains("civil3d_execute", StringComparison.Ordinal), $"unexpected message: {query}");

  // Opened for read: refused in every kind of call, and nothing runs.
  foreach (var (readOnly, preview) in new[] { (true, false), (false, true), (false, false) })
  {
    var message = await RefusedAsync(Change("ForRead"), context, readOnly, preview);
    Assert(message is not null && message.Contains(member, StringComparison.Ordinal), $"unexpected message: {message}");
    Assert(readOnly || message!.Contains("OpenMode.ForWrite", StringComparison.Ordinal), $"the fix is missing: {message}");
  }
  Assert(context.Value == 41, "no statement of a refused script may run");

  // A mode the check cannot follow: a preview runs with a note, a write without one.
  var unclear = "var mode = Value > 0 ? OpenMode.ForWrite : OpenMode.ForRead;\nvar p = Transaction.GetProfile(mode);\np.PVIs.AddPVI(1, 2);\nreturn 1;";
  var notes = new List<ApiNote>();
  Assert(await RefusedAsync(unclear, context, readOnly: false, preview: true, notes) is null, "an unclear mode is not refused");
  Assert(notes.Count == 1 && notes[0].Id == "preview-open-mode" && notes[0].Line == 3, "the preview carries the note");
  notes.Clear();
  Assert(await RefusedAsync(unclear, context, readOnly: false, preview: false, notes) is null && notes.Count == 0, "a write has no such note");

  // The call's own transaction is never the script's to commit.
  foreach (var readOnly in new[] { true, false })
  {
    var message = await RefusedAsync("var tr = Transaction;\ntr.Commit();\nreturn 1;", context, readOnly, preview: false);
    Assert(message is not null && message.Contains("ScriptContext.Commit' at script line 2 commits", StringComparison.Ordinal), $"unexpected message: {message}");
  }
}

static async Task OptimizedScriptsAsync()
{
  RoslynExecutor.ClearCache();
  Assert(Equals(await RoslynExecutor.ExecuteAsync(
    "class Probe { }\nreturn typeof(Probe).Assembly.GetCustomAttributes(false)" +
    ".OfType<System.Diagnostics.DebuggableAttribute>().Any(mark => mark.IsJITOptimizerDisabled);", Context()), false),
    "the script assembly must not ask the runtime for unoptimized code");
  try
  {
    await RoslynExecutor.ExecuteAsync(
      "var sum = 0;\nfor (var i = 3; i >= 0; i--)\n{\n  var rest = i;\n  sum += 12 / rest;\n}\nreturn sum;", Context());
    throw new InvalidOperationException("the script was expected to fail");
  }
  catch (JsonRpcDispatchException error)
  {
    Assert(error.Message.Contains("DivideByZeroException at script line 5", StringComparison.Ordinal), $"unexpected message: {error.Message}");
  }
}

static async Task<(object? Result, List<ApiNote> Notes)> RunWithNotesAsync(string code, bool readOnly = false)
{
  var notes = new List<ApiNote>();
  var result = await RoslynExecutor.ExecuteAsync(code, Context(), null, readOnly: readOnly, apiNotes: notes);
  return (result, notes);
}

static async Task ApiNotesFoundAsync()
{
  RoslynExecutor.ClearCache();
  const string volumes =
    "var surface = new TinVolumeSurface();\n" +
    "var first = surface.GetBoundedVolumes(null);\n" +
    "return first + surface.GetBoundedVolumes(null);";
  var (result, notes) = await RunWithNotesAsync(volumes, readOnly: true);
  Assert(Equals(result, 3.0), $"a noted member still runs, got {result}");
  Assert(notes.Count == 1, $"one note per note id, got {notes.Count}");
  Assert(notes[0].Id == "bounded-volumes-raw" && notes[0].Line == 2 && notes[0].Source == "live"
    && notes[0].Member == "Autodesk.Civil.DatabaseServices.Surface.GetBoundedVolumes"
    && notes[0].Text.Contains("CutFactor", StringComparison.Ordinal),
    $"an inherited member is noted under its declaring type at its first line: {notes[0]}");

  // A cached script gets its notes again.
  (_, notes) = await RunWithNotesAsync(volumes, readOnly: true);
  Assert(notes.Count == 1 && RoslynExecutor.CachedScriptCount == 1, "a cached script is noted as well");

  // A property, and extension methods called on their receiver.
  (_, notes) = await RunWithNotesAsync(
    "var count = new AppliedSubassembly().Parameters.Length;\n" +
    "var documents = new DocumentCollection();\n" +
    "documents.Open(\"a.dwg\");\n" +
    "documents.Add(\"b.dwt\");\n" +
    "new Document().SendStringToExecute(\"QSAVE \", false, false, false);\n" +
    "return count;");
  var ids = notes.Select(note => note.Id).ToArray();
  Assert(ids.SequenceEqual(new[] { "applied-parameters-override", "document-switch", "send-string-after-call" }),
    $"notes in reading order, one per id: {string.Join(", ", ids)}");
  Assert(notes[1].Member == "Autodesk.AutoCAD.ApplicationServices.DocumentCollectionExtension.Open" && notes[1].Line == 3,
    $"an extension method is found under its static class: {notes[1]}");

  // A rebuild after a change of a profile in the same script gets a note of its own; either alone does not.
  const string changeProfile = "new Autodesk.Civil.DatabaseServices.Profile().PVIs.AddPVI(0, 100);\n";
  const string rebuild = "new Autodesk.Civil.DatabaseServices.Corridor().Rebuild();\n";
  async Task<string> IdsAsync(string code)
    => string.Join(", ", (await RunWithNotesAsync(code + "return 1;")).Notes.Select(note => $"{note.Id}@{note.Line}"));
  ids = [await IdsAsync(changeProfile), await IdsAsync(rebuild), await IdsAsync(changeProfile + rebuild)];
  Assert(ids.SequenceEqual(new[]
    { "", "corridor-rebuild-long@1", "corridor-rebuild-long@2, corridor-rebuild-after-profile-change@2" }),
    $"the note on a profile change comes only with a rebuild: {string.Join(" | ", ids)}");

  // A new corridor asks to be built, unless the script does so.
  const string create = "new Autodesk.Civil.DatabaseServices.CorridorCollection().Add(\"C\");\n";
  ids = [await IdsAsync(create), await IdsAsync(create + rebuild)];
  Assert(ids.SequenceEqual(new[] { "corridor-build-in-same-call@1", "corridor-rebuild-long@2" }),
    $"the note on a new corridor goes away with the rebuild: {string.Join(" | ", ids)}");
}

static async Task ApiNotesSkipLookAlikesAsync()
{
  RoslynExecutor.ClearCache();
  var (result, notes) = await RunWithNotesAsync(
    "class Report { public double GetBoundedVolumes() => 2; public int Parameters => 1; }\n" +
    "// surface.GetBoundedVolumes(null) is only mentioned here\n" +
    "var text = \"AppliedSubassembly.Parameters\";\n" +
    "return new Report().GetBoundedVolumes() + new Report().Parameters + (text.Length > 0 ? 0 : 1);");
  Assert(Equals(result, 3.0) && notes.Count == 0, $"look-alikes are not noted: {notes.Count}");

  var compileFailed = new List<ApiNote>();
  try
  {
    await RoslynExecutor.ExecuteAsync("return new TinVolumeSurface().GetBoundedVolumes(null) + missing;",
      Context(), null, apiNotes: compileFailed);
    throw new InvalidOperationException("the script was expected not to compile");
  }
  catch (JsonRpcDispatchException ex)
  {
    Assert(ex.Code == "CIVIL3D.COMPILATION_ERROR", $"unexpected code {ex.Code}");
  }
  Assert(compileFailed.Count == 0, "a script that does not compile gets its compile errors, not notes");
}

static async Task<string> ResultJsonAsync(string code)
{
  var raw = await RoslynExecutor.ExecuteAsync(code, Context());
  return RoslynExecutor.RunWithScriptCancellation(() => ResultSerializer.Serialize(raw), default)?.ToJsonString() ?? "null";
}

static async Task<JsonRpcDispatchException> ResultFailureAsync(string code)
{
  try
  {
    await ResultJsonAsync(code);
  }
  catch (JsonRpcDispatchException ex)
  {
    return ex;
  }
  throw new InvalidOperationException($"result was expected to fail: {code}");
}

static void AssertJson(string actual, string expected)
  => Assert(System.Text.Json.Nodes.JsonNode.DeepEquals(
      System.Text.Json.Nodes.JsonNode.Parse(actual), System.Text.Json.Nodes.JsonNode.Parse(expected)),
    $"expected {expected} but got {actual}");

static async Task LinqResultsAsync()
{
  AssertJson(await ResultJsonAsync("return new[] { 1, 2, 3 }.Select(x => x * 2);"), "[2,4,6]");
  AssertJson(await ResultJsonAsync("return new { items = Enumerable.Range(0, 4).Where(i => i % 2 == 1) };"), "{\"items\":[1,3]}");
  AssertJson(await ResultJsonAsync("return new HashSet<string> { \"a\" };"), "[\"a\"]");
}

static async Task DateResultsAsync()
{
  AssertJson(await ResultJsonAsync(
    "return new { d = new DateTime(2026, 10, 6, 12, 30, 0, DateTimeKind.Utc), " +
    "o = new DateTimeOffset(2026, 10, 6, 12, 30, 0, TimeSpan.FromHours(2)), " +
    "t = TimeSpan.FromMinutes(90), day = new DateOnly(2026, 10, 6), at = new TimeOnly(8, 5) };"),
    "{\"d\":\"2026-10-06T12:30:00.0000000Z\",\"o\":\"2026-10-06T12:30:00.0000000+02:00\"," +
    "\"t\":\"01:30:00\",\"day\":\"2026-10-06\",\"at\":\"08:05:00.0000000\"}");
}

static async Task TupleResultsAsync()
{
  AssertJson(await ResultJsonAsync("return (1, \"a\", 2.5);"), "[1,\"a\",2.5]");
  AssertJson(await ResultJsonAsync("return new[] { (x: 1, y: 2) }.Select(p => p).ToList();"), "[[1,2]]");
  AssertJson(await ResultJsonAsync("return Tuple.Create(true, 3);"), "[true,3]");
}

static async Task ScriptTypeResultsAsync()
{
  AssertJson(await ResultJsonAsync(
    "class Row { public string Name { get; set; } = \"a\"; public int Count = 2; private int Hidden = 9; }\n" +
    "record Pt(double X, double Y);\n" +
    "return new { row = new Row(), pt = new Pt(1.5, 2), rows = new List<Row> { new Row { Name = \"b\" } } };"),
    "{\"row\":{\"name\":\"a\",\"count\":2},\"pt\":{\"x\":1.5,\"y\":2},\"rows\":[{\"name\":\"b\",\"count\":2}]}");
}

static async Task TruncationAsync()
{
  var json = System.Text.Json.Nodes.JsonNode.Parse(await ResultJsonAsync(
    "return new { items = Enumerable.Range(0, 1500).ToList(), small = new[] { 1, 2 } };"))!.AsObject();
  var items = json["result"]!["items"]!.AsArray();
  Assert(items.Count == ResultSerializer.MaxCollectionItems && (int)items[999]! == 999, "the first items must be kept in order");
  Assert(json["result"]!["small"]!.AsArray().Count == 2, "short lists are untouched");
  AssertJson(json["truncated"]!.ToJsonString(), "[{\"path\":\"$.items\",\"returned\":1000,\"total\":1500}]");
  AssertJson(await ResultJsonAsync("return Enumerable.Range(0, 1000).Count();"), "1000");
}

static async Task EndlessSequenceAsync()
{
  var json = System.Text.Json.Nodes.JsonNode.Parse(await ResultJsonAsync(
    "IEnumerable<int> Forever() { var i = 0; while (true) yield return i++; }\nreturn Forever();"))!.AsObject();
  Assert(json["result"]!.AsArray().Count == ResultSerializer.MaxCollectionItems, "an endless sequence must stop at the limit");
  AssertJson(json["truncated"]!.ToJsonString(), "[{\"path\":\"$\",\"returned\":1000,\"total\":null}]");
}

static async Task FailingSequenceAsync()
{
  var error = await ResultFailureAsync("return new { values = new[] { 1, 0 }.Select(x => 10 / x) };");
  Assert(error.Code == "CIVIL3D.RESULT_SERIALIZATION_FAILED", $"unexpected code: {error.Code}");
  Assert(error.Message.StartsWith("Enumerating the result at $.values failed: System.DivideByZeroException:", StringComparison.Ordinal),
    $"unexpected message: {error.Message}");
}

static async Task RunawayLazyResultAsync()
{
  var previous = RoslynExecutor.Timeout;
  RoslynExecutor.Timeout = TimeSpan.FromMilliseconds(200);
  try
  {
    var watch = System.Diagnostics.Stopwatch.StartNew();
    var error = await ResultFailureAsync("return Enumerable.Range(0, 1).Select(i => { while (true) { } return i; });")
      .WaitAsync(TimeSpan.FromSeconds(10));
    Assert(error.Code == "CIVIL3D.TIMEOUT", $"unexpected code: {error.Code}");
    Assert(watch.Elapsed < TimeSpan.FromSeconds(5), "the lazy loop must stop promptly");
    Assert(ScriptCancellation.Token == default, "the checkpoint token must be reset after serialization");
  }
  finally
  {
    RoslynExecutor.Timeout = previous;
  }
}

static async Task UnsupportedResultsAsync()
{
  Assert((await ResultFailureAsync("return new Autodesk.AutoCAD.DatabaseServices.DBObject();")).Code == "CIVIL3D.RESULT_SERIALIZATION_FAILED",
    "DBObject must stay refused");
  AssertJson(await ResultJsonAsync("return new { ok = 1.5, bad = double.NaN, list = new[] { 1.0, double.PositiveInfinity } };"),
    "{\"result\":{\"ok\":1.5,\"bad\":null,\"list\":[1,null]},\"nonFinite\":{\"count\":2,\"paths\":[\"$.bad\",\"$.list[1]\"]}}");
  Assert((await ResultFailureAsync("return new { list = new[] { new Autodesk.AutoCAD.DatabaseServices.DBObject() }.Select(x => x) };")).Message
    .Contains("DBObject", StringComparison.Ordinal), "a DBObject inside a lazy result must stay refused");
}

static void Assert(bool condition, string message)
{
  if (!condition) throw new InvalidOperationException(message);
}
