using Autodesk.Civil.DatabaseServices;
using System.Text.Json.Nodes;

namespace RecipeFixtures;

internal static partial class Cases
{
  private static void ObjectNames(Recipes recipes)
  {
    // These are adversarial inventories. They do not assume every Civil release
    // permits every case variant within the same site, type or document.
    static Alignment Axes(Model model)
    {
      var axis = new Alignment { Name = "Áx" };
      model.CivilDoc.Alignments.Add(model.Database.Add(0x10, new Alignment { Name = "ÁX", Origin = 50 }));
      model.CivilDoc.Alignments.Add(model.Database.Add(0x11, axis));
      axis.Profiles.Add(model.Database.Add(0x21, new Profile { Name = "設計AB", Elevations = _ => 75 }));
      axis.Profiles.Add(model.Database.Add(0x22, new Profile { Name = "設計ab", Elevations = _ => 55 }));
      model.Inputs["alignmentName"] = "Áx";
      return axis;
    }

    var station = recipes.Create("alignments/station_offset");
    var axis = Axes(station);
    station.Inputs["station"] = 120.5;
    var plan = station.Read();
    Check((string?)plan["alignmentHandle"] == "11" && (double?)plan["x"] == 120.5, "station uses exact alignment");
    station.Inputs.Remove("station");
    station.Inputs["x"] = 100d;
    station.Inputs["y"] = -3d;
    Check((string?)station.Read()["alignmentHandle"] == "11", "projection uses exact alignment");
    station.Inputs["alignmentName"] = "áX";
    var ambiguous = station.Read();
    Check((int?)ambiguous["matches"] == 2 && ambiguous["x"] == null &&
      (string?)ambiguous["candidates"]![1]!["handle"] == "11", "ambiguous axis returns candidates");
    axis.Name = "ÁX";
    station.Inputs["alignmentName"] = "ÁX";
    Check((int?)station.Read()["matches"] == 2, "duplicate exact axis is ambiguous too");

    var height = recipes.Create("profiles/profile_elevation_at_station");
    Axes(height);
    height.Inputs["station"] = 120.5;
    height.Inputs["profileName"] = "設計ab";
    var profile = height.Read();
    Check((string?)profile["profileHandle"] == "22" && (double?)profile["elevation"] == 55,
      "exact profile lookup on exact axis");
    height.Inputs["profileName"] = "設計Ab";
    Check((int?)height.Read()["matches"] == 2, "ambiguous profile returns candidates");

    static (TinSurface, TinSurface) Terrain(Model model)
    {
      var first = new TinSurface { Name = "Gelände", Elevations = (_, _) => 110 };
      var last = new TinSurface { Name = "GELÄNDE", Elevations = (_, _) => 120 };
      foreach (var t in new[] { first, last }) t.Vertices.Add(new(new(3, 5, 6)));
      model.CivilDoc.Surfaces.Add(model.Database.Add(0xA1, first));
      model.CivilDoc.Surfaces.Add(model.Database.Add(0xB2, last));
      model.Inputs["surfaceName"] = last.Name;
      return (first, last);
    }
    var surface = recipes.Create("surfaces/surface_elevation");
    Terrain(surface);
    surface.Inputs["x"] = 3d;
    surface.Inputs["y"] = 5d;
    Check((double?)surface.Read()["elevation"] == 120, "correct terrain elevation");
    surface.Inputs["surfaceName"] = "gelände";
    Check((int?)surface.Read()["matches"] == 2, "ambiguous terrain");
    var report = recipes.Create("workflows/earthwork_report");
    Terrain(report);
    Axes(report);
    var stats = report.Read();
    Check((string?)stats["surfaceHandle"] == "B2" && (string?)stats["alignments"]![1]!["profiles"]![1]!["handle"] == "22",
      "report resolves source and identifies each profile");
    var volume = recipes.Create("surfaces/surface_volume");
    volume.CivilDoc.Surfaces.Add(volume.Database.Add(0xD1, new TinVolumeSurface { Name = "VOL" }));
    volume.CivilDoc.Surfaces.Add(volume.Database.Add(0xD2, new TinVolumeSurface { Name = "Vol" }));
    volume.Inputs["surfaceName"] = "Vol";
    Check((string?)volume.Read()["handle"] == "D2", "exact TIN volume surface");
    volume.Inputs["surfaceName"] = "vol";
    Check((int?)volume.Read()["matches"] == 2, "ambiguous TIN volume surface");

    // One surface that nothing was added to yet must not end the whole answer (seen in ten tutorial drawings).
    var inventory = recipes.Create("surfaces/list_surfaces");
    Terrain(inventory).Item1.Vertices.Clear();
    var surfaces = inventory.Read()["surfaces"]!;
    Check((string?)surfaces[0]!["statistics"] == "The surface has no point or triangle." && surfaces[0]!["numberOfPoints"] == null
      && (int?)surfaces[1]!["numberOfPoints"] == 1 && surfaces[1]!["statistics"] == null, "an empty surface is listed with the others");

    var remove = recipes.Create("surfaces/delete_tin_surface_points");
    var (first, last) = Terrain(remove);
    remove.Inputs["points"] = new[] { (3d, 5d) };
    remove.Inputs["listOnly"] = true;
    var listed = remove.Read();
    Check((string?)listed["handle"] == "B2" && (int?)listed["matched"] == 1, "listOnly reports exact surface handle");
    remove.Inputs["listOnly"] = false;
    foreach (var wrong in new[] { "A1", "0", "xyz", "9", " " })
    {
      remove.Inputs["surfaceHandle"] = wrong;
      Check((bool?)remove.Read()["success"] == false, "refuse stale, different or invalid handle");
    }
    remove.Inputs.Remove("surfaceHandle");
    remove.Inputs["surfaceName"] = "gelände";
    Check((bool?)remove.Read()["success"] == false, "refuse ambiguous surface before edits");
    remove.Inputs["surfaceName"] = (string)listed["surface"]!;
    first.Name = last.Name;
    Check((bool?)remove.Read()["success"] == false && first.Operations.Count + last.Operations.Count == 0,
      "two identical names cannot trigger a delete by name");
    remove.Inputs["surfaceHandle"] = "00b2";
    Check((int?)remove.Read()["deleted"] == 1 && first.Vertices.Count == 1 && last.Vertices.Count == 0,
      "only the requested exact name and handle can be edited");

    var export = recipes.Create("gis/export_alignment_axis");
    var dir = Directory.CreateTempSubdirectory("axis-");
    try
    {
      export.Database.Filename = Path.Combine(dir.FullName, "計画.dwg");
      var selected = Axes(export);
      selected.Name = "A 1";
      export.Inputs["alignmentName"] = selected.Name;
      var written = export.Read();
      var path = (string)written["outputPath"]!;
      var data = JsonNode.Parse(File.ReadAllText(path))!;
      Check((string?)data["source"]!["handle"] == "11" && (bool?)export.Read()["success"] == true,
        "an updated export of the same axis can replace its file");
      export.DrawingFile = export.Database.Filename;
      Check((bool?)export.Read()["success"] == true && (string?)JsonNode.Parse(File.ReadAllText(path))!["drawing"] == export.Database.Filename,
        "a drawing that is read from disk, without a document");
      export.DrawingFile = null;
      var prior = File.ReadAllText(path);
      var other = new Alignment { Name = "A_1" };
      export.CivilDoc.Alignments.Add(export.Database.Add(0x12, other));
      export.Inputs["alignmentName"] = other.Name;
      Check((bool?)export.Read()["success"] == false && File.ReadAllText(path) == prior, "two names become one filename");
      export.Inputs["outputPath"] = path;
      export.Inputs["alignmentName"] = selected.Name;
      export.Database.Filename = Path.Combine(dir.FullName, "else.dwg");
      Check((bool?)export.Read()["success"] == false && File.ReadAllText(path) == prior, "same handle in another drawing");
      File.WriteAllText(path, "{\"format\":\"civil3d-mcp-axis/1\"");
      Check((bool?)export.Read()["success"] == false, "invalid previous export");
    }
    finally { dir.Delete(true); }
    Console.WriteLine("PASS exact and ambiguous object names, TIN edit identity and colliding axis filenames");
  }
}
