using Autodesk.Civil.DatabaseServices;
using RecipeFixtures;

namespace Autodesk.Civil.DatabaseServices
{
  public class Part : Entity
  {
    /// <summary>Seen in the field, in a drawing read from a file: Civil 3D fails with this message instead of giving a name.</summary>
    public bool NameLost { get; init; }
    public new string Name { get => NameLost ? throw new InvalidOperationException("Retrieve attribute failed") : base.Name; set => base.Name = value; }
  }
  public sealed class Pipe : Part
  {
    public ObjectId StartStructureId { get; init; }
    public ObjectId EndStructureId { get; init; }
    public double Length3D { get; init; } = 10;
  }
  public sealed class Structure : Part
  {
    public int ConnectedPipesCount { get; init; } = 1;
  }
  public sealed class Network : Part
  {
    public List<ObjectId> Pipes { get; } = new();
    public List<ObjectId> Structures { get; } = new();
    public List<ObjectId> GetPipeIds() => Pipes;
    public List<ObjectId> GetStructureIds() => Structures;
    public ObjectId PartsListId { get; init; }
    public string PartsListName => throw new InvalidOperationException("Retrieve attribute failed");
    public ObjectId ReferenceSurfaceId { get; init; }
    public string ReferenceSurfaceName => "Ground";
    public ObjectId ReferenceAlignmentId { get; init; }
    public string ReferenceAlignmentName => "Axis";
  }
}

namespace RecipeFixtures
{
  public sealed partial class CivilDocument
  {
    public List<ObjectId> Networks { get; } = new();
    public List<ObjectId> GetPipeNetworkIds() => Networks;
  }

  internal static partial class Cases
  {
    private static void PipeNetworks(Recipes recipes)
    {
      var model = recipes.Create("pipe_networks/pipe_network_qc");
      var (db, input) = (model.Database, model.Inputs);
      var manhole = db.Add(0x31, new Structure { Name = "M1" });
      var lost = db.Add(0x32, new Structure { NameLost = true, ConnectedPipesCount = 0 });
      var network = new Network { Name = "Storm", PartsListId = new(new(0x40)), ReferenceSurfaceId = new(new(0x41)) };
      network.Structures.AddRange([manhole, lost]);
      network.Pipes.AddRange([db.Add(0x33, new Pipe { Name = "P1", StartStructureId = manhole, EndStructureId = lost }), db.Add(0x34, new Pipe { NameLost = true, StartStructureId = manhole, Length3D = 0 })]);
      model.CivilDoc.Networks.Add(db.Add(0x30, network));
      model.CivilDoc.Networks.Add(db.Add(0x35, new Network { NameLost = true }));

      var data = model.Read();
      var row = data["networks"]![0]!;
      Check((int?)data["total"] == 2 && (int?)row["pipesInspected"] == 2 && (int?)row["structuresInspected"] == 2 && (int?)row["issueCountInInspectedParts"] == 3
        && row["issues"]!.AsArray().Select(i => $"{i!["code"]} {i["handle"]} {i["name"]}").SequenceEqual(["PIPE_END_UNCONNECTED 34 ", "PIPE_LENGTH_INVALID 34 ", "STRUCTURE_DISCONNECTED 32 "]),
        "a part without a readable name does not end the check: " + data.ToJsonString());
      Check(row["partsList"] == null && (string?)row["partsListHandle"] == "40" && (string?)row["referenceSurface"] == "Ground" && row["referenceAlignment"] == null
        && row["unreadable"]!.ToJsonString() == "[\"pipe name\",\"structure name\",\"partsList\"]", "what was not read is named once, no reference is not a failure: " + row.ToJsonString());
      Check(data["networks"]![1]!["name"] == null && data["networks"]![1]!["unreadable"]!.ToJsonString() == "[\"name\"]", "a network without a readable name");
      input["networkName"] = "storm";
      data = model.Read();
      Check((int?)data["total"] == 1 && data["handlesWithoutReadableName"]!.ToJsonString() == "[\"35\"]" && model.Transaction.WriteOpens == 0,
        "a name filter names the network it could not compare: " + data.ToJsonString());
      Console.WriteLine("PASS pipe networks: names and references that Civil 3D cannot give");
    }
  }
}
