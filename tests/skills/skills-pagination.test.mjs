import assert from "node:assert/strict";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import test from "node:test";
import { Client } from "@modelcontextprotocol/client";
import { InMemoryTransport } from "@modelcontextprotocol/server";
import { McpServer } from "@modelcontextprotocol/server";
import { registerSkillsTool } from "../../build/tools/skillsTool.js";

async function withSkillsClient(run, options) {
  const [clientTransport, serverTransport] = InMemoryTransport.createLinkedPair();
  const server = new McpServer({ name: "skills-test", version: "1.0.0" });
  registerSkillsTool(server, options);
  const client = new Client({ name: "skills-test-client", version: "1.0.0" });

  try {
    await server.connect(serverTransport);
    await client.connect(clientTransport);
    await run(client);
  } finally {
    await client.close();
    await server.close();
  }
}

async function callSkills(client, args) {
  const result = await client.callTool({
    name: "civil3d_skills",
    arguments: args,
  });

  assert.notEqual(result.isError, true, result.content?.[0]?.text);
  assert.equal(result.content?.[0]?.type, "text");
  return JSON.parse(result.content[0].text);
}

async function callSkillsError(client, args, expectedMessage) {
  const result = await client.callTool({
    name: "civil3d_skills",
    arguments: args,
  });

  assert.equal(result.isError, true);
  assert.equal(result.content?.[0]?.type, "text");
  assert.match(result.content[0].text, expectedMessage);
}

/** Every recipe of the catalogue, read page by page (one page holds at most 50). */
async function listEverySkill(client) {
  const skills = [];
  let cursor;
  let total = 0;
  do {
    const page = await callSkills(client, { action: "list", limit: 50, ...(cursor ? { cursor } : {}) });
    skills.push(...page.skills);
    total = page.total;
    cursor = page.nextCursor;
  } while (cursor);
  return { skills, total };
}

function assertPageContract(payload, resultField) {
  assert.equal(payload.count, payload[resultField].length);
  assert.equal(payload.returned, payload[resultField].length);
  assert.equal(typeof payload.total, "number");
  assert.equal(typeof payload.truncated, "boolean");
  assert.ok(payload.nextCursor === null || typeof payload.nextCursor === "string");
  assert.equal(payload.truncated, payload.nextCursor !== null);
}

test("list/search keep compatible fields, deterministic order, and metadata-only results", async () => {
  await withSkillsClient(async (client) => {
    const { tools } = await client.listTools();
    assert.equal(tools.length, 1);
    const tool = tools[0];
    assert.equal(tool.name, "civil3d_skills");
    assert.equal(tool.inputSchema.properties.limit.type, "number");
    assert.equal(tool.inputSchema.properties.cursor.type, "string");

    const first = await callSkills(client, { action: "list", limit: 50 });
    const repeated = await callSkills(client, { action: "list", limit: 50 });
    assert.deepEqual(repeated, first);
    assertPageContract(first, "skills");
    assert.equal(first.truncated, first.total > 50);

    const names = first.skills.map((skill) => skill.name);
    assert.deepEqual(names, [...names].sort());
    for (const skill of first.skills) {
      assert.deepEqual(Object.keys(skill).sort(), [
        "category",
        "description",
        "name",
        "requires_write",
        "run_by_name",
      ]);
    }

    // view "full" keeps the earlier, longer page.
    const fullList = await callSkills(client, { action: "list", view: "full", limit: 50 });
    assertPageContract(fullList, "skills");
    assert.deepEqual(fullList.skills.map((skill) => skill.name), names);
    for (const skill of fullList.skills) {
      assert.deepEqual(Object.keys(skill).sort(), [
        "category",
        "description",
        "name",
        "parameters",
        "requires_write",
        "run_by_name",
        "tested_civil_version",
        "validation_summary",
        "workflow_tags",
      ]);
    }

    const search = await callSkills(client, {
      action: "search",
      query: "surface",
      limit: 50,
    });
    assertPageContract(search, "results");
    for (const result of search.results) {
      assert.deepEqual(Object.keys(result).sort(), [
        "category", "description", "name", "requires_write", "run_by_name",
      ]);
    }

    const fullSearch = await callSkills(client, {
      action: "search",
      query: "surface",
      view: "full",
      limit: 50,
    });
    assertPageContract(fullSearch, "results");
    for (const result of fullSearch.results) {
      assert.deepEqual(Object.keys(result).sort(), [
        "category", "description", "name", "requires_write", "run_by_name",
        "tested_civil_version", "validation_summary", "workflow_tags",
      ]);
    }
  });
});

test("the normalized recipe name always ranks first on the public search page", async () => {
  await withSkillsClient(async client => {
    const { skills } = await listEverySkill(client);
    const missed = [];
    for (const { name } of skills) {
      const query = name.replaceAll("_", " ").toUpperCase();
      const page = await callSkills(client, { action: "search", query, limit: 1 });
      if (page.results[0]?.name !== name || page.partial) missed.push([name, page.results[0]?.name]);
    }
    assert.deepEqual(missed, []);
  });
});

test("ranked search pages are slices of one stable order, independent of view and page size", async () => {
  await withSkillsClient(async client => {
    const args = { action: "search", query: "corridor" };
    const all = await callSkills(client, { ...args, limit: 50 });
    const first = await callSkills(client, args);
    assert.equal(first.returned, 5);
    assert.ok(first.total > first.returned);
    let cursor = first.nextCursor;
    const names = first.results.map(result => result.name);
    while (cursor) {
      const page = await callSkills(client, { ...args, cursor, limit: 3, view: "full" });
      names.push(...page.results.map(result => result.name));
      cursor = page.nextCursor;
    }
    assert.deepEqual(names, all.results.map(result => result.name));
    assert.equal(new Set(names).size, all.total);
  });
});

test("search can include a single parameter card without an extra round trip", async () => {
  await withSkillsClient(async client => {
    const args = { action: "search", query: "corridor targets", limit: 3 };
    const compact = await callSkills(client, args);
    const withCard = await callSkills(client, { ...args, view: "card" });
    const [top, ...rest] = withCard.results;
    assert.equal(top.name, "corridor_target_audit");
    const card = await callSkills(client, { action: "get", view: "card", skillName: top.name });
    assert.deepEqual(top, { ...card, category: compact.results[0].category });
    assert.ok(rest.length >= 1);
    assert.deepEqual(rest, compact.results.slice(1));
    assert.equal(withCard.nextCursor, compact.nextCursor);
    assert.deepEqual((await callSkills(client, { ...args, query: "zzqqx", view: "card" })).results, []);
  });
});

test("list cursor covers first, middle, and last pages without overlap or omission", async () => {
  await withSkillsClient(async (client) => {
    const inventory = await listEverySkill(client);
    assert.ok(inventory.total >= 6, "pagination fixture requires at least six skills");
    assert.equal(inventory.skills.length, inventory.total);
    const limit = Math.ceil(inventory.total / 3);

    const first = await callSkills(client, { action: "list", limit });
    const middle = await callSkills(client, {
      action: "list",
      limit,
      cursor: first.nextCursor,
    });
    const last = await callSkills(client, {
      action: "list",
      limit,
      cursor: middle.nextCursor,
    });

    for (const page of [first, middle, last]) {
      assertPageContract(page, "skills");
      assert.equal(page.total, inventory.total);
    }
    assert.equal(first.truncated, true);
    assert.equal(middle.truncated, true);
    assert.equal(last.truncated, false);
    assert.equal(last.nextCursor, null);

    const pagedNames = [first, middle, last].flatMap((page) =>
      page.skills.map((skill) => skill.name)
    );
    assert.equal(new Set(pagedNames).size, inventory.total);
    assert.deepEqual(
      pagedNames,
      inventory.skills.map((skill) => skill.name)
    );

    const repeatedMiddle = await callSkills(client, {
      action: "list",
      limit,
      cursor: first.nextCursor,
    });
    assert.deepEqual(repeatedMiddle, middle);
  });
});

test("the optional write filter partitions the catalogue before search, cards and pagination", async () => {
  await withSkillsClient(async client => {
    const { skills } = await listEverySkill(client);
    for (const requiresWrite of [false, true]) {
      const expected = skills.filter(s => s.requires_write === requiresWrite);
      assert.ok(expected.length > 1);
      const args = { action: "list", requiresWrite, limit: 1 };
      const first = await callSkills(client, args);
      assert.equal(first.total, expected.length);
      const actual = [...first.skills];
      let cursor = first.nextCursor;
      while (cursor) {
        const next = await callSkills(client, { ...args, limit: 10, cursor });
        actual.push(...next.skills);
        cursor = next.nextCursor;
      }
      assert.deepEqual(actual, expected);
      await callSkillsError(client, { action: "list", cursor: first.nextCursor }, /filters/);
      const query = { action: "search", category: "surfaces", query: "elevation", requiresWrite, limit: 1, view: "card" };
      const top = await callSkills(client, query);
      assert.equal(top.total, requiresWrite ? 2 : 3);
      assert.equal(top.results[0].requires_write, requiresWrite);
      assert.ok(top.results[0].parameters.length > 0);
      const last = await callSkills(client, { ...query, cursor: top.nextCursor, view: "full" });
      assert.equal(last.results[0].requires_write, requiresWrite);
      assert.notEqual(last.results[0].name, top.results[0].name);
      await callSkillsError(client, { ...query, cursor: top.nextCursor, requiresWrite: !requiresWrite }, /filters/);
    }

    // A perfect write match must not suppress a partial match among reads.
    const exact = { action: "search", category: "surfaces", query: "delete_tin_surface_points" };
    const unfiltered = await callSkills(client, exact);
    assert.equal(unfiltered.results[0].name, exact.query);
    const reads = await callSkills(client, { ...exact, requiresWrite: false });
    assert.ok(reads.total > 0);
    assert.equal(reads.partial, true);
    assert.ok(reads.results.every(s => s.requires_write === false));
    assert.deepEqual(await callSkills(client, exact), unfiltered);
  });
});

test("category and search filters are applied before pagination", async () => {
  await withSkillsClient(async (client) => {
    const filtered = await callSkills(client, {
      action: "list",
      category: "surfaces",
      limit: 50,
    });
    assert.equal(filtered.truncated, false);
    assert.ok(filtered.total >= 2, "pagination fixture requires at least two surface skills");
    const expectedTotal = filtered.total;
    const pageLimit = Math.ceil(expectedTotal / 2);

    const first = await callSkills(client, {
      action: "list",
      category: "SURFACES",
      limit: pageLimit,
    });
    assert.equal(first.total, expectedTotal);
    assert.equal(first.returned, pageLimit);
    assert.equal(first.truncated, true);

    const last = await callSkills(client, {
      action: "list",
      category: "surfaces",
      limit: pageLimit,
      cursor: first.nextCursor,
    });
    assert.equal(last.total, expectedTotal);
    assert.equal(last.returned, expectedTotal - pageLimit);
    assert.equal(last.truncated, false);
    assert.ok([...first.skills, ...last.skills].every((skill) => skill.category === "surfaces"));

    const searchFirst = await callSkills(client, {
      action: "search",
      category: "SURFACES",
      query: "SURFACE",
      limit: pageLimit,
    });
    const searchLast = await callSkills(client, {
      action: "search",
      category: "surfaces",
      query: "surface",
      limit: pageLimit,
      cursor: searchFirst.nextCursor,
    });
    assert.equal(searchFirst.total, expectedTotal);
    assert.equal(searchLast.total, expectedTotal);
    assert.equal(searchLast.truncated, false);
    const surfaceResults = [...searchFirst.results, ...searchLast.results].map((result) => result.name);
    assert.equal(surfaceResults[0], "list_surfaces", "a broad noun leads with inventory");
    const fullSearch = await callSkills(client, { action: "search", category: "surfaces", query: "surface", limit: 50 });
    assert.deepEqual(surfaceResults, fullSearch.results.map(item => item.name), "pages preserve relevance");
    assert.deepEqual([...surfaceResults].sort(), [...first.skills, ...last.skills].map(skill => skill.name));

    const intersection = await callSkills(client, {
      action: "search",
      category: "surfaces",
      query: "elevation",
    });
    assert.equal(intersection.total, 5);
    assert.equal(intersection.results[0].name, "surface_elevation", "the direct measurement beats indirect mentions");
    assert.deepEqual(intersection.results.map(result => result.name).sort(), [
      "as_built_check", "compare_surface_elevations", "create_breaklines_from_survey_strings", "delete_tin_surface_points", "surface_elevation",
    ]);

    const emptyIntersection = await callSkills(client, {
      action: "search",
      category: "points",
      query: "surface",
    });
    assert.equal(emptyIntersection.total, 0);
    assert.equal(emptyIntersection.returned, 0);
    assert.equal(emptyIntersection.nextCursor, null);
  });
});

test("a long multilingual filter returns a usable short cursor without echoing the question", async () => {
  await withSkillsClient(async (client) => {
    const query = "térfogat ".repeat(120).trim();
    const args = { action: "search", query, limit: 1 };
    const page = await callSkills(client, args);
    assert.ok(page.nextCursor && page.nextCursor.length < 100);
    assert.doesNotMatch(Buffer.from(page.nextCursor, "base64url").toString(), /térfogat/);
    const next = await callSkills(client, { ...args, query: query.toUpperCase(), cursor: page.nextCursor });
    assert.notEqual(page.results[0].name, next.results[0].name);
    await callSkillsError(client, { ...args, query: "térfogat két felszín", cursor: page.nextCursor },
      /does not match the current action and filters/);
  });
});

test("a cursor cannot silently skip entries after the filtered catalogue changes", async () => {
  const skillsDirectory = fs.mkdtempSync(path.join(os.tmpdir(), "catalogue-page-"));
  const add = name => fs.writeFileSync(path.join(skillsDirectory, name + ".skill.md"),
    `---\nname: ${name}\ncategory: roads\ndescription: Check corridor\n---\n# Body\n`);
  try {
    add("b_road");
    add("c_road");
    await withSkillsClient(async client => {
      const args = { action: "search", query: "corridor", limit: 1 };
      const first = await callSkills(client, args);
      assert.equal(first.total, 2);
      add("a_road");
      await callSkillsError(client, { ...args, cursor: first.nextCursor }, /catalogue changed/);
    }, { skillsDirectory });
  } finally {
    fs.rmSync(skillsDirectory, { recursive: true, force: true });
  }
});

test("invalid limits and cursors return controlled errors", async () => {
  await withSkillsClient(async (client) => {
    for (const limit of [0, 1.5, 51]) {
      await callSkillsError(
        client,
        { action: "list", limit },
        /Parameter 'limit' must be an integer between 1 and 50\./
      );
    }

    await callSkillsError(
      client,
      { action: "list", cursor: "not-a-valid-cursor!" },
      /Parameter 'cursor' is invalid\./
    );

    const page = await callSkills(client, {
      action: "list",
      category: "surfaces",
      limit: 1,
    });
    await callSkillsError(
      client,
      { action: "list", category: "points", cursor: page.nextCursor },
      /Parameter 'cursor' does not match the current action and filters\./
    );
    await callSkillsError(
      client,
      { action: "search", category: "surfaces", query: "surface", cursor: page.nextCursor },
      /Parameter 'cursor' does not match the current action and filters\./
    );

    const decoded = JSON.parse(Buffer.from(page.nextCursor, "base64url").toString("utf8"));
    decoded.offset = 999;
    const outsideCursor = Buffer.from(JSON.stringify(decoded), "utf8").toString("base64url");
    await callSkillsError(
      client,
      { action: "list", category: "surfaces", cursor: outsideCursor },
      /Parameter 'cursor' is outside the filtered result set\./
    );

    decoded.offset = 1;
    decoded.extra = true;
    const extraFieldCursor = Buffer.from(JSON.stringify(decoded), "utf8").toString("base64url");
    await callSkillsError(
      client,
      { action: "list", category: "surfaces", cursor: extraFieldCursor },
      /Parameter 'cursor' is invalid\./
    );
  });
});

test("get remains unpaginated with original fields plus discovery metadata", async () => {
  await withSkillsClient(async (client) => {
    const skill = await callSkills(client, {
      action: "get",
      skillName: "drawing_info",
    });

    assert.deepEqual(Object.keys(skill).sort(), [
      "aliases",
      "category",
      "content",
      "description",
      "name",
      "parameters",
      "requires_write",
      "run_by_name",
      "tested_civil_version",
      "validation_summary",
      "workflow_tags",
    ]);
    assert.equal(skill.name, "drawing_info");
    assert.equal(typeof skill.content, "string");
    assert.ok(skill.content.length > 0);
  });
});

test("known Civil 3D 2025 skill regressions stay corrected", async () => {
  await withSkillsClient(async (client) => {
    const drawingInfo = await callSkills(client, {
      action: "get",
      skillName: "drawing_info",
    });
    assert.match(drawingInfo.content, /CivilDoc\.CorridorCollection\.Count/);
    assert.doesNotMatch(drawingInfo.content, /GetCorridorIds\s*\(/);

    const cogoPoints = await callSkills(client, {
      action: "get",
      skillName: "list_cogo_points",
    });
    assert.equal(cogoPoints.description, "List COGO points in the drawing with a configurable result limit");
    assert.deepEqual(cogoPoints.parameters.map((parameter) => parameter.name), ["limit", "view", "rowOffset", "codes"]);
    assert.match(cogoPoints.content, /Point-group filtering is not included in this template/);

    const surfaces = await callSkills(client, {
      action: "get",
      skillName: "list_surfaces",
    });
    assert.match(surfaces.content, /surface is TinVolumeSurface \? "TINVolume"/);

    const surfaceVolume = await callSkills(client, {
      action: "get",
      skillName: "surface_volume",
    });
    assert.equal(surfaceVolume.requires_write, false);
    assert.equal(surfaceVolume.description, "Read cut/fill volumes from an existing TIN volume surface");
    assert.deepEqual(surfaceVolume.parameters, [
      {
        name: "surfaceName",
        type: "string",
        required: true,
        description: "Name of an existing TIN volume surface",
      },
    ]);
    assert.match(
      surfaceVolume.content,
      /Transaction\.GetObject\(id, OpenMode\.ForRead\) as TinVolumeSurface/
    );
    assert.match(surfaceVolume.content, /volumeSurface\.GetVolumeProperties\(\)/);
    assert.match(surfaceVolume.content, /netVolume = volumeProps\.UnadjustedNetVolume/);
    assert.match(surfaceVolume.content, /only reads an existing `TinVolumeSurface`/);
    assert.match(surfaceVolume.content, /changed `DBMOD` from 0 to 1/);
    assert.match(surfaceVolume.content, /surface count and `DBMOD` unchanged/);
    assert.doesNotMatch(surfaceVolume.content, /TinVolumeSurface\.Create\s*\(/);
    assert.doesNotMatch(surfaceVolume.content, /baseSurf\.GetVolumeProperties\s*\(/);
    assert.doesNotMatch(surfaceVolume.content, /Unadjusted(?:Cut|Fill)Area/);

    const earthwork = await callSkills(client, {
      action: "get",
      skillName: "earthwork_report",
    });
    assert.equal(
      earthwork.description,
      "Summarize an existing ground surface, alignments, and existing profiles in a read-only report"
    );
    assert.match(earthwork.content, /does not create profiles or compute cut\/fill volumes/);
  });
});

test("phase 3A.1 read-only inventory skills stay discoverable and bounded", async () => {
  await withSkillsClient(async (client) => {
    const inventory = await listEverySkill(client);
    const recipeFileCount = fs.readdirSync(new URL("../../skills/", import.meta.url), { recursive: true })
      .filter(path => path.endsWith(".skill.md")).length;
    assert.equal(inventory.total, recipeFileCount);

    const expectedParameters = {
      selected_objects_summary: ["limit"],
      list_profiles: ["alignmentName", "limit"],
      profile_elevation_at_station: ["alignmentName", "profileName", "station"],
      corridor_summary: ["corridorName", "limit", "baselineLimit"],
      section_inventory: ["alignmentName", "limit", "alignmentHandle", "groupHandle", "groupOffset", "groupLimit", "lineOffset"],
      pipe_network_qc: ["networkName", "limit", "partLimit", "issueLimit"],
      surface_definition_summary: ["surfaceName", "limit"],
    };

    const names = new Set(inventory.skills.map((skill) => skill.name));
    for (const name of Object.keys(expectedParameters)) {
      assert.ok(names.has(name), `${name} must be discoverable`);
      const skill = await callSkills(client, { action: "get", skillName: name });
      assert.equal(skill.requires_write, false, `${name} must remain read-only`);
      assert.deepEqual(
        skill.parameters.map((parameter) => parameter.name),
        expectedParameters[name]
      );
      assert.doesNotMatch(
        skill.content,
        /OpenMode\.ForWrite|UpgradeOpen\s*\(|Transaction\.Commit\s*\(/,
        `${name} must not contain a write operation`
      );
    }

    for (const name of [
      "selected_objects_summary",
      "list_profiles",
      "corridor_summary",
      "section_inventory",
      "pipe_network_qc",
      "surface_definition_summary",
    ]) {
      const skill = await callSkills(client, { action: "get", skillName: name });
      for (const field of ["total", "returned", "truncated", "limit"]) {
        assert.match(skill.content, new RegExp(`\\b${field}\\b`));
      }
    }

    const drawingInfo = await callSkills(client, {
      action: "get",
      skillName: "drawing_info",
    });
    assert.match(drawingInfo.content, /Database\.FingerprintGuid\.ToString\(\)/);
    assert.match(drawingInfo.content, /GetSystemVariable\("DBMOD"\)/);
    assert.match(drawingInfo.content, /GetSystemVariable\("DWGTITLED"\)/);
    assert.match(drawingInfo.content, /hasUnsavedChanges = fromFile \? \(bool\?\)null : unsavedContent,/);
    assert.match(drawingInfo.content, /isSavedAndClean = fromFile \? \(bool\?\)null : isNamed && !unsavedContent,/);

  });
});

test("surface-profile creation is discoverable with explicit source and presentation choices", async () => {
  await withSkillsClient(async (client) => {
    const result = await callSkills(client, {
      action: "search", category: "profiles", query: "dynamic", limit: 50,
    });
    assert.ok(result.results.some(skill => skill.name === "create_surface_profile_view"));
    const skill = await callSkills(client, {
      action: "get", skillName: "create_surface_profile_view",
    });
    assert.equal(skill.category, "profiles");
    assert.equal(skill.requires_write, true);
    assert.deepEqual(skill.parameters.map(({ name, type, required }) => ({ name, type, required })), [
      { name: "alignmentHandle", type: "string", required: true },
      { name: "surfaceHandle", type: "string", required: true },
      { name: "profileName", type: "string", required: true },
      { name: "profileViewName", type: "string", required: true },
      { name: "insertionX", type: "number", required: true },
      { name: "insertionY", type: "number", required: true },
      { name: "profileStyleName", type: "string", required: true },
      { name: "profileViewStyleName", type: "string", required: true },
      { name: "profileLabelSetName", type: "string", required: true },
      { name: "bandSetStyleName", type: "string", required: true },
    ]);
    assert.doesNotMatch(skill.content, /Database\.SaveAs\s*\(|SendStringToExecute\s*\(|Transaction\.Commit\s*\(/);
  });
});

test("phase 3D.3 fixed-primitive recipe is discoverable as an explicitly write-capable skill", async () => {
  await withSkillsClient(async (client) => {
    const skill = await callSkills(client, {
      action: "get",
      skillName: "replace_alignment_with_fixed_primitives",
    });
    assert.equal(skill.category, "alignments");
    assert.equal(skill.requires_write, true);
    assert.deepEqual(
      skill.parameters.map(({ name, type, required }) => ({ name, type, required })),
      [
        { name: "alignmentHandle", type: "string", required: true },
        { name: "expectedName", type: "string", required: true },
        { name: "expectedLayer", type: "string", required: true },
        { name: "expectedStyle", type: "string", required: true },
        { name: "expectedUseDesignSpeed", type: "bool", required: true },
        { name: "expectedStartX", type: "double", required: true },
        { name: "expectedStartY", type: "double", required: true },
        { name: "expectedEndX", type: "double", required: true },
        { name: "expectedEndY", type: "double", required: true },
        { name: "auditVerifiedPlainIndependentCentreline", type: "bool", required: true },
        { name: "auditVerifiedNoStationEquations", type: "bool", required: true },
        { name: "auditVerifiedNoSuperelevation", type: "bool", required: true },
        { name: "expectedSpeedRecords", type: "array", required: true },
        { name: "expectedExistingPrimitives", type: "array", required: true },
        { name: "plannedPrimitives", type: "array", required: true },
        { name: "preserveEndpoints", type: "bool", required: false },
        { name: "tolerance", type: "double", required: false },
      ]
    );
    assert.doesNotMatch(skill.content, /Database\.SaveAs\s*\(|SendStringToExecute\s*\(|Transaction\.Commit\s*\(/);
  });
});

test("phase 3D.2 alignment geometry audit remains bounded, read-only, and path-safe", async () => {
  await withSkillsClient(async (client) => {
    const skill = await callSkills(client, {
      action: "get",
      skillName: "alignment_geometry_audit",
    });

    assert.equal(skill.category, "alignments");
    assert.equal(skill.requires_write, false);
    assert.deepEqual(skill.parameters, [
      {
        name: "alignmentHandle",
        type: "string",
        required: true,
        description: "Hex handle of an existing Alignment",
      },
      {
        name: "limit",
        type: "number",
        required: false,
        description: "Maximum top-level alignment entities to return (default 100; 1-200)",
      },
    ]);
    for (const requiredSnippet of [
      /\^\[0-9A-Fa-f\]\{1,16\}\$/,
      /limit < 1 \|\| limit > 200/,
      /as Alignment/,
      /alignment\.Entities\.Count/,
      /alignment\.Entities\.GetEntityByOrder\(chainIndex\)/,
      /AlignmentCurve curve/,
      /AlignmentLine line/,
      /AlignmentArc arc/,
      /AlignmentSpiral spiral/,
      /var subentity = entity\[subentityIndex\]/,
      /AlignmentSubEntityLine subentityLine/,
      /AlignmentSubEntityArc subentityArc/,
      /AlignmentSubEntitySpiral subentitySpiral/,
      /parentEntityIndex/,
      /geometryTotal/,
      /geometryItems\.Count >= limit/,
      /connectedChainOrder/,
      /parentEntityIndexes\[entity\.EntityId\]/,
      /if \(geometryUsesConnectedOrder && warnings\.Count < 20\)/,
      /Double\.IsInfinity\(spiral\.RadiusIn\)/,
      /Double\.IsInfinity\(subentitySpiral\.RadiusOut\)/,
      /startIsTangent/,
      /endRadiusUnknown/,
      /standardCompliance = "not_evaluated"/,
      /curve\.HighestDesignSpeed/,
      /entityHighestDesignSpeed > 0\.0/,
      /string criteriaFileName = null/,
      /GetSystemVariable\("DBMOD"\)/,
    ]) {
      assert.match(skill.content, requiredSnippet);
    }
    assert.doesNotMatch(
      skill.content,
      /OpenMode\.ForWrite|UpgradeOpen\s*\(|Transaction\.Commit\s*\(|SaveAs\s*\(|QSAVE|DesignChecks|ValidateDesignCheck|\.DesignCriteriaFile\s*=/,
      "3D.2 must not author, validate, or save an alignment"
    );
    assert.doesNotMatch(skill.content, /item\["startRadius"\] = spiral\.RadiusIn;/);
    assert.doesNotMatch(skill.content, /geometryItem\["endRadius"\] = subentitySpiral\.RadiusOut;/);
    for (const geometryField of ["total", "returned", "truncated", "limit", "counts", "items"]) {
      assert.match(skill.content, new RegExp(`geometry[\\s\\S]*?${geometryField}`));
    }
    assert.doesNotMatch(skill.content, /criteriaFilePath|fullPath|DirectoryName/, "3D.2 must not expose a criteria-file path");
  });
});

test("phase 3D.1 alignment-from-polyline skill remains narrow and rollback-safe", async () => {
  await withSkillsClient(async (client) => {
    const createAlignment = await callSkills(client, {
      action: "get",
      skillName: "create_alignment_from_polyline",
    });
    assert.equal(createAlignment.category, "alignments");
    assert.equal(createAlignment.requires_write, true);
    assert.deepEqual(
      createAlignment.parameters,
      [
        {
          name: "sourceHandle",
          type: "string",
          required: true,
          description: "Hex handle of an existing open 2D model-space Polyline",
        },
        {
          name: "alignmentName",
          type: "string",
          required: true,
          description: "New unique alignment name",
        },
        {
          name: "alignmentStyleName", type: "string", required: true,
          description: "Existing alignment style name from road_design_readiness",
        },
        {
          name: "alignmentLabelSetName", type: "string", required: true,
          description: "Existing alignment label-set name from road_design_readiness",
        },
      ]
    );
    for (const requiredSnippet of [
      /existing\.Name\.Equals\(alignmentName, StringComparison\.OrdinalIgnoreCase\)/,
      /source\.OwnerId != modelSpaceId/,
      /source\.Closed \|\| source\.NumberOfVertices < 2 \|\| source\.Length <= 1e-9/,
      /EraseExistingEntities = false/,
      /AddCurvesBetweenTangents = false/,
      /CivilDoc\.Styles\.AlignmentStyles\[alignmentStyleName\]/,
      /AlignmentLabelSetStyles\[alignmentLabelSetName\]/,
      /alignment\.StyleId != styleId/,
      /Alignment\.Create\(\s*CivilDoc,\s*options,\s*alignmentName,\s*ObjectId\.Null,\s*source\.LayerId,\s*styleId,\s*labelSetId/s,
      /if \(alignmentId\.IsNull\)[\s\S]*throw new InvalidOperationException/,
      /if \(!sourcePreserved\)[\s\S]*throw new InvalidOperationException/,
      /sourcePreserved/,
    ]) {
      assert.match(createAlignment.content, requiredSnippet);
    }
    assert.doesNotMatch(
      createAlignment.content,
      /SaveAs\s*\(|QSAVE|AddFixedSpiral|Superelevation|Profile\.Create|Corridor\.Create|SampleLineGroup\.Create/,
      "3D.1 must stay limited to source-polyline alignment creation"
    );
  });
});

test("road-design readiness lists project styles by default and checks the historical preset on request", async () => {
  await withSkillsClient(async (client) => {
    const skill = await callSkills(client, {
      action: "get",
      skillName: "road_design_readiness",
    });

    assert.equal(skill.category, "workflows");
    assert.equal(skill.requires_write, false);
    assert.deepEqual(skill.parameters.map(p => p.name), ["families", "requiredStyles", "preset", "rowOffset", "limit"]);
    assert.ok(skill.parameters.every(p => !p.required));
    for (const field of ["overallReady", "dbmod", "total", "required", "missing", "ready", "sample", "truncated"]) {
      assert.match(skill.content, new RegExp(`\\b${field}\\b`));
    }
    assert.match(skill.content, /if \(preset == "MT_2025"\)/);
    assert.match(skill.content, /var preset = "";/);
    assert.match(skill.content, /nextOffset/);
    assert.match(skill.content, /unresolved/);
    for (const baselineName of [
      "Tervező",
      "Terep",
      "Út",
      "Szabványos",
      "Nyomterv tervező",
      "Nyomterv KSZ nyomtatás",
      "Út mintavonal",
      "Meglévő terep",
      "Tervezett pálya",
      "Út keresztszelvény rajz",
    ]) {
      assert.ok(skill.content.includes(baselineName), `${baselineName} must remain in the baseline`);
    }
    assert.doesNotMatch(
      skill.content,
      /OpenMode\.ForWrite|UpgradeOpen\s*\(|Transaction\.Commit\s*\(|SaveAs\s*\(|QSAVE/,
      "readiness skill must not contain a write operation"
    );
  });
});
