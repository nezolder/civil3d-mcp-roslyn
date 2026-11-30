#!/usr/bin/env node
// Starts the built MCP server (build/index.js) from a real Codex CLI and makes real calls through it:
// what Codex gets from this server after an SDK or protocol change.
//
//   node scripts/check-codex-server.mjs --codex-js <node_modules/@openai/codex/bin/codex.js>
//
// Codex runs in a throw-away home with a local stand-in model that makes one call per run:
//   1. civil3d_skills (a catalogue search) must return recipes;
//   2. list_mcp_resources must name every skill of mcp-skills/ as skill://<name>/SKILL.md.
// No Civil 3D is needed and none is contacted: the catalogue search answers from the server's own files.
// The real Codex setup of this computer is never read or changed.

import { spawn } from "node:child_process";
import { existsSync, mkdirSync, mkdtempSync, readdirSync, rmSync, writeFileSync } from "node:fs";
import { createServer } from "node:http";
import { tmpdir } from "node:os";
import { dirname, join, resolve } from "node:path";
import { fileURLToPath } from "node:url";
import { SERVER_NAME } from "./package-connector.mjs";

const repoRoot = resolve(dirname(fileURLToPath(import.meta.url)), "..");
const entry = join(repoRoot, "build", "index.js");

function parseArgs(argv) {
  const at = argv.indexOf("--codex-js");
  const codexJs = at >= 0 && argv[at + 1] ? resolve(argv[at + 1]) : null;
  if (argv.length !== 2 || !codexJs || !existsSync(codexJs)) {
    throw new Error("--codex-js must name the bin/codex.js of an installed @openai/codex");
  }
  return { codexJs };
}

// A stand-in Responses API: the first request of a turn gets the one call asked for, the request that
// carries the call's output gets a closing message.
function startModel() {
  const state = { call: null, output: null };
  const server = createServer((req, res) => {
    let body = "";
    req.on("data", (chunk) => { body += chunk; });
    req.on("end", () => {
      const input = JSON.parse(body || "{}").input ?? [];
      const output = input.find((item) => item?.type === "function_call_output");
      const event = (type, extra) => `event: ${type}\ndata: ${JSON.stringify({ type, ...extra })}\n\n`;
      let text = event("response.created", { response: { id: "r" } });
      if (output) {
        state.output = JSON.stringify(output.output);
        text += event("response.output_item.done", { item: { type: "message", role: "assistant", id: "m", content: [{ type: "output_text", text: "done" }] } });
      } else {
        text += event("response.output_item.done", { item: { type: "function_call", id: "f", call_id: "c", ...state.call } });
      }
      text += event("response.completed", { response: { id: "r", usage: { input_tokens: 1, output_tokens: 1, total_tokens: 2 } } });
      res.writeHead(200, { "Content-Type": "text/event-stream" });
      res.end(text);
    });
  });
  return new Promise((done) => server.listen(0, "127.0.0.1", () => done({ server, state, port: server.address().port })));
}

function run(command, args, options) {
  return new Promise((done) => {
    const child = spawn(command, args, { ...options, stdio: ["ignore", "pipe", "pipe"] });
    let out = "";
    child.stdout.on("data", (chunk) => { out += chunk; });
    child.stderr.on("data", (chunk) => { out += chunk; });
    const timer = setTimeout(() => child.kill(), 120000);
    child.on("close", (status) => { clearTimeout(timer); done({ status, out }); });
  });
}

async function main() {
  const { codexJs } = parseArgs(process.argv.slice(2));
  if (!existsSync(entry)) throw new Error("build/index.js is missing. Run 'npm run build' first.");
  const skills = readdirSync(join(repoRoot, "mcp-skills"), { withFileTypes: true })
    .filter((item) => item.isDirectory())
    .map((item) => item.name);

  const work = mkdtempSync(join(tmpdir(), "codex-server-check-"));
  const model = await startModel();
  try {
    const home = join(work, "home");
    const codexHome = join(home, ".codex");
    mkdirSync(codexHome, { recursive: true });
    // TOML basic strings take the same escapes as JSON strings for these values.
    writeFileSync(join(codexHome, "config.toml"), [
      `[mcp_servers.${SERVER_NAME}]`,
      `command = ${JSON.stringify(process.execPath)}`,
      `args = [${JSON.stringify(entry)}]`,
      "startup_timeout_sec = 30",
      `[mcp_servers.${SERVER_NAME}.env]`,
      'LOG_LEVEL = "error"',
      `[mcp_servers.${SERVER_NAME}.tools.civil3d_skills]`,
      'approval_mode = "approve"',
      "",
    ].join("\n"));
    const env = { ...process.env, HOME: home, USERPROFILE: home, CODEX_HOME: codexHome };
    const provider = `{ name = "stand-in", base_url = "http://127.0.0.1:${model.port}/v1", wire_api = "responses" }`;
    const exec = async (call) => {
      model.state.call = call;
      model.state.output = null;
      const result = await run(process.execPath, [codexJs, "exec", "--skip-git-repo-check",
        "-c", 'model="stand-in"', "-c", 'model_provider="stand-in"', "-c", `model_providers.stand-in=${provider}`,
        "-c", 'approval_policy="never"', `call ${call.name}`], { cwd: work, env });
      return { ...result, output: model.state.output ?? "" };
    };

    const problems = [];
    const search = await exec({
      name: "civil3d_skills",
      namespace: `mcp__${SERVER_NAME}`,
      arguments: JSON.stringify({ action: "search", query: "corridor summary" }),
    });
    if (search.status !== 0 || !search.output.includes("corridor_summary")) {
      problems.push(`civil3d_skills search did not return recipes (exit ${search.status}); output: ${search.output.slice(0, 400) || "none"}\n${search.out.slice(-1500)}`);
    }
    const resources = await exec({ name: "list_mcp_resources", arguments: "{}" });
    for (const skill of skills) {
      if (!resources.output.includes(`skill://${skill}/SKILL.md`)) {
        problems.push(`list_mcp_resources does not name skill://${skill}/SKILL.md (exit ${resources.status}); output: ${resources.output.slice(0, 400) || "none"}`);
      }
    }
    if (problems.length) throw new Error(`Codex server check failed:\n  ${problems.join("\n  ")}`);
    console.log(`Codex server check passed: ${SERVER_NAME} started from build/index.js, civil3d_skills answers, ` +
      `${skills.length} skill(s) listed as resources (${skills.join(", ")})`);
  } finally {
    model.server.close();
    rmSync(work, { recursive: true, force: true });
  }
}

main().catch((error) => {
  console.error(error.message);
  process.exit(1);
});
