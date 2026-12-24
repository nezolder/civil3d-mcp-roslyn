import { SKILLS_DIR, findSkill } from "./skillsTool.js";

/**
 * Names the reviewed recipes for what a script of the assistant's own just
 * did. Logs of daily work showed why this is needed: nine calls in ten carried
 * their own C#, most sessions never searched the catalogue, and hand-written
 * scripts failed several times as often as recipes. The search is easily
 * skipped; a line next to the result is not.
 *
 * It refuses nothing and says nothing about a call that ran a recipe.
 */
interface RecipeSign {
  recipe: string;
  /** The tool whose scripts it looks at: a write recipe is no help for a read. */
  tool: "civil3d_query" | "civil3d_execute";
  /** All of them must be in the script, outside comments and texts. */
  signs: readonly RegExp[];
}

const RECIPE_SIGNS: readonly RecipeSign[] = [
  { recipe: "rebuild_corridors", tool: "civil3d_execute", signs: [/\bCorridor\b/, /\.Rebuild\s*\(/] },
  { recipe: "set_corridor_region_targets", tool: "civil3d_execute", signs: [/\.TargetIds\s*=[^=]|\.SetTargets\s*\(/] },
  { recipe: "set_corridor_region_frequency", tool: "civil3d_execute", signs: [/\.(?:FrequencyAlong|AppliedAt|AppliedAdjacent)\w+\s*=[^=]/] },
  { recipe: "set_corridor_transitions", tool: "civil3d_execute", signs: [/\.(?:AddTransition|SetTransitions)\s*\(/] },
  {
    recipe: "edit_design_profile_pvis",
    tool: "civil3d_execute",
    signs: [/\bPVIs\b/, /\.AddPVI\s*\(|\bPVIs\s*\.\s*Remove(?:At)?\s*\(|\.Elevation\s*=[^=]/],
  },
  { recipe: "create_design_profile_from_pvis", tool: "civil3d_execute", signs: [/\bProfile\.CreateByLayout\b/] },
  { recipe: "create_sample_lines", tool: "civil3d_execute", signs: [/\bSampleLine\.Create\b/] },
  { recipe: "corridor_target_audit", tool: "civil3d_query", signs: [/\.GetTargets\s*\(/] },
  { recipe: "corridor_region_inventory", tool: "civil3d_query", signs: [/\.AdditionalStations\s*\(|\.AppliedAssemblySetting\b/] },
  { recipe: "corridor_transition_audit", tool: "civil3d_query", signs: [/\.getTransitions\s*\(/] },
  { recipe: "corridor_points_by_code", tool: "civil3d_query", signs: [/\bCorridorCodes\b/, /AppliedAssembl/] },
  { recipe: "superelevation_audit", tool: "civil3d_query", signs: [/Superelevation/] },
  { recipe: "assembly_inventory", tool: "civil3d_query", signs: [/\.GetSubassemblyIds\s*\(/] },
  { recipe: "selected_objects_summary", tool: "civil3d_query", signs: [/\.(?:SelectImplied|GetSelection)\s*\(/] },
  { recipe: "data_reference_audit", tool: "civil3d_query", signs: [/\.(?:IsReferenceStale|IsReferenceValid|GetReferenceInfo)\b/] },
  { recipe: "section_inventory", tool: "civil3d_query", signs: [/\.GetSampleLineIds\s*\(/] },
  { recipe: "corridor_surface_boundaries", tool: "civil3d_query", signs: [/\bCorridorSurface(?:Boundary|Mask)\b|\.GetExtentsBoundaries\s*\(/] },
  { recipe: "hatch_inventory", tool: "civil3d_query", signs: [/\bHatch\b/, /\.(?:Area|NumberOfLoops|GetLoopAt|PatternName)\b/] },
  { recipe: "saved_drawing_readback", tool: "civil3d_query", signs: [/\.ReadDwgFile\s*\(/] },
];

/** A long session loses what it was told at its start, so a recipe is named again after this time. */
const REPEAT_AFTER_MS = 2 * 60 * 60 * 1000;
const MAX_RECIPES_PER_REPLY = 3;
const MAX_DESCRIPTION = 160;

export interface RecipeHint {
  recipes: Array<{ skill: string; does: string }>;
  note: string;
}

/** The recipes named in the table, for the check against the catalogue. */
export const HINTED_RECIPES: readonly string[] = RECIPE_SIGNS.map((sign) => sign.recipe);

/** The script without comments and texts, where a word would say nothing about what it does. */
function codeOnly(source: string): string {
  return source.replace(
    /\/\/[^\r\n]*|\/\*[\s\S]*?\*\/|(?:\$@|@\$|@)"(?:[^"]|"")*"|\$?"(?:[^"\\\r\n]|\\.)*"|'(?:[^'\\\r\n]|\\.)+'/g,
    (match) => (match.startsWith("/") ? " " : '""')
  );
}

/** The recipes whose work the script does itself, in table order. */
export function recipesForScript(source: string, tool: RecipeSign["tool"]): string[] {
  const code = codeOnly(source);
  return RECIPE_SIGNS.filter((sign) => sign.tool === tool && sign.signs.every((pattern) => pattern.test(code))).map(
    (sign) => sign.recipe
  );
}

/** Remembers for one server process, which is one assistant session, what has been named. */
export function createRecipeHints(skillsDirectory = SKILLS_DIR, now: () => number = Date.now) {
  const named = new Map<string, number>();
  return (source: string, tool: RecipeSign["tool"]): RecipeHint | undefined => {
    const recipes: RecipeHint["recipes"] = [];
    for (const recipe of recipesForScript(source, tool)) {
      if (recipes.length >= MAX_RECIPES_PER_REPLY) break;
      const last = named.get(recipe);
      if (last !== undefined && now() - last < REPEAT_AFTER_MS) continue;
      const description = findSkill(recipe, skillsDirectory)?.metadata.description;
      if (!description) continue;
      named.set(recipe, now());
      recipes.push({
        skill: recipe,
        does: description.length > MAX_DESCRIPTION ? `${description.slice(0, MAX_DESCRIPTION - 3).trimEnd()}...` : description,
      });
    }
    return recipes.length > 0
      ? {
          recipes,
          note:
            "Reviewed recipes for this kind of work. Before the next such script look at the card " +
            "(civil3d_skills get, view card) and run it by name if it fits.",
        }
      : undefined;
  };
}

/** A text block {"recipeHint": {...}}, or nothing. */
export function recipeHintContentBlocks(hint: RecipeHint | undefined): Array<{ type: "text"; text: string }> {
  return hint ? [{ type: "text" as const, text: JSON.stringify({ recipeHint: hint }) }] : [];
}
