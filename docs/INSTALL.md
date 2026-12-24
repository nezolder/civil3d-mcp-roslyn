# Installing, updating and configuring

**Requirements:** Windows with Autodesk Civil 3D 2025, and Node.js 20 or later. Building from
source also needs Node.js 22 or later, the .NET 8 SDK and git; it is needed only for development.

Contents: [install from the release package](#install-from-the-release-package) ·
[connect the AI clients](#connect-the-ai-clients) · [update](#update) ·
[build from source](#build-from-source) · [where everything lives](#where-everything-lives) ·
[versions and the installer](#versions-and-the-installer) ·
[environment variables](#environment-variables) ·
[several Civil 3D instances](#multiple-civil-3d-instances)

## Install from the release package

Every change on `main` that reaches the server or the plugin is built on GitHub (Windows, .NET 8; every recipe is compiled against Autodesk's public Civil 3D 2025 reference packages first) and published as a [GitHub Release](https://github.com/nezolder/civil3d-mcp-roslyn/releases) named `build-<date>-<commit>`: one ZIP file with the server, the plugin bundle and the installer, plus its `SHA256SUMS.txt`. Installing it needs no .NET SDK, no npm and no Autodesk reference files. The package contains no Autodesk file: the plugin uses the assemblies Civil 3D brings.

1. Download `civil3d-mcp-<commit>.zip` from the [newest release](https://github.com/nezolder/civil3d-mcp-roslyn/releases/latest) and unpack it.
2. Close every Civil 3D and the AI clients that use the MCP.
3. In the unpacked folder run:

   ```powershell
   node install.mjs --server --plugin
   ```

4. [Connect the AI client](#connect-the-ai-clients); the installer prints the settings with the full path filled in.
5. Start Civil 3D. It asks once whether to load the new, unsigned plugin; allow it. `C3DMCPSTATUS` on the Civil 3D command line shows that the plugin runs.
6. In the AI client, ask for the status (`civil3d_skills` with `action: "status"`): it lists the running Civil 3D with its active drawing.

With a checkout of this repository the installer can fetch the package itself:

```powershell
node scripts/install.mjs --server --plugin --release latest
# or a given release:    --release build-<date>-<commit>
# or a downloaded file:  --package "$env:USERPROFILE\Downloads\civil3d-mcp-<commit>.zip"
```

The installer checks the downloaded ZIP against the release's `SHA256SUMS.txt` and every file against the list in the package's `release-info.json` before it changes anything, then installs both parts as described under [versions and the installer](#versions-and-the-installer) (previous copies kept, client settings printed). Either part can be installed alone (`--server` or `--plugin`).

## Connect the AI clients

JSON settings do not expand `%LOCALAPPDATA%`, so they name the full path. Restart the client after a change.

Claude Desktop (`claude_desktop_config.json`) and other JSON clients:

```json
{
  "mcpServers": {
    "civil3d": {
      "command": "C:\\Program Files\\nodejs\\node.exe",
      "args": ["C:\\Users\\<user>\\AppData\\Local\\Civil3dMcpRoslyn\\server\\build\\index.js"]
    }
  }
}
```

Claude Code:

```powershell
claude mcp add civil3d --scope user -- node "$env:LOCALAPPDATA\Civil3dMcpRoslyn\server\build\index.js"
```

Codex (`~/.codex/config.toml`):

```toml
[mcp_servers.civil3d]
command = 'C:\Program Files\nodejs\node.exe'
args = ['C:\Users\<user>\AppData\Local\Civil3dMcpRoslyn\server\build\index.js']
```

### Connector plugin (optional)

The Claude app, Claude Code, Codex and Antigravity can use the connector plugin `nezolder-civil3d-mcp` instead of a hand-written setting. It contains only a launcher that starts the server installed at the standard place, so it is the same on every computer, and it contains no skills. Its three variants are described in [packaging/claude-plugin/](../packaging/claude-plugin/README.md), [packaging/codex-plugin/](../packaging/codex-plugin/README.md) and [packaging/antigravity-plugin/](../packaging/antigravity-plugin/README.md); the `.plugin` file (Claude) and the `.zip` files (Codex, Antigravity) are attached to the releases named `nezolder-civil3d-mcp-v<version>`.

The Codex variant also sets Codex's own limits for the server (`tool_timeout_sec` 660, `startup_timeout_sec` 30) and its approval rules (every tool asks before it runs, except `civil3d_skills`). In Codex, a hand-written `[mcp_servers.civil3d_roslyn]` takes precedence over the plugin's server of the same name; remove it when the plugin is installed.

The Antigravity variant is installed from its folder with `agy plugin install` and sets Antigravity's time limit for the server (`timeoutSeconds` 660; Antigravity's own limit for a tool call is 180 seconds).

## Update

From the newest release package, with a checkout: `git pull` (for the newest installer), then `node scripts/install.mjs --server --plugin --release latest`. [update-from-release.cmd](../update-from-release.cmd) in the source folder does both on a double-click (make a desktop shortcut to it): it stops while a Civil 3D runs and shows where an update stopped. Without a checkout, download the newest ZIP and run its installer as in the first installation.

From source:

```powershell
git pull
npm ci                   # only when package-lock.json changed
npm run build
npm run install:server   # close the AI clients that use the MCP first
dotnet build plugin/Civil3dMcpPlugin -c Release
npm run install:plugin   # close every Civil 3D first
```

Close the AI clients before the server part and every Civil 3D before the plugin part. Then start them again. The client settings stay as they are.

## Build from source

Needs Node.js 22 or later, the .NET 8 SDK and git.

```powershell
git clone https://github.com/nezolder/civil3d-mcp-roslyn.git "$env:USERPROFILE\source\repos\civil3d-mcp-roslyn"
cd "$env:USERPROFILE\source\repos\civil3d-mcp-roslyn"
npm ci
npm run build
# Copy the Civil 3D reference DLLs to C_References/ first (see C_References/README.md),
# or, without Civil 3D: node scripts/fetch-autodesk-references.mjs
dotnet build plugin/Civil3dMcpPlugin -c Release
```

```powershell
npm run install:server   # copies the server to %LOCALAPPDATA%\Civil3dMcpRoslyn\server
npm run install:plugin   # close every Civil 3D first
```

`install:server` ends by printing the settings for the [AI clients](#connect-the-ai-clients) with the full path filled in. Civil 3D asks once at its next start whether to load the new, unsigned plugin. Details: [versions and the installer](#versions-and-the-installer).

### Loading by hand during development

```
NETLOAD → select Civil3dMcpPlugin.dll
C3DMCPSTATUS → verify running
C3DMCPRESET  → release an operation that is stuck while Civil 3D is idle
```

To try a server build without installing it, a client can start `<source folder>\build\index.js` directly; switch it back to the installed copy afterwards.

Rules for development tests against a live Civil 3D are in [CONTRIBUTING.md](../CONTRIBUTING.md).

## Where everything lives

On a Windows computer the MCP keeps everything in one standard folder per user, `%LOCALAPPDATA%\Civil3dMcpRoslyn` (`C:\Users\<user>\AppData\Local\Civil3dMcpRoslyn`). It needs no administrator rights, and every computer gets the same layout:

| Folder | Contents |
|--------|----------|
| `server\` | The installed server that MCP clients start: `server\build\index.js`. The copy it replaced is kept as `server.previous\`. |
| `backup\` | Plugin bundles replaced by `install:plugin`; the newest 3 are kept. |
| `backups\` | Drawing copies made by `backup: true` writes. |
| `journal\` | The [write journal](WRITE_SAFETY.md#journal). |
| `images\` | Picture files of [`NewImagePath()`](SCRIPTING.md#pictures). |
| `results\` | Tables of `SaveTable` and results too long for a reply. [Cleanup](SCRIPTING.md#long-tables-and-result-files) targets registered, unchanged results over three days or 300 MB. Both output folders keep tiny ownership records in `.civil3d-mcp-outputs`. Legacy and edited files may need manual cleanup. |
| `endpoints\` | Records of the running Civil 3D instances, each with its [session token](SECURITY.md#who-may-send-requests). |

The Civil 3D plugin goes where Autodesk loads add-ins from: `%APPDATA%\Autodesk\ApplicationPlugins\Civil3dMcpPlugin.bundle`. The source folder (the git clone) is needed only to build and can be anywhere; the standard place is `%USERPROFILE%\source\repos\civil3d-mcp-roslyn`, the default folder of Windows development tools, which OneDrive does not sync. MCP clients never start the server from the source folder.

## Versions and the installer

Both halves say which source state they were built from. `npm run build` writes the commit and build time next to the compiled server, and the plugin build stamps them into the DLL. The server reports itself to MCP clients as `1.0.0+<short commit>`.

`civil3d_skills` with `action: "status"` returns the server's commit, build time and skills folder, and for every running Civil 3D instance its `instanceId`, process, port, plugin commit and build time, the active drawing, whether an operation is running, and `buildMatchesServer`. A plugin that runs on another .NET version than 8 also shows `runtime` (always with `view: "full"`): Autodesk moved Civil 3D 2025 to .NET 10 with the update 2025.2.7. Its `warnings` list names an instance whose plugin was built from another commit, a plugin too old to report its build, and builds made with uncommitted changes. The status reads health replies only and runs no command in Civil 3D. A mismatch is also logged once per Civil 3D session.

A build made where git is unavailable reports `unknown`. Pass the commit in when needed: `CIVIL3D_MCP_COMMIT=<full hash>` for `npm run build`, `-p:Civil3dMcpCommit=<full hash>` for `dotnet build`.

### What the installer does

The development folder is a poor place to run from: switching a branch there changes the live skill catalogue at once, and `npm run build` empties `build/` while it compiles. Two commands copy a finished build to where it runs:

```bash
npm run install:server   # or: node scripts/install.mjs --server --target <folder>
npm run install:plugin   # or: node scripts/install.mjs --plugin
```

- **Server:** copies `build/`, `skills/` and only the packages needed at run time to `%LOCALAPPDATA%\Civil3dMcpRoslyn\server`, checks that the copy loads on its own, then swaps it in. The copy it replaces is kept as `server.previous`. Close the clients that use it first: a running server keeps its old code until it restarts, and if Windows still holds a file in the folder the command stops and leaves the installed copy as it was. At the end it prints the client settings that start `<that folder>\build\index.js`.
- **Plugin:** copies the Release build into `%APPDATA%\Autodesk\ApplicationPlugins\Civil3dMcpPlugin.bundle`, which every Civil 3D loads at start. It refuses while a running Civil 3D holds the installed DLL, first copies the installed bundle to `%LOCALAPPDATA%\Civil3dMcpRoslyn\backup\<date-time>\`, and verifies each copied file by hash. Afterwards it keeps the newest 3 of the backup folders it made and removes the older ones; `--keep-backups <n>` changes the number and `0` keeps all. Folders with other names are never touched. Civil 3D asks once at its next start whether to load the new, unsigned file.

Neither command changes an MCP client's configuration.

**From a release package:** `--release latest|<tag>` (download from GitHub Releases) or `--package <zip or folder>` takes both parts from a package made by [scripts/package-release.mjs](../scripts/package-release.mjs) instead of the development folder; inside an unpacked package, `node install.mjs` does the same. The package holds `server/` (what `install:server` copies), `Civil3dMcpPlugin.bundle/` (`PackageContents.xml` and the plugin build's top-level files), the installer, and `release-info.json` with the commit, the build time and the SHA-256 of every other file. A package with a missing, changed or unlisted file is refused before anything is copied. `install-info.json` of the installed server then says `"source": "package"` and names the package. The [release workflow](../.github/workflows/release.yml) builds and publishes the package for every change on `main` that reaches the server or the plugin, and the pull request CI builds the same package and keeps it as a workflow artifact for 14 days; `scripts/package-release.mjs` refuses to package an Autodesk assembly, a server built with uncommitted changes, or a plugin built from another commit.

## Environment variables

| Variable | Default | Description |
|----------|---------|-------------|
| `CIVIL3D_HOST` | `127.0.0.1` | Plugin host. The plugin listens on IPv4 loopback only. |
| `CIVIL3D_PORT` | unset | Optional fixed-port override. When omitted, local instance discovery is active and the plugin prefers port 8080. |
| `CIVIL3D_MCP_DEFAULT_PORT_FALLBACK` | `1` | With `0`, discovery uses the endpoint records only and never tries port 8080 on its own. The repository tests set it so that they cannot reach a Civil 3D running on the same machine. |
| `CIVIL3D_CONNECT_TIMEOUT` | `5000` | TCP connection timeout (ms) |
| `CIVIL3D_DISCOVERY_TIMEOUT` | `5000` | Timeout for private health and drawing-identity probes (ms) |
| `CIVIL3D_COMMAND_TIMEOUT` | `120000` | Base wait for one plugin reply (ms). For scripts the wait is never shorter than the script limit plus 30 s; see [time limit](ERRORS.md#time-limit-and-cancelling). |
| `CIVIL3D_MCP_EXECUTION_BACKEND` | `modal` | Plugin process: `native` selects the legacy route for a controlled comparison in a fresh Civil session. |
| `CIVIL3D_SAVE_TIMEOUT` | `600000` | Base wait for execute requests with `saveDrawing: true` (ms); extended the same way by `timeoutSeconds`. |
| `CIVIL3D_MCP_BACKUP_DIR` | `%LOCALAPPDATA%\Civil3dMcpRoslyn\backups` | Plugin process: default folder for `backup: true` copies (absolute path). |
| `CIVIL3D_MCP_BACKUP_THINNING` | `all` | Plugin process: where the plugin thins the backup copies it made itself: `all` in every folder it wrote one to, `own` only in its default folder, `off` nowhere. See [backup copies](WRITE_SAFETY.md#backup-copies-reuse-and-thinning). |
| `CIVIL3D_MCP_BACKUP_KEEP_LATEST` | `3` | Plugin process: how many of the newest copies of a drawing stay in a folder whatever their age (1 to 1000). |
| `CIVIL3D_MCP_BACKUP_KEEP_ALL_DAYS` | `3` | Plugin process: for how many days, today included, every copy stays (0 to 3650). |
| `CIVIL3D_MCP_BACKUP_KEEP_DAILY_DAYS` | `0` | Plugin process: for how many days, today included, the first copy of each older day stays (1 to 36500). `0` means without a time limit. |
| `CIVIL3D_MCP_BACKUP_MAX_MB` | `5000` | Plugin process: size limit of the plugin's copies in its default folder, in megabytes; over it the oldest go first. `0` means no limit. |
| `CIVIL3D_MCP_BACKUP_INDEX` | `%LOCALAPPDATA%\Civil3dMcpRoslyn\backup-index.jsonl` | Plugin process: the file that lists the copies the plugin made (absolute path). |
| `CIVIL3D_MCP_JOURNAL_DIR` | `%LOCALAPPDATA%\Civil3dMcpRoslyn\journal` | Plugin process: folder of the write journal (absolute path). |
| `CIVIL3D_MCP_IMAGE_DIR` | `%LOCALAPPDATA%\Civil3dMcpRoslyn\images` | Plugin process: folder for the files of `NewImagePath()` (absolute path). |
| `CIVIL3D_MCP_RESULT_DIR` | `%LOCALAPPDATA%\Civil3dMcpRoslyn\results` | Plugin process: folder for [result files](SCRIPTING.md#long-tables-and-result-files) (absolute path). |
| `CIVIL3D_MCP_RESULT_FILES` | `on` | With `off` (also `0`, `false`, `no`) the server requests no result files. `SaveTable` returns rows inline and a long result is only cut. Keep it on for [snapshot pages](USAGE.md#reading-a-snapshot-without-another-drawing-call). |
| `CIVIL3D_MCP_TOOL_DETAILS` | compact | Set to `full` before starting the server for extra examples in tool descriptions. Same inputs, execution, guides and guards. |
| `CIVIL3D_MCP_QUERY_CACHE` | automatic | Set to `literal` on the server to compare named reads with the original exact-source cache. See [running recipes](SKILL_CATALOG.md#run-a-recipe-by-name). |
| `CIVIL3D_MCP_CHANGE_EVENTS` | `1` | Plugin process: with `0` the change list of a write does not listen to the drawing's notifications and uses the handles and the script's transaction only. A switch for the case that the notifications cause trouble; the list then says that it can be incomplete, and no write can be [undone](WRITE_SAFETY.md#undoing-the-last-write). |
| `CIVIL3D_MCP_WINDOW_WATCH` | `1` | Plugin process: with `0` the plugin does not look which dialog keeps Civil 3D from [taking a command](ERRORS.md#a-call-that-cannot-start). |
| `CIVIL3D_MCP_REQUIRE_TOKEN` | `1` | Plugin process: with `0` the plugin also runs requests that present no [session token](SECURITY.md#who-may-send-requests), for an MCP server from before the token existed. |
| `CIVIL3D_MCP_TOKEN` | unset | MCP server: the session token to present when the port is fixed with `CIVIL3D_PORT` and no endpoint record can be read. Normally not needed. |
| `CIVIL3D_MCP_COMMIT` | from git | Build time only: commit recorded by `npm run build` when git cannot be asked. |
| `LOG_LEVEL` | `info` | Log level |

Command/save timeouts must resolve to a positive integer of at most `2147483647` milliseconds; invalid or empty settings use the listed defaults. Log levels are `debug`, `info`, `warn` and `error`, ignoring case and surrounding whitespace; unrecognized values use `info`. Invalid timeout warnings omit the supplied value.

## Multiple Civil 3D instances

Each loaded plugin session publishes a small local endpoint record containing only an opaque instance ID, process ID, program name, port, start time and the session's [token](SECURITY.md#who-may-send-requests). It contains no drawing name or project data. The first Civil 3D instance prefers port 8080; another instance automatically uses a free localhost port.

A record normally disappears when its Civil 3D session ends. One left behind by a crash or a killed process is removed by the next plugin session that starts, and until then the MCP server skips records whose process no longer exists, so stale records do not slow down every call. Windows may reuse the process ID of a closed Civil 3D for another program; a record whose ID now belongs to a different program is removed as well. A session that the caller names with `instanceId` is always probed.

If exactly one instance is available, existing calls work as before. With multiple instances, `expectedDrawing` is used to find the matching active drawing before the requested C# reaches any plugin. An unguarded bootstrap query fails closed with `CIVIL3D.INSTANCE_SELECTION_REQUIRED` and reports the live candidates; retry it with the optional `instanceId` on the existing tool. The final plugin-side drawing guard still checks the path and fingerprint immediately before Civil API access. No fourth public MCP tool is added.

Choosing between instances runs no command in any of them. Each plugin remembers which drawing is active, refreshed on the main thread whenever Civil 3D is idle (at most four times a second) and after each MCP operation, and repeats it in its health reply (`activeDrawingKnown`, `activeDrawing`), together with the drawing's `DBMOD` value and the command holding the command line as they were at that moment (`activeDrawing.dbmod`, `activeDrawing.activeCommand`). The server matches `expectedDrawing` against those replies, so the other instances, for example ones another assistant is working in, are not interrupted. Only an instance that cannot say yet (an older plugin, or one that has not been idle since it started) is still asked with the internal identity command. If the remembered drawing is a moment out of date, the call is refused by the drawing guard as `not_started`; it never reaches the wrong drawing. `civil3d_skills` with `action: "status"` lists the instances and their drawings.

Leave `CIVIL3D_PORT` unset for automatic selection. Setting it deliberately pins the MCP server to that one port for compatibility or diagnostics.
