---
name: plot_view_image
category: drawing
description: Returns a picture of the model space or of a sheet as it would be plotted (extents or a window), so the assistant can look at the drawing
requires_write: false
aliases: ["kép a rajz egy részéről", "lap képe ellenőrzéshez", "picture of the model space or a layout", "plot a window to a PNG image", "nézetkép készítése"]
workflow_tags: ["drawing_view", "quality_control"]
tested_civil_version: "2025"
validation_summary: "Earlier live 2025 checks covered PNG and JPEG, layouts, windows and extents in plan. New driver and model tab options are offline only. Sheet windows and twisted views are unverified. Plotting can raise DBMOD."
parameters:
  - name: layoutName
    type: string
    required: false
    description: Actual layout name. Empty uses the current layout unless modelSpace is true.
  - name: modelSpace
    type: bool
    required: false
    description: Find model space by layout type in any language. Leave layoutName empty.
  - name: listOptions
    type: bool
    required: false
    description: List actual layouts, plot devices and CTB/STB tables without plotting or switching layouts (default false).
  - name: xmin
    type: double
    required: false
    description: Left edge of the window; world coordinates in the model space, paper units on a sheet. NaN on all four edges pictures the extents (default NaN)
  - name: ymin
    type: double
    required: false
    description: Bottom edge of the window (default NaN)
  - name: xmax
    type: double
    required: false
    description: Right edge of the window (default NaN)
  - name: ymax
    type: double
    required: false
    description: Top edge of the window (default NaN)
  - name: maxPixels
    type: int
    required: false
    description: Longer side of the picture in pixels, 320 to 4000; the largest size of the device that does not exceed it is used (default 1600)
  - name: deviceName
    type: string
    required: false
    description: Raster plot device that writes the picture (default "PublishToWeb PNG.pc3")
  - name: imageFormat
    type: string
    required: false
    description: png or jpg for a custom PC3. Empty infers jpg from JPG or JPEG in the device name, otherwise png.
  - name: mediaName
    type: string
    required: false
    description: Exact canonical size on this device. Empty selects a size up to maxPixels. Unrecognized names need device-confirmed pixel units.
  - name: plotStyleTable
    type: string
    required: false
    description: Plot style table (CTB or STB file name) for the picture; empty keeps the one of the layout's page setup (default "")
---

## Code Template

```csharp
var layoutName = "";
var modelSpace = false;
var listOptions = false;
var xmin = double.NaN;
var ymin = double.NaN;
var xmax = double.NaN;
var ymax = double.NaN;
var maxPixels = 1600;
var deviceName = "PublishToWeb PNG.pc3";
var imageFormat = "";
var mediaName = "";
var plotStyleTable = "";

if (modelSpace && !string.IsNullOrEmpty(layoutName))
    return new { success = false, error = "Choose either modelSpace or layoutName." };
if (imageFormat != "" && imageFormat != "jpg" && imageFormat != "png")
    return new { success = false, error = "Use jpg, png or an empty imageFormat." };
if (mediaName == null || mediaName.Any(char.IsControl))
    return new { success = false, error = "mediaName must be a canonical media name or empty." };
if (layoutName == null || layoutName.Length > 255 || layoutName.Any(char.IsControl))
    return new { success = false, error = "layoutName must be a layout name, or empty for the current layout." };
if (string.IsNullOrWhiteSpace(deviceName) || deviceName.Length > 255 || deviceName.Any(char.IsControl)
    || plotStyleTable == null || plotStyleTable.Length > 255 || plotStyleTable.Any(char.IsControl))
    return new { success = false, error = "deviceName is required; plotStyleTable is a plot style table name or empty." };
if (maxPixels < 320 || maxPixels > 4000)
    return new { success = false, error = "maxPixels must be 320..4000." };
var edges = new[] { xmin, ymin, xmax, ymax };
var hasWindow = edges.All(double.IsFinite);
if (!hasWindow && edges.Any(value => !double.IsNaN(value)))
    return new { success = false, error = "Give all four of xmin, ymin, xmax and ymax, or none of them." };
if (hasWindow && (xmax <= xmin || ymax <= ymin))
    return new { success = false, error = "The window needs xmax > xmin and ymax > ymin." };
var extension = imageFormat != "" ? imageFormat :
    deviceName.Contains("jpg", StringComparison.OrdinalIgnoreCase) || deviceName.Contains("jpeg", StringComparison.OrdinalIgnoreCase) ? "jpg" : "png";
var pixelSize = new System.Text.RegularExpressions.Regex(
    @"(?<![\d.,])([1-9][0-9]{0,5})(?:[.,]0+)?[_ ]*[x×][_ ]*([1-9][0-9]{0,5})(?:[.,]0+)?[_ ]*(?:pixels?|px)(?![a-z])",
    System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

// Host access starts here.
var layouts = (DBDictionary)Transaction.GetObject(Database.LayoutDictionaryId, OpenMode.ForRead);
var validator = PlotSettingsValidator.Current;
if (listOptions)
{
    var names = new List<object>();
    foreach (DBDictionaryEntry entry in layouts)
    {
        var item = (Layout)Transaction.GetObject(entry.Value, OpenMode.ForRead);
        names.Add(new { name = item.LayoutName, modelSpace = item.ModelType });
    }
    return new { success = true, layouts = names, devices = validator.GetPlotDeviceList().Cast<string>().ToList(),
        plotStyleTables = validator.GetPlotStyleSheetList().Cast<string>().ToList() };
}
if (Autodesk.AutoCAD.PlottingServices.PlotFactory.ProcessPlotState
    != Autodesk.AutoCAD.PlottingServices.ProcessPlotState.NotPlotting)
    return new { success = false, error = "A plot is already running in Civil 3D. Try again when it has finished." };

var layoutManager = LayoutManager.Current;
var currentLayout = layoutManager.CurrentLayout;
var targetLayout = layoutName.Length == 0 ? currentLayout : layoutName;
if (modelSpace)
{
    var model = (BlockTableRecord)Transaction.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(Database), OpenMode.ForRead);
    var modelLayout = (Layout)Transaction.GetObject(model.LayoutId, OpenMode.ForRead);
    if (!modelLayout.ModelType) return new { success = false, error = "The model layout could not be verified." };
    targetLayout = modelLayout.LayoutName;
}
if (!layouts.Contains(targetLayout))
{
    var known = new List<string>();
    foreach (DBDictionaryEntry entry in layouts) known.Add(entry.Key);
    return new { success = false, error = "The layout was not found.", layoutName = targetLayout, layouts = known };
}
var layout = (Layout)Transaction.GetObject(layouts.GetAt(targetLayout), OpenMode.ForRead);

// The settings are a copy: the page setup stored in the layout is not changed.
using (var settings = new PlotSettings(layout.ModelType))
{
    settings.CopyFrom(layout);
    try
    {
        validator.SetPlotConfigurationName(settings, deviceName, null);
        validator.RefreshLists(settings);
    }
    catch (System.Exception)
    {
        return new
        {
            success = false,
            error = "The plot device was not found on this computer.",
            deviceName,
            devices = validator.GetPlotDeviceList().Cast<string>().ToList(),
        };
    }

    var mediaNames = validator.GetCanonicalMediaNameList(settings).Cast<string>().ToList();
    // A size that lies the way the pictured area does (wide or tall) leaves the least empty margin.
    var wantLandscape = true;
    if (hasWindow)
    {
        wantLandscape = (xmax - xmin) >= (ymax - ymin);
    }
    else
    {
        try
        {
            double spanX, spanY;
            if (layout.ModelType)
            {
                spanX = Database.Extmax.X - Database.Extmin.X;
                spanY = Database.Extmax.Y - Database.Extmin.Y;
            }
            else
            {
                // A sheet lies like its paper. The stored extents of a layout are not kept up to date.
                var paperSize = layout.PlotPaperSize;
                var turned = layout.PlotRotation == PlotRotation.Degrees090 || layout.PlotRotation == PlotRotation.Degrees270;
                spanX = turned ? paperSize.Y : paperSize.X;
                spanY = turned ? paperSize.X : paperSize.Y;
            }
            if (spanX > 0 && spanY > 0 && spanX < 1e19 && spanY < 1e19) wantLandscape = spanX >= spanY;
        }
        catch (System.Exception)
        {
            // A size that cannot be read keeps the wide picture.
        }
    }
    string media = null;
    var mediaFits = false;
    double mediaWidth = 0, mediaHeight = 0;
    foreach (var name in mediaNames)
    {
        if (mediaName != "" && name != mediaName) continue;
        var match = pixelSize.Match(name);
        double width, height;
        if (match.Success)
        {
            width = double.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            height = double.Parse(match.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
        }
        else
        {
            // A custom canonical name may have no unit text. Use only a device-confirmed pixel size.
            if (mediaName == "") continue;
            try
            {
                validator.SetCanonicalMediaName(settings, name);
                if (settings.PlotPaperUnits != PlotPaperUnit.Pixels) continue;
                width = settings.PlotPaperSize.X;
                height = settings.PlotPaperSize.Y;
            }
            catch (System.Exception ex) when (ex is not OperationCanceledException) { continue; }
        }
        if (!(width > 0 && height > 0 && Math.Max(width, height) <= maxPixels)) continue;
        var fits = (width >= height) == wantLandscape;
        if (media == null || (fits && !mediaFits) || (fits == mediaFits && width * height > mediaWidth * mediaHeight))
        {
            mediaFits = fits;
            media = name;
            mediaWidth = width;
            mediaHeight = height;
        }
    }
    if (media == null)
        return new
        {
            success = false,
            error = "No verified pixel size matches. Check deviceName, select an exact mediaName from sizes, or adjust maxPixels.",
            deviceName,
            maxPixels,
            sizes = mediaNames,
        };
    validator.SetPlotConfigurationName(settings, deviceName, media);

    if (plotStyleTable.Length > 0)
    {
        try { validator.SetCurrentStyleSheet(settings, plotStyleTable); }
        catch (System.Exception)
        {
            return new
            {
                success = false,
                error = "The plot style table was not found on this computer.",
                plotStyleTable,
                plotStyleTables = validator.GetPlotStyleSheetList().Cast<string>().ToList(),
            };
        }
    }

    var switched = !string.Equals(currentLayout, targetLayout, StringComparison.OrdinalIgnoreCase);
    var path = NewImagePath(extension);
    var backgroundPlot = Autodesk.AutoCAD.ApplicationServices.Application.GetSystemVariable("BACKGROUNDPLOT");
    var dbmodBefore = Convert.ToInt32(Autodesk.AutoCAD.ApplicationServices.Application.GetSystemVariable("DBMOD"));
    object plottedWindow = null;
    try
    {
        // The plot engine draws the current layout, so another layout is made current for the plot and the old one restored.
        if (switched) layoutManager.CurrentLayout = targetLayout;

        if (hasWindow)
        {
            var low = new Point2d(xmin, ymin);
            var high = new Point2d(xmax, ymax);
            if (layout.ModelType)
            {
                // A plot window is given in the display coordinates of the view; turn the world window into them.
                using var view = Editor.GetCurrentView();
                if (view.ViewDirection.GetNormal().Z < 0.999999)
                    return new { success = false, error = "The model space view is not a plan view; a window can only be pictured from above." };
                var toDisplay = (Matrix3d.Rotation(-view.ViewTwist, view.ViewDirection, view.Target)
                    * Matrix3d.Displacement(view.Target - Point3d.Origin)
                    * Matrix3d.PlaneToWorld(view.ViewDirection)).Inverse();
                var corners = new[]
                {
                    new Point3d(xmin, ymin, 0), new Point3d(xmax, ymin, 0),
                    new Point3d(xmax, ymax, 0), new Point3d(xmin, ymax, 0),
                }.Select(corner => corner.TransformBy(toDisplay)).ToList();
                low = new Point2d(corners.Min(corner => corner.X), corners.Min(corner => corner.Y));
                high = new Point2d(corners.Max(corner => corner.X), corners.Max(corner => corner.Y));
            }
            validator.SetPlotWindowArea(settings, new Extents2d(low, high));
            validator.SetPlotType(settings, Autodesk.AutoCAD.DatabaseServices.PlotType.Window);
            plottedWindow = new { xmin = low.X, ymin = low.Y, xmax = high.X, ymax = high.Y };
        }
        else
        {
            validator.SetPlotType(settings, Autodesk.AutoCAD.DatabaseServices.PlotType.Extents);
        }
        validator.SetUseStandardScale(settings, true);
        validator.SetStdScaleType(settings, StdScaleType.ScaleToFit);
        validator.SetPlotCentered(settings, true);
        validator.SetPlotRotation(settings, PlotRotation.Degrees000);

        var info = new Autodesk.AutoCAD.PlottingServices.PlotInfo { Layout = layout.ObjectId, OverrideSettings = settings };
        new Autodesk.AutoCAD.PlottingServices.PlotInfoValidator
        {
            MediaMatchingPolicy = Autodesk.AutoCAD.PlottingServices.MatchingPolicy.MatchEnabled,
        }.Validate(info);

        // A background plot would return before the file exists.
        Autodesk.AutoCAD.ApplicationServices.Application.SetSystemVariable("BACKGROUNDPLOT", (short)0);
        using (var engine = Autodesk.AutoCAD.PlottingServices.PlotFactory.CreatePublishEngine())
        {
            engine.BeginPlot(null, null);
            engine.BeginDocument(info, Document.Name, null, 1, true, path);
            engine.BeginPage(new Autodesk.AutoCAD.PlottingServices.PlotPageInfo(), info, true, null);
            engine.BeginGenerateGraphics(null);
            engine.EndGenerateGraphics(null);
            engine.EndPage(null);
            engine.EndDocument(null);
            engine.EndPlot(null);
        }
    }
    finally
    {
        Autodesk.AutoCAD.ApplicationServices.Application.SetSystemVariable("BACKGROUNDPLOT", backgroundPlot);
        if (switched) layoutManager.CurrentLayout = currentLayout;
    }

    if (!System.IO.File.Exists(path))
        return new { success = false, error = "The plot ended without writing the picture file.", deviceName, file = path };

    return new
    {
        success = true,
        layout = targetLayout,
        modelSpace = layout.ModelType,
        plotted = hasWindow ? "window" : "extents",
        displayWindow = plottedWindow,
        device = deviceName,
        size = media,
        plotStyleTable = settings.CurrentStyleSheet,
        switchedLayout = switched,
        dbmodBefore,
        dbmodAfter = Convert.ToInt32(Autodesk.AutoCAD.ApplicationServices.Application.GetSystemVariable("DBMOD")),
        file = path,
        picture = ImageFile(path),
    };
}
```

## Usage Notes

- Use `listOptions: true` for a local inventory before choosing a raster `deviceName`, layout or style table. Use `modelSpace: true` with an empty `layoutName` for the model tab in any language. Set `imageFormat` explicitly if the device name does not indicate its file format.

- This is a read-only template: run it with `civil3d_query`. It writes no object; it plots to a picture file and returns that picture next to the JSON result, where `picture` holds its number, type and pixel size.
- Civil 3D can mark the drawing as modified by the plot although no object is written: `dbmodBefore` and `dbmodAfter` show it. In live sessions a picture of the current sheet left `DBMOD` at 0; a picture of the model space raised it (the graphics generation of a model space page does that, with or without Civil objects in the window, and an extents picture also recomputes the drawing extents); making another layout current for the plot raised it further. A write with `requireClean` is refused after that until the drawing is saved, so take pictures after the writes they are meant to check, or expect to save in between.
- The picture comes from the plot engine, not from the screen. It shows what a plot would show: plot style table, lineweights and paper space included, and it does not depend on the zoom or the size of the Civil 3D window.
- Without a window the extents of the layout are pictured: the drawn objects, not the paper. On a sheet that is the content without the empty paper around it, and a sheet whose only content is a missing reference shows just the placeholder text. In the model space one far-away object, such as a block left at the origin, stretches the extents until the picture looks empty; give a window then. For a detail, give `xmin`, `ymin`, `xmax` and `ymax`: world coordinates in the model space, paper units on a sheet. Of the device's sizes the largest one within `maxPixels` that lies like the area (wide or tall; for a sheet like its paper) is used; the picture keeps that size's proportions, so a long narrow window leaves empty margins. Picture such an area in several windows.
- In the model space the lines keep their screen colours unless a plot style table is given. On a white picture, light colours are hard to see; a monochrome table (for example `monochrome.ctb`, when installed) gives black lines.
- `layoutName` other than the current layout makes that layout current for the plot and restores the previous one afterwards (`switchedLayout: true`). On a large drawing this regenerates the view twice.
- The picture files are kept in the plugin's image folder (`file` gives the path) and are removed by the plugin after a day.
- One result can carry at most 4 pictures of 2 MB each. A picture above that is refused with a message; lower `maxPixels` then.
- Limits:
  - A window in the model space needs a plan view (seen from above). A twisted plan view is supported by picturing the box around the turned window.
  - Automatic selection reads px or pixel dimensions from canonical media names. For another naming system pass the exact `mediaName` from `sizes`. The device must report pixel units and a size within `maxPixels`. Verify a new driver with a small plot.
  - A picture of a whole sheet with its paper edge is not offered: plotting the layout area with fit-to-size came out small in a corner in a live session. A window on a sheet was not run live.
  - Nothing here measures: read coordinates and sizes with a query, and use the picture to judge the look.
