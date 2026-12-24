using Autodesk.Civil.DatabaseServices;
using Civil3DMcpPlugin;

namespace RecipeFixtures;

internal static partial class Cases
{
  private static void GraphChecks()
  {
    var random = new Random(710);
    const int size = 14;
    string Key(int i) => i.ToString("X");
    for (var trial = 0; trial < 250; trial++)
    {
      var graph = new DrawingDependencies();
      var closure = new bool[size, size];
      var links = new List<(int A, int B)>();
      for (var i = 0; i < random.Next(5, 65); i++)
      {
        var a = random.Next(size);
        var b = random.Next(size);
        graph.Link(Key(a), Key(b));
        graph.Link(Key(a), Key(b)); // duplicate geometric uses supply only one predecessor
        closure[a, b] = true;
        links.Add((a, b));
      }
      var impact = graph.Trace(["0", "1"]);
      for (var k = 0; k < size; k++)
      for (var a = 0; a < size; a++)
      for (var b = 0; b < size; b++)
        closure[a, b] |= closure[a, k] && closure[k, b];
      var ids = Enumerable.Range(0, size).ToList();
      var reachable = ids.Where(i => i < 2 || closure[0, i] || closure[1, i]).ToList();
      var cycles = reachable.Where(i => closure[i, i]).ToList();
      var blocked = reachable.Where(i => !cycles.Contains(i) && cycles.Any(c => closure[c, i])).ToList();
      Check(impact.Reached.ToHashSet().SetEquals(reachable.Select(Key)), "graph reachability agrees with closure");
      Check(impact.Blocked.ToHashSet().SetEquals(blocked.Select(Key)), "dependent of a cycle is distinct from a cycle");
      Check(impact.Cycles.SelectMany(c => c).ToHashSet().SetEquals(cycles.Select(Key)), "cycle membership agrees with closure");
      foreach (var i in cycles)
      {
        var component = impact.Cycles.Single(c => c.Contains(Key(i)));
        Check(component.ToHashSet().SetEquals(cycles.Where(c => closure[i, c] && closure[c, i]).Select(Key)),
          "cycle members form exactly the mutually reachable set");
      }
      var scheduled = impact.Layers.SelectMany((layer, index) => layer.Select(id => (id, index))).ToDictionary(t => t.id, t => t.index);
      Check(scheduled.Keys.ToHashSet().SetEquals(reachable.Except(cycles).Except(blocked).Select(Key)),
        "only schedulable objects are emitted");
      foreach (var edge in links)
        if (scheduled.TryGetValue(Key(edge.A), out var a) && scheduled.TryGetValue(Key(edge.B), out var b))
          Check(a < b, "a consumer cannot be scheduled before its producer");
    }
    var deep = new DrawingDependencies();
    for (var i = 0; i < 10000; i++) deep.Link(Key(i), Key(i + 1));
    deep.Link("0", "0");
    var longCycle = deep.Trace(["0"]);
    Check(longCycle.Cycles.Length == 1 && longCycle.Blocked.Length == 10000, "long chains are stack safe");
    Console.WriteLine("PASS 250 graph closures and 10000 blocked dependents");
  }

  private static void Dependencies(Recipes recipes)
  {
    GraphChecks();
    var model = recipes.Create("corridors/change_impact");
    var main = AddCorridor(model);
    var dependent = new Corridor { Name = "Side" };
    var consumer = new Corridor { Name = "Terminal" };
    model.CivilDoc.CorridorCollection.Add(model.Database.Add(0x11, dependent));
    model.CivilDoc.CorridorCollection.Add(model.Database.Add(0x12, consumer));
    var axis = model.Database.Add(0x20, new Alignment());
    var profile = new Profile { AlignmentId = axis };
    var design = model.Database.Add(0x21, profile);
    var sub = model.Database.Add(0x22, new Subassembly());
    var assembly = new Assembly();
    assembly.OffsetAssemblies.Add(new OffsetAssembly { Groups = { new("Outside", [sub]) } });
    var assemblyId = model.Database.Add(0x23, assembly);
    var firstOutput = model.Database.Add(0x30, new Surface());
    var secondOutput = model.Database.Add(0x31, new Surface());
    var existing = model.Database.Add(0x33, new Surface());
    main.CorridorSurfaces.Add(new("Top", firstOutput));
    dependent.CorridorSurfaces.Add(new("Finished", secondOutput));
    var volumeId = model.Database.Add(0x34, new TinVolumeSurface { BaseSurface = existing, ComparisonSurface = secondOutput });
    model.CivilDoc.Surfaces.AddRange([firstOutput, secondOutput, existing, volumeId]);
    var mainRegion = new BaselineRegion { AssemblyId = assemblyId };
    main.Baselines.Add(new() { Alignment = axis, Profile = design, BaselineRegions = { mainRegion } });
    var fromMain = new SubassemblyTargetInfo { TargetIds = new() { firstOutput } };
    var sideRegion = new BaselineRegion { Targets = new() { fromMain } };
    var offset = model.Database.Add(0x40, new Alignment { AlignmentType = AlignmentType.Offset, ParentAlignmentId = axis });
    sideRegion.OffsetBaselines.Add(new("Branch", false, offset));
    dependent.Baselines.Add(new() { BaselineRegions = { sideRegion } });
    var eg = new Profile { ProfileType = ProfileType.EG, DataSourceId = secondOutput };
    consumer.Baselines.Add(new() { Profile = model.Database.Add(0x41, eg) });
    var input = model.Inputs;
    input["sourceHandles"] = new[] { "21", "021" };
    var result = model.Read();
    var order = result["suggestedLocalOrder"]!.AsArray().Select(v => (string)v!).ToList();
    Check((string?)result["status"] == "mapped" && order.SequenceEqual(["10", "11", "12"])
      && (bool?)result["orderComplete"] == true && result["sources"]!.AsArray().Count == 1,
      "profile to producer, target surface, second output and surface profile in dependency order");
    Check(result["edges"]!.AsArray().Any(e => (string?)e?["dependent"] == "34" && (string?)e?["role"] == "volumeComparison"),
      "volume dependency on the comparison surface");
    var original = (string)result["dependencyKey"]!;
    model.DrawingFile = model.Database.Filename;
    result = model.Read();
    Check((string?)result["status"] == "partial" && result["dependencyKey"] == null
      && result["problems"]!.AsArray().Any(p => (string?)p?["reason"] == "notReadableFromFile"), "a file read cannot rule out target links");
    model.DrawingFile = null;
    input["expectedDependencyKey"] = original;
    input["limit"] = 1;
    profile.Name = "Unrelated label";
    result = model.Read();
    Check((string?)result["verification"] == "same" && (bool?)result["orderComplete"] == false
      && (int?)result["orderedLocalCount"] == 3 && (int?)result["nextEdgeOffset"] == 1,
      "page-independent relationship key and no false complete plan");
    input.Remove("limit");
    fromMain.TargetIds![0] = existing;
    result = model.Read();
    Check((string?)result["verification"] == "changed" && (int?)result["affectedCorridorCount"] == 1,
      "reassigned target removes the arc and all affected descendants");
    fromMain.TargetIds[0] = firstOutput;
    mainRegion.Targets!.Add(new() { TargetIds = new() { secondOutput } });
    result = model.Read();
    Check((string?)result["status"] == "cycle" && (int?)result["cycleCount"] == 1 &&
      result["cycles"]![0]!.AsArray().Count == 4 && (int?)result["blockedCount"] == 3 && (int?)result["orderedLocalCount"] == 0,
      "two corridors and their surfaces form a cycle, leaving the volume, EG profile and consumer blocked");
    mainRegion.Targets.Clear();
    input["sourceHandles"] = new[] { "22" };
    input.Remove("expectedDependencyKey");
    Check((int?)model.Read()["affectedCorridorCount"] == 3, "offset assembly part reaches downstream corridors");
    input["sourceHandles"] = new[] { "20" };
    Check(model.Read()["edges"]!.AsArray().Any(e => (string?)e?["role"] == "parentAlignment"), "offset alignment parent discovered");
    eg.UpdateMode = ProfileUpdateType.Static;
    result = model.Read();
    Check((string?)result["status"] == "review" && (int?)result["staticProfileCount"] == 1, "static provenance needs a check");
    eg.UpdateMode = ProfileUpdateType.Dynamic;
    dependent.IsReferenceObject = true;
    result = model.Read();
    Check((int?)result["referenceCount"] == 1 && (string?)result["manualReferences"]?[0] == "11"
      && (bool?)result["orderComplete"] == false && (int?)result["orderedLocalCount"] == 2, "reference is never a local rebuild");
    dependent.IsReferenceObject = false;
    sideRegion.Targets = null;
    input["expectedDependencyKey"] = original;
    result = model.Read();
    Check((string?)result["status"] == "partial" && (string?)result["verification"] == "unknown"
      && result["dependencyKey"] == null && model.Transaction.WriteOpens == 0, "missing dependency reads prevent a complete comparison");
    Console.WriteLine("PASS impact chains, cycle isolation, manual checks and relationship verification");
  }
}
