using Autodesk.Civil.DatabaseServices;

namespace RecipeFixtures;

internal static partial class Cases
{
  private static void RoadContext(Recipes recipes)
  {
    var model = recipes.Create("corridors/road_context");
    var corridor = AddCorridor(model);
    var axis = model.Database.Add(0x20, new Alignment { Name = "Axis" });
    var profile = model.Database.Add(0x21, new Profile { Name = "Design" });
    var feature = model.Database.Add(0x22, new FeatureLine { Name = "Edge" });
    var assembly = model.Database.Add(0x23, new Assembly { Name = "Shared" });
    var stale = model.Database.Add(0x24, new Surface { Name = "Existing", IsReferenceObject = true, IsReferenceStale = true });
    var output = model.Database.Add(0x25, new Surface { Name = "Built" });
    var external = new Corridor { Name = "Other" };
    model.CivilDoc.CorridorCollection.Add(model.Database.Add(0x26, external));
    var other = new Baseline();
    external.Baselines.Add(other);
    other.BaselineRegions.Add(new() { AssemblyId = assembly });
    var main = new Baseline { Alignment = axis, Profile = profile };
    var side = new Baseline { FeatureBased = true, FeatureLine = feature };
    corridor.Baselines.AddRange([main, side]);
    var a = new BaselineRegion { EndStation = 50, AssemblyId = assembly };
    var b = new BaselineRegion { StartStation = 50, AssemblyId = assembly, NeedsProcessing = false };
    var c = new BaselineRegion { AssemblyId = assembly };
    main.BaselineRegions.AddRange([a, b]);
    side.BaselineRegions.Add(c);
    a.AppliedAssemblies.Values.AddRange([49.9999, 50]);
    b.AppliedAssemblies.Values.AddRange([50, 50.00001]);
    a.OffsetBaselines.Add(new("Offset", true, feature));
    var info = new SubassemblyTargetInfo { TargetIds = new() { stale, output } };
    a.Targets!.Add(info);
    b.Targets!.Add(new());
    corridor.CorridorSurfaces.Add(new("Top", output));
    model.Inputs["startStation"] = 50.0;
    model.Inputs["endStation"] = 50.0;
    model.Inputs["baselineGuid"] = main.BaselineGuid.ToString();
    model.Inputs["detailLimit"] = 1;
    var result = model.Read();
    Check((string?)result["status"] == "complete" && (int?)result["coverage"]?["intersectingRegions"] == 2
      && (int?)result["coverage"]?["needsProcessing"] == 1 && (int?)result["coverage"]?["referenceWarnings"] == 1
      && (int?)result["regions"]?[0]?["built"]?["count"] == 1 && (int?)result["regions"]?[1]?["built"]?["count"] == 1,
      "closed range selects both regions, counts just the boundary station and separates stale sources from read coverage");
    Check((string?)result["drawing"]?["storage"] == "active" && (string?)result["baselines"]?[0]?["profile"] == "21"
      && (string?)result["offsets"]?[0]?["horizontal"] == "22" && (int?)result["assignments"]?["selfSurfaceTargets"] == 1
      && (int?)result["assignments"]?["unassigned"] == 1 && (bool?)result["assignments"]?["detailComplete"] == false
      && (int?)result["shared"]?["otherUseCount"] == 2 && (bool?)result["shared"]?["detailsComplete"] == false,
      "both links, self surface and reverse assembly use survive a one-item sample");

    Check((bool?)result["regions"]?[0]?["rebuildEnabled"] == true &&
      (bool?)result["regions"]?[1]?["rebuildEnabled"] == false && (int?)result["coverage"]?["rebuildDisabled"] == 1,
      "distinguish selected and excluded regions on the same baseline");
    main.NeedsProcessing = false;
    var disabled = model.Read();
    Check((int?)disabled["coverage"]?["rebuildDisabled"] == 2 &&
      (bool?)disabled["baselines"]?[0]?["needsProcessing"] == false && (bool?)disabled["corridor"]?["outOfDate"] == false,
      "baseline switch excludes its selected region without changing corridor freshness");
    main.NeedsProcessing = true;
    var expected = result["regions"]!.AsArray().Select(r => ((string)r!["regionGuid"]!, (string)r["mapping"]!["targetKey"]!)).ToArray();
    model.Inputs["expectedTargetKeys"] = expected;
    model.Inputs["detailLimit"] = 25;
    model.DrawingFile = model.Database.Filename;
    var same = model.Read();
    Check((int?)same["verification"]?["unchanged"] == 2 && (string?)same["drawing"]?["storage"] == "saved",
      "changing only detail or storage does not change ordered assignments");
    var kept = a.Targets;
    a.Targets = [];
    var filed = model.Read();
    Check((string?)filed["status"] == "partial" && (int?)filed["verification"]?["uncheckedCount"] == 1 && (int?)filed["verification"]?["changed"] == 0
      && (string?)filed["problems"]?[0]?["reason"] == "notReadableFromFile", "an empty list read from a file is unknown, not a lost target");
    model.DrawingFile = null;
    Check((int?)model.Read()["verification"]?["changed"] == 1, "the same empty list in the open drawing is a change");
    model.DrawingFile = model.Database.Filename;
    a.Targets = kept;
    info.SameSide = false;
    Check((int?)model.Read()["verification"]?["changed"] == 1, "side selection can change without changing the assigned IDs");
    info.SameSide = true;
    info.FailOptions = true;
    Check((int?)model.Read()["verification"]?["uncheckedCount"] == 1, "unreadable selection cannot be considered unchanged");
    info.FailOptions = false;
    info.TargetIds![1] = axis;
    var changed = model.Read();
    Check((int?)changed["verification"]?["changed"] == 1 && (int?)changed["verification"]?["unchanged"] == 1
      && (string?)changed["verification"]?["differences"]?[0]?["regionGuid"] == a.RegionGUID.ToString(),
      "target replacement detected with the same assignment count");
    info.TargetIds[1] = output;
    info.TargetIds.Reverse();
    Check((int?)model.Read()["verification"]?["changed"] == 1, "ordered assignment changes are visible");
    a.Targets = null;
    result = model.Read();
    Check((string?)result["status"] == "partial" && (int?)result["verification"]?["uncheckedCount"] == 1
      && result["assignments"]?["selfSurfaceTargets"] == null && (string?)result["verification"]?["differences"]?[0]?["status"] == "unknown"
      && (int?)result["verification"]?["unchanged"] == 1, "an unreadable region neither erases nor verifies its neighbours");
    model.Inputs["regionLimit"] = 1;
    model.Inputs["regionOffset"] = 1;
    result = model.Read();
    Check((string?)result["status"] == "partialPage" && (int?)result["verification"]?["uncheckedCount"] == 1
      && (string?)result["verification"]?["differences"]?[0]?["status"] == "outsidePageOrMissing", "do not infer target loss outside a page");
    model.Inputs.Remove("expectedTargetKeys");
    model.Inputs.Remove("regionOffset");
    model.Inputs["baselineGuid"] = side.BaselineGuid.ToString();
    model.Inputs["includeOtherUses"] = false;
    model.DrawingFile = null;
    result = model.Read();
    Check((string?)result["baselines"]?[0]?["featureLine"] == "22" && (string?)result["status"] == "complete"
      && result["shared"]?["otherUseCount"] == null, "feature-line branch and omitted reverse scan");
    model.Inputs["includeOtherUses"] = true;
    external.IsErased = true;
    result = model.Read();
    Check((bool?)result["shared"]?["complete"] == false && (int?)result["shared"]?["scanErrors"] == 1,
      "incomplete reverse scan is reported even though other results remain");
    model.Inputs["baselineGuid"] = Guid.NewGuid().ToString();
    Check((string?)model.Read()["status"] == "noBaseline" && model.Transaction.WriteOpens == 0,
      "no match, no write");
    Console.WriteLine("PASS road context dependencies, target digests, clipped station counts, partial reads and shared assembly usage");
  }
}
