namespace Autodesk.Aec.PropertyData
{
  public enum DataType { Text, Integer, Real, TrueFalse }
}

namespace RecipeFixtures
{
  internal static partial class Cases
  {
    private static void GisFields(Recipes recipes)
    {
      var model = recipes.Create("gis/draw_geojson_features", code =>
      {
        // Use the entire parse, type selection, property and layer planning blocks before native writes.
        var start = code.IndexOf("// Read every feature", StringComparison.Ordinal);
        var end = code.IndexOf("// The attribution:", start, StringComparison.Ordinal);
        var bad = code.IndexOf("var badName =", StringComparison.Ordinal);
        return """
          var fields = Input("fields", Array.Empty<string>());
          var layer = Input("layer", "GIS-{Code}");
          var maxLayers = 50;
          var invariant = System.Globalization.CultureInfo.InvariantCulture;
          var warnings = new List<string>();
          using var doc = System.Text.Json.JsonDocument.Parse(Input("json", "[]"));
          var featureArray = doc.RootElement;
          """ + "\n" + code[bad..code.IndexOf("if (string.IsNullOrWhiteSpace(geojsonPath)", bad, StringComparison.Ordinal)]
          + code[start..end] + """
          return new {
              success = true, layerNames = layerNames.Values, mergedLayerCount, layerMergeExamples,
              fieldNames, fieldType, propertyName, warnings, layerValueMissing
          };
          """;
      });
      var input = model.Inputs;
      static string Data(params string[] properties) => "[" + string.Join(",", properties.Select(properties =>
        """{"geometry":{"type":"Point","coordinates":[120000,300000]},"properties":""" + properties + "}")) + "]";
      const string first = """{"Code":"KERB","code":7,"A|B":true,"A?B":"x","種別":"Á"}""";
      const string second = """{"code":8,"Code":"kerb","種別":"á"}""";
      input["json"] = Data(first, second);
      var both = model.Read();
      Check((bool)both["success"]! && (int?)both["mergedLayerCount"] == 1 &&
        (string?)both["layerMergeExamples"]![0]!["layer"] == "GIS-KERB", "case collision in CAD layers is visible");
      Check((string?)both["propertyName"]!["Code"] == "Code" && (string?)both["propertyName"]!["code"] == "code_2" &&
        (int?)both["fieldType"]!["Code"] == 0 && (int?)both["fieldType"]!["code"] == 1,
        "distinct JSON fields stay distinct and retain separate types");
      Check((string?)both["propertyName"]!["A|B"] != (string?)both["propertyName"]!["A?B"], "drawing property collision gets a suffix");
      input["fields"] = new[] { "code" };
      input["layer"] = "{種別}-{Code}";
      input["json"] = Data(second, first);
      var filtered = model.Read();
      Check(filtered["fieldNames"]!.AsArray().Count == 1 && (string?)filtered["propertyName"]!["code"] == "code_2"
        && (string?)filtered["layerNames"]![0] == "á-kerb" && (int?)filtered["layerValueMissing"] == 0,
        "layer input independent of selected attributes and stable property names after reordering");
      input["fields"] = new[] { "CODE" };
      Check(!(bool)model.Read()["success"]!, "ambiguous spelling refused before writing");
      input.Clear();
      input["json"] = Data("""{"code":"A|B"}""", """{"code":"A?B"}""");
      Check((int?)model.Read()["mergedLayerCount"] == 1, "unique case folding and cleaned layer collision");
      input["json"] = Data("""{"Code":"A","Code":"B"}""");
      Check(!(bool)model.Read()["success"]!, "exact duplicate JSON key refused before writing");
      var prefix = new string('A', 250) + "🚧";
      input["json"] = Data("{\"Code\":\"" + prefix + "1\"}", "{\"Code\":\"" + prefix + "2\"}");
      var example = model.Read()["layerMergeExamples"]![0]!;
      Check((bool)example["truncated"]! && (int)example["firstFeature"]! != (int)example["feature"]!
        && ((string)example["original"]!).Length == 254, "bounded layer collision details refer back to both features");
      var longName = new string('A', 59) + "🚧";
      input["json"] = Data("{\"" + longName + "\":1}");
      Check((string?)model.Read()["propertyName"]![longName] == new string('A', 59), "avoid splitting a surrogate pair");
      Check(model.Transaction.WriteOpens == 0, "planning reads no CAD objects for write");
      Console.WriteLine("PASS GeoJSON key variants, types, layer collisions, selection and Unicode names");
    }
  }
}
