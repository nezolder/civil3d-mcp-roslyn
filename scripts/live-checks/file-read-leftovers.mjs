#!/usr/bin/env node
// Live check: does reading a saved drawing (`drawingFile`) leave objects behind that Civil 3D stumbles
// over later? On 2026-12-24 a Civil 3D that had read many saved files ended, when it was closed, with an
// access violation in the finalizer of a drawing object (DBObject.DeleteUnmanagedObject).
// Such an object is only cleaned up when .NET next collects its garbage, so the crash comes at a
// random later moment. This run asks for the collection itself after each kind of read.
//
//   npm run build
//   node scripts/live-checks/file-read-leftovers.mjs --port <port> --drawing <mcp_smoke*.dwg> [--rounds 5] [--out <folder>]
//   node scripts/live-checks/file-read-leftovers.mjs --bodies <folder>   (only writes the C# bodies, for the check in tests/skills)
//
// It only reads, in the open drawing and in the saved file of the live smoke test (it needs the
// corridor of that drawing). A Civil 3D that ends during the run is the finding: use one that holds
// nothing but the throwaway drawing. The last line printed before that says which read it was.
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { Client } from "@modelcontextprotocol/client";
import { StdioClientTransport } from "@modelcontextprotocol/client/stdio";
import { isFixturePath, readToolResult, samePath } from "../live-smoke/lib.mjs";

const repositoryRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..", "..");
const options = { rounds: 5 };
for (let index = 2; index < process.argv.length; index += 2) {
  const key = process.argv[index];
  const value = process.argv[index + 1];
  if (key === "--port") options.port = Number(value);
  else if (key === "--drawing") options.drawing = value;
  else if (key === "--rounds") options.rounds = Number(value);
  else if (key === "--out") options.out = value;
  else if (key === "--bodies") options.bodies = value;
  else throw new Error(`Unknown option ${key} ${value ?? ""}`);
}
if (!options.bodies && !Number.isInteger(options.port)) throw new Error("--port is required.");
if (!options.bodies && (!options.drawing || !isFixturePath(options.drawing))) throw new Error("--drawing must be a mcp_smoke*.dwg file.");
if (!Number.isInteger(options.rounds) || options.rounds < 1 || options.rounds > 50) throw new Error("--rounds must be 1 to 50.");

const COLLECT = `var before = GC.CollectionCount(2);
for (var i = 0; i < 2; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); }
return new { collections = GC.CollectionCount(2) - before, managedMegabytes = GC.GetTotalMemory(false) / 1048576 };`;
const COUNT = "return ((BlockTableRecord)Transaction.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(Database), OpenMode.ForRead)).Cast<ObjectId>().Count();";
const ALIGNMENTS = `return CivilDoc.GetAlignmentIds().Cast<ObjectId>().Select(id => (Alignment)Transaction.GetObject(id, OpenMode.ForRead))
  .Select(item => new { name = item.Name, profiles = item.GetProfileIds().Cast<ObjectId>().Select(id => ((Profile)Transaction.GetObject(id, OpenMode.ForRead)).PVIs.Count).ToList() }).ToList();`;
const CORRIDORS = `var found = new List<object>();
foreach (ObjectId id in CivilDoc.CorridorCollection)
{
    var corridor = (Corridor)Transaction.GetObject(id, OpenMode.ForRead);
    foreach (Baseline baseline in corridor.Baselines)
        foreach (BaselineRegion region in baseline.BaselineRegions) found.Add(new { corridor.Name, region = region.Name, stations = region.SortedStations().Length });
}
return found;`;
const REGION_SETTINGS = `var found = new List<object>();
foreach (ObjectId id in CivilDoc.CorridorCollection)
    foreach (Baseline baseline in ((Corridor)Transaction.GetObject(id, OpenMode.ForRead)).Baselines)
        foreach (BaselineRegion region in baseline.BaselineRegions) { var setting = region.AppliedAssemblySetting; found.Add(new { region = region.Name, setting.FrequencyAlongTangents, setting.MODAlongCurves }); }
return found;`;
const READS = [
  ["entity count", { code: COUNT }],
  ["alignments and profiles", { code: ALIGNMENTS }],
  ["corridor regions", { code: CORRIDORS }],
  ["region settings", { code: REGION_SETTINGS }],
  ["corridor_region_inventory", { skill: "corridor_region_inventory", params: {} }],
];

if (options.bodies) {
  fs.mkdirSync(options.bodies, { recursive: true });
  const bodies = [["collect", COLLECT], ...READS.filter(([, args]) => args.code).map(([name, args]) => [name.replaceAll(" ", "-"), args.code])];
  for (const [name, code] of bodies) fs.writeFileSync(path.join(options.bodies, `query.${name}.passes.cs`), code);
  process.exit(0);
}
options.out ??= path.join(os.tmpdir(), "c3dmcp-file-reads", new Date().toISOString().replace(/[-:T]/g, "").slice(0, 14));
fs.mkdirSync(options.out, { recursive: true });

const client = new Client({ name: "civil3d-mcp-file-read-check", version: "1.0.0" });
const steps = [];
const report = path.join(options.out, "file-read-leftovers.json");
const print = (id, result, detail) => {
  steps.push({ id, result, detail });
  fs.writeFileSync(report, `${JSON.stringify(steps, null, 2)}\n`, "utf8");
  console.log(`${result.toUpperCase()} ${id}: ${JSON.stringify(detail).slice(0, 600)}`);
};
let expectedDrawing;
async function query(args) {
  const result = readToolResult(await client.callTool({ name: "civil3d_query", arguments: { expectedDrawing, ...args } }, { timeout: 180_000, maxTotalTimeout: 180_000 }));
  if (result.isError) throw new Error(`${result.error?.code} (${result.error?.outcome}): ${result.error?.message ?? result.text}`);
  return result.data;
}
/** Reads `rounds` times, then lets .NET clean up; Civil 3D must still answer afterwards. */
async function check(id, args, rounds = options.rounds) {
  console.log(`... ${id}`);
  let last = null;
  for (let round = 0; args && round < rounds; round++) last = await query(args);
  const cleanup = await query({ code: COLLECT });
  print(id, "pass", { rounds: args ? rounds : 0, cleanup, last: JSON.stringify(last)?.slice(0, 200) });
}

let failure = null;
try {
  await client.connect(new StdioClientTransport({
    command: process.execPath,
    args: [path.join(repositoryRoot, "build", "index.js")],
    cwd: repositoryRoot,
    env: { ...process.env, LOG_LEVEL: "error", CIVIL3D_PORT: String(options.port) },
  }));
  const open = await query({ code: 'return new { databaseFilename = Database.Filename, fingerprintGuid = Database.FingerprintGuid, dbmod = System.Convert.ToInt32(Application.GetSystemVariable("DBMOD")) };' });
  if (!samePath(open.databaseFilename, options.drawing)) throw new Error(`The active drawing is ${open.databaseFilename}.`);
  expectedDrawing = { databaseFilename: open.databaseFilename, fingerprintGuid: open.fingerprintGuid };
  await check("K0 clean-up alone", null);
  for (const [index, [name, args]] of READS.entries()) await check(`K${index + 1}m ${name}, open drawing`, args);
  for (const [index, [name, args]] of READS.entries()) await check(`K${index + 1}f ${name}, saved file`, { ...args, drawingFile: options.drawing });
} catch (error) {
  failure = error;
  print("the run stopped here", "fail", error?.message ?? String(error));
} finally {
  await client.close().catch(() => {});
}
console.log(`${failure ? "STOPPED" : "DONE"}: ${steps.filter((step) => step.result === "pass").length} of ${READS.length * 2 + 1} passed. Report: ${report}`);
process.exitCode = failure ? 1 : 0;
