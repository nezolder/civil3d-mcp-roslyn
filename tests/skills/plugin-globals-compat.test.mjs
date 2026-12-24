// Recipes are sent to whatever plugin is installed. A global that only newer
// plugins have makes a recipe fail to compile on older ones, so a recipe may
// use one only where the server checks the plugin first.
import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import test from "node:test";
import { resolveScript } from "../../build/tools/scriptSource.js";

const skillsRoot = path.resolve("skills");

function recipeFiles(dir) {
  return fs.readdirSync(dir, { withFileTypes: true }).flatMap((entry) => {
    const full = path.join(dir, entry.name);
    if (entry.isDirectory()) return recipeFiles(full);
    return entry.name.endsWith(".skill.md") ? [full] : [];
  });
}

function codeWithoutComments(text) {
  const match = /```csharp\r?\n([\s\S]*?)```/.exec(text);
  if (!match) return "";
  return match[1]
    .split(/\r?\n/)
    .map((line) => line.replace(/\/\/.*$/, ""))
    .join("\n");
}

const recipes = recipeFiles(skillsRoot).map((file) => {
  const text = fs.readFileSync(file, "utf8");
  return {
    name: path.basename(file, ".skill.md"),
    write: /^requires_write:\s*true\s*$/m.test(text),
    code: codeWithoutComments(text),
  };
});

test("recipes are found", () => {
  assert.ok(recipes.length > 40, `only ${recipes.length} recipes found`);
});

test("catalogue write refusals use the explicit marker and reads never depend on it", () => {
  for (const { name, code, write } of recipes) {
    if (write) assert.doesNotMatch(code, /\bsuccess\s*=\s*false\b/, name);
    else assert.doesNotMatch(code, /\bRejectWrite\s*\(/, name);
  }
});

test("a catalogue query using DrawingFile requires the feature even for an active drawing", () => {
  const using = recipes.filter((recipe) => /\bDrawingFile\b/.test(recipe.code));
  assert.ok(using.length > 0);
  for (const { name } of using) {
    const params = {
      as_built_check: { designSurfaceHandle: "AC" },
      change_impact: { sourceHandles: ["AC"] },
      compare_with_template: { templatePath: "C:\\template.dwt" },
      compare_profile_to_surface: { profileHandle: "AC", surfaceHandle: "AD" },
      corridor_elevation_check: { corridorHandle: "AC", regionGuid: "12345678-2222-3333-4444-123456789012", regionSlot: 0, edgeCode: "Edge" },
      corridor_offset_check: { corridorHandle: "AC", regionGuid: "12345678-2222-3333-4444-123456789012", regionSlot: 0 },
      corridor_region_inventory: {},
      corridor_summary: {},
      export_alignment_axis: { alignmentName: "Axis" },
      export_landxml: { outputPath: "C:\\road.xml" },
      profile_design_check: { profileHandle: "AC" },
      road_locator: { x: 100, y: 200, radius: 5 },
      road_samples: { alignmentHandle: "AC" },
      superelevation_audit: { alignmentHandle: "AC" },
    }[name] ?? { corridorHandle: "AC" };
    const script = resolveScript({ skill: name, params }, "civil3d_query");
    assert.ok(script.recipeFeatures.includes("drawingFile"), name);
  }
});

test("write recipes resolve styles by project input, never a fixed name or numeric slot", () => {
  for (const { name, code, write } of recipes) {
    if (!write) continue;
    assert.doesNotMatch(code, /\.Styles(?:\.\w+)+\[\s*(?:"|\d)/, name);
    for (const key of code.matchAll(/\.Styles(?:\.\w+)+\[([a-zA-Z]+)\]/g)) {
      const match = code.match(new RegExp("^var " + key[1] + ' = "([^"]*)";', "m"));
      if (match) assert.match(match[1], /^(?:[A-Z_]+_NAME)?$/, name + " " + key[1]);
    }
  }
});

test("only write recipes ask for a drawing switch", () => {
  // civil3d_execute checks the drawingSwitch ability when the code asks for a
  // switch; civil3d_query has no such check, and a read cannot switch.
  const using = recipes.filter((recipe) => /\bActivateDrawingAfterCall\b/.test(recipe.code));
  assert.deepEqual(using.map((recipe) => recipe.name), ["switch_drawing"]);
  assert.ok(using.every((recipe) => recipe.write));
});
