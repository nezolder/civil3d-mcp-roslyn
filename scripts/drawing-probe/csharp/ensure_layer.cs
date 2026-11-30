// Drawing probe, write: makes one layer in the active drawing when it is missing.
var layerName = "";  // probe-param
if (!layerName.StartsWith("MCP_Probe", StringComparison.Ordinal))
    return new { success = false, error = "Only MCP_Probe* layers are made." };
var layers = (LayerTable)Transaction.GetObject(Database.LayerTableId, OpenMode.ForWrite);
var created = false;
if (!layers.Has(layerName))
{
    var layer = new LayerTableRecord { Name = layerName };
    layers.Add(layer);
    Transaction.AddNewlyCreatedDBObject(layer, true);
    created = true;
}
return new { success = true, created, databaseFilename = Database.Filename };
