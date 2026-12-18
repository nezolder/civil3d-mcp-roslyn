---
name: loaded_addins
category: drawing
description: List the add-ins loaded into this Civil 3D session (.NET assemblies and ObjectARX modules outside the installation and runtime folders) and flag those whose name or path matches given terms, before a large corridor write
requires_write: false
aliases: ["betöltött bővítmények listája", "loaded add-ins and plug-ins in Civil 3D", "háttérben olvasó bővítmény ellenőrzése nagy írás előtt", "Grading Optimization betöltve", "check loaded add-ins before large corridor write"]
workflow_tags: ["source_state", "audit"]
tested_civil_version: "2025"
validation_summary: "Offline: 2025 API compilation only. Live run, the default flag terms (guessed from the product name) and the field report behind them (Grading Optimization before eAtMaxReaders and fatal errors in large corridor writes) are unverified."
parameters:
  - name: flagTerms
    type: string
    required: false
    description: Semicolon-separated texts; an add-in whose assembly name, module name or file path contains one (case ignored) is flagged (default "GradingOptimization;Grading Optimization;GradingOpt")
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
var flagTerms = "GradingOptimization;Grading Optimization;GradingOpt";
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
    if (Under(path, runtimeFolder)) return "runtime";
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
  aim at the Grading Optimization add-in: reported from field use (not reproduced), with it loaded
  writes touching several hundred corridor objects led to `eAtMaxReaders`, a failed save and a
  fatal error, and with it turned off similar writes ran. The terms are a guess at its file
  names; when the user knows the add-in's folder, pass its name. Guide topic `corridors`.
- A flag is a reason to tell the user before a large corridor write, not a refusal. Unloading or
  turning off an add-in is the user's decision and needs Civil 3D restarted.
- Native modules reported by bare file name cannot be placed in a folder; they are listed only
  when flagged or with `includeInstallFolder: true`.
- Scripts compiled in memory (the MCP's own, this one included) are only counted
  (`inMemoryAssemblies`).
