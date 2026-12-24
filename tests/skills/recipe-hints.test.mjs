import assert from "node:assert/strict";
import net from "node:net";
import test from "node:test";
import { Client } from "@modelcontextprotocol/client";
import { InMemoryTransport, McpServer } from "@modelcontextprotocol/server";
import { HINTED_RECIPES, createRecipeHints, recipesForScript } from "../../build/tools/recipeHints.js";
import { findSkill } from "../../build/tools/skillsTool.js";
import { isRunnableByName } from "../../build/tools/skillBinding.js";

const READ_SCRIPTS = {
  corridor_target_audit: "foreach (SubassemblyTargetInfo t in region.GetTargets()) n += t.TargetIds.Count;",
  corridor_region_inventory: "return region.AdditionalStations();",
  corridor_transition_audit: "return baseline.getTransitions().Count;",
  corridor_points_by_code: "foreach (AppliedAssembly a in region.AppliedAssemblies) foreach (CalculatedPoint p in a.Points) if (p.CorridorCodes.Contains(code)) n++;",
  superelevation_audit: "return alignment.SuperelevationCurves.Count;",
  assembly_inventory: "foreach (AssemblyGroup g in assembly.Groups) n += g.GetSubassemblyIds().Count;",
  selected_objects_summary: "return Editor.SelectImplied().Status;",
  data_reference_audit: "return surface.IsReferenceStale;",
  section_inventory: "return group.GetSampleLineIds().Count;",
  corridor_surface_boundaries: "foreach (CorridorSurfaceBoundary b in surface.Boundaries) n += b.GetExtentsBoundaries().Length;",
  hatch_inventory: "if (Transaction.GetObject(id, OpenMode.ForRead) is Hatch h) area += h.Area;",
  saved_drawing_readback: "side.ReadDwgFile(path, FileOpenMode.OpenForReadAndAllShare, true, null);",
};
const WRITE_SCRIPTS = {
  rebuild_corridors: "var c = (Corridor)Transaction.GetObject(id, OpenMode.ForWrite); c.Rebuild();",
  set_corridor_region_targets: "info.TargetIds = ids; region.SetTargets(targets);",
  set_corridor_region_frequency: "region.AppliedAssemblySetting.FrequencyAlongTangents = 5;",
  set_corridor_transitions: 'set.AddTransition("Width"); baseline.SetTransitions(sets);',
  edit_design_profile_pvis: "profile.PVIs.AddPVI(120, 101.5);",
  create_design_profile_from_pvis: "Profile.CreateByLayout(name, alignment.ObjectId, layer, style, labels);",
  create_sample_lines: "SampleLine.Create(name, groupId, station);",
};

test("every hinted recipe is in the catalogue, runs by name and fits the tool it is named for", () => {
  const scripts = { ...READ_SCRIPTS, ...WRITE_SCRIPTS };
  assert.deepEqual([...HINTED_RECIPES].sort(), Object.keys(scripts).sort(), "each entry has a script here");
  for (const [recipe, code] of Object.entries(scripts)) {
    const skill = findSkill(recipe);
    assert.ok(skill, recipe);
    assert.ok(isRunnableByName(skill.content, skill.metadata.parameters), recipe);
    const [tool, other] = skill.metadata.requires_write
      ? ["civil3d_execute", "civil3d_query"]
      : ["civil3d_query", "civil3d_execute"];
    assert.ok(recipesForScript(code, tool).includes(recipe), `${recipe} for its own script`);
    assert.ok(!recipesForScript(code, other).includes(recipe), `${recipe} not for the other tool`);
  }
});

test("a comment, a text, a read of the property or an unrelated call names no recipe", () => {
  for (const code of [
    "// region.GetTargets() is read elsewhere\nreturn 1;",
    "/* superelevation: SuperelevationCurves */ return 1;",
    'return "group.GetSampleLineIds()";',
    'var p = @"C:\\x\\"; return $"{n} .getTransitions() ""quoted""";',
    "return Database.Filename;",
  ]) {
    assert.deepEqual(recipesForScript(code, "civil3d_query"), [], code);
  }
  assert.deepEqual(recipesForScript("if (info.TargetIds == ids) return setting.FrequencyAlongTangents == 5;", "civil3d_execute"), []);
  assert.deepEqual(recipesForScript("surface.Rebuild();", "civil3d_execute"), []);
  // A text that ends in a backslash must not hide the code after it.
  assert.deepEqual(recipesForScript('var p = @"C:\\x\\"; return region.GetTargets();', "civil3d_query"), ["corridor_target_audit"]);
});

test("a recipe is named once, and again only after two hours", () => {
  let now = 0;
  const hintFor = createRecipeHints(undefined, () => now);
  const code = READ_SCRIPTS.corridor_target_audit;
  const first = hintFor(code, "civil3d_query");
  assert.equal(first.recipes[0].skill, "corridor_target_audit");
  assert.ok(first.recipes[0].does.length > 20 && first.recipes[0].does.length <= 160);
  assert.match(first.note, /view card/);
  now = 119 * 60 * 1000;
  assert.equal(hintFor(code, "civil3d_query"), undefined);
  now = 121 * 60 * 1000;
  assert.equal(hintFor(code, "civil3d_query").recipes.length, 1);
  const many = Object.values(READ_SCRIPTS).join("\n");
  const names = [1, 2, 3, 4].map(() => hintFor(many, "civil3d_query")?.recipes.map((recipe) => recipe.skill) ?? []);
  assert.deepEqual(names.map((part) => part.length), [3, 3, 3, 2], "at most three at a time, each once");
  assert.equal(new Set(names.flat()).size, 11);
});

test("the tools put the hint next to the result, and the advice for a file read next to the mismatch", async () => {
  const keys = ["CIVIL3D_HOST", "CIVIL3D_PORT"];
  const saved = Object.fromEntries(keys.map((key) => [key, process.env[key]]));
  let reply = { result: 1 };
  const sockets = new Set();
  const mock = net.createServer((socket) => {
    sockets.add(socket);
    socket.on("close", () => sockets.delete(socket));
    let buffered = "";
    socket.on("data", (chunk) => {
      buffered += chunk;
      if (!buffered.includes("\n")) return;
      const request = JSON.parse(buffered.slice(0, buffered.indexOf("\n")));
      const result = request.method === "executeCode" ? reply : { result: { connected: true, features: ["activeDrawing", "drawingFile"] } };
      socket.end(JSON.stringify({ jsonrpc: "2.0", id: request.id, ...result }) + "\n");
    });
  });
  await new Promise((resolve) => mock.listen(0, "127.0.0.1", resolve));
  let client;
  let server;
  try {
    delete process.env.CIVIL3D_HOST;
    process.env.CIVIL3D_PORT = String(mock.address().port);
    const { registerQueryTool } = await import("../../build/tools/queryTool.js");
    const { registerExecuteTool } = await import("../../build/tools/executeTool.js");
    const [clientTransport, serverTransport] = InMemoryTransport.createLinkedPair();
    server = new McpServer({ name: "recipe-hint-test", version: "1" });
    registerQueryTool(server);
    registerExecuteTool(server);
    client = new Client({ name: "recipe-hint-test", version: "1" });
    await server.connect(serverTransport);
    await client.connect(clientTransport);
    const expectedDrawing = { databaseFilename: String.raw`C:\Tests\Hints.dwg`, fingerprintGuid: "aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee" };
    const hintOf = (result) => result.content.map((block) => block.text).filter((text) => text?.startsWith('{"recipeHint"')).map((text) => JSON.parse(text).recipeHint.recipes[0].skill);

    const read = { name: "civil3d_query", arguments: { code: READ_SCRIPTS.corridor_target_audit, expectedDrawing } };
    const first = await client.callTool(read);
    assert.equal(first.content[0].text, "1", "the result keeps the first block to itself");
    assert.deepEqual(hintOf(first), ["corridor_target_audit"]);
    assert.deepEqual(hintOf(await client.callTool(read)), []);
    const write = await client.callTool({ name: "civil3d_execute", arguments: { code: WRITE_SCRIPTS.rebuild_corridors, expectedDrawing } });
    assert.deepEqual(hintOf(write), ["rebuild_corridors"]);

    reply = { error: { code: "CIVIL3D.TRANSACTION_FAILED", message: "Script threw System.Exception: x" } };
    const failed = await client.callTool({ name: "civil3d_query", arguments: { code: READ_SCRIPTS.assembly_inventory, expectedDrawing } });
    assert.equal(failed.isError, true);
    assert.deepEqual(hintOf(failed), ["assembly_inventory"]);
    assert.equal(failed.structuredContent.recipeHint.recipes[0].skill, "assembly_inventory");

    reply = { error: { code: "CIVIL3D.DRAWING_MISMATCH", message: "The active drawing does not match the supplied expectedDrawing identity." } };
    const plain = await client.callTool({ name: "civil3d_query", arguments: { code: READ_SCRIPTS.superelevation_audit, expectedDrawing } });
    assert.doesNotMatch(plain.content[0].text, /drawingFile/);
    assert.deepEqual(hintOf(plain), [], "a call that did not start names nothing");
    const file = await client.callTool({ name: "civil3d_query", arguments: { code: "return 1;", expectedDrawing, drawingFile: String.raw`C:\Tests\Other.dwg` } });
    assert.equal(file.structuredContent.error.code, "CIVIL3D.DRAWING_MISMATCH", JSON.stringify(file));
    assert.match(file.content[0].text, /send the read again without expectedDrawing/);
  } finally {
    await client?.close();
    await server?.close();
    for (const [key, value] of Object.entries(saved)) value === undefined ? delete process.env[key] : (process.env[key] = value);
    for (const socket of sockets) socket.destroy();
    await new Promise((resolve) => mock.close(resolve));
  }
});
