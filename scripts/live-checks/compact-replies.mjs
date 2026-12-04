#!/usr/bin/env node
// Live check of the server's compact replies (status, receipt, api_lookup, list, search)
// against a running Civil 3D, through this checkout's built server, in a throwaway drawing
// that the live smoke test made.
//
//   npm run build
//   node scripts/live-checks/compact-replies.mjs --port <port> --drawing <mcp_smoke*.dwg> [--out <folder>]
//
// Each reply is read twice, compact (the default) and with view "full", and the two are
// compared: the compact form must keep what a call is decided on and drop the rest. The
// only write is one preview (rolled back, nothing saved) to see the compact receipt. A call
// with an unknown outcome stops the run; nothing is sent again.
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { Client } from "@modelcontextprotocol/client";
import { StdioClientTransport } from "@modelcontextprotocol/client/stdio";
import { isFixturePath, readToolResult, samePath } from "../live-smoke/lib.mjs";

const repositoryRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..", "..");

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
  options.out ??= path.join(os.tmpdir(), "c3dmcp-compact-replies", new Date().toISOString().replace(/[-:]/g, "").slice(0, 15));
  return options;
}

class StopRun extends Error {}

const options = parseArguments(process.argv.slice(2));
fs.mkdirSync(options.out, { recursive: true });
const cases = [];
const record = (id, pass, detail) => {
  cases.push({ id, result: pass ? "pass" : "fail", detail });
  console.log(`${pass ? "PASS" : "FAIL"} ${id}: ${JSON.stringify(detail)}`);
  if (!pass) throw new StopRun(`${id} failed`);
};

const transport = new StdioClientTransport({
  command: process.execPath,
  args: [path.join(repositoryRoot, "build", "index.js")],
  cwd: repositoryRoot,
  env: { ...process.env, LOG_LEVEL: "error", CIVIL3D_PORT: String(options.port) },
});
const client = new Client({ name: "civil3d-mcp-compact-replies-check", version: "1.0.0" });

async function call(name, args) {
  let raw;
  try {
    raw = await client.callTool({ name, arguments: args }, { timeout: 120000, maxTotalTimeout: 120000 });
  } catch (error) {
    throw new StopRun(`${name}: no reply (${error?.message ?? error}); the outcome is unknown, nothing more is sent.`);
  }
  const result = readToolResult(raw);
  if (result.isError) {
    throw new StopRun(`${name}: ${result.error?.code ?? "error"} (${result.error?.outcome ?? "?"}): ${result.error?.message ?? result.text}`);
  }
  return { ...result, raw };
}

const both = async (args) => [await call("civil3d_skills", args), await call("civil3d_skills", { ...args, view: "full" })];
const sizes = (compact, full) => ({ compactChars: compact.text.length, fullChars: full.text.length });
const sameList = (a, b) => JSON.stringify(a) === JSON.stringify(b);

try {
  await client.connect(transport);

  // K1: the status of this instance, compact and full.
  const [compactStatus, fullStatus] = await both({ action: "status" });
  const full = fullStatus.data.instances?.find((item) => item.port === options.port);
  const compact = compactStatus.data.instances?.find((item) => item.instanceId === full?.instanceId);
  const others = Array.isArray(full?.openDrawings)
    ? full.openDrawings.filter((item) => !item.isActive).map((item) => item.databaseFilename)
    : undefined;
  const dropped = ["port", "processId", "startedAtUtc", "openDrawings", "executionBackend"].filter((key) => compact && Object.hasOwn(compact, key));
  record("K1 status", Boolean(
    full && compact
    && samePath(compact.activeDrawing?.databaseFilename ?? "", options.drawing)
    && compact.activeDrawing?.fingerprintGuid === full.activeDrawing?.fingerprintGuid
    && dropped.length === 0
    && compact.buildMatchesServer === full.buildMatchesServer
    && Object.hasOwn(compact, "pluginBuild") === (full.buildMatchesServer !== true)
    && compact.operationInProgress === full.operationInProgress
    && sameList(compact.features, full.features)
    && sameList(compact.otherOpenDrawings?.map((item) => item.databaseFilename), others)
    && sameList(compactStatus.data.warnings, fullStatus.data.warnings)
  ), {
    ...sizes(compactStatus, fullStatus),
    active: compact?.activeDrawing,
    otherOpenDrawings: compact?.otherOpenDrawings,
    buildMatchesServer: compact?.buildMatchesServer,
    keptButShouldDrop: dropped,
  });

  // K2: the drawing identity the preview is guarded with.
  const identity = (await call("civil3d_query", {
    code: "return new { databaseFilename = Database.Filename, fingerprintGuid = Database.FingerprintGuid };",
  })).data;
  record("K2 identity", samePath(identity?.databaseFilename ?? "", options.drawing), identity);

  // K3: a preview that changes nothing; its receipt must leave out the expected drawing.
  const readDbmod = async () => (await call("civil3d_query", {
    expectedDrawing: identity,
    code: 'return System.Convert.ToInt32(Application.GetSystemVariable("DBMOD"));',
  })).data;
  const dbmodBefore = await readDbmod();
  const preview = await call("civil3d_execute", {
    expectedDrawing: identity,
    preview: true,
    code: "return new { probe = 1 };",
    description: "Compact replies live check: preview",
  });
  const dbmodAfter = await readDbmod();
  const structured = preview.raw?.structuredContent?.receipt;
  const textReceipt = preview.receipt;
  const fromText = (preview.raw?.content ?? [])
    .slice(1)
    .map((block) => { try { return JSON.parse(block.text ?? ""); } catch { return undefined; } })
    .find((parsed) => parsed && typeof parsed === "object" && "receipt" in parsed)?.receipt;
  const receiptOk = (receipt) => Boolean(receipt)
    && receipt.preview === true && receipt.committed === false && receipt.saved !== true
    && !Object.hasOwn(receipt, "drawing") && !Object.hasOwn(receipt, "fileBytes");
  record("K3 preview receipt", receiptOk(textReceipt) && (structured === undefined || receiptOk(structured))
    && (fromText === undefined || receiptOk(fromText)) && dbmodAfter === dbmodBefore,
  { receipt: textReceipt, inText: Boolean(fromText), inStructured: Boolean(structured), dbmodBefore, dbmodAfter });

  // K4: api_lookup grouped by type, against the plugin's flat list.
  const [compactLookup, fullLookup] = await both({ action: "api_lookup", query: "Alignment StartingStation", limit: 20 });
  // Every type and every member of the flat list, each once (a type match is implied by its group).
  const flatItems = fullLookup.data.results ?? [];
  const groups = compactLookup.data.types ?? [];
  const flatTypes = [...new Set(flatItems.map((item) => `${item.assembly}|${item.type}`))].sort();
  const groupTypes = groups.map((group) => `${group.assembly}|${group.type}`).sort();
  const flatMembers = flatItems.filter((item) => typeof item.member === "string").map((item) => `${item.assembly}|${item.type}|${item.member}`).sort();
  const groupMembers = groups.flatMap((group) => (group.members ?? []).map((member) => `${group.assembly}|${group.type}|${member}`)).sort();
  record("K4 api_lookup", Array.isArray(compactLookup.data.types) && !Object.hasOwn(compactLookup.data, "results")
    && compactLookup.data.total === fullLookup.data.total && flatItems.length > 0
    && sameList(groupTypes, flatTypes) && sameList(groupMembers, flatMembers),
  { ...sizes(compactLookup, fullLookup), total: fullLookup.data.total, types: compactLookup.data.types?.length });

  // K5, K6: recipe pages hold the same recipes in fewer fields.
  const [compactList, fullList] = await both({ action: "list", limit: 50 });
  record("K5 list", sameList(compactList.data.skills.map((item) => item.name), fullList.data.skills.map((item) => item.name))
    && compactList.data.skills.every((item) => !Object.hasOwn(item, "validation_summary")),
  { ...sizes(compactList, fullList), returned: compactList.data.returned });
  const [compactSearch, fullSearch] = await both({ action: "search", query: "alignment" });
  record("K6 search", sameList(compactSearch.data.results.map((item) => item.name), fullSearch.data.results.map((item) => item.name)),
    { ...sizes(compactSearch, fullSearch), returned: compactSearch.data.returned });
} catch (error) {
  cases.push({ id: "stop", result: "fail", detail: String(error?.message ?? error) });
  console.log(`STOP ${error?.message ?? error}`);
  process.exitCode = 1;
} finally {
  await client.close().catch(() => {});
  const report = path.join(options.out, "compact-replies-report.json");
  fs.writeFileSync(report, JSON.stringify({ drawing: options.drawing, port: options.port, cases }, null, 2));
  console.log(`Report: ${report}`);
  if (cases.some((item) => item.result === "fail")) process.exitCode = 1;
}
