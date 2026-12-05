// Copies a finished build to the place it runs from, so that the running MCP
// does not depend on what happens in the development folder afterwards.
//
//   node scripts/install.mjs --server [--target <folder>]
//   node scripts/install.mjs --plugin [--bundle <folder>] [--from <build output>] [--backup <folder>] [--keep-backups <n>]
//
// The same two parts can come from a prebuilt release package instead of the
// development folder (no npm, no .NET SDK, no Autodesk reference files):
//
//   node scripts/install.mjs --server --plugin --release latest       # download from GitHub Releases
//   node scripts/install.mjs --server --plugin --release <tag>
//   node scripts/install.mjs --server --plugin --package <zip or folder>
//   node install.mjs --server --plugin                                # inside an unpacked package
//
// %LOCALAPPDATA%\Civil3dMcpRoslyn is the standard home of everything the MCP
// keeps on a computer: the installed server, plugin backups, drawing backups,
// the write journal and pictures.
//
// --server copies the compiled server, the skills and the runtime packages to
//   %LOCALAPPDATA%\Civil3dMcpRoslyn\server (the previous copy is kept next to
//   it as server.previous) and prints the client settings that start it.
// --plugin copies the built plugin into the Civil 3D autoload bundle. It
//   refuses while any Civil 3D is running, first copies the installed bundle
//   to a time-stamped backup folder, and then keeps only the newest backups
//   it made (3 unless --keep-backups says otherwise; 0 keeps all).
//
// A package is checked file by file against the SHA-256 list in its
// release-info.json before anything is installed; a downloaded one also
// against the SHA256SUMS.txt of its release.
//
// From the development folder, build first: `npm run build`, and for the
// plugin `dotnet build plugin/Civil3dMcpPlugin -c Release`.
import { spawnSync } from "node:child_process";
import { createHash } from "node:crypto";
import * as fs from "node:fs";
import * as os from "node:os";
import * as path from "node:path";
import { fileURLToPath, pathToFileURL } from "node:url";
import { readZip, ZipError } from "./lib/zip.mjs";

const scriptDirectory = path.dirname(fileURLToPath(import.meta.url));
export const RELEASE_INFO = "release-info.json";
export const RELEASE_FORMAT = 1;
export const RELEASE_TAG_PREFIX = "build-";
export const RELEASE_ASSET_PREFIX = "civil3d-mcp-";
export const RELEASE_SUMS = "SHA256SUMS.txt";
export const REPOSITORY = "nezolder/civil3d-mcp-roslyn";
export const BUNDLE_NAME = "Civil3dMcpPlugin.bundle";
// Run from an unpacked release package, the package is this script's own folder.
const packagedHere = fs.existsSync(path.join(scriptDirectory, RELEASE_INFO));
const root = packagedHere ? scriptDirectory : path.resolve(scriptDirectory, "..");
const DEFAULT_KEPT_BACKUPS = 3;
// Backup folders this script names (yyyyMMdd-HHmmss); nothing else is ever removed.
const BACKUP_STAMP = /^\d{8}-\d{6}$/;
const PLUGIN_DLL = "Civil3dMcpPlugin.dll";

export class InstallError extends Error {}

function parseArguments(argv) {
  const options = {};
  for (let index = 0; index < argv.length; index++) {
    const argument = argv[index];
    if (argument === "--server" || argument === "--plugin" || argument === "--help") {
      options[argument.slice(2)] = true;
    } else if (argument === "--keep-backups") {
      const value = argv[++index];
      if (!/^\d+$/.test(value ?? "")) throw new InstallError("--keep-backups needs a whole number (0 keeps all).");
      options.keepBackups = Number(value);
    } else if (["--target", "--bundle", "--from", "--backup", "--package"].includes(argument)) {
      const value = argv[++index];
      if (!value) throw new InstallError(`${argument} needs a ${argument === "--package" ? "file or folder" : "folder"}.`);
      options[argument.slice(2)] = path.resolve(value);
    } else if (argument === "--release") {
      const value = argv[++index];
      if (!value || !(value === "latest" || /^[A-Za-z0-9._-]+$/.test(value))) {
        throw new InstallError("--release needs 'latest' or the name of a release tag.");
      }
      options.release = value;
    } else {
      throw new InstallError(`Unknown argument: ${argument}`);
    }
  }
  if (options.package && options.release) throw new InstallError("Give either --package or --release, not both.");
  if (options.from && (options.package || options.release || packagedHere)) {
    throw new InstallError("--from installs a plugin build from a development folder; a package brings its own.");
  }
  return options;
}

function localApplicationData() {
  if (process.env.LOCALAPPDATA) return process.env.LOCALAPPDATA;
  if (process.platform === "win32") return path.join(os.homedir(), "AppData", "Local");
  return null;
}

function timeStamp(date = new Date()) {
  const pad = (value) => String(value).padStart(2, "0");
  return (
    `${date.getFullYear()}${pad(date.getMonth() + 1)}${pad(date.getDate())}-` +
    `${pad(date.getHours())}${pad(date.getMinutes())}${pad(date.getSeconds())}`
  );
}

function readJson(file) {
  return JSON.parse(fs.readFileSync(file, "utf8"));
}

function sha256(file) {
  return createHash("sha256").update(fs.readFileSync(file)).digest("hex");
}

/** Every file under `directory`, as sorted paths with forward slashes. */
export function listFiles(directory) {
  const files = [];
  const walk = (relative) => {
    for (const entry of fs.readdirSync(path.join(directory, relative), { withFileTypes: true })) {
      const child = relative ? `${relative}/${entry.name}` : entry.name;
      if (entry.isDirectory()) walk(child);
      else if (entry.isFile()) files.push(child);
      else throw new InstallError(`${child} is neither a file nor a folder.`);
    }
  };
  walk("");
  return files.sort();
}

// ── Release packages ──

/**
 * Opens a release package (a .zip file or an unpacked folder) and checks it:
 * the format, and that it holds exactly the files its release-info.json lists,
 * each with the listed SHA-256. Returns { dir, info, cleanup }.
 */
export function openPackage(location) {
  if (!fs.existsSync(location)) throw new InstallError(`The package was not found: ${location}`);
  let dir = location;
  let cleanup = () => {};
  if (fs.statSync(location).isFile()) {
    const temporary = fs.mkdtempSync(path.join(os.tmpdir(), "c3dmcp-package-"));
    cleanup = () => fs.rmSync(temporary, { recursive: true, force: true });
    try {
      extractZip(location, temporary);
    } catch (error) {
      cleanup();
      throw error;
    }
    dir = temporary;
  }
  try {
    // A folder unpacked by hand may hold the package one level down.
    if (!fs.existsSync(path.join(dir, RELEASE_INFO))) {
      const children = fs.readdirSync(dir, { withFileTypes: true });
      if (children.length === 1 && children[0].isDirectory() && fs.existsSync(path.join(dir, children[0].name, RELEASE_INFO))) {
        dir = path.join(dir, children[0].name);
      } else {
        throw new InstallError(`${location} is not a release package (no ${RELEASE_INFO}).`);
      }
    }
    const info = readJson(path.join(dir, RELEASE_INFO));
    if (info.format !== RELEASE_FORMAT) {
      throw new InstallError(`The package format ${info.format} is not known to this installer (expected ${RELEASE_FORMAT}).`);
    }
    const listed = Object.keys(info.files ?? {}).sort();
    const present = listFiles(dir).filter((file) => file !== RELEASE_INFO);
    const missing = listed.filter((file) => !present.includes(file));
    const extra = present.filter((file) => !(file in info.files));
    if (missing.length > 0 || extra.length > 0) {
      throw new InstallError(
        "The package is not complete or holds files it does not list." +
          (missing.length ? `\n  missing: ${missing.slice(0, 5).join(", ")}${missing.length > 5 ? " …" : ""}` : "") +
          (extra.length ? `\n  not listed: ${extra.slice(0, 5).join(", ")}${extra.length > 5 ? " …" : ""}` : "")
      );
    }
    for (const file of listed) {
      if (sha256(path.join(dir, file)) !== info.files[file]) throw new InstallError(`${file} in the package is damaged or changed.`);
    }
    return { dir, info, cleanup };
  } catch (error) {
    cleanup();
    throw error;
  }
}

function extractZip(file, destination) {
  for (const entry of readZip(fs.readFileSync(file))) {
    const parts = entry.name.split("/").filter(Boolean);
    if (entry.name.startsWith("/") || /^[A-Za-z]:/.test(entry.name) || parts.includes("..")) {
      throw new InstallError(`The package holds an unsafe path: ${entry.name}`);
    }
    const target = path.join(destination, ...parts);
    if (entry.directory) {
      fs.mkdirSync(target, { recursive: true });
      continue;
    }
    fs.mkdirSync(path.dirname(target), { recursive: true });
    fs.writeFileSync(target, entry.read());
  }
}

async function getFromGitHub(url, what) {
  const headers = { "User-Agent": "civil3d-mcp-installer", Accept: "application/vnd.github+json" };
  if (process.env.GITHUB_TOKEN && url.startsWith("https://api.github.com/")) {
    headers.Authorization = `Bearer ${process.env.GITHUB_TOKEN}`;
  }
  let response;
  try {
    response = await fetch(url, { headers, redirect: "follow" });
  } catch (error) {
    throw new InstallError(
      `${what} could not be downloaded (${error.cause?.code ?? error.message}). ` +
        "Without a direct internet connection, download the package in a browser and install it with --package <zip>."
    );
  }
  if (!response.ok) throw new InstallError(`${what} could not be downloaded: HTTP ${response.status} (${url}).`);
  return response;
}

/** Picks a release (the newest package release, or the one named), downloads and checks its package. */
export async function downloadRelease(tag, { api = `https://api.github.com/repos/${REPOSITORY}` } = {}) {
  let release;
  if (tag === "latest") {
    const releases = await (await getFromGitHub(`${api}/releases?per_page=50`, "The release list")).json();
    release = releases
      .filter((candidate) => !candidate.draft && !candidate.prerelease && candidate.tag_name.startsWith(RELEASE_TAG_PREFIX))
      .sort((a, b) => String(b.published_at).localeCompare(String(a.published_at)))[0];
    if (!release) throw new InstallError(`No release named ${RELEASE_TAG_PREFIX}… was found in ${REPOSITORY}.`);
  } else {
    release = await (await getFromGitHub(`${api}/releases/tags/${encodeURIComponent(tag)}`, `The release ${tag}`)).json();
  }
  const zip = release.assets?.find((asset) => asset.name.startsWith(RELEASE_ASSET_PREFIX) && asset.name.endsWith(".zip"));
  const sums = release.assets?.find((asset) => asset.name === RELEASE_SUMS);
  if (!zip || !sums) throw new InstallError(`The release ${release.tag_name} has no package or no ${RELEASE_SUMS}.`);

  const expected = (await (await getFromGitHub(sums.browser_download_url, RELEASE_SUMS)).text())
    .split(/\r?\n/)
    .map((line) => line.trim().match(/^([0-9a-f]{64})\s+\*?(.+)$/))
    .find((match) => match && match[2] === zip.name)?.[1];
  if (!expected) throw new InstallError(`${RELEASE_SUMS} of ${release.tag_name} does not list ${zip.name}.`);
  const data = Buffer.from(await (await getFromGitHub(zip.browser_download_url, zip.name)).arrayBuffer());
  const actual = createHash("sha256").update(data).digest("hex");
  if (actual !== expected) throw new InstallError(`${zip.name} was not downloaded correctly (SHA-256 ${actual}, expected ${expected}).`);

  const folder = fs.mkdtempSync(path.join(os.tmpdir(), "c3dmcp-download-"));
  try {
    const file = path.join(folder, zip.name);
    fs.writeFileSync(file, data);
    const opened = openPackage(file);
    console.log(`Release ${release.tag_name}: ${zip.name} downloaded and checked (sha256 ${actual}).`);
    return {
      ...opened,
      release: release.tag_name,
      cleanup: () => {
        opened.cleanup();
        fs.rmSync(folder, { recursive: true, force: true });
      },
    };
  } catch (error) {
    fs.rmSync(folder, { recursive: true, force: true });
    throw error;
  }
}

// ── Server ──

/** Folders of the packages the server needs at run time (no build tools). */
export function collectRuntimePackages(projectRoot = root) {
  const modulesRoot = path.join(projectRoot, "node_modules");
  const found = new Set();
  const queue = Object.keys(readJson(path.join(projectRoot, "package.json")).dependencies ?? {}).map(
    (name) => ({ name, from: projectRoot, optional: false })
  );
  while (queue.length > 0) {
    const { name, from, optional } = queue.pop();
    const directory = resolvePackage(name, from);
    if (!directory) {
      if (optional) continue;
      throw new InstallError(`Package '${name}' is not installed. Run 'npm ci' first.`);
    }
    if (found.has(directory)) continue;
    found.add(directory);
    const manifest = readJson(path.join(directory, "package.json"));
    for (const dependency of Object.keys(manifest.dependencies ?? {})) {
      queue.push({ name: dependency, from: directory, optional: false });
    }
    for (const dependency of [
      ...Object.keys(manifest.optionalDependencies ?? {}),
      ...Object.keys(manifest.peerDependencies ?? {}),
    ]) {
      queue.push({ name: dependency, from: directory, optional: true });
    }
  }
  return [...found].map((directory) => path.relative(modulesRoot, directory)).sort();

  /** The same upward search Node uses when a package asks for another. */
  function resolvePackage(name, from) {
    let current = from;
    while (true) {
      const candidate = path.join(current, "node_modules", name);
      if (fs.existsSync(path.join(candidate, "package.json"))) return candidate;
      if (current === projectRoot) return null;
      const parent = path.dirname(current);
      if (parent === current) return null;
      current = parent;
    }
  }
}

/**
 * Copies what the server needs to run from a development folder into
 * `destination`: the compiled server, the skills and the runtime packages.
 * Returns the build information.
 */
export function stageServerFromCheckout(destination, projectRoot = root) {
  const buildDirectory = path.join(projectRoot, "build");
  const buildInfoFile = path.join(buildDirectory, "build-info.json");
  if (!fs.existsSync(path.join(buildDirectory, "index.js")) || !fs.existsSync(buildInfoFile)) {
    throw new InstallError("The server is not built. Run 'npm run build' first.");
  }
  const buildInfo = readJson(buildInfoFile);
  fs.mkdirSync(destination, { recursive: true });
  fs.cpSync(buildDirectory, path.join(destination, "build"), { recursive: true });
  fs.cpSync(path.join(projectRoot, "skills"), path.join(destination, "skills"), { recursive: true });
  fs.cpSync(path.join(projectRoot, "mcp-skills"), path.join(destination, "mcp-skills"), { recursive: true });
  for (const file of ["package.json", "package-lock.json"]) {
    fs.copyFileSync(path.join(projectRoot, file), path.join(destination, file));
  }
  const packages = collectRuntimePackages(projectRoot);
  for (const relative of packages) {
    const source = path.join(projectRoot, "node_modules", relative);
    fs.cpSync(source, path.join(destination, "node_modules", relative), {
      recursive: true,
      // Nested packages are copied on their own, and only if they are needed.
      filter: (entry) => entry === source || !path.relative(source, entry).split(path.sep).includes("node_modules"),
    });
  }
  return { commit: buildInfo.commit, dirty: buildInfo.dirty, builtAtUtc: buildInfo.builtAtUtc, packages: packages.length };
}

function installServer(options, source) {
  const dataRoot = localApplicationData();
  const target = options.target ?? (dataRoot && path.join(dataRoot, "Civil3dMcpRoslyn", "server"));
  if (!target) throw new InstallError("Say where to install with --target <folder>.");
  const from = source ? source.dir : root;
  if (target === from || target.startsWith(from + path.sep)) {
    throw new InstallError(`The target must be outside the ${source ? "package" : "development"} folder.`);
  }
  if (!source && !fs.existsSync(path.join(root, "build", "build-info.json"))) {
    throw new InstallError("The server is not built. Run 'npm run build' first.");
  }

  const staging = `${target}.staging-${process.pid}`;
  const previous = `${target}.previous`;
  fs.rmSync(staging, { recursive: true, force: true });
  let built;
  try {
    if (source) {
      fs.cpSync(path.join(source.dir, "server"), staging, { recursive: true });
      built = {
        commit: source.info.commit,
        dirty: source.info.dirty,
        builtAtUtc: source.info.builtAtUtc,
        packages: source.info.serverPackages,
      };
    } else {
      built = stageServerFromCheckout(staging);
    }
    fs.writeFileSync(
      path.join(staging, "install-info.json"),
      JSON.stringify(
        {
          ...built,
          installedAtUtc: new Date().toISOString(),
          source: source ? "package" : "checkout",
          ...(source ? { package: source.info.name, release: source.release ?? null } : {}),
        },
        null,
        2
      ) + "\n"
    );

    // Proof that the copy stands on its own: load the tools from it.
    const probe = spawnSync(
      process.execPath,
      [
        "--input-type=module",
        "-e",
        `await import(${JSON.stringify(pathToFileURL(path.join(staging, "build", "tools", "register.js")).href)});`,
      ],
      { cwd: staging, encoding: "utf8", env: { ...process.env, LOG_LEVEL: "error" } }
    );
    if (probe.status !== 0) {
      throw new InstallError(`The copied server does not load:\n${probe.stderr || probe.stdout}`);
    }

    try {
      fs.rmSync(previous, { recursive: true, force: true });
      if (fs.existsSync(target)) fs.renameSync(target, previous);
      fs.renameSync(staging, target);
    } catch (error) {
      if (!fs.existsSync(target) && fs.existsSync(previous)) fs.renameSync(previous, target);
      throw new InstallError(
        `The installed folder could not be replaced (${error.code ?? error.message}). ` +
          "A running MCP server probably uses it: close the AI clients that use the Civil 3D MCP, then run this again. " +
          "The existing installation was left as it was."
      );
    }
  } finally {
    fs.rmSync(staging, { recursive: true, force: true });
  }

  const entry = path.join(target, "build", "index.js");
  console.log(`Server installed: ${target}`);
  console.log(
    `  commit ${built.commit}${built.dirty ? " (built with uncommitted changes)" : ""}` +
      (source ? ` from package ${source.info.name}` : "")
  );
  if (fs.existsSync(previous)) console.log(`  previous copy kept: ${previous}`);
  console.log(clientSettings(process.execPath, entry));
}

/** Ready-to-paste client settings that start the installed server. */
function clientSettings(node, entry) {
  const json = JSON.stringify({ mcpServers: { civil3d: { command: node, args: [entry] } } }, null, 2);
  // A TOML literal string keeps Windows backslashes as they are; a path with a
  // quote in it falls back to a basic string with its escapes.
  const tomlString = (text) => (text.includes("'") ? JSON.stringify(text) : `'${text}'`);
  const toml = ["[mcp_servers.civil3d]", `command = ${tomlString(node)}`, `args = [${tomlString(entry)}]`].join("\n");
  return (
    "\nMCP clients start the installed server with this file (restart the client afterwards):\n" +
    `  ${entry}\n` +
    "\nClaude Desktop (claude_desktop_config.json) and other JSON clients:\n" +
    json.replace(/^/gm, "  ") +
    "\n\nCodex (~/.codex/config.toml; keep the server name you already use, if any):\n" +
    toml.replace(/^/gm, "  ")
  );
}

// ── Plugin ──

export function readPluginStamp(outputDirectory) {
  try {
    // bin/<configuration>/<framework> -> obj/<configuration>/<framework>, next
    // to the build output that is being installed (it may come from another
    // source tree through --from).
    const framework = path.basename(outputDirectory);
    const configuration = path.basename(path.dirname(outputDirectory));
    const projectDirectory = path.resolve(outputDirectory, "..", "..", "..");
    const stamp = fs.readFileSync(
      path.join(projectDirectory, "obj", configuration, framework, "Civil3dMcpBuildStamp.g.cs"),
      "utf8"
    );
    return stamp.match(/"Civil3dMcpCommit", "([^"]+)"/)?.[1] ?? null;
  } catch {
    return null;
  }
}

/** The files of a plugin build that go into the bundle: the top-level files (no language folders). */
export function pluginBuildFiles(output) {
  return fs
    .readdirSync(output, { withFileTypes: true })
    .filter((entry) => entry.isFile())
    .map((entry) => entry.name)
    .sort();
}

function assertNotInUse(file) {
  if (!fs.existsSync(file)) return;
  let handle;
  try {
    handle = fs.openSync(file, "r+");
  } catch (error) {
    throw new InstallError(
      `The installed plugin is in use (${error.code ?? error.message}). A running Civil 3D has it loaded. ` +
        "Close every Civil 3D on this computer, then run this again. Nothing was changed."
    );
  } finally {
    if (handle !== undefined) fs.closeSync(handle);
  }
}

/**
 * Keeps the newest `keep` backup folders this script made and removes the
 * older ones. Folders with any other name are left alone. 0 keeps all.
 */
function pruneBackups(backupRoot, keep) {
  if (keep === 0 || !fs.existsSync(backupRoot)) return [];
  const stamps = fs
    .readdirSync(backupRoot, { withFileTypes: true })
    .filter((entry) => entry.isDirectory() && BACKUP_STAMP.test(entry.name))
    .map((entry) => entry.name)
    .sort()
    .reverse();
  const removed = [];
  for (const stamp of stamps.slice(keep)) {
    const folder = path.join(backupRoot, stamp);
    fs.rmSync(folder, { recursive: true, force: true });
    removed.push(folder);
  }
  return removed;
}

function installPlugin(options, source) {
  if (process.platform !== "win32" && !(options.bundle && (options.from || source))) {
    throw new InstallError("The plugin is installed on the Windows computer that runs Civil 3D.");
  }
  const output = source
    ? path.join(source.dir, BUNDLE_NAME, "Contents", "Windows")
    : options.from ?? path.join(root, "plugin", "Civil3dMcpPlugin", "bin", "Release", "net8.0-windows");
  const packageContents = source
    ? path.join(source.dir, BUNDLE_NAME, "PackageContents.xml")
    : path.join(root, "deploy", BUNDLE_NAME, "PackageContents.xml");
  if (!fs.existsSync(path.join(output, PLUGIN_DLL))) {
    throw new InstallError(
      source
        ? `The package has no ${PLUGIN_DLL}.`
        : `No built plugin in ${output}. Run 'dotnet build plugin/Civil3dMcpPlugin -c Release' first.`
    );
  }
  const bundle =
    options.bundle ??
    path.join(
      process.env.APPDATA ?? path.join(os.homedir(), "AppData", "Roaming"),
      "Autodesk",
      "ApplicationPlugins",
      BUNDLE_NAME
    );
  const contents = path.join(bundle, "Contents", "Windows");
  assertNotInUse(path.join(contents, PLUGIN_DLL));

  let backup = null;
  let backupRoot = null;
  if (fs.existsSync(bundle)) {
    const dataRoot = localApplicationData();
    backupRoot = options.backup ?? (dataRoot && path.join(dataRoot, "Civil3dMcpRoslyn", "backup"));
    if (!backupRoot) throw new InstallError("Say where to keep the backup with --backup <folder>.");
    backup = path.join(backupRoot, timeStamp(), BUNDLE_NAME);
    if (fs.existsSync(backup)) throw new InstallError(`The backup folder already exists: ${backup}`);
    fs.cpSync(bundle, backup, { recursive: true });
  }

  fs.mkdirSync(contents, { recursive: true });
  fs.copyFileSync(packageContents, path.join(bundle, "PackageContents.xml"));
  const files = pluginBuildFiles(output);
  for (const name of files) {
    const from = path.join(output, name);
    const destination = path.join(contents, name);
    fs.copyFileSync(from, destination);
    if (sha256(from) !== sha256(destination)) {
      throw new InstallError(
        `${name} was not copied correctly.` + (backup ? ` The previous bundle is in ${backup}.` : "")
      );
    }
  }

  const commit = source ? source.info.commit : readPluginStamp(output);
  console.log(`Plugin installed: ${bundle}`);
  console.log(`  ${files.length} files, ${PLUGIN_DLL} sha256 ${sha256(path.join(contents, PLUGIN_DLL))}`);
  if (commit) console.log(`  commit ${commit}${source ? ` from package ${source.info.name}` : ""}`);
  if (backup) console.log(`  previous bundle kept: ${backup}`);
  if (backupRoot) {
    for (const removed of pruneBackups(backupRoot, options.keepBackups ?? DEFAULT_KEPT_BACKUPS)) {
      console.log(`  older backup removed: ${removed}`);
    }
  }
  console.log("  Civil 3D loads it at its next start and asks once whether to load the new file.");
  if (source) return;
  try {
    const serverCommit = readJson(path.join(root, "build", "build-info.json")).commit;
    if (commit && serverCommit !== "unknown" && commit !== "unknown" && commit !== serverCommit) {
      console.log(`  Note: the built server is from another commit (${serverCommit}).`);
    }
  } catch {
    // No built server next to it: nothing to compare.
  }
}

const USAGE =
  "Usage:\n" +
  "  node scripts/install.mjs --server [--target <folder>]\n" +
  "  node scripts/install.mjs --plugin [--bundle <folder>] [--from <build output>] [--backup <folder>] [--keep-backups <n>]\n" +
  "From a prebuilt package (both parts or either):\n" +
  "  node scripts/install.mjs --server --plugin --release latest|<tag>\n" +
  "  node scripts/install.mjs --server --plugin --package <zip or folder>\n" +
  "  node install.mjs --server --plugin        (inside an unpacked package)";

async function main() {
  const options = parseArguments(process.argv.slice(2));
  if (options.help || (!options.server && !options.plugin)) {
    console.log(USAGE);
    process.exit(options.help ? 0 : 2);
  }
  let source = null;
  if (options.release) source = await downloadRelease(options.release);
  else if (options.package) source = openPackage(options.package);
  else if (packagedHere) source = openPackage(scriptDirectory);
  try {
    if (source) console.log(`Package ${source.info.name}: commit ${source.info.commit}, built ${source.info.builtAtUtc}, all files checked.`);
    if (options.server) installServer(options, source);
    if (options.plugin) installPlugin(options, source);
  } finally {
    source?.cleanup();
  }
}

if (process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  try {
    await main();
  } catch (error) {
    if (error instanceof InstallError || error instanceof ZipError) {
      console.error(error.message);
      process.exit(1);
    }
    throw error;
  }
}
