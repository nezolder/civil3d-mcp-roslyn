# Prebuilt release package: install and live smoke (fac04e7, 2026-12-05)

The first release package built by the release workflow, installed on a test PC without building
anything there, then the live smoke run against the installed plugin.

## Setup

- Release `build-20261205-fac04e7` (`civil3d-mcp-fac04e7.zip`, 9.5 MB, built on a GitHub Windows
  runner from main fac04e7; every recipe compiled against the NuGet reference assemblies first).
- Civil 3D 2025, Hungarian metric profile, Windows with regional format hu-HU, home test PC.
  Before: server 3c2e6f6 and plugin 30d4b55, both installed from a checkout build.
- The installation ran in PowerShell with the AI clients closed (they run the installed server,
  which keeps its folder in use), checkout fast-forwarded to fac04e7 for the new installer:
  `node scripts/install.mjs --server --plugin --release build-20261205-fac04e7`.

## Install

- The installer downloaded the ZIP, matched it against the release's `SHA256SUMS.txt`
  (`c5b77fa4…4c44ed`) and checked every file against `release-info.json` before installing.
- Server: commit fac04e7 from package `civil3d-mcp-fac04e7`; `install-info.json` says
  `"source": "package"` and names the package and the release; the previous copy kept as
  `server.previous`.
- Plugin: 8 files, `Civil3dMcpPlugin.dll` SHA-256 `53daf230…c8b995d` (the same file as the package
  installed from the cloud into a scratch folder); the previous bundle kept in a time-stamped backup
  folder, the oldest of four backups removed.

## Smoke run

`npm run smoke:live -- --start-civil` (server built in the checkout at the same commit), generated
drawing `mcp_smoke.dwg` in a Civil 3D of its own; the start asked once about the unsigned plugin
DLL ("load once"). Another Civil 3D with an unsaved new drawing was open and was not touched.

42 cases: **41 passed, 1 warning, 0 failed**. Warning: `X4` (`DBMOD` 1 after switching back to the
test drawing, seen before). `S1`/`S1b` and `status`: plugin commit fac04e7, `buildMatchesServer`
true. So the plugin built on the GitHub runner and installed from the package loads in Civil 3D
and passes the same cases as a local build.

## Not covered

- The installed package server itself in the smoke run (the runner used the checkout build of the
  same commit; the installer's own load check started the installed copy).
- The download behind an office proxy or firewall (Node's own download does not use the system
  proxy settings; `--package <zip>` with a browser download is the fallback).
- The other two PCs.
