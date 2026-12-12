/**
 * Result files: a long table that a script hands to SaveTable, and a result
 * too large for the reply, are written to a file in the plugin's result folder
 * (%LOCALAPPDATA%\Civil3dMcpRoslyn\results) on the Civil 3D computer, and the
 * reply carries a summary, the path and an optional reference for snapshot
 * pages. CIVIL3D_MCP_RESULT_FILES=off keeps everything in the reply.
 */

/** Plugin ability behind SaveTable and the full-result file. */
export const RESULT_FILES_FEATURE = "resultFiles";

const OFF_VALUES = new Set(["off", "0", "false", "no"]);

/** On unless CIVIL3D_MCP_RESULT_FILES says off (also 0, false, no). */
export function resultFilesEnabled(env: NodeJS.ProcessEnv = process.env): boolean {
  const value = env.CIVIL3D_MCP_RESULT_FILES?.trim().toLowerCase();
  return !(value !== undefined && OFF_VALUES.has(value));
}

/** A script that calls SaveTable needs a plugin that has it. */
export function usesSaveTable(code: string): boolean {
  return /\bSaveTable\s*\(/.test(code);
}

/**
 * The script rule that makes a short reply the easy way. Only stated when the
 * files are on: a client that cannot read them gets today's rules alone.
 */
export const RESULT_FILES_RULE =
  "SaveTable(name, rows) returns a summary and a JSONL path on the Civil 3D machine. " +
  "Use civil3d_skills action 'result' with resultRef for details.";
