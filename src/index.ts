import { McpServer } from "@modelcontextprotocol/server";
import { serveStdio } from "@modelcontextprotocol/server/stdio";
import { registerTools } from "./tools/register.js";
import { createLogger } from "./utils/logger.js";
import { SERVER_BUILD, serverVersionLabel } from "./buildInfo.js";
import { usageInstructions } from "./usageGuide.js";
import { loadMcpSkills, type McpSkills } from "./mcpSkills.js";

const log = createLogger("MCP");

/** One server for one connection; the same definition serves old and new clients. */
async function createServer(skills: McpSkills | undefined) {
  const server = new McpServer(
    {
      name: "civil3d-mcp",
      // The commit the server was built from follows the version, e.g. 1.0.0+abc1234.
      version: serverVersionLabel(),
    },
    // The working order (docs/USAGE.md). Not every client shows server
    // instructions, so the tool descriptions point to the guide as well.
    { instructions: usageInstructions() }
  );
  await registerTools(server, { guides: skills?.guides, taskGuides: skills?.texts });
  skills?.attach(server);
  return server;
}

async function main() {
  const skills = await loadMcpSkills();

  // serveStdio answers both a client of the 2025 protocol (initialize) and
  // one of the 2026-07-28 revision (server/discover) from this one process.
  serveStdio(() => createServer(skills), {
    onerror: (error) => log.error("MCP connection error", { error: String(error) }),
  });
  log.info("Civil 3D MCP Server started", {
    commit: SERVER_BUILD.commit,
    builtAtUtc: SERVER_BUILD.builtAtUtc,
    mcpSkills: skills?.names ?? [],
  });
}

main().catch((error) => {
  log.error("Error starting Civil 3D MCP Server", { error: String(error) });
  process.exit(1);
});
