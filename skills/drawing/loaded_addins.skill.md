---
name: loaded_addins
category: drawing
description: List the add-ins loaded into this Civil 3D session (.NET assemblies and ObjectARX modules outside the installation and runtime folders) and flag those whose name or path matches given terms, before a large corridor write
requires_write: false
aliases: ["betöltött bővítmények listája", "loaded add-ins and plug-ins in Civil 3D", "háttérben olvasó bővítmény ellenőrzése nagy írás előtt", "Grading Optimization betöltve", "check loaded add-ins before large corridor write"]
workflow_tags: ["source_state", "audit"]
tested_civil_version: "2025"
validation_summary: "Live (smoke drawing, DBMOD unchanged): Grading Optimization flagged as groundforce2025.bundle, the MCP plugin by a custom term, 450 entries counted with the install folder. Field report behind the flag unverified. Record: corridor-lessons-1046bf9-2026-12-19.md"
parameters:
  - name: flagTerms
    type: string
    required: false
    description: Semicolon-separated texts; an add-in whose assembly name, module name or file path contains one (case ignored) is flagged (default "groundforce;TerrainOpt;GradingOptimization;Grading Optimization")
  - name: includeInstallFolder
    type: bool
    required: false
    description: Also list assemblies and modules from the AutoCAD/Civil 3D installation folder and the .NET runtime (default false)
  - name: limit
    type: int
    required: false
    description: Maximum rows listed, 1 to 2000 (default 300)
---

## Code Template

```csharp
var flagTerms = "groundforce;TerrainOpt;GradingOptimization;Grading Optimization";
var includeInstallFolder = false;
var limit = 300;

if (limit < 1 || limit > 2000) return new { success = false, error = "limit must be between 1 and 2000." };
var terms = (flagTerms ?? "").Split(';').Select(t => t.Trim()).Where(t => t.Length > 0).Distinct().ToArray();

string Folder(string path)
{
    try { return string.IsNullOrEmpty(path) ? null : System.IO.Path.GetFullPath(System.IO.Path.GetDirectoryName(path)).TrimEnd('\\', '/'); }
    catch (System.Exception ex) when (ex is not OperationCanceledException) { return null; }
}
// The folder of AutoCAD's own managed assembly is the installation folder.
var installFolder = Folder(typeof(Autodesk.AutoCAD.ApplicationServices.Application).Assembly.Location);
var runtimeFolder = Folder(typeof(object).Assembly.Location);
// The .NET runtime lives in dotnet\shared\Microsoft.NETCore.App\<version>; the Windows
// desktop runtime (WindowsBase, PresentationCore) beside it in Microsoft.WindowsDesktop.App.
var sharedRuntimeFolder = Folder(Folder(runtimeFolder));
if (!string.Equals(System.IO.Path.GetFileName(sharedRuntimeFolder ?? ""), "shared", StringComparison.OrdinalIgnoreCase))
    sharedRuntimeFolder = runtimeFolder;

bool Under(string path, string folder) =>
    !string.IsNullOrEmpty(path) && !string.IsNullOrEmpty(folder)
    && (string.Equals(Folder(path), folder, StringComparison.OrdinalIgnoreCase)
        || (Folder(path) ?? "").StartsWith(folder + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
string Bundle(string path)
{
    if (string.IsNullOrEmpty(path)) return null;
    foreach (var part in path.Split('\\', '/'))
        if (part.EndsWith(".bundle", StringComparison.OrdinalIgnoreCase)) return part;
    return null;
}
string Origin(string path)
{
    if (string.IsNullOrEmpty(path)) return "unknown";
    if (Under(path, installFolder)) return "installFolder";
    if (Under(path, runtimeFolder) || Under(path, sharedRuntimeFolder)) return "runtime";
    if (path.IndexOf("ApplicationPlugins", StringComparison.OrdinalIgnoreCase) >= 0) return "applicationPlugins";
    return "other";
}
string[] Matches(params string[] texts) =>
    terms.Where(t => texts.Any(x => !string.IsNullOrEmpty(x) && x.IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0)).ToArray();

var rows = new List<object>();
var total = 0;
var inMemory = 0;
var readErrors = 0;
var flagged = new List<object>();
var counts = new Dictionary<string, int>();
void Count(string kind, string origin)
{
    var key = kind + ":" + origin;
    counts[key] = counts.TryGetValue(key, out var n) ? n + 1 : 1;
}

foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
{
    string name = null, location = null, version = null;
    try
    {
        var assemblyName = assembly.GetName();
        name = assemblyName.Name;
        version = assemblyName.Version?.ToString();
        location = assembly.IsDynamic ? "" : assembly.Location;
    }
    catch (System.Exception ex) when (ex is not OperationCanceledException) { readErrors++; continue; }
    // Scripts compiled in memory (this one included) have no file.
    if (string.IsNullOrEmpty(location)) { inMemory++; continue; }
    var origin = Origin(location);
    if (!includeInstallFolder && (origin == "installFolder" || origin == "runtime")) continue;
    total++;
    Count("assembly", origin);
    var hits = Matches(name, location);
    if (hits.Length > 0) flagged.Add(new { kind = "assembly", name, location, matched = hits });
    if (rows.Count < limit)
        rows.Add(new { kind = "assembly", name, version, origin, bundle = Bundle(location), location, flagged = hits.Length > 0 });
}

// ObjectARX and DBX modules: native add-ins do not appear among the assemblies.
var modulesRead = true;
try
{
    foreach (string module in Autodesk.AutoCAD.Runtime.SystemObjects.DynamicLinker.GetLoadedModules())
    {
        if (string.IsNullOrWhiteSpace(module)) continue;
        var hasFolder = module.IndexOf('\\') >= 0 || module.IndexOf('/') >= 0;
        var origin = hasFolder ? Origin(module) : "unknown";
        if (!includeInstallFolder && (origin == "installFolder" || origin == "runtime")) continue;
        // A bare file name cannot be placed; keep it only when it is flagged or everything is wanted.
        var hits = Matches(module);
        if (!hasFolder && !includeInstallFolder && hits.Length == 0) continue;
        total++;
        Count("module", origin);
        if (hits.Length > 0) flagged.Add(new { kind = "module", name = System.IO.Path.GetFileName(module), location = module, matched = hits });
        if (rows.Count < limit)
            rows.Add(new { kind = "module", name = System.IO.Path.GetFileName(module), version = (string)null, origin, bundle = Bundle(module), location = module, flagged = hits.Length > 0 });
    }
}
catch (System.Exception ex) when (ex is not OperationCanceledException) { modulesRead = false; readErrors++; }

return new
{
    success = true,
    installFolder,
    flagTerms = terms,
    flaggedCount = flagged.Count,
    flagged,
    listed = rows.Count,
    total,
    truncated = total > rows.Count,
    counts,
    inMemoryAssemblies = inMemory,
    modulesRead,
    readErrors,
    addins = rows
};
```

## Usage Notes

- Read-only; it reads no drawing object and does not change `DBMOD`. It lists what the Civil 3D
  process has loaded: .NET assemblies with a file, and ObjectARX/DBX modules. By default the
  installation folder and the .NET runtime are left out, so what remains is mostly add-ins
  (`origin` `applicationPlugins` for bundles under an ApplicationPlugins folder, `other` for
  anything loaded from elsewhere, such as this MCP plugin or a NETLOAD).
- `flagged` lists the entries whose name or path contains one of `flagTerms`. The default terms
  aim at the Grading Optimization add-in. On a Civil 3D 2025 installation it was seen loaded from
  the bundle `groundforce2025.bundle` with assemblies such as `AeccUiMgdTerrainOpt` and
  `AeccMgdTerrainOptData` (identified by these names, not by a product label). Reported from
  field use (not reproduced): with it loaded, writes touching several hundred corridor objects
  led to `eAtMaxReaders`, a failed save and a fatal error, and with it turned off similar writes
  ran. Guide topic `corridors`.
- A flag is a reason to tell the user before a large corridor write, not a refusal. Unloading or
  turning off an add-in is the user's decision and needs Civil 3D restarted.
- Native modules reported by bare file name cannot be placed in a folder; they are listed only
  when flagged or with `includeInstallFolder: true`.
- `other` also holds Autodesk files loaded from outside the installation folder, such as the
  stock subassembly library; not every `other` entry is a third-party add-in.
- `counts` gives the number of entries by kind and origin over everything found, also beyond
  `limit`. With `includeInstallFolder: true` the list is long (about 450 entries were seen); a
  reply over the size limit is cut by the server, so keep `limit` small and read `counts`.
- Scripts compiled in memory (the MCP's own, this one included) are only counted
  (`inMemoryAssemblies`).
