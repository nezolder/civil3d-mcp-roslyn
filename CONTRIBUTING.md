# Contributing

## Scope

- The server has exactly three public tools. New capability goes into recipes
  (`skills/<category>/<name>.skill.md`), not into a new tool; the recipe format is in
  [docs/SKILL_CATALOG.md](docs/SKILL_CATALOG.md).
- A change should answer a problem seen in real work, or a validation that is still missing.
- The repository is public and is about controlling Civil 3D only. It holds no client or project
  data, no office-specific standards, style or layer names, and no personal paths, computer names
  or network shares; office habits are recipe parameters. Repository text is English. The same holds
  for pull request texts and commit messages. `scripts/check-public-text.mjs` looks for such text in
  all of them on every pull request ([workflow](.github/workflows/public-text.yml)).
- Work on a branch and merge to `main` through a pull request with green CI.

## Setting up

```bash
npm ci
npm run build
node scripts/fetch-autodesk-references.mjs   # or copy the DLLs from a Civil 3D 2025 installation
dotnet build plugin/Civil3dMcpPlugin -c Release
```

Needs Node.js 22 or later and the .NET 8 SDK. `global.json` pins the 8.0 SDK (any 8.0.x feature
band), so `dotnet` uses it in the repository even where a newer SDK is installed.
`civil3d-mcp-roslyn.sln` holds the plugin and the five test projects, for `dotnet build
civil3d-mcp-roslyn.sln` and for editors and language servers. The reference assemblies are described in
[C_References/README.md](C_References/README.md); they are never committed. On Linux add
`-p:EnableWindowsTargeting=true` to the plugin build. The plugin core tests use test doubles and
run on Linux too. The Autodesk assemblies themselves cannot be loaded there. CI runs on Windows with
the regional setting hu-HU, so text built from numbers must use `CultureInfo.InvariantCulture`.

## Checks before a pull request

- `node --test tests/errors/*.test.mjs tests/skills/*.test.mjs tests/transport/*.test.mjs tests/plugin/*.test.mjs tests/benchmark/*.test.mjs`
- `npm run test:plugin` and `npm run test:transport` include the .NET tests
- `npm run test:road` runs the [offline road workflow](tests/road/README.md)
  through the MCP server and Roslyn without Autodesk assemblies
- `npm run test:skills` compiles every recipe against the Civil 3D 2025 reference assemblies
  (see [C_References/README.md](C_References/README.md); without Civil 3D,
  `node scripts/fetch-autodesk-references.mjs` fetches them). CI runs it on every pull request too.
- `npm run test:mcp`
- `npm run test:smoke` (the live smoke runner against a simulated Civil 3D)
- `npm run test:packaging` (the connector plugin in `packaging/claude-plugin/`, `packaging/codex-plugin/`
  and `packaging/antigravity-plugin/`, the release package with its installer, and the check for
  private text; `node scripts/check-public-text.mjs` runs that one alone)
- After changing `packaging/codex-plugin/`: `node scripts/package-connector.mjs`, then
  `node scripts/check-codex-install.mjs --codex-js <@openai/codex>/bin/codex.js` (CI runs it too)

To measure repeated named reads locally after `npm run build`, run
`node tests/roslyn/measure-query-cache.mjs`. Five rounds alternate the order of
three separate .NET processes. Each warms the compiler, clears the cache and
checks 100 coordinate pairs on a simulated straight alignment. The JSON
includes all runs and medians for different literal inputs, different
parameterized inputs and one repeated literal. This measures script execution
and serialization with the real Roslyn compiler. Civil 3D and network costs
are outside this experiment.

Offline tests and a successful compile are not evidence of how Civil 3D behaves; a change that
touches live behaviour needs a live test.

## Development tests against Civil 3D

A development test of this repository (a new recipe, a plugin build, a server change) must never
modify a real work project:

- Test on a throwaway copy of a drawing, made for the test. Never open a work-project drawing
  for writing during a test, and never change its sources: referenced drawings (xrefs), data
  shortcut files and folders, and GIS or survey source files (for example shapefiles).
- The copy needs the owner's explicit agreement when it is taken from a work project.
- Keep an unchanged, time-stamped copy of the test drawing before the first write, and follow
  the working order in [docs/USAGE.md](docs/USAGE.md): identify the drawing, write with
  `expectedDrawing`, `requireClean`, `backup` and `saveDrawing`, then read the result back
  independently.
- After a timeout, a fatal error or an unknown outcome, never send the write again automatically;
  find out what happened first (journal, receipt, a read).
- Do not close or restart Civil 3D sessions that someone else is working in.
- Record what was proven, and on which commit, in `docs/validation/`.
- The live smoke test ([docs/LIVE_SMOKE.md](docs/LIVE_SMOKE.md)) builds its own test drawing and
  needs no copy of a work drawing; run it after installing a new plugin and server.
- To test another machine without a development setup, build the server and plugin
  from the same clean commit, then run `node scripts/package-release.mjs --include-smoke`.
  The prebuilt test kit and checksum go to `dist/smoke/`. Use a separate output
  folder from published releases, which omit the runner.

## Documentation

- [README.md](README.md) is the short entry page. Reference text belongs in `docs/`
  ([index](docs/README.md)); the working order for assistants is written only in
  [docs/USAGE.md](docs/USAGE.md), which the server serves and whose size is limited by a test.
- With each feature, add a dated entry to [CHANGELOG.md](CHANGELOG.md) that ends with its evidence
  boundaries (proven offline, proven live, unverified), and update
  [PROJECT_STATUS.md](PROJECT_STATUS.md) where the current state changed.
- After adding or removing a recipe, update the counts in `README.md` and `PROJECT_STATUS.md` in
  their fixed wording and the recipe's row in [docs/RECIPES.md](docs/RECIPES.md);
  `tests/skills/documented-counts.test.mjs` fails until they match.
- A live test record is one file, `docs/validation/<topic>-<commit>-<date>.md`, with a row in
  [docs/validation/README.md](docs/validation/README.md). Carry its result into the recipe's
  `validation_summary`, keeping proven, reported and unverified apart.

## Releases

- **Server and plugin:** the [release workflow](.github/workflows/release.yml) builds every change
  on `main` that reaches the server or the plugin and publishes the package as the GitHub Release
  `build-<date>-<commit>`. Nothing has to be done by hand; a change to documentation alone makes no
  release.
- **Connector plugin:** to release a new version of `nezolder-civil3d-mcp`, raise `version` in both
  manifests (`packaging/claude-plugin/.claude-plugin/plugin.json`,
  `packaging/codex-plugin/.codex-plugin/plugin.json` and `packaging/antigravity-plugin/plugin.json`,
  which must agree). The [connector release](.github/workflows/connector-release.yml) workflow then
  packages it for Claude, Codex and Antigravity, refreshes only this plugin's folders and entries in
  a shared plugin marketplace repository (Antigravity has no marketplace file there, only its
  folder), and attaches the Claude `.plugin` file and the Codex and Antigravity `.zip` files to a
  GitHub Release. It
  needs the repository secret `KIADAS_TOKEN`, a token with write access to the contents of that
  marketplace repository only. `npm run package:connector` builds the same folders locally in
  `dist/connector/`. Keep the plugin name and the server name `civil3d_roslyn` (`roslyn` in the
  Antigravity plugin, where the longer name leaves too little room for tool names): the tool names
  that clients see derive from them.
