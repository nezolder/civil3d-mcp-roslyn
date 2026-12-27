# Civil 3D MCP server (Roslyn)

An MCP server that lets an AI assistant work inside **Autodesk Civil 3D 2025**. Instead of a long
list of fixed tools, the assistant sends C#: either a reviewed recipe from the built-in catalogue,
run by name with parameters, or code it writes for the task. A plugin inside Civil 3D compiles the
code with Roslyn and runs it with full access to the Civil 3D and AutoCAD .NET APIs.

- **Three tools only:** read, write, and a recipe catalogue with API lookup.
- **82 reviewed recipes** for surfaces, alignments, profiles, sample lines and section views,
  corridors, data shortcuts, plotting, GIS file exchange and more.
- **Writes are guarded:** the target drawing is checked by path and fingerprint, a write can be
  previewed, backed up and saved, and every write returns a receipt of what it changed.
- **Honest about evidence:** what was proven in a running Civil 3D and what was only compiled is
  kept apart, recipe by recipe.

**Tried on:** the Hungarian version of Civil 3D 2025, most recently 2025.2.6, with metric drawings.
Other languages, modelling in feet and the update 2025.2.7, which moves Civil 3D to .NET 10, have not
been tried in a running Civil 3D yet. Details: [PROJECT_STATUS.md](PROJECT_STATUS.md#at-a-glance).

Windows only. Independent project, not affiliated with or endorsed by Autodesk; no Autodesk file is
included. MIT licence.

## How it works

```
AI assistant  --stdio-->  MCP server (Node.js)  --local TCP-->  Civil 3D plugin (C#)
(Claude, Codex, ...)      3 tools, recipe catalogue             Roslyn compiles the script and runs it
                                                                on Civil 3D's main thread in a transaction
```

1. The assistant asks the catalogue for a recipe, or writes its own C#.
2. It sends the recipe name with parameters, or the code, through `civil3d_query` (read) or
   `civil3d_execute` (write).
3. The plugin compiles and runs it inside Civil 3D.
4. The result comes back as JSON; a write also returns a receipt.

```
User: "What surfaces are in my drawing?"

Assistant calls civil3d_query with:
  var surfaces = new List<object>();
  foreach (ObjectId id in CivilDoc.GetSurfaceIds()) {
    var s = Transaction.GetObject(id, OpenMode.ForRead) as TinSurface;
    surfaces.Add(new { s.Name, s.Layer });
  }
  return surfaces;

Result: [{ "name": "EG", "layer": "C-TOPO-EG" }, ...]
```

## The three tools

| Tool | Purpose | Safety |
|------|---------|--------|
| `civil3d_query` | Runs C# for reading. Its transaction is never committed. Can also read a saved drawing file without opening it (`drawingFile`). | Trusted code only: it is not a sandbox for side effects outside the drawing. |
| `civil3d_execute` | Runs C# with write access. Supports transaction preview, a clean-drawing check, backup, save and a receipt listing added, modified and erased objects. | Can change the drawing. Effects outside the transaction can persist even in preview. |
| `civil3d_skills` | The recipe catalogue (`list`, `search`, `get`), `api_lookup` in the loaded Civil 3D API, `status`, the working `guide`, and `result` pages of previously generated data. | Reads metadata or existing results. Runs no drawing command. |

The server hands the assistant its own working order (status first, identifying the target drawing,
the inputs of a write, the receipt, what to do after an error), so nothing else has to be installed.
It is written in one place, **[docs/USAGE.md](docs/USAGE.md)**, and this README does not restate it.

## Quick start

You need Windows, Civil 3D 2025 and [Node.js](https://nodejs.org/) 20 or later.

1. Download `civil3d-mcp-<commit>.zip` from the
   [newest release](https://github.com/nezolder/civil3d-mcp-roslyn/releases/latest) and unpack it.
2. Close Civil 3D and the AI client, then run this command in the unpacked folder:

   ```powershell
   node install.mjs --server --plugin
   ```

3. Add the server to your AI client with the settings the installer prints, for example in Claude
   Code:

   ```powershell
   claude mcp add civil3d --scope user -- node "$env:LOCALAPPDATA\Civil3dMcpRoslyn\server\build\index.js"
   ```

4. Start Civil 3D and allow the plugin to load when prompted. Open a drawing and ask the
   assistant what is in it.

Other clients, updating, building from source, settings and several Civil 3D instances at once:
**[docs/INSTALL.md](docs/INSTALL.md)**.

## Recipes

The catalog contains **82 skills**. A recipe ("skill") is a reviewed, documented C# template in
`skills/<category>/`. Recipes marked `run_by_name` (82 of 82, every recipe) can run directly with
`skill` and `params` instead of `code`, so the template is not sent back and forth; an assistant can
also fetch a recipe and adapt its code. The full list is in **[docs/RECIPES.md](docs/RECIPES.md)**.
For a different language, country kit or office standard, see
[working with project templates](docs/TEMPLATES.md) for styles, codes, units and plot settings.

| Area | Examples of what the recipes do |
| --- | --- |
| Drawing and files | Describe a drawing, picture a view as it would plot, check and plot sheets to PDF, read a saved file back after a write, switch between open drawings |
| Surfaces and volumes | List and query surfaces, compare two surfaces, build a TIN surface, breaklines from survey strings, delete surface points, a volume surface and cut/fill inside boundaries |
| Alignments | Create from a polyline or from PIs with arcs and clothoids, dynamic offset alignments, station and offset conversion, geometry audit |
| Profiles | Design profile from explicit PVIs (curves by length or K-value), ground profile with a profile view, elevation at a station |
| Sample lines and section views | Sample lines at stations or on surveyed cross rows, section view groups sized to sheets, section sources, material quantities |
| Corridors and assemblies | Point, link and shape codes from assemblies and built sections, surface inputs, regions, target audit, rebuild, extra stations at sample lines |
| Data shortcuts, pipes, points | Audit a shortcut folder and reference state, gravity pipe network check, COGO points |

Use the [corridor code guide](docs/CORRIDOR_CODES.md) to find point, link and shape
labels in any language, check which ones build a surface and measure the selected strip.

Search understands English and Hungarian task words. Next to the recipes the server ships four short
task guides (MCP Skills extension) that tell an assistant which recipes answer which kind of
question. Details: [docs/SKILL_CATALOG.md](docs/SKILL_CATALOG.md) and
[docs/ENGINEERING_SKILLS.md](docs/ENGINEERING_SKILLS.md).

## Writing safely

A write names its target drawing (`expectedDrawing`: full path and fingerprint), and the plugin
checks it immediately before it touches the drawing. On top of that `civil3d_execute` can:

- refuse a drawing with unsaved changes (`requireClean`),
- copy the saved file first (`backup`) and save after the change (`saveDrawing`),
- run as a `preview` that abandons its transaction and checks the observed rollback,
- return a **receipt**: committed or not, saved or not, the backup path, and the objects added,
  modified and erased, counted by the plugin itself and not by the script,
- **undo** its own last write (`undoWriteId`) while nothing else has happened in the drawing.

After a timeout or an unknown outcome, the server never retries a write automatically. Every write
request is also noted in a local journal. Details: [docs/WRITE_SAFETY.md](docs/WRITE_SAFETY.md) and
[docs/ERRORS.md](docs/ERRORS.md).

When a dialog or a waiting command keeps Civil 3D from working, the error and `status` name it, with
its text and buttons. The answer stays with the user: no button is ever pressed for them.

The inline script value is limited to 40000 characters of JSON before metadata such as
truncation notices, file references and receipts. A `double` is rounded to 10 significant digits, a collection keeps its first 1000 items
(and lists stop taking items once about 10000 values were converted), and nesting goes to depth 8.
Whatever was cut is reported in the reply. Details: [docs/SCRIPTING.md](docs/SCRIPTING.md).

## Security in short

The plugin listens on the local loopback address only and runs a request only when it presents the
session's random token, which the server reads from the user's own profile folder. A script guard
refuses processes, file deletion, network, registry, assembly loading and native calls. The guard is
a guardrail, not a trust boundary: both code tools run real C# inside Civil 3D, so use them only
with code and assistants you trust, and keep the client's approval prompt on for writes. Details:
[docs/SECURITY.md](docs/SECURITY.md).

## Documentation

| Document | What it covers |
| --- | --- |
| [docs/INSTALL.md](docs/INSTALL.md) | Installing from the release package, connecting clients, updating, building from source, folders, environment variables, several Civil 3D instances |
| [docs/USAGE.md](docs/USAGE.md) | The working order for assistants; the server serves this text itself |
| [docs/RECIPES.md](docs/RECIPES.md) | Every recipe, by category |
| [docs/SKILL_CATALOG.md](docs/SKILL_CATALOG.md) | Search, the parameter card, running by name, recipe metadata, task guides, API lookup |
| [docs/ENGINEERING_SKILLS.md](docs/ENGINEERING_SKILLS.md) | Six engineering recipes in detail, with their limits and upstream attribution |
| [docs/SCRIPTING.md](docs/SCRIPTING.md) | Script globals, type names, return values and limits, pictures, reading another drawing, offline compile check |
| [docs/WRITE_SAFETY.md](docs/WRITE_SAFETY.md) | Write inputs, receipt, backup copies, change list, preview, undo of the last write, journal, idempotency key |
| [docs/ERRORS.md](docs/ERRORS.md) | Structured errors, time limit and cancelling, a call that cannot start, a stuck operation |
| [docs/SECURITY.md](docs/SECURITY.md) | Script guard, session token, the local connection, audit log |
| [docs/LIVE_SMOKE.md](docs/LIVE_SMOKE.md) | The one-command live test on a generated drawing |
| [PROJECT_STATUS.md](PROJECT_STATUS.md) | Current state: what is proven live, what only offline, known limits |
| [CHANGELOG.md](CHANGELOG.md) | Dated history with the evidence of each change |
| [docs/validation/](docs/validation/README.md) | Records of the live tests in Civil 3D |
| [CONTRIBUTING.md](CONTRIBUTING.md) | Checks before a pull request, rules for live tests, releases |
| [PROVENANCE.md](PROVENANCE.md) | Upstream projects, attribution and licences |

## Development

```powershell
npm ci
npm run build
node scripts/fetch-autodesk-references.mjs    # reference assemblies from Autodesk's public NuGet packages
dotnet build plugin/Civil3dMcpPlugin -c Release
```

Tests, the recipe compile check and the rules for testing against a live Civil 3D are in
[CONTRIBUTING.md](CONTRIBUTING.md). `npm run smoke:live -- --start-civil` runs the
[live smoke test](docs/LIVE_SMOKE.md) on a drawing it generates itself. A measurement harness for
comparing builds is described in [benchmark/README.md](benchmark/README.md).

## Lineage and licence

The project is derived from [barbosaihan/civil3d-mcp](https://github.com/barbosaihan/civil3d-mcp)
and keeps its central idea, a small tool surface over dynamically compiled C#. Other Civil 3D MCP
projects were reviewed for individual ideas; [PROVENANCE.md](PROVENANCE.md) lists them with their
licences.

[MIT](LICENSE). Autodesk and Civil 3D are trademarks of Autodesk, Inc. Autodesk assemblies and
other proprietary Civil 3D files are not part of this repository; you need your own licensed
Civil 3D 2025.
