---
name: pipe_network_qc
category: pipe_networks
description: Check gravity pipe networks for basic connectivity and invalid-length warnings with bounded examples
requires_write: false
aliases: ["gravitációs csőhálózat kapcsolati és hosszellenőrzése", "gravity pipe network connectivity and invalid-length QC", "gravitációs közműhálózat alapellenőrzése"]
workflow_tags: ["quality_control"]
tested_civil_version: "2025"
validation_summary: "Live 2025.2.6: ran on copies of two designed drawings, with own and with referenced networks, and read every property; the findings were not compared with a second source. Offline: properties that Civil 3D cannot give are named."
parameters:
  - name: networkName
    type: string
    required: false
    description: Optional exact network name filter
  - name: limit
    type: int
    required: false
    description: Maximum networks to return (default 25)
  - name: partLimit
    type: int
    required: false
    description: Maximum pipes and maximum structures inspected per returned network (default 1000 each)
  - name: issueLimit
    type: int
    required: false
    description: Maximum issue examples returned per network (default 25)
---

## Code Template

```csharp
var networkName = "";
var limit = 25;
var partLimit = 1000;
var issueLimit = 25;
if (limit < 1 || partLimit < 1 || issueLimit < 1)
    return new { error = "limits must be at least 1" };

var networks = new List<object>();
var unnamed = new List<string>();
var total = 0;

// Civil 3D cannot give the name of every part, style or reference, most often in a drawing that is
// read from a file. Such a value is null and named, and the check goes on.
T Read<T>(List<string> unreadable, string key, Func<T> value)
{
    try { return value(); }
    catch (System.Exception ex) when (ex is not OperationCanceledException) { unreadable.Add(key); return default; }
}
string HandleOf(ObjectId id) => id.IsNull ? null : id.Handle.ToString();

foreach (ObjectId networkId in CivilDoc.GetPipeNetworkIds())
{
    var network = Transaction.GetObject(networkId, OpenMode.ForRead) as Network;
    if (network == null) continue;
    var unreadable = new List<string>();
    var name = Read(unreadable, "name", () => network.Name);
    if (!string.IsNullOrWhiteSpace(networkName) && unreadable.Count > 0)
    {
        unnamed.Add(network.Handle.ToString());
        continue;
    }
    if (!string.IsNullOrWhiteSpace(networkName)
        && !string.Equals(name, networkName, StringComparison.OrdinalIgnoreCase))
        continue;

    total++;
    if (networks.Count >= limit) continue;

    var pipeIds = network.GetPipeIds();
    var structureIds = network.GetStructureIds();
    var issues = new List<object>();
    var issueCount = 0;
    Action<string, string, Part> addIssue = (code, objectType, part) => {
        issueCount++;
        if (issues.Count < issueLimit)
            issues.Add(new { code, objectType, name = Read(unreadable, objectType + " name", () => part.Name), handle = part.Handle.ToString() });
    };

    var pipesInspected = 0;
    foreach (ObjectId pipeId in pipeIds)
    {
        if (pipesInspected >= partLimit) break;
        var pipe = Transaction.GetObject(pipeId, OpenMode.ForRead) as Pipe;
        if (pipe == null) continue;
        pipesInspected++;

        if (pipe.StartStructureId.IsNull)
            addIssue("PIPE_START_UNCONNECTED", "pipe", pipe);
        if (pipe.EndStructureId.IsNull)
            addIssue("PIPE_END_UNCONNECTED", "pipe", pipe);
        if (double.IsNaN(pipe.Length3D) || double.IsInfinity(pipe.Length3D) || pipe.Length3D <= 0)
            addIssue("PIPE_LENGTH_INVALID", "pipe", pipe);
    }

    var structuresInspected = 0;
    foreach (ObjectId structureId in structureIds)
    {
        if (structuresInspected >= partLimit) break;
        var structure = Transaction.GetObject(structureId, OpenMode.ForRead) as Structure;
        if (structure == null) continue;
        structuresInspected++;

        if (structure.ConnectedPipesCount == 0)
            addIssue("STRUCTURE_DISCONNECTED", "structure", structure);
    }

    networks.Add(new {
        name,
        handle = network.Handle.ToString(),
        partsList = Read(unreadable, "partsList", () => network.PartsListId.IsNull ? null : network.PartsListName),
        partsListHandle = Read(unreadable, "partsListHandle", () => HandleOf(network.PartsListId)),
        referenceSurface = Read(unreadable, "referenceSurface", () => network.ReferenceSurfaceId.IsNull ? null : network.ReferenceSurfaceName),
        referenceSurfaceHandle = Read(unreadable, "referenceSurfaceHandle", () => HandleOf(network.ReferenceSurfaceId)),
        referenceAlignment = Read(unreadable, "referenceAlignment", () => network.ReferenceAlignmentId.IsNull ? null : network.ReferenceAlignmentName),
        referenceAlignmentHandle = Read(unreadable, "referenceAlignmentHandle", () => HandleOf(network.ReferenceAlignmentId)),
        isReference = Read<bool?>(unreadable, "isReference", () => network.IsReferenceObject),
        isReferenceStale = Read<bool?>(unreadable, "isReferenceStale", () => network.IsReferenceStale),
        pipeCount = pipeIds.Count,
        pipesInspected,
        structureCount = structureIds.Count,
        structuresInspected,
        inspectionTruncated = pipeIds.Count > pipesInspected || structureIds.Count > structuresInspected,
        issueCountInInspectedParts = issueCount,
        issuesReturned = issues.Count,
        issuesTruncated = issueCount > issues.Count,
        issues,
        unreadable = unreadable.Distinct().ToList()
    });
}

return new {
    total,
    returned = networks.Count,
    truncated = total > networks.Count,
    limit,
    partLimit,
    issueLimit,
    networkNameFilter = string.IsNullOrWhiteSpace(networkName) ? null : networkName,
    handlesWithoutReadableName = unnamed,
    networks
};
```

## Usage Notes
- Warnings identify basic connectivity or invalid-length conditions; they do not replace hydraulic or design checks
- An unconnected pipe end can be intentional, so review warnings before any correction
- `inspectionTruncated` means the QC counts cover only the inspected subset
- `unreadable` names what Civil 3D could not give for a network, most often the name of its parts list or reference surface in a drawing read with `drawingFile`; the handle next to it still tells whether one is assigned. The connection and length checks do not depend on them
- `handlesWithoutReadableName` lists the networks a `networkName` filter could not judge
