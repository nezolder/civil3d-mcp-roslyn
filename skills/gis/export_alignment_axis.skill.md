---
name: export_alignment_axis
category: gis
description: Writes an alignment's centreline as a JSON axis file (raw station, x, y samples, station equations, the drawing's coordinate system) for a separate GIS tool to buffer, clip and report along; changes nothing in the drawing
requires_write: false
aliases: ["nyomvonal tengely kimentése GIS-hez", "tengelyfájl készítése térinformatikai lekéréshez", "export alignment centreline to an axis file", "alignment axis JSON for GIS clip and corridor report"]
workflow_tags: ["gis_exchange", "alignment_export"]
tested_civil_version: "2025"
validation_summary: "Live (Civil 3D 2025): 219 samples on a spiral-arc test alignment with a station equation, 0.07 mm from PointLocation, end station exact, earlier axis file replaced, other JSON file refused; drawing unchanged. Name and export path collision handling tested offline only."
parameters:
  - name: alignmentName
    type: string
    required: true
    description: Exact alignment name
  - name: outputPath
    type: string
    required: false
    description: Full path of the .json file to write; empty writes <drawing folder>\_gis_cache\axis\<drawing>_<alignment>.axis.json, which needs a saved drawing (default "")
  - name: step
    type: double
    required: false
    description: Spacing of the samples between geometry points, 0.1 to 100 drawing units; arcs and spirals are followed at this spacing (default 1.0)
  - name: epsg
    type: int
    required: false
    description: EPSG code of the drawing's coordinate system when the caller knows it; 0 writes null and leaves it to the GIS tool to ask (default 0)
  - name: startStation
    type: double
    required: false
    accepts_station_key: true
    description: Raw station to start at; NaN starts at the alignment start (default NaN)
  - name: endStation
    type: double
    required: false
    accepts_station_key: true
    description: Raw station to end at; NaN ends at the alignment end (default NaN)
---

## Code Template

```csharp
var alignmentName = "";
var outputPath = "";
var step = 1.0;
var epsg = 0;
var startStation = double.NaN;
var endStation = double.NaN;

const int MaxSamples = 200000;
var invariant = System.Globalization.CultureInfo.InvariantCulture;
if (string.IsNullOrWhiteSpace(alignmentName)) return new { success = false, error = "alignmentName is required." };
if (double.IsNaN(step) || step < 0.1 || step > 100)
    return new { success = false, error = "step must be between 0.1 and 100 drawing units." };
if (epsg < 0 || epsg > 999999) return new { success = false, error = "epsg must be a positive EPSG code, or 0 when unknown." };
if (double.IsInfinity(startStation) || double.IsInfinity(endStation))
    return new { success = false, error = "startStation and endStation must be finite, or NaN for the alignment's own ends." };
if (outputPath == null || outputPath.Length > 240 || outputPath.Any(char.IsControl))
    return new { success = false, error = "outputPath must be a full path of at most 240 characters, or empty." };

var alignmentMatches = new List<Alignment>();
foreach (ObjectId id in CivilDoc.GetAlignmentIds())
{
    var candidate = Transaction.GetObject(id, OpenMode.ForRead) as Alignment;
    if (candidate != null && string.Equals(candidate.Name, alignmentName, StringComparison.OrdinalIgnoreCase))
        alignmentMatches.Add(candidate);
}
if (alignmentMatches.Count > 1 && alignmentMatches.Any(item => item.Name == alignmentName))
    alignmentMatches.RemoveAll(item => item.Name != alignmentName);
if (alignmentMatches.Count > 1)
    return new { success = false, error = "Ambiguous alignment name. Check the exact spelling and handles.",
        matches = alignmentMatches.Count, candidates = alignmentMatches.Take(10).Select(item => new { name = item.Name, handle = item.Handle.ToString() }).ToArray() };
var alignment = alignmentMatches.SingleOrDefault();
if (alignment == null) return new { success = false, error = "Alignment not found.", alignmentName };

var first = alignment.StartingStation;
var last = alignment.EndingStation;
var from = double.IsNaN(startStation) ? first : startStation;
var to = double.IsNaN(endStation) ? last : endStation;
if (from < first - 1e-6 || to > last + 1e-6 || to - from < 1e-6)
    return new { success = false, error = "The station range must lie on the alignment and have a length.",
        alignmentStart = first, alignmentEnd = last, startStation = from, endStation = to };
from = Math.Max(from, first);
to = Math.Min(to, last);

// Where the file goes. The default sits next to the drawing, so the GIS tool's cache and
// source log travel with the project folder.
var warnings = new List<string>();
var named = DrawingFile != null || Document.IsNamedDrawing;
string path;
if (outputPath.Length == 0)
{
    if (!named)
        return new { success = false, error = "The drawing is not saved yet; save it first or give outputPath." };
    var invalid = System.IO.Path.GetInvalidFileNameChars();
    var safe = new Func<string, string>(text => new string(text.Select(c => invalid.Contains(c) || c == ' ' ? '_' : c).ToArray()));
    var folder = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Database.Filename), "_gis_cache", "axis");
    path = System.IO.Path.Combine(folder,
        safe(System.IO.Path.GetFileNameWithoutExtension(Database.Filename)) + "_" + safe(alignment.Name) + ".axis.json");
}
else
{
    if (!System.IO.Path.IsPathRooted(outputPath) || !outputPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        return new { success = false, error = "outputPath must be a full path ending in .json." };
    path = System.IO.Path.GetFullPath(outputPath);
}
if (System.IO.File.Exists(path))
{
    // Distinct names such as "A 1" and "A_1" produce the same default path.
    // Only replace an export of this alignment from this named drawing.
    bool sameAxis = false;
    try
    {
        using var stream = System.IO.File.OpenRead(path);
        if (named && stream.Length <= 64 * 1024 * 1024)
        {
            using var previous = System.Text.Json.JsonDocument.Parse(stream);
            var root = previous.RootElement;
            bool Matches(System.Text.Json.JsonElement obj, string key, string expected, StringComparison comparison)
                => obj.ValueKind == System.Text.Json.JsonValueKind.Object && obj.TryGetProperty(key, out var value)
                    && value.ValueKind == System.Text.Json.JsonValueKind.String && string.Equals(value.GetString(), expected, comparison);
            sameAxis = Matches(root, "format", "civil3d-mcp-axis/1", StringComparison.Ordinal)
                && Matches(root, "drawing", Database.Filename, StringComparison.OrdinalIgnoreCase)
                && root.TryGetProperty("source", out var source)
                && Matches(source, "kind", "alignment", StringComparison.Ordinal)
                && Matches(source, "name", alignment.Name, StringComparison.Ordinal)
                && Matches(source, "handle", alignment.Handle.ToString(), StringComparison.OrdinalIgnoreCase)
                && root.TryGetProperty("samples", out var priorSamples) && priorSamples.ValueKind == System.Text.Json.JsonValueKind.Array;
        }
    }
    catch (System.Text.Json.JsonException) { }
    if (!sameAxis)
        return new { success = false, error = "Existing file could not be verified as the same drawing and alignment. Choose another outputPath.", outputPath = path };
    warnings.Add("An earlier axis file was replaced.");
}

// Stations: both ends, every geometry point inside the range, and the step in between.
var stations = new List<double> { from, to };
for (var index = 0; index < alignment.Entities.Count; index++)
{
    var entity = alignment.Entities.GetEntityByOrder(index);
    for (var part = 0; part < entity.SubEntityCount; part++)
    {
        var sub = entity[part];
        foreach (var station in new[] { sub.StartStation, sub.EndStation })
            if (station > from && station < to) stations.Add(station);
    }
}
var firstStep = (long)Math.Ceiling(from / step - 1e-9);
var lastStep = (long)Math.Floor(to / step + 1e-9);
if (lastStep - firstStep > MaxSamples)
    return new { success = false, error = "The range would need more than " + MaxSamples + " samples; use a larger step or a shorter range." };
for (var k = firstStep; k <= lastStep; k++)
{
    var station = k * step;
    if (station > from && station < to) stations.Add(station);
}
stations.Sort();
var kept = new List<double>();
foreach (var station in stations)
    if (kept.Count == 0 || station - kept[kept.Count - 1] > 1e-6) kept.Add(station);
if (kept[kept.Count - 1] < to - 1e-9) kept[kept.Count - 1] = to;

// Coordinates to 0.1 mm; stations exactly, so that a reader never gets a station past the
// alignment's end through rounding.
var number = new Func<double, string>(value => value.ToString("0.####", invariant));
var stationText = new Func<double, string>(value => value.ToString("R", invariant));
var quote = new Func<string, string>(text =>
{
    var builder = new StringBuilder("\"");
    foreach (var c in text ?? "")
    {
        if (c == '"' || c == '\\') builder.Append('\\').Append(c);
        else if (c < ' ') builder.Append("\\u").Append(((int)c).ToString("x4", invariant));
        else builder.Append(c);
    }
    return builder.Append('"').ToString();
});

var unitZone = CivilDoc.Settings.DrawingSettings.UnitZoneSettings;
var drawingCode = unitZone.CoordinateSystemCode ?? "";
var units = unitZone.DrawingUnits.ToString();
if (epsg == 0) warnings.Add("No epsg given: the file says crs.epsg null, and the GIS tool must be told the system.");
if (!units.Equals("Meters", StringComparison.OrdinalIgnoreCase)) warnings.Add("The drawing units are " + units + ", not metres.");

var json = new StringBuilder();
json.Append("{\n  \"format\": \"civil3d-mcp-axis/1\",\n");
json.Append("  \"created\": ").Append(quote(DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", invariant))).Append(",\n");
json.Append("  \"drawing\": ").Append(quote(named ? Database.Filename : "")).Append(",\n");
json.Append("  \"source\": { \"kind\": \"alignment\", \"name\": ").Append(quote(alignment.Name))
    .Append(", \"handle\": ").Append(quote(alignment.Handle.ToString())).Append(" },\n");
json.Append("  \"crs\": { \"epsg\": ").Append(epsg > 0 ? epsg.ToString(invariant) : "null")
    .Append(", \"drawingCode\": ").Append(drawingCode.Length > 0 ? quote(drawingCode) : "null").Append(" },\n");
json.Append("  \"units\": ").Append(quote(units.Equals("Meters", StringComparison.OrdinalIgnoreCase) ? "m" : units)).Append(",\n");
json.Append("  \"step\": ").Append(number(step)).Append(",\n");
json.Append("  \"startStation\": ").Append(stationText(from)).Append(",\n");
json.Append("  \"endStation\": ").Append(stationText(to)).Append(",\n");
json.Append("  \"stationEquations\": [");
var equationCount = 0;
foreach (StationEquation equation in alignment.StationEquations)
{
    json.Append(equationCount++ == 0 ? "\n    " : ",\n    ");
    json.Append("{ \"rawStation\": ").Append(stationText(equation.RawStationBack))
        .Append(", \"stationBack\": ").Append(stationText(equation.StationBack))
        .Append(", \"stationAhead\": ").Append(stationText(equation.StationAhead))
        .Append(", \"increasing\": ").Append(equation.EquationType == StationEquationType.Increasing ? "true" : "false").Append(" }");
}
json.Append(equationCount > 0 ? "\n  ],\n" : "],\n");
json.Append("  \"samples\": [");
double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
for (var index = 0; index < kept.Count; index++)
{
    double x = 0, y = 0;
    alignment.PointLocation(kept[index], 0, ref x, ref y);
    minX = Math.Min(minX, x); minY = Math.Min(minY, y); maxX = Math.Max(maxX, x); maxY = Math.Max(maxY, y);
    json.Append(index == 0 ? "\n    [" : ",\n    [").Append(stationText(kept[index])).Append(", ")
        .Append(number(x)).Append(", ").Append(number(y)).Append(']');
}
json.Append("\n  ]\n}\n");

System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
System.IO.File.WriteAllText(path, json.ToString(), new UTF8Encoding(false));

return new {
    success = true,
    outputPath = path,
    alignmentName = alignment.Name, alignmentHandle = alignment.Handle.ToString(),
    startStation = from,
    endStation = to,
    sampleCount = kept.Count,
    stationEquationCount = equationCount,
    epsg = epsg > 0 ? (int?)epsg : null,
    drawingCoordinateSystem = drawingCode.Length > 0 ? drawingCode : null,
    units,
    extents = new { minX, minY, maxX, maxY },
    bytes = new System.IO.FileInfo(path).Length,
    warnings
};
```

## Usage Notes
- Copy the object name from this drawing. Exact spelling takes priority. A case-insensitive match is accepted only when unique.
- Runs through `civil3d_query`: it reads the alignment and writes one file outside the drawing. Nothing in the drawing changes.
- The file format is `civil3d-mcp-axis/1`: `samples` holds `[raw station, x, y]` rows in the drawing's coordinate system, with rising raw stations. A GIS tool that reports stations converts them to the stations shown in the drawing with `stationEquations`.
- The samples include both ends, every start and end of a line, arc or spiral inside the range, and every multiple of `step`. Arcs and spirals are therefore followed at `step` spacing. Keep `step` small enough for the buffer width the GIS tool will use.
- `epsg` is not guessed. When it is 0 the file says `null`, and the drawing's own coordinate-system code from the Civil 3D drawing settings (`drawingCode`, which can also be empty) is all the GIS tool gets.
- An existing file must be a readable axis/1 export up to 64 MiB from the same saved drawing path and alignment (exact name and handle). For colliding names, changed paths or unsaved drawings, use a fresh `outputPath`.
