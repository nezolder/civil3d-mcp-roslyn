import { z } from "zod";
import { Civil3dMcpError } from "../errors/structuredError.js";
import { SkillBindingError, bindSkillCode, extractCodeTemplate } from "./skillBinding.js";
import { SKILLS_DIR, findSkill } from "./skillsTool.js";

export interface ScriptSourceOptions {
  // Internal fixture directory only; this is not a public MCP input.
  skillsDirectory?: string;
}

export const skillNameSchema = z
  .string()
  .optional()
  .describe(
    "Recipe with run_by_name=true. Mutually exclusive with code."
  );

export const skillParamsSchema = z
  .record(z.string(), z.unknown())
  .optional()
  .describe(
    "Named recipe inputs per card. Rows accept objects or positional arrays."
  );

interface ScriptSourceArgs {
  code?: string;
  skill?: string;
  params?: Record<string, unknown>;
  preview?: boolean;
}

export interface ResolvedScript {
  code: string;
  /** Check plugin helpers before binding. Parameter strings are data. */
  source: string;
  recipeFeatures: string[];
}

/** Free C# stays under the caller's control. Only catalogue code requires the Road global. */
export function resolveScript(
  args: ScriptSourceArgs,
  tool: "civil3d_query" | "civil3d_execute",
  options: ScriptSourceOptions = {}
): ResolvedScript {
  if (args.skill === undefined) {
    if (args.params !== undefined) throw invalidInput("Parameter 'params' is only valid together with 'skill'.");
    if (args.code === undefined) throw invalidInput("Provide either 'code' or 'skill'.");
    return { code: args.code, source: args.code, recipeFeatures: [] };
  }
  if (args.code !== undefined) throw invalidInput("Provide either 'code' or 'skill', not both.");

  const skill = findSkill(args.skill, options.skillsDirectory ?? SKILLS_DIR);
  if (!skill) throw invalidInput(`Skill '${args.skill}' not found. Use civil3d_skills search to find one.`);
  if (tool === "civil3d_query" && skill.metadata.requires_write) {
    throw invalidInput(`Skill '${skill.metadata.name}' writes to the drawing; run it with civil3d_execute.`);
  }
  if (args.preview === true && skill.metadata.no_preview) {
    throw invalidInput(`Skill '${skill.metadata.name}' cannot be previewed. ${skill.metadata.no_preview}`);
  }

  try {
    const code = bindSkillCode(skill.metadata.name, skill.content, skill.metadata.parameters, args.params);
    const source = extractCodeTemplate(skill.content)!;
    const recipeFeatures = [
      ...(/\bRoad\s*\./.test(source) ? ["roadMath"] : []),
      // Catalog and point-pair views compile the entire recipe, including
      // the built inventory or the link-only measurement branch.
      ...(/\bRoad\s*\.\s*Codes\s*\(|\.\s*(?:CodedLink|MeasureLink)\s*\(/.test(source) ? ["corridorCodes"] : []),
      ...(/\bDrawingFile\b/.test(source) ? ["drawingFile"] : []),
      // The public ResultFilesEnabled global and the compact SaveTable overload
      // arrived together. Roslyn resolves both even when the archive branch is off.
      ...(/\bResultFilesEnabled\b|\bSaveTable\s*\([^;]*\bcompact\s*:/.test(source) ? ["compactTables"] : []),
    ];
    return { code, source, recipeFeatures };
  } catch (error) {
    if (error instanceof SkillBindingError) throw invalidInput(error.message);
    throw error;
  }
}

/** Text-only callers, including offline measurements, need no feature metadata. */
export function resolveScriptCode(...args: Parameters<typeof resolveScript>): string {
  return resolveScript(...args).code;
}

function invalidInput(message: string): Civil3dMcpError {
  return new Civil3dMcpError("CIVIL3D.INVALID_INPUT", message, "validation", "node", "not_started");
}
