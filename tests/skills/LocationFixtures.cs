using Autodesk.Civil.DatabaseServices;

namespace RecipeFixtures;

internal static partial class Cases
{
  private static void Locations(Recipes recipes)
  {
    var model = recipes.Create("corridors/road_locator");
    var road = AddCorridor(model);
    var axis = new Alignment { Name = "Returning", EndingStation = 210, Length = 210,
      PlanPoint = (s, o) => s <= 100 ? new(s, -o) : s < 110 ? new(100 + o, s - 100) : new(210 - s, 10 + o) };
    axis.Components.Add(new() { Parts = {
      new AlignmentSubEntityLine(new(0, 0), new(50, 0)) { EndStation = 50 },
      new AlignmentSubEntityLine(new(50, 0), new(100, 0)) { StartStation = 50, EndStation = 100 },
      new AlignmentSubEntityLine(new(100, 0), new(100, 10)) { StartStation = 100, EndStation = 110 },
      new AlignmentSubEntityLine(new(100, 10), new(0, 10)) { StartStation = 110, EndStation = 210 },
    } });
    var first = new Baseline { Alignment = model.Database.Add(0x20, axis), Built = [40, 50, 70, 150, 170],
      EndStation = 210, BaselineRegions = { new() { EndStation = 50 }, new() { StartStation = 50, EndStation = 210 } } };
    road.Baselines.Add(first);
    var p = model.Inputs;
    p["x"] = 50d;
    p["y"] = 3d;
    p["radius"] = 7d;
    var read = model.Read();
    var hits = read["candidates"]!;
    Check((int?)read["total"] == 2 && (string?)read["status"] == "complete"
      && (string?)hits[0]?["stationKey"] == "50" && (double?)hits[0]?["offset"] == -3
      && (string?)hits[0]?["built"] == "exact" && (string?)hits[0]?["beforeKey"] == "40"
      && (string?)hits[0]?["afterKey"] == "70" && hits[0]!["regions"]!.AsArray().Count == 2
      && (string?)hits[1]?["stationKey"] == "160" && (double?)hits[1]?["offset"] == -7
      && (string?)hits[1]?["built"] == "notBuilt" && (string?)hits[1]?["beforeKey"] == "150"
      && (string?)hits[1]?["afterKey"] == "170", "shared endpoint once, both legs, two region identities, exact and neighbours");
    Check(hits[0]?["nearBuiltKey"] == null && hits[1]?["nearBuiltKey"] == null,
      "exact hits and distant neighbours need no numeric hint");
    // Put the observed projection inside a tangent, away from endpoint clamping.
    axis.Components[0].Parts.RemoveRange(0, 2);
    axis.Components[0].Parts.Insert(0, new AlignmentSubEntityLine(new(0, 0), new(100, 0)) { EndStation = 100 });
    p["x"] = 50.000000000000085;
    var projected = model.Read()["candidates"]![0]!;
    Check((string?)projected["stationKey"] == "50.000000000000085" && (string?)projected["built"] == "notBuilt"
      && (string?)projected["nearBuiltKey"] == "50" && (string?)projected["beforeKey"] == "50"
      && (string?)projected["afterKey"] == "70", "live station roundoff retains raw key and one inspection hint");
    p["x"] = 50d;
    first.Built = [40, 50.000000000000085, 70, 150, 170];
    Check((string?)model.Read()["candidates"]![0]!["nearBuiltKey"] == "50.000000000000085", "higher key round-trips");
    first.Built = [40, 49.999999999, 50.000000001, 70, 150, 170];
    Check(model.Read()["candidates"]![0]!["nearBuiltKey"] == null, "two close keys across the projection");
    first.Built = [40, 50.000000001, 50.000000002, 70, 150, 170];
    Check(model.Read()["candidates"]![0]!["nearBuiltKey"] == null, "two close keys on one side");
    first.Built = [40, 50, 70, 150, 170];
    p["radius"] = 2d;
    Check((string?)model.Read()["status"] == "noMatch", "outside search radius");
    p["radius"] = 7d;
    p["x"] = -0.02;
    Check((int?)model.Read()["total"] == 0, "no extension or nearest endpoint invented");
    p["x"] = 50d;

    var other = new Corridor { Name = road.Name };
    model.CivilDoc.CorridorCollection.Add(model.Database.Add(0x11, other));
    var cross = new Alignment { Name = "Crossing", EndingStation = 100, Length = 100,
      PlanPoint = (s, o) => new(50 + o, s - 47) };
    cross.Components.Add(new() { Parts = { new AlignmentSubEntityLine(new(50, -47), new(50, 53)) { EndStation = 100 } } });
    var second = new Baseline { Alignment = model.Database.Add(0x21, cross), Built = [40, 50, 60] };
    other.Baselines.Add(second);
    p.Remove("corridorHandle");
    p["limit"] = 1;
    read = model.Read();
    Check((int?)read["total"] == 3 && (int?)read["nextCandidateOffset"] == 1
      && (string?)read["candidates"]?[0]?["corridorHandle"] == "11" && (bool?)read["multiple"] == true,
      "separate same-name corridors at crossing, nearest has no priority over intent");
    p["candidateOffset"] = 2;
    read = model.Read();
    Check((string?)read["candidates"]?[0]?["stationKey"] == "160" && read["nextCandidateOffset"] == null, "last page");
    p.Remove("candidateOffset");
    p.Remove("limit");
    second.EndStation = 40;
    Check((int?)model.Read()["total"] == 2, "ignore projections outside a baseline interval");
    second.EndStation = 100;
    other.Baselines.Add(new() { FeatureBased = true });
    read = model.Read();
    Check((string?)read["status"] == "partial" && (int?)read["diagnostics"]?["featureLineBaseline"] == 1,
      "unhandled branch visible");
    other.Baselines.RemoveAt(1);
    other.IsReferenceObject = true;
    second.Built = null;
    second.BaselineRegions.Add(new() { AppliedAssemblies = { Values = { 10, 50, 60 } } });
    read = model.Read();
    Check((string?)read["status"] == "complete" && (string?)read["candidates"]?[0]?["built"] == "exact",
      "DREF uses applied stations");
    cross.IsReferenceObject = cross.IsReferenceStale = true;
    Check((bool?)model.Read()["candidates"]?[0]?["referenceWarning"] == true, "stale alignment flagged");

    p["alignmentHandle"] = "20";
    read = model.Read();
    Check((int?)read["total"] == 2 && read["candidates"]?[0]?["baselineGuid"] == null, "single independent alignment");
    axis.PlanPoint = (s, o) => new(900, 900);
    read = model.Read();
    Check((string?)read["status"] == "unknown" && read["diagnostics"]?["xyMismatch"] != null, "refuse failed reverse check");
    axis.PlanPoint = null;
    axis.Components[0].Parts.Clear();
    axis.Components[0].Parts.Add(new(new(0, 0), new(210, 0)) { EndStation = 210 });
    read = model.Read();
    Check((string?)read["status"] == "partial" && (string?)read["candidates"]?[0]?["method"] == "native",
      "unsupported part allows limited native evidence");

    var arc = new Alignment { Name = "Arc", Length = 10 * Math.PI, StartingStation = 100, EndingStation = 100 + 10 * Math.PI,
      PlanPoint = (s, o) => new((10 + o) * Math.Cos((s - 100) / 10), (10 + o) * Math.Sin((s - 100) / 10)) };
    arc.Components.Add(new() { Parts = {
      new AlignmentSubEntityArc(new(10, 0), new(-10, 0), new(0, 0), false) { StartStation = 100, EndStation = arc.EndingStation },
    } });
    model.Database.Add(0x22, arc);
    p["alignmentHandle"] = "22";
    p["x"] = 0d;
    p["y"] = 12d;
    read = model.Read();
    Check((string?)read["status"] == "complete" && (double?)read["candidates"]?[0]?["offset"] == 2
      && (string?)read["candidates"]?[0]?["stationKey"] == model.Road.StationKey(100 + 5 * Math.PI),
      "raw circular station includes nonzero origin");
    p["y"] = 0d;
    p["radius"] = 10d;
    read = model.Read();
    Check((string?)read["status"] == "unknown" && (int?)read["total"] == 0 && (int?)read["diagnostics"]?["arcCentre"] == 1,
      "no arbitrary radial at an arc centre");
    p["corridorHandle"] = "10";
    Check((bool?)model.Read()["success"] == false, "incompatible handles");
    Check(model.Transaction.WriteOpens == 0, "read-only locator");
    Console.WriteLine("PASS XY branch lookup, crossing and returning axes, reverse checks, DREF, pages and circular centres");
  }
}
