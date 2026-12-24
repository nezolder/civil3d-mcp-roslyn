// Throwaway probe, sent as a preview: how a layout profile reacts to edits of its PVIs and curves.
var log = new List<object>();
var alignment = (Alignment)Transaction.GetObject(CivilDoc.GetAlignmentIds()[0], OpenMode.ForRead);
ObjectId sourceId = ObjectId.Null;
foreach (ObjectId id in alignment.GetProfileIds())
    if (Transaction.GetObject(id, OpenMode.ForRead) is Profile candidate && candidate.ProfileType == ProfileType.FG) sourceId = id;
var source = (Profile)Transaction.GetObject(sourceId, OpenMode.ForRead);
var labels = CivilDoc.Styles.LabelSetStyles.ProfileLabelSetStyles[0];
var styles = CivilDoc.Styles.ProfileStyles[0];
var profileId = Profile.CreateByLayout("MCP_Probe_" + Guid.NewGuid().ToString("N").Substring(0, 8), alignment.ObjectId, alignment.LayerId, styles, labels);
var profile = (Profile)Transaction.GetObject(profileId, OpenMode.ForWrite);
var s0 = alignment.StartingStation;
foreach (var p in new (double s, double z)[] { (0, 100), (60, 102), (120, 101), (200, 105), (260, 103), (320, 106) })
    profile.PVIs.AddPVI(s0 + p.s, p.z);
string Describe()
{
    var parts = new List<string>();
    for (var i = 0; i < profile.PVIs.Count; i++)
    {
        var v = profile.PVIs[i];
        var text = i + ":" + v.Station.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture) + "/" + v.Elevation.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture) + " " + v.PVIType;
        try
        {
            if (v.VerticalCurve is ProfileParabolaSymmetric c)
                text += " L=" + c.Length.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture) + " K=" + c.K.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture)
                    + " " + c.StartStation.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture) + ".." + c.EndStation.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture)
                    + " " + c.Constraint1 + "/" + c.Constraint2;
            else if (v.VerticalCurve != null) text += " " + v.VerticalCurve.EntityType;
        }
        catch (System.Exception ex) { text += " curve:" + ex.GetType().Name; }
        parts.Add(text);
    }
    return string.Join(" | ", parts) + " | entities " + profile.Entities.Count + " range " + profile.StartingStation.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture) + ".." + profile.EndingStation.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
}
void Step(string name, Action act)
{
    string error = null;
    try { act(); } catch (System.Exception ex) { error = ex.GetType().Name + ": " + ex.Message; }
    string after;
    try { after = Describe(); } catch (System.Exception ex) { after = "describe " + ex.GetType().Name + ": " + ex.Message; }
    log.Add(new { name, error, after });
}
ProfilePVI At(double s)
{
    for (var i = 0; i < profile.PVIs.Count; i++) if (Math.Abs(profile.PVIs[i].Station - (s0 + s)) < 0.01) return profile.PVIs[i];
    throw new InvalidOperationException("no PVI at " + s);
}
Step("created", () => { });
Step("curve by length at 60", () => profile.Entities.AddFreeSymmetricParabolaByPVIAndCurveLength(At(60), 30));
Step("curve by K at 200", () => profile.Entities.AddFreeSymmetricParabolaByPVIAndK(At(200), 5));
Step("raise 120 by 0.2", () => At(120).Elevation = 101.2);
Step("raise curve PVI 60 by 0.3", () => At(60).Elevation = 102.3);
Step("move station 120 to 125", () => At(120).Station = s0 + 125);
Step("move curve PVI station 60 to 65", () => At(60).Station = s0 + 65);
Step("move first PVI 0 to 10", () => At(0).Station = s0 + 10);
Step("first PVI elevation", () => At(10).Elevation = 99.5);
Step("move last PVI 320 to 300", () => At(320).Station = s0 + 300);
Step("extend last PVI 300 to 310", () => At(300).Station = s0 + 310);
Step("set length on K curve", () => At(200).VerticalCurve.Length = 25);
Step("set K on length curve", () => ((ProfileParabolaSymmetric)At(65).VerticalCurve).K = 4);
Step("raise 125 after swapping", () => At(125).Elevation = 101.5);
Step("remove curve entity at 65", () => profile.Entities.Remove(At(65).VerticalCurve));
Step("add curve again at 65", () => profile.Entities.AddFreeSymmetricParabolaByPVIAndCurveLength(At(65), 20));
Step("remove curve PVI 200", () => profile.PVIs.Remove(At(200)));
Step("add PVI 180", () => profile.PVIs.AddPVI(s0 + 180, 104));
Step("add PVI inside curve at 60", () => profile.PVIs.AddPVI(s0 + 60, 101));
Step("add PVI after the end", () => profile.PVIs.AddPVI(s0 + 330, 107));
Step("add PVI before the start", () => profile.PVIs.AddPVI(s0 + 5, 99));
Step("move past neighbour 125 to 190", () => At(125).Station = s0 + 190);
Step("curve too long at 180", () => profile.Entities.AddFreeSymmetricParabolaByPVIAndCurveLength(At(180), 500));
Step("remove first PVI", () => profile.PVIs.Remove(profile.PVIs[0]));
Step("remove last PVI", () => profile.PVIs.RemoveAt(profile.PVIs.Count - 1));
object Read(Func<object> read) { try { return read(); } catch (System.Exception ex) { return ex.GetType().Name + ": " + ex.Message; } }
return new { alignment = alignment.Name, equations = alignment.StationEquations.Count,
    source = new { source.Name, mode = source.UpdateMode.ToString(), offsetParameters = Read(() => source.OffsetParameters?.ParentProfileId.IsNull) },
    created = new { mode = profile.UpdateMode.ToString(), dataSource = Read(() => profile.DataSourceId.IsNull) }, log };
