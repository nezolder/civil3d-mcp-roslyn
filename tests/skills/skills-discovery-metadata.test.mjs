import assert from "node:assert/strict";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import test from "node:test";
import { Client } from "@modelcontextprotocol/client";
import { InMemoryTransport } from "@modelcontextprotocol/server";
import { McpServer } from "@modelcontextprotocol/server";
import { findSkill, SKILLS_DIR, registerSkillsTool } from "../../build/tools/skillsTool.js";
import { resolveScriptCode } from "../../build/tools/scriptSource.js";

function countSkillFiles(directory) {
  return fs.readdirSync(directory, { withFileTypes: true }).reduce(
    (count, entry) =>
      count +
      (entry.isDirectory()
        ? countSkillFiles(path.join(directory, entry.name))
        : entry.name.endsWith(".skill.md") ? 1 : 0),
    0
  );
}

async function withClient(run, options = {}) {
  const [clientTransport, serverTransport] = InMemoryTransport.createLinkedPair();
  const server = new McpServer({ name: "discovery-metadata", version: "1" });
  registerSkillsTool(server, options);
  const client = new Client({ name: "discovery-metadata-test", version: "1" });
  try {
    await server.connect(serverTransport);
    await client.connect(clientTransport);
    await run(async (arguments_) => {
      const result = await client.callTool({ name: "civil3d_skills", arguments: arguments_ });
      assert.notEqual(result.isError, true, result.content?.[0]?.text);
      return JSON.parse(result.content[0].text);
    });
  } finally {
    await client.close();
    await server.close();
  }
}

function fixture(name, discovery = "", newline = "\n") {
  return [
    "---", `name: ${name}`, "category: fixtures", "description: Legacy fixture",
    "requires_write: false", discovery, "parameters:", "  - name: limit",
    "    type: number", "    required: false", "    description: Detail cap", "---",
    "", "# Fixture", "", "body_only_marker is not search metadata", "",
  ].join("\n").replaceAll("\n", newline);
}

async function withFixtures(definitions, run) {
  const directory = fs.mkdtempSync(path.join(os.tmpdir(), "civil3d-discovery-test-"));
  try {
    for (const [name, text] of Object.entries(definitions)) {
      fs.writeFileSync(path.join(directory, `${name}.skill.md`), text, "utf8");
    }
    await withClient(call => run(call, directory), { skillsDirectory: directory });
  } finally {
    // The target is the unique directory just created above, never a repo path.
    assert.ok(path.basename(directory).startsWith("civil3d-discovery-test-"));
    assert.equal(path.dirname(fs.realpathSync(directory)), fs.realpathSync(os.tmpdir()));
    fs.rmSync(directory, { recursive: true, force: true });
  }
}

test("the search index and bound C# follow file content despite equal timestamps and sizes", async () => {
  const body = fixture("example", 'aliases: ["freshsnow"]') +
    "\n## Code Template\n\n```csharp\nvar limit = 7;\nreturn limit + 1;\n```\n";
  await withFixtures({ example: body }, async (call, directory) => {
    const file = path.join(directory, "example.skill.md");
    const fixed = new Date("2026-07-01T10:00:00Z");
    const find = async query => (await call({ action: "search", query })).total;
    const read = () => resolveScriptCode({ skill: "example" }, "civil3d_query", { skillsDirectory: directory });
    fs.utimesSync(file, fixed, fixed);
    const initial = fs.statSync(file);
    assert.equal(await find("freshsnow"), 1);
    assert.match(read(), /limit \+ 1/);
    const external = findSkill("example", directory);
    external.metadata.aliases[0] = "lastwatch";
    external.content = "";
    assert.equal(await find("lastwatch"), 0);
    assert.match(read(), /limit \+ 1/);

    fs.writeFileSync(file, body.replace("freshsnow", "lastwatch").replace("+ 1;", "+ 2;"));
    fs.utimesSync(file, fixed, fixed);
    assert.equal(fs.statSync(file).size, initial.size);
    assert.equal(fs.statSync(file).mtimeMs, initial.mtimeMs);
    assert.equal(await find("lastwatch"), 1);
    assert.equal(await find("freshsnow"), 0);
    assert.match(read(), /limit \+ 2/);
    fs.writeFileSync(file, body.replace("requires_write: false", "requires_write: true"));
    fs.utimesSync(file, fixed, fixed);
    assert.throws(read, /writes to the drawing/);
    fs.renameSync(file, file + ".disabled");
    assert.equal(await find("freshsnow"), 0);
    assert.throws(read, /not found/);
  });
});

test("partial search distinguishes the best coverage from each suggestion on every view", async () => {
  await withFixtures({
    survey_boundary: fixture("survey_boundary"),
    another: fixture("another").replace("Detail cap", "survey boundary drawing"),
  }, async (call) => {
    const args = { action: "search", query: "survey boundary drawing copy", limit: 1 };
    for (const view of [undefined, "full", "card"]) {
      const first = await call({ ...args, view });
      assert.equal(first.partial, true);
      assert.equal(first.queryWords, 4);
      assert.equal(first.matchedWords, 3);
      assert.equal(first.results[0].name, "survey_boundary");
      assert.equal(first.results[0].matchedWords, 2);
      const last = await call({ ...args, view, cursor: first.nextCursor });
      assert.equal(last.results[0].name, "another");
      assert.equal(last.matchedWords, 3);
      assert.equal(last.results[0].matchedWords, undefined);
      assert.equal(last.nextCursor, null);
    }
  });
});

test("legacy recipes keep parameters/body and unknown validation defaults", async () => {
  await withFixtures({ legacy: fixture("legacy") }, async (call) => {
    const recipe = await call({ action: "get", skillName: "legacy" });
    assert.deepEqual(recipe.aliases, []);
    assert.deepEqual(recipe.workflow_tags, []);
    assert.equal(recipe.tested_civil_version, null);
    assert.equal(recipe.validation_summary, null);
    assert.equal(Object.hasOwn(recipe, "verify_after"), false);
    assert.equal(recipe.requires_write, false);
    assert.deepEqual(recipe.parameters.map((p) => p.name), ["limit"]);
    assert.match(recipe.content, /body_only_marker/);
    const result = await call({ action: "search", query: "body_only_marker" });
    assert.equal(result.total, 0);
  });
});

test("verification hints are optional write metadata with a bounded single-line value", async () => {
  const withHint = (value, write = true) => fixture("edit", "verify_after: " + JSON.stringify(value))
    .replace("requires_write: false", "requires_write: " + write);
  for (const body of [withHint(true), withHint("text\nwrapped"), withHint("x".repeat(161)), withHint("read", false)]) {
    await withFixtures({ edit: body }, async (call) => {
      for (const view of ["card", "full"]) {
        const reply = await call({ action: "get", skillName: "edit", view });
        assert.equal(Object.hasOwn(reply, "verify_after"), false);
      }
    });
  }
});

test("inline discovery JSON supports quoted commas/colons, Unicode and CRLF", async () => {
  const fields = [
    'aliases: ["hossz-szelvény", "station, elevation", "requires_write: true", "hossz-szelvény"]',
    'workflow_tags: ["drawing_view"]',
    'tested_civil_version: "2025"',
    'validation_summary: "Offline only: live, save and reopen unverified."',
  ].join("\n");
  await withFixtures({ unicode: fixture("unicode", fields, "\r\n") }, async (call) => {
    const recipe = await call({ action: "get", skillName: "unicode" });
    assert.deepEqual(recipe.aliases, ["hossz-szelvény", "station, elevation", "requires_write: true"]);
    assert.equal(recipe.requires_write, false);
    assert.equal(recipe.tested_civil_version, "2025");
    assert.match(recipe.validation_summary, /live, save and reopen unverified/);
    assert.equal((await call({ action: "search", query: "HOSSZ SZELVENY" })).total, 1);
    assert.equal((await call({ action: "search", query: "drawing view" })).total, 1);
    assert.deepEqual(recipe.parameters.map((p) => p.name), ["limit"]);
  });
});

test("invalid discovery fields cannot invent validation or drop a legacy recipe", async () => {
  const cases = [
    'aliases: {"wrong":"type"}\nworkflow_tags: [1]\ntested_civil_version: 2025\nvalidation_summary: true',
    'aliases: not-json\nworkflow_tags: null\ntested_civil_version: []\nvalidation_summary: {"status":"proven"}',
    `aliases: ${JSON.stringify(Array(9).fill("too_many"))}\nworkflow_tags: [""]\nvalidation_summary: ${JSON.stringify("a".repeat(281))}`,
    `aliases: ${JSON.stringify(["line\nbreak"])}\ntested_civil_version: ${JSON.stringify("2025\nlive")}\nvalidation_summary: null`,
    `aliases: ${JSON.stringify(["line\u0085break"])}\nworkflow_tags: ${JSON.stringify(["audit\u007f"])}\ntested_civil_version: ${JSON.stringify("2025\u007f")}\nvalidation_summary: ${JSON.stringify("offline\u0085only")}`,
  ];
  for (const fields of cases) {
    await withFixtures({ invalid: fixture("invalid", fields) }, async (call) => {
      const recipe = await call({ action: "get", skillName: "invalid" });
      assert.deepEqual(recipe.aliases, []);
      assert.deepEqual(recipe.workflow_tags, []);
      assert.equal(recipe.tested_civil_version, null);
      assert.equal(recipe.validation_summary, null);
      assert.equal(recipe.requires_write, false);
      assert.deepEqual(recipe.parameters.map((p) => p.name), ["limit"]);
    });
  }
});

test("real catalogue aliases cover engineering work words without claiming new operations", async () => {
  await withClient(async (call) => {
    const names = async (query, category) => (await call({ action: "search", query, category, limit: 50 })).results.map((p) => p.name);
    assert.ok((await names("hossz-szelvény")).includes("create_design_profile_from_pvis"));
    assert.deepEqual(await names("hossz-szelvény"), await names("HOSSZ SZELVENY"));
    assert.deepEqual(await names("hossz–szelvény"), await names("hossz-szelvény"));
    assert.ok((await names("keresztszelvény")).includes("create_section_views"));
    assert.ok((await names("cross section")).includes("section_inventory"));
    assert.ok((await names("közmű")).includes("pipe_network_qc"));
    assert.ok((await names("kozmu")).includes("pipe_network_qc"));
    assert.ok((await names("mennyiség")).includes("material_quantity_report"));
    assert.ok((await names("mennyiség")).includes("surface_volume"));
    assert.deepEqual(await names("cross section", "profiles"), []);
    // An unknown extra word falls back to the closest skills (flagged partial).
    assert.deepEqual(await names("hossz-szelvény zzqx"), await names("hossz-szelvény"));
    assert.deepEqual(await names("zzqx qqzx"), []);
    assert.deepEqual(await names("–– ___"), []);
  });
});

test("pages expose scoped evidence and write flags, with aliases only in get", async () => {
  await withClient(async (call) => {
    // One page holds at most 50 recipes, so the catalogue is read page by page.
    const inventory = { skills: [], total: 0 };
    let cursor;
    do {
      const page = await call({ action: "list", view: "full", limit: 50, ...(cursor ? { cursor } : {}) });
      inventory.skills.push(...page.skills);
      inventory.total = page.total;
      cursor = page.nextCursor;
    } while (cursor);
    // The number is not kept by hand here; documented-counts.test.mjs ties the
    // documentation to the same folder.
    assert.equal(inventory.total, countSkillFiles(SKILLS_DIR));
    assert.equal(inventory.skills.length, inventory.total);
    for (const item of inventory.skills) {
      assert.ok(item.workflow_tags.length > 0, item.name);
      assert.equal(item.tested_civil_version, "2025", item.name);
      assert.equal(typeof item.validation_summary, "string", item.name);
      assert.ok(item.validation_summary.length <= 280);
      assert.equal(Object.hasOwn(item, "content"), false);
      assert.equal(Object.hasOwn(item, "aliases"), false);
      const recipe = await call({ action: "get", skillName: item.name });
      assert.ok(recipe.aliases.length >= 2, item.name);
      assert.equal(recipe.requires_write, item.requires_write);
      assert.equal(recipe.validation_summary, item.validation_summary);
      const card = await call({ action: "get", skillName: item.name, view: "card" });
      assert.equal(card.validation_summary, item.validation_summary, item.name);
      assert.equal(card.tested_civil_version, item.tested_civil_version, item.name);
      assert.equal(Object.hasOwn(item, "verify_after"), false);
      assert.equal(Object.hasOwn(card, "verify_after"), item.requires_write, item.name);
      assert.equal(card.verify_after, recipe.verify_after, item.name);
      if (item.requires_write) {
        assert.ok(card.verify_after.length > 10 && card.verify_after.length <= 160, item.name);
        assert.doesNotMatch(card.next, /before the first write/i);
        for (const [, name] of card.verify_after.matchAll(/`([a-z0-9_]+)`/g)) {
          const query = inventory.skills.find(candidate => candidate.name === name);
          assert.ok(query?.run_by_name && !query.requires_write, item.name + " points to a named read " + name);
        }
      }
    }
    const profile = (await call({ action: "search", query: "TIN surface profile", view: "full", limit: 50 })).results.find((p) => p.name === "create_surface_profile_view");
    assert.equal(profile.requires_write, true);
    assert.match(profile.validation_summary, /offline/i);
    assert.match(profile.validation_summary, /live.*unverified/i);
    const targets = (await call({ action: "get", skillName: "corridor_target_audit" }));
    assert.match(targets.validation_summary, /empty corridor/i);
    assert.match(targets.validation_summary, /self-surface.*unverified/i);
    const sections = (await call({ action: "get", skillName: "create_section_views" }));
    assert.match(sections.validation_summary, /reopen.*unverified/i);
  });
});

test("list and search pages are compact by default; the evidence is on the card", async () => {
  await withClient(async (call) => {
    const compact = await call({ action: "list", limit: 50 });
    const full = await call({ action: "list", view: "full", limit: 50 });
    assert.equal(compact.total, full.total);
    assert.deepEqual(compact.skills.map((item) => item.name), full.skills.map((item) => item.name));
    for (const item of compact.skills) {
      const keys = Object.keys(item).filter((key) => key !== "guides");
      assert.deepEqual(keys, ["name", "category", "description", "requires_write", "run_by_name"], item.name);
    }
    assert.ok(JSON.stringify(compact).length < JSON.stringify(full).length / 2, "the compact page is less than half as long");

    const found = await call({ action: "search", query: "surface" });
    assert.ok(found.results.length > 0);
    for (const item of found.results) {
      assert.equal(Object.hasOwn(item, "validation_summary"), false, item.name);
      assert.equal(typeof item.run_by_name, "boolean", item.name);
    }
  });
});
