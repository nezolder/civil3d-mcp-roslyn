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
  /** For each recipe a skill names, the resource URIs of those skills. */
  guides: ReadonlyMap<string, string[]>;
  /** The SKILL.md text of each skill, by name, for clients that cannot read resources. */
  texts: ReadonlyMap<string, string>;
  attach(server: McpServer): void;
}

/** The resource URI under which the extension serves a skill's instructions. */
export function skillUri(name: string): string {
  return `skill://${name}/SKILL.md`;
}

/**
 * Recipe names a skill text mentions: written in backticks, lower case with
 * underscores (`corridor_summary`) or as an explicit `skill: "corridor_summary"`
 * parameter. Tool names are left out.
 */
export function recipeNamesIn(text: string): string[] {
  const tools = new Set(["civil3d_query", "civil3d_execute", "civil3d_skills"]);
  const names = [...text.matchAll(/`(?:skill:\s*("))?([a-z0-9]+(?:_[a-z0-9]+)+)\1`/g)]
    .map((match) => match[2]);
  return [...new Set(names)].filter((name) => !tools.has(name));
}

/** The SKILL.md text of each skill; a skill whose file cannot be read is left out. */
function textsOf(directory: string, names: string[]): Map<string, string> {
  const texts = new Map<string, string>();
  for (const name of names) {
    try {
      texts.set(name, fs.readFileSync(path.join(directory, name, "SKILL.md"), "utf8"));
    } catch (error) {
      log.warn("MCP skill text could not be read", {
        name,
        error: error instanceof Error ? error.message : String(error),
      });
    }
  }
  return texts;
}

/**
 * Clients do not show the skills by themselves yet, so the catalogue points
 * to them: a recipe named in a skill carries that skill's URI.
 */
function guidesOf(texts: ReadonlyMap<string, string>): Map<string, string[]> {
  const guides = new Map<string, string[]>();
  for (const [name, text] of texts) {
    for (const recipe of recipeNamesIn(text)) {
      guides.set(recipe, [...(guides.get(recipe) ?? []), skillUri(name)]);
    }
  }
  return guides;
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
    const names = catalog.entries.map((skill) => skill.frontmatter.name);
    const texts = textsOf(directory, names);
    return {
      names,
      guides: guidesOf(texts),
      texts,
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
