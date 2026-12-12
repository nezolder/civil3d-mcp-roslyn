using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Civil3DMcpPlugin;

internal static partial class PluginCoreTests
{
  private static string PageRequest(object input) => JsonSerializer.Serialize(new
  {
    jsonrpc = "2.0", method = "readResultPage", id = "page", @params = input,
  });

  private static async Task<JsonObject> PageAsync(object input)
  {
    var reply = JsonNode.Parse(await SendAsync(PageRequest(input)).WaitAsync(TimeSpan.FromSeconds(4)))!;
    var result = reply["result"]?.AsObject() ?? throw new Exception(reply["error"]?.ToJsonString());
    Assert(result.ToJsonString().Length <= ResultSerializer.MaxResultCharacters, "snapshot page exceeds reply budget");
    return result;
  }

  private static async Task CompareReadArchives(ResultSource source)
  {
    var beforeTransactions = CurrentDatabase.TransactionManager.StartedCount;
    var baselineGuid = Guid.NewGuid();
    var region = Guid.NewGuid();
    source = source with { Call = "read" };
    (string Ref, string File) Store(ResultSource call, bool fixedGrade, char scope = 'B', string format = "road-section-v3")
    {
      var rows = Enumerable.Range(0, 100).Select(i =>
      {
        var correct = fixedGrade || i is < 57 or > 59;
        var station = (10 * i).ToString(CultureInfo.InvariantCulture);
        return new
        {
          requestIndex = i, requestedKey = station, stationKey = station, side = "right",
          status = correct ? "within" : "outside", rebuildEnabled = true, regionGuids = new[] { region },
          assemblyHandle = "10", subassembly = "21", direct = true,
          exact = new[] { "0", "100", "3", correct ? "99.925" : "99.976", "3", correct ? "-2.5" : "-0.8",
            station, "0", station, "-3" },
          sectionScope = i != 0 ? null : new
          {
            format, scopeKey = new string(scope, 64), corridorHandle = "A", referenceUnavailable = false,
            baselineGuid, units = "Meters", innerCode = "Crown", outerCode = "ETW", side = "right",
            corridorOutOfDate = false, referenceStale = (bool?)null, requests = 100, startIndex = 0, endExclusive = 100,
          }
        };
      });
      var archive = ResultFiles.SaveTable("road-section", rows, true, DateTime.Now, call, compact: true);
      return ((string)archive["resultRef"]!, (string)archive["file"]!);
    }

    var first = Store(source, false);
    var compareTo = first.Ref;
    var resultRef = Store(source with { Storage = "saved" }, true).Ref;
    var page = await PageAsync(new { resultRef, compareTo, limit = 2 });
    var summary = page["snapshot"]!["comparison"]!;
    Assert((int?)summary["reviewed"] == 100 && (int?)summary["changed"] == 3 && (int?)summary["nowWithin"] == 3 &&
      (int?)summary["movedInPlan"] == 0 && (double?)summary["maxPlanShift"] == 0 &&
      (int?)page["nextOffset"] == 59 && (string?)page["rows"]?[0]?["stationKey"] == "570" &&
      (string?)page["snapshot"]?["after"]?["storage"] == "saved", "summary scans both archives past the first detail page");
    var rest = await PageAsync(new { resultRef, compareTo, offset = 59, select = new[] { "stationKey", "delta.slopePoints" } });
    Assert((int?)rest["returned"] == 1 && (string?)rest["rows"]?[0]?[0] == "590"
      && Math.Abs((double)rest["rows"]![0]![1]! + 1.7) < 1e-10 && rest["nextOffset"] == null, "signed delta and resume");
    var controls = await PageAsync(new { resultRef, compareTo, where = new { changed = false }, offset = 57, limit = 1 });
    Assert((string?)controls["rows"]?[0]?["stationKey"] == "600", "request the unchanged neighbour");
    foreach (var other in new[]
    {
      first.Ref, Store(source with { DatabaseFilename = "Other.dwg" }, true).Ref,
      Store(source with { FingerprintGuid = Guid.NewGuid().ToString("D") }, true).Ref,
      Store(source with { Call = "preview" }, true).Ref, Store(source, true, 'C').Ref
    })
      AssertError(await SendAsync(PageRequest(new { resultRef = other, compareTo })), "CIVIL3D.INVALID_INPUT");
    var legacy = Store(source, true, format: "road-section-v2").Ref;
    var newer = Store(source, true).Ref;
    foreach (var request in new[] {
      PageRequest(new { resultRef = legacy, compareTo }),
      PageRequest(new { resultRef = newer, compareTo = legacy }),
    })
    {
      var response = await SendAsync(request);
      AssertError(response, "CIVIL3D.INVALID_INPUT");
      Assert(JsonNode.Parse(response)!["error"]!["message"]!.GetValue<string>().Contains(
        "Capture both road_section measurements", StringComparison.Ordinal), "legacy archive suggests a fresh pair");
    }
    AssertError(await SendAsync(PageRequest(new { resultRef, compareTo, distanceTolerance = -1 })), "CIVIL3D.INVALID_INPUT");
    AssertError(await SendAsync(PageRequest(new { resultRef, slopeTolerancePoints = 1 })), "CIVIL3D.INVALID_INPUT");
    AssertError(await SendAsync(PageRequest(new { resultRef, compareTo, collection = "rows" })), "CIVIL3D.INVALID_INPUT");
    File.AppendAllText(first.File, " ");
    AssertError(await SendAsync(PageRequest(new { resultRef, compareTo })), "CIVIL3D.RESULT_UNAVAILABLE");
    Assert(CurrentDatabase.TransactionManager.StartedCount == beforeTransactions, "comparing files cannot dispatch to Civil");
  }

  private static async Task ResultPagesAsync()
  {
    ResetEnvironment();
    var folder = Path.Combine(Path.GetTempPath(), "civil3d-mcp-pages-" + Guid.NewGuid().ToString("N"));
    var previous = Environment.GetEnvironmentVariable(ResultFiles.DirectoryEnvironmentVariable);
    Environment.SetEnvironmentVariable(ResultFiles.DirectoryEnvironmentVariable, folder);
    try
    {
      RoslynExecutor.Handler = (_, context) => Task.FromResult<object?>(new
      {
        table = context.SaveTable("terrain", Enumerable.Range(0, 320).Select(i => new
        {
          stationKey = (i / 10.0).ToString("R", CultureInfo.InvariantCulture),
          side = i % 2 == 0 ? "right" : "left",
          point = new { z = i * 0.125 }, codes = new[] { "Top", i % 3 == 0 ? "ETW" : "Crown" },
        })),
        rows = Enumerable.Range(0, 2500).Select(i => new object[] { i, i == 2498 ? double.NaN : -i }).ToList(),
        columns = new[] { "station", "slope" },
        extra = Enumerable.Range(0, 5).ToArray(),
      });
      var original = JsonNode.Parse(await SendAsync(CreateRequest("pages", readOnly: true, resultFiles: true)))!["result"]!;
      var table = original["result"]!["table"]!;
      var resultRef = table["resultRef"]!.GetValue<string>();
      var reference = original["fullResult"]!["resultRef"]!.GetValue<string>();
      Assert(reference != resultRef && resultRef.StartsWith(PluginRuntime.InstanceId + ".", StringComparison.Ordinal)
        && table["expiresAtUtc"] != null, "each registered file has its own expiring session reference");
      var before = CurrentDatabase.TransactionManager.StartedCount;
      var indices = new List<int>();
      int? offset = 0;
      do
      {
        var result = await PageAsync(new
        {
          resultRef, offset, limit = 7, select = new[] { "stationKey", "point.z" },
          where = new { stationKey = new { min = 5.2, max = 26.4 }, side = "right", codes = "ETW" },
        });
        Assert(result["totalRows"]!.GetValue<int>() == 320 && result["snapshot"]!["call"]!.GetValue<string>() == "read"
          && result["snapshot"]!["storage"]!.GetValue<string>() == "active"
          && result["snapshot"]!["databaseFilename"]!.GetValue<string>() == ActualPath
          && !result["snapshot"]!["truncated"]!.GetValue<bool>(), "page includes the original drawing and evidence");
        var rows = result["rows"]!.AsArray();
        for (var i = 0; i < rows.Count; i++)
        {
          int index = result["indices"]![i]!.GetValue<int>();
          indices.Add(index);
          Assert(rows[i]![0]!.GetValue<string>() == (index / 10.0).ToString("R", CultureInfo.InvariantCulture)
            && rows[i]![1]!.GetValue<double>() == index * 0.125, "projected columns still refer to the same row");
        }
        var next = result["nextOffset"]?.GetValue<int>();
        Assert(next == null || next > offset, "original row positions progress even on sparse filters");
        offset = next;
      } while (offset != null);
      Assert(indices.SequenceEqual(Enumerable.Range(52, 213).Where(i => i % 6 == 0)),
        "no skipped or repeated rows across filtered pages");

      var last = await PageAsync(new { resultRef = reference, offset = 2498, select = new[] { "slope", "station" } });
      Assert(last["rows"]![0]![0] == null && (int?)last["rows"]![1]![0] == -2499 && (int?)last["rows"]![1]![1] == 2499
        && (int?)last["snapshot"]!["nonFinite"] == 1 && last["nextOffset"] == null, "names from array headers beyond the inline cut");
      var list = await PageAsync(new { resultRef = reference, collection = "extra", offset = 4 });
      Assert((int?)list["rows"]![0] == 4 && list["columns"] == null, "another top-level collection has its own shape");
      var missing = await PageAsync(new { resultRef, @where = new { absent = (string?)null } });
      Assert((int?)missing["missingFilterRows"] == 320 && (int?)missing["returned"] == 0, "missing is not null");
      var missingSecond = await PageAsync(new { resultRef, @where = new { side = "left", absent = false } });
      Assert((int?)missingSecond["missingFilterRows"] == 320, "missing rows do not depend on filter order");
      AssertError(await SendAsync(PageRequest(new { resultRef, file = table["file"]!.GetValue<string>() })), "CIVIL3D.INVALID_INPUT");
      AssertError(await SendAsync(PageRequest(new { resultRef = table["file"]!.GetValue<string>() })), "CIVIL3D.INVALID_INPUT");
      AssertError(await SendAsync(PageRequest(new { resultRef, limit = 201 })), "CIVIL3D.INVALID_INPUT");
      AssertError(await SendAsync(PageRequest(new { resultRef, collection = "rows" })), "CIVIL3D.INVALID_INPUT");
      AssertError(await SendAsync(PageRequest(new { resultRef, where = new { station = new { min = 10, max = 0 } } })), "CIVIL3D.INVALID_INPUT");
      AssertError(await SendAsync(PageRequest(new { resultRef = Guid.NewGuid().ToString("N") + reference[32..] })), "CIVIL3D.RESULT_UNAVAILABLE");
      Assert(CurrentDatabase.TransactionManager.StartedCount == before && RoslynExecutor.CallCount == 1,
        "reading pages never starts a transaction or another script");

      var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
      RoslynExecutor.Handler = async (_, _) => { await release.Task; return "still waiting"; };
      var holder = Task.Run(() => SendAsync(CreateRequest("hold", readOnly: true)));
      try
      {
        await WaitUntilAsync(() => RoslynExecutor.CallCount == 2);
        var page = await PageAsync(new { resultRef, offset = 319, limit = 1 });
        Assert((int?)page["returned"] == 1 && PluginRuntime.GetStatus().QueueDepth == 0,
          "paging proceeds while a Civil command is busy");
      }
      finally { release.TrySetResult(); await holder; }

      var source = new ResultSource(PluginRuntime.InstanceId, ActualPath, ActualFingerprint.ToString("B"),
        "active", "preview", null);
      await CompareReadArchives(source);
      string Store(IEnumerable<object> data)
      {
        var summary = ResultFiles.SaveTable("size", data, true, DateTime.Now, source);
        return (string)summary["resultRef"]!;
      }
      var large = Store(Enumerable.Range(0, 7).Select(i => new { i, note = new string('a', 13000) }));
      var dotted = Store(new object[] { new Dictionary<string, object> {
        ["a.b"] = 1, ["a"] = new { b = 2 }, ["fields"] = new Dictionary<string, object> { ["K.1"] = new[] { 3, 4 } }
      } });
      var keys = await PageAsync(new { resultRef = dotted, select = new[] { "[a.b]", "a.b", "fields.[K.1].1" },
        where = new Dictionary<string, object> { ["fields.[K.1]"] = 4, ["[a.b]"] = 1 } });
      Assert(keys["rows"]?.ToJsonString() == "[[1,2,4]]", "literal dotted keys, nested keys and indices use table header names");
      var part = await PageAsync(new { resultRef = large });
      Assert(part["sizeCut"]!.GetValue<bool>() && (int?)part["nextOffset"] == (int?)part["returned"]
        && part["rows"]![0]!["note"]!.GetValue<string>().Length == 13000 && (string?)part["snapshot"]!["call"] == "preview",
        "shorten the page at a whole row and retain the original kind of call");
      var huge = Store(new object[] { new { key = "a", note = new string('a', 41000) } });
      AssertError(await SendAsync(PageRequest(new { resultRef = huge })), "CIVIL3D.INVALID_INPUT");
      var projected = await PageAsync(new { resultRef = huge, select = new[] { "key", "absent" } });
      Assert((string?)projected["rows"]![0]![0] == "a" && (int?)projected["missingSelectedValues"] == 1,
        "an oversized row remains accessible by column selection");
      var unicode = Store(Enumerable.Range(0, 7).Select(i => new { order = i, data = new { note = new string('ű', 2300) } }));
      var selection = new[] { "order", "data", "data.note" };
      var page1 = await PageAsync(new { resultRef = unicode, select = selection });
      var page2 = await PageAsync(new { resultRef = unicode, select = selection, offset = (int?)page1["nextOffset"] });
      Assert((int?)page1["returned"] == 1 && (int?)page2["rows"]![0]![0] == 1 &&
        (string?)page1["rows"]![0]![1]!["note"] == new string('ű', 2300) &&
        (string?)page2["rows"]![0]![2] == new string('ű', 2300), "escaped overlapping projections preserve complete rows");
      AssertError(await SendAsync(PageRequest(new { resultRef = unicode, select = new[] { "$", "data", "data.note" } })), "CIVIL3D.INVALID_INPUT");
      var partial = Store(new object[] { new { key = 123, values = Enumerable.Range(0, 1500) } });
      Assert((bool?)(await PageAsync(new { resultRef = partial, select = new[] { "key" } }))["snapshot"]!["truncated"] == true,
        "the stored file itself had incomplete rows");
      var compact = ResultFiles.SaveTable("measurements", new[] { new { stationKey = "52", z = 12.5 } },
        true, DateTime.Now, source, compact: true);
      var compactPage = await PageAsync(new { resultRef = compact["resultRef"] });
      Assert(!compact.ContainsKey("sample") && !compact.ContainsKey("summary") && (bool?)compact["complete"] == true
        && (int?)compact["rows"] == 1 && (double?)compactPage["rows"]![0]!["z"] == 12.5
        && ((JsonArray)compact["columns"]!).Count == 2, "compact file retains fields and complete data");
      var cutTable = ResultFiles.SaveTable("measurements", new[] { new { ids = Enumerable.Range(0, 1500) } },
        true, DateTime.Now, source, compact: true);
      Assert((bool?)cutTable["complete"] == false && cutTable.ContainsKey("rowsWithCutLists"), "compact file retains cut evidence");
      var inline = ResultFiles.SaveTable("measurements", new[] { new { stationKey = "52" } },
        false, DateTime.Now, source, compact: true);
      Assert(inline["file"] == null && !inline.ContainsKey("resultRef") && inline.ContainsKey("summary")
        && inline.ContainsKey("items"), "compact does not suppress inline data when files are disabled");

      var path = table["file"]!.GetValue<string>();
      var stamp = File.GetLastWriteTimeUtc(path);
      var text = File.ReadAllText(path);
      File.WriteAllText(path, text.Replace("ETW", "NEW", StringComparison.Ordinal));
      File.SetLastWriteTimeUtc(path, stamp);
      AssertError(await SendAsync(PageRequest(new { resultRef })), "CIVIL3D.RESULT_UNAVAILABLE");
      Assert(File.Exists(path), "a changed file is left alone");
      File.Delete(original["fullResult"]!["file"]!.GetValue<string>());
      AssertError(await SendAsync(PageRequest(new { resultRef = reference })), "CIVIL3D.RESULT_UNAVAILABLE");

      var example = ResultFiles.WriteFullResult(new JsonArray(1, 2), DateTime.Now, out var identity);
      var expired = ResultPages.Register(source, example, identity, null, false, 0,
        DateTimeOffset.UtcNow - ResultPages.Lifetime)!.Reference;
      AssertError(await SendAsync(PageRequest(new { resultRef = expired })), "CIVIL3D.RESULT_UNAVAILABLE");
      for (int i = 0; i < ResultPages.Capacity; i++) ResultPages.Register(source, example, identity, null, false, 0);
      AssertError(await SendAsync(PageRequest(new { resultRef = partial })), "CIVIL3D.RESULT_UNAVAILABLE");
    }
    finally
    {
      Environment.SetEnvironmentVariable(ResultFiles.DirectoryEnvironmentVariable, previous);
      if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
    }
  }
}
