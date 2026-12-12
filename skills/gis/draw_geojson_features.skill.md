---
name: draw_geojson_features
category: gis
description: Draws the features of a GeoJSON file in the drawing's coordinate system as polylines and points on layers named from a template, with every feature's attributes in a property set, the source's attribution on the layers, and a guard against drawing the same file twice
requires_write: true
aliases: ["GeoJSON berajzolása attribútumokkal", "térinformatikai vektor rajzba rajzolása property settel", "draw GeoJSON features with property set attributes", "import clipped GIS features as polylines and points"]
workflow_tags: ["gis_exchange", "modeling"]
tested_civil_version: "2025"
validation_summary: "Live (Civil 3D 2025): polygon with hole, two-part line, points with Z; preview, write with save, property set values and types read back from the saved file; repeat refused. Exact fields and layer collision reports tested offline only."
verify_after: "Read sampleHandles. Compare part counts, layers, extents and property sets with the source. Account for skipped features."
parameters:
  - name: geojsonPath
    type: string
    required: true
    description: Full path of a GeoJSON FeatureCollection whose coordinates are already in the drawing's coordinate system
  - name: layer
    type: string
    required: true
    description: Layer name, or a template with {field} placeholders filled from each feature's attributes (for example "GIS-{kind}"); missing layers are created
  - name: epsg
    type: int
    required: false
    description: EPSG code of the drawing's system; when the file names another code nothing is drawn; 0 skips the check (default 0)
  - name: fields
    type: array
    required: false
    description: Keep exact field names. A unique case-insensitive spelling also works. Empty keeps every attribute. Layer keys remain available independently.
  - name: propertySetName
    type: string
    required: false
    description: Property set definition that holds the attributes, created or extended as needed; empty names it GIS_<file name> (default "")
  - name: attributes
    type: bool
    required: false
    description: false draws the geometry only, without a property set (default true)
  - name: attribution
    type: string
    required: false
    description: Attribution text of the source; empty takes "attribution" from <file>.source.json, if there is one (default "")
  - name: attributionTarget
    type: string
    required: false
    description: Where the attribution goes, layerDescription, mtext, both or none (default "layerDescription")
  - name: textHeight
    type: double
    required: false
    description: Height of the attribution text in drawing units, when it is written as MText (default 2.0)
  - name: pointBlock
    type: string
    required: false
    description: Existing block to insert at point features; empty draws AutoCAD POINT entities (default "")
  - name: allowRepeat
    type: bool
    required: false
    description: Draws the file even when objects with this file's attributes already exist on the target layers (default false)
  - name: maxFeatures
    type: int
    required: false
    description: Stops before drawing when the file holds more features than this, 1 to 200000 (default 20000)
  - name: maxLayers
    type: int
    required: false
    description: Stops before drawing when the layer template would give more layers than this, 1 to 500 (default 50)
---

## Code Template

```csharp
var geojsonPath = "";
var layer = "";
var epsg = 0;
var fields = new string[] { };
var propertySetName = "";
var attributes = true;
var attribution = "";
var attributionTarget = "layerDescription";
var textHeight = 2.0;
var pointBlock = "";
var allowRepeat = false;
var maxFeatures = 20000;
var maxLayers = 50;

const long MaxFileBytes = 200L * 1024 * 1024;
var invariant = System.Globalization.CultureInfo.InvariantCulture;
var badName = "<>/\\\":;?*|,=`".ToCharArray();
if (string.IsNullOrWhiteSpace(geojsonPath) || !System.IO.Path.IsPathRooted(geojsonPath) || !System.IO.File.Exists(geojsonPath))
    return RejectWrite("geojsonPath must be the full path of an existing GeoJSON file.");
if (string.IsNullOrWhiteSpace(layer) || layer.Length > 255) return RejectWrite("layer is required.");
var target = (attributionTarget ?? "").Trim().ToLowerInvariant();
if (target != "layerdescription" && target != "mtext" && target != "both" && target != "none")
    return RejectWrite("attributionTarget must be layerDescription, mtext, both or none.");
if ((target == "mtext" || target == "both") && (double.IsNaN(textHeight) || textHeight <= 0 || textHeight > 1000))
    return RejectWrite("textHeight must be a positive number.");
if (maxFeatures < 1 || maxFeatures > 200000) return RejectWrite("maxFeatures must be between 1 and 200000.");
if (maxLayers < 1 || maxLayers > 500) return RejectWrite("maxLayers must be between 1 and 500.");
if (epsg < 0) return RejectWrite("epsg must be an EPSG code, or 0.");
if (fields == null || fields.Any(field => string.IsNullOrWhiteSpace(field)))
    return RejectWrite("fields must hold attribute names, or be empty.");
var path = System.IO.Path.GetFullPath(geojsonPath);
if (new System.IO.FileInfo(path).Length > MaxFileBytes)
    return RejectWrite("The file is larger than 200 MB; clip it to the work area first.");
var fileName = System.IO.Path.GetFileName(path);

System.Text.Json.JsonDocument document;
try { document = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllBytes(path), new System.Text.Json.JsonDocumentOptions { AllowTrailingCommas = true }); }
catch (System.Text.Json.JsonException exception) { return RejectWrite("The file is not valid JSON: " + exception.Message); }
var root = document.RootElement;
if (root.ValueKind != System.Text.Json.JsonValueKind.Object || !root.TryGetProperty("features", out var featureArray)
    || featureArray.ValueKind != System.Text.Json.JsonValueKind.Array)
    return RejectWrite("The file is not a GeoJSON FeatureCollection.");
if (featureArray.GetArrayLength() > maxFeatures)
    return RejectWrite("The file holds " + featureArray.GetArrayLength() + " features, more than maxFeatures " + maxFeatures + "; nothing was drawn.");

// The coordinate system the file states (the old "crs" member), checked against epsg.
var warnings = new List<string>();
int? statedEpsg = null;
if (root.TryGetProperty("crs", out var crs) && crs.ValueKind == System.Text.Json.JsonValueKind.Object
    && crs.TryGetProperty("properties", out var crsProperties) && crsProperties.ValueKind == System.Text.Json.JsonValueKind.Object
    && crsProperties.TryGetProperty("name", out var crsName) && crsName.ValueKind == System.Text.Json.JsonValueKind.String)
{
    var crsText = crsName.GetString();
    var digits = new string(crsText.Reverse().TakeWhile(char.IsDigit).Reverse().ToArray());
    if (crsText.IndexOf("EPSG", StringComparison.OrdinalIgnoreCase) >= 0 && int.TryParse(digits, System.Globalization.NumberStyles.None, invariant, out var code))
        statedEpsg = code;
    else if (crsText.IndexOf("CRS84", StringComparison.OrdinalIgnoreCase) >= 0) statedEpsg = 4326;
}
if (epsg > 0 && statedEpsg.HasValue && statedEpsg.Value != epsg)
    return RejectWrite("The file is in EPSG:" + statedEpsg + ", the drawing in EPSG:" + epsg + "; transform the file first. Nothing was drawn.");
if (!statedEpsg.HasValue) warnings.Add("The file does not name its coordinate system; it is drawn as it is.");

// Read every feature into parts: points and rings or lines of (x, y, z).
var layerKeys = System.Text.RegularExpressions.Regex.Matches(layer, "\\{([^{}]+)\\}")
    .Cast<System.Text.RegularExpressions.Match>().Select(m => m.Groups[1].Value).Distinct(StringComparer.Ordinal).ToList();
var requestedKeys = fields.Concat(layerKeys).Distinct(StringComparer.Ordinal).ToArray();
var needed = fields.Length == 0 ? null : new HashSet<string>(requestedKeys, StringComparer.OrdinalIgnoreCase);
var sourceFields = new HashSet<string>(StringComparer.Ordinal);
var features = new List<(int index, Dictionary<string, System.Text.Json.JsonElement> values, List<(string kind, List<Point3d> points)> parts)>();
var skippedNoGeometry = 0;
var skippedParts = 0;
var unsupported = new Dictionary<string, int>();
var countByType = new Dictionary<string, int>();
var lonLatLike = true;
var anyCoordinate = false;
var readPoint = new Func<System.Text.Json.JsonElement, Point3d?>(position =>
{
    if (position.ValueKind != System.Text.Json.JsonValueKind.Array || position.GetArrayLength() < 2) return null;
    if (position[0].ValueKind != System.Text.Json.JsonValueKind.Number || position[1].ValueKind != System.Text.Json.JsonValueKind.Number) return null;
    var x = position[0].GetDouble();
    var y = position[1].GetDouble();
    var z = position.GetArrayLength() > 2 && position[2].ValueKind == System.Text.Json.JsonValueKind.Number ? position[2].GetDouble() : 0.0;
    if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(z)) return null;
    anyCoordinate = true;
    if (Math.Abs(x) > 180 || Math.Abs(y) > 90) lonLatLike = false;
    return new Point3d(x, y, z);
});
var readLine = new Func<System.Text.Json.JsonElement, List<Point3d>>(positions =>
{
    var points = new List<Point3d>();
    if (positions.ValueKind != System.Text.Json.JsonValueKind.Array) return points;
    foreach (var position in positions.EnumerateArray())
    {
        var point = readPoint(position);
        if (point == null) return new List<Point3d>();
        if (points.Count == 0 || points[points.Count - 1].DistanceTo(point.Value) > 1e-9) points.Add(point.Value);
    }
    return points;
});
var featureIndex = 0;
foreach (var feature in featureArray.EnumerateArray())
{
    var index = featureIndex++;
    if (feature.ValueKind != System.Text.Json.JsonValueKind.Object || !feature.TryGetProperty("geometry", out var geometry)
        || geometry.ValueKind != System.Text.Json.JsonValueKind.Object || !geometry.TryGetProperty("type", out var typeElement)
        || typeElement.ValueKind != System.Text.Json.JsonValueKind.String)
    { skippedNoGeometry++; continue; }
    var type = typeElement.GetString() ?? "";
    // A GeometryCollection has "geometries" instead of "coordinates": it is reported as not drawn.
    if (!geometry.TryGetProperty("coordinates", out var coordinates))
    {
        if (type == "GeometryCollection") unsupported[type] = unsupported.TryGetValue(type, out var collections) ? collections + 1 : 1;
        else skippedNoGeometry++;
        continue;
    }
    var parts = new List<(string kind, List<Point3d> points)>();
    var polygon = new Action<System.Text.Json.JsonElement>(rings =>
    {
        var ring = 0;
        foreach (var positions in rings.EnumerateArray())
        {
            var points = readLine(positions);
            if (points.Count > 1 && points[0].DistanceTo(points[points.Count - 1]) <= 1e-9) points.RemoveAt(points.Count - 1);
            if (points.Count >= 3) parts.Add((ring == 0 ? "ring" : "hole", points)); else skippedParts++;
            ring++;
        }
    });
    switch (type)
    {
        case "Point":
            { var point = readPoint(coordinates); if (point != null) parts.Add(("point", new List<Point3d> { point.Value })); else skippedParts++; break; }
        case "MultiPoint":
            foreach (var position in coordinates.EnumerateArray())
            { var point = readPoint(position); if (point != null) parts.Add(("point", new List<Point3d> { point.Value })); else skippedParts++; }
            break;
        case "LineString":
            { var points = readLine(coordinates); if (points.Count >= 2) parts.Add(("line", points)); else skippedParts++; break; }
        case "MultiLineString":
            foreach (var positions in coordinates.EnumerateArray())
            { var points = readLine(positions); if (points.Count >= 2) parts.Add(("line", points)); else skippedParts++; }
            break;
        case "Polygon":
            polygon(coordinates);
            break;
        case "MultiPolygon":
            foreach (var rings in coordinates.EnumerateArray()) polygon(rings);
            break;
        default:
            unsupported[type] = unsupported.TryGetValue(type, out var seen) ? seen + 1 : 1;
            continue;
    }
    if (parts.Count == 0) { skippedNoGeometry++; continue; }
    countByType[type] = countByType.TryGetValue(type, out var counted) ? counted + 1 : 1;
    var values = new Dictionary<string, System.Text.Json.JsonElement>(StringComparer.Ordinal);
    if (feature.TryGetProperty("properties", out var properties) && properties.ValueKind == System.Text.Json.JsonValueKind.Object)
        foreach (var property in properties.EnumerateObject())
        {
            var key = property.Name;
            sourceFields.Add(key);
            if ((needed == null || needed.Contains(key)) && !values.TryAdd(key, property.Value))
                return RejectWrite("A feature has a repeated JSON key. Resolve the duplicate before importing.", new { index, key });
        }
    features.Add((index, values, parts));
}
if (features.Count == 0)
    return RejectWrite("The file holds no feature that can be drawn.", new { skippedNoGeometry, unsupported });
if (anyCoordinate && lonLatLike)
    return RejectWrite("Every coordinate lies within ±180/±90: the file looks like longitude and latitude, not the drawing's system. Nothing was drawn.");

// GeoJSON keys are case sensitive. Resolve each requested spelling once across the source.
var variants = sourceFields.ToLookup(n => n, StringComparer.OrdinalIgnoreCase);
var resolved = new Dictionary<string, string>(StringComparer.Ordinal);
foreach (var key in requestedKeys)
{
    if (sourceFields.Contains(key)) { resolved[key] = key; continue; }
    var choices = variants[key].ToArray();
    if (choices.Length > 1)
        return RejectWrite("Use an exact field spelling for this ambiguous key.", new { key, choices });
    if (choices.Length == 1) resolved[key] = choices[0];
    else warnings.Add("No drawable feature has the attribute " + key + ".");
}
var keep = fields.Length == 0 ? null :
    new HashSet<string>(fields.Where(resolved.ContainsKey).Select(f => resolved[f]), StringComparer.Ordinal);
var fieldNames = sourceFields.Where(n => keep == null || keep.Contains(n)).ToList();
var fieldType = new Dictionary<string, Autodesk.Aec.PropertyData.DataType>(StringComparer.Ordinal);
foreach (var name in fieldNames)
{
    var present = features.Where(item => item.values.TryGetValue(name, out var value) && value.ValueKind != System.Text.Json.JsonValueKind.Null)
        .Select(item => item.values[name]).ToList();
    var type = Autodesk.Aec.PropertyData.DataType.Text;
    if (present.Count > 0 && present.All(value => value.ValueKind == System.Text.Json.JsonValueKind.Number))
        type = present.All(value => value.TryGetInt32(out _)) ? Autodesk.Aec.PropertyData.DataType.Integer : Autodesk.Aec.PropertyData.DataType.Real;
    else if (present.Count > 0 && present.All(value => value.ValueKind == System.Text.Json.JsonValueKind.True || value.ValueKind == System.Text.Json.JsonValueKind.False))
        type = Autodesk.Aec.PropertyData.DataType.TrueFalse;
    fieldType[name] = type;
}
string TruncateName(string name, int maximum)
{
    if (name.Length <= maximum) return name;
    return name.Substring(0, char.IsHighSurrogate(name[maximum - 1]) ? maximum - 1 : maximum);
}
var propertyName = new Dictionary<string, string>(StringComparer.Ordinal);
var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "GIS_SOURCE", "GIS_FEATURE", "GIS_PART" };
// Assign drawing property names deterministically, even after field selection or a change of row order.
foreach (var name in sourceFields.OrderBy(n => n, StringComparer.Ordinal))
{
    var clean = new string(name.Select(c => badName.Contains(c) || char.IsControl(c) ? '_' : c).ToArray()).Trim();
    if (clean.Length == 0) clean = "FIELD";
    clean = TruncateName(clean, 60);
    var unique = clean;
    for (var number = 2; !usedNames.Add(unique); number++)
    {
        var suffix = "_" + number.ToString(invariant);
        unique = TruncateName(clean, 64 - suffix.Length) + suffix;
    }
    if (keep == null || keep.Contains(name)) propertyName[name] = unique;
}

// Layers from the template.
var text = new Func<System.Text.Json.JsonElement, string>(value => value.ValueKind switch
{
    System.Text.Json.JsonValueKind.String => value.GetString(),
    System.Text.Json.JsonValueKind.Number => value.GetRawText(),
    System.Text.Json.JsonValueKind.True => "true",
    System.Text.Json.JsonValueKind.False => "false",
    System.Text.Json.JsonValueKind.Null => "",
    _ => value.GetRawText(),
});
var layerValueMissing = 0;
var layerOf = new Func<Dictionary<string, System.Text.Json.JsonElement>, string>(values =>
{
    var missing = false;
    var name = System.Text.RegularExpressions.Regex.Replace(layer, "\\{([^{}]+)\\}", match =>
    {
        var found = resolved.TryGetValue(match.Groups[1].Value, out var key)
            && values.TryGetValue(key, out var value) ? text(value) : "";
        if (found.Length == 0) missing = true;
        return found;
    });
    if (missing) layerValueMissing++;
    return name;
});
var layerNames = new Dictionary<int, string>();
var firstLayerText = new Dictionary<string, (string raw, string actual, int index)>(StringComparer.OrdinalIgnoreCase);
var mergedLayerCount = 0;
var layerMergeExamples = new List<object>();
foreach (var item in features)
{
    var original = layerOf(item.values);
    var name = new string(original.Select(c => badName.Contains(c) || char.IsControl(c) ? '_' : c).ToArray()).Trim();
    if (name.Length == 0) name = "GIS";
    name = TruncateName(name, 255);
    if (!firstLayerText.TryGetValue(name, out var first)) firstLayerText.Add(name, (original, name, item.index));
    else if (!string.Equals(first.raw, original, StringComparison.Ordinal))
    {
        name = first.actual;
        mergedLayerCount++;
        if (layerMergeExamples.Count < 10)
            layerMergeExamples.Add(new {
                firstFeature = first.index, feature = item.index, layer = name,
                first = TruncateName(first.raw, 255), original = TruncateName(original, 255),
                truncated = first.raw.Length > 255 || original.Length > 255
            });
    }
    layerNames[item.index] = name;
}
if (mergedLayerCount > 0)
    warnings.Add("Different expanded names share a drawing layer. Check layerMergeExamples before committing.");
if (layerValueMissing > 0)
    warnings.Add("Features with no value for a field of the layer template: " + layerValueMissing + "; that part of their layer name is empty.");
var distinctLayers = layerNames.Values.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
if (distinctLayers.Count > maxLayers)
    return RejectWrite("The layer template gives " + distinctLayers.Count + " layers, more than maxLayers " + maxLayers + "; nothing was drawn.");

// The attribution: given, or from <file>.source.json.
var attributionText = (attribution ?? "").Trim();
var attributionFrom = attributionText.Length > 0 ? "parameter" : null;
if (attributionText.Length == 0 && System.IO.File.Exists(path + ".source.json"))
{
    try
    {
        using var source = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(path + ".source.json"));
        if (source.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object
            && source.RootElement.TryGetProperty("attribution", out var value) && value.ValueKind == System.Text.Json.JsonValueKind.String)
        { attributionText = value.GetString().Trim(); attributionFrom = "source.json"; }
    }
    catch (System.Text.Json.JsonException) { warnings.Add(fileName + ".source.json could not be read; no attribution was taken from it."); }
}
if (attributionText.Length == 0 && target != "none") warnings.Add("No attribution was given or found; none was written.");

var blockTable = (BlockTable)Transaction.GetObject(Database.BlockTableId, OpenMode.ForRead);
var modelSpace = (BlockTableRecord)Transaction.GetObject(blockTable[BlockTableRecord.ModelSpace], OpenMode.ForRead);
var blockId = ObjectId.Null;
if (!string.IsNullOrWhiteSpace(pointBlock))
{
    if (!blockTable.Has(pointBlock)) return RejectWrite("The block " + pointBlock + " does not exist in the drawing.");
    blockId = blockTable[pointBlock];
}

// The property set definition.
var definitionName = (propertySetName ?? "").Trim();
if (definitionName.Length == 0)
    definitionName = "GIS_" + new string(System.IO.Path.GetFileNameWithoutExtension(path).Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray());
definitionName = TruncateName(definitionName, 64);
var definitionId = ObjectId.Null;
var definitionCreated = false;
var propertiesAdded = new List<string>();
var propertyTypes = new Dictionary<string, Autodesk.Aec.PropertyData.DataType>(StringComparer.OrdinalIgnoreCase);
var dictionary = new Autodesk.Aec.PropertyData.DatabaseServices.DictionaryPropertySetDefinitions(Database);
if (attributes)
{
    if (dictionary.Has(definitionName, Transaction)) definitionId = dictionary.GetAt(definitionName);

    // Objects from this file already on the target layers: drawing the file twice is refused.
    if (!definitionId.IsNull && !allowRepeat)
    {
        var targetLayers = new HashSet<string>(distinctLayers, StringComparer.OrdinalIgnoreCase);
        var already = 0;
        foreach (ObjectId id in modelSpace)
        {
            var entity = Transaction.GetObject(id, OpenMode.ForRead) as Autodesk.AutoCAD.DatabaseServices.Entity;
            if (entity == null || !targetLayers.Contains(entity.Layer) || entity.ExtensionDictionary.IsNull) continue;
            foreach (ObjectId setId in Autodesk.Aec.PropertyData.DatabaseServices.PropertyDataServices.GetPropertySets(entity))
            {
                var set = (Autodesk.Aec.PropertyData.DatabaseServices.PropertySet)Transaction.GetObject(setId, OpenMode.ForRead);
                if (set.PropertySetDefinition != definitionId) continue;
                var sourceId = set.PropertyNameToId("GIS_SOURCE");
                if (sourceId >= 0 && string.Equals(set.GetAt(sourceId) as string, fileName, StringComparison.OrdinalIgnoreCase)) already++;
            }
        }
        if (already > 0)
            return RejectWrite(already + " objects on the target layers already hold attributes from " + fileName + "; set allowRepeat to draw it again. Nothing was drawn.");
    }

    Autodesk.Aec.PropertyData.DatabaseServices.PropertySetDefinition definition;
    if (definitionId.IsNull)
    {
        definition = new Autodesk.Aec.PropertyData.DatabaseServices.PropertySetDefinition();
        definition.SetToStandard(Database);
        definition.SubSetDatabaseDefaults(Database);
        definition.Description = "Attributes of GIS features drawn from " + fileName;
        var appliesTo = new System.Collections.Specialized.StringCollection();
        appliesTo.AddRange(new[] { "AcDbPolyline", "AcDbPoint", "AcDbBlockReference" });
        definition.SetAppliesToFilter(appliesTo, false);
        dictionary.AddNewRecord(definitionName, definition);
        Transaction.AddNewlyCreatedDBObject(definition, true);
        definitionId = definition.ObjectId;
        definitionCreated = true;
    }
    else definition = (Autodesk.Aec.PropertyData.DatabaseServices.PropertySetDefinition)Transaction.GetObject(definitionId, OpenMode.ForWrite);

    var wanted = new List<(string name, Autodesk.Aec.PropertyData.DataType type)>
    {
        ("GIS_SOURCE", Autodesk.Aec.PropertyData.DataType.Text),
        ("GIS_FEATURE", Autodesk.Aec.PropertyData.DataType.Integer),
        ("GIS_PART", Autodesk.Aec.PropertyData.DataType.Text),
    };
    wanted.AddRange(fieldNames.Select(name => (propertyName[name], fieldType[name])));
    foreach (var (name, type) in wanted)
    {
        if (definition.Definitions.IndexOf(name) >= 0) continue;
        var property = new Autodesk.Aec.PropertyData.DatabaseServices.PropertyDefinition();
        property.SetToStandard(Database);
        property.SubSetDatabaseDefaults(Database);
        property.Name = name;
        property.DataType = type;
        definition.Definitions.Add(property);
        propertiesAdded.Add(name);
    }
    foreach (Autodesk.Aec.PropertyData.DatabaseServices.PropertyDefinition property in definition.Definitions)
        propertyTypes[property.Name] = property.DataType;
}

// The layers.
var layerTable = (LayerTable)Transaction.GetObject(Database.LayerTableId, OpenMode.ForRead);
var layerIds = new Dictionary<string, ObjectId>(StringComparer.OrdinalIgnoreCase);
var layersCreated = new List<string>();
foreach (var name in distinctLayers)
{
    if (layerTable.Has(name)) { layerIds[name] = layerTable[name]; continue; }
    if (!layerTable.IsWriteEnabled) layerTable.UpgradeOpen();
    var record = new LayerTableRecord { Name = name };
    layerIds[name] = layerTable.Add(record);
    Transaction.AddNewlyCreatedDBObject(record, true);
    layersCreated.Add(name);
}
if (attributionText.Length > 0 && (target == "layerdescription" || target == "both"))
    foreach (var layerId in layerIds.Values)
    {
        var record = (LayerTableRecord)Transaction.GetObject(layerId, OpenMode.ForRead);
        var before = record.Description ?? "";
        if (before.Contains(attributionText)) continue;
        var description = before.Length == 0 ? attributionText : before + " | " + attributionText;
        if (description.Length > 255) { description = description.Substring(0, 255); warnings.Add("The description of layer " + record.Name + " was cut at 255 characters."); }
        record.UpgradeOpen();
        record.Description = description;
    }

// Draw.
modelSpace.UpgradeOpen();
var created = new Dictionary<string, int>();
var valuesNotSet = 0;
var handles = new List<string>();
double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
foreach (var item in features)
{
    var layerId = layerIds[layerNames[item.index]];
    var hole = 0;
    foreach (var (kind, points) in item.parts)
    {
        Autodesk.AutoCAD.DatabaseServices.Entity entity;
        if (kind == "point")
        {
            entity = blockId.IsNull ? (Autodesk.AutoCAD.DatabaseServices.Entity)new DBPoint(points[0]) : new BlockReference(points[0], blockId);
        }
        else
        {
            var polyline = new Autodesk.AutoCAD.DatabaseServices.Polyline();
            for (var vertex = 0; vertex < points.Count; vertex++)
                polyline.AddVertexAt(vertex, new Point2d(points[vertex].X, points[vertex].Y), 0, 0, 0);
            polyline.Closed = kind != "line";
            entity = polyline;
        }
        entity.SetDatabaseDefaults(Database);
        entity.SetLayerId(layerId, true);
        modelSpace.AppendEntity(entity);
        Transaction.AddNewlyCreatedDBObject(entity, true);
        var typeName = entity.GetType().Name;
        created[typeName] = created.TryGetValue(typeName, out var made) ? made + 1 : 1;
        if (handles.Count < 10) handles.Add(entity.Handle.ToString());
        foreach (var point in points)
        {
            minX = Math.Min(minX, point.X); minY = Math.Min(minY, point.Y);
            maxX = Math.Max(maxX, point.X); maxY = Math.Max(maxY, point.Y);
        }
        if (!attributes) continue;

        Autodesk.Aec.PropertyData.DatabaseServices.PropertyDataServices.AddPropertySet(entity, definitionId);
        var set = (Autodesk.Aec.PropertyData.DatabaseServices.PropertySet)Transaction.GetObject(
            Autodesk.Aec.PropertyData.DatabaseServices.PropertyDataServices.GetPropertySet(entity, definitionId), OpenMode.ForWrite);
        set.SetAt(set.PropertyNameToId("GIS_SOURCE"), fileName);
        set.SetAt(set.PropertyNameToId("GIS_FEATURE"), item.index);
        set.SetAt(set.PropertyNameToId("GIS_PART"), kind == "hole" ? "hole " + (++hole).ToString(invariant) : kind);
        foreach (var pair in item.values)
        {
            if (!propertyName.ContainsKey(pair.Key) || pair.Value.ValueKind == System.Text.Json.JsonValueKind.Null) continue;
            var id = set.PropertyNameToId(propertyName[pair.Key]);
            var type = propertyTypes[propertyName[pair.Key]];
            var value = pair.Value;
            if (type == Autodesk.Aec.PropertyData.DataType.Integer && value.ValueKind == System.Text.Json.JsonValueKind.Number && value.TryGetInt32(out var whole))
                set.SetAt(id, whole);
            else if (type == Autodesk.Aec.PropertyData.DataType.Real && value.ValueKind == System.Text.Json.JsonValueKind.Number)
                set.SetAt(id, value.GetDouble());
            else if (type == Autodesk.Aec.PropertyData.DataType.TrueFalse && (value.ValueKind == System.Text.Json.JsonValueKind.True || value.ValueKind == System.Text.Json.JsonValueKind.False))
                set.SetAt(id, value.GetBoolean());
            else if (type == Autodesk.Aec.PropertyData.DataType.Text)
                set.SetAt(id, text(value));
            else valuesNotSet++;
        }
    }
}
if (valuesNotSet > 0) warnings.Add(valuesNotSet + " values did not fit the type of an existing property and were left empty.");

string textHandle = null;
if (attributionText.Length > 0 && (target == "mtext" || target == "both"))
{
    var mtext = new MText();
    mtext.SetDatabaseDefaults(Database);
    mtext.Contents = attributionText.Replace("\\", "\\\\").Replace("{", "\\{").Replace("}", "\\}");
    mtext.TextHeight = textHeight;
    mtext.Attachment = AttachmentPoint.BottomLeft;
    mtext.Location = new Point3d(minX, minY - 2 * textHeight, 0);
    mtext.SetLayerId(layerIds[distinctLayers[0]], true);
    modelSpace.AppendEntity(mtext);
    Transaction.AddNewlyCreatedDBObject(mtext, true);
    textHandle = mtext.Handle.ToString();
}

return new {
    success = true,
    file = path,
    statedEpsg,
    featuresRead = featureIndex,
    featuresDrawn = features.Count,
    featuresByType = countByType,
    skippedNoGeometry,
    skippedParts,
    unsupported,
    created,
    sampleHandles = handles,
    layers = distinctLayers,
    layersCreated,
    mergedLayerCount, layerMergeExamples,
    propertySet = attributes ? definitionName : null,
    propertySetCreated = definitionCreated,
    propertiesAdded,
    fields = fieldNames.Select(name => new { field = name, property = propertyName[name], type = fieldType[name].ToString() }),
    attribution = attributionText.Length > 0 ? attributionText : null,
    attributionFrom,
    attributionTextHandle = textHandle,
    extents = new { minX, minY, maxX, maxY },
    warnings
};
```

## Usage Notes
- Run through `civil3d_execute` with the usual write inputs. Run `preview: true` first: it reads the file, checks the system, the layers and the property set, and counts what would be drawn without keeping anything (proven live: the preview left nothing).
- A feature without geometry is counted in `skippedNoGeometry`; a GeometryCollection or any other type not listed here is counted in `unsupported` and not drawn.
- The file must already be in the drawing's coordinate system. The recipe does not transform. Give `epsg` so that a file naming another system is refused. A file whose coordinates all look like longitude and latitude is refused.
- Points become AutoCAD POINT entities, or `pointBlock` references; their Z is kept. Lines become polylines, and every polygon ring becomes a closed polyline at elevation 0. A multi-part feature gives one object per part, all with the same attributes. `GIS_PART` says `point`, `line`, `ring` or `hole N`.
- `fields` controls the properties written. Layer placeholders can read additional fields. Key matching prefers exact spelling, with a case-insensitive fallback only when unique in the whole drawable source. A property for `Code` can coexist with `code` via a distinct drawing name. Compare the returned `fields` mapping with any existing definition before reuse.
- Check `mergedLayerCount` in a preview. This counts features whose expanded layer text differs from the first text mapped to the same drawing layer after cleaning, truncation or case folding. `layerMergeExamples` shows up to ten pairs of feature indices and the first 255 UTF-16 units of each name, without splitting surrogate pairs. Change the layer template or the source grouping if these features should stay separate.
- Attributes go into one property set definition. `GIS_SOURCE` holds the file name and `GIS_FEATURE` the feature's position in the file. Each attribute becomes a property of its own type: whole numbers become Integer, other numbers Real, true/false TrueFalse, everything else Text. Characters that are not allowed in names become `_`. An existing definition gets the missing properties added; a value that does not fit an existing property's type stays empty and is counted.
- The values show in the Properties palette on the Extended Data tab, under Property Sets (seen live), and are read with `PropertyDataServices`.
- Attributes are not written as Map 3D Object Data: that API has no public package to compile against. It does work inside the same transaction, so a one-off script can add Object Data where an export needs it.
- Before drawing, the recipe checks the target layers for objects that already carry this file's `GIS_SOURCE` in this definition, and refuses when there are any. Set `allowRepeat` only on purpose.
- The attribution is added to the description of every target layer; with `mtext` it is also written under the lower left corner of the drawn features.
