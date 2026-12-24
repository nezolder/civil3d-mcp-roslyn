---
name: export_landxml
category: gis
description: Write chosen alignments with their profiles, TIN surfaces and COGO point groups to a LandXML 1.2 file for machine control, survey or other design software, and check the written geometry against the drawing; changes nothing in the drawing
requires_write: false
aliases: ["LandXML export", "nyomvonal és hossz-szelvény kiadása LandXML fájlba", "terepmodell exportálása LandXML formátumba", "LandXML átadása kitűzéshez, gépvezérléshez", "export alignment, profile and TIN surface to LandXML", "write a LandXML file for machine control"]
workflow_tags: ["gis_exchange", "alignment_export", "surface_export"]
tested_civil_version: "2025"
validation_summary: "Live 2025.2.6: plan within 0.001 mm and profile within 0.0001 mm of the drawing, spirals included; Civil 3D imported the surface unchanged; 124 files valid against the official 1.2 schema. Import of alignments and other software unverified."
parameters:
  - name: outputPath
    type: string
    required: true
    description: Full path of the .xml file to write
  - name: alignmentHandles
    type: array
    required: false
    description: Hex handles of the alignments to export; with no handles and no point groups at all the reply lists what the drawing has
  - name: profiles
    type: string
    required: false
    description: design writes the design profiles of these alignments, all also the surface profiles, none neither (default "design")
  - name: surfaceHandles
    type: array
    required: false
    description: Hex handles of the TIN surfaces to export with their visible triangles
  - name: pointGroupNames
    type: array
    required: false
    description: Exact names of the COGO point groups to export
  - name: epsg
    type: int
    required: false
    description: EPSG code of the drawing's coordinate system when the caller knows it; 0 leaves it out (default 0)
  - name: surfaceDecimals
    type: int
    required: false
    description: Decimals of surface and point coordinates, 2 to 8; alignments and profiles always get 8 (default 4)
  - name: maxFaces
    type: int
    required: false
    description: Refuse when the surfaces have more visible triangles together, 1 to 3000000 (default 500000)
  - name: overwrite
    type: bool
    required: false
    description: Replace an existing file, which must be a LandXML file itself (default false)
---

## Code Template

```csharp
var outputPath = "";
var alignmentHandles = new string[] { };
var profiles = "design";
var surfaceHandles = new string[] { };
var pointGroupNames = new string[] { };
var epsg = 0;
var surfaceDecimals = 4;
var maxFaces = 500000;
var overwrite = false;

const string Schema = "http://www.landxml.org/schema/LandXML-1.2";
var invariant = System.Globalization.CultureInfo.InvariantCulture;
alignmentHandles ??= new string[] { };
surfaceHandles ??= new string[] { };
pointGroupNames ??= new string[] { };
if (!new[] { "design", "all", "none" }.Contains(profiles)) return new { success = false, error = "profiles is design, all or none." };
if (epsg < 0 || epsg > 999999) return new { success = false, error = "epsg must be a positive EPSG code, or 0 when unknown." };
if (surfaceDecimals < 2 || surfaceDecimals > 8 || maxFaces < 1 || maxFaces > 3000000)
    return new { success = false, error = "surfaceDecimals must be 2-8 and maxFaces 1-3000000." };
var path = (outputPath ?? "").Trim();
if (path.Length == 0 || path.Length > 240 || path.Any(char.IsControl) || !System.IO.Path.IsPathRooted(path)
    || !path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
    return new { success = false, error = "outputPath must be a full path of at most 240 characters ending in .xml." };
if (alignmentHandles.Concat(surfaceHandles).Any(string.IsNullOrWhiteSpace) || pointGroupNames.Any(string.IsNullOrWhiteSpace))
    return new { success = false, error = "Handles and point group names must not be empty." };

// Host access starts here.
ObjectId Resolve(string text) =>
    long.TryParse(text.Trim(), System.Globalization.NumberStyles.HexNumber, invariant, out var value) && value > 0
        && Database.TryGetObjectId(new Handle(value), out var id) && !id.IsErased ? id : ObjectId.Null;
if (alignmentHandles.Length + surfaceHandles.Length + pointGroupNames.Length == 0)
    return new
    {
        success = false, error = "Choose what to export.",
        alignments = CivilDoc.GetAlignmentIds().Cast<ObjectId>().Take(60).Select(id => (Alignment)Transaction.GetObject(id, OpenMode.ForRead))
            .Select(a => new { handle = a.Handle.ToString(), name = a.Name }).ToList(),
        surfaces = CivilDoc.GetSurfaceIds().Cast<ObjectId>().Take(60).Select(id => Transaction.GetObject(id, OpenMode.ForRead) as TinSurface).Where(s => s != null)
            .Select(s => new { handle = s.Handle.ToString(), name = s.Name }).ToList(),
        pointGroups = CivilDoc.PointGroups.Cast<ObjectId>().Take(60).Select(id => ((PointGroup)Transaction.GetObject(id, OpenMode.ForRead)).Name).ToList()
    };
path = System.IO.Path.GetFullPath(path);
if (!System.IO.Directory.Exists(System.IO.Path.GetDirectoryName(path))) return new { success = false, error = "The folder of outputPath does not exist.", outputPath = path };
var replaced = System.IO.File.Exists(path);
if (replaced)
{
    var isLandXml = false;
    try
    {
        using var existing = System.Xml.XmlReader.Create(path, new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Prohibit, XmlResolver = null });
        existing.MoveToContent();
        isLandXml = existing.LocalName == "LandXML";
    }
    catch (System.Xml.XmlException) { }
    if (!overwrite || !isLandXml)
        return new { success = false, error = isLandXml ? "The file exists. Choose another outputPath or set overwrite." : "The existing file is not a LandXML file and is not replaced.", outputPath = path };
}

var axes = new List<Alignment>();
foreach (var handle in alignmentHandles.Distinct(StringComparer.OrdinalIgnoreCase))
{
    var id = Resolve(handle);
    var alignment = id.IsNull ? null : Transaction.GetObject(id, OpenMode.ForRead) as Alignment;
    if (alignment == null) return new { success = false, error = "Not an alignment.", handle };
    axes.Add(alignment);
}
var surfaces = new List<TinSurface>();
foreach (var handle in surfaceHandles.Distinct(StringComparer.OrdinalIgnoreCase))
{
    var id = Resolve(handle);
    var surface = id.IsNull ? null : Transaction.GetObject(id, OpenMode.ForRead) as TinSurface;
    if (surface == null) return new { success = false, error = "Not a TIN surface; grid and volume surfaces are not exported.", handle };
    surfaces.Add(surface);
}
var groups = new List<PointGroup>();
if (pointGroupNames.Length > 0)
{
    var all = CivilDoc.PointGroups.Cast<ObjectId>().Select(id => (PointGroup)Transaction.GetObject(id, OpenMode.ForRead)).ToList();
    foreach (var name in pointGroupNames.Distinct(StringComparer.Ordinal))
    {
        var group = all.FirstOrDefault(g => string.Equals(g.Name, name, StringComparison.Ordinal));
        if (group == null) return new { success = false, error = "Unknown point group.", name, available = all.Take(60).Select(g => g.Name).ToList() };
        groups.Add(group);
    }
}

var warnings = new List<string>();
var written = new SortedDictionary<string, int>(StringComparer.Ordinal);
string Fixed(double value, int decimals)
{
    if (!double.IsFinite(value)) throw new InvalidOperationException("A coordinate or length is not a finite number.");
    var rounded = Math.Round(value, decimals);
    return (rounded == 0 ? 0 : rounded).ToString("0." + new string('#', decimals), invariant);
}
string Fine(double value) => Fixed(value, 8);
string Coarse(double value) => Fixed(value, surfaceDecimals);
string Clean(string text) => new string((text ?? "").Select(c => System.Xml.XmlConvert.IsXmlChar(c) ? c : '_').ToArray());

var spiralNames = new Dictionary<SpiralType, string>
{
    [SpiralType.Clothoid] = "clothoid", [SpiralType.Bloss] = "bloss", [SpiralType.BiQuadratic] = "biquadratic", [SpiralType.Sinusoidal] = "sinusoid",
    [SpiralType.SineHalfWave] = "sineHalfWave", [SpiralType.CubicParabola] = "cubicParabola", [SpiralType.JapaneseCubic] = "japaneseCubic"
};
var alignmentReports = new List<object>();
var surfaceReports = new List<object>();
var pointReports = new List<object>();
var unit = CivilDoc.Settings.DrawingSettings.UnitZoneSettings;
var metric = unit.DrawingUnits.ToString() == "Meters";
var drawingCode = unit.CoordinateSystemCode ?? "";
if (epsg == 0) warnings.Add("No epsg given: tell the receiver the coordinate system.");

// The whole file is made in memory first, so that a failure leaves no half-written file.
var buffer = new System.IO.MemoryStream();
using (var xml = System.Xml.XmlWriter.Create(buffer, new System.Xml.XmlWriterSettings { Indent = true, IndentChars = " ", Encoding = new UTF8Encoding(false) }))
{
    void Open(string name, params (string key, string value)[] attributes)
    {
        xml.WriteStartElement(name, Schema);
        written[name] = written.TryGetValue(name, out var n) ? n + 1 : 1;
        foreach (var a in attributes) if (a.value != null) xml.WriteAttributeString(a.key, a.value);
    }
    void Close() => xml.WriteEndElement();
    void Text(string name, string value, params (string key, string value)[] attributes) { Open(name, attributes); xml.WriteString(value); Close(); }
    // LandXML writes a plan position as northing, then easting.
    void Plan(string name, Point2d at) => Text(name, Fine(at.Y) + " " + Fine(at.X));

    var now = DateTime.Now;
    xml.WriteStartDocument();
    Open("LandXML", ("date", now.ToString("yyyy-MM-dd", invariant)), ("time", now.ToString("HH:mm:ss", invariant)), ("version", "1.2"), ("language", "English"), ("readOnly", "false"));
    xml.WriteAttributeString("xsi", "schemaLocation", "http://www.w3.org/2001/XMLSchema-instance", Schema + " " + Schema + "/LandXML-1.2.xsd");
    Open("Units");
    if (metric)
        Text("Metric", "", ("areaUnit", "squareMeter"), ("linearUnit", "meter"), ("volumeUnit", "cubicMeter"), ("temperatureUnit", "celsius"),
            ("pressureUnit", "milliBars"), ("diameterUnit", "millimeter"), ("angularUnit", "decimal degrees"), ("directionUnit", "decimal degrees"));
    else
        Text("Imperial", "", ("areaUnit", "squareFoot"), ("linearUnit", unit.ImperialToMetricConversion.ToString() == "UsSurveyFoot" ? "USSurveyFoot" : "foot"), ("volumeUnit", "cubicYard"),
            ("temperatureUnit", "fahrenheit"), ("pressureUnit", "inHG"), ("diameterUnit", "inch"), ("angularUnit", "decimal degrees"), ("directionUnit", "decimal degrees"));
    Close();
    if (epsg > 0 || drawingCode.Length > 0)
        Text("CoordinateSystem", "", ("name", drawingCode.Length > 0 ? Clean(drawingCode) : null), ("epsgCode", epsg > 0 ? epsg.ToString(invariant) : null));
    var title = DrawingFile == null && !Document.IsNamedDrawing ? "Unsaved drawing" : System.IO.Path.GetFileNameWithoutExtension(Database.Filename);
    Text("Project", "", ("name", Clean(title)));
    Text("Application", "", ("name", "civil3d-mcp-roslyn"), ("desc", "Written from Civil 3D objects by the export_landxml recipe"));

    if (axes.Count > 0) Open("Alignments");
    foreach (var alignment in axes)
    {
        double worst = 0, sum = 0, gap = 0, beside = 0, shift = 0;
        int chords = 0, replacedSpirals = 0, uncheckedPoints = 0;
        Point2d? last = null;
        Point2d At(double station)
        {
            double x = 0, y = 0;
            alignment.PointLocation(station, 0, ref x, ref y);
            return new Point2d(x, y);
        }
        // The written point against the point that Civil 3D gives for the same station.
        void Compare(Point2d point, double station)
        {
            try { worst = Math.Max(worst, point.GetDistanceTo(At(station))); }
            catch (System.Exception ex) when (ex is not OperationCanceledException) { uncheckedPoints++; }
        }
        Open("Alignment", ("name", Clean(alignment.Name)), ("length", Fine(alignment.Length)), ("staStart", Fine(alignment.StartingStation)), ("desc", Clean(alignment.Description)));
        Open("CoordGeom");
        for (var i = 0; i < alignment.Entities.Count; i++)
        {
            var entity = alignment.Entities.GetEntityByOrder(i);
            for (var j = 0; j < entity.SubEntityCount; j++)
            {
                var part = entity[j];
                var length = part.Length;
                var start = part.StartPoint;
                var end = part.EndPoint;
                sum += length;
                if (last.HasValue) gap = Math.Max(gap, last.Value.GetDistanceTo(start));
                last = end;
                Compare(start, part.StartStation);
                Compare(end, part.EndStation);
                if (part is AlignmentSubEntityArc arc)
                {
                    var turn = arc.Clockwise ? -1.0 : 1.0;
                    var middle = Math.Atan2(start.Y - arc.CenterPoint.Y, start.X - arc.CenterPoint.X) + turn * length / arc.Radius / 2;
                    Compare(new Point2d(arc.CenterPoint.X + arc.Radius * Math.Cos(middle), arc.CenterPoint.Y + arc.Radius * Math.Sin(middle)), (arc.StartStation + arc.EndStation) / 2);
                    Open("Curve", ("rot", arc.Clockwise ? "cw" : "ccw"), ("crvType", "arc"), ("length", Fine(length)), ("radius", Fine(arc.Radius)), ("staStart", Fine(arc.StartStation)));
                    Plan("Start", start); Plan("Center", arc.CenterPoint); Plan("End", end);
                    Close();
                }
                else if (part is AlignmentSubEntitySpiral spiral)
                {
                    // A simple spiral has one straight end; Civil 3D names it by the curve type, not by a radius.
                    double? from = spiral.Compound || spiral.CurveType == SpiralCurveType.OutCurve ? spiral.RadiusIn : (double?)null;
                    double? to = spiral.Compound || spiral.CurveType == SpiralCurveType.InCurve ? spiral.RadiusOut : (double?)null;
                    string Radius(double? value) => value.HasValue && double.IsFinite(value.Value) && value.Value > 0 && value.Value < 1e9 ? Fine(value.Value) : "INF";
                    if (spiralNames.TryGetValue(spiral.SpiralDefinition, out var kind))
                    {
                        Open("Spiral", ("length", Fine(length)), ("radiusEnd", Radius(to)), ("radiusStart", Radius(from)),
                            ("rot", spiral.Direction == SpiralDirectionType.DirectionRight ? "cw" : "ccw"), ("spiType", kind), ("staStart", Fine(spiral.StartStation)));
                        Plan("Start", start); Plan("PI", spiral.SPIPoint); Plan("End", end);
                        Close();
                        continue;
                    }
                    // LandXML has no name for this spiral (offset of a spiral): short lines within 1 mm of it.
                    replacedSpirals++;
                    var sharpest = new[] { from, to }.Where(r => r.HasValue && double.IsFinite(r.Value) && r.Value > 0).Select(r => r.Value).DefaultIfEmpty(50).Min();
                    var count = (int)Math.Ceiling(length / Math.Clamp(Math.Sqrt(8 * sharpest * 0.001), 0.1, 5));
                    var before = start;
                    var along = 0.0;
                    var stations = spiral.EndStation - spiral.StartStation;
                    for (var k = 1; k <= count; k++)
                    {
                        var next = k == count ? end : At(spiral.StartStation + stations * k / count);
                        var chord = before.GetDistanceTo(next);
                        // How far the curve bulges beside the line, and how far its stations run from the length of the lines.
                        var middle = At(spiral.StartStation + stations * (k - 0.5) / count);
                        if (chord > 0)
                            beside = Math.Max(beside, Math.Abs((next.X - before.X) * (middle.Y - before.Y) - (next.Y - before.Y) * (middle.X - before.X)) / chord);
                        along += chord;
                        shift = Math.Max(shift, Math.Abs(along - stations * k / count));
                        Open("Line", ("length", Fine(chord)));
                        Plan("Start", before); Plan("End", next);
                        Close();
                        before = next;
                        chords++;
                    }
                }
                else if (part is AlignmentSubEntityLine)
                {
                    Open("Line", ("length", Fine(length)), ("staStart", Fine(part.StartStation)));
                    Plan("Start", start); Plan("End", end);
                    Close();
                }
                else throw new InvalidOperationException("Alignment '" + alignment.Name + "' has an element that LandXML cannot hold.");
            }
        }
        Close();
        foreach (StationEquation equation in alignment.StationEquations)
            Text("StaEquation", "", ("staBack", Fine(equation.StationBack)), ("staAhead", Fine(equation.StationAhead)), ("staInternal", Fine(equation.RawStationBack)),
                ("staIncrement", equation.EquationType == StationEquationType.Increasing ? "increasing" : "decreasing"));

        var profileReports = new List<object>();
        var chosen = profiles == "none" ? new List<Profile>() : alignment.GetProfileIds().Cast<ObjectId>().Select(id => (Profile)Transaction.GetObject(id, OpenMode.ForRead)).ToList();
        bool Sampled(Profile p) => p.ProfileType == ProfileType.EG || p.ProfileType == ProfileType.Superimposed || p.ProfileType == ProfileType.CorridorFeature;
        if (profiles == "design") chosen.RemoveAll(Sampled);
        if (chosen.Count > 0) Open("Profile", ("name", Clean(alignment.Name)));
        // ProfSurf before ProfAlign, as Civil 3D writes them.
        foreach (var profile in chosen.OrderBy(p => Sampled(p) ? 0 : 1))
        {
            var pvis = new List<ProfilePVI>();
            foreach (ProfilePVI pvi in profile.PVIs) pvis.Add(pvi);
            if (pvis.Count < 2) { warnings.Add("Profile '" + profile.Name + "' has fewer than two PVIs and was left out."); continue; }
            double profileWorst = 0;
            var notCompared = 0;
            var steps = 0;
            double highestStep = 0;
            void Level(double station, double low, double high)
            {
                try
                {
                    var actual = profile.ElevationAt(station);
                    profileWorst = Math.Max(profileWorst, Math.Max(low - actual, actual - high));
                }
                catch (System.Exception ex) when (ex is not OperationCanceledException) { notCompared++; }
            }
            if (Sampled(profile))
            {
                Open("ProfSurf", ("name", Clean(profile.Name)));
                Text("PntList2D", string.Join(" ", pvis.Select(p => Fine(p.RawStation) + " " + Fine(p.Elevation))));
                Close();
                // A surface with a vertical face gives several PVIs at one station (0.04 mm apart at most as seen);
                // the drawing answers with one of their heights or one between them.
                for (int from = 0, to; from < pvis.Count; from = to + 1)
                {
                    to = from;
                    while (to + 1 < pvis.Count && pvis[to + 1].RawStation - pvis[to].RawStation <= 0.0001) to++;
                    var run = pvis.GetRange(from, to - from + 1);
                    double low = run.Min(p => p.Elevation), high = run.Max(p => p.Elevation);
                    if (high - low > 0.005) { steps++; highestStep = Math.Max(highestStep, high - low); }
                    foreach (var p in run) Level(p.RawStation, low, high);
                }
            }
            else
            {
                Open("ProfAlign", ("name", Clean(profile.Name)));
                for (var i = 0; i < pvis.Count; i++)
                {
                    var at = Fine(pvis[i].RawStation) + " " + Fine(pvis[i].Elevation);
                    var curve = pvis[i].VerticalCurve;
                    double into = 0, outOf = 0;
                    if (curve is ProfileParabolaSymmetric symmetric)
                    {
                        into = outOf = symmetric.Length / 2;
                        Text("ParaCurve", at, ("length", Fine(symmetric.Length)));
                    }
                    else if (curve is ProfileParabolaAsymmetric asymmetric)
                    {
                        into = asymmetric.AsymmetricLength1;
                        outOf = asymmetric.AsymmetricLength2;
                        Text("UnsymParaCurve", at, ("lengthIn", Fine(into)), ("lengthOut", Fine(outOf)));
                    }
                    else if (curve is ProfileCircular circular)
                    {
                        into = outOf = circular.Length / 2;
                        Text("CircCurve", at, ("length", Fine(circular.Length)), ("radius", Fine(Math.Abs(circular.Radius))));
                    }
                    else Text("PVI", at);
                    // Height on the curve at the PVI from the written numbers.
                    double lift = 0;
                    if (into > 0 && outOf > 0 && i > 0 && i < pvis.Count - 1)
                        lift = ((pvis[i + 1].Elevation - pvis[i].Elevation) / (pvis[i + 1].RawStation - pvis[i].RawStation)
                            - (pvis[i].Elevation - pvis[i - 1].Elevation) / (pvis[i].RawStation - pvis[i - 1].RawStation)) * into * outOf / (2 * (into + outOf));
                    Level(pvis[i].RawStation, pvis[i].Elevation + lift, pvis[i].Elevation + lift);
                }
                Close();
            }
            profileReports.Add(new { name = profile.Name, handle = profile.Handle.ToString(), type = profile.ProfileType.ToString(), points = pvis.Count,
                largestDifference = Math.Round(profileWorst, 5), notCompared, verticalSteps = steps, highestVerticalStep = Math.Round(highestStep, 4) });
            if (profileWorst > 0.005) warnings.Add("Profile '" + profile.Name + "': the written heights differ from the drawing by up to " + Fixed(profileWorst, 4) + ".");
        }
        if (chosen.Count > 0) Close();
        Close();
        if (worst > 0.001) warnings.Add("Alignment '" + alignment.Name + "': written points differ from the drawing by up to " + Fixed(worst, 4) + ".");
        if (gap > 0.001) warnings.Add("Alignment '" + alignment.Name + "' has a gap of " + Fixed(gap, 4) + " between two elements.");
        if (replacedSpirals > 0) warnings.Add("Alignment '" + alignment.Name + "': " + replacedSpirals.ToString(invariant) + " spirals without a LandXML type were written as short lines, at most " + Fixed(beside, 4)
            + " beside the curve. Inside them a station counted along the lines differs from the station in Civil 3D by up to " + Fixed(shift, 4) + ".");
        // The two ends are listed even when no superelevation was calculated.
        var superelevation = 0;
        try
        {
            foreach (SuperelevationCriticalStation item in alignment.SuperelevationCriticalStations)
                if (item.StationType != SuperelevationCriticalStationType.BeginAlignment && item.StationType != SuperelevationCriticalStationType.EndAlignment) superelevation++;
        }
        catch (System.Exception ex) when (ex is not OperationCanceledException) { }
        if (superelevation > 0) warnings.Add("The superelevation of alignment '" + alignment.Name + "' is not in the file.");
        alignmentReports.Add(new { name = alignment.Name, handle = alignment.Handle.ToString(), length = Math.Round(alignment.Length, 4),
            elementLengthDifference = Math.Round(sum - alignment.Length, 5), largestDifference = Math.Round(worst, 5), notCompared = uncheckedPoints,
            stationEquations = alignment.StationEquations.Count, spiralsAsLines = replacedSpirals, spiralLines = chords,
            spiralLinesBeside = Math.Round(beside, 5), spiralStationShift = Math.Round(shift, 5), profiles = profileReports });
    }
    if (axes.Count > 0) Close();

    foreach (var group in groups)
    {
        if (group.IsOutOfDate) warnings.Add("Point group '" + group.Name + "' is out of date; its last stored list was written.");
        var numbers = group.GetPointNumbers().ToHashSet();
        var count = 0;
        Open("CgPoints", ("name", Clean(group.Name)));
        foreach (ObjectId id in CivilDoc.CogoPoints)
        {
            var point = (CogoPoint)Transaction.GetObject(id, OpenMode.ForRead);
            if (!numbers.Contains(point.PointNumber)) continue;
            count++;
            var number = point.PointNumber.ToString(invariant);
            Text("CgPoint", Coarse(point.Northing) + " " + Coarse(point.Easting) + (double.IsFinite(point.Elevation) ? " " + Coarse(point.Elevation) : ""),
                ("name", string.IsNullOrWhiteSpace(point.PointName) ? number : Clean(point.PointName)), ("oID", number),
                ("code", string.IsNullOrEmpty(point.RawDescription) ? null : Clean(point.RawDescription)), ("desc", string.IsNullOrEmpty(point.FullDescription) ? null : Clean(point.FullDescription)));
        }
        Close();
        if (count != numbers.Count) warnings.Add("Point group '" + group.Name + "' lists " + numbers.Count.ToString(invariant) + " points, " + count.ToString(invariant) + " were found.");
        pointReports.Add(new { group = group.Name, points = count });
    }

    if (surfaces.Count > 0) Open("Surfaces");
    var faceTotal = 0;
    foreach (var surface in surfaces)
    {
        if (surface.IsOutOfDate) warnings.Add("Surface '" + surface.Name + "' is out of date; its last built triangles were written.");
        // Points closer together than the written digits become one point, and a triangle that has no
        // area left between the written points is left out: it would be an invalid face. Decimals are exact here.
        var places = new Dictionary<Point3d, int>();
        var texts = new Dictionary<string, int>(StringComparer.Ordinal);
        var corners = new List<(decimal x, decimal y, double z, string text)>();
        var faces = new List<(int a, int b, int c)>();
        var collapsed = 0;
        double drawingArea = 0;
        decimal doubled = 0;
        int Corner(Point3d at)
        {
            if (places.TryGetValue(at, out var index)) return index;
            var (x, y, z) = (Coarse(at.X), Coarse(at.Y), Coarse(at.Z));
            var text = y + " " + x + " " + z;
            if (!texts.TryGetValue(text, out index))
            {
                index = corners.Count;
                corners.Add((decimal.Parse(x, invariant), decimal.Parse(y, invariant), double.Parse(z, invariant), text));
                texts.Add(text, index);
            }
            places.Add(at, index);
            return index;
        }
        // Walking through the triangles of a surface that has none ended Civil 3D 2025 with an access violation.
        // Its statistics answer with an error that a script can catch, so they are asked first.
        string nothing = null;
        try { surface.GetGeneralProperties(); }
        catch (InvalidOperationException ex) { nothing = ex.Message; }
        var triangles = nothing == null ? surface.GetTriangles(false) : null;
        if (triangles == null || triangles.Count == 0)
            return new { success = false, error = "The surface has no visible triangles. Nothing was written.", surface = surface.Name, detail = nothing };
        foreach (TinSurfaceTriangle triangle in triangles)
        {
            if (++faceTotal > maxFaces) return new { success = false, error = "More than maxFaces triangles. Nothing was written; raise maxFaces or export the surfaces one by one.", maxFaces, surface = surface.Name };
            var a = triangle.Vertex1.Location;
            var b = triangle.Vertex2.Location;
            var c = triangle.Vertex3.Location;
            var twice = (b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y);
            drawingArea += Math.Abs(twice) / 2;
            var face = twice >= 0 ? (a: Corner(a), b: Corner(b), c: Corner(c)) : (a: Corner(a), b: Corner(c), c: Corner(b));
            var (p, q, r) = (corners[face.a], corners[face.b], corners[face.c]);
            var placed = (q.x - p.x) * (r.y - p.y) - (r.x - p.x) * (q.y - p.y);
            if (placed <= 0) { collapsed++; continue; }
            doubled += placed;
            faces.Add(face);
        }
        var area = (double)doubled / 2;
        if (faces.Count == 0) return new { success = false, error = "No triangle of the surface keeps an area at this precision. Nothing was written; raise surfaceDecimals.", surface = surface.Name };
        if (collapsed > 0) warnings.Add("Surface '" + surface.Name + "': " + collapsed.ToString(invariant) + " triangles have no area left at "
            + surfaceDecimals.ToString(invariant) + " decimals and were left out; raise surfaceDecimals to keep them.");
        var numbers = new int[corners.Count];
        var kept = new List<int>();
        foreach (var f in faces)
            foreach (var index in new[] { f.a, f.b, f.c })
                if (numbers[index] == 0) { kept.Add(index); numbers[index] = kept.Count; }
        var (lowest, highest) = (kept.Min(i => corners[i].z), kept.Max(i => corners[i].z));
        Open("Surface", ("name", Clean(surface.Name)), ("desc", Clean(surface.Description)));
        Open("Definition", ("surfType", "TIN"), ("area2DSurf", Fixed(area, 3)), ("elevMax", Coarse(highest)), ("elevMin", Coarse(lowest)));
        Open("Pnts");
        foreach (var index in kept) Text("P", corners[index].text, ("id", numbers[index].ToString(invariant)));
        Close();
        Open("Faces");
        foreach (var f in faces) Text("F", numbers[f.a].ToString(invariant) + " " + numbers[f.b].ToString(invariant) + " " + numbers[f.c].ToString(invariant));
        Close();
        Close();
        Close();
        surfaceReports.Add(new { name = surface.Name, handle = surface.Handle.ToString(), points = kept.Count, triangles = faces.Count, collapsedTriangles = collapsed,
            area2D = Math.Round(area, 3), areaDifference = Math.Round(area - drawingArea, 3), minElevation = lowest, maxElevation = highest });
    }
    if (surfaces.Count > 0) Close();
    xml.WriteEndDocument();
}

using (var file = new System.IO.FileStream(path, replaced ? System.IO.FileMode.Create : System.IO.FileMode.CreateNew, System.IO.FileAccess.Write))
    buffer.WriteTo(file);
// Read the file back and count what is in it.
var read = new SortedDictionary<string, int>(StringComparer.Ordinal);
using (var check = System.Xml.XmlReader.Create(path, new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Prohibit, XmlResolver = null }))
    while (check.Read())
        if (check.NodeType == System.Xml.XmlNodeType.Element) read[check.LocalName] = read.TryGetValue(check.LocalName, out var n) ? n + 1 : 1;
var sameContent = read.Count == written.Count && written.All(item => read.TryGetValue(item.Key, out var n) && n == item.Value);
return new
{
    success = sameContent, error = sameContent ? null : "The file on disk does not hold what was written.",
    outputPath = path, replaced, bytes = new System.IO.FileInfo(path).Length, version = "LandXML 1.2",
    drawing = new { databaseFilename = Database.Filename, fingerprintGuid = Database.FingerprintGuid, storage = DrawingFile == null ? "active" : "saved" },
    units = metric ? "meter" : "foot", epsg = epsg > 0 ? (int?)epsg : null, drawingCoordinateSystem = drawingCode.Length > 0 ? drawingCode : null,
    alignments = alignmentReports, surfaces = surfaceReports, pointGroups = pointReports, elements = read, warnings
};
```

## Usage Notes

- Runs through `civil3d_query`: it reads the drawing and writes one file outside it. With no handles and no point groups the reply lists what the drawing has. The folder must exist. An existing file is replaced only with `overwrite: true`, and only when it is a LandXML file.
- Alignments are written as lines, arcs and spirals, not as a polyline. Stations are raw; station equations are written next to them. LandXML stores positions as northing, easting, elevation, so Y comes first. A receiver that shows the axis mirrored or far away usually swaps the two.
- `largestDifference` compares the written points of an alignment with the position that Civil 3D gives for the same station (ends of the elements and the middle of the arcs), and the written profile with the profile height at the PVIs, vertical curves included. More than 1 mm or 5 mm gives a warning. A sampled profile can have a vertical step, two PVIs at one station with different heights (`verticalSteps`, `highestVerticalStep`); both are in the file, and there the height in the drawing has to lie between them.
- An offset alignment of a spiral has no LandXML spiral type. Such a spiral is written as short lines within about 1 mm (`spiralLinesBeside`), with a warning. Inside an offset spiral Civil 3D does not count the stations along the curve but in proportion to the parent spiral, so a receiver that counts them from the file gets other stations there, by `spiralStationShift` at most (15 cm in the middle of a 40 m spiral to radius 120 at an offset of 3.5 m). The position of the curve and the stations at the ends of the spiral agree.
- `profiles: "design"` writes layout, offset and curb return profiles with their PVIs and vertical curves. `"all"` adds surface, superimposed and corridor feature profiles as station and elevation lists.
- Surfaces are written with their visible triangles. Breaklines, boundaries and contours are not written, only the triangles that they led to. Invisible triangles are left out, so a hidden area stays a hole. Corners that are the same at `surfaceDecimals` become one point; triangles that keep no area there are left out, counted in `collapsedTriangles` and named in a warning. `area2D` is the plan area of the triangles in the file, `areaDifference` that area less the one in the drawing.
- Not in the file: superelevation, corridors, cross sections, parcels and pipe networks. The .NET API has no LandXML export; for these use the LandXML export command of Civil 3D.
- Without `epsg` only the drawing's own coordinate system code is written. Give the receiver the coordinate system and the height datum in words too.
