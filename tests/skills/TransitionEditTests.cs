using Autodesk.Civil.DatabaseServices;

namespace RecipeFixtures;

internal static partial class Cases
{
  private static void TransitionEdits(Recipes recipes)
  {
    var model = recipes.Create("corridors/set_corridor_transitions");
    var corridor = AddCorridor(model);
    var db = model.Database;
    Subassembly Lane(string side, string name = "Lane") => new()
    {
      Name = name, HasSide = true, Side = side,
      ParamsDouble = { new("Width", "Lane width", 3.5, 1), new("Slope", "Default slope", -0.025, 2) }, ParamsLong = { new("Side", "Side", 0, 0) }
    };
    var (right, left, kerb) = (Lane("Right"), Lane("Left"), Lane("Right", "Kerb"));
    var assembly = new Assembly { Groups = { new("Right", [db.Add(0xE1, right), db.Add(0xE3, kerb)]), new("Left", [db.Add(0xE2, left)]) } };
    var region = new BaselineRegion { AssemblyId = db.Add(0xE0, assembly), StartStation = 10, EndStation = 90 };
    var axis = new Baseline();
    axis.BaselineRegions.AddRange([new() { EndStation = 10 }, region]);
    corridor.Baselines.AddRange([new(), axis]);
    CorridorTransitionSet.Parts = id => (Subassembly)db.Objects[id];
    var input = model.Inputs;
    (double, double, double, double)[] Rows(params (double, double, double, double)[] rows) => rows;
    void Refused(string text, string message)
    {
      var (writes, opens) = (axis.TransitionWrites, model.Transaction.WriteOpens);
      var answer = model.Read();
      Check((bool?)answer["success"] == false && answer.ToJsonString().Contains(text) && axis.TransitionWrites == writes && model.Transaction.WriteOpens == opens,
        message + ": " + answer.ToJsonString());
    }
    input["corridorHandle"] = corridor.Handle.ToString();
    input["regionGuid"] = region.RegionGUID.ToString();
    input["setName"] = "Bus bay";
    Refused("Give subassembly", "a set needs its subassembly, parameter and rows");
    (input["subassembly"], input["parameter"], input["transitions"]) = ("lane", "width", Rows((40, 60, 5.5, 3.5), (20, 40, 3.5, 5.5)));
    Refused("Several subassemblies fit", "the same name on both sides");
    input["side"] = "right";
    input["checkOnly"] = true;
    var data = model.Read();
    Check((bool?)data["success"] == true && (bool?)data["changed"] == false && (int?)data["setsBefore"] == 0 && (int?)data["setsAfter"] == 1
      && (string?)data["after"]!["parameter"] == "Width" && (string?)data["after"]!["side"] == "Right" && (double?)data["after"]!["transitions"]![0]!["startStation"] == 20
      && axis.TransitionWrites == 0 && model.Transaction.WriteOpens == 0, "a check shows the set in station order and writes nothing: " + data.ToJsonString());
    input["checkOnly"] = false;
    data = model.Read();
    Check((bool?)data["changed"] == true && axis.Transitions!.Count == 1 && axis.Transitions[0].Items.Count == 2 && (double?)axis.Transitions[0].Items[0]!.EndValue == 5.5
      && corridor.Baselines[0].TransitionWrites == 0, "the set is on its baseline: " + data.ToJsonString());
    Refused("already has a transition set", "adding the same name again");

    (input["setName"], input["transitions"], input["interpolation"], input["comment"]) = ("Island", Rows((50, 70, 4, 4)), "cubicin", " Refuge ");
    data = model.Read();
    Check((int?)data["position"] == 1 && (int?)data["overlapCount"] == 1 && (string?)data["overlaps"]![0]!["decides"] == "this set" && (double?)data["overlaps"]![0]!["to"] == 60
      && axis.Transitions![1].Items[0]!.TransitionType == CorridorTransitionType.CubicIn && axis.Transitions[1].Comment == "Refuge", "a later set decides in the overlap: " + data.ToJsonString());
    (input["mode"], input["setName"], input["comment"], input["interpolation"]) = ("replace", "bus BAY", "", "Linear");
    data = model.Read();
    Check((int?)data["position"] == 0 && (string?)data["overlaps"]![0]!["decides"] == "the other set" && (int?)data["before"]!["transitionCount"] == 2 && (int?)data["after"]!["transitionCount"] == 1
      && axis.Transitions![0].Name == "bus BAY" && axis.Transitions[1].Name == "Island", "a replaced set keeps its place: " + data.ToJsonString());
    var writes = axis.TransitionWrites;
    corridor.IsOutOfDate = true;
    Check((bool?)model.Read()["changed"] == false && axis.TransitionWrites == writes && corridor.Rebuilds == 0, "the same set again builds nothing");
    input["side"] = "left";
    data = model.Read();
    Check((int?)data["overlapCount"] == 0, "the other side does not overlap");
    Check((bool?)data["rebuiltAsWell"] == true && corridor.Rebuilds == 1 && (bool?)data["corridorOutOfDate"] == false, "a corridor marked out of date is rebuilt as well");
    (input["mode"], input["setName"]) = ("remove", "none");
    Refused("no transition set with this name", "removing an unknown set");
    input["setName"] = "Bus bay";
    data = model.Read();
    Check((bool?)data["changed"] == true && data["after"] == null && axis.Transitions!.Count == 1 && axis.Transitions[0].Name == "Island", "removed, the other set stays: " + data.ToJsonString());
    input["setName"] = "Island";
    Refused("cannot remove the last one", "Civil 3D keeps the last set");

    (input["mode"], input["setName"], input["side"]) = ("add", "New", "right");
    foreach (var (rows, text) in new[]
    {
      (Rows((5, 20, 3, 4)), "out of the region"), (Rows((80, 95, 3, 4)), "out of the region"), (Rows((30, 30, 3, 4)), "must end after"), (Rows((40, 30, 3, 4)), "must end after"),
      (Rows((20, 40, 3, 4), (39, 50, 4, 5)), "overlap"), (Rows((20, 40, 3, double.NaN)), "finite"),
    })
    {
      input["transitions"] = rows;
      Refused(text, "rows that cannot be right");
    }
    input["transitions"] = Rows((10, 90, 3, 4));
    input["parameter"] = "Lane width";
    Refused("Slope", "the display name is no key, the keys are listed");
    input["parameter"] = "Side";
    Refused("no number parameter", "a list parameter has no transition");
    (input["parameter"], input["interpolation"]) = ("Width", "Round");
    Refused("ReverseParabolic", "the types are listed");
    input["interpolation"] = "Linear";
    input["subassembly"] = "Verge";
    Refused("E3", "the subassemblies are listed");
    kerb.Name = "Lane";
    input["subassembly"] = "E3";
    Refused("knows only name and side", "a handle does not help when Civil 3D cannot tell the two apart");
    kerb.Name = "Kerb";
    axis.OnSetTransitions = kept => kept[0] = new() { Name = "Island", Items = { new(50, 70) } };
    var kept = false;
    try { model.Read(); } catch (InvalidOperationException ex) { kept = ex.Message.Contains("does not keep"); }
    Check(kept, "another set that changed on the way stops the write");
    axis.OnSetTransitions = null;
    corridor.IsReferenceObject = true;
    Refused("data reference", "a referenced corridor");
    corridor.IsReferenceObject = false;
    left.Status = SubassemblyStatus.FileNotFound;
    left.GeometryGenerator = new("Lane", "Lane.pkt", "UseDotNet");
    Refused("Lane.pkt", "a missing file would build an empty subassembly");
    // The stand-in has no transaction that takes the stopped write back, so the name is used up.
    (input["allowMissingSubassemblyFiles"], input["setName"]) = (true, "Newer");
    Check((bool?)model.Read()["changed"] == true && axis.Transitions!.Last().Items[0]!.StartStation == 10, "over the whole region, told to go on");
    CorridorTransitionSet.Parts = null;
    Console.WriteLine("PASS transition sets added, replaced and removed, the others kept, wrong rows and names refused");
  }
}
