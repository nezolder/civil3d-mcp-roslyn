import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import type { McpServer } from "@modelcontextprotocol/server";
import { loadSkills } from "@modelcontextprotocol/server/ext/skills/node";
import { createLogger } from "./utils/logger.js";

const log = createLogger("MCP");
const __dirname = path.dirname(fileURLToPath(import.meta.url));

/**
 * Folder of the skills served through the MCP Skills extension
 * (io.modelcontextprotocol/skills): one folder per skill with a SKILL.md.
 * These are instructions for the assistant; the C# recipes of the
 * civil3d_skills catalogue live in `skills/`.
 */
export const MCP_SKILLS_DIR = path.resolve(__dirname, "..", "mcp-skills");

/** Something that can serve its skills on a server. */
export interface McpSkills {
  /** Names of the skills served, for the start-up log. */
  names: string[];
  attach(server: McpServer): void;
}

/**
 * Loads the skills once at start-up. A missing folder or a skill that does
 * not load never stops the server: the tools work without the skills, so the
 * problem is logged and the server starts without them.
 */
export async function loadMcpSkills(directory = MCP_SKILLS_DIR): Promise<McpSkills | undefined> {
  if (!fs.existsSync(directory)) {
    log.warn("No MCP skills folder; the server starts without skills", { directory });
    return undefined;
  }
  try {
    const catalog = await loadSkills(directory, {
      onWarning: (warning) => log.warn("MCP skill skipped or incomplete", { ...warning }),
    });
    return {
      names: catalog.entries.map((skill) => skill.frontmatter.name),
      attach: (server) => catalog.attach(server),
    };
  } catch (error) {
    log.warn("MCP skills could not be loaded; the server starts without them", {
      directory,
      error: error instanceof Error ? error.message : String(error),
    });
    return undefined;
  }
}
