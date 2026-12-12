import assert from "node:assert/strict";
import { spawnSync } from "node:child_process";
import { createHash } from "node:crypto";
import { existsSync, mkdirSync, mkdtempSync, readFileSync, readdirSync, rmSync, writeFileSync } from "node:fs";
import { createServer } from "node:http";
import { tmpdir } from "node:os";
import { dirname, join, resolve } from "node:path";
import { test } from "node:test";
import { fileURLToPath } from "node:url";
import { FetchError, PACKAGES, fetchReferences } from "../../scripts/fetch-autodesk-references.mjs";
import { InstallError, RELEASE_INFO, downloadRelease, openPackage } from "../../scripts/install.mjs";
import { ZipError, readZip, writeZip } from "../../scripts/lib/zip.mjs";
import { PackageError, buildReleasePackage, isAutodeskAssembly } from "../../scripts/package-release.mjs";

const repoRoot = resolve(dirname(fileURLToPath(import.meta.url)), "..", "..");
const installScript = join(repoRoot, "scripts", "install.mjs");
const sha256 = (data) => createHash("sha256").update(data).digest("hex");

function tempDir(t, prefix = "c3dmcp-release-") {
  const dir = mkdtempSync(join(tmpdir(), prefix));
  t.after(() => rmSync(dir, { recursive: true, force: true }));
  return dir;
}

function builtCommit() {
  return JSON.parse(readFileSync(join(repoRoot, "build", "build-info.json"), "utf8")).commit;
}

/** A stand-in plugin build: the real one needs the Autodesk reference assemblies. */
function fakePluginOutput(t, extra = []) {
  const output = join(tempDir(t, "c3dmcp-plugin-output-"), "net8.0-windows");
  mkdirSync(join(output, "de"), { recursive: true });
  writeFileSync(join(output, "Civil3dMcpPlugin.dll"), "plugin");
  writeFileSync(join(output, "Microsoft.CodeAnalysis.dll"), "compiler");
  writeFileSync(join(output, "de", "Microsoft.CodeAnalysis.resources.dll"), "language");
  for (const name of extra) writeFileSync(join(output, name), "autodesk");
  return output;
}

function buildPackage(t, options = {}) {
  return buildReleasePackage({
    pluginOutput: fakePluginOutput(t),
    out: tempDir(t),
    allowDirty: true,
    pluginCommit: builtCommit(),
    ...options,
  });
}

test("ZIP files written here read back, and damage is found", () => {
  const files = [
    { name: "a.txt", data: Buffer.from("alma ".repeat(200)) },
    { name: "mappa/ékezet.bin", data: Buffer.from([0, 1, 2, 3]) },
    { name: "empty.txt", data: Buffer.alloc(0) },
  ];
  const zip = writeZip(files);
  assert.deepEqual(writeZip(files), zip, "the same files give the same bytes");
  const entries = readZip(zip);
  assert.deepEqual(entries.map((entry) => entry.name), files.map((file) => file.name));
  for (const [index, entry] of entries.entries()) assert.deepEqual(entry.read(), files[index].data);

  const damaged = Buffer.from(zip);
  damaged[40] ^= 0xff; // inside the first entry's data
  assert.throws(() => readZip(damaged)[0].read(), ZipError);
  assert.throws(() => readZip(Buffer.from("not a zip")), ZipError);
  assert.throws(() => writeZip([{ name: "../escape.txt", data: Buffer.alloc(1) }]), ZipError);
});

test("the reference fetcher accepts only the pinned packages and keeps a different local copy", async (t) => {
  const source = tempDir(t);
  const out = tempDir(t);
  const [first] = PACKAGES;
  writeFileSync(join(source, `${first.id}.${first.version}.nupkg`), writeZip([{ name: first.files[0].from, data: Buffer.from("x") }]));
  await assert.rejects(fetchReferences({ out, source }), (error) => error instanceof FetchError && /not the expected package/.test(error.message));

  // A copy from a Civil 3D installation is never overwritten.
  for (const entry of PACKAGES) for (const file of entry.files) writeFileSync(join(out, file.to), "from the installation");
  const report = await fetchReferences({ out, source });
  assert.equal(report.length, PACKAGES.flatMap((entry) => entry.files).length);
  assert.ok(report.every((line) => /kept \(a different copy is already there\)/.test(line)), report.join("\n"));
  assert.equal(readFileSync(join(out, "AeccDbMgd.dll"), "utf8"), "from the installation");
});

test("Autodesk assemblies are recognised by name", () => {
  for (const name of ["AcDbMgd.dll", "accoremgd.dll", "acmgd.dll", "AecBaseMgd.dll", "AeccDbMgd.dll", "AecPropDataMgd.dll", "x/AcDbMgdBrep.dll", "AeccRoadwayMgd.dll"]) {
    assert.equal(isAutodeskAssembly(name), true, name);
  }
  for (const name of ["Civil3dMcpPlugin.dll", "Microsoft.CodeAnalysis.dll", "server/build/index.js", "acorn.js"]) {
    assert.equal(isAutodeskAssembly(name), false, name);
  }
});

test("the package holds the server, the bundle and the installer, and lists every file", (t) => {
  const { zip, sums, info } = buildPackage(t);
  const entries = readZip(readFileSync(zip));
  const names = entries.map((entry) => entry.name);
  for (const expected of [
    RELEASE_INFO,
    "install.mjs",
    "lib/zip.mjs",
    "README.txt",
    "LICENSE",
    "THIRD-PARTY-NOTICES.txt",
    "server/build/index.js",
    "server/build/build-info.json",
    "server/package.json",
    "server/node_modules/zod/package.json",
    "server/node_modules/@modelcontextprotocol/server/package.json",
    "Civil3dMcpPlugin.bundle/PackageContents.xml",
    "Civil3dMcpPlugin.bundle/Contents/Windows/Civil3dMcpPlugin.dll",
    "Civil3dMcpPlugin.bundle/Contents/Windows/Microsoft.CodeAnalysis.dll",
  ]) {
    assert.ok(names.includes(expected), `${expected} must be in the package`);
  }
  assert.ok(names.some((name) => name.startsWith("server/skills/")), "the recipes are in the package");
  assert.ok(!names.some((name) => name.startsWith("server/node_modules/typescript/")), "no build tools");
  assert.ok(!names.some((name) => name.includes("/de/")), "no language folders");
  assert.ok(!names.some((name) => isAutodeskAssembly(name)), "no Autodesk assembly");

  assert.equal(info.commit, builtCommit());
  assert.equal(info.name, `civil3d-mcp-${info.commit.slice(0, 7)}`);
  assert.ok(!("smoke" in info));
  assert.ok(!names.some((name) => name.startsWith("server/scripts/")));
  assert.deepEqual(Object.keys(info.files).sort(), names.filter((name) => name !== RELEASE_INFO).sort());
  assert.equal(readFileSync(sums, "utf8"), `${sha256(readFileSync(zip))}  ${info.name}.zip\n`);
});

test("the optional test kit runs the live CLI from the extracted folder with no checkout", (t) => {
  const { zip, info } = buildPackage(t, { includeSmoke: true });
  assert.equal(info.name, `civil3d-mcp-${info.commit.slice(0, 7)}-smoke`);
  const kit = openPackage(zip);
  try {
    assert.equal(kit.info.smoke, true);
    assert.ok(kit.info.files["server/docs/LIVE_SMOKE.md"]);
    const scripts = join(kit.dir, "server", "scripts");
    const bodies = join("live-smoke", "csharp");
    const expected = readdirSync(join(repoRoot, "scripts", bodies)).filter(file => file.endsWith(".cs")).sort();
    assert.deepEqual(readdirSync(join(scripts, bodies)).sort(), expected);
    for (const file of expected) {
      assert.equal(kit.info.files[`server/scripts/live-smoke/csharp/${file}`],
        sha256(readFileSync(join(repoRoot, "scripts", bodies, file))));
    }
    const readme = readFileSync(join(kit.dir, "README.txt"), "utf8");
    assert.match(readme, /node install\.mjs --plugin --keep-backups 0/);
    assert.match(readme, /node server\/scripts\/live-smoke\.mjs --start-civil/);
    const help = spawnSync(process.execPath, [join(scripts, "live-smoke.mjs"), "--help"], { cwd: kit.dir, encoding: "utf8" });
    assert.equal(help.status, 0, help.stderr);
    assert.match(help.stdout, /--start-civil/);
    assert.match(help.stdout, /--earthwork/);
  } finally {
    kit.cleanup();
  }
});

test("the package refuses Autodesk files, a plugin from another commit and a dirty build", (t) => {
  assert.throws(
    () => buildPackage(t, { pluginOutput: fakePluginOutput(t, ["AcDbMgd.dll"]) }),
    (error) => error instanceof PackageError && /AcDbMgd\.dll/.test(error.message)
  );
  assert.throws(
    () => buildPackage(t, { pluginCommit: "0".repeat(40) }),
    (error) => error instanceof PackageError && /same commit/.test(error.message)
  );
  const built = JSON.parse(readFileSync(join(repoRoot, "build", "build-info.json"), "utf8"));
  if (built.dirty !== false) {
    assert.throws(() => buildPackage(t, { allowDirty: false }), (error) => error instanceof PackageError && /uncommitted/.test(error.message));
  }
});

test("a package installs the server and the plugin, from the ZIP file or from inside the unpacked folder", (t) => {
  const { zip, info } = buildPackage(t);
  const work = tempDir(t);
  const target = join(work, "server");
  const bundle = join(work, "ApplicationPlugins", "Civil3dMcpPlugin.bundle");
  const backup = join(work, "backup");
  const run = (script, args, cwd = repoRoot) => spawnSync(process.execPath, [script, ...args], { cwd, encoding: "utf8" });

  const first = run(installScript, ["--server", "--plugin", "--package", zip, "--target", target, "--bundle", bundle, "--backup", backup]);
  assert.equal(first.status, 0, first.stderr);
  assert.match(first.stdout, /all files checked/);
  const installed = JSON.parse(readFileSync(join(target, "install-info.json"), "utf8"));
  assert.equal(installed.commit, info.commit);
  assert.equal(installed.source, "package");
  assert.equal(installed.package, info.name);
  assert.ok(existsSync(join(target, "build", "index.js")));
  assert.equal(readFileSync(join(bundle, "Contents", "Windows", "Civil3dMcpPlugin.dll"), "utf8"), "plugin");
  assert.ok(existsSync(join(bundle, "PackageContents.xml")));
  assert.ok(!readdirSync(tmpdir()).some((name) => name.startsWith("c3dmcp-package-") && existsSync(join(tmpdir(), name, RELEASE_INFO))),
    "the unpacked copy is removed");

  // Unpacked by hand: the installer inside the package installs that package.
  const unpacked = join(work, "unpacked");
  for (const entry of readZip(readFileSync(zip))) {
    mkdirSync(dirname(join(unpacked, entry.name)), { recursive: true });
    writeFileSync(join(unpacked, entry.name), entry.read());
  }
  const second = run(join(unpacked, "install.mjs"), ["--server", "--target", target], unpacked);
  assert.equal(second.status, 0, second.stderr);
  assert.ok(existsSync(`${target}.previous`), "the previous server is kept");
  const inside = run(join(unpacked, "install.mjs"), ["--server", "--target", join(unpacked, "server-copy")], unpacked);
  assert.equal(inside.status, 1);
  assert.match(inside.stderr, /outside the package folder/);
  const withFrom = run(join(unpacked, "install.mjs"), ["--plugin", "--from", work], unpacked);
  assert.equal(withFrom.status, 1);
  assert.match(withFrom.stderr, /brings its own/);

  // A changed or added file stops the installation before anything is copied.
  writeFileSync(join(unpacked, "server", "package.json"), "{}");
  const tampered = run(join(unpacked, "install.mjs"), ["--server", "--target", join(work, "other")], unpacked);
  assert.equal(tampered.status, 1);
  assert.match(tampered.stderr, /server\/package\.json in the package is damaged or changed/);
  assert.equal(existsSync(join(work, "other")), false);
  assert.throws(() => openPackage(join(work, "nothing.zip")), InstallError);
});

test("--release takes the newest package release and checks its SHA-256", async (t) => {
  const { zip, sums, info } = buildPackage(t);
  const zipName = `${info.name}.zip`;
  let sumsText = readFileSync(sums, "utf8");
  const server = createServer((request, response) => {
    const base = `http://127.0.0.1:${server.address().port}`;
    const release = (tag, published) => ({
      tag_name: tag,
      draft: false,
      prerelease: false,
      published_at: published,
      assets: [
        { name: zipName, browser_download_url: `${base}/download/${zipName}` },
        { name: "SHA256SUMS.txt", browser_download_url: `${base}/download/SHA256SUMS.txt` },
      ],
    });
    const releases = [
      release("build-20200101-0000000", "2020-01-01T00:00:00Z"),
      release("nezolder-civil3d-mcp-v9.9.9", "2030-01-01T00:00:00Z"),
      release("build-20260101-1111111", "2026-01-01T00:00:00Z"),
    ];
    if (request.url.startsWith("/api/releases?")) return response.end(JSON.stringify(releases));
    if (request.url === "/api/releases/tags/build-20200101-0000000") return response.end(JSON.stringify(releases[0]));
    if (request.url === `/download/${zipName}`) return response.end(readFileSync(zip));
    if (request.url === "/download/SHA256SUMS.txt") return response.end(sumsText);
    response.statusCode = 404;
    response.end();
  });
  await new Promise((resolve) => server.listen(0, "127.0.0.1", resolve));
  t.after(() => server.close());
  const api = `http://127.0.0.1:${server.address().port}/api`;

  const latest = await downloadRelease("latest", { api });
  try {
    assert.equal(latest.release, "build-20260101-1111111", "the connector releases are not packages");
    assert.equal(latest.info.commit, info.commit);
  } finally {
    latest.cleanup();
  }
  assert.equal(existsSync(latest.dir), false, "the download is removed afterwards");
  const named = await downloadRelease("build-20200101-0000000", { api });
  named.cleanup();
  assert.equal(named.release, "build-20200101-0000000");

  sumsText = `${"0".repeat(64)}  ${zipName}\n`;
  await assert.rejects(downloadRelease("latest", { api }), (error) => error instanceof InstallError && /not downloaded correctly/.test(error.message));
  await assert.rejects(downloadRelease("build-missing", { api }), (error) => error instanceof InstallError && /HTTP 404/.test(error.message));
});

test("the double-click updater pulls the installer and installs the newest release", () => {
  const text = readFileSync(join(repoRoot, "update-from-release.cmd"), "latin1");
  assert.ok(!/[^\r]\n/.test(text), "a batch file needs Windows line ends");
  assert.match(text, /cd \/d "%~dp0"/);
  assert.match(text, /git pull --ff-only/);
  assert.match(text, /node scripts\\install\.mjs --server --plugin --release latest/);
  assert.match(text, /acad\.exe/);
});
