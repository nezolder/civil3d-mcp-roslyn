---
name: insert_georeferenced_images
category: gis
description: Attaches images that have world files (.pgw, .jgw, .tfw, .wld) to model space at their real coordinates, on a given layer, with the source's attribution in the layer description and optionally as text; skips images already attached
requires_write: true
aliases: ["georeferált kép beillesztése világfájllal", "ortofotó alátét beillesztése a rajzba", "insert georeferenced raster images with world files", "attach image tiles as an underlay at their coordinates"]
workflow_tags: ["gis_exchange", "underlay"]
tested_civil_version: "2025"
validation_summary: "Live (Civil 3D 2025): PNG and 30-degree rotated JPEG with world files, checkOnly, write with save; corners match the world files to 0.1 mm, relative paths, draw order, attribution. Decimal comma tested offline only. Raster Design can block preview."
verify_after: "Check the corner coordinates against the world files, image axes and inserted layer. Verify external paths after reopening."
parameters:
  - name: imagePath
    type: string
    required: true
    description: Full path of one image, or of a folder whose images that have a world file are all attached (subfolders are not searched)
  - name: layer
    type: string
    required: true
    description: Layer for the images (and the attribution text); created when missing
  - name: worldDecimalSeparator
    type: string
    required: false
    description: Decimal mark in world files. Use "." (default) or explicitly "," for decimal comma. No grouping.
  - name: attribution
    type: string
    required: false
    description: Attribution text of the source; empty takes "attribution" from source.json in the image folder, if there is one (default "")
  - name: attributionTarget
    type: string
    required: false
    description: Where the attribution goes, layerDescription, mtext, both or none (default "layerDescription")
  - name: textHeight
    type: double
    required: false
    description: Height of the attribution text in drawing units, when it is written as MText (default 2.0)
  - name: fade
    type: int
    required: false
    description: Image fade, 0 to 100 (default 0)
  - name: transparency
    type: bool
    required: false
    description: Turns image transparency on, for PNG images with transparent pixels (default false)
  - name: sendToBack
    type: bool
    required: false
    description: Puts the new images below everything else in the draw order (default true)
  - name: skipExisting
    type: bool
    required: false
    description: Leaves out images whose file is already attached in model space (default true)
  - name: relativePaths
    type: bool
    required: false
    description: Stores the image path relative to the drawing when the image lies in the drawing's folder or below it, so the project folder can move (default true)
  - name: maxImages
    type: int
    required: false
    description: Stops before attaching when more images than this would be attached, 1 to 1000 (default 100)
  - name: checkOnly
    type: bool
    required: false
    description: Checks every image and world file and returns where each image would go, without changing the drawing; use it instead of preview (default false)
---

## Code Template

```csharp
var imagePath = "";
var layer = "";
var worldDecimalSeparator = ".";
var attribution = "";
var attributionTarget = "layerDescription";
var textHeight = 2.0;
var fade = 0;
var transparency = false;
var sendToBack = true;
var skipExisting = true;
var relativePaths = true;
var maxImages = 100;
var checkOnly = false;

if (worldDecimalSeparator != "." && worldDecimalSeparator != ",")
    return RejectWrite("Use . or , for worldDecimalSeparator.");
var worldNumbers = new System.Globalization.NumberFormatInfo { NumberDecimalSeparator = worldDecimalSeparator };
bool ReadWorldNumber(string value, out double result) =>
    double.TryParse(value, System.Globalization.NumberStyles.Float, worldNumbers, out result) && double.IsFinite(result);

// Host access starts here.
var invariant = System.Globalization.CultureInfo.InvariantCulture;
if (string.IsNullOrWhiteSpace(imagePath) || !System.IO.Path.IsPathRooted(imagePath) || imagePath.Any(char.IsControl))
    return RejectWrite("imagePath must be the full path of an image or of a folder.");
if (string.IsNullOrWhiteSpace(layer) || layer != layer.Trim() || layer.Length > 255 || layer.IndexOfAny("<>/\\\":;?*|,=`".ToCharArray()) >= 0)
    return RejectWrite("layer must be a valid layer name.");
var target = (attributionTarget ?? "").Trim().ToLowerInvariant();
if (target != "layerdescription" && target != "mtext" && target != "both" && target != "none")
    return RejectWrite("attributionTarget must be layerDescription, mtext, both or none.");
if (fade < 0 || fade > 100) return RejectWrite("fade must be between 0 and 100.");
if ((target == "mtext" || target == "both") && (double.IsNaN(textHeight) || textHeight <= 0 || textHeight > 1000))
    return RejectWrite("textHeight must be a positive number.");
if (maxImages < 1 || maxImages > 1000) return RejectWrite("maxImages must be between 1 and 1000.");

// World file names: the short form (.pgw), the long form (.pngw) and .wld.
var worldExtensions = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
{
    [".png"] = new[] { ".pgw", ".pngw" },
    [".jpg"] = new[] { ".jgw", ".jpgw" },
    [".jpeg"] = new[] { ".jgw", ".jpegw" },
    [".tif"] = new[] { ".tfw", ".tifw" },
    [".tiff"] = new[] { ".tfw", ".tiffw" },
    [".bmp"] = new[] { ".bpw", ".bmpw" },
};
var worldFileOf = new Func<string, string>(image =>
{
    if (!worldExtensions.TryGetValue(System.IO.Path.GetExtension(image), out var extensions)) return null;
    foreach (var extension in extensions.Concat(new[] { ".wld" }))
    {
        var candidate = System.IO.Path.ChangeExtension(image, extension);
        if (System.IO.File.Exists(candidate)) return candidate;
    }
    return null;
});

var files = new List<string>();
var warnings = new List<string>();
string folder;
if (System.IO.Directory.Exists(imagePath))
{
    folder = System.IO.Path.GetFullPath(imagePath);
    foreach (var file in System.IO.Directory.GetFiles(folder).OrderBy(file => file, StringComparer.OrdinalIgnoreCase))
    {
        if (!worldExtensions.ContainsKey(System.IO.Path.GetExtension(file))) continue;
        if (worldFileOf(file) == null) { warnings.Add(System.IO.Path.GetFileName(file) + " has no world file and was left out."); continue; }
        files.Add(file);
    }
    if (files.Count == 0) return RejectWrite("The folder holds no image with a world file.", new { imagePath = folder });
}
else if (System.IO.File.Exists(imagePath))
{
    var file = System.IO.Path.GetFullPath(imagePath);
    if (!worldExtensions.ContainsKey(System.IO.Path.GetExtension(file)))
        return RejectWrite("Only PNG, JPEG, TIFF and BMP images are attached.");
    if (worldFileOf(file) == null)
        return RejectWrite("The image has no world file next to it (for example .pgw, .jgw, .tfw or .wld).");
    files.Add(file);
    folder = System.IO.Path.GetDirectoryName(file);
}
else return RejectWrite("imagePath does not exist.", new { imagePath });

// The attribution: given, or from source.json beside the images.
var attributionText = (attribution ?? "").Trim();
var attributionFrom = attributionText.Length > 0 ? "parameter" : null;
var sourceFile = System.IO.Path.Combine(folder, "source.json");
if (attributionText.Length == 0 && System.IO.File.Exists(sourceFile))
{
    try
    {
        using var document = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(sourceFile));
        if (document.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object
            && document.RootElement.TryGetProperty("attribution", out var value) && value.ValueKind == System.Text.Json.JsonValueKind.String)
        {
            attributionText = value.GetString().Trim();
            attributionFrom = "source.json";
        }
    }
    catch (System.Text.Json.JsonException) { warnings.Add("source.json could not be read; no attribution was taken from it."); }
}
if (attributionText.Length == 0 && target != "none") warnings.Add("No attribution was given or found; none was written.");

// Images already attached in model space, by full path.
var blockTable = (BlockTable)Transaction.GetObject(Database.BlockTableId, OpenMode.ForRead);
var modelSpace = (BlockTableRecord)Transaction.GetObject(blockTable[BlockTableRecord.ModelSpace], OpenMode.ForRead);
var drawingFolder = Document.IsNamedDrawing ? System.IO.Path.GetDirectoryName(Database.Filename) : null;
var resolve = new Func<string, string>(stored =>
{
    if (string.IsNullOrEmpty(stored)) return "";
    try
    {
        return System.IO.Path.IsPathRooted(stored) || drawingFolder == null
            ? System.IO.Path.GetFullPath(stored)
            : System.IO.Path.GetFullPath(System.IO.Path.Combine(drawingFolder, stored));
    }
    catch (ArgumentException) { return stored; }
});
var attached = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
foreach (ObjectId id in modelSpace)
{
    if (!id.ObjectClass.IsDerivedFrom(RXObject.GetClass(typeof(RasterImage)))) continue;
    var image = (RasterImage)Transaction.GetObject(id, OpenMode.ForRead);
    if (image.ImageDefId.IsNull) continue;
    var existingDefinition = (RasterImageDef)Transaction.GetObject(image.ImageDefId, OpenMode.ForRead);
    attached.Add(resolve(existingDefinition.SourceFileName));
}
var skipped = new List<string>();
if (skipExisting)
{
    skipped = files.Where(file => attached.Contains(file)).Select(System.IO.Path.GetFileName).ToList();
    files = files.Where(file => !attached.Contains(file)).ToList();
}
if (files.Count > maxImages)
    return RejectWrite(files.Count + " images would be attached, more than maxImages " + maxImages + "; nothing was attached.");

// Every world file is read, and every image loaded once outside the drawing, before
// anything changes: a file that cannot be used stops the call with nothing changed.
var world = new Dictionary<string, double[]>(StringComparer.OrdinalIgnoreCase);
var pixels = new Dictionary<string, (double width, double height)>(StringComparer.OrdinalIgnoreCase);
foreach (var file in files)
{
    var worldFile = worldFileOf(file);
    var lines = System.IO.File.ReadAllLines(worldFile).Select(line => line.Trim()).Where(line => line.Length > 0).ToArray();
    var values = new double[6];
    if (lines.Length < 6 || Enumerable.Range(0, 6).Any(index =>
        !ReadWorldNumber(lines[index], out values[index])))
        return RejectWrite(System.IO.Path.GetFileName(worldFile) + " requires six numbers. Check worldDecimalSeparator. Nothing was attached.");
    if (values[0] * -values[3] - values[2] * -values[1] <= 0)
        return RejectWrite(System.IO.Path.GetFileName(worldFile) + " describes a mirrored or flat image, which cannot be placed; nothing was attached.");
    world[file] = values;

    var probe = new RasterImageDef();
    try
    {
        probe.SourceFileName = file;
        probe.Load();
        if (!probe.IsLoaded || probe.Size.X < 1 || probe.Size.Y < 1)
            return RejectWrite(System.IO.Path.GetFileName(file) + " could not be loaded as an image; nothing was attached.");
        pixels[file] = (probe.Size.X, probe.Size.Y);
    }
    catch (Autodesk.AutoCAD.Runtime.Exception exception)
    {
        return RejectWrite(System.IO.Path.GetFileName(file) + " could not be loaded as an image (" + exception.ErrorStatus + "); nothing was attached.");
    }
    finally { probe.Dispose(); }
}

// The world file gives the centre of the upper left pixel (C, F), the pixel size along a
// row (A, D) and down a column (B, E). The image is placed by its lower left corner and two
// vectors along its width and height, so a rotated world file also fits.
var placement = new Func<string, (Point3d lowerLeft, Vector3d alongWidth, Vector3d alongHeight)>(file =>
{
    var values = world[file];
    double a = values[0], d = values[1], b = values[2], e = values[3], c = values[4], f = values[5];
    var (width, height) = pixels[file];
    return (new Point3d(c - 0.5 * a + (height - 0.5) * b, f - 0.5 * d + (height - 0.5) * e, 0),
        new Vector3d(a * width, d * width, 0), new Vector3d(-b * height, -e * height, 0));
});
double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
var describe = new Func<string, Dictionary<string, object>>(file =>
{
    var (lowerLeft, alongWidth, alongHeight) = placement(file);
    foreach (var corner in new[] { lowerLeft, lowerLeft + alongWidth, lowerLeft + alongHeight, lowerLeft + alongWidth + alongHeight })
    {
        minX = Math.Min(minX, corner.X); minY = Math.Min(minY, corner.Y);
        maxX = Math.Max(maxX, corner.X); maxY = Math.Max(maxY, corner.Y);
    }
    var values = world[file];
    return new Dictionary<string, object>
    {
        ["file"] = System.IO.Path.GetFileName(file),
        ["pixels"] = new[] { (int)pixels[file].width, (int)pixels[file].height },
        ["pixelSize"] = Math.Sqrt(values[0] * values[0] + values[1] * values[1]),
        ["rotated"] = Math.Abs(values[2]) > 1e-12 || Math.Abs(values[1]) > 1e-12,
        ["lowerLeft"] = new[] { lowerLeft.X, lowerLeft.Y },
    };
});

var layerTable = (LayerTable)Transaction.GetObject(Database.LayerTableId, OpenMode.ForRead);
if (checkOnly)
{
    var plan = files.Select(describe).ToList();
    return new {
        success = true,
        checkOnly = true, worldDecimalSeparator,
        wouldAttach = plan.Count,
        skippedAlreadyAttached = skipped,
        layer,
        layerExists = layerTable.Has(layer),
        attribution = attributionText.Length > 0 ? attributionText : null,
        attributionFrom,
        extents = plan.Count > 0 ? new { minX, minY, maxX, maxY } : null,
        images = plan,
        warnings
    };
}

// The layer.
var layerCreated = false;
string descriptionBefore = null;
ObjectId layerId;
if (layerTable.Has(layer)) layerId = layerTable[layer];
else
{
    layerTable.UpgradeOpen();
    var record = new LayerTableRecord { Name = layer };
    layerId = layerTable.Add(record);
    Transaction.AddNewlyCreatedDBObject(record, true);
    layerCreated = true;
}
if (attributionText.Length > 0 && (target == "layerdescription" || target == "both"))
{
    var record = (LayerTableRecord)Transaction.GetObject(layerId, OpenMode.ForRead);
    descriptionBefore = record.Description ?? "";
    if (!descriptionBefore.Contains(attributionText))
    {
        var description = descriptionBefore.Length == 0 ? attributionText : descriptionBefore + " | " + attributionText;
        if (description.Length > 255) { description = description.Substring(0, 255); warnings.Add("The layer description was cut at 255 characters."); }
        record.UpgradeOpen();
        record.Description = description;
    }
}

// Each image. From here on a failure must throw: that takes back everything this call did.
var dictionaryId = RasterImageDef.GetImageDictionary(Database);
if (dictionaryId.IsNull) dictionaryId = RasterImageDef.CreateImageDictionary(Database);
var dictionary = (DBDictionary)Transaction.GetObject(dictionaryId, OpenMode.ForWrite);
modelSpace.UpgradeOpen();
var newIds = new ObjectIdCollection();
var inserted = new List<Dictionary<string, object>>();
foreach (var file in files)
{
    var definition = new RasterImageDef();
    var relative = relativePaths && drawingFolder != null
        && file.StartsWith(drawingFolder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
    definition.SourceFileName = relative ? "." + file.Substring(drawingFolder.TrimEnd('\\').Length) : file;
    var key = System.IO.Path.GetFileNameWithoutExtension(file);
    var name = key;
    for (var number = 2; dictionary.Contains(name); number++) name = key + "_" + number.ToString(invariant);
    var definitionId = dictionary.SetAt(name, definition);
    Transaction.AddNewlyCreatedDBObject(definition, true);
    definition.Load();
    if (!definition.IsLoaded)
        throw new InvalidOperationException(System.IO.Path.GetFileName(file) + " could not be loaded from the stored path " + definition.SourceFileName + "; nothing was attached.");

    var (lowerLeft, alongWidth, alongHeight) = placement(file);
    var raster = new RasterImage();
    raster.SetDatabaseDefaults(Database);
    raster.ImageDefId = definitionId;
    raster.Orientation = new CoordinateSystem3d(lowerLeft, alongWidth, alongHeight);
    raster.ShowImage = true;
    raster.Fade = (byte)fade;
    raster.ImageTransparency = transparency;
    raster.SetLayerId(layerId, true);
    modelSpace.AppendEntity(raster);
    Transaction.AddNewlyCreatedDBObject(raster, true);
    RasterImage.EnableReactors(true);
    raster.AssociateRasterDef(definition);
    newIds.Add(raster.ObjectId);

    var row = describe(file);
    row["handle"] = raster.Handle.ToString();
    row["name"] = name;
    row["storedPath"] = definition.SourceFileName;
    inserted.Add(row);
}

string textHandle = null;
if (newIds.Count > 0 && attributionText.Length > 0 && (target == "mtext" || target == "both"))
{
    var text = new MText();
    text.SetDatabaseDefaults(Database);
    text.Contents = attributionText.Replace("\\", "\\\\").Replace("{", "\\{").Replace("}", "\\}");
    text.TextHeight = textHeight;
    text.Attachment = AttachmentPoint.BottomLeft;
    text.Location = new Point3d(minX + textHeight, minY + textHeight, 0);
    text.SetLayerId(layerId, true);
    modelSpace.AppendEntity(text);
    Transaction.AddNewlyCreatedDBObject(text, true);
    textHandle = text.Handle.ToString();
}

if (sendToBack && newIds.Count > 0)
{
    var drawOrder = (DrawOrderTable)Transaction.GetObject(modelSpace.DrawOrderTableId, OpenMode.ForWrite);
    drawOrder.MoveToBottom(newIds);
}

return new {
    success = true,
    attachedCount = inserted.Count, worldDecimalSeparator,
    skippedAlreadyAttached = skipped,
    layer,
    layerCreated,
    attribution = attributionText.Length > 0 ? attributionText : null,
    attributionFrom,
    layerDescriptionBefore = descriptionBefore,
    attributionTextHandle = textHandle,
    extents = inserted.Count > 0 ? new { minX, minY, maxX, maxY } : null,
    images = inserted,
    warnings
};
```

## Usage Notes
- World files default to a decimal point. Set `worldDecimalSeparator: ","` only for decimal-comma input. The setting applies to the whole batch. No thousands grouping is accepted. Verify extents and pixel sizes with `checkOnly`.
- Run through `civil3d_execute` with the usual write inputs (backup, save). Check first with `checkOnly: true`, not with `preview`: where AutoCAD Raster Design is loaded, taking back an attached image (a preview, a failed call, an undo) brings up its "Erasing Image" question, and Civil 3D waits until someone at the computer answers it. Its Image Detach option "Never Detach" turns the question off.
- Every image is loaded once before the drawing changes, so an unreadable file stops the call with nothing changed.
- Every image needs a world file in the drawing's coordinate system: `.pgw`/`.pngw`, `.jgw`/`.jpgw`, `.tfw`/`.tifw`, `.bpw`/`.bmpw` or `.wld` next to it with the same name. AutoCAD does not read GeoTIFF tags, so a GeoTIFF without a world file is left out of a folder and refused as a single file.
- The world file gives the centre of the upper left pixel. The image is placed by its outer corner, so its edges line up with the pixel edges. A rotated world file is placed rotated; a mirrored one stops the call.
- `relativePaths` stores `.\...` paths for images in the drawing's folder or below it, such as a `_gis_cache` folder next to the drawing. Images elsewhere keep their full path.
- With `skipExisting` an image whose file is already attached in model space is not attached again; the result lists it. Draw order puts the new images at the bottom.
- The attribution is added to the layer description, after any text already there and cut at 255 characters. With `mtext` it is also written as text at the lower left corner of the attached images.
- Many large images slow the drawing down; one mosaic per area is better than hundreds of tiles.
