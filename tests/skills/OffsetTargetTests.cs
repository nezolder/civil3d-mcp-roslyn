using Autodesk.Civil.DatabaseServices;

namespace RecipeFixtures;

internal static partial class Cases
{
  private static void CheckOffsetTargets(Recipes recipes)
  {
    var model = recipes.Create("corridors/corridor_offset_check");
    var corridor = AddCorridor(model);
    var db = model.Database;
    var right = new Subassembly { Name = "Lane", HasSide = true, Side = "Right" };
    var partId = db.Add(0x24, right);
    var assembly = db.Add(0x25, new Assembly { Groups = { new("Right", [partId]) } });
    var axis = new Alignment();
    var baseline = new Baseline { Alignment = db.Add(0x20, axis) };
    var region = new BaselineRegion { AssemblyId = assembly };
    var mapping = new SubassemblyTargetInfo();
    var ids = mapping.TargetIds!;
    region.Targets!.Add(mapping);
    corridor.Baselines.Add(baseline);
    baseline.BaselineRegions.Add(region);
    var input = model.Inputs;
    input["regionGuid"] = region.RegionGUID.ToString();
    input["regionSlot"] = 0;
    input["expectedLogicalName"] = "TargetWidth";
    input["edgeCode"] = "ETW";
    input["view"] = "rows";
    Check((string?)model.Read()["status"] == "unassigned", "optional empty width target");
    region.Targets.Clear();
    model.DrawingFile = model.Database.Filename;
    Check(((string?)model.Read()["error"])?.Contains("cannot be read from a file") == true, "no slot in a file read: the reason, not a wrong slot");
    model.DrawingFile = null;
    region.Targets.Add(mapping);
    var stations = new[] { 10d, 20, 30, 40, 50, 60, 70 };
    region.AppliedAssemblies.Values.AddRange(stations);
    foreach (var station in stations)
    {
      var applied = new AppliedAssembly { AssemblyId = assembly };
      var sub = new AppliedSubassembly { SubassemblyId = partId, OriginStationOffsetElevationToBaseline = new(station, 3, 0) };
      sub.Points.Add(new(6, -0.07, "ETW"));
      applied.Subs.Add(sub);
      baseline.Applied[station] = applied;
    }
    var main = db.Add(0x30, new Polyline(new(9, 6, 90), new(20, 6, 90), new(30, 6, 90),
      new(40, 1, 90), new(50, 1, 90)) { Closed = false });
    ids.Add(main);
    var data = model.Read();
    var counts = data["counts"]!;
    input["edgeCode"] = "etw";
    input["exactCodes"] = true;
    Check((int?)model.Read()["edgeCounts"]?["missingCode"] == 7, "exact point labels in offset checks");
    input.Remove("exactCodes");
    input["edgeCode"] = "ETW";
    Check((string?)data["status"] == "complete" && (int?)counts["single"] == 3 && (int?)counts["oppositeOnly"] == 2 &&
      (int?)counts["gap"] == 2 && (int?)data["edgeCounts"]?["agrees"] == 3 && (int?)data["runCount"] == 2,
      "offset coverage, edge correspondence and two grouped exceptions");
    Check((double?)data["rows"]?[3]?["detail"]?["hits"]?[0]?[1] == 1 &&
      (double?)data["rows"]?[3]?["detail"]?["hits"]?[0]?[2] == -2 &&
      (string?)data["runs"]?[0]?["firstKey"] == "40" && (string?)data["runs"]?[0]?["lastKey"] == "50",
      "a positive offset can be on the wrong side of an attachment three units right of the axis");
    foreach (var pair in new[] { (false, true), (true, false) })
    {
      (baseline.NeedsProcessing, region.NeedsProcessing) = pair;
      var excluded = model.Read();
      Check((string?)excluded["status"] == "partial" && (bool?)excluded["rebuildEnabled"] == false &&
        (bool?)excluded["stale"] == false, "excluded offset region may retain old geometry");
    }
    baseline.NeedsProcessing = region.NeedsProcessing = true;
    corridor.IsOutOfDate = true;
    var staleRegion = model.Read();
    Check((string?)staleRegion["status"] == "partial" && (bool?)staleRegion["stale"] == true &&
      (bool?)staleRegion["rebuildEnabled"] == true, "stale offset region with both switches on");
    corridor.IsOutOfDate = false;
    input["view"] = "exceptions";
    input["limit"] = 1;
    data = model.Read();
    Check((int?)data["exceptions"] == 4 && (bool?)data["rowsComplete"] == false && (bool?)data["runsComplete"] == false &&
      (int?)data["counts"]?["gap"] == 2, "independent summary, row, and run limits");
    input["view"] = "rows";
    input.Remove("limit");
    var alternate = db.Add(0x31, new Polyline(new(0, 6, 0), new(100, 6, 0)) { Closed = false });
    ids.Add(alternate);
    data = model.Read();
    Check((int?)data["counts"]?["multiple"] == 5 && (int?)data["edgeCounts"]?["severalMatches"] == 3 &&
      (int?)data["edgeCounts"]?["agrees"] == 4 && (bool?)data["useSameSideTarget"] == true,
      "two objects at one observed offset leave two candidate identities");
    ids[1] = db.Add(0x32, new DbObject());
    data = model.Read();
    Check((string?)data["status"] == "partial" && (int?)data["unreadable"] == 1 && (int?)data["unknown"] == 7 &&
      data["counts"]?["gap"] == null && (int?)data["targets"]?[0]?["hitStations"] == 5, "no inferred gap after failed extraction");
    ids.RemoveAt(1);
    var feature = new FeatureLine { Length2D = 10 * Math.PI, CurvesCount = 1,
      Points = { new(10, 0, 0), new(30, 0, 0) }, Bulges = { -1 } };
    ids[0] = db.Add(0x33, feature);
    input["startStation"] = 20d;
    input["endStation"] = 20d;
    data = model.Read();
    Check((double?)data["rows"]?[0]?["detail"]?["hits"]?[0]?[1] == 10, "intersect an arc, never its chord");
    feature.Length2D = 50;
    Check((int?)model.Read()["unreadable"] == 1, "inconsistent feature length is not usable");
    var target = new Alignment { Length = 20 + 10 * Math.PI, Components = { new AlignmentEntity { Parts = {
      new AlignmentSubEntityLine(new(-10, 0), new(10, 0)),
      new AlignmentSubEntityArc(new(10, 0), new(30, 0), new(20, 0), true),
    } } } };
    ids[0] = db.Add(0x34, target);
    Check((double?)model.Read()["rows"]?[0]?["detail"]?["hits"]?[0]?[1] == 10, "compound alignment uses actual constituent arc");
    target.IsReferenceObject = true;
    target.IsReferenceStale = true;
    Check((int?)model.Read()["unreadable"] == 1, "no inference from stale target alignment");
    var old = new Polyline2d();
    old.Vertices.AddRange([db.Add(0x36, new Vertex2d(new(0, 6, 0), 0)), db.Add(0x37, new Vertex2d(new(50, 6, 0), 0))]);
    ids[0] = db.Add(0x35, old);
    Check((int?)model.Read()["edgeCounts"]?["agrees"] == 1, "legacy world vertices");
    var spatial = new Polyline3d { Closed = false };
    spatial.Vertices.AddRange([db.Add(0x39, new PolylineVertex3d { Position = new(0, 6, 92) }),
      db.Add(0x3A, new PolylineVertex3d { Position = new(50, 6, 95) })]);
    ids[0] = db.Add(0x38, spatial);
    Check((int?)model.Read()["edgeCounts"]?["agrees"] == 1 && model.Transaction.WriteOpens == 0,
      "plan intersection of a 3D polyline with no object opened for write");
    input.Remove("startStation"); input.Remove("endStation");
    ids[0] = main;
    baseline.BaselineRegions.Add(new() { StartStation = 70 });
    baseline.Applied[60] = null;
    baseline.Applied[50]!.Subs[0].Points.Add(new(7, 0, "ETW"));
    baseline.Applied[40]!.Subs[0].Points.Clear();
    baseline.Applied[30]!.Subs.Add(baseline.Applied[30]!.Subs[0]);
    input["stationOffset"] = 1;
    input["maxStations"] = 3;
    data = model.Read();
    Check((int?)data["nextStationOffset"] == 4 && (int?)data["inspected"] == 3 &&
      (int?)data["edgeCounts"]?["missingCode"] == 1 && (int?)data["counts"]?["unresolvedPart"] == 1, "first partial station page");
    input["stationOffset"] = 4;
    data = model.Read();
    Check(data["nextStationOffset"] == null && (int?)data["edgeCounts"]?["ambiguousCode"] == 1 &&
      (int?)data["counts"]?["assemblyMismatch"] == 1 && (int?)data["counts"]?["sharedStation"] == 1,
      "missing and ambiguous codes, duplicate occurrences, changed assembly and boundary leave incomplete evidence");
    input["expectedLogicalName"] = "Other";
    Check((bool?)model.Read()["success"] == false, "changed parameter at same slot");
    Console.WriteLine("PASS offset mapping, target paths, attachment-relative side, observed edges and unresolved readings");
  }
}
