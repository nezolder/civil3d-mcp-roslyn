#!/usr/bin/env node
// Live check of the read-only recipes changed for the corridor lessons: the new findings of
// corridor_region_inventory and the loaded_addins recipe, through this checkout's built server,
// in a throwaway drawing that the live smoke test made (it needs the smoke test's corridor).
//
//   npm run build
//   node scripts/live-checks/corridor-lessons.mjs --port <port> --drawing <mcp_smoke*.dwg> [--out <folder>]
//
// Steps: L1-L2 target; L3 corridor_region_inventory on every corridor (listPosition on each
// row, no REGION_ORDER or INEXACT_BOUNDARY finding on the smoke corridor's single region);
// L4 loaded_addins with the defaults (this MCP plugin listed outside the installation folder,
// counts given, flagged entries reported); L5 loaded_addins with flag terms that match the MCP plugin (the
// flag works); L6 loaded_addins with the installation folder included and a small limit (more
// entries counted than listed, native modules read). Every call is a query; DBMOD must be the same before and after. Nothing is
// written. A call with an unknown outcome stops the run; nothing is sent again.
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { Client } from "@modelcontextprotocol/client";
import { StdioClientTransport } from "@modelcontextprotocol/client/stdio";
import { isFixturePath, readToolResult, samePath } from "../live-smoke/lib.mjs";

const repositoryRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..", "..");
const STAMP = new Date().toISOString().replace(/[-:T]/g, "").slice(0, 14);

function parseArguments(argv) {
  const options = {};
  for (let index = 0; index < argv.length; index += 2) {
    const key = argv[index];
    const value = argv[index + 1];
    if (key === "--port") options.port = Number(value);
    else if (key === "--drawing") options.drawing = value;
    else if (key === "--out") options.out = value;
    else throw new Error(`Unknown option ${key}`);
  }
  if (!Number.isInteger(options.port)) throw new Error("--port is required.");
  if (!options.drawing || !isFixturePath(options.drawing)) throw new Error("--drawing must be a mcp_smoke*.dwg file.");
  options.out ??= path.join(os.tmpdir(), "c3dmcp-corridor-lessons", STAMP);
  return options;
}

class StopRun extends Error {}

const options = parseArguments(process.argv.slice(2));
fs.mkdirSync(options.out, { recursive: true });
const cases = [];
const record = (id, pass, detail, { stop = true } = {}) => {
  cases.push({ id, result: pass ? "pass" : "fail", detail });
  console.log(`${pass ? "PASS" : "FAIL"} ${id}: ${typeof detail === "string" ? detail : JSON.stringify(detail).slice(0, 2000)}`);
  if (!pass && stop) throw new StopRun(`${id} failed`);
};

const transport = new StdioClientTransport({
  command: process.execPath,
  args: [path.join(repositoryRoot, "build", "index.js")],
  cwd: repositoryRoot,
  env: { ...process.env, LOG_LEVEL: "error", CIVIL3D_PORT: String(options.port) },
});
const client = new Client({ name: "civil3d-mcp-corridor-lessons-check", version: "1.0.0" });

async function call(name, args) {
  let raw;
  try {
    raw = await client.callTool({ name, arguments: args }, { timeout: 300000, maxTotalTimeout: 300000 });
  } catch (error) {
    throw new StopRun(`${name}: no reply (${error?.message ?? error}); the outcome is unknown, nothing more is sent.`);
  }
  const result = readToolResult(raw);
  if (result.isError) {
    throw new StopRun(`${name}: ${result.error?.code ?? "error"} (${result.error?.outcome ?? "?"}): ${result.error?.message ?? result.text}`);
  }
  return result;
}

let expectedDrawing;
const query = (args) => call("civil3d_query", { expectedDrawing, ...args });
// A reply cut for size comes as { result, truncated: [...] }; the payload is in result.
const payload = (reply) => (Array.isArray(reply?.data?.truncated) && reply.data.result ? reply.data.result : reply?.data);
const readDbmod = async () =>
  (await query({ code: 'return System.Convert.ToInt32(Application.GetSystemVariable("DBMOD"));' })).data;

async function unchanged(run) {
  const before = await readDbmod();
  const result = await run();
  const after = await readDbmod();
  return { result, before, after, same: before === after };
}

let exitCode = 0;
try {
  await client.connect(transport);

  const status = (await call("civil3d_skills", { action: "status", view: "full" })).data;
  const instance = status.instances?.find((item) => item.port === options.port);
  record("L1 target", Boolean(instance && samePath(instance.activeDrawing?.databaseFilename ?? "", options.drawing)),
    { server: status.server?.commit, plugin: instance?.pluginBuild?.commit, active: instance?.activeDrawing?.databaseFilename });
  const identity = (await call("civil3d_query", {
    code: "return new { databaseFilename = Database.Filename, fingerprintGuid = Database.FingerprintGuid };",
  })).data;
  record("L2 identity", samePath(identity.databaseFilename, options.drawing), identity);
  expectedDrawing = identity;

  const regions = await unchanged(() => query({ skill: "corridor_region_inventory", params: {} }));
  const data = payload(regions.result);
  const rows = Array.isArray(data?.regions) ? data.regions : [];
  const findings = Array.isArray(data?.findings) ? data.findings : [];
  const newFindings = findings.filter((item) => item.finding === "REGION_ORDER" || item.finding === "INEXACT_BOUNDARY");
  record("L3 region inventory", data?.success === true && rows.length > 0 && rows.every((row) => Number.isInteger(row.listPosition))
    && newFindings.length === 0 && regions.same,
    { regionTotal: data?.regionTotal, positions: rows.map((row) => row.listPosition), findings, dbmod: [regions.before, regions.after] });

  const plain = await unchanged(() => query({ skill: "loaded_addins", params: {} }));
  const plainData = payload(plain.result);
  const addins = Array.isArray(plainData?.addins) ? plainData.addins : [];
  const mcp = addins.find((row) => /Civil3dMcpPlugin/i.test(row.name ?? ""));
  record("L4 loaded add-ins", plainData?.success === true && Boolean(plainData?.installFolder) && Boolean(mcp)
    && plainData?.counts && typeof plainData.counts === "object"
    && addins.every((row) => row.origin !== "installFolder" && row.origin !== "runtime") && plain.same,
    { installFolder: plainData?.installFolder, total: plainData?.total, counts: plainData?.counts, modulesRead: plainData?.modulesRead,
      flagged: plainData?.flagged, mcp, readErrors: plainData?.readErrors,
      listed: addins.map((row) => `${row.kind}:${row.name}:${row.origin}:${row.bundle ?? ""}`), dbmod: [plain.before, plain.after] });

  const flaggedRun = await unchanged(() => query({ skill: "loaded_addins", params: { flagTerms: "Civil3dMcpPlugin" } }));
  const flaggedData = payload(flaggedRun.result);
  const flagged = Array.isArray(flaggedData?.flagged) ? flaggedData.flagged : [];
  record("L5 flag terms", flaggedData?.success === true && flagged.some((row) => /Civil3dMcpPlugin/i.test(row.name ?? ""))
    && flaggedRun.same, { flagged, dbmod: [flaggedRun.before, flaggedRun.after] });

  const wide = await unchanged(() => query({ skill: "loaded_addins", params: { includeInstallFolder: true, limit: 50 } }));
  const wideData = payload(wide.result);
  const wideRows = Array.isArray(wideData?.addins) ? wideData.addins : [];
  const wideCounts = wideData?.counts ?? {};
  const moduleCount = Object.entries(wideCounts).filter(([key]) => key.startsWith("module:")).reduce((sum, [, n]) => sum + n, 0);
  record("L6 with installation folder", wideData?.success === true && wideData?.modulesRead === true
    && (wideData?.total ?? 0) > (plainData?.total ?? 0) && wideData?.truncated === true && wideRows.length === 50
    && moduleCount > 0 && !Array.isArray(wide.result.data?.truncated) && wide.same,
    { total: wideData?.total, listed: wideRows.length, counts: wideCounts, cutByServer: Array.isArray(wide.result.data?.truncated),
      dbmod: [wide.before, wide.after] });
} catch (error) {
  exitCode = 1;
  console.log(`STOP: ${error?.message ?? error}`);
} finally {
  fs.writeFileSync(path.join(options.out, "corridor-lessons.json"), JSON.stringify({ stamp: STAMP, cases }, null, 2));
  console.log(`Report: ${path.join(options.out, "corridor-lessons.json")}`);
  await client.close().catch(() => {});
}
process.exit(cases.some((item) => item.result === "fail") ? 1 : exitCode);
