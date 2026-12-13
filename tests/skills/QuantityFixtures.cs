using Autodesk.Civil.DatabaseServices;

namespace RecipeFixtures;

public record QTOMaterialList(string Name, Guid Guid, int Count);
public sealed class QTOMaterialListCollection : List<QTOMaterialList>
{
  public string VolumeCalculationMethodType => Count == 0 ? throw new InvalidOperationException() : "AverageEndArea";
}
public sealed record QTOVolumeResult(double CumulativeFillVolume, double IncrementalFillVolume,
  double CumulativeCutVolume = 0, double IncrementalCutVolume = 0,
  double CumulativeUsableVolume = 0, double IncrementalUsableVolume = 0);
public sealed record QTOSectionalResult(ObjectId SampleLineId, string SampleLineName, double Station, QTOVolumeResult? VolumeResult);
public sealed class Report(QTOSectionalResult?[] sections) : IDisposable
{
  public bool Closed { get; private set; }
  public QTOSectionalResult?[] GetResultsAlongSampleLines() => sections;
  public void Dispose() => Closed = true;
}
public sealed partial class SampleLineGroup
{
  public readonly QTOMaterialListCollection MaterialLists = new();
  public readonly Dictionary<Guid, QTOSectionalResult?[]> Reports = new();
  public Report? Opened { get; private set; }
  public Report GetTotalVolumeResultDataForMaterialList(Guid guid) => Opened = new Report(Reports[guid]);
}

internal static partial class Cases
{
  private static void Quantities(Recipes recipes)
  {
    var axis = new Alignment { Name = "Road" };
    var group = new SampleLineGroup { Name = "Group" };
    var inventory = recipes.Create("sections/material_list_inventory");
    inventory.Database.Add(0x20, group);
    inventory.Inputs["groupHandle"] = "20";
    var result = inventory.Read();
    Check((int?)result["total"] == 0 && result["calculationMethod"] == null, "empty list inventory");

    var model = recipes.Create("sections/material_quantity_report");
    group.ParentAlignmentId = model.Database.Add(0x10, axis);
    model.Database.Add(0x20, group);
    var guid = Guid.NewGuid();
    group.MaterialLists.AddRange([new("Soil", Guid.NewGuid(), 2), new("Soil", guid, 3)]);
    inventory.Inputs["limit"] = 1;
    Check((int?)inventory.Read()["nextListOffset"] == 1, "list inventory first page");
    inventory.Inputs["listOffset"] = 1;
    result = inventory.Read();
    Check((string?)result["materialLists"]?[0]?["guid"] == guid.ToString() && result["nextListOffset"] == null
      && (string?)result["calculationMethod"] == "AverageEndArea", "select second same-name list by GUID");

    var middle = new SampleLine(10);
    var ids = group.Lines;
    ids.Add(model.Database.Add(0x30, new SampleLine(0)));
    ids.Add(model.Database.Add(0x31, middle));
    ids.Add(model.Database.Add(0x32, new SampleLine(20)));
    var first = new QTOSectionalResult(ids[0], "A", 0, new(0, 0));
    var second = new QTOSectionalResult(ids[1], "B", 10, new(1000, 1000, 50, 50, 2, 2));
    var last = new QTOSectionalResult(ids[2], "C", 20, new(2000, 1000, 70, 20, 7, 5));
    group.Reports[guid] = [last, first, second];
    model.Inputs["groupHandle"] = "20";
    model.Inputs["materialListGuid"] = Guid.NewGuid().ToString();
    model.Inputs["startStation"] = 0d;
    model.Inputs["endStation"] = 20d;
    model.Inputs["limit"] = 2;
    Check((bool?)model.Read()["success"] == false && group.Opened == null, "missing list never chooses first");
    model.Inputs["materialListGuid"] = (string)result["materialLists"]![0]!["guid"]!;
    result = model.Read();
    const string sum = "incrementalTotalsForSelectedEndingStations";
    Check((int?)result["nextRowOffset"] == 2 && (double?)result[sum]?["fill"] == 2000
      && (double?)result["window"]?["totals"]?["fill"] == 2000 && (bool?)result["totalsComplete"] == true
      && (int?)result["window"]?["intervals"] == 2 && group.Opened!.Closed, "detail cap preserves both intervals");
    model.Inputs["rowOffset"] = 2;
    result = model.Read();
    Check((int?)result["returned"] == 1 && (string?)result["rows"]?[0]?["stationKey"] == "20"
      && result["nextRowOffset"] == null && (string?)result["rows"]?[0]?["previousStationKey"] == "10",
      "last page carries predecessor");
    model.Inputs.Remove("rowOffset");
    model.Inputs["startStation"] = 10d;
    model.Inputs["view"] = "summary";
    result = model.Read();
    Check((double?)result[sum]?["fill"] == 2000 && (double?)result["window"]?["totals"]?["fill"] == 1000
      && (double?)result["window"]?["totals"]?["usable"] == 5 && (double?)result["window"]?["totals"]?["cut"] == 20
      && (string?)result["firstIncludedIntervalStartKey"] == "0" && (int?)result["returned"] == 0,
      "window excludes the incoming interval at its first sample line");
    model.Inputs["startStation"] = 5d;
    model.Inputs["endStation"] = 15d;
    result = model.Read();
    Check((double?)result[sum]?["fill"] == 1000 && result["window"]?["totals"] == null, "never clip native increments");
    model.Inputs["startStation"] = 11d;
    result = model.Read();
    Check((string?)result["coverage"] == "empty" && result[sum] == null
      && (bool?)result["totalsComplete"] == false, "absence is not zero");
    model.Inputs["startStation"] = model.Inputs["endStation"] = 0d;
    result = model.Read();
    Check((double?)result[sum]?["fill"] == 0 && result["window"]?["totals"] == null, "numeric zero, no interval");
    model.Inputs["endStation"] = 20d;
    model.Inputs["view"] = "archive";
    model.ResultFilesEnabled = false;
    Check((bool?)model.Read()["success"] == false, "opt-in archives need storage");
    model.ResultFilesEnabled = true;
    result = model.Read();
    Check((int?)result["archive"]?["rows"] == 3 && (int?)result["returned"] == 0
      && (string?)model.StoredRows?[2]?["sampleLineHandle"] == "32", "archive beyond page cap");

    model.Inputs["view"] = "rows";
    middle.IsReferenceObject = middle.IsReferenceStale = true;
    result = model.Read();
    Check((int?)result["sourceChecks"]?["referenceWarnings"] == 1 && result["window"]?["totals"] == null,
      "stale sample line");
    middle.IsReferenceObject = false;
    foreach (var bad in new QTOSectionalResult?[] {
      null, second with { Station = double.NaN }, second with { Station = 20 }, second with { Station = 10.000001 },
      second with { SampleLineId = ObjectId.Null }, second with { VolumeResult = null },
      second with { VolumeResult = new(0, double.NaN) }, second with { SampleLineId = ids[0] } })
    {
      group.Reports[guid] = [first, bad, last];
      result = model.Read();
      Check((bool?)result["totalsComplete"] == false && (string?)result["coverage"] == "partial"
        && result["window"]?["totals"] == null, "invalid, moved, tied or unmatched row withholds the window");
    }
    group.Reports[guid] = [first, last];
    Check((int?)model.Read()["sourceChecks"]?["missing"] == 1, "missing sample line");
    group.Reports[guid] = [];
    Check((string?)model.Read()["coverage"] == "unknown", "missing report");
    model.Inputs["scanLimit"] = 2;
    Check((bool?)model.Read()["success"] == false, "scan limit before read");
    model.Inputs["scanLimit"] = 3;
    group.Reports[guid] = [first, second, last, last];
    Check((bool?)model.Read()["success"] == false && group.Opened!.Closed, "scan limit after read closes report");
    Check(inventory.Transaction.WriteOpens == 0 && model.Transaction.WriteOpens == 0, "quantity queries only read");
    Console.WriteLine("PASS material list selection, ending stations, strict windows, archives and missing or stale rows");
  }
}
