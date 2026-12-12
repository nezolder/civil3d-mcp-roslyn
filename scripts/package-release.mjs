#!/usr/bin/env node
// Builds the prebuilt release package: the installed server and the Civil 3D
// plugin bundle of one commit, with the installer, in one ZIP file.
//
//   node scripts/package-release.mjs [--out <folder>] [--allow-dirty] [--include-smoke]
//
// Build first: `npm ci`, `npm run build`, and
// `dotnet build plugin/Civil3dMcpPlugin -c Release` (the plugin must come from
// the same commit as the server). Writes to dist/release/ (dist/smoke/ with
// the optional live runner) unless --out says otherwise:
//
//   civil3d-mcp-<commit7>.zip   the package
//   SHA256SUMS.txt              its SHA-256, the form GitHub Releases carry
//
// Inside the package:
//
//   server/                     what `install.mjs --server` puts in %LOCALAPPDATA%\Civil3dMcpRoslyn\server
//   Civil3dMcpPlugin.bundle/    PackageContents.xml and Contents/Windows (the plugin build's top-level files)
//   install.mjs, lib/zip.mjs    the installer (node install.mjs --server --plugin)
//   README.txt, LICENSE, THIRD-PARTY-NOTICES.txt
//   release-info.json           commit, build time and the SHA-256 of every other file
//
// The Autodesk assemblies the plugin is compiled against are never part of the
// package: their licence does not allow it to be handed on without its own
// terms, and Civil 3D brings them. The script refuses any file with such a name.
import { createHash } from "node:crypto";
import * as fs from "node:fs";
import * as path from "node:path";
import { fileURLToPath } from "node:url";
import {
  BUNDLE_NAME,
  InstallError,
  RELEASE_ASSET_PREFIX,
  RELEASE_FORMAT,
  RELEASE_INFO,
  RELEASE_SUMS,
  listFiles,
  pluginBuildFiles,
  readPluginStamp,
  stageServerFromCheckout,
} from "./install.mjs";
import { writeZip } from "./lib/zip.mjs";

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..");
const PLUGIN_OUTPUT = path.join(root, "plugin", "Civil3dMcpPlugin", "bin", "Release", "net8.0-windows");

// Every assembly in Autodesk's AutoCAD and Civil 3D .NET API packages, and the
// naming pattern of their managed wrappers. None of these may be shipped.
const AUTODESK_ASSEMBLIES = new Set(
  [
    "accoremgd", "acdbmgd", "acdbmgdbrep", "acmgd", "accui", "acdx", "acmr", "acseamless", "actcmgd", "acwindows",
    "adwindows", "aduimgd", "aduipalettes", "aecbasemgd", "aecpropdatamgd", "aeccdbmgd", "aeccdatashortcutmgd",
    "aeccpressurepipesmgd", "aeccroadwaymgd", "aeccsurveymgd",
  ].map((name) => `${name}.dll`)
);
const AUTODESK_PATTERN = /^(ac|ad|aec|aecc)[a-z]*mgd[a-z]*\.dll$/i;

export class PackageError extends Error {}

export function isAutodeskAssembly(file) {
  const name = path.basename(file).toLowerCase();
  return AUTODESK_ASSEMBLIES.has(name) || AUTODESK_PATTERN.test(name);
}

const sha256 = (data) => createHash("sha256").update(data).digest("hex");

const README = (info) => info.smoke ? `Civil 3D MCP, pre-release test kit for Civil 3D ${info.civil3d} on Windows
Commit ${info.commit}, built ${info.builtAtUtc}.

Requires Node.js 20 or newer. The test uses the server in this folder.
No npm install, .NET SDK, Git checkout or Autodesk references are needed.
Leave this folder unchanged. Read server/docs/LIVE_SMOKE.md before starting.

With Civil 3D closed, install the matching plugin from this folder

  node install.mjs --plugin --keep-backups 0

This updates the per-user plugin for future Civil 3D sessions. It checks the
package, backs up an existing bundle and retains all older backups. Note the
printed bundle and backup paths so you can restore the prior version later.

Run the test from this folder

  node server/scripts/live-smoke.mjs --start-civil --earthwork

Civil 3D may prompt to load the plugin. The test creates a fresh drawing from
a template and opens it in a second start. It writes only to the fixture and
leaves the test session open. The optional --earthwork switch adds a comparison
TIN, a volume TIN and two test boundaries. Keep both reports in the output folder.
Check both the overall result and coverage of the generated road controls.
` : `Civil 3D MCP (${info.repository}), prebuilt package
Commit ${info.commit}, built ${info.builtAtUtc} for Civil 3D ${info.civil3d}.

Needs Node.js 20 or newer and Civil 3D ${info.civil3d} on Windows. It does not
contain any Autodesk file: the plugin uses the ones Civil 3D brings.

Install, from this folder (close the AI clients that use the Civil 3D MCP first,
and every Civil 3D for the plugin part):

  node install.mjs --server --plugin

Either part may be installed alone (--server or --plugin). The installer checks
every file against release-info.json first, keeps the previous server as
server.previous and the previous plugin bundle in a time-stamped backup folder,
and prints the client settings. Civil 3D asks once whether to load the new
plugin file at its next start.

The same package can be installed straight from GitHub with a checkout of the
repository: node scripts/install.mjs --server --plugin --release latest
`;

const THIRD_PARTY = `Third-party components in this package

- Microsoft.CodeAnalysis (Roslyn) 4.12.0, the C# compiler and scripting
  assemblies in Civil3dMcpPlugin.bundle/Contents/Windows: MIT licence,
  Copyright (c) .NET Foundation and Contributors.
  https://github.com/dotnet/roslyn/blob/main/License.txt
- Node.js packages in server/node_modules: each under its own licence, found
  in its folder (package.json "license" and its LICENSE file).

No Autodesk file is included. Autodesk, AutoCAD and Civil 3D are trademarks of
Autodesk, Inc.
`;

function parseArguments(argv) {
  const options = {};
  for (let index = 0; index < argv.length; index++) {
    const argument = argv[index];
    if (argument === "--out") {
      const value = argv[++index];
      if (!value) throw new PackageError("--out needs a folder.");
      options.out = path.resolve(value);
    } else if (argument === "--allow-dirty") {
      options.allowDirty = true;
    } else if (argument === "--include-smoke") {
      options.includeSmoke = true;
    } else if (argument === "--plugin-output") {
      const value = argv[++index];
      if (!value) throw new PackageError("--plugin-output needs a folder.");
      options.pluginOutput = path.resolve(value);
    } else {
      throw new PackageError(`Unknown argument: ${argument}`);
    }
  }
  return options;
}

function stageSmokeRunner(projectRoot, destination) {
  const bodies = ["create_alignment", "create_corridor", "discover", "preview_polylines", "preview_polylines_read",
    "probe_read", "probe_write", "rebuild_corridor", "save_only"];
  for (const file of [
    "docs/LIVE_SMOKE.md", "scripts/live-smoke.mjs", "scripts/live-smoke/lib.mjs", "scripts/live-smoke/road-checks.mjs",
    "scripts/live-smoke/earthwork.mjs",
    ...bodies.map(name => `scripts/live-smoke/csharp/${name}.cs`),
  ]) {
    const target = path.join(destination, file);
    fs.mkdirSync(path.dirname(target), { recursive: true });
    fs.copyFileSync(path.join(projectRoot, file), target);
  }
}

/** Builds the package from a built checkout; returns { zip, sums, info }. */
export function buildReleasePackage({
  projectRoot = root,
  pluginOutput = PLUGIN_OUTPUT,
  includeSmoke = false,
  out = path.join(root, "dist", includeSmoke ? "smoke" : "release"),
  allowDirty = false,
  pluginCommit,
} = {}) {
  const buildInfoFile = path.join(projectRoot, "build", "build-info.json");
  if (!fs.existsSync(buildInfoFile)) throw new PackageError("The server is not built. Run 'npm run build' first.");
  const buildInfo = JSON.parse(fs.readFileSync(buildInfoFile, "utf8"));
  if (!/^[0-9a-f]{40}$/.test(buildInfo.commit ?? "")) {
    throw new PackageError("The server build does not know its commit; build it from a git checkout.");
  }
  if (buildInfo.dirty !== false && !allowDirty) {
    throw new PackageError("The server was built with uncommitted changes. Commit them, rebuild, or pass --allow-dirty for a local trial.");
  }
  if (!fs.existsSync(path.join(pluginOutput, "Civil3dMcpPlugin.dll"))) {
    throw new PackageError(`No built plugin in ${pluginOutput}. Run 'dotnet build plugin/Civil3dMcpPlugin -c Release' first.`);
  }
  const stamp = pluginCommit ?? readPluginStamp(pluginOutput);
  if (stamp !== buildInfo.commit) {
    throw new PackageError(`The plugin build is from ${stamp ?? "an unknown commit"}, the server from ${buildInfo.commit}. Build both from the same commit.`);
  }

  const short = buildInfo.commit.slice(0, 7);
  const name = `${RELEASE_ASSET_PREFIX}${short}${includeSmoke ? "-smoke" : ""}`;
  fs.mkdirSync(out, { recursive: true });
  const staging = path.join(out, `${name}.staging-${process.pid}`);
  fs.rmSync(staging, { recursive: true, force: true });
  try {
    const server = stageServerFromCheckout(path.join(staging, "server"), projectRoot);
    if (includeSmoke) stageSmokeRunner(projectRoot, path.join(staging, "server"));
    const contents = path.join(staging, BUNDLE_NAME, "Contents", "Windows");
    fs.mkdirSync(contents, { recursive: true });
    fs.copyFileSync(path.join(projectRoot, "deploy", BUNDLE_NAME, "PackageContents.xml"), path.join(staging, BUNDLE_NAME, "PackageContents.xml"));
    const pluginFiles = pluginBuildFiles(pluginOutput);
    for (const file of pluginFiles) fs.copyFileSync(path.join(pluginOutput, file), path.join(contents, file));
    fs.copyFileSync(path.join(projectRoot, "scripts", "install.mjs"), path.join(staging, "install.mjs"));
    fs.mkdirSync(path.join(staging, "lib"), { recursive: true });
    fs.copyFileSync(path.join(projectRoot, "scripts", "lib", "zip.mjs"), path.join(staging, "lib", "zip.mjs"));
    fs.copyFileSync(path.join(projectRoot, "LICENSE"), path.join(staging, "LICENSE"));

    const info = {
      format: RELEASE_FORMAT,
      name,
      repository: "nezolder/civil3d-mcp-roslyn",
      commit: buildInfo.commit,
      dirty: buildInfo.dirty,
      builtAtUtc: buildInfo.builtAtUtc,
      civil3d: "2025",
      serverPackages: server.packages,
      ...(includeSmoke ? { smoke: true } : {}),
      plugin: {
        files: pluginFiles,
        sha256: sha256(fs.readFileSync(path.join(contents, "Civil3dMcpPlugin.dll"))),
      },
    };
    fs.writeFileSync(path.join(staging, "README.txt"), README(info));
    fs.writeFileSync(path.join(staging, "THIRD-PARTY-NOTICES.txt"), THIRD_PARTY);

    const files = listFiles(staging);
    const forbidden = files.filter(isAutodeskAssembly);
    if (forbidden.length > 0) {
      throw new PackageError(`Autodesk assemblies may not be shipped, but the package would hold: ${forbidden.join(", ")}`);
    }
    info.files = Object.fromEntries(files.map((file) => [file, sha256(fs.readFileSync(path.join(staging, file)))]));
    fs.writeFileSync(path.join(staging, RELEASE_INFO), JSON.stringify(info, null, 2) + "\n");

    const entries = [RELEASE_INFO, ...files].map((file) => ({ name: file, data: fs.readFileSync(path.join(staging, file)) }));
    const zip = path.join(out, `${name}.zip`);
    const data = writeZip(entries);
    fs.writeFileSync(zip, data);
    const sums = path.join(out, RELEASE_SUMS);
    fs.writeFileSync(sums, `${sha256(data)}  ${name}.zip\n`);
    return { zip, sums, info, bytes: data.length };
  } finally {
    fs.rmSync(staging, { recursive: true, force: true });
  }
}

if (process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  try {
    const options = parseArguments(process.argv.slice(2));
    const result = buildReleasePackage(options);
    console.log(`Package: ${result.zip} (${(result.bytes / 1024 / 1024).toFixed(1)} MB, ${Object.keys(result.info.files).length + 1} files)`);
    console.log(`  commit ${result.info.commit}`);
    console.log(`  ${fs.readFileSync(result.sums, "utf8").trim()}`);
  } catch (error) {
    if (!(error instanceof PackageError) && !(error instanceof InstallError)) throw error;
    console.error(error.message);
    process.exit(1);
  }
}
