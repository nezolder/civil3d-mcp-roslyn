// Drawing probe, read only: closes the side database that side_prefix left
// open (its transaction first), on the main thread.
var held = AppDomain.CurrentDomain.GetData("mcp_probe_side") as object[];
var disposed = 0;
string error = null;
if (held != null)
{
    foreach (var item in held)
    {
        try { (item as IDisposable)?.Dispose(); disposed++; }
        catch (System.Exception ex) { error = ex.GetType().Name + ": " + ex.Message; }
    }
    AppDomain.CurrentDomain.SetData("mcp_probe_side", null);
}
return new
{
    disposed,
    error,
    dbmod = System.Convert.ToInt32(Application.GetSystemVariable("DBMOD"), System.Globalization.CultureInfo.InvariantCulture),
    workingDatabaseIsActive = object.ReferenceEquals(HostApplicationServices.WorkingDatabase, Application.DocumentManager.MdiActiveDocument.Database)
};
