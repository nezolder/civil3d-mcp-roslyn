// Drawing probe, read only: the documents open in this Civil 3D instance, as
// a script sees them from inside an MCP call.
var inv = System.Globalization.CultureInfo.InvariantCulture;
var manager = Application.DocumentManager;
var active = manager.MdiActiveDocument;
var rows = new List<object>();
foreach (Document doc in manager)
{
    string filename = null, fingerprint = null, error = null;
    try
    {
        filename = doc.Database.Filename;
        fingerprint = doc.Database.FingerprintGuid.ToString();
    }
    catch (System.Exception ex)
    {
        error = ex.GetType().Name + ": " + ex.Message;
    }
    rows.Add(new
    {
        name = doc.Name,
        isActive = object.ReferenceEquals(doc, active),
        isReadOnly = doc.IsReadOnly,
        isNamedDrawing = doc.IsNamedDrawing,
        commandInProgress = doc.CommandInProgress,
        databaseFilename = filename,
        fingerprintGuid = fingerprint,
        error
    });
}
return new
{
    count = manager.Count,
    isApplicationContext = manager.IsApplicationContext,
    documentActivationEnabled = manager.DocumentActivationEnabled,
    dbmod = System.Convert.ToInt32(Application.GetSystemVariable("DBMOD"), inv),
    cmdNames = Application.GetSystemVariable("CMDNAMES") as string,
    activeDatabaseFilename = Database.Filename,
    activeFingerprintGuid = Database.FingerprintGuid.ToString(),
    documents = rows
};
