import { toolHelp } from "./toolHelp.js";
import { McpServer } from "@modelcontextprotocol/server";
import { z } from "zod";
import { createHash } from "node:crypto";
import * as fs from "fs";
import * as path from "path";
import { createLogger } from "../utils/logger.js";
import { fileURLToPath } from "url";
import {
  ANSWER_IN_CIVIL3D,
  InstanceStatus,
  describeBlockingWindow,
  listInstances,
  withApplicationConnection,
} from "../utils/ConnectionManager.js";
import { SERVER_BUILD, SERVER_VERSION, UNKNOWN_COMMIT } from "../buildInfo.js";
import { Civil3dMcpError, createStructuredToolErrorResult } from "../errors/structuredError.js";
import { instanceIdSchema } from "./instanceSelection.js";
import { idempotencyKeySchema } from "../utils/writeStatus.js";
import { describeParameters, isRunnableByName, omitCodeTemplate, type SkillParameter } from "./skillBinding.js";
import { compactStatus, groupApiLookup } from "./compactReplies.js";
import { searchSkills } from "./skillSearch.js";
import { resultFilesEnabled } from "./resultFiles.js";
import { readResultPage } from "./resultPages.js";
import { GUIDE_POINTER, GUIDE_TOPICS, GUIDE_UNAVAILABLE_TEXT, type GuideTopic, usageGuideText } from "../usageGuide.js";

const log = createLogger("SkillsTool");

const __filename = fileURLToPath(import.meta.url);
const __dirname = path.dirname(__filename);
export const SKILLS_DIR = path.resolve(__dirname, "..", "..", "skills");
const DEFAULT_PAGE_LIMIT = 20;
const DEFAULT_SEARCH_LIMIT = 5;
const MAX_PAGE_LIMIT = 50;
const MAX_CURSOR_LENGTH = 256;
const CURSOR_VERSION = 2;

interface ApiLookupParameters extends Record<string, unknown> {
  query: string;
  assembly?: string;
  namespace?: string;
  limit?: number;
}

interface SkillsToolOptions {
  // Narrow test seam; production always uses the private apiLookup JSON-RPC method.
  apiLookup?: (parameters: ApiLookupParameters, instanceId?: string) => Promise<unknown>;
  // Internal fixture directory only; this is not a public MCP input.
  skillsDirectory?: string;
  // Narrow test seam; production asks the running Civil 3D instances for their health.
  listInstances?: typeof listInstances;
  // Recipe name -> URIs of the MCP skills (task guides) that name it.
  guides?: ReadonlyMap<string, string[]>;
  // Task guide (MCP skill) name -> its SKILL.md text, also served by action "guide".
  taskGuides?: ReadonlyMap<string, string>;
}

interface SkillMetadata {
  name: string;
  category: string;
  description: string;
  requires_write: boolean;
  aliases: string[];
  workflow_tags: string[];
  tested_civil_version: string | null;
  validation_summary: string | null;
  verify_after?: string;
  /** Why a run by name refuses preview, and what to use instead. */
  no_preview?: string;
  parameters: SkillParameter[];
}

export interface SkillFile {
  metadata: SkillMetadata;
  content: string;
  filePath: string;
}

type PaginatedAction = "list" | "search";

interface PaginationOptions {
  action: PaginatedAction;
  category?: string;
  requiresWrite?: boolean;
  query?: string;
  limit?: number;
  cursor?: string;
}

const cursorSchema = z
  .object({
    v: z.literal(CURSOR_VERSION),
    offset: z.number().int().min(0).max(Number.MAX_SAFE_INTEGER),
    f: z.string().length(16),
    c: z.string().length(16),
  })
  .strict();

// Keep only the last directory scan. Re-read all files, including the C#
// on an execution path. Equal mtime and length cannot establish equal code.
type ParsedFile = { raw: string; skill: SkillFile };
let previousScan = new Map<string, ParsedFile>();

/**
 * Parse a .skill.md file into metadata + content.
 * Format: YAML frontmatter between --- delimiters, then markdown body.
 */
function parseSkillFile(filePath: string, scan: Map<string, ParsedFile>): SkillFile | null {
  try {
    const raw = fs.readFileSync(filePath, "utf-8");
    const previous = previousScan.get(filePath);
    if (previous?.raw === raw) {
      scan.set(filePath, previous);
      return previous.skill;
    }
    const frontmatterMatch = raw.match(/^---\r?\n([\s\S]*?)\r?\n---\r?\n([\s\S]*)$/);

    if (!frontmatterMatch) {
      log.warn("Skill file missing frontmatter", { filePath });
      return null;
    }

    const yamlBlock = frontmatterMatch[1];
    const content = frontmatterMatch[2].trim();
    const write = extractYamlValue(yamlBlock, "requires_write") === "true";
    const verify = write ? extractDiscoveryString(yamlBlock, "verify_after", 160) : null;
    const noPreview = write ? extractDiscoveryString(yamlBlock, "no_preview", 200) : null;

    // Simple YAML parsing (no dependency needed for our format)
    const metadata: SkillMetadata = {
      name: extractYamlValue(yamlBlock, "name") ?? path.basename(filePath, ".skill.md"),
      category: extractYamlValue(yamlBlock, "category") ?? "general",
      description: extractYamlValue(yamlBlock, "description") ?? "",
      requires_write: write,
      aliases: extractDiscoveryStrings(yamlBlock, "aliases"),
      workflow_tags: extractDiscoveryStrings(yamlBlock, "workflow_tags"),
      tested_civil_version: extractDiscoveryString(yamlBlock, "tested_civil_version", 40),
      validation_summary: extractDiscoveryString(yamlBlock, "validation_summary", 280),
      ...(verify ? { verify_after: verify } : {}),
      ...(noPreview ? { no_preview: noPreview } : {}),
      parameters: extractYamlParameters(yamlBlock),
    };

    const skill = { metadata, content, filePath };
    scan.set(filePath, { raw, skill });
    return skill;
  } catch (error) {
    log.error("Error parsing skill file", { filePath, error: String(error) });
    return null;
  }
}

function extractYamlValue(yaml: string, key: string): string | undefined {
  const match = yaml.match(new RegExp(`^${key}:\\s*(.+)$`, "m"));
  return match ? match[1].trim() : undefined;
}

// Discovery fields use JSON-compatible inline YAML values. Missing or invalid
// fields stay unknown; they must never manufacture a validation claim.
function extractDiscoveryJson(yaml: string, key: string): unknown {
  const match = yaml.match(new RegExp(`^${key}:[ \\t]*(.*)$`, "m"));
  if (!match) return undefined;
  try {
    return JSON.parse(match[1]);
  } catch {
    log.warn("Invalid skill discovery field", { key });
    return undefined;
  }
}

function extractDiscoveryString(yaml: string, key: string, maxLength: number): string | null {
  const value = extractDiscoveryJson(yaml, key);
  if (typeof value !== "string" || /\p{Cc}/u.test(value)) return null;
  const text = value.trim();
  return text.length > 0 && text.length <= maxLength ? text : null;
}

function extractDiscoveryStrings(yaml: string, key: string): string[] {
  const value = extractDiscoveryJson(yaml, key);
  if (!Array.isArray(value) || value.length > 8 || value.some((item) =>
    typeof item !== "string" || item.trim().length === 0 || item.length > 100 || /\p{Cc}/u.test(item)
  )) return [];
  return [...new Set(value.map((item: string) => item.trim()))];
}

function discoverySummary(skill: SkillFile) {
  const metadata = skill.metadata;
  // Aliases are a search index and are available in get; keep pages compact.
  return {
    run_by_name: isRunnableByName(skill.content, metadata.parameters),
    workflow_tags: metadata.workflow_tags,
    tested_civil_version: metadata.tested_civil_version,
    validation_summary: metadata.validation_summary,
  };
}

/**
 * One line of a list or search page: enough to choose a skill. Tags, the
 * tested version, the validation summary and the parameters are on its card
 * (get with view "card"), or on the page with view "full".
 */
function compactSummary(skill: SkillFile) {
  const metadata = skill.metadata;
  return {
    name: metadata.name,
    category: metadata.category,
    description: metadata.description,
    requires_write: metadata.requires_write,
    run_by_name: isRunnableByName(skill.content, metadata.parameters),
  };
}

/**
 * The compact form of a skill: enough to run it by name, a fraction of the
 * full text. Types, defaults and row fields come from the template, so the
 * card states what a run by name accepts.
 */
function parameterCard(skill: SkillFile) {
  const metadata = skill.metadata;
  const runByName = isRunnableByName(skill.content, metadata.parameters);
  return {
    name: metadata.name,
    description: metadata.description,
    requires_write: metadata.requires_write,
    run_by_name: runByName,
    // What was proven, so the choice to run it rests on the card alone.
    tested_civil_version: metadata.tested_civil_version,
    validation_summary: metadata.validation_summary,
    ...(metadata.verify_after ? { verify_after: metadata.verify_after } : {}),
    ...(metadata.no_preview ? { no_preview: metadata.no_preview } : {}),
    parameters: describeParameters(skill.content, metadata.parameters),
    next: runByName
      ? `Pass skill and params to ${metadata.requires_write ? "civil3d_execute" : "civil3d_query"}. ` +
        "For scope and limits, get with includeCode=false."
      : "This skill does not run by name: read it with get and adapt its code.",
  };
}

function extractYamlParameters(yaml: string): SkillMetadata["parameters"] {
  const params: SkillMetadata["parameters"] = [];
  const paramSection = yaml.match(/parameters:\r?\n((?:\s+-[\s\S]*?)*)(?:\r?\n\w|$)/);
  if (!paramSection) return params;

  const paramBlocks = paramSection[1].split(/\r?\n\s+-\s+/).filter(Boolean);
  for (const block of paramBlocks) {
    const lines = (block.includes("- ") ? block.replace(/^\s*-\s*/, "") : block)
      .split(/\r?\n/)
      .map((line) => line.trimStart())
      .join("\n");
    const name = extractYamlValue(lines, "name");
    const type = extractYamlValue(lines, "type") ?? "string";
    const required = extractYamlValue(lines, "required") === "true";
    const description = extractYamlValue(lines, "description");
    if (name) {
      const param: SkillParameter = { name, type, required, description };
      if (extractYamlValue(lines, "accepts_station_key") === "true") param.accepts_station_key = true;
      params.push(param);
    }
  }

  return params;
}

/**
 * Recursively find all .skill.md files in the skills directory.
 */
function findSkillFiles(dir: string): string[] {
  if (!fs.existsSync(dir)) return [];

  const results: string[] = [];
  const entries = fs.readdirSync(dir, { withFileTypes: true });

  for (const entry of entries) {
    const fullPath = path.join(dir, entry.name);
    if (entry.isDirectory()) {
      results.push(...findSkillFiles(fullPath));
    } else if (entry.name.endsWith(".skill.md")) {
      results.push(fullPath);
    }
  }

  return results;
}

/** Find one skill by case-insensitive name. */
export function findSkill(name: string, skillsDirectory = SKILLS_DIR): SkillFile | undefined {
  const found = getSkills(undefined, skillsDirectory).find(
    (skill) => skill.metadata.name.toLowerCase() === name.toLowerCase()
  );
  // Keep the parsed record private even when a caller edits its copy.
  return found && structuredClone(found);
}

/**
 * Narrow the catalogue before scoring complete and partial matches.
 */
function getSkills(category?: string, skillsDirectory = SKILLS_DIR, requiresWrite?: boolean): SkillFile[] {
  const files = findSkillFiles(skillsDirectory);
  const scan = new Map<string, ParsedFile>();
  let skills = files.map(file => parseSkillFile(file, scan)).filter((s): s is SkillFile => s !== null);
  previousScan = scan;

  if (requiresWrite !== undefined) {
    skills = skills.filter(s => s.metadata.requires_write === requiresWrite);
  }
  if (category) {
    skills = skills.filter(
      (s) => s.metadata.category.toLowerCase() === category.toLowerCase()
    );
  }

  // Unique stable names define list order and the final search tie-break.
  return skills.sort((left, right) => {
    const leftKey = left.metadata.name.toLowerCase();
    const rightKey = right.metadata.name.toLowerCase();
    return leftKey < rightKey ? -1 : leftKey > rightKey ? 1 : 0;
  });
}

function normalizeCursorFilter(value: string | undefined): string | null {
  return value ? value.toLowerCase() : null;
}

// Cursors are page positions, never authorization. Bind them to the normalized
// filters and ordered metadata without round-tripping arbitrary query text.
function digest(value: unknown): string {
  return createHash("sha256").update(JSON.stringify(value)).digest("base64url").slice(0, 16);
}

function cursorKeys(options: PaginationOptions, sorted: SkillFile[]) {
  return {
    f: digest([options.action, normalizeCursorFilter(options.category),
      options.action === "search" ? normalizeCursorFilter(options.query) : null,
      ...(options.requiresWrite === undefined ? [] : [options.requiresWrite])]),
    c: digest(sorted.map((skill) => skill.metadata)),
  };
}

function decodeCursor(cursor: string, keys: ReturnType<typeof cursorKeys>): number {
  if (
    cursor.length === 0 ||
    cursor.length > MAX_CURSOR_LENGTH ||
    !/^[A-Za-z0-9_-]+$/.test(cursor)
  ) {
    throw new Error("Parameter 'cursor' is invalid.");
  }

  let payload: z.infer<typeof cursorSchema>;
  try {
    const decoded = Buffer.from(cursor, "base64url");
    if (decoded.toString("base64url") !== cursor) {
      throw new Error();
    }
    payload = cursorSchema.parse(JSON.parse(decoded.toString("utf8")));
  } catch {
    throw new Error("Parameter 'cursor' is invalid.");
  }

  if (payload.f !== keys.f) {
    throw new Error("Parameter 'cursor' does not match the current action and filters.");
  }
  if (payload.c !== keys.c) {
    throw new Error("The matching catalogue changed. Restart without 'cursor' to see current results.");
  }

  return payload.offset;
}

function getPageLimit(options: PaginationOptions): number {
  const limit = options.limit ?? (options.action === "search" ? DEFAULT_SEARCH_LIMIT : DEFAULT_PAGE_LIMIT);
  if (!Number.isInteger(limit) || limit < 1 || limit > MAX_PAGE_LIMIT) {
    throw new Error(
      `Parameter 'limit' must be an integer between 1 and ${MAX_PAGE_LIMIT}.`
    );
  }
  return limit;
}

function paginateSkills(sortedSkills: SkillFile[], options: PaginationOptions) {
  const limit = getPageLimit(options);
  const keys = cursorKeys(options, sortedSkills);
  const offset = options.cursor !== undefined ? decodeCursor(options.cursor, keys) : 0;

  if (options.cursor && offset >= sortedSkills.length) {
    throw new Error("Parameter 'cursor' is outside the filtered result set.");
  }

  const items = sortedSkills.slice(offset, offset + limit);
  const nextOffset = offset + items.length;
  const truncated = nextOffset < sortedSkills.length;

  return {
    items,
    total: sortedSkills.length,
    truncated,
    nextCursor: truncated
      ? Buffer.from(JSON.stringify({ v: CURSOR_VERSION, offset: nextOffset, ...keys })).toString("base64url")
      : null,
  };
}

const shortCommit = (commit: string) => (commit === UNKNOWN_COMMIT ? commit : commit.slice(0, 7));

/**
 * Which server is answering, from which folder, and which Civil 3D instances
 * it can reach with which plugin build. Reads health replies only.
 */
function buildStatus(instances: InstanceStatus[], skillsDirectory: string) {
  const skills = getSkills(undefined, skillsDirectory);
  const warnings: string[] = [];
  if (SERVER_BUILD.commit === UNKNOWN_COMMIT) {
    warnings.push("The MCP server does not know which commit it was built from.");
  } else if (SERVER_BUILD.dirty) {
    warnings.push("The MCP server was built from a folder with uncommitted changes.");
  }
  if (instances.length === 0) {
    warnings.push(
      "No running Civil 3D with the MCP plugin was found. A Civil 3D that is still starting is not listed either: " +
        "its start can wait for the user to answer whether to load the plugin (Load once)."
    );
  }
  for (const instance of instances) {
    const label = `Instance ${instance.instanceId} (process ${instance.processId ?? "unknown"})`;
    if (instance.blockingWindow) {
      warnings.push(`${label} ${describeBlockingWindow(instance.blockingWindow)}. ${ANSWER_IN_CIVIL3D}`);
    } else if (instance.notResponding && !instance.operationInProgress) {
      warnings.push(`${label} has not reacted for some seconds: it is computing or hung.`);
    }
    if (!instance.pluginBuild) {
      warnings.push(`${label} runs an older plugin that does not report its build; update the plugin.`);
    } else if (instance.buildMatchesServer === false) {
      warnings.push(
        `${label} runs a plugin built from ${shortCommit(instance.pluginBuild.commit)}, ` +
          `the MCP server from ${shortCommit(SERVER_BUILD.commit)}; update the older side.`
      );
    } else if (instance.pluginBuild.dirty) {
      warnings.push(`${label} runs a plugin built from a folder with uncommitted changes.`);
    }
    if (instance.authorized === false) {
      warnings.push(
        `${label} did not accept this server's session token, so calls to it are refused ` +
          "(CIVIL3D.UNAUTHORIZED). The server and the plugin are of different versions or read " +
          "different endpoint folders (CIVIL3D_MCP_ENDPOINT_DIR)."
      );
    } else if (instance.tokenRequired === false) {
      warnings.push(
        `${label} runs requests without a session token (CIVIL3D_MCP_REQUIRE_TOKEN=0 in Civil 3D).`
      );
    }
  }
  return {
    server: {
      name: "civil3d-mcp",
      version: SERVER_VERSION,
      commit: SERVER_BUILD.commit,
      dirty: SERVER_BUILD.dirty,
      builtAtUtc: SERVER_BUILD.builtAtUtc,
      skillsDirectory,
      skillCount: skills.length,
      runByNameCount: skills.filter((skill) =>
        isRunnableByName(skill.content, skill.metadata.parameters)
      ).length,
      resultFiles: resultFilesEnabled(),
    },
    instances,
    warnings,
    guide: GUIDE_POINTER,
  };
}

export function registerSkillsTool(server: McpServer, options: SkillsToolOptions = {}) {
  const skillsDirectory = options.skillsDirectory ?? SKILLS_DIR;
  // Only recipes that a guide names carry the field, so other replies keep their size.
  const guidesFor = (name: string) => {
    const guides = options.guides?.get(name);
    return guides && guides.length > 0 ? { guides } : {};
  };
  // Task guides are read with action "guide" too, since not every client reads MCP resources.
  const usageTopics: readonly string[] = GUIDE_TOPICS;
  const taskGuideNames = [...(options.taskGuides?.keys() ?? [])].filter((name) => !usageTopics.includes(name));
  const topics = [...GUIDE_TOPICS, ...taskGuideNames] as [string, ...string[]];
  const readInstances = options.listInstances ?? listInstances;
  const apiLookup = options.apiLookup ?? ((parameters: ApiLookupParameters, instanceId?: string) =>
    withApplicationConnection(
      (client) => client.sendCommand("apiLookup", parameters),
      { instanceId }
    )
  );

  server.registerTool(
    "civil3d_skills",
    {
      description: toolHelp(
        "Civil 3D recipes, status and API. Use 'status' for active drawings and running operations, 'result' for snapshot rows, " +
        "'guide' to read how to work with this server, 'api_lookup' for already-loaded Civil 3D host assemblies. " +
        "Search English or Hungarian terms. Check partial and requires_write. Use get and view='card' for inputs " +
        "or run known recipes directly via civil3d_query or civil3d_execute.",
        "Status needs no drawing command. Search ranks names and aliases first. Cards include defaults, row fields " +
        "and validation_summary. Guides link to task resources also available through action 'guide' and topic. " +
        "Use get with includeCode=false for notes or full code to adapt a template."
      ),
    inputSchema: {
      action: z.enum(["list", "search", "get", "api_lookup", "status", "guide", "result"]),
      topic: z.enum(topics).optional().describe("Guide topic or task guide name. Omit for core instructions."),
      category: z.string().optional().describe("Recipe category filter."),
      requiresWrite: z.boolean().optional().describe("Filter list/search by requires_write."),
      query: z.string().optional().describe("Terms for search or api_lookup."),
      skillName: z.string().optional().describe("Recipe name for get."),
      includeCode: z.boolean().optional().describe("For get, false returns notes without code."),
      view: z.enum(["card", "full"]).optional().describe(
        "card gives parameters for get or the first search result. Defaults to full for get, compact elsewhere."
      ),
      assembly: z.string().optional().describe("Loaded assembly for api_lookup."),
      namespace: z.string().optional().describe("Namespace prefix for api_lookup."),
      instanceId: instanceIdSchema,
      idempotencyKey: idempotencyKeySchema.describe("For status with the original instanceId. Inspect one write without replay."),
      resultRef: z.string().optional().describe("For result, from SaveTable or fullResult. Reads a snapshot without running Civil."),
      slice: z.record(z.string(), z.unknown()).optional().describe("For result: collection, offset, select[], where with values or min/max. compareTo for road_section archives. See guide results."),
      limit: z
        .number()
        .optional()
        .describe(
          `Page size 1-${MAX_PAGE_LIMIT} (result 1-200). Default ${DEFAULT_SEARCH_LIMIT} for search, ${DEFAULT_PAGE_LIMIT} otherwise.`
        ),
      cursor: z
        .string()
        .optional()
        .describe("nextCursor with unchanged list/search filters."),
    },
    annotations: { title: "Civil 3D skills and API lookup", readOnlyHint: true, openWorldHint: false },
    },
    async (args, ctx) => {
      try {
        switch (args.action) {
          case "list": {
            const page = paginateSkills(getSkills(args.category, skillsDirectory, args.requiresWrite), {
              action: "list",
              category: args.category,
              requiresWrite: args.requiresWrite,
              limit: args.limit,
              cursor: args.cursor,
            });
            const summary = page.items.map((s) =>
              args.view === "full"
                ? {
                    name: s.metadata.name,
                    category: s.metadata.category,
                    description: s.metadata.description,
                    requires_write: s.metadata.requires_write,
                    parameters: s.metadata.parameters.map((p) => p.name),
                    ...discoverySummary(s),
                    ...guidesFor(s.metadata.name),
                  }
                : { ...compactSummary(s), ...guidesFor(s.metadata.name) }
            );

            return {
              content: [
                {
                  type: "text" as const,
                  text: JSON.stringify(
                    {
                      count: summary.length,
                      skills: summary,
                      total: page.total,
                      returned: summary.length,
                      truncated: page.truncated,
                      nextCursor: page.nextCursor,
                    }),
                },
              ],
            };
          }

          case "search": {
            if (!args.query) {
              return {
                content: [{ type: "text" as const, text: "Parameter 'query' is required for search." }],
                isError: true,
              };
            }

            const found = searchSkills(
              getSkills(args.category, skillsDirectory, args.requiresWrite),
              args.query
            );
            const page = paginateSkills(found.skills, {
              action: "search",
              category: args.category,
              requiresWrite: args.requiresWrite,
              query: args.query,
              limit: args.limit,
              cursor: args.cursor,
            });
            const results = page.items.map((s, index) => {
              const matched = found.partial?.matches.get(s);
              const details = {
                ...guidesFor(s.metadata.name),
                ...(matched !== found.partial?.matchedWords ? { matchedWords: matched } : {}),
              };
              if (args.view === "card" && index === 0) {
                return { ...parameterCard(s), category: s.metadata.category, ...details };
              }
              return args.view === "full"
                ? {
                    name: s.metadata.name,
                    category: s.metadata.category,
                    description: s.metadata.description,
                    requires_write: s.metadata.requires_write,
                    ...discoverySummary(s),
                    ...details,
                  }
                : { ...compactSummary(s), ...details };
            });

            return {
              content: [
                {
                  type: "text" as const,
                  text: JSON.stringify(
                    {
                      count: results.length,
                      results,
                      total: page.total,
                      returned: results.length,
                      truncated: page.truncated,
                      nextCursor: page.nextCursor,
                      ...(found.partial
                        ? {
                            partial: true,
                            matchedWords: found.partial.matchedWords,
                            queryWords: found.partial.queryWords,
                          }
                        : {}),
                    }),
                },
              ],
            };
          }

          case "get": {
            if (!args.skillName) {
              return {
                content: [{ type: "text" as const, text: "Parameter 'skillName' is required for get." }],
                isError: true,
              };
            }

            const allSkills = getSkills(undefined, skillsDirectory);
            const skill = allSkills.find(
              (s) => s.metadata.name.toLowerCase() === args.skillName!.toLowerCase()
            );

            if (!skill) {
              const available = allSkills.map((s) => s.metadata.name).join(", ");
              return {
                content: [
                  {
                    type: "text" as const,
                    text: `Skill '${args.skillName}' not found. Available: ${available}`,
                  },
                ],
                isError: true,
              };
            }

            if (args.view === "card") {
              return {
                content: [
                  { type: "text" as const, text: JSON.stringify({ ...parameterCard(skill), ...guidesFor(skill.metadata.name) }) },
                ],
              };
            }

            return {
              content: [
                {
                  type: "text" as const,
                  text: JSON.stringify(
                    {
                      ...skill.metadata,
                      run_by_name: isRunnableByName(skill.content, skill.metadata.parameters),
                      ...guidesFor(skill.metadata.name),
                      content: args.includeCode === false ? omitCodeTemplate(skill.content) : skill.content,
                    }),
                },
              ],
            };
          }

          case "api_lookup": {
            if (!args.query) {
              return createStructuredToolErrorResult(
                new Civil3dMcpError(
                  "CIVIL3D.INVALID_INPUT",
                  "Parameter 'query' is required for api_lookup.",
                  "validation",
                  "node",
                  "not_started"
                ),
                "API lookup failed: "
              );
            }

            const result = await apiLookup(
              {
                query: args.query,
                assembly: args.assembly,
                namespace: args.namespace,
                limit: args.limit,
              },
              args.instanceId
            );
            return {
              content: [
                { type: "text" as const, text: JSON.stringify(args.view === "full" ? result : groupApiLookup(result)) },
              ],
            };
          }

          case "status": {
            if (args.idempotencyKey && !args.instanceId) {
              throw new Civil3dMcpError("CIVIL3D.INVALID_INPUT", "Use the original instanceId with idempotencyKey.",
                "validation", "node", "not_started");
            }
            const lookup = args.idempotencyKey && args.instanceId
              ? { instanceId: args.instanceId.toLowerCase(), idempotencyKey: args.idempotencyKey }
              : undefined;
            const status = buildStatus(await readInstances(lookup), skillsDirectory);
            return {
              content: [
                {
                  type: "text" as const,
                  text: JSON.stringify(args.view === "full" ? status : compactStatus(status)),
                },
              ],
            };
          }

          case "result": {
            const page = await readResultPage(args, ctx.mcpReq.signal);
            return { content: [{ type: "text" as const, text: JSON.stringify(page) }] };
          }

          case "guide": {
            // Plain markdown, not JSON: the text is meant to be read as it is.
            const taskGuide = args.topic === undefined ? undefined : options.taskGuides?.get(args.topic);
            if (taskGuide !== undefined) {
              return { content: [{ type: "text" as const, text: taskGuide }] };
            }
            const text = usageGuideText(args.topic as GuideTopic | undefined);
            return text === null
              ? { content: [{ type: "text" as const, text: GUIDE_UNAVAILABLE_TEXT }], isError: true }
              : { content: [{ type: "text" as const, text }] };
          }
        }
      } catch (error) {
        const message = error instanceof Error ? error.message : String(error);
        log.error("Skills operation failed", { error: message });
        if (args.action === "api_lookup") {
          return createStructuredToolErrorResult(error, "API lookup failed: ");
        }
        if (args.action === "status") {
          return createStructuredToolErrorResult(error, "Status failed: ");
        }
        if (args.action === "result") {
          return createStructuredToolErrorResult(error, "Result page failed: ");
        }
        return {
          content: [{ type: "text" as const, text: `Skills error: ${message}` }],
          isError: true,
        };
      }
    }
  );
}
