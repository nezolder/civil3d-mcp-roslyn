#!/usr/bin/env node
// Throwaway: sends the two probe bodies as previews to one Civil 3D whose active drawing is a
// smoke drawing, and writes what came back. Not part of the release; removed before the merge.
//   node scripts/live-checks/probe/run.mjs --port <port> --drawing <mcp_smoke*.dwg> --out <folder>
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { Client } from "@modelcontextprotocol/client";
import { StdioClientTransport } from "@modelcontextprotocol/client/stdio";
import { isFixturePath, readToolResult, samePath } from "../../live-smoke/lib.mjs";

const here = path.dirname(fileURLToPath(import.meta.url));
const root = path.resolve(here, "..", "..", "..");
const options = {};
for (let i = 2; i < process.argv.length; i += 2) options[process.argv[i].slice(2)] = process.argv[i + 1];
if (!options.port || !options.out || !options.drawing || !isFixturePath(options.drawing)) throw new Error("--port, --out and --drawing <mcp_smoke*.dwg> are required");
fs.mkdirSync(options.out, { recursive: true });
const transport = new StdioClientTransport({ command: process.execPath, args: [path.join(root, "build", "index.js")], cwd: root,
  env: { ...process.env, LOG_LEVEL: "error", CIVIL3D_PORT: String(options.port) } });
const client = new Client({ name: "civil3d-mcp-probe", version: "1.0.0" });
const call = async (name, args) => readToolResult(await client.callTool({ name, arguments: args }, { timeout: 600000, maxTotalTimeout: 600000 }));
const report = {};
try {
  await client.connect(transport);
  const identity = (await call("civil3d_query", { code: "return new { databaseFilename = Database.Filename, fingerprintGuid = Database.FingerprintGuid };" })).data;
  if (!samePath(identity.databaseFilename, options.drawing)) throw new Error("another drawing is active: " + identity.databaseFilename);
  for (const name of ["profile_probe", "region_probe"]) {
    const code = fs.readFileSync(path.join(here, name + ".cs"), "utf8");
    const reply = await call("civil3d_execute", { code, preview: true, expectedDrawing: identity, description: "Probe " + name });
    report[name] = { isError: reply.isError, error: reply.error, text: reply.text, data: reply.data, receipt: reply.receipt };
    console.log(name, reply.isError ? "ERROR " + (reply.error?.message ?? reply.text) : "ok");
    if (reply.isError) break;
  }
} catch (error) {
  report.stop = String(error?.message ?? error);
  console.log("STOP", report.stop);
  process.exitCode = 1;
} finally {
  await client.close().catch(() => {});
  fs.writeFileSync(path.join(options.out, "probe.json"), JSON.stringify(report, null, 2));
  console.log("Report: " + path.join(options.out, "probe.json"));
}
