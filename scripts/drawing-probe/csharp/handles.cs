// Drawing probe, read only: names and handles of the fixture objects, for the
// recipes that are run by handle.
var alignments = new List<object>();
foreach (ObjectId id in CivilDoc.GetAlignmentIds())
{
    var alignment = (Alignment)Transaction.GetObject(id, OpenMode.ForRead);
    var profiles = new List<object>();
    foreach (ObjectId profileId in alignment.GetProfileIds())
    {
        var profile = (Profile)Transaction.GetObject(profileId, OpenMode.ForRead);
        profiles.Add(new { name = profile.Name, handle = profileId.Handle.ToString(), type = profile.ProfileType.ToString() });
    }
    alignments.Add(new
    {
        name = alignment.Name,
        handle = id.Handle.ToString(),
        startStation = alignment.StartingStation,
        endStation = alignment.EndingStation,
        profiles
    });
}
var surfaces = new List<object>();
foreach (ObjectId id in CivilDoc.GetSurfaceIds())
{
    var surface = (Autodesk.Civil.DatabaseServices.Surface)Transaction.GetObject(id, OpenMode.ForRead);
    surfaces.Add(new { name = surface.Name, handle = id.Handle.ToString() });
}
var corridors = new List<object>();
foreach (ObjectId id in CivilDoc.CorridorCollection)
{
    var corridor = (Corridor)Transaction.GetObject(id, OpenMode.ForRead);
    double[] stations = corridor.Baselines.Count > 0 ? corridor.Baselines[0].SortedStations() : new double[0];
    corridors.Add(new
    {
        name = corridor.Name,
        handle = id.Handle.ToString(),
        middleStation = stations.Length > 0 ? stations[stations.Length / 2] : double.NaN
    });
}
return new
{
    databaseFilename = Database.Filename,
    fingerprintGuid = Database.FingerprintGuid.ToString(),
    dbmod = System.Convert.ToInt32(Application.GetSystemVariable("DBMOD"), System.Globalization.CultureInfo.InvariantCulture),
    alignments,
    surfaces,
    corridors
};
