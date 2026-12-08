#!/usr/bin/env node
// Live check of result files (SaveTable and fullResult) against a running Civil 3D, through
// this checkout's built server, on a throwaway drawing that the live smoke test made. Only
// queries are sent: nothing in the drawing changes, and DBMOD is compared before and after.
//
//   npm run build
//   node scripts/live-checks/result-files.mjs --port <port> --drawing <mcp_smoke*.dwg> [--out <folder>]
//
// R1-R7 run with result files on (the default), R8 through a second server started with
// CIVIL3D_MCP_RESULT_FILES=off. The files are read back from disk here, as an assistant with
// file access would: the table line by line, and one row found by a plain text search. A call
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
  options.out ??= path.join(os.tmpdir(), "c3dmcp-result-files", new Date().toISOString().replace(/[-:]/g, "").slice(0, 15));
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

function connect(name, extraEnv = {}) {
  const transport = new StdioClientTransport({
    command: process.execPath,
    args: [path.join(repositoryRoot, "build", "index.js")],
    cwd: repositoryRoot,
    env: { ...process.env, LOG_LEVEL: "error", CIVIL3D_PORT: String(options.port), ...extraEnv },
  });
  const client = new Client({ name, version: "1.0.0" });
  return { client, transport };
}

async function call(client, name, args) {
  let raw;
  try {
    raw = await client.callTool({ name, arguments: args }, { timeout: 180000, maxTotalTimeout: 180000 });
  } catch (error) {
    throw new StopRun(`${name}: no reply (${error?.message ?? error}); the outcome is unknown, nothing more is sent.`);
  }
  const result = readToolResult(raw);
  if (result.isError) {
    throw new StopRun(`${name}: ${result.error?.code ?? "error"} (${result.error?.outcome ?? "?"}): ${result.error?.message ?? result.text}`);
  }
  return result;
}

// Rows with an accented text, a coordinate, a point and a NaN, so that the file shows
// the same conversion as a reply.
const GRID_ROWS = 5000;
const gridCode = `
var rows = Enumerable.Range(0, ${GRID_ROWS}).Select(i => new
{
  i,
  name = "pont " + i + (i % 2 == 0 ? " út" : " árok"),
  x = 650000.0 + i * 0.5,
  location = new Point3d(i, 2 * i, i == 17 ? double.NaN : 100.25),
});
return SaveTable("grid", rows);`;

// The entities of the model space, as an assistant would list them.
const entityCode = `
var space = (BlockTableRecord)Transaction.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(Database), OpenMode.ForRead);
var rows = new List<object>();
foreach (ObjectId id in space)
{
  var entity = (Entity)Transaction.GetObject(id, OpenMode.ForRead);
  rows.Add(new { handle = id.Handle.ToString(), type = id.ObjectClass.DxfName, layer = entity.Layer });
}
return new { count = rows.Count, table = SaveTable("modelspace", rows) };`;

const bigCode = `return Enumerable.Range(0, 3000).Select(i => new { i, label = "sor " + i }).ToList();`;

const lines = (file) => fs.readFileSync(file, "utf8").split("\n").filter((line) => line.length > 0);
const resultsFolder = path.join(process.env.LOCALAPPDATA ?? os.homedir(), "Civil3dMcpRoslyn", "results");
const inResultsFolder = (file) => typeof file === "string" && samePath(path.dirname(file), resultsFolder);

const sessions = [];
try {
  const on = connect("civil3d-mcp-result-files-check");
  sessions.push(on);
  await on.client.connect(on.transport);

  // R1: the plugin has the feature and the server has the files on.
  const status = (await call(on.client, "civil3d_skills", { action: "status" })).data;
  const instance = status?.instances?.[0];
  record("R1 status", Boolean(instance?.features?.includes("resultFiles")) && status?.server?.resultFiles !== false,
    { features: instance?.features, serverResultFiles: status?.server?.resultFiles ?? "(on, not shown)" });

  // R2: the drawing identity every later call is guarded with.
  const identity = (await call(on.client, "civil3d_query", {
    code: "return new { databaseFilename = Database.Filename, fingerprintGuid = Database.FingerprintGuid };",
  })).data;
  record("R2 identity", samePath(identity?.databaseFilename ?? "", options.drawing), identity);
  const query = (code) => call(on.client, "civil3d_query", { expectedDrawing: identity, code });
  const readDbmod = async () =>
    (await query('return System.Convert.ToInt32(Application.GetSystemVariable("DBMOD"));')).data;
  const dbmodBefore = await readDbmod();

  // R3: a synthetic table: one line per row, the same values as a reply, a short reply.
  const grid = await query(gridCode);
  const gridFile = grid.data?.file;
  const gridLines = inResultsFolder(gridFile) && fs.existsSync(gridFile) ? lines(gridFile) : [];
  const row17 = gridLines[17] ? JSON.parse(gridLines[17]) : undefined;
  record("R3 SaveTable file", grid.data?.rows === GRID_ROWS && gridLines.length === GRID_ROWS
    && row17?.name === "pont 17 árok" && row17?.location?.z === null && row17?.x === 650008.5
    && grid.data?.summary?.x?.min === 650000 && grid.data?.summary?.x?.max === 650000 + (GRID_ROWS - 1) * 0.5
    && grid.data?.summary?.["location.z"]?.empty === 1 && grid.data?.sample?.length === 5
    && grid.data?.nonFinite?.count === 1,
  { file: gridFile, rows: grid.data?.rows, lines: gridLines.length, replyChars: grid.text.length, summary: grid.data?.summary });

  // R4: one row found by a plain text search, as an assistant would grep the file.
  const wanted = "pont 4321 árok";
  const hits = gridLines.filter((line) => line.includes(`"${wanted}"`));
  record("R4 search in the file", hits.length === 1 && JSON.parse(hits[0]).i === 4321, { wanted, hits: hits.length });

  // R5: a real table from the drawing: the file has as many lines as the count says.
  const entities = await query(entityCode);
  const entityFile = entities.data?.table?.file;
  const entityLines = inResultsFolder(entityFile) && fs.existsSync(entityFile) ? lines(entityFile) : [];
  record("R5 model space table", entities.data?.count > 0 && entityLines.length === entities.data.count
    && entities.data.table.rows === entities.data.count && Array.isArray(entities.data.table.columns),
  { count: entities.data?.count, lines: entityLines.length, columns: entities.data?.table?.columns, types: entities.data?.table?.summary?.type });

  // R6: a result over the item limit: the reply is cut as before and the file holds all of it.
  const big = await query(bigCode);
  const fullFile = big.data?.fullResult?.file;
  const fullItems = inResultsFolder(fullFile) && fs.existsSync(fullFile) ? JSON.parse(fs.readFileSync(fullFile, "utf8")) : [];
  record("R6 fullResult", big.data?.result?.length === 1000 && big.data?.truncated?.[0]?.total === 3000
    && Array.isArray(fullItems) && fullItems.length === 3000 && fullItems[2999]?.label === "sor 2999",
  { file: fullFile, replyItems: big.data?.result?.length, fileItems: fullItems.length, characters: big.data?.fullResult?.characters });

  // R7: the queries changed nothing in the drawing.
  const dbmodAfter = await readDbmod();
  record("R7 DBMOD unchanged", dbmodAfter === dbmodBefore, { dbmodBefore, dbmodAfter });

  // R8: a server with result files off: nothing is written, the rows come back inline.
  const off = connect("civil3d-mcp-result-files-off", { CIVIL3D_MCP_RESULT_FILES: "off" });
  sessions.push(off);
  await off.client.connect(off.transport);
  const offStatus = (await call(off.client, "civil3d_skills", { action: "status" })).data;
  const offGrid = await call(off.client, "civil3d_query", { expectedDrawing: identity, code: gridCode });
  const offBig = await call(off.client, "civil3d_query", { expectedDrawing: identity, code: bigCode });
  // 1000 inline rows are longer than a reply, so the table usually comes back wrapped and cut.
  const offTable = offGrid.data?.truncated ? offGrid.data.result : offGrid.data;
  record("R8 result files off", offStatus?.server?.resultFiles === false && offTable?.file === null
    && offTable?.rows === GRID_ROWS && Array.isArray(offTable?.items) && offTable?.sample === undefined
    && offBig.data?.fullResult === undefined && offBig.data?.result?.length === 1000,
  { serverResultFiles: offStatus?.server?.resultFiles, file: offTable?.file, inlineItems: offTable?.items?.length,
    truncated: offGrid.data?.truncated, bigHasFullResult: offBig.data?.fullResult !== undefined });
} catch (error) {
  cases.push({ id: "stop", result: "fail", detail: String(error?.message ?? error) });
  console.log(`STOP ${error?.message ?? error}`);
  process.exitCode = 1;
} finally {
  for (const session of sessions) await session.client.close().catch(() => {});
  const report = path.join(options.out, "result-files-report.json");
  fs.writeFileSync(report, JSON.stringify({ drawing: options.drawing, port: options.port, cases }, null, 2));
  console.log(`Report: ${report}`);
  if (cases.some((item) => item.result === "fail")) process.exitCode = 1;
}
