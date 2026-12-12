using Autodesk.Civil.DatabaseServices;

namespace RecipeFixtures;

internal static partial class Cases
{
  private static void SectionPages(Recipes recipes)
  {
    foreach (var single in new[] { true, false })
    {
      var model = recipes.Create(single ? "corridors/corridor_applied_section" : "corridors/corridor_points_by_code");
      var corridor = AddCorridor(model);
      corridor.IsReferenceObject = true;
      var axis = new Baseline { FeatureBased = true, Built = null };
      var first = new BaselineRegion { Name = "First", EndStation = 50 };
      var second = new BaselineRegion { Name = "Second", StartStation = 50 };
      axis.BaselineRegions.AddRange([first, second]);
      first.AppliedAssemblies.Values.AddRange([40, 50]);
      second.AppliedAssemblies.Values.AddRange([50, 60, 60.0000123456789]);
      foreach (var raw in new[] { 40, 50, 60, 60.0000123456789 }) axis.Applied[raw] = Lane();
      var assemblyId = model.Database.Add(0x66, new Assembly { Name = "Actual" });
      axis.Applied[50]!.AssemblyId = assemblyId;
      first.AssemblyId = model.Database.Add(0x77, new Assembly { Name = "Earlier" });
      second.AssemblyId = assemblyId;
      corridor.Baselines.AddRange([new(), axis]);
      model.Inputs["baselineName"] = "main";
      if (single) model.Inputs["station"] = 50.00001;
      else model.Inputs["stations"] = new[] { 50.00001 };
      var selection = model.Read();
      Check((bool?)selection["success"] == false && selection["baselineChoices"]!.AsArray().Count == 2,
        "same-name baselines require explicit selection");
      model.Inputs["baselineGuid"] = axis.BaselineGuid.ToString("B");
      var result = model.Read();
      var row = single ? result : result["rows"]![0]!;
      Check((bool?)result["success"] == true && (string?)row["stationKey"] == "50"
        && (string?)row["requestedStationKey"] == "50.00001" && (string?)row["assemblyHandle"] == "66"
        && row["region"] == null && row[single ? "regions" : "regionGuids"]!.AsArray().Count == 2,
        "exact DREF station, actual assembly and both regions at a shared boundary");
      if (single)
      {
        var sub = axis.Applied[50]!.Subs.Single();
        sub.Links.Add(new("Top", sub.Points[1], sub.Points[2]));
        var links = model.Read()["subassemblies"]![0]!["links"]!;
        Check((double?)links[0]?["slopeOutwardPercent"] == -2 && (double?)links[1]?["slopeOutwardPercent"] == -2
          && links[2]?["slopeOutwardPercent"] == null, "signed grade on each side, no arbitrary direction for crossing links");
        model.Inputs["maxItems"] = 2;
        var limited = model.Read();
        Check((int?)limited["itemsMatched"] == 7 && (int?)limited["itemsListed"] == 0
          && limited["subassemblies"]!.AsArray().Count == 0 && (bool?)limited["geometryComplete"] == false, "no partial section");
        model.Inputs["station"] = 45.0;
        model.Inputs["stationSnapTolerance"] = 5.0;
        var tie = model.Read();
        Check((string?)tie["status"] == "ambiguous" && (string?)tie["beforeKey"] == "40" && (string?)tie["afterKey"] == "50",
          "station tie retains exact neighbours");
        continue;
      }

      model.Inputs.Remove("stations");
      model.Inputs["includeShapes"] = true;
      model.Inputs["maxItems"] = 7;
      result = model.Read();
      Check((int?)result["itemsListed"] == 4 && (int?)result["stationsRead"] == 1 && (int?)result["nextStationOffset"] == 1
        && (int?)result["minimumItemsForNext"] == 4 && (int?)result["stationsByPointCode"]?["ETW"] == 1,
        "deferred complete station and page-local totals");
      model.Inputs["view"] = "archive";
      result = model.Read();
      var firstBlock = model.StoredRows!;
      Check((int?)result["archive"]?["rows"] == 5 && (int?)result["nextStationOffset"] == 1
        && (string?)firstBlock[0]!["kind"] == "station" && (int?)firstBlock[0]!["pointCount"] == 3
        && (string?)firstBlock[1]!["side"] == "axis" && (string?)firstBlock[2]!["kind"] == "point"
        && (string?)firstBlock[4]!["kind"] == "shape" && firstBlock.All(r => (int?)r!["requestIndex"] == 0),
        "complete archive block and no observation from a deferred station");
      model.Inputs["view"] = "rows";
      model.Inputs["maxItems"] = 2;
      model.Inputs["stationOffset"] = 1;
      result = model.Read();
      Check((int?)result["itemsListed"] == 0 && result["nextStationOffset"] == null
        && (int?)result["retryStationOffset"] == 1 && (int?)result["stationsProcessed"] == 0, "oversized row cannot loop the cursor");
      model.Inputs["view"] = "summary";
      result = model.Read();
      Check(result["rows"]!.AsArray().Count == 0 && (int?)result["stationsRead"] == 3 && (int?)result["stationsByShapeCode"]?["Pave"] == 3
        && (int?)result["stationsWithoutMatchingPoints"] == 0 && (int?)result["stationsWithoutMatchingShapes"] == 0,
        "summary reads the page without spending the listing budget");
      model.Inputs["view"] = "table";
      model.Inputs["maxItems"] = 20;
      result = model.Read();
      var firstRow = result["rows"]![0]!;
      Check(firstRow.AsArray().Count == result["columns"]!["rows"]!.AsArray().Count &&
        firstRow[5]![0]!.AsArray().Count == result["columns"]!["points"]!.AsArray().Count &&
        (string?)firstRow[0] == "50" && (string?)firstRow[3] == "66" && (double?)firstRow[5]?[1]?[2] == 89.94
        && (string?)result["rows"]?[2]?[0] == "60.0000123456789", "table has labelled fields and exact raw keys");
      model.Inputs.Remove("stationOffset");
      model.Inputs["startStation"] = 50.0;
      model.Inputs["endStation"] = 60.0;
      model.Inputs["side"] = "left";
      model.Inputs["pointCodes"] = new[] { "ETW" };
      model.Inputs["view"] = "rows";
      result = model.Read();
      Check((int?)result["stationsRequested"] == 2 && (int?)result["stationsRead"] == 2 &&
        (int?)result["itemsListed"] == 4 && (int?)result["rows"]?[0]?["pointCount"] == 1 && (string?)result["profileStatus"] == "featureLine",
        "closed range is not widened by a tolerance and side filters do not halve shapes");
      model.Inputs["stations"] = new[] { 40.0, 45, 50, 60 };
      model.Inputs["stationSnapTolerance"] = 5.0;
      axis.Applied[40] = null;
      axis.Applied[60]!.Subs[0].Points.Add(new(double.NaN, 0, "ETW"));
      result = model.Read();
      Check((int?)result["stationsRequested"] == 4 && (int?)result["stationsRead"] == 1
        && (int?)result["ambiguousStations"] == 1 && result["issues"]!.AsArray().Count == 2 && (string?)result["coverage"] == "partial",
        "ties, no assembly and invalid point geometry are distinct from measured points");
      model.Inputs["view"] = "archive";
      result = model.Read();
      var records = model.StoredRows!;
      Check((int?)result["stationsProcessed"] == 4 && (int?)result["itemsListed"] == 2 && records.Count == 6
        && (string?)records[0]!["status"] == "noAssembly" && (string?)records[1]!["status"] == "ambiguous"
        && (string?)records[2]!["assemblyHandle"] == "66" && records[3]!["regionGuids"]!.AsArray().Count == 2
        && (string?)records[3]!["side"] == "left" && (string?)records[3]!["codes"]![0] == "ETW"
        && (string?)records[5]!["status"] == "readError" && records.Count(r => (int?)r!["requestIndex"] == 3) == 1,
        "one archive station per request, including misses, without geometry from a failed read");
    }
    SectionSizes(recipes);
    Console.WriteLine("PASS whole section pages, exact keys, boundary identity, outward grade and table/summary/row agreement");
  }

  private static void SectionSizes(Recipes recipes)
  {
    var model = recipes.Create("corridors/corridor_points_by_code");
    var raw = Enumerable.Range(0, 21).Select(i => 5.0 * i).ToArray();
    var baseline = new Baseline { Built = raw, BaselineGuid = new("11111111-2222-3333-4444-555555555555") };
    baseline.BaselineRegions.Add(new() { RegionGUID = new("55555555-2222-3333-4444-111111111111") });
    AddCorridor(model).Baselines.Add(baseline);
    model.Inputs["includeShapes"] = true;
    foreach (var station in raw) baseline.Applied[station] = Lane();
    int Size(string view)
    {
      model.Inputs["view"] = view;
      var result = model.Read();
      Check((int?)result["stationsRead"] == 21 && (int?)result["stationsByPointCode"]?["ETW"] == 21
        && (int?)result["stationsByShapeCode"]?["Pave"] == 21, "same measurements in all views");
      return result.ToJsonString().Length;
    }
    var full = Size("rows");
    var table = Size("table");
    var summary = Size("summary");
    Check(table < full && summary < table, "table and summary should reduce response size on a 21-station fixture");
    Console.WriteLine($"Synthetic section pages, JSON characters: rows {full}, table {table}, summary {summary}.");
  }
}
