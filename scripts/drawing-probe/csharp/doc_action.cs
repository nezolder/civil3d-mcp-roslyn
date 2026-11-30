// Drawing probe: opens, activates or closes one probe drawing in one of three
// ways, to see which of them Civil 3D accepts from inside an MCP call:
//   idle       after the call's command has ended, from the application's Idle event
//   appContext inside the call, through ExecuteInApplicationContext
//   direct     inside the call, in the command's own (document) context
// Only files named mcp_smoke* are touched. With layerName (a write call) a
// layer is made in the active drawing first, to see what the receipt and the
// save do when the script then switches drawings.
var action = "activate";  // probe-param
var mode = "idle";  // probe-param
var filePath = "";  // probe-param
var layerName = "";  // probe-param

if (!System.IO.Path.GetFileName(filePath ?? "").StartsWith("mcp_smoke", StringComparison.OrdinalIgnoreCase))
    return new { success = false, error = "Only mcp_smoke* drawings are touched." };
if (action != "open" && action != "openReadOnly" && action != "activate" && action != "close")
    return new { success = false, error = "Unknown action." };
if (mode != "idle" && mode != "appContext" && mode != "direct")
    return new { success = false, error = "Unknown mode." };

var manager = Application.DocumentManager;
Document target = null;
foreach (Document doc in manager)
{
    if (string.Equals(doc.Name, filePath, StringComparison.OrdinalIgnoreCase)) target = doc;
}
var opening = action == "open" || action == "openReadOnly";
if (opening && target != null) return new { success = false, error = "The drawing is already open." };
if (!opening && target == null) return new { success = false, error = "The drawing is not open." };
if (opening && !System.IO.File.Exists(filePath)) return new { success = false, error = "File not found." };

var layerCreated = false;
if (!string.IsNullOrEmpty(layerName))
{
    var layers = (LayerTable)Transaction.GetObject(Database.LayerTableId, OpenMode.ForWrite);
    if (!layers.Has(layerName))
    {
        var layer = new LayerTableRecord { Name = layerName };
        layers.Add(layer);
        Transaction.AddNewlyCreatedDBObject(layer, true);
        layerCreated = true;
    }
}

var outcome = new Dictionary<string, object>();
Action work = () =>
{
    var watch = System.Diagnostics.Stopwatch.StartNew();
    try { outcome["isApplicationContext"] = manager.IsApplicationContext; } catch (System.Exception) { }
    try { outcome["cmdNames"] = Application.GetSystemVariable("CMDNAMES") as string; } catch (System.Exception) { }
    try
    {
        if (action == "open") outcome["opened"] = DocumentCollectionExtension.Open(manager, filePath, false)?.Name;
        else if (action == "openReadOnly") outcome["opened"] = DocumentCollectionExtension.Open(manager, filePath, true)?.Name;
        else if (action == "activate") manager.MdiActiveDocument = target;
        else DocumentExtension.CloseAndDiscard(target);
        outcome["ok"] = true;
    }
    catch (System.Exception ex)
    {
        outcome["ok"] = false;
        outcome["error"] = ex.GetType().FullName + ": " + ex.Message;
    }
    outcome["ms"] = watch.ElapsedMilliseconds;
    try { outcome["activeAfter"] = manager.MdiActiveDocument?.Name; } catch (System.Exception) { }
    try { outcome["countAfter"] = manager.Count; } catch (System.Exception) { }
};

var before = manager.MdiActiveDocument?.Name;
string callError = null;
if (mode == "idle")
{
    outcome["pending"] = true;
    AppDomain.CurrentDomain.SetData("mcp_probe_idle", outcome);
    EventHandler handler = null;
    handler = (sender, args) =>
    {
        Application.Idle -= handler;
        work();
        outcome["pending"] = false;
    };
    Application.Idle += handler;
}
else if (mode == "appContext")
{
    try { manager.ExecuteInApplicationContext(data => work(), null); }
    catch (System.Exception ex) { callError = ex.GetType().FullName + ": " + ex.Message; }
}
else
{
    work();
}

string activeAtReturn = null;
try { activeAtReturn = manager.MdiActiveDocument?.Name; } catch (System.Exception) { }
return new
{
    success = true,
    action,
    mode,
    layerCreated,
    before,
    activeAtReturn,
    countAtReturn = manager.Count,
    callError,
    outcome = outcome.ToDictionary(p => p.Key, p => p.Value)
};
