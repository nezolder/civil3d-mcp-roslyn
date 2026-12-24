// Throwaway probe, sent as a preview: region targets, frequency and boundaries of the smoke corridor.
var log = new List<object>();
var corridor = (Corridor)Transaction.GetObject(CivilDoc.CorridorCollection[0], OpenMode.ForWrite);
var baseline = corridor.Baselines[0];
var axis = (Alignment)Transaction.GetObject(baseline.AlignmentId, OpenMode.ForRead);
var region = baseline.BaselineRegions[0];
void Step(string name, Func<object> act)
{
    object result = null; string error = null;
    try { result = act(); } catch (System.Exception ex) { error = ex.GetType().Name + ": " + ex.Message; }
    log.Add(new { name, error, result, outOfDate = corridor.IsOutOfDate });
}
List<string> Targets()
{
    var rows = new List<string>();
    foreach (SubassemblyTargetInfo t in region.GetTargets())
    {
        string option = null, same = null;
        try { option = t.TargetToOption.ToString(); } catch (System.Exception ex) { option = ex.GetType().Name; }
        try { same = t.UseSameSideTarget.ToString(); } catch (System.Exception ex) { same = ex.GetType().Name; }
        rows.Add(t.AssemblyGroupName + " / " + t.SubassemblyName + " / " + t.LogicalName + " / " + t.DisplayName + " / " + t.TargetType + " n=" + t.TargetIds.Count + " " + option + " " + same);
    }
    return rows;
}
var ms = (BlockTableRecord)Transaction.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(Database), OpenMode.ForWrite);
ObjectId Line3d(double offset, double lift)
{
    var points = new Point3dCollection();
    for (var i = 0; i <= 10; i++)
    {
        var s = region.StartStation + (region.EndStation - region.StartStation) * i / 10.0;
        double x = 0, y = 0;
        axis.PointLocation(s, offset, ref x, ref y);
        points.Add(new Point3d(x, y, 100 + lift));
    }
    var line = new Polyline3d(Poly3dType.SimplePoly, points, false);
    var id = ms.AppendEntity(line);
    Transaction.AddNewlyCreatedDBObject(line, true);
    return id;
}
string Section(double wanted)
{
    var station = region.SortedStations().OrderBy(s => Math.Abs(s - wanted)).First();
    var parts = new List<string>();
    foreach (AppliedSubassembly a in baseline.GetAppliedAssemblyAtStation(station).GetAppliedSubassemblies())
        foreach (CalculatedPoint p in a.Points)
            parts.Add(string.Join("+", p.CorridorCodes.Cast<string>()) + " " + p.StationOffsetElevationToBaseline.Y.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + "/" + p.XYZ.Z.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));
    return station.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + ": " + string.Join(" ; ", parts);
}
Step("targets", () => Targets());
Step("section before", () => Section(150));
var first = Line3d(5.5, 5);
var second = Line3d(6.5, 6);
Step("assign one width target per width slot on the right", () =>
{
    var infos = region.GetTargets();
    foreach (SubassemblyTargetInfo t in infos)
        if (t.TargetType == SubassemblyLogicalNameType.Offset) t.TargetIds = new ObjectIdCollection(new[] { first });
    region.SetTargets(infos);
    return Targets();
});
Step("rebuild with target", () => { corridor.Rebuild(); return Section(150); });
Step("two targets with options", () =>
{
    var infos = region.GetTargets();
    foreach (SubassemblyTargetInfo t in infos)
        if (t.TargetType == SubassemblyLogicalNameType.Offset)
        {
            t.TargetIds = new ObjectIdCollection(new[] { first, second });
            t.TargetToOption = SubassemblyTargetToOption.Farthest;
            t.UseSameSideTarget = false;
        }
    region.SetTargets(infos);
    return Targets();
});
Step("elevation target from a 3D polyline", () =>
{
    var infos = region.GetTargets();
    var n = 0;
    foreach (SubassemblyTargetInfo t in infos)
        if (t.TargetType == SubassemblyLogicalNameType.Elevation) { t.TargetIds = new ObjectIdCollection(new[] { first }); n++; }
    region.SetTargets(infos);
    return new { n, targets = Targets() };
});
Step("rebuild with elevation target", () => { corridor.Rebuild(); return Section(150); });
Step("wrong type of target", () =>
{
    var infos = region.GetTargets();
    foreach (SubassemblyTargetInfo t in infos)
        if (t.TargetType == SubassemblyLogicalNameType.Offset) t.TargetIds = new ObjectIdCollection(new[] { baseline.ProfileId });
    region.SetTargets(infos);
    return Targets();
});
Step("clear targets", () =>
{
    var infos = region.GetTargets();
    foreach (SubassemblyTargetInfo t in infos) t.TargetIds = new ObjectIdCollection();
    region.SetTargets(infos);
    return Targets();
});
object Frequency()
{
    var f = region.AppliedAssemblySetting;
    return new { f.FrequencyAlongTangents, f.FrequencyAlongCurves, f.FrequencyAlongSpirals, f.FrequencyAlongProfileCurves, f.FrequencyAlongTargetCurves,
        option = f.CorridorAlongCurvesOption.ToString(), f.MODAlongCurves, targetOption = f.TargetCurveOption.ToString(), f.MODAlongTargetCurves,
        f.AppliedAtHorizontalGeometryPoints, f.AppliedAtSuperelevationCriticalPoints, f.AppliedAtProfileGeometryPoints, f.AppliedAtProfileHighLowPoints,
        f.AppliedAtOffsetTargetGeometryPoints, f.AppliedAdjacentToOffsetTargetStartEnd, built = region.SortedStations().Length };
}
Step("frequency before", () => Frequency());
Step("frequency along tangents 7", () => { region.AppliedAssemblySetting.FrequencyAlongTangents = 7; return Frequency(); });
Step("frequency along curves 3 (increment)", () => { region.AppliedAssemblySetting.FrequencyAlongCurves = 3; return Frequency(); });
Step("curve option both, mid-ordinate 0.05", () => { var f = region.AppliedAssemblySetting; f.CorridorAlongCurvesOption = Autodesk.Civil.CorridorAlongCurveOption.CurveBoth; f.MODAlongCurves = 0.05; return Frequency(); });
Step("profile high/low off, geometry off", () => { var f = region.AppliedAssemblySetting; f.AppliedAtProfileHighLowPoints = false; f.AppliedAtProfileGeometryPoints = false; return Frequency(); });
Step("rebuild after frequency", () => { corridor.Rebuild(); return Frequency(); });
Step("frequency zero", () => { region.AppliedAssemblySetting.FrequencyAlongTangents = 0; return Frequency(); });
Step("frequency 7 again", () => { region.AppliedAssemblySetting.FrequencyAlongTangents = 7; return Frequency(); });
Step("split", () => { var other = region.Split(region.StartStation + 100); return baseline.BaselineRegions.Cast<BaselineRegion>().Select(r => r.Name + " " + r.StartStation.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + ".." + r.EndStation.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + " targets " + r.GetTargets().Count).ToList(); });
Step("zero-length region", () => { var r = baseline.BaselineRegions[1]; r.EndStation = r.StartStation; return new { r.Name, r.StartStation, r.EndStation }; });
Step("nearly zero-length region", () => { var r = baseline.BaselineRegions[1]; r.EndStation = r.StartStation + 0.0005; return new { r.Name, r.StartStation, r.EndStation }; });
Step("second baseline on the same alignment and profile", () => { var b = corridor.Baselines.Add("Copy", baseline.AlignmentId, baseline.ProfileId); return corridor.Baselines.Cast<Baseline>().Select(x => x.Name + " " + x.BaselineGuid).ToList(); });
return new { corridor = corridor.Name, start = region.StartStation, log };
