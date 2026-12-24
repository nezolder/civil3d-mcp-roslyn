using System.Text.Json;
using System.Text.Json.Nodes;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace Civil3DMcpPlugin;

internal static class ResultSerializerTests
{
  public static void RunAll()
  {
    var tests = new (string Name, Action Run)[]
    {
      ("null and primitives retain JSON values and an enum returns its name", PrimitiveValues),
      ("doubles are rounded to ten significant digits and keep their whole part", RoundedNumbers),
      ("a result over the character limit is shortened from its largest list", SizeBudgetCutsLists),
      ("a long text and a wide table are shortened when no list is left", SizeBudgetCutsTextAndTables),
      ("existing JsonNode JsonElement and JsonDocument are bounded JSON", ExistingJsonValues),
      ("anonymous dictionary list and nested values retain ordinary shapes", OrdinaryShapes),
      ("all supported Autodesk geometry value types have explicit DTOs", AutodeskGeometryValues),
      ("ObjectId null and valid values have stable explicit shapes", ObjectIdValues),
      ("maximum depth is accepted and excess depth is rejected", DepthLimit),
      ("collections over the item limit keep their first items and report the cut", CollectionLimit),
      ("NaN and Infinity become null and are reported with their paths", NonFiniteValues),
      ("unknown values fail without ToString fallback", UnknownType),
      ("reference cycles fail deterministically", ReferenceCycle),
      ("DBObject values are rejected without reading database paths", DbObjectIsNotReflected),
      ("an image file becomes a numbered reference and its bytes go to the image list", ImageFiles),
      ("image limits and unreadable or foreign files are refused with a reason", ImageLimits),
      ("the plugin's image folder hands out new paths and forgets old files", ImageFolder),
      ("with result files a result that fits keeps exactly its reply shape", ResultFileNotNeeded),
      ("with result files a cut result keeps its reply and the file holds all of it", ResultFileHoldsEverything),
      ("a result file that cannot be written leaves the cut reply and says why", ResultFileWriteFailure),
      ("SaveTable writes one line per row and returns columns sample and summary", SaveTableToFile),
      ("SaveTable without result files writes nothing and returns the rows inline", SaveTableInline),
      ("the result folder forgets old files and keeps its size limit", ResultFolderPruning),
    };

    foreach (var (name, run) in tests)
    {
      run();
      Console.WriteLine($"PASS {name}");
    }
  }

  /// <summary>The first bytes of a PNG file of the given pixel size, padded to a length.</summary>
  internal static byte[] PngBytes(int width, int height, int length)
  {
    var bytes = new byte[Math.Max(length, 33)];
    new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52 }
      .CopyTo(bytes, 0);
    System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(16, 4), width);
    System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(20, 4), height);
    for (var index = 33; index < bytes.Length; index++) bytes[index] = (byte)(index * 31);
    return bytes;
  }

  private static string ImageTestFolder()
  {
    var folder = Path.Combine(Path.GetTempPath(), "civil3d-mcp-image-test-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(folder);
    return folder;
  }

  private static ScriptImage Image(string path) => new(path);

  private static void ImageFiles()
  {
    var folder = ImageTestFolder();
    try
    {
      var png = Path.Combine(folder, "a.png");
      var jpeg = Path.Combine(folder, "b.bin");
      var pngBytes = PngBytes(1024, 768, 2_000);
      var jpegBytes = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4, 5 };
      File.WriteAllBytes(png, pngBytes);
      File.WriteAllBytes(jpeg, jpegBytes);

      var images = new List<ScriptImagePayload>();
      var result = ResultSerializer.Serialize(new
      {
        Name = "Model",
        First = Image(png),
        Rows = new[] { new { Second = Image(jpeg) } },
      }, images)!.AsObject();

      AssertJson(result, """
        {
          "name": "Model",
          "first": { "image": 1, "mimeType": "image/png", "bytes": 2000, "width": 1024, "height": 768 },
          "rows": [ { "second": { "image": 2, "mimeType": "image/jpeg", "bytes": 9 } } ]
        }
        """);
      Assert(images.Count == 2 && images[0].MimeType == "image/png" && images[0].Data.SequenceEqual(pngBytes)
        && images[1].MimeType == "image/jpeg" && images[1].Data.SequenceEqual(jpegBytes),
        "the image list holds the files in the order of their references, by content not by file name");

      // A JPEG's pixel size is read from its frame header, past the segments before it.
      var framed = new byte[]
      {
        0xFF, 0xD8,
        0xFF, 0xE0, 0x00, 0x04, 0x4A, 0x46,
        0xFF, 0xC4, 0x00, 0x03, 0x00,
        0xFF, 0xC0, 0x00, 0x0B, 0x08, 0x05, 0x00, 0x06, 0x40, 0x03, 0, 0, 0, 0,
      };
      Assert(ScriptImages.Inspect(framed) is { MimeType: "image/jpeg", Width: 1600, Height: 1280 },
        "a JPEG reports the width and height of its frame");
      Assert(ScriptImages.Inspect(jpegBytes) is { MimeType: "image/jpeg", Width: null, Height: null },
        "a JPEG without a readable frame header is still a JPEG");

      // A picture near the size limit does not count against the text budget.
      var large = Path.Combine(folder, "large.png");
      File.WriteAllBytes(large, PngBytes(1600, 1280, ScriptImages.MaxImageBytes));
      var largeImages = new List<ScriptImagePayload>();
      var withText = ResultSerializer.Serialize(
        new { Note = new string('n', 1_000), Picture = Image(large) }, largeImages)!.AsObject();
      Assert(!withText.ContainsKey("truncated") && largeImages.Count == 1
        && largeImages[0].Data.Length == ScriptImages.MaxImageBytes,
        "an image at the size limit is accepted and cuts nothing from the text");
    }
    finally
    {
      Directory.Delete(folder, recursive: true);
    }
  }

  private static void ImageLimits()
  {
    var folder = ImageTestFolder();
    try
    {
      var png = Path.Combine(folder, "a.png");
      File.WriteAllBytes(png, PngBytes(10, 10, 100));

      AssertImageError(() => ResultSerializer.Serialize(new { Picture = Image(png) }),
        "only be returned as part of a script result");
      AssertImageError(() => ResultSerializer.Serialize(Image(Path.Combine(folder, "missing.png")), new()),
        "not found");
      AssertImageError(() => ResultSerializer.Serialize(Image("relative.png"), new()), "full path");

      var text = Path.Combine(folder, "text.png");
      File.WriteAllText(text, "this is not a picture, whatever its name says");
      AssertImageError(() => ResultSerializer.Serialize(Image(text), new()), "neither a PNG nor a JPEG");

      var tooLarge = Path.Combine(folder, "large.png");
      File.WriteAllBytes(tooLarge, PngBytes(10, 10, ScriptImages.MaxImageBytes + 1));
      AssertImageError(() => ResultSerializer.Serialize(Image(tooLarge), new()), "the limit is");

      AssertImageError(
        () => ResultSerializer.Serialize(
          Enumerable.Range(0, ScriptImages.MaxImagesPerResult + 1).Select(_ => Image(png)).ToArray(), new()),
        $"at most {ScriptImages.MaxImagesPerResult} images");

      var big = Path.Combine(folder, "big.png");
      File.WriteAllBytes(big, PngBytes(10, 10, ScriptImages.MaxTotalImageBytes / 3 + 1));
      var twoFit = new List<ScriptImagePayload>();
      ResultSerializer.Serialize(new[] { Image(big), Image(big) }, twoFit);
      Assert(twoFit.Count == 2, "images below the total limit are accepted together");
      AssertImageError(
        () => ResultSerializer.Serialize(new[] { Image(big), Image(big), Image(big) }, new()),
        "bytes together");
    }
    finally
    {
      Directory.Delete(folder, recursive: true);
    }
  }

  private static void ImageFolder()
  {
    var folder = ImageTestFolder();
    var previous = Environment.GetEnvironmentVariable(ScriptImages.DirectoryEnvironmentVariable);
    Environment.SetEnvironmentVariable(ScriptImages.DirectoryEnvironmentVariable, folder);
    try
    {
      var now = new DateTime(2026, 11, 14, 12, 0, 0);
      var old = ScriptImages.NewPath(".PNG", now);
      var oldPdf = ScriptImages.NewPath("pdf", now);
      var recent = ScriptImages.NewPath("jpg", now);
      var foreign = Path.Combine(folder, "keep.dwg");
      var unregistered = ScriptImages.NewPath("jpeg", now);
      var existingPdf = Path.Combine(folder, "plans.PDF");
      foreach (var file in new[] { old, oldPdf, recent, foreign, unregistered, existingPdf })
      {
        File.WriteAllText(file, "x");
        File.SetLastWriteTime(file, now - TimeSpan.FromDays(30));
      }
      File.SetLastWriteTime(old, now - ScriptImages.KeepFor - TimeSpan.FromMinutes(1));
      File.SetLastWriteTime(oldPdf, now - TimeSpan.FromDays(3));
      File.SetLastWriteTime(recent, now - TimeSpan.FromHours(1));
      foreach (var file in new[] { old, oldPdf, recent }) ScratchFiles.Remember(file);

      var first = ScriptImages.NewPath("png", now);
      var second = ScriptImages.NewPath(".PDF", now);
      Assert(Path.GetDirectoryName(first) == folder && first.EndsWith(".png", StringComparison.Ordinal)
        && second.EndsWith(".pdf", StringComparison.Ordinal) && first != second
        && Path.GetFileName(first).StartsWith("20261114-120000-", StringComparison.Ordinal),
        "new paths are unique, dated and inside the plugin's image folder");
      Assert(!File.Exists(old) && !File.Exists(oldPdf), "pictures and PDFs older than a day are removed");
      Assert(File.Exists(recent) && File.Exists(foreign), "recent files and files of other kinds are left alone");
      Assert(File.Exists(unregistered) && File.Exists(existingPdf), "an image extension or output name is no claim of ownership");

      foreach (var bad in new[] { "exe", "", "dwg", "png/../x" })
      {
        try
        {
          ScriptImages.NewPath(bad, now);
          throw new InvalidOperationException($"extension '{bad}' was accepted");
        }
        catch (ArgumentException) { }
      }
    }
    finally
    {
      Environment.SetEnvironmentVariable(ScriptImages.DirectoryEnvironmentVariable, previous);
      Directory.Delete(folder, recursive: true);
    }
  }

  private static void AssertImageError(Action action, string expectedText)
  {
    try
    {
      action();
    }
    catch (JsonRpcDispatchException ex) when (ex.Code == "CIVIL3D.RESULT_SERIALIZATION_FAILED")
    {
      Assert(ex.Message.Contains(expectedText, StringComparison.Ordinal),
        $"expected '{expectedText}' in: {ex.Message}");
      return;
    }
    throw new InvalidOperationException($"expected a serialization error containing '{expectedText}'");
  }

  private static void PrimitiveValues()
  {
    AssertJson(ResultSerializer.Serialize(null), "null");
    AssertJson(ResultSerializer.Serialize(new
    {
      Enabled = true,
      Text = "árvíztűrő",
      Letter = 'Z',
      Signed = long.MinValue,
      Unsigned = ulong.MaxValue,
      Ratio = 12.5m,
      Fingerprint = Guid.Parse("11111111-2222-4333-8444-555555555555"),
      Mode = SampleEnum.Two,
    }), """
      {
        "enabled": true,
        "text": "árvíztűrő",
        "letter": "Z",
        "signed": -9223372036854775808,
        "unsigned": 18446744073709551615,
        "ratio": 12.5,
        "fingerprint": "11111111-2222-4333-8444-555555555555",
        "mode": "Two"
      }
      """);

    // Combined flags read as their names; a value without a name stays a number, as text.
    AssertJson(ResultSerializer.Serialize(SampleFlags.Left | SampleFlags.Right), "\"Left, Right\"");
    AssertJson(ResultSerializer.Serialize((SampleEnum)7), "\"7\"");
  }

  private static void RoundedNumbers()
  {
    static string Text(object value) => ResultSerializer.Serialize(value)!.ToJsonString();

    Assert(Text(650123.456789012) == "650123.4568", "a coordinate keeps a tenth of a millimetre");
    Assert(Text(-650123.456789012) == "-650123.4568", "negative values round the same way");
    Assert(Text(0.1 + 0.2) == "0.3", "floating-point noise is removed");
    Assert(Text(99.99999999999997) == "100", "a value just below a whole number becomes it");
    Assert(Text(1.2345678901234567) == "1.23456789", "an angle in radians keeps ten digits");
    Assert(Text(1.0 / 3000.0) == "0.0003333333333", "a small value keeps ten significant digits, not four decimals");
    Assert(Text(12345678901.37) == "12345678901", "the whole part is never rounded");
    Assert(Text(1.2345678901234568e17) == "1.2345678901234568E+17", "a very large number is unchanged");
    Assert(Text(1.2345678901234567e-12) == "1.23456789E-12", "tiny values keep ten digits");
    Assert(Text(0.0) == "0" && Text(12.5) == "12.5" && Text(42.0) == "42", "short numbers are unchanged");
    // Decimals and floats are already as short as the caller wrote them.
    Assert(Text(12.123456789012345m) == "12.123456789012345", "a decimal is left as it is");
    Assert(Text(0.1f) == "0.1", "a float is left as it is");
    Assert(Text(new Point3d(650123.456789012, 237456.123456789, 101.23456789012))
      == "{\"x\":650123.4568,\"y\":237456.1235,\"z\":101.2345679}", "point coordinates are rounded too");
    // A number that must keep every digit is returned as text.
    Assert(Text(1.2345678901234567.ToString("R", System.Globalization.CultureInfo.InvariantCulture))
      == "\"1.2345678901234567\"", "text is never rounded");
  }

  private static void SizeBudgetCutsLists()
  {
    // A result below the limit keeps its plain shape.
    var small = Enumerable.Range(0, 200).Select(index => new { station = index * 20.0, name = $"row {index}" }).ToList();
    Assert(ResultSerializer.Serialize(new { rows = small })!.AsObject()["truncated"] == null,
      "a small result must not be wrapped");

    var rows = Enumerable.Range(0, 900)
      .Select(index => new { station = index * 20.0, elevation = 100 + index * 0.125, name = $"sample line {index}" })
      .ToList();
    var wrapped = ResultSerializer.Serialize(new { drawing = "test", rows })!.AsObject();
    var result = wrapped["result"]!;
    var kept = result["rows"]!.AsArray().Count;
    Assert(result.ToJsonString().Length <= ResultSerializer.MaxResultCharacters, "the result must fit the limit");
    Assert(kept > 500 && kept < 900, $"the list keeps as many rows as fit, got {kept}");
    Assert(result["rows"]![0]!["station"]!.GetValue<double>() == 0
      && result["rows"]![kept - 1]!["name"]!.GetValue<string>() == $"sample line {kept - 1}",
      "the first rows are the ones kept");
    Assert(result["drawing"]!.GetValue<string>() == "test", "values outside the list are untouched");
    AssertJson(wrapped["truncated"],
      $"[{{\"path\":\"$.rows\",\"returned\":{kept},\"total\":900,\"reason\":\"size\"}}]");

    // Cut by the item limit first and by size afterwards: one entry, with the real total.
    var longRows = Enumerable.Range(0, 1500).Select(index => new { text = new string('a', 60), index }).ToList();
    var both = ResultSerializer.Serialize(longRows)!.AsObject();
    var entries = both["truncated"]!.AsArray();
    Assert(entries.Count == 1 && entries[0]!["path"]!.GetValue<string>() == "$"
      && entries[0]!["total"]!.GetValue<int>() == 1500
      && entries[0]!["returned"]!.GetValue<int>() == both["result"]!.AsArray().Count
      && entries[0]!["reason"]!.GetValue<string>() == "size",
      $"unexpected entry: {entries.ToJsonString()}");

    // Lists inside rows that are no longer returned are not reported.
    var nested = Enumerable.Range(0, 12)
      .Select(index => new { index, values = Enumerable.Range(0, 1200).ToList() })
      .ToList();
    var nestedWrapped = ResultSerializer.Serialize(new { rows = nested })!.AsObject();
    var nestedKept = nestedWrapped["result"]!["rows"]!.AsArray().Count;
    var paths = nestedWrapped["truncated"]!.AsArray().Select(entry => entry!["path"]!.GetValue<string>()).ToList();
    Assert(nestedKept >= 1 && nestedKept < 12, $"rows must be cut, kept {nestedKept}");
    Assert(paths.Contains("$.rows") && paths.Count == nestedKept + 1
      && Enumerable.Range(0, nestedKept).All(index => paths.Contains($"$.rows[{index}].values")),
      $"unexpected paths: {string.Join(", ", paths)}");
    Assert(nestedWrapped["result"]!.ToJsonString().Length <= ResultSerializer.MaxResultCharacters,
      "the nested result must fit the limit");

    // More values than the result may hold: lists stop, nothing fails, and the row in progress is whole.
    var wide = Enumerable.Range(0, 400)
      .Select(index => new { index, a = 1, b = 2, c = 3, d = 4, e = 5, f = 6, g = 7, h = 8, i = 9, j = 10, k = 11,
        l = 12, m = 13, n = 14, o = 15, p = 16, q = 17, r = 18, s = 19, t = 20, u = 21, v = 22, w = 23, x = 24,
        y = 25, z = 26, aa = 27, ab = 28 })
      .ToList();
    var wideWrapped = ResultSerializer.Serialize(wide)!.AsObject();
    var wideRows = wideWrapped["result"]!.AsArray();
    Assert(wideRows.Count > 0 && wideRows.Count < 400
      && wideRows[wideRows.Count - 1]!.AsObject().Count == 29,
      $"rows past the value limit are left out and the last kept row is complete; kept {wideRows.Count}");
    AssertJson(wideWrapped["truncated"],
      $"[{{\"path\":\"$\",\"returned\":{wideRows.Count},\"total\":400,\"reason\":\"size\"}}]");

    // One row that is itself too long: its own list is cut next.
    var single = ResultSerializer.Serialize(new[] { new { values = Enumerable.Range(0, 1000).Select(n => new string('b', 50) + n).ToList() } })!
      .AsObject();
    Assert(single["result"]!.AsArray().Count == 1
      && single["truncated"]![0]!["path"]!.GetValue<string>() == "$[0].values",
      $"unexpected cut: {single["truncated"]!.ToJsonString()}");
  }

  private static void SizeBudgetCutsTextAndTables()
  {
    var text = ResultSerializer.Serialize(new { log = new string('x', 100_000), count = 3 })!.AsObject();
    var keptText = text["result"]!["log"]!.GetValue<string>();
    Assert(text["result"]!.ToJsonString().Length <= ResultSerializer.MaxResultCharacters
      && keptText.Length > 30_000 && text["result"]!["count"]!.GetValue<int>() == 3,
      $"the text keeps what fits, got {keptText.Length}");
    AssertJson(text["truncated"],
      $"[{{\"path\":\"$.log\",\"returnedCharacters\":{keptText.Length},\"totalCharacters\":100000,\"reason\":\"size\"}}]");

    // Accented letters take six characters each in the reply; the cut allows for it.
    var accented = ResultSerializer.Serialize(new string('ő', 20_000))!.AsObject();
    Assert(accented["result"]!.ToJsonString().Length <= ResultSerializer.MaxResultCharacters
      && accented["result"]!.GetValue<string>().Length >= ResultSerializer.MinKeptTextCharacters,
      "an escaped text must fit the limit too");

    // A table keyed by name has no list to cut; it loses its last entries, not the record around it.
    var table = Enumerable.Range(0, 900).ToDictionary(index => $"alignment {index:000}", index => (object?)new { length = index * 12.5, layer = "C-ROAD" });
    var keyed = ResultSerializer.Serialize(new { drawing = "test", byName = table })!.AsObject();
    var keptEntries = keyed["result"]!["byName"]!.AsObject().Count;
    Assert(keyed["result"]!["drawing"]!.GetValue<string>() == "test" && keptEntries > 100 && keptEntries < 900,
      $"the table is cut, the record is not; kept {keptEntries}");
    AssertJson(keyed["truncated"],
      $"[{{\"path\":\"$.byName\",\"returned\":{keptEntries},\"total\":900,\"reason\":\"size\"}}]");
  }

  private static void ExistingJsonValues()
  {
    const string json = "{\"items\":[1,{\"ok\":true}],\"name\":\"json\"}";
    AssertJson(ResultSerializer.Serialize(JsonNode.Parse(json)), json);

    using var document = JsonDocument.Parse(json);
    AssertJson(ResultSerializer.Serialize(document), json);
    AssertJson(ResultSerializer.Serialize(document.RootElement), json);
  }

  private static void OrdinaryShapes()
  {
    var value = new
    {
      Title = "nested",
      Payload = new Dictionary<string, object?>
      {
        ["Items"] = new List<object?>
        {
          1,
          new { InnerValue = "ok" },
          null,
        },
      },
    };

    AssertJson(ResultSerializer.Serialize(value), """
      {
        "title": "nested",
        "payload": {
          "Items": [1, { "innerValue": "ok" }, null]
        }
      }
      """);
  }

  private static void AutodeskGeometryValues()
  {
    AssertJson(ResultSerializer.Serialize(new Handle(0x1ABC)), "\"1ABC\"");
    AssertJson(ResultSerializer.Serialize(new Point2d(1.25, -2.5)),
      "{\"x\":1.25,\"y\":-2.5}");
    AssertJson(ResultSerializer.Serialize(new Point3d(1, 2, 3)),
      "{\"x\":1,\"y\":2,\"z\":3}");
    AssertJson(ResultSerializer.Serialize(new Vector2d(-4, 5)),
      "{\"x\":-4,\"y\":5}");
    AssertJson(ResultSerializer.Serialize(new Vector3d(6, -7, 8)),
      "{\"x\":6,\"y\":-7,\"z\":8}");
    // Scales, as BlockReference.ScaleFactors returns them.
    AssertJson(ResultSerializer.Serialize(new { scale = new Scale3d(1, -1, 0.5) }),
      "{\"scale\":{\"x\":1,\"y\":-1,\"z\":0.5}}");
    AssertJson(ResultSerializer.Serialize(new Scale2d(2, 3)), "{\"x\":2,\"y\":3}");
    // Extents, as GeometricExtents and Bounds return them.
    AssertJson(ResultSerializer.Serialize(new Extents2d(new Point2d(1, 2), new Point2d(3.5, 4))),
      "{\"min\":{\"x\":1,\"y\":2},\"max\":{\"x\":3.5,\"y\":4}}");
    AssertJson(ResultSerializer.Serialize(new { box = new Extents3d(new Point3d(1, 2, 3), new Point3d(4, 5, 6)) }),
      "{\"box\":{\"min\":{\"x\":1,\"y\":2,\"z\":3},\"max\":{\"x\":4,\"y\":5,\"z\":6}}}");
  }

  private static void ObjectIdValues()
  {
    AssertJson(ResultSerializer.Serialize(ObjectId.Null), """
      { "isNull": true, "isValid": false, "handle": null }
      """);
    AssertJson(ResultSerializer.Serialize(new ObjectId(new Handle(0x2A))), """
      { "isNull": false, "isValid": true, "handle": "2A" }
      """);
  }

  private static void DepthLimit()
  {
    Assert(ResultSerializer.Serialize(Nest(ResultSerializer.MaxDepth)) != null,
      "value at maximum depth must serialize");
    AssertSerializationError(() => ResultSerializer.Serialize(
      Nest(ResultSerializer.MaxDepth + 1)
    ));
  }

  private static void CollectionLimit()
  {
    var atLimit = Enumerable.Range(0, ResultSerializer.MaxCollectionItems).ToList();
    Assert(ResultSerializer.Serialize(atLimit)?.AsArray().Count == ResultSerializer.MaxCollectionItems,
      "collection at item limit must serialize");

    atLimit.Add(ResultSerializer.MaxCollectionItems);
    var wrapped = ResultSerializer.Serialize(new { items = atLimit })!.AsObject();
    Assert(wrapped["result"]!["items"]!.AsArray().Count == ResultSerializer.MaxCollectionItems,
      "a long collection must keep exactly the item limit");
    AssertJson(wrapped["truncated"], "[{\"path\":\"$.items\",\"returned\":1000,\"total\":1001}]");
  }

  private static void NonFiniteValues()
  {
    // Finite results keep their plain shape: no wrapper, no extra key.
    AssertJson(ResultSerializer.Serialize(new { area = 12.5, point = new Point3d(1, 2, 3) }),
      "{\"area\":12.5,\"point\":{\"x\":1,\"y\":2,\"z\":3}}");

    // One undefined elevation must not discard the rest of a report.
    AssertJson(ResultSerializer.Serialize(new
    {
      name = "EG",
      min = double.NaN,
      rows = new object[]
      {
        new { station = 10.0, elevation = 101.25 },
        new { station = 20.0, elevation = double.PositiveInfinity },
      },
      point = new Point3d(1, 2, double.NaN),
      ratio = float.NegativeInfinity,
    }), """
      {
        "result": {
          "name": "EG",
          "min": null,
          "rows": [
            { "station": 10, "elevation": 101.25 },
            { "station": 20, "elevation": null }
          ],
          "point": { "x": 1, "y": 2, "z": null },
          "ratio": null
        },
        "nonFinite": {
          "count": 4,
          "paths": ["$.min", "$.rows[1].elevation", "$.point.z", "$.ratio"]
        }
      }
      """);

    AssertJson(ResultSerializer.Serialize(double.NaN),
      "{\"result\":null,\"nonFinite\":{\"count\":1,\"paths\":[\"$\"]}}");

    // Every value is counted; only the first paths are listed.
    var many = ResultSerializer.Serialize(Enumerable.Repeat(double.NaN, 50).ToList())!.AsObject();
    Assert(many["nonFinite"]!["count"]!.GetValue<int>() == 50, "all non-finite values must be counted");
    Assert(many["nonFinite"]!["paths"]!.AsArray().Count == ResultSerializer.MaxNonFinitePaths,
      "listed paths must be bounded");
    Assert(many["truncated"] == null, "the truncated key must appear only for a cut list");

    // A cut list and a non-finite value are reported side by side.
    var both = ResultSerializer.Serialize(new
    {
      bad = double.NaN,
      items = Enumerable.Range(0, ResultSerializer.MaxCollectionItems + 1).ToList(),
    })!.AsObject();
    AssertJson(both["truncated"], "[{\"path\":\"$.items\",\"returned\":1000,\"total\":1001}]");
    AssertJson(both["nonFinite"], "{\"count\":1,\"paths\":[\"$.bad\"]}");
  }

  private static void UnknownType()
  {
    var value = new StringDisguise();
    AssertSerializationError(() => ResultSerializer.Serialize(value));
    Assert(value.ToStringCalls == 0, "unknown values must not be converted through ToString");
  }

  private static void ReferenceCycle()
  {
    var value = new List<object?>();
    value.Add(value);
    AssertSerializationError(() => ResultSerializer.Serialize(value));
  }

  private static void DbObjectIsNotReflected()
  {
    var value = new SensitiveDbObject();
    var exception = AssertSerializationError(() => ResultSerializer.Serialize(value));
    Assert(value.FilenameReads == 0, "DBObject properties must not be reflected");
    Assert(!exception.Message.Contains(SensitiveDbObject.SecretPath, StringComparison.Ordinal),
      "serialization error must not expose Database.Filename");
  }

  private static object Nest(int levels)
  {
    object value = 1;
    for (var index = 0; index < levels; index++)
    {
      value = new List<object?> { value };
    }
    return value;
  }

  private static JsonRpcDispatchException AssertSerializationError(Action action)
  {
    try
    {
      action();
      throw new InvalidOperationException("Expected serialization error was not thrown.");
    }
    catch (JsonRpcDispatchException exception)
    {
      Assert(exception.Code == "CIVIL3D.RESULT_SERIALIZATION_FAILED",
        "serialization failure must use the structured error code");
      return exception;
    }
  }

  private static T WithResultFolder<T>(Func<string, T> run)
  {
    var folder = Path.Combine(Path.GetTempPath(), "civil3d-mcp-result-test-" + Guid.NewGuid().ToString("N"));
    var previous = Environment.GetEnvironmentVariable(ResultFiles.DirectoryEnvironmentVariable);
    Environment.SetEnvironmentVariable(ResultFiles.DirectoryEnvironmentVariable, folder);
    try
    {
      return run(folder);
    }
    finally
    {
      Environment.SetEnvironmentVariable(ResultFiles.DirectoryEnvironmentVariable, previous);
      if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
      else if (File.Exists(folder)) File.Delete(folder);
    }
  }

  private static void ResultFileNotNeeded()
  {
    WithResultFolder(folder =>
    {
      var values = new object?[]
      {
        null,
        42,
        new { name = "EG", min = double.NaN, rows = Enumerable.Range(0, 200).Select(i => new { i, s = i * 1.5 }).ToList() },
        Enumerable.Range(0, ResultSerializer.MaxCollectionItems).ToList(),
      };
      foreach (var value in values)
      {
        Assert(JsonNode.DeepEquals(ResultSerializer.Serialize(value), ResultSerializer.Serialize(value, null, resultFiles: true)),
          "a result that fits the reply must look the same with result files");
      }
      Assert(!Directory.Exists(folder) || !Directory.EnumerateFiles(folder).Any(), "no file is written for a result that fits");
      return 0;
    });
  }

  private static void ResultFileHoldsEverything()
  {
    WithResultFolder(folder =>
    {
      // Cut for size: the reply is the same as without a file.
      var rows = Enumerable.Range(0, 900)
        .Select(index => new { station = index * 20.0, name = $"mintavonal {index} út" })
        .ToList();
      var plain = ResultSerializer.Serialize(new { drawing = "test", rows })!.AsObject();
      var withFile = ResultSerializer.Serialize(new { drawing = "test", rows }, null, resultFiles: true)!.AsObject();
      Assert(JsonNode.DeepEquals(plain["result"], withFile["result"])
        && JsonNode.DeepEquals(plain["truncated"], withFile["truncated"]),
        "the reply part must match the reply without a file");
      var fullResult = withFile["fullResult"]!.AsObject();
      var file = fullResult["file"]!.GetValue<string>();
      Assert(Path.GetDirectoryName(file) == folder && file.EndsWith(".json", StringComparison.Ordinal),
        $"the file belongs in the result folder: {file}");
      var text = File.ReadAllText(file);
      var fromFile = JsonNode.Parse(text)!;
      Assert(fromFile["rows"]!.AsArray().Count == 900
        && fromFile["rows"]![899]!["name"]!.GetValue<string>() == "mintavonal 899 út",
        "the file must hold every row");
      Assert(text.Contains("\"name\":\"mintavonal 512 út\"", StringComparison.Ordinal),
        "accented letters stay readable and a row sits on one line");
      Assert(text.Split('\n').Length > 900, "a long list is written one item per line");
      Assert(fullResult["characters"]!.GetValue<int>() == fromFile.ToJsonString().Length,
        "characters counts the whole result");

      // Past the item limit: the file keeps every item, the reply 1000.
      var many = Enumerable.Range(0, 3000).ToList();
      var cut = ResultSerializer.Serialize(new { values = many }, null, resultFiles: true)!.AsObject();
      AssertJson(cut["truncated"], "[{\"path\":\"$.values\",\"returned\":1000,\"total\":3000}]");
      Assert(cut["result"]!["values"]!.AsArray().Count == 1000, "the reply keeps the item limit");
      var manyFromFile = JsonNode.Parse(File.ReadAllText(cut["fullResult"]!["file"]!.GetValue<string>()))!;
      Assert(manyFromFile["values"]!.AsArray().Count == 3000
        && manyFromFile["values"]![2999]!.GetValue<int>() == 2999, "the file keeps every item");

      // nonFinite stays next to the new key.
      var bad = ResultSerializer.Serialize(new { bad = double.NaN, values = many }, null, resultFiles: true)!.AsObject();
      AssertJson(bad["nonFinite"], "{\"count\":1,\"paths\":[\"$.bad\"]}");
      Assert(bad["fullResult"]?["file"] != null, "a cut result with a NaN still names its file");

      // Long texts repeated many times: the file stops at its text budget instead of filling memory.
      var longText = new string('x', 100_000);
      var texts = ResultSerializer.Serialize(Enumerable.Repeat(longText, 30_000), null, resultFiles: true)!.AsObject();
      var textCut = texts["fullResult"]!["truncated"]![0]!.AsObject();
      Assert(textCut["reason"]!.GetValue<string>() == "size"
        && textCut["returned"]!.GetValue<int>() == ResultSerializer.MaxFileTextCharacters / longText.Length,
        $"the text budget stops the list: {textCut.ToJsonString()}");
      Assert(texts["result"]!.ToJsonString().Length <= ResultSerializer.MaxResultCharacters, "the reply still fits");

      // Many cuts in the file itself: only the first are listed in the reply.
      var manyCuts = Enumerable.Range(0, 60).ToDictionary(i => "k" + i, i => (object)Enumerable.Range(0, 1).Select(n => (long)n));
      var bigFirst = new { a = Enumerable.Repeat(1, ResultSerializer.MaxFileCollectionItems).ToList(),
        b = Enumerable.Repeat(1, ResultSerializer.MaxFileCollectionItems).ToList(), c = manyCuts };
      var cutsReply = ResultSerializer.Serialize(bigFirst, null, resultFiles: true)!.AsObject();
      Assert(cutsReply["fullResult"]!["truncated"]!.AsArray().Count == ResultSerializer.MaxListedFileCuts
        && cutsReply["fullResult"]!["truncatedCount"]!.GetValue<int>() > ResultSerializer.MaxListedFileCuts,
        $"file cuts are listed up to the limit and counted: {cutsReply["fullResult"]!.ToJsonString()[..Math.Min(300, cutsReply["fullResult"]!.ToJsonString().Length)]}");

      // A wide table keyed by name, each entry cut by the file: shortening it
      // for the reply removes its cut entries in one pass, not one per name.
      var wideCuts = Enumerable.Range(0, ResultSerializer.MaxFileCollectionItems - 10)
        .ToDictionary(i => "k" + i, i => (object)Enumerable.Range(0, 1).Select(n => (long)n));
      var wide = new { a = Enumerable.Repeat(1, ResultSerializer.MaxFileCollectionItems).ToList(),
        b = Enumerable.Repeat(1, ResultSerializer.MaxFileCollectionItems).ToList(), c = wideCuts };
      var clock = System.Diagnostics.Stopwatch.StartNew();
      var wideReply = ResultSerializer.Serialize(wide, null, resultFiles: true)!.AsObject();
      clock.Stop();
      Assert(clock.Elapsed < TimeSpan.FromSeconds(30), $"a wide cut object is shortened quickly: {clock.Elapsed}");
      Assert(wideReply["result"]!.ToJsonString().Length <= ResultSerializer.MaxResultCharacters,
        "the wide reply still fits");
      var wideKept = wideReply["result"]!["c"]!.AsObject().Count;
      var wideEntries = wideReply["truncated"]!.AsArray()
        .Select(entry => entry!["path"]!.GetValue<string>()).ToList();
      Assert(wideEntries.Contains("$.c") && wideEntries.Count(entry => entry.StartsWith("$.c.", StringComparison.Ordinal)) <= wideKept,
        $"cut entries remain only for the kept names ({wideKept}): {wideEntries.Count}");

      // A wide table keyed by name with medium texts: the reply keeps its
      // first 1000 entries, like a list, before any text is shortened.
      var wideTexts = Enumerable.Range(0, ResultSerializer.MaxFileCollectionItems)
        .ToDictionary(i => "k" + i, i => (object)new string('x', 201));
      clock.Restart();
      var wideTextReply = ResultSerializer.Serialize(wideTexts, null, resultFiles: true)!.AsObject();
      clock.Stop();
      Assert(clock.Elapsed < TimeSpan.FromSeconds(30), $"a wide table of texts is shortened quickly: {clock.Elapsed}");
      Assert(wideTextReply["fullResult"]?["file"] != null
        && wideTextReply["result"]!.ToJsonString().Length <= ResultSerializer.MaxResultCharacters,
        "the wide table of texts names its file and its reply fits");
      var wideTextCut = wideTextReply["truncated"]!.AsArray()[0]!.AsObject();
      Assert(wideTextCut["path"]!.GetValue<string>() == "$"
        && wideTextCut["total"]!.GetValue<int>() == ResultSerializer.MaxFileCollectionItems,
        $"the cut of the table is listed with its total: {wideTextCut.ToJsonString()}");

      // Past the file's own limit: the file says what even it lacks.
      var huge = Enumerable.Range(0, ResultSerializer.MaxFileCollectionItems + 5).Select(i => (long)i);
      var hugeCut = ResultSerializer.Serialize(huge, null, resultFiles: true)!.AsObject();
      AssertJson(hugeCut["fullResult"]!["truncated"],
        $"[{{\"path\":\"$\",\"returned\":{ResultSerializer.MaxFileCollectionItems},\"total\":null}}]");
      return 0;
    });
  }

  private static void ResultFileWriteFailure()
  {
    WithResultFolder(folder =>
    {
      // A file where the folder should be: the folder cannot be created.
      File.WriteAllText(folder, "x");
      var many = Enumerable.Range(0, 3000).ToList();
      var cut = ResultSerializer.Serialize(new { values = many }, null, resultFiles: true)!.AsObject();
      Assert(cut["result"]!["values"]!.AsArray().Count == 1000, "the reply is still cut as usual");
      var error = cut["fullResult"]!["error"]!.GetValue<string>();
      Assert(error.StartsWith("The full result could not be written", StringComparison.Ordinal),
        $"the reply says that the file is missing: {error}");
      Assert(cut["fullResult"]!["file"] == null, "no file is named");
      return 0;
    });
  }

  private static void SaveTableToFile()
  {
    WithResultFolder(folder =>
    {
      var now = new DateTime(2026, 12, 8, 17, 5, 12);
      var rows = Enumerable.Range(0, 120).Select(index => new
      {
        name = index % 3 == 0 ? "Fő utca" : index % 3 == 1 ? "Kert" : "",
        station = index * 10.0,
        location = new Point3d(650000 + index, 250000, index == 7 ? double.NaN : 101.5),
        kind = SampleEnum.Two,
        isCurve = index % 4 == 0,
        note = (string?)null,
      });
      var table = ResultFiles.SaveTable("Mintavonalak (KSZ) ", rows, toFile: true, now);
      var file = (string)table["file"]!;
      Assert(Path.GetDirectoryName(file) == folder
        && Path.GetFileName(file).StartsWith("20261208-170512-Mintavonalak__KSZ-", StringComparison.Ordinal)
        && file.EndsWith(".jsonl", StringComparison.Ordinal),
        $"dated file with a cleaned name: {file}");
      var lines = File.ReadAllLines(file);
      Assert(lines.Length == 120 && (int)table["rows"]! == 120, "one line per row");
      AssertJson(JsonNode.Parse(lines[7]),
        "{\"name\":\"Kert\",\"station\":70,\"location\":{\"x\":650007,\"y\":250000,\"z\":null},\"kind\":\"Two\",\"isCurve\":false,\"note\":null}");
      Assert(lines[0].Contains("Fő utca", StringComparison.Ordinal), "accented text stays readable");

      // The return value is a normal script result.
      var reply = ResultSerializer.Serialize(new { table })!.AsObject();
      var summary = reply["table"]!["summary"]!;
      AssertJson(reply["table"]!["columns"],
        "[\"name\",\"station\",\"location.x\",\"location.y\",\"location.z\",\"kind\",\"isCurve\",\"note\"]");
      Assert(reply["table"]!["sample"]!.AsArray().Count == ResultFiles.SampleRows, "five sample rows");
      AssertJson(summary["name"], "{\"count\":80,\"empty\":40,\"distinct\":2}");
      AssertJson(summary["station"], "{\"count\":120,\"empty\":0,\"min\":0,\"max\":1190}");
      AssertJson(summary["location.z"], "{\"count\":119,\"empty\":1,\"min\":101.5,\"max\":101.5}");
      AssertJson(summary["isCurve"], "{\"count\":120,\"empty\":0,\"trues\":30}");
      AssertJson(summary["note"], "{\"count\":0,\"empty\":120}");
      AssertJson(reply["table"]!["nonFinite"], "{\"count\":1,\"paths\":[\"$[7].location.z\"]}");
      Assert(reply["table"]!["items"] == null, "rows are not repeated in the reply");

      // Plain values make one column called value.
      var plain = ResultFiles.SaveTable("", new[] { 3, 1, 2 }, toFile: true, now);
      AssertJson(ResultSerializer.Serialize(plain)!["summary"], "{\"value\":{\"count\":3,\"empty\":0,\"min\":1,\"max\":3}}");
      Assert(Path.GetFileName((string)plain["file"]!).Contains("-table-", StringComparison.Ordinal), "an empty name becomes table");

      // A row of very long texts stops at the row's text budget instead of filling memory.
      var bigText = new string('y', 1_000_000);
      var wide = ResultFiles.SaveTable("wide", new[] { new { texts = Enumerable.Repeat(bigText, 1000) } }, toFile: true, now);
      var wideRow = JsonNode.Parse(File.ReadAllLines((string)wide["file"]!)[0])!;
      Assert(wideRow["texts"]!.AsArray().Count == ResultSerializer.MaxRowTextCharacters / bigText.Length
        && (int)wide["rowsWithCutLists"]! == 1, "a row's lists stop at its text budget and the cut is counted");

      // Rows that keep bringing new column names: only the summarised columns keep statistics.
      var varied = ResultFiles.SaveTable("varied",
        Enumerable.Range(0, 300).Select(i => new Dictionary<string, object> { ["c" + i] = i }), toFile: true, now);
      Assert(((JsonArray)varied["columns"]!).Count == ResultFiles.MaxSummaryColumns
        && (int)varied["moreColumns"]! == 100 && ((JsonObject)varied["summary"]!).Count == ResultFiles.MaxSummaryColumns,
        "columns past the summary are counted, not summarised");

      // A key with a dot and the same nested path stay two columns.
      var dotted = ResultFiles.SaveTable("dotted",
        new[] { new Dictionary<string, object> { ["a.b"] = 1, ["a"] = new Dictionary<string, object> { ["b"] = 2 } } }, toFile: true, now);
      AssertJson(ResultSerializer.Serialize(dotted)!["summary"],
        "{\"[a.b]\":{\"count\":1,\"empty\":0,\"min\":1,\"max\":1},\"a.b\":{\"count\":1,\"empty\":0,\"min\":2,\"max\":2}}");

      // A deep row is written as it is and shown as its JSON text, so the table can still be returned.
      var deep = ResultFiles.SaveTable("deep", new[] { new { a = new { b = new { c = new { d = new { e = new { f = 1 } } } } } } },
        toFile: true, now);
      var deepReply = ResultSerializer.Serialize(new { wrapper = new { table = deep } })!;
      Assert(deepReply["wrapper"]!["table"]!["sample"]![0]!.GetValue<string>() == "{\"a\":{\"b\":{\"c\":{\"d\":{\"e\":{\"f\":1}}}}}}",
        "a sample row deeper than the reply allows is shown as text");
      Assert(File.ReadAllLines((string)deep["file"]!)[0].StartsWith("{\"a\":{\"b\"", StringComparison.Ordinal),
        "the file keeps the row as an object");

      // A row that cannot be returned fails the call and leaves no half file.
      var before = Directory.EnumerateFiles(folder).Count();
      try
      {
        ResultFiles.SaveTable("bad", new object[] { 1, new object() }, toFile: true, now);
        throw new InvalidOperationException("an unsupported row was accepted");
      }
      catch (JsonRpcDispatchException exception)
      {
        Assert(exception.Message.Contains("$[1]", StringComparison.Ordinal), $"the row is named: {exception.Message}");
      }
      Assert(Directory.EnumerateFiles(folder).Count() == before, "the unfinished file is removed");

      // The row refused by the byte limit leaves no NaN or cut list in the summary.
      var mega = new string('x', 1024 * 1024);
      var full = ResultFiles.SaveTable("full",
        Enumerable.Range(0, 200).Select(i => new { t = mega, v = i < 99 ? 1.0 : double.NaN }), toFile: true, DateTime.Now);
      var fullReply = ResultSerializer.Serialize(full)!;
      var fullBody = (fullReply["result"] ?? fullReply).AsObject();
      Assert(fullBody["rows"]!.GetValue<int>() == 99 && fullBody["stopped"]?["reason"]?.GetValue<string>() == "bytes",
        $"the byte limit stops the table: {fullBody["rows"]} {fullBody["stopped"]?.ToJsonString()}");
      Assert(fullBody["nonFinite"] == null && fullBody["rowsWithCutLists"] == null,
        $"the refused row is not counted: {fullBody["nonFinite"]?.ToJsonString()}");
      File.Delete(full["file"]!.ToString()!);
      return 0;
    });
  }

  private static void SaveTableInline()
  {
    WithResultFolder(folder =>
    {
      var table = ResultFiles.SaveTable("rows", Enumerable.Range(0, 1500).Select(i => new { i }), toFile: false, DateTime.Now);
      var reply = ResultSerializer.Serialize(table)!.AsObject();
      Assert(reply["file"] == null && reply["rows"]!.GetValue<int>() == 1500, "nothing is written, the count is whole");
      Assert(reply["items"]!.AsArray().Count == ResultSerializer.MaxCollectionItems && reply["sample"] == null,
        "the first 1000 rows come back inline");
      AssertJson(reply["summary"], "{\"i\":{\"count\":1500,\"empty\":0,\"min\":0,\"max\":1499}}");
      Assert(reply["itemsCut"]?["reason"]?.GetValue<string>() == "items"
        && reply["itemsCut"]!["returned"]!.GetValue<int>() == ResultSerializer.MaxCollectionItems,
        $"the inline cut is named: {reply["itemsCut"]?.ToJsonString()}");

      // Long rows: only about one reply's worth is kept, and the rest is said.
      var longRows = ResultFiles.SaveTable("texts",
        Enumerable.Range(0, 1000).Select(i => new { t = i.ToString(System.Globalization.CultureInfo.InvariantCulture) + new string('x', 100_000) }),
        toFile: false, DateTime.Now);
      var longReply = ResultSerializer.Serialize(longRows)!.AsObject();
      // The one long row is longer than a reply, so the reply is wrapped and its text cut.
      var longBody = longReply["result"]!.AsObject();
      var longItems = longRows["items"] as JsonArray;
      Assert(longItems != null && longItems.Count == 1 && longBody["rows"]!.GetValue<int>() == 1000,
        $"only the first long row is kept inline: {longItems?.Count}");
      AssertJson(longBody["itemsCut"], "{\"returned\":1,\"reason\":\"size\"}");
      AssertJson(longBody["summary"], "{\"t\":{\"count\":1000,\"empty\":0,\"distinct\":1000}}");
      Assert(!Directory.Exists(folder), "the result folder is not even created");
      return 0;
    });
  }

  private static void ResultFolderPruning()
  {
    WithResultFolder(folder =>
    {
      Directory.CreateDirectory(folder);
      var now = DateTime.Now;
      var old = Path.Combine(folder, "old.jsonl");
      var lookalike = ResultFiles.NewPath("result", ".json", now);
      var foreign = Path.Combine(folder, "keep.csv");
      foreach (var path in new[] { old, lookalike, foreign })
      {
        File.WriteAllText(path, "unrelated");
        File.SetLastWriteTime(path, now - TimeSpan.FromDays(30));
      }
      var json = ResultFiles.WriteFullResult(new JsonObject(), now);
      var table = ResultFiles.SaveTable("a.b", new[] { 1, 2 }, toFile: true, now);
      var jsonl = (string)table["file"]!;
      var edited = ResultFiles.WriteFullResult(JsonValue.Create(12), now);
      var modified = File.GetLastWriteTimeUtc(edited);
      File.WriteAllText(edited, "34\n");
      File.SetLastWriteTimeUtc(edited, modified);
      var newer = ResultFiles.WriteFullResult(null, now);
      File.SetLastWriteTimeUtc(newer, modified.AddHours(1));
      var invalid = ResultFiles.WriteFullResult(null, now);
      File.WriteAllText(Path.Combine(folder, ".civil3d-mcp-outputs", Path.GetFileName(invalid) + ".owned"), "{bad");
      Assert(File.Exists(json) && File.Exists(jsonl), "recent output remains available");
      ResultFiles.NewPath("x", ".json", now + ResultFiles.KeepFor + TimeSpan.FromHours(2));
      Assert(!File.Exists(json) && !File.Exists(jsonl), "registered expired full results and tables are removed");
      Assert(File.Exists(edited) && File.Exists(newer) && File.Exists(invalid),
        "same-size edits, changed times and corrupt records are left alone");
      Assert(File.Exists(old) && File.Exists(lookalike) && File.Exists(foreign),
        "unrelated files including same-extension and unregistered lookalikes survive");

      // Quota counts only owned, unchanged files.
      var first = ResultFiles.NewPath("a", ".jsonl", now);
      var second = ResultFiles.NewPath("b", ".jsonl", now);
      File.WriteAllText(first, "1234");
      File.WriteAllText(second, "1234");
      File.SetLastWriteTime(first, now - TimeSpan.FromHours(3));
      File.SetLastWriteTime(second, now - TimeSpan.FromHours(2));
      ScratchFiles.Remember(first);
      ScratchFiles.Remember(second);
      ResultFiles.Prune(folder, now, maxBytes: 4);
      Assert(!File.Exists(first) && File.Exists(second) && File.Exists(old), "oldest owned files go first until within quota");
      try
      {
        ScratchFiles.WriteNew(lookalike, writer => writer.Write("would overwrite"));
        throw new InvalidOperationException("expected a collision");
      }
      catch (IOException) { }
      Assert(File.ReadAllText(lookalike) == "unrelated", "create failure cannot overwrite or delete someone else's file");
      try
      {
        ScratchFiles.WriteNew(first, writer => { writer.Write("partial"); throw new OperationCanceledException(); });
        throw new InvalidOperationException("expected cancellation");
      }
      catch (OperationCanceledException) { }
      Assert(!File.Exists(first), "an interrupted writer cleans up its own partial file");
      return 0;
    });
  }

  private static void AssertJson(JsonNode? actual, string expectedJson)
  {
    var expected = JsonNode.Parse(expectedJson);
    Assert(JsonNode.DeepEquals(actual, expected),
      $"JSON mismatch. Actual: {actual?.ToJsonString() ?? "null"}");
  }

  private static void Assert(bool condition, string message)
  {
    if (!condition) throw new InvalidOperationException(message);
  }

  private enum SampleEnum : ushort
  {
    Two = 2,
  }

  [Flags]
  private enum SampleFlags
  {
    Left = 1,
    Right = 2,
  }

  private sealed class StringDisguise
  {
    public int ToStringCalls { get; private set; }

    public override string ToString()
    {
      ToStringCalls++;
      return "disguised-result";
    }
  }

  private sealed class SensitiveDbObject : DBObject
  {
    public const string SecretPath = @"C:\Projects\Sensitive\Client.dwg";
    public int FilenameReads { get; private set; }

    public string Filename
    {
      get
      {
        FilenameReads++;
        return SecretPath;
      }
    }
  }
}
