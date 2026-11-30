// Drawing probe, read only: put in front of a catalog recipe, it makes the
// recipe read a DWG file in a side database instead of the active drawing, by
// hiding the script variables Database, Transaction and CivilDoc. The side
// database stays open until side_cleanup runs in a later call.
var probeSidePath = "";  // probe-param
if (AppDomain.CurrentDomain.GetData("mcp_probe_side") != null)
    throw new System.InvalidOperationException("An earlier probe side database was not cleaned up.");
var probeSide = new Database(false, true);
probeSide.ReadDwgFile(probeSidePath, FileOpenMode.OpenForReadAndAllShare, true, null);
probeSide.CloseInput(true);
var probeSideTransaction = probeSide.TransactionManager.StartTransaction();
AppDomain.CurrentDomain.SetData("mcp_probe_side", new object[] { probeSideTransaction, probeSide });
var Database = probeSide;
var Transaction = probeSideTransaction;
var CivilDoc = CivilDocument.GetCivilDocument(probeSide);
