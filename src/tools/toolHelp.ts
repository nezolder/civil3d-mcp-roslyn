/**
 * Keep examples out of every model turn unless a client asks for them.
 * The schema, guide, tool behavior and safety checks are identical in both modes.
 */
export function toolHelp(summary: string, examples: string): string {
  return process.env.CIVIL3D_MCP_TOOL_DETAILS?.trim().toLowerCase() === "full"
    ? summary + " " + examples
    : summary;
}
