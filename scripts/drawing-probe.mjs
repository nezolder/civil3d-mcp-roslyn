// Drawing probe: a one-off live examination of reading another DWG in a side
// database and of opening and switching drawings from an MCP call. It runs on
// the generated drawing of the live smoke test, in the Civil 3D instance that
// test left open, and on two plain file copies it makes next to that drawing.
//
//   npm run build
//   npm run smoke:live -- --start-civil --out <folder>
//   node scripts/drawing-probe.mjs --port <port> --drawing <folder>\mcp_smoke.dwg
//
// It writes only to mcp_smoke*.dwg files in that folder, opens and closes only
// such files, installs nothing and never closes Civil 3D. Close the instance
// by hand afterwards without saving.

import fs from "node:fs";
import path from "node:path";
import { fileURLToPath, pathToFileURL } from "node:url";
import { Client } from "@modelcontextprotocol/client";
import { StdioClientTransport } from "@modelcontextprotocol/client/stdio";
import { isFixturePath } from "./live-smoke/lib.mjs";
import { renderMarkdown, runProbe } from "./drawing-probe/lib.mjs";

const repositoryRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..");
const USAGE = `Usage:
  node scripts/drawing-probe.mjs --port <port> --drawing <full path of mcp_smoke.dwg> [--out <folder>]
                                 [--only side,recipes,switch]`;

function parseArgs(argv) {
  const options = {};
  for (let index = 0; index < argv.length; index++) {
    const name = argv[index];
    if (!["--port", "--drawing", "--out", "--only"].includes(name) || index + 1 >= argv.length) {
      throw new Error(`Unknown or incomplete option: ${name}`);
    }
    options[name.slice(2)] = argv[++index];
  }
  options.port = Number(options.port);
  if (!Number.isInteger(options.port) || options.port < 1 || options.port > 65535) throw new Error("--port must be a port number.");
  if (!options.drawing || !path.isAbsolute(options.drawing) || !isFixturePath(options.drawing)) {
    throw new Error("--drawing must be the full path of a mcp_smoke*.dwg file.");
  }
  if (options.only) {
    const parts = options.only.split(",").map((part) => part.trim());
    if (parts.some((part) => !["side", "recipes", "switch"].includes(part))) throw new Error("--only takes side, recipes, switch.");
    options.only = new Set(parts);
  }
  return options;
}

async function main() {
  let options;
  try {
    options = parseArgs(process.argv.slice(2));
  } catch (error) {
    console.error(`${error.message}\n${USAGE}`);
    return 2;
  }
  const serverEntry = path.join(repositoryRoot, "build", "index.js");
  if (!fs.existsSync(serverEntry)) {
    console.error("build/index.js is missing; run npm run build first.");
    return 2;
  }
  if (!fs.existsSync(options.drawing)) {
    console.error(`The drawing does not exist: ${options.drawing}`);
    return 2;
  }
  const folder = path.dirname(options.drawing);
  const outDir = path.resolve(options.out ?? folder);
  fs.mkdirSync(outDir, { recursive: true });
  const copy = (suffix) => {
    const target = path.join(folder, `mcp_smoke_${suffix}.dwg`);
    // A plain file copy of the saved drawing; never overwrites.
    if (!fs.existsSync(target)) fs.copyFileSync(options.drawing, target, fs.constants.COPYFILE_EXCL);
    return target;
  };
  const drawingB = copy("b");
  const drawingC = copy("c");

  const scripts = {};
  const scriptDir = path.join(repositoryRoot, "scripts", "drawing-probe", "csharp");
  for (const file of fs.readdirSync(scriptDir).filter((name) => name.endsWith(".cs"))) {
    scripts[path.basename(file, ".cs")] = fs.readFileSync(path.join(scriptDir, file), "utf8");
  }
  const { findSkill } = await import(pathToFileURL(path.join(repositoryRoot, "build", "tools", "skillsTool.js")).href);
  const { bindSkillCode } = await import(pathToFileURL(path.join(repositoryRoot, "build", "tools", "skillBinding.js")).href);
  const recipeCode = (name, params) => {
    const skill = findSkill(name);
    if (!skill) throw new Error(`no recipe named ${name}`);
    return bindSkillCode(name, skill.content, skill.metadata.parameters, params);
  };

  const transport = new StdioClientTransport({
    command: process.execPath,
    args: [serverEntry],
    cwd: repositoryRoot,
    env: { ...process.env, LOG_LEVEL: "error", CIVIL3D_PORT: String(options.port) },
  });
  const client = new Client({ name: "civil3d-mcp-drawing-probe", version: "1.0.0" });
  await client.connect(transport);

  const jsonPath = path.join(outDir, "drawing-probe-report.json");
  const markdownPath = path.join(outDir, "drawing-probe-report.md");
  const save = (report) => {
    fs.writeFileSync(jsonPath, `${JSON.stringify(report, null, 2)}\n`, "utf8");
    fs.writeFileSync(markdownPath, renderMarkdown(report), "utf8");
  };
  let report;
  try {
    report = await runProbe({
      client,
      scripts,
      recipeCode,
      port: options.port,
      drawingA: options.drawing,
      drawingB,
      drawingC,
      only: options.only,
      fileExists: (file) => fs.existsSync(file),
      onStep: save,
      log: (line) => console.log(line),
    });
  } finally {
    await client.close().catch(() => {});
  }
  save(report);
  const count = (status) => report.steps.filter((step) => step.status === status).length;
  console.log(`\n${count("ok")} ok, ${count("fail")} fail, ${count("skip")} skipped${report.stopReason ? `; STOPPED: ${report.stopReason}` : ""}`);
  console.log(`Report: ${markdownPath}`);
  console.log("Civil 3D stays open. Close it by hand without saving; the folder can be deleted afterwards.");
  return report.stopReason ? 1 : 0;
}

process.exitCode = await main();
