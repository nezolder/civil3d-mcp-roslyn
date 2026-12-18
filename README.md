# Civil 3D MCP server (Roslyn)

This MCP server lets an AI assistant work inside **Autodesk Civil 3D 2025**.
Instead of relying on a long list of fixed tools, the assistant sends C# code.
It can run a reviewed recipe from the built-in catalogue by name with
parameters, or it can write code for a specific task. A plugin inside Civil 3D
compiles the code with Roslyn and executes it with full access to the Civil 3D
and AutoCAD .NET APIs.

- **Just three tools:** Reading, writing, and a recipe catalogue with API
  lookup.
- **69 reviewed recipes:** Covering surfaces, alignments, profiles, sample lines
  and section views, corridors, data shortcuts, plotting, GIS file exchange, and
  more.
- **Guarded writes:** The target drawing is verified by path and fingerprint.
  Writes can be previewed, backed up, and saved, and every write returns a
  receipt describing what changed.
- **Clear evidence reporting:** Results verified in a running Civil 3D
  environment are distinguished from results verified only through compilation,
  recipe by recipe.

Windows only. This is an independent project, not affiliated with or endorsed by
Autodesk. No Autodesk files are included. Licensed under the MIT licence.

## How it works

```text
AI assistant --stdio--> MCP server (Node.js) --local TCP--> Civil 3D plugin (C#)
(Claude, Codex, ...)   3 tools, recipe catalogue       Roslyn compiles the script
                                                      and runs it on Civil 3D's
                                                      main thread in a transaction
```

1. The assistant searches the catalogue for a recipe or writes its own C# code.
2. It sends the recipe name and parameters, or the code, through `civil3d_query`
   (read) or `civil3d_execute` (write).
3. The plugin compiles and executes the code inside Civil 3D.
4. The result is returned as JSON. Write operations also return a receipt.

For example:

```text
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

| Tool              | Purpose                                                                                                                                                                            | Safety                                                                                      |
| ----------------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | ------------------------------------------------------------------------------------------- |
| `civil3d_query`   | Runs C# code for reading. Its transaction is never committed. It can also read a saved drawing file without opening it (`drawingFile`).                                            | Trusted code only. This is not a sandbox for side effects outside the drawing.              |
| `civil3d_execute` | Runs C# code with write access. Supports transaction previews, clean-drawing checks, backups, saving, and receipts listing added, modified, and erased objects.                    | Can modify the drawing. Effects outside the transaction may persist, even during a preview. |
| `civil3d_skills`  | Provides the recipe catalogue (`list`, `search`, `get`), `api_lookup` for the loaded Civil 3D API, `status`, the working `guide`, and `result` pages of previously generated data. | Reads metadata or existing results. Does not execute drawing commands.                      |

The server provides the assistant with a built-in workflow covering status
checks, target drawing identification, write parameters, receipts, and error
handling. No additional workflow installation is required.

This workflow is documented in [docs/USAGE.md](docs/USAGE.md), so it is not
repeated here.

## Quick start

You need Windows, Autodesk Civil 3D 2025, and Node.js 20 or later.

1. Download `civil3d-mcp-<commit>.zip` from the latest release and extract it.

2. Close Civil 3D and your AI client, then run the following command from the
   extracted folder:

   ```powershell
   node install.mjs --server --plugin
   ```

3. Add the server to your AI client using the settings printed by the installer.
   For example, in Claude Code:

   ```powershell
   claude mcp add civil3d --scope user -- node "$env:LOCALAPPDATA\Civil3dMcpRoslyn\server\build\index.js"
   ```

4. Start Civil 3D and allow it to load the plugin when prompted. Open a drawing
   and ask the assistant what it contains.

For instructions on other clients, updating, building from source, settings, and
running multiple Civil 3D instances, see [docs/INSTALL.md](docs/INSTALL.md).

## Recipes

The catalogue contains **69 skills**. Each recipe (also called a "skill") is a
reviewed and documented C# template stored in `skills/<category>/`.

Recipes marked `run_by_name` can be executed directly using `skill` and `params`
instead of `code`. All 69 recipes support this capability, so the template does
not need to be sent back and forth. An assistant can also retrieve a recipe and
adapt its code.

The complete list is available in [docs/RECIPES.md](docs/RECIPES.md).

For different languages, country kits, or office standards, see the guidance on
working with project templates for styles, codes, units, and plot settings.

| Area                              | Examples of what the recipes do                                                                                                                                                                      |
| --------------------------------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Drawing and files                 | Describe a drawing, preview how a view would plot, check and plot sheets to PDF, read a saved file after a write, and switch between open drawings.                                                  |
| Surfaces and volumes              | List and query surfaces, compare two surfaces, build a TIN surface, create breaklines from survey strings, delete surface points, create a volume surface, and calculate cut/fill within boundaries. |
| Alignments                        | Create alignments from polylines or PIs with arcs and clothoids, create dynamic offset alignments, convert stations and offsets, and audit geometry.                                                 |
| Profiles                          | Create design profiles from explicit PVIs (with curves defined by length or K-value), create ground profiles with profile views, and retrieve elevations at stations.                                |
| Sample lines and section views    | Create sample lines at stations or along surveyed cross rows, create section view groups sized for sheets, manage section sources, and calculate material quantities.                                |
| Corridors and assemblies          | Inspect point, link, and shape codes from assemblies and built sections; examine surface inputs, regions, and targets; rebuild corridors; and add stations at sample lines.                          |
| Data shortcuts, pipes, and points | Audit data shortcut folders and reference states, check gravity pipe networks, and work with COGO points.                                                                                            |

Use the corridor code guide to find point, link, and shape labels in any
language, check which codes can build a surface, and measure the selected strip.

Search supports English and Hungarian task terminology.

In addition to the recipes, the server includes four short task guides (MCP
Skills extension). These help assistants identify which recipes are appropriate
for different types of questions.

For details, see [docs/SKILL_CATALOG.md](docs/SKILL_CATALOG.md) and
[docs/ENGINEERING_SKILLS.md](docs/ENGINEERING_SKILLS.md).

## Writing safely

Every write identifies its target drawing using `expectedDrawing`, which
includes the full path and fingerprint. The plugin verifies this information
immediately before modifying the drawing.

In addition, `civil3d_execute` can:

- Refuse to proceed if the drawing contains unsaved changes (`requireClean`).
- Create a copy of the saved file before making changes (`backup`) and save the
  drawing afterward (`saveDrawing`).
- Run a `preview` that abandons the transaction and checks the observed
  rollback.
- Return a **receipt** indicating whether the transaction was committed, whether
  the drawing was saved, the backup path, and the objects added, modified, or
  erased. These changes are counted by the plugin itself rather than by the
  script.

After a timeout or an unknown outcome, the server does not automatically retry a
write. Every write request is also recorded in a local journal.

For details, see [docs/WRITE_SAFETY.md](docs/WRITE_SAFETY.md) and
[docs/ERRORS.md](docs/ERRORS.md).

The inline script value is limited to **40,000 characters of JSON**, before
metadata such as truncation notices, file references, and receipts is added.

Additional output limits include:

- A `double` value is rounded to 10 significant digits.
- A collection retains its first 1,000 items.
- Lists stop accepting additional items after approximately 10,000 values have
  been converted.
- Nesting is limited to a depth of 8.

Any truncated content is reported in the response.

For details, see [docs/SCRIPTING.md](docs/SCRIPTING.md).

## Security in short

The plugin listens only on the local loopback address. It processes requests
only when they include the session's random token, which the server reads from
the user's profile folder.

A script guard blocks process execution, file deletion, network access, registry
access, assembly loading, and native calls.

**The script guard is a guardrail, not a security boundary.** Both
code-execution tools run real C# inside Civil 3D.

Only use these tools with code and AI assistants you trust, and keep your AI
client's approval prompts enabled for write operations.

For details, see [docs/SECURITY.md](docs/SECURITY.md).

## Documentation

| Document                                                 | What it covers                                                                                                                                                 |
| -------------------------------------------------------- | -------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| [docs/INSTALL.md](docs/INSTALL.md)                       | Installing from release packages, connecting clients, updating, building from source, folders, environment variables, and running multiple Civil 3D instances. |
| [docs/USAGE.md](docs/USAGE.md)                           | The assistant's working workflow, which the server also provides directly.                                                                                     |
| [docs/RECIPES.md](docs/RECIPES.md)                       | Every recipe, organized by category.                                                                                                                           |
| [docs/SKILL_CATALOG.md](docs/SKILL_CATALOG.md)           | Search, parameter cards, running recipes by name, recipe metadata, task guides, and API lookup.                                                                |
| [docs/ENGINEERING_SKILLS.md](docs/ENGINEERING_SKILLS.md) | Six engineering recipes in detail, including their limitations and upstream attribution.                                                                       |
| [docs/SCRIPTING.md](docs/SCRIPTING.md)                   | Script globals, type names, return values and limits, pictures, reading another drawing, and offline compilation checks.                                       |
| [docs/WRITE_SAFETY.md](docs/WRITE_SAFETY.md)             | Write inputs, receipts, backup copies, change lists, previews, journals, and idempotency keys.                                                                 |
| [docs/ERRORS.md](docs/ERRORS.md)                         | Structured errors, time limits, cancellation, calls that cannot start, and stuck operations.                                                                   |
| [docs/SECURITY.md](docs/SECURITY.md)                     | Script guards, session tokens, local connections, and audit logs.                                                                                              |
| [docs/LIVE_SMOKE.md](docs/LIVE_SMOKE.md)                 | The one-command live test using a generated drawing.                                                                                                           |
| [PROJECT_STATUS.md](PROJECT_STATUS.md)                   | Current project status, including live verification, offline-only verification, and known limitations.                                                         |
| [CHANGELOG.md](CHANGELOG.md)                             | Dated project history and supporting evidence for changes.                                                                                                     |
| [docs/validation/](docs/validation/)                     | Records of live tests performed in Civil 3D.                                                                                                                   |
| [CONTRIBUTING.md](CONTRIBUTING.md)                       | Checks required before submitting pull requests, rules for live testing, and release procedures.                                                               |
| [PROVENANCE.md](PROVENANCE.md)                           | Upstream projects, attribution, and licences.                                                                                                                  |

## Development

```powershell
npm ci
npm run build
node scripts/fetch-autodesk-references.mjs # Autodesk NuGet references
dotnet build plugin/Civil3dMcpPlugin -c Release
```

Testing instructions, recipe compilation checks, and requirements for testing
against a running Civil 3D instance are documented in
[CONTRIBUTING.md](CONTRIBUTING.md).

To run the live smoke test against a drawing generated by the test itself:

```powershell
npm run smoke:live -- --start-civil
```

A measurement harness for comparing builds is described in
[benchmark/README.md](benchmark/README.md).

## Lineage and licence

This project is derived from barbosaihan/civil3d-mcp and retains its central
concept: a small set of tools built around dynamically compiled C#.

Other Civil 3D MCP projects were reviewed for individual ideas. See
[PROVENANCE.md](PROVENANCE.md) for details and their respective licences.

This project is licensed under the MIT licence.

Autodesk and Civil 3D are trademarks of Autodesk, Inc. Autodesk assemblies and
other proprietary Civil 3D files are not included in this repository. You must
have your own licensed copy of Autodesk Civil 3D 2025.
