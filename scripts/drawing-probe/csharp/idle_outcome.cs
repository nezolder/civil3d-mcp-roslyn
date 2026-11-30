// Drawing probe, read only: what the Idle handler of the last doc_action call
// (mode idle) noted down.
var outcome = AppDomain.CurrentDomain.GetData("mcp_probe_idle") as Dictionary<string, object>;
return new
{
    found = outcome != null,
    outcome = outcome?.ToDictionary(p => p.Key, p => p.Value),
    activeNow = Application.DocumentManager.MdiActiveDocument?.Name,
    count = Application.DocumentManager.Count
};
