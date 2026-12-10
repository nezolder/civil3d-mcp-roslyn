#!/usr/bin/env node
// Fills C_References/ with the Autodesk reference assemblies the plugin and
// the recipe compile check are built against (AecPropDataMgd, for property
// sets, only by the compile check), taken from Autodesk's own
// public NuGet packages. For machines without Civil 3D: CI and cloud
// containers. A computer with Civil 3D can copy the files from its
// installation instead (C_References/README.md).
//
//   node scripts/fetch-autodesk-references.mjs [--out <folder>] [--source <folder with .nupkg files>]
//
// The package versions and the SHA-256 of every package and every file are
// fixed below, so a changed download is refused. A file that is already in the
// folder is left alone when it is the same; a different one (for example a
// copy from a Civil 3D installation) is kept, and the script says so.
//
// Licence: the packages carry Autodesk's ObjectARX and Civil 3D .NET API SDK
// licence agreements, which allow copies used to develop applications for
// Civil 3D. The assemblies are only compiled against here. They are never
// committed (.gitignore) and never shipped in a release package
// (scripts/package-release.mjs refuses them).
import { createHash } from "node:crypto";
import * as fs from "node:fs";
import * as path from "node:path";
import { fileURLToPath } from "node:url";
import { readZip, ZipError } from "./lib/zip.mjs";

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..");

export const PACKAGES = [
  {
    id: "autocad.net",
    version: "25.0.1",
    sha256: "b629f09e10bb7f414460e1ad47e4efa6d24d2815d00def388a64b10570ccd4c1",
    files: [{ from: "lib/net8.0/AcMgd.dll", to: "acmgd.dll", sha256: "b85b1f0d01ec1f085a2ff8261bcebdfcaab4a4347c9ae95d935f2dff3e93846e" }],
  },
  {
    id: "autocad.net.core",
    version: "25.0.0",
    sha256: "167a3b003d30230197cc150911080815bd5299e8e28fa411c64498e8e830ea53",
    files: [{ from: "lib/net8.0/AcCoreMgd.dll", to: "accoremgd.dll", sha256: "9bcc52bf57b12728f2c6601d50cc3234a62f3068f7a304b5aa43c2b6c82b414f" }],
  },
  {
    id: "autocad.net.model",
    version: "25.0.0",
    sha256: "06779a73f5da2eed6a98c063ea13cde4eb07056b088772fca91c93ecdc770283",
    files: [{ from: "lib/net8.0/AcDbMgd.dll", to: "AcDbMgd.dll", sha256: "d81824ecf10aaea953bdb87823f546a7b773871e36376d0a61d4a36731741300" }],
  },
  {
    id: "civil3d.net",
    version: "13.7.1175",
    sha256: "3edafc89a17f2ffc569e447abb642e812869fbf92a86785357cd415837bf33a0",
    files: [
      { from: "lib/net8.0/AecBaseMgd.dll", to: "AecBaseMgd.dll", sha256: "20e957f21b184dfade976c6a085a518549124f80f55a03374058c370ef06d241" },
      { from: "lib/net8.0/AeccDbMgd.dll", to: "AeccDbMgd.dll", sha256: "4d64148d3bd842256da12758f4bea8d0183dcff36a1666d845597bb0e84f69c2" },
      { from: "lib/net8.0/AecPropDataMgd.dll", to: "AecPropDataMgd.dll", sha256: "244d0bf518dda8b81c4b69ec1691f67b9fa91b152d756bccb3d747b174bd86b1" },
    ],
  },
];

export class FetchError extends Error {}

const sha256 = (data) => createHash("sha256").update(data).digest("hex");

function packageFileName(entry) {
  return `${entry.id}.${entry.version}.nupkg`;
}

async function loadPackage(entry, source) {
  const name = packageFileName(entry);
  let data;
  if (source) {
    const file = path.join(source, name);
    if (!fs.existsSync(file)) throw new FetchError(`${name} is not in ${source}.`);
    data = fs.readFileSync(file);
  } else {
    const url = `https://api.nuget.org/v3-flatcontainer/${entry.id}/${entry.version}/${name}`;
    let response;
    for (let attempt = 1; ; attempt++) {
      try {
        response = await fetch(url);
        if (response.ok || attempt === 4 || response.status < 500) break;
      } catch (error) {
        if (attempt === 4) throw new FetchError(`${name} could not be downloaded: ${error.message}`);
      }
      await new Promise((resolve) => setTimeout(resolve, 2000 * attempt));
    }
    if (!response.ok) throw new FetchError(`${name} could not be downloaded: HTTP ${response.status}.`);
    data = Buffer.from(await response.arrayBuffer());
  }
  const actual = sha256(data);
  if (actual !== entry.sha256) {
    throw new FetchError(`${name} is not the expected package (SHA-256 ${actual}, expected ${entry.sha256}).`);
  }
  return data;
}

/** Returns one line per reference file: written, already there, or kept as a different copy. */
export async function fetchReferences({ out = path.join(root, "C_References"), source } = {}) {
  fs.mkdirSync(out, { recursive: true });
  const report = [];
  for (const entry of PACKAGES) {
    const pending = entry.files.filter((file) => {
      const target = path.join(out, file.to);
      if (!fs.existsSync(target)) return true;
      const same = sha256(fs.readFileSync(target)) === file.sha256;
      report.push(same ? `${file.to}: already there` : `${file.to}: kept (a different copy is already there)`);
      return false;
    });
    if (pending.length === 0) continue;
    const zip = readZip(await loadPackage(entry, source));
    for (const file of pending) {
      const zipEntry = zip.find((candidate) => candidate.name === file.from);
      if (!zipEntry) throw new FetchError(`${packageFileName(entry)} has no ${file.from}.`);
      const data = zipEntry.read();
      if (sha256(data) !== file.sha256) throw new FetchError(`${file.from} in ${packageFileName(entry)} is not the expected file.`);
      fs.writeFileSync(path.join(out, file.to), data);
      report.push(`${file.to}: written from ${entry.id} ${entry.version}`);
    }
  }
  return report;
}

function parseArguments(argv) {
  const options = {};
  for (let index = 0; index < argv.length; index++) {
    const argument = argv[index];
    if (argument === "--out" || argument === "--source") {
      const value = argv[++index];
      if (!value) throw new FetchError(`${argument} needs a folder.`);
      options[argument.slice(2)] = path.resolve(value);
    } else if (argument === "--help") {
      options.help = true;
    } else {
      throw new FetchError(`Unknown argument: ${argument}`);
    }
  }
  return options;
}

if (process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  try {
    const options = parseArguments(process.argv.slice(2));
    if (options.help) {
      console.log("Usage: node scripts/fetch-autodesk-references.mjs [--out <folder>] [--source <folder with .nupkg files>]");
    } else {
      for (const line of await fetchReferences(options)) console.log(line);
    }
  } catch (error) {
    if (!(error instanceof FetchError) && !(error instanceof ZipError)) throw error;
    console.error(error.message);
    process.exit(1);
  }
}
