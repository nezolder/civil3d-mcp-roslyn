using Autodesk.Civil.DatabaseServices;

namespace RecipeFixtures;

internal static partial class Cases
{
  private static void CheckElevationTargets(Recipes recipes)
  {
    var model = recipes.Create("corridors/corridor_elevation_check");
    var corridor = AddCorridor(model);
    var db = model.Database;
    var part = db.Add(0x24, new Subassembly { Name = "Lane" });
    var assembly = db.Add(0x25, new Assembly { Groups = { new("Right", [part]) } });
    var axis = db.Add(0x20, new Alignment());
    var baseline = new Baseline { Alignment = axis };
    var region = new BaselineRegion { AssemblyId = assembly };
    var mapping = new SubassemblyTargetInfo { TargetType = "Elevation", LogicalName = "TargetElevation" };
    region.Targets!.Add(mapping);
    baseline.BaselineRegions.Add(region);
    corridor.Baselines.Add(baseline);
    var input = model.Inputs;
    input["regionGuid"] = region.RegionGUID.ToString();
    input["regionSlot"] = 0;
    input["edgeCode"] = "etw";
    input["expectedLogicalName"] = "TargetElevation";
    Check((string?)model.Read()["status"] == "unassigned", "an empty optional elevation target");
    region.Targets.Clear();
    model.DrawingFile = model.Database.Filename;
    Check(((string?)model.Read()["error"])?.Contains("cannot be read from a file") == true, "no slot in a file read: the reason, not a wrong slot");
    model.DrawingFile = null;
    region.Targets.Add(mapping);
    // The built edge lies 3 to the right of the axis (y = 3) at 90 + station / 100.
    double[] stations = [10, 20, 30, 40, 50];
    region.AppliedAssemblies.Values.AddRange(stations);
    foreach (var station in stations)
    {
      var applied = new AppliedAssembly { AssemblyId = assembly };
      var sub = new AppliedSubassembly { SubassemblyId = part };
      sub.Points.AddRange([new(0, 0, "Crown"), new(3, station / 100, "ETW", "Edge")]);
      applied.Subs.Add(sub);
      baseline.Applied[station] = applied;
    }
    var line = new Polyline3d { Closed = false };
    line.Vertices.AddRange([db.Add(0x31, new PolylineVertex3d { Position = new(0, 2, 90) }), db.Add(0x32, new PolylineVertex3d { Position = new(30, 4, 90.3) }),
      db.Add(0x33, new PolylineVertex3d { Position = new(45, 4, 90.6) })]);
    mapping.TargetIds!.Add(db.Add(0x30, line));
    var data = model.Read();
    Check((string?)data["status"] == "differences" && (int?)data["counts"]!["agrees"] == 3 && (int?)data["counts"]!["differs"] == 1
      && (int?)data["counts"]!["noTarget"] == 1 && Math.Abs((double)data["worstDifference"]! + 0.1) < 1e-9 && (string?)data["worstStation"] == "40"
      && (int?)data["runCount"] == 2 && data["note"] != null, "3D polyline moved after the build, and its end before the region's: " + data.ToJsonString());
    var target = db.Add(0x40, new Alignment { Name = "Edge line", Length = 100, PlanPoint = null, Projection = (x, y) => (x + 1000, 0),
      Components = { new AlignmentEntity { Parts = { new AlignmentSubEntityLine(new(0, 5), new(100, 5)) } } } });
    var profile = new Profile { AlignmentId = target, StartingStation = 1015, EndingStation = 1100, Elevations = s => 90 + (s - 1000) / 100 };
    mapping.TargetIds[0] = db.Add(0x41, profile);
    data = model.Read();
    Check((int?)data["counts"]!["agrees"] == 4 && (int?)data["counts"]!["noTarget"] == 1, "a profile is read at the station of its own alignment: " + data.ToJsonString());
    db.Objects.Values.OfType<Alignment>().Single(a => a.Name == "Edge line").Components[0].Parts.Add(new AlignmentSubEntityLine(new(10, 5), new(10, 8)));
    data = model.Read();
    Check((int?)data["counts"]!["targetAlongSection"] == 1 && data["counts"]!["noTarget"] == null && (int?)data["counts"]!["agrees"] == 4,
      "a profile whose alignment runs along the section line stays open there: " + data.ToJsonString());
    profile.AlignmentId = axis;
    (profile.StartingStation, profile.EndingStation, profile.Elevations) = (0, 100, s => 90 + s / 100);
    Check((string?)model.Read()["status"] == "agrees", "a profile on the baseline's own alignment");
    var ownProfile = mapping.TargetIds[0];
    // A closed feature line that does not repeat its first point: only its closing side runs beside the road.
    var closed = new FeatureLine { Points = { new(100, 5, 91), new(100, 60, 91), new(0, 60, 90), new(0, 5, 90) }, Length2D = 310 };
    mapping.TargetIds[0] = db.Add(0x43, closed);
    data = model.Read();
    Check((string?)data["status"] == "agrees" && (int?)data["counts"]!["agrees"] == 5, "the closing side of a closed feature line: " + data.ToJsonString());
    var closedId = mapping.TargetIds[0];
    // At station 20 the line runs along the section line, from 90 up to 91; the next side starts there.
    var jog = new Polyline3d { Closed = false };
    PolylineVertex3d[] corners = [new() { Position = new(0, 3, 90) }, new() { Position = new(20, 3, 90) }, new() { Position = new(20, 5, 91) }, new() { Position = new(100, 5, 91) }];
    jog.Vertices.AddRange(corners.Select((corner, i) => db.Add(0x50 + i, corner)));
    mapping.TargetIds[0] = db.Add(0x4f, jog);
    data = model.Read();
    Check((int?)data["counts"]!["targetAlongSection"] == 1 && (int?)data["counts"]!["differs"] == 4 && (int?)data["unknown"] == 1 && (string?)data["status"] == "partial",
      "a side along the section line leaves the target height open: " + data.ToJsonString());
    corners[1].Position = new(20, 3, 90.5);
    data = model.Read();
    Check(data["counts"]!["targetAlongSection"] == null && (int?)data["counts"]!["differs"] == 5, "a built height outside the range of that side differs: " + data.ToJsonString());
    closed.Length2D = 400;
    mapping.TargetIds[0] = closedId;
    Check((int?)model.Read()["unreadable"] == 1, "a feature line whose length does not fit its points is not used");
    mapping.TargetIds[0] = ownProfile;
    mapping.TargetIds.Add(db.Add(0x42, new FeatureLine { CurvesCount = 1 }));
    profile.Elevations = _ => 95;
    data = model.Read();
    Check((string?)data["status"] == "partial" && data["counts"]!["differs"] == null && (int?)data["counts"]!["incompleteTargets"] == 5 && (int?)data["unreadable"] == 1,
      "an unreadable second target never proves a difference");
    mapping.TargetIds.RemoveAt(1);
    baseline.Applied[10]!.Subs[0].Points.Add(new(3.5, 0.2, "ETW"));
    baseline.Applied[20]!.Subs[0].Points.RemoveAt(1);
    baseline.Applied[30] = null;
    baseline.BaselineRegions.Add(new() { StartStation = 50 });
    data = model.Read();
    Check((int?)data["counts"]!["ambiguousCode"] == 1 && (int?)data["counts"]!["missingCode"] == 1 && (int?)data["counts"]!["assemblyMismatch"] == 1
      && (int?)data["counts"]!["sharedStation"] == 1 && (int?)data["counts"]!["differs"] == 1 && (int?)data["unknown"] == 4, "stations that cannot be judged stay unknown");
    baseline.Applied[10]!.Subs[0].Points[2] = new(3, 0.1, "Etw");
    Check(model.Read()["mergedCodes"]!.ToJsonString() == "[\"ETW\",\"Etw\"]", "labels that differ in case are named");
    input["exactCodes"] = true;
    Check((int?)model.Read()["counts"]!["missingCode"] == 3 && model.Transaction.WriteOpens == 0, "verbatim labels, nothing opened for write");
    Console.WriteLine("PASS elevation targets against the built edge: crossings, profiles of other alignments, unknown stations");
  }

  private static void RegionTargets(Recipes recipes)
  {
    var model = recipes.Create("corridors/set_corridor_region_targets");
    var corridor = AddCorridor(model);
    var db = model.Database;
    var edge = db.Add(0x30, new Polyline3d());
    var second = db.Add(0x31, new FeatureLine());
    var profile = db.Add(0x32, new Profile());
    var ground = db.Add(0x33, new TinSurface());
    var own = db.Add(0x34, new TinSurface());
    db.Add(0x35, new TinSurface());
    corridor.CorridorSurfaces.Add(new("Top", own));
    var main = new Baseline();
    corridor.Baselines.Add(main);
    static BaselineRegion Region(string name, ObjectId keep) => new()
    {
      Name = name,
      Targets = [new() { SubassemblyName = "Lane L", AssemblyGroupName = "Left", TargetIds = new([keep]) }, new() { SubassemblyName = "Lane R" },
        new() { LogicalName = "TargetElevation", TargetType = "Elevation" }, new() { LogicalName = "SurfaceTarget", TargetType = "Surface", TargetIds = new([keep]) }]
    };
    var (a, b, other) = (Region("Part 1", ground), Region("Part 2", ground), Region("Junction", ground));
    main.BaselineRegions.AddRange([a, b, other]);
    var input = model.Inputs;
    static string Slots(BaselineRegion region) => string.Join("|", region.Targets!.Select(t => string.Join(",", t.TargetIds!.Select(id => id.Handle))));
    void Refused(string what, string reason, params (string name, object value)[] set)
    {
      input.Clear();
      input["corridorHandle"] = "10";
      input["logicalName"] = "targetwidth";
      input["regionNamePattern"] = "part*";
      input["targetHandles"] = new[] { "30" };
      foreach (var (name, value) in set) input[name] = value;
      var answer = model.Read();
      Check((bool?)answer["success"] == false && ((string?)answer["error"])!.Contains(reason) && a.TargetWrites + b.TargetWrites + other.TargetWrites == 0
        && model.Transaction.WriteOpens == 0, what + ": " + answer.ToJsonString());
    }
    Refused("no selection", "either regionGuids or", ("regionNamePattern", ""));
    Refused("unknown name", "No target slot matches", ("logicalName", "Width"));
    Refused("profile as width target", "cannot be a target", ("targetHandles", new[] { "32" }));
    Refused("own surface", "its own result", ("logicalName", "SurfaceTarget"), ("targetHandles", new[] { "34" }));
    Refused("two surfaces", "takes one surface", ("logicalName", "SurfaceTarget"), ("mode", "add"), ("targetHandles", new[] { "35" }));
    Refused("unreviewed count", "not the expected", ("expectedMappings", 2));
    Refused("choice for one target", "at least two targets", ("targetToOption", "Farthest"));
    Refused("slope choice for a width", "does not apply", ("targetToOption", "Steepest"), ("targetHandles", new[] { "30", "31" }));
    Refused("unknown choice", "targetToOption must be", ("targetToOption", "7"));
    Refused("clear with objects", "Omit targetHandles", ("mode", "clear"));
    Refused("missing region", "Not every requested region", ("regionNamePattern", ""), ("regionGuids", new[] { a.RegionGUID.ToString(), Guid.NewGuid().ToString() }));

    input.Clear();
    input["corridorHandle"] = "10";
    input["logicalName"] = "targetwidth";
    input["regionNamePattern"] = "part*";
    input["subassemblyName"] = "Lane R";
    input["targetHandles"] = new[] { "30", "31" };
    input["targetToOption"] = "farthest";
    input["useSameSideTarget"] = "false";
    input["expectedMappings"] = 2;
    var data = model.Read();
    Check((bool?)data["success"] == true && (int?)data["mappingsChanged"] == 2 && Slots(a) == "33|30,31||33" && Slots(b) == "33|30,31||33" && Slots(other) == "33|||33"
      && a.Targets![1].Option == SubassemblyTargetToOption.Farthest && !a.Targets[1].SameSide
      && (int?)data["otherMappingsKept"] == 6 && corridor.Rebuilds == 0, "one side of two regions, everything else kept: " + data.ToJsonString());
    foreach (var name in new[] { "subassemblyName", "targetToOption", "useSameSideTarget", "expectedMappings" }) input.Remove(name);
    input["mode"] = "remove";
    input["targetHandles"] = new[] { "31" };
    input["rebuild"] = true;
    data = model.Read();
    Check(Slots(a) == "33|30||33" && (bool?)data["rebuilt"] == true && corridor.Rebuilds == 1, "a removed target with a rebuild: " + data.ToJsonString());
    // Nothing to change, but an earlier call left the corridor out of date.
    Check((bool?)model.Read()["rebuilt"] == false && corridor.Rebuilds == 1, "an up-to-date corridor without a change is not built again");
    corridor.IsOutOfDate = true;
    data = model.Read();
    Check((int?)data["mappingsChanged"] == 0 && (bool?)data["rebuilt"] == true && corridor.Rebuilds == 2 && !corridor.IsOutOfDate, "a requested rebuild of an outdated corridor needs no change: " + data.ToJsonString());
    input["mode"] = "clear";
    input["logicalName"] = "SurfaceTarget";
    input["targetHandles"] = Array.Empty<string>();
    input["rebuild"] = false;
    a.OnSetTargets = targets => targets[1].TargetIds!.Clear();
    try { model.Read(); Check(false, "a lost neighbour mapping passed"); }
    catch (InvalidOperationException ex) { Check(ex.Message.Contains("slot 1") && ex.Message.Contains("after the edit"), "a mapping that Civil 3D dropped is found: " + ex.Message); }
    // The same loss during the rebuild.
    a.OnSetTargets = null;
    a.Targets![1].TargetIds!.Add(edge);
    if (a.Targets[3].TargetIds!.Count == 0) a.Targets[3].TargetIds!.Add(ground);
    input["rebuild"] = true;
    corridor.OnRebuild = () => a.Targets[1].TargetIds!.Clear();
    try { model.Read(); Check(false, "a mapping lost in the rebuild passed"); }
    catch (InvalidOperationException ex) { Check(ex.Message.Contains("slot 1") && ex.Message.Contains("after the rebuild"), "a mapping that the rebuild dropped is found: " + ex.Message); }
    corridor.OnRebuild = null;
    a.Targets[1].TargetIds!.Add(edge);
    if (a.Targets[3].TargetIds!.Count == 0) a.Targets[3].TargetIds!.Add(ground);
    data = model.Read();
    Check((bool?)data["success"] == true && a.Targets[3].TargetIds!.Count == 0 && a.Targets[1].TargetIds!.Count == 1, "a cleared slot: " + data.ToJsonString());
    Console.WriteLine("PASS region targets: selection, types, modes, kept mappings, lost mappings");
  }

  private static void RegionFrequency(Recipes recipes)
  {
    var model = recipes.Create("corridors/set_corridor_region_frequency");
    var corridor = AddCorridor(model);
    var main = new Baseline();
    corridor.Baselines.Add(main);
    var (a, b) = (new BaselineRegion { Name = "A" }, new BaselineRegion { Name = "B", StartStation = 100, EndStation = 200 });
    main.BaselineRegions.AddRange([a, b]);
    foreach (var region in main.BaselineRegions)
      (region.AppliedAssemblySetting.FrequencyAlongTangents, region.AppliedAssemblySetting.FrequencyAlongCurves, region.AppliedAssemblySetting.MODAlongCurves) = (25, 10, 0.1);
    var input = model.Inputs;
    input["regionNamePattern"] = "*";
    Check(((string?)model.Read()["error"])!.Contains("at least one setting"), "nothing to change");
    input["alongTangents"] = 0.0;
    Check(((string?)model.Read()["error"])!.Contains("greater than zero"), "Civil 3D refuses a spacing of zero");
    input["alongTangents"] = 0.001;
    Check(((string?)model.Read()["error"])!.Contains("20000"), "an endless rebuild is refused");
    input["alongTangents"] = 5.0;
    input["atPoints"] = new (string, bool)[] { ("profileHighLow", true), ("station", true) };
    Check(((string?)model.Read()["error"])!.Contains("atPoints") && model.Transaction.WriteOpens == 0, "unknown point kind");
    input["atPoints"] = new (string, bool)[] { ("ProfileHighLow", true), ("targetGeometry", false) };
    input["curveRule"] = "both";
    input["regionNamePattern"] = "b";
    b.AppliedAssemblies.Values.AddRange([100, 125]);
    corridor.OnRebuild = () => b.AppliedAssemblies.Values.Add(105);
    input["rebuild"] = true;
    input["checkOnly"] = true;
    var set = b.AppliedAssemblySetting;
    var data = model.Read();
    Check((bool?)data["checkOnly"] == true && (int?)data["regionsChanged"] == 1 && (int?)data["regionsWritten"] == 0 && data["regions"]![0]!["changes"]!.AsArray().Count == 3
      && set.FrequencyAlongTangents == 25 && corridor.Rebuilds == 0 && model.Transaction.WriteOpens == 0, "a check only plans: " + data.ToJsonString());
    input["checkOnly"] = false;
    data = model.Read();
    Check((bool?)data["success"] == true && set.FrequencyAlongTangents == 5 && set.FrequencyAlongCurves == 10 && set.MODAlongCurves == 0.1 && set.AppliedAtProfileHighLowPoints
      && set.CorridorAlongCurvesOption == CorridorAlongCurveOption.CurveBoth && a.AppliedAssemblySetting.FrequencyAlongTangents == 25
      && data["regions"]![0]!["changes"]!.AsArray().Count == 3 && (int?)data["regions"]![0]!["builtStationsAfter"] == 3, "only the given settings change: " + data.ToJsonString());
    input.Remove("curveRule");
    data = model.Read();
    Check((int?)data["regionsChanged"] == 0 && (int?)data["regionsWritten"] == 0 && corridor.Rebuilds == 1, "a second identical call writes nothing: " + data.ToJsonString());
    corridor.IsOutOfDate = true;
    data = model.Read();
    Check((int?)data["regionsWritten"] == 0 && (bool?)data["rebuilt"] == true && corridor.Rebuilds == 2 && !corridor.IsOutOfDate, "a requested rebuild of an outdated corridor needs no change: " + data.ToJsonString());
    // A new corridor shows a rule and a distance that the file does not hold.
    set.Show(CorridorAlongCurveOption.CurveByCurvature, 0.2);
    foreach (var name in new[] { "atPoints", "rebuild", "alongTangents" }) input.Remove(name);
    input["curveRule"] = "curvature";
    input["midOrdinate"] = 0.2;
    data = model.Read();
    Check((int?)data["regionsChanged"] == 0 && (int?)data["regionsWritten"] == 1 && set.Saved == (CorridorAlongCurveOption.CurveByCurvature, 0.2), "a given rule is written although it is already shown: " + data.ToJsonString());
    set.Show(CorridorAlongCurveOption.CurveByCurvature, 0.3);
    foreach (var name in new[] { "curveRule", "midOrdinate" }) input.Remove(name);
    input["alongCurves"] = 4.0;
    Check((int?)model.Read()["regionsChanged"] == 1 && set.Saved.Distance == 0.3, "any write takes the shown curve settings along");
    corridor.OnRebuild = () => set.FrequencyAlongCurves = 25;
    input["alongCurves"] = 3.0;
    input["rebuild"] = true;
    try { model.Read(); Check(false, "a setting lost in the rebuild passed"); }
    catch (InvalidOperationException ex) { Check(ex.Message.Contains("alongCurves after the rebuild"), "a setting that the rebuild changed is found: " + ex.Message); }
    Console.WriteLine("PASS region frequency: kept settings, refusals, check only, saved curve rule");
  }

  private static void RegionFindings(Recipes recipes)
  {
    var inventory = recipes.Create("corridors/corridor_region_inventory");
    var corridor = AddCorridor(inventory);
    var axis = inventory.Database.Add(0x20, new Alignment { Name = "Axis" });
    var grade = inventory.Database.Add(0x21, new Profile { Name = "Grade" });
    corridor.Baselines.Add(new() { Name = "Main", Alignment = axis, Profile = grade,
      BaselineRegions = { new() { Name = "A", EndStation = 100 }, new() { Name = "Rest", StartStation = 100, EndStation = 100.0005 } } });
    corridor.Baselines.Add(new() { Name = "Copy", Alignment = axis, Profile = grade });
    corridor.Baselines.Add(new() { Name = "Other grade", Alignment = axis, Profile = inventory.Database.Add(0x22, new Profile()) });
    corridor.Baselines.Add(new() { Name = "Unknown", Alignment = ObjectId.Null });
    var findings = inventory.Read()["findings"]!.AsArray();
    Check(findings.Count == 2 && (string?)findings[0]!["finding"] == "ZERO_LENGTH_REGION" && (string?)findings[0]!["region"] == "Rest"
      && (string?)findings[1]!["finding"] == "DUPLICATE_BASELINE" && (string?)findings[1]!["baseline"] == "Copy" && (string?)findings[1]!["sameAs"] == "Main",
      "leftover region and copied baseline: " + findings.ToJsonString());

    var audit = recipes.Create("corridors/corridor_target_audit");
    var road = AddCorridor(audit);
    var db = audit.Database;
    var main = new Baseline { Alignment = db.Add(0x20, new Alignment { Projection = (x, y) => x < 0 ? throw new InvalidOperationException("before the start") : (x, y) }) };
    var region = new BaselineRegion { StartStation = 20, EndStation = 60 };
    road.Baselines.Add(main);
    main.BaselineRegions.Add(region);
    var full = db.Add(0x30, new Polyline(new(-10, 3, 0), new(90, 7, 0)));
    var away = db.Add(0x31, new FeatureLine { Points = { new(70, 5, 0), new(95, 5, 0) }, Bulges = { 0 }, Length2D = 25 });
    var profile = db.Add(0x32, new Profile { AlignmentId = main.Alignment, StartingStation = 0, EndingStation = 50 });
    region.Targets!.Add(new() { TargetIds = new([full, away, full]) });
    region.Targets.Add(new() { TargetType = "Elevation", TargetIds = new([profile]) });
    region.Targets.Add(new() { TargetType = "Surface", TargetIds = new([db.Add(0x33, new TinSurface())]) });
    var plain = audit.Read();
    Check((int?)plain["warningCounts"]!["DUPLICATE_TARGET_OBJECT"] == 1 && plain["targetMappings"]![0]!["targets"]![0]!["projection"] == null, "one object twice in a slot, no projection by default");
    audit.Inputs["projectTargets"] = true;
    var data = audit.Read();
    var width = data["targetMappings"]![0]!["targets"]!;
    static bool Near(System.Text.Json.Nodes.JsonNode? a, double b, double t = 0.3) => a != null && Math.Abs((double)a - b) <= t;
    Check(Near(width[0]!["projection"]!["fromStation"], 0) && Near(width[0]!["projection"]!["toStation"], 90) && (bool?)width[0]!["projection"]!["spansRegion"] == true
      && Near(width[0]!["projection"]!["minOffset"], 4.2, 0.02) && Near(width[0]!["projection"]!["maxOffset"], 5.8, 0.02)
      && (bool?)width[1]!["projection"]!["reachesRegion"] == false && (int?)data["warningCounts"]!["TARGET_OUTSIDE_REGION"] == 1, "stations and offsets inside the region: " + width.ToJsonString());
    var height = data["targetMappings"]![1]!["targets"]![0]!["projection"]!;
    Check((bool?)height["reachesRegion"] == true && (bool?)height["spansRegion"] == false && height["minOffset"] == null
      && data["targetMappings"]![2]!["targets"]![0]!["projection"] == null, "a profile of the baseline ends inside the region, a surface has no projection");
    // Both ends of the arc stand at 65, after the region; it bows back to 45. The other line is closed by its last side only.
    var arc = db.Add(0x34, new FeatureLine { Points = { new(65, 0, 0), new(65, 40, 0) }, Bulges = { -1 }, CurvesCount = 1, Length2D = 20 * Math.PI });
    var ring = new FeatureLine { Points = { new(10, 2, 0), new(10, 30, 0), new(90, 30, 0), new(90, 2, 0) }, Bulges = { 0, 0, 0, 0 }, Length2D = 216 };
    region.Targets[0].TargetIds = new([arc, db.Add(0x35, ring)]);
    width = audit.Read()["targetMappings"]![0]!["targets"]!;
    Check(Near(width[0]!["projection"]!["fromStation"], 45, 0.01) && (bool?)width[0]!["projection"]!["reachesRegion"] == true && Near(width[1]!["projection"]!["minOffset"], 2, 1e-9),
      "an arc is followed, not its chord, and a closed line to its start: " + width.ToJsonString());
    // The line passes the start of the alignment between two samples.
    main.BaselineRegions.Add(new() { EndStation = 60, Targets = [new() { TargetIds = new([db.Add(0x36, new Polyline(new(-10.1, 3, 0), new(90, 7, 0)))]) }] });
    var passing = audit.Read()["targetMappings"]![3]!["targets"]![0]!["projection"]!;
    Check((bool?)passing["spansRegion"] == true && Near(passing["fromStation"], 0, 1e-9), "a target that runs past the start of the alignment spans the first region: " + passing.ToJsonString());
    ring.Length2D = 230;
    Check(audit.Read()["targetMappings"]![0]!["targets"]![1]!["projection"]!["error"] != null, "a feature line whose length does not fit its points is not projected");

    foreach (var recipe in new[] { "corridor_points_by_code", "corridor_applied_section" })
    {
      var model = recipes.Create("corridors/" + recipe);
      var baseline = new Baseline { Built = [10], BaselineRegions = { new() } };
      AddCorridor(model).Baselines.Add(baseline);
      var applied = Lane();
      applied.Subs[0].Points.Add(new(4, 0, "etw"));
      baseline.Applied[10] = applied;
      if (recipe == "corridor_applied_section") model.Inputs["station"] = 10.0;
      Check(model.Read()["mergedCodes"]!.ToJsonString() == "[[\"ETW\",\"etw\"]]", recipe + " names labels that it treats as one");
      model.Inputs["exactCodes"] = true;
      Check(model.Read()["mergedCodes"] == null, recipe + " merges nothing with verbatim labels");
    }
    foreach (var recipe in new[] { "corridor_points_by_code", "corridor_applied_section", "road_section" }) OffsetAssemblyPoints(recipes, recipe);
    Console.WriteLine("PASS leftover regions, copied baselines, projected and repeated targets, merged labels, points of offset assemblies");
  }

  /// <summary>
  /// As read live on 2025.2.6: a point of an offset assembly has the station as X and the height above its
  /// baseline as Z. A constant offset counts from the main baseline, another one from the offset baseline.
  /// </summary>
  private static void OffsetAssemblyPoints(Recipes recipes, string recipe)
  {
    var model = recipes.Create("corridors/" + recipe);
    var db = model.Database;
    var lane = db.Add(0x50, new Subassembly { Name = "Path lane", OffsetAssemblyName = "Path" });
    var assembly = db.Add(0x51, new Assembly());
    var region = new BaselineRegion { AssemblyId = assembly };
    var next = new BaselineRegion { AssemblyId = assembly, StartStation = 100 };
    region.OffsetBaselines.Add(new("Path", false, ObjectId.Null) { BaselineType = CorridorBaselineType.HardcodedOffsetBaseline });
    region.OffsetBaselines.Add(new("Other", false, ObjectId.Null) { Height = 1 });
    var baseline = new Baseline { Built = [100], BaselineRegions = { region, next } };
    AddCorridor(model).Baselines.Add(baseline);
    var applied = new AppliedAssembly { AssemblyId = assembly };
    var sub = new AppliedSubassembly { SubassemblyId = lane };
    applied.Subs.Add(sub);
    baseline.Applied[100] = applied;
    void Points(double shift)
    {
      CalculatedPoint Point(double offset, double z, string code) =>
        new(0, 0, code) { Local = (new(100, shift + offset, z), new(100, offset, z)) };
      sub.Points.Clear();
      sub.Links.Clear();
      sub.Points.AddRange([Point(0, 0, "Crown"), Point(3.6, -0.072, "ETW")]);
      sub.Links.Add(new("Top", sub.Points[0], sub.Points[1]));
    }
    if (recipe == "corridor_applied_section") model.Inputs["station"] = 100.0;
    if (recipe == "road_section")
      foreach (var (key, value) in new (string, object)[] { ("innerCode", "Crown"), ("outerCode", "ETW"), ("view", "detail"), ("side", "right") }) model.Inputs[key] = value;
    (double? Elevation, System.Text.Json.Nodes.JsonNode Result) Edge()
    {
      var result = model.Read();
      static System.Text.Json.Nodes.JsonNode? At(System.Text.Json.Nodes.JsonNode? list, int index) =>
        list is System.Text.Json.Nodes.JsonArray items && items.Count > index ? items[index] : null;
      var node = recipe switch
      {
        "corridor_points_by_code" => At(At(result["rows"], 0)?["points"], 1)?["elevation"],
        "corridor_applied_section" => At(At(result["subassemblies"], 0)?["points"], 1)?["elevation"],
        _ => At(At(result["rows"], 0)?["sides"], 0)?["outerElevation"]
      };
      return ((double?)node, result);
    }
    Points(15);
    var (elevation, data) = Edge();
    Check(elevation is double z && Math.Abs(z - 89.928) < 1e-6 && (string?)data["offsetAssemblyParts"]?[0]?["measuredFrom"] == "mainBaseline",
      recipe + ": a constant offset gets the height of the main baseline: " + data.ToJsonString());
    region.OffsetBaselines[0] = new("Path", false, ObjectId.Null);
    Points(0);
    (elevation, data) = Edge();
    Check(elevation is double y && Math.Abs(y - 94.928) < 1e-6 && (string?)data["offsetAssemblyParts"]?[0]?["measuredFrom"] == "offsetBaseline"
      && (string?)data["offsetAssemblyParts"]?[0]?["offsetAssembly"] == "Path", recipe + ": an offset baseline of its own gives the height: " + data.ToJsonString());
    next.OffsetBaselines.Add(new("Path", false, ObjectId.Null) { Height = 96 });
    (elevation, data) = Edge();
    Check(elevation == null, recipe + ": two regions with different offset baselines give no height: " + data.ToJsonString());
  }
}
