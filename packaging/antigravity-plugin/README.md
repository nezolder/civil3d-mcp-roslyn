# nezolder-civil3d-mcp (Antigravity plugin, connector only)

The Antigravity variant of the [Claude connector plugin](https://github.com/nezolder/civil3d-mcp-roslyn/tree/main/packaging/claude-plugin): it starts the
Civil 3D Roslyn MCP server installed on this PC
([nezolder/civil3d-mcp-roslyn](https://github.com/nezolder/civil3d-mcp-roslyn)) as the MCP server
`roslyn`, with the tools `civil3d_query`, `civil3d_execute` and `civil3d_skills`. It contains no
skills. Antigravity names a plugin's servers `<plugin>_<server>`, so the server shows as
`nezolder-civil3d-mcp_roslyn`, and the tools as `mcp_nezolder-civil3d-mcp_roslyn_<tool>`.

The server key is shorter than the other clients' `civil3d_roslyn` on purpose: Antigravity loads no
tool whose full name is longer than 64 characters, and `agy plugin validate --strict` fails when the
prefix leaves too little room (with `civil3d_roslyn` it is 40 characters).

## Install

The plugin is the folder `plugins/antigravity/nezolder-civil3d-mcp/` of a plugin marketplace
repository that carries it, or the `.zip` attached to a release named
`nezolder-civil3d-mcp-v<version>` (unpack it into an empty folder). From a clone or the unpacked
folder:

```powershell
agy plugin validate --strict <folder>\nezolder-civil3d-mcp
agy plugin install <folder>\nezolder-civil3d-mcp
agy plugin list
```

`agy plugin install` copies the plugin into Antigravity's own plugin folder, so a new version is
installed the same way again. There is no Antigravity marketplace entry for it.

## How it starts the server

`plugin.json` holds only fields of Antigravity's plugin manifest. `mcp_config.json` runs the
launcher `start-civil3d-mcp.mjs` (the same file as in the Claude plugin) as
`${PLUGIN_ROOT}/start-civil3d-mcp.mjs`; Antigravity replaces `${PLUGIN_ROOT}` with the installed
plugin folder, so the launch does not depend on the working folder. The launcher loads
`CIVIL3D_MCP_SERVER_ENTRY` when set, otherwise the standard
`%LOCALAPPDATA%\Civil3dMcpRoslyn\server\build\index.js` filled by `npm run install:server`. Node.js
is started from `C:\Program Files\nodejs\node.exe`.

## Notes

- Time limit: `timeoutSeconds` 660 lets Antigravity wait for a write that saves the drawing (the
  server's save limit is 10 minutes, plus a margin). Without it Antigravity stops a tool call after
  180 seconds. The same value also applies to the start of the server.
- Plugin servers carry the plugin name, so a hand-written server in Antigravity's own
  `mcp_config.json` is a second server next to the plugin's; remove it when the plugin is installed.
- Civil 3D 2025 must have the MCP plugin loaded (`C3DMCPSTATUS`).
