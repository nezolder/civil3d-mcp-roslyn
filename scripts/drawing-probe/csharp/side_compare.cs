// Drawing probe, read only: reads the same Civil 3D facts from a DWG file in a
// side database and from the active drawing, and lists where they differ.
// Every fact is read on its own, so one refused member does not hide the rest.
var filePath = "";  // probe-param
var layerName = "";  // probe-param
var probeX = 1200.0;  // probe-param
var probeY = 2030.0;  // probe-param

var inv = System.Globalization.CultureInfo.InvariantCulture;
Func<double, string> num = value => Math.Round(value, 6).ToString("R", inv);

Func<Database, Transaction, CivilDocument, Dictionary<string, string>> read = (db, tr, civil) =>
{
    var facts = new Dictionary<string, string>();
    Action<string, Func<string>> fact = (key, get) =>
    {
        try { facts[key] = get(); }
        catch (System.Exception ex) { facts[key] = "ERROR " + ex.GetType().Name + ": " + ex.Message; }
    };

    fact("db.fingerprint", () => db.FingerprintGuid.ToString());
    fact("db.units", () => civil.Settings.DrawingSettings.UnitZoneSettings.DrawingUnits.ToString());
    fact("db.coordinateSystem", () => civil.Settings.DrawingSettings.UnitZoneSettings.CoordinateSystemCode ?? "");
    fact("count.modelSpace", () =>
    {
        var model = (BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForRead);
        var n = 0;
        foreach (ObjectId id in model) n++;
        return n.ToString(inv);
    });
    fact("count.layers", () =>
    {
        var layers = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
        var n = 0;
        foreach (ObjectId id in layers) n++;
        return n.ToString(inv);
    });
    if (!string.IsNullOrEmpty(layerName))
    {
        fact("layer.exists", () => ((LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead)).Has(layerName) ? "yes" : "no");
    }
    fact("count.cogoPoints", () => civil.CogoPoints.Count.ToString(inv));
    fact("count.sites", () => civil.GetSiteIds().Count.ToString(inv));
    fact("count.assemblies", () => civil.AssemblyCollection.Count.ToString(inv));
    fact("count.pipeNetworks", () => civil.GetPipeNetworkIds().Count.ToString(inv));

    ObjectIdCollection alignmentIds = null;
    fact("count.alignments", () => { alignmentIds = civil.GetAlignmentIds(); return alignmentIds.Count.ToString(inv); });
    if (alignmentIds != null)
    {
        foreach (ObjectId alignmentId in alignmentIds)
        {
            Alignment alignment = null;
            string a = "alignment." + alignmentId.Handle + ".";
            fact(a + "name", () => { alignment = (Alignment)tr.GetObject(alignmentId, OpenMode.ForRead); return alignment.Name; });
            if (alignment == null) continue;
            fact(a + "start", () => num(alignment.StartingStation));
            fact(a + "end", () => num(alignment.EndingStation));
            fact(a + "length", () => num(alignment.Length));
            fact(a + "entities", () => alignment.Entities.Count.ToString(inv));
            fact(a + "isReference", () => alignment.IsReferenceObject.ToString());
            fact(a + "pointAtMid", () =>
            {
                double x = 0, y = 0;
                alignment.PointLocation((alignment.StartingStation + alignment.EndingStation) / 2, 0, ref x, ref y);
                return num(x) + "," + num(y);
            });
            fact(a + "stationOfProbe", () =>
            {
                double s = 0, o = 0;
                alignment.StationOffset(probeX, probeY, ref s, ref o);
                return num(s) + "," + num(o);
            });

            ObjectIdCollection profileIds = null;
            fact(a + "profiles", () => { profileIds = alignment.GetProfileIds(); return profileIds.Count.ToString(inv); });
            if (profileIds != null)
            {
                foreach (ObjectId profileId in profileIds)
                {
                    Profile profile = null;
                    string p = "profile." + profileId.Handle + ".";
                    fact(p + "name", () => { profile = (Profile)tr.GetObject(profileId, OpenMode.ForRead); return profile.Name; });
                    if (profile == null) continue;
                    fact(p + "type", () => profile.ProfileType.ToString());
                    fact(p + "range", () => num(profile.StartingStation) + ".." + num(profile.EndingStation));
                    fact(p + "pvis", () => profile.PVIs.Count.ToString(inv));
                    fact(p + "entities", () => profile.Entities.Count.ToString(inv));
                    fact(p + "elevationAtMid", () => num(profile.ElevationAt((profile.StartingStation + profile.EndingStation) / 2)));
                    fact(p + "firstPvi", () =>
                    {
                        if (profile.PVIs.Count == 0) return "none";
                        var pvi = profile.PVIs[0];
                        return num(pvi.Station) + "/" + num(pvi.Elevation);
                    });
                }
            }

            ObjectIdCollection viewIds = null;
            fact(a + "profileViews", () => { viewIds = alignment.GetProfileViewIds(); return viewIds.Count.ToString(inv); });
            if (viewIds != null)
            {
                foreach (ObjectId viewId in viewIds)
                {
                    string v = "profileView." + viewId.Handle + ".";
                    fact(v + "name", () => ((ProfileView)tr.GetObject(viewId, OpenMode.ForRead)).Name);
                    fact(v + "range", () =>
                    {
                        var view = (ProfileView)tr.GetObject(viewId, OpenMode.ForRead);
                        return num(view.StationStart) + ".." + num(view.StationEnd) + " z " + num(view.ElevationMin) + ".." + num(view.ElevationMax);
                    });
                }
            }

            ObjectIdCollection groupIds = null;
            fact(a + "sampleLineGroups", () => { groupIds = alignment.GetSampleLineGroupIds(); return groupIds.Count.ToString(inv); });
            if (groupIds != null)
            {
                foreach (ObjectId groupId in groupIds)
                {
                    SampleLineGroup group = null;
                    string g = "sampleLineGroup." + groupId.Handle + ".";
                    fact(g + "name", () => { group = (SampleLineGroup)tr.GetObject(groupId, OpenMode.ForRead); return group.Name; });
                    if (group == null) continue;
                    ObjectIdCollection lineIds = null;
                    fact(g + "lines", () => { lineIds = group.GetSampleLineIds(); return lineIds.Count.ToString(inv); });
                    fact(g + "sectionViewGroups", () => group.SectionViewGroups.Count.ToString(inv));
                    if (lineIds == null || lineIds.Count == 0) continue;
                    var middle = lineIds[lineIds.Count / 2];
                    SampleLine line = null;
                    fact(g + "midLine", () =>
                    {
                        line = (SampleLine)tr.GetObject(middle, OpenMode.ForRead);
                        return line.Name + " @ " + num(line.Station) + " vertices " + line.Vertices.Count.ToString(inv);
                    });
                    if (line == null) continue;
                    fact(g + "midLine.sections", () =>
                    {
                        var parts = new List<string>();
                        foreach (ObjectId sectionId in line.GetSectionIds())
                        {
                            var section = (Autodesk.Civil.DatabaseServices.Section)tr.GetObject(sectionId, OpenMode.ForRead);
                            var points = section.SectionPoints;
                            parts.Add(section.Name + ": " + points.Count.ToString(inv) + " points" +
                                (points.Count > 0 ? ", first " + num(points[0].Location.X) + "/" + num(points[0].Location.Y) : ""));
                        }
                        return parts.Count + " [" + string.Join("; ", parts.OrderBy(t => t, StringComparer.Ordinal)) + "]";
                    });
                }
            }
        }
    }

    ObjectIdCollection surfaceIds = null;
    fact("count.surfaces", () => { surfaceIds = civil.GetSurfaceIds(); return surfaceIds.Count.ToString(inv); });
    if (surfaceIds != null)
    {
        foreach (ObjectId surfaceId in surfaceIds)
        {
            Autodesk.Civil.DatabaseServices.Surface surface = null;
            string s = "surface." + surfaceId.Handle + ".";
            fact(s + "name", () => { surface = (Autodesk.Civil.DatabaseServices.Surface)tr.GetObject(surfaceId, OpenMode.ForRead); return surface.Name; });
            if (surface == null) continue;
            fact(s + "type", () => surface.GetType().Name);
            fact(s + "isReference", () => surface.IsReferenceObject.ToString());
            fact(s + "outOfDate", () => surface.IsOutOfDate.ToString());
            fact(s + "general", () =>
            {
                var general = surface.GetGeneralProperties();
                return general.NumberOfPoints.ToString(inv) + " points z " + num(general.MinimumElevation) + ".." + num(general.MaximumElevation);
            });
            fact(s + "operations", () => surface.Operations.Count.ToString(inv));
            fact(s + "elevationAtProbe", () => num(surface.FindElevationAtXY(probeX, probeY)));
            fact(s + "triangles", () => surface is TinSurface tin ? tin.GetTriangles(false).Count.ToString(inv) : "not a TIN surface");
        }
    }

    fact("count.corridors", () => civil.CorridorCollection.Count.ToString(inv));
    try
    {
        foreach (ObjectId corridorId in civil.CorridorCollection)
        {
            Corridor corridor = null;
            string c = "corridor." + corridorId.Handle + ".";
            fact(c + "name", () => { corridor = (Corridor)tr.GetObject(corridorId, OpenMode.ForRead); return corridor.Name; });
            if (corridor == null) continue;
            fact(c + "outOfDate", () => corridor.IsOutOfDate.ToString());
            fact(c + "baselines", () => corridor.Baselines.Count.ToString(inv));
            fact(c + "surfaces", () => corridor.CorridorSurfaces.Count.ToString(inv));
            var index = 0;
            foreach (Baseline baseline in corridor.Baselines)
            {
                string b = c + "baseline" + (index++).ToString(inv) + ".";
                fact(b + "name", () => baseline.Name);
                fact(b + "regions", () => baseline.BaselineRegions.Count.ToString(inv));
                double[] stations = null;
                fact(b + "stations", () => { stations = baseline.SortedStations(); return stations.Length.ToString(inv); });
                if (stations == null || stations.Length == 0) continue;
                var station = stations[stations.Length / 2];
                fact(b + "appliedAtMid", () =>
                {
                    var applied = baseline.GetAppliedAssemblyAtStation(station);
                    var points = applied.Points;
                    var parts = new List<string>();
                    foreach (CalculatedPoint point in points)
                    {
                        var soe = point.StationOffsetElevationToBaseline;
                        parts.Add(num(soe.Y) + "/" + num(soe.Z) + " " + string.Join("+", point.CorridorCodes.Cast<string>().OrderBy(t => t, StringComparer.Ordinal)));
                    }
                    return "station " + num(station) + ": " + points.Count.ToString(inv) + " points, " + applied.Links.Count.ToString(inv) +
                        " links, " + applied.Shapes.Count.ToString(inv) + " shapes [" +
                        string.Join("; ", parts.OrderBy(t => t, StringComparer.Ordinal).Take(12)) + "]";
                });
            }
        }
    }
    catch (System.Exception ex)
    {
        facts["corridor.walk"] = "ERROR " + ex.GetType().Name + ": " + ex.Message;
    }
    return facts;
};

if (string.IsNullOrWhiteSpace(filePath) || !System.IO.Path.IsPathRooted(filePath))
    return new { success = false, error = "filePath must be a full path." };
var info = new System.IO.FileInfo(filePath);
if (!info.Exists) return new { success = false, error = "File not found: " + filePath };

var dbmodBefore = System.Convert.ToInt32(Application.GetSystemVariable("DBMOD"), inv);
var watch = System.Diagnostics.Stopwatch.StartNew();
Dictionary<string, string> sideFacts;
long openMs, readMs;
string sideFilename, sideVersion;
bool workingDatabaseUntouched;
using (var side = new Database(false, true))
{
    side.ReadDwgFile(filePath, FileOpenMode.OpenForReadAndAllShare, true, null);
    side.CloseInput(true);
    openMs = watch.ElapsedMilliseconds;
    sideFilename = side.Filename;
    sideVersion = side.OriginalFileVersion.ToString();
    using (var sideTransaction = side.TransactionManager.StartTransaction())
    {
        sideFacts = read(side, sideTransaction, CivilDocument.GetCivilDocument(side));
    }
    readMs = watch.ElapsedMilliseconds - openMs;
    workingDatabaseUntouched = object.ReferenceEquals(HostApplicationServices.WorkingDatabase, Database);
}
var activeWatch = System.Diagnostics.Stopwatch.StartNew();
var activeFacts = read(Database, Transaction, CivilDoc);
var activeMs = activeWatch.ElapsedMilliseconds;

var differences = new List<object>();
foreach (var key in sideFacts.Keys.Union(activeFacts.Keys).OrderBy(k => k, StringComparer.Ordinal))
{
    sideFacts.TryGetValue(key, out var fromFile);
    activeFacts.TryGetValue(key, out var fromOpen);
    if (!string.Equals(fromFile, fromOpen, StringComparison.Ordinal))
        differences.Add(new { key, file = fromFile, open = fromOpen });
}

return new
{
    success = true,
    filePath,
    fileBytes = info.Length,
    fileLastWriteUtc = info.LastWriteTimeUtc.ToString("o", inv),
    sideFilename,
    sideVersion,
    activeFilename = Database.Filename,
    openMs,
    readMs,
    activeMs,
    workingDatabaseUntouched,
    dbmodBefore,
    dbmodAfter = System.Convert.ToInt32(Application.GetSystemVariable("DBMOD"), inv),
    factCount = sideFacts.Count,
    errorsInFile = sideFacts.Where(p => p.Value != null && p.Value.StartsWith("ERROR ", StringComparison.Ordinal)).Select(p => p.Key + " = " + p.Value).Take(40).ToArray(),
    errorsInOpen = activeFacts.Where(p => p.Value != null && p.Value.StartsWith("ERROR ", StringComparison.Ordinal)).Select(p => p.Key + " = " + p.Value).Take(40).ToArray(),
    differenceCount = differences.Count,
    differences = differences.Take(60).ToArray(),
    fileFacts = sideFacts.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + " = " + p.Value).Take(200).ToArray()
};
