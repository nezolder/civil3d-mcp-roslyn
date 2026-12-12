import assert from "node:assert/strict";
import { spawn } from "node:child_process";
import { mkdtemp, mkdir, readFile, readdir, rm, writeFile } from "node:fs/promises";
import os from "node:os";
import path from "node:path";
import test from "node:test";
import { fileURLToPath } from "node:url";
import { Client } from "@modelcontextprotocol/client";
import { SkillsClient } from "@modelcontextprotocol/client/ext/skills";
import { StdioClientTransport } from "@modelcontextprotocol/client/stdio";
import { InMemoryTransport, McpServer } from "@modelcontextprotocol/server";
import { MCP_SKILLS_DIR, loadMcpSkills, recipeNamesIn, skillUri } from "../../build/mcpSkills.js";
import { findSkill } from "../../build/tools/skillsTool.js";
import { GUIDE_TOPICS } from "../../build/usageGuide.js";

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..", "..");
const entry = path.join(root, "build", "index.js");
const SKILLS_EXTENSION = "io.modelcontextprotocol/skills";
const TOOLS = ["civil3d_execute", "civil3d_query", "civil3d_skills"];

async function skillFolders() {
  const entries = await readdir(MCP_SKILLS_DIR, { withFileTypes: true });
  return entries.filter((item) => item.isDirectory()).map((item) => item.name).sort();
}

/** A catalogue recipe that no MCP skill names, so its replies carry no guides. */
async function unguidedRecipe() {
  const named = new Set();
  for (const folder of await skillFolders()) {
    for (const name of recipeNamesIn(await readFile(path.join(MCP_SKILLS_DIR, folder, "SKILL.md"), "utf8"))) named.add(name);
  }
  const recipes = [];
  for (const category of await readdir(path.join(root, "skills"), { withFileTypes: true })) {
    if (!category.isDirectory()) continue;
    for (const file of await readdir(path.join(root, "skills", category.name))) {
      if (file.endsWith(".skill.md")) recipes.push(file.slice(0, -".skill.md".length));
    }
  }
  const name = recipes.sort().find((recipe) => !named.has(recipe));
  assert.ok(name, "at least one recipe is named by no skill");
  return name;
}

async function connect(versionNegotiation) {
  const transport = new StdioClientTransport({
    command: process.execPath,
    args: [entry],
    env: { ...process.env, LOG_LEVEL: "error" },
    stderr: "ignore",
  });
  const client = new Client(
    { name: "mcp-skills-test", version: "1.0.0" },
    versionNegotiation ? { versionNegotiation } : undefined
  );
  await client.connect(transport);
  return client;
}

/** Talks to the server the way a client of the 2025 protocol does, without the SDK. */
function rawSession() {
  const child = spawn(process.execPath, [entry], {
    env: { ...process.env, LOG_LEVEL: "error" },
    stdio: ["pipe", "pipe", "ignore"],
  });
  const replies = new Map();
  const waiting = new Map();
  let buffer = "";
  child.stdout.setEncoding("utf8");
  child.stdout.on("data", (chunk) => {
    buffer += chunk;
    for (let end = buffer.indexOf("\n"); end >= 0; end = buffer.indexOf("\n")) {
      const line = buffer.slice(0, end).trim();
      buffer = buffer.slice(end + 1);
      if (!line) continue;
      const message = JSON.parse(line);
      if (message.id === undefined) continue;
      if (waiting.has(message.id)) waiting.get(message.id)(message);
      else replies.set(message.id, message);
    }
  });
  let nextId = 0;
  return {
    notify: (method) => child.stdin.write(`${JSON.stringify({ jsonrpc: "2.0", method })}\n`),
    request(method, params) {
      const id = ++nextId;
      child.stdin.write(`${JSON.stringify({ jsonrpc: "2.0", id, method, params })}\n`);
      return new Promise((resolve, reject) => {
        const timer = setTimeout(() => reject(new Error(`${method}: no reply`)), 10_000);
        const done = (message) => {
          clearTimeout(timer);
          resolve(message);
        };
        if (replies.has(id)) done(replies.get(id));
        else waiting.set(id, done);
      });
    },
    close: () =>
      new Promise((resolve) => {
        child.once("exit", (code) => resolve(code));
        child.stdin.end();
      }),
  };
}

test("each MCP skill folder holds a SKILL.md named after the folder, and all of them load", async () => {
  const folders = await skillFolders();
  assert.ok(folders.length > 0, "at least one MCP skill is shipped");
  const skills = await loadMcpSkills();
  assert.deepEqual([...skills.names].sort(), folders);
  for (const folder of folders) {
    // A Windows checkout can turn the line ends into CRLF; the loader accepts both.
    const text = (await readFile(path.join(MCP_SKILLS_DIR, folder, "SKILL.md"), "utf8")).replace(/\r\n/g, "\n");
    const frontmatter = /^---\n([\s\S]*?)\n---\n/.exec(text);
    assert.ok(frontmatter, `${folder}: SKILL.md starts with frontmatter`);
    assert.match(frontmatter[1], new RegExp(`^name: ${folder}$`, "m"));
    const description = /^description: (.+)$/m.exec(frontmatter[1]);
    assert.ok(description, `${folder}: has a description`);
    // The description is all a client shows before it loads the skill.
    assert.ok(description[1].length <= 1024, `${folder}: description at most 1024 characters`);
  }
});

test("every recipe an MCP skill names exists in the catalogue", async () => {
  for (const folder of await skillFolders()) {
    const text = await readFile(path.join(MCP_SKILLS_DIR, folder, "SKILL.md"), "utf8");
    // Recipe names are written in backticks, lower case with underscores.
    const named = new Set(recipeNamesIn(text));
    assert.ok(named.size > 0, `${folder}: names at least one recipe`);
    assert.ok(TOOLS.every((tool) => !named.has(tool)), `${folder}: tool names are not taken for recipes`);
    for (const name of named) {
      assert.ok(findSkill(name), `${folder}: recipe '${name}' is not in the catalogue`);
    }
  }
});

test("the catalogue points from a recipe to the skills that name it", async () => {
  const skills = await loadMcpSkills();
  assert.deepEqual(skills.guides.get("corridor_summary"), [skillUri("civil3d-corridor-reading")]);
  assert.deepEqual(recipeNamesIn('Use `skill: "corridor_summary"` or `corridor_summary`, then `civil3d_query`.'),
    ["corridor_summary"], "explicit skill fields and plain recipe references are deduplicated");
  for (const folder of await skillFolders()) {
    const text = await readFile(path.join(MCP_SKILLS_DIR, folder, "SKILL.md"), "utf8");
    for (const name of recipeNamesIn(text)) {
      assert.ok(skills.guides.get(name)?.includes(skillUri(folder)), `${name} points to ${folder}`);
    }
  }
  assert.equal(skills.guides.has(await unguidedRecipe()), false, "a recipe no skill names has no guide");
});

test("a client of the 2025 protocol gets the same three tools, and the skills as resources", async () => {
  const unguided = await unguidedRecipe();
  const session = rawSession();
  try {
    const init = await session.request("initialize", {
      protocolVersion: "2025-06-18",
      capabilities: {},
      clientInfo: { name: "old-client", version: "1" },
    });
    assert.equal(init.result.protocolVersion, "2025-06-18");
    assert.ok(init.result.instructions.length > 0, "the working order is still sent as instructions");
    assert.ok(init.result.capabilities.tools);
    assert.ok(init.result.capabilities.extensions[SKILLS_EXTENSION]);
    session.notify("notifications/initialized");

    const tools = await session.request("tools/list");
    assert.deepEqual(tools.result.tools.map((tool) => tool.name).sort(), TOOLS);
    const topic = tools.result.tools.find((tool) => tool.name === "civil3d_skills").inputSchema.properties.topic;
    for (const folder of await skillFolders()) {
      assert.ok(topic.enum.includes(folder), `the guide action offers the task guide ${folder}`);
    }

    const call = await session.request("tools/call", {
      name: "civil3d_skills",
      arguments: { action: "search", query: "corridor points code" },
    });
    assert.notEqual(call.result.isError, true);
    const found = JSON.parse(call.result.content[0].text).results;
    const points = found.find((item) => item.name === "corridor_points_by_code");
    assert.deepEqual(points?.guides, [skillUri("civil3d-corridor-reading")], "a search result names its guide");

    const card = await session.request("tools/call", {
      name: "civil3d_skills",
      arguments: { action: "get", skillName: "corridor_points_by_code", view: "card" },
    });
    assert.deepEqual(JSON.parse(card.result.content[0].text).guides, [skillUri("civil3d-corridor-reading")]);
    const other = await session.request("tools/call", {
      name: "civil3d_skills",
      arguments: { action: "get", skillName: unguided, view: "card" },
    });
    assert.equal("guides" in JSON.parse(other.result.content[0].text), false, "no empty guides field");

    const resources = await session.request("resources/list");
    assert.deepEqual(
      resources.result.resources.map((resource) => resource.uri).sort(),
      (await skillFolders()).map((folder) => `skill://${folder}/SKILL.md`)
    );

    // A client that cannot read resources gets the same text through the tool.
    for (const folder of await skillFolders()) {
      const resource = await session.request("resources/read", { uri: skillUri(folder) });
      const guide = await session.request("tools/call", {
        name: "civil3d_skills",
        arguments: { action: "guide", topic: folder },
      });
      assert.notEqual(guide.result.isError, true, folder);
      assert.equal(guide.result.content[0].text, resource.result.contents[0].text, `${folder}: same text as the resource`);
    }
  } finally {
    assert.equal(await session.close(), 0, "the server exits when its input closes");
  }
});

test("a client that asks for the newest revision gets it, with tools and verified skills", async () => {
  const client = await connect({ mode: "auto" });
  try {
    assert.equal(client.getNegotiatedProtocolVersion(), "2026-07-28");
    const tools = await client.listTools();
    assert.deepEqual(tools.tools.map((tool) => tool.name).sort(), TOOLS);

    const skills = new SkillsClient(client);
    assert.equal(skills.supported, true);
    const listing = await skills.list();
    assert.deepEqual(listing.skills.map((skill) => skill.frontmatter.name).sort(), await skillFolders());
    for (const skill of listing.skills) {
      // read() checks size, digest and frontmatter against the listed entry.
      const file = await skills.read(skill);
      assert.equal(file.verified, true);
      assert.ok(file.body.length > 0);
    }

    const result = await client.callTool(
      { name: "civil3d_skills", arguments: { action: "guide" } },
      { timeout: 10_000 }
    );
    assert.notEqual(result.isError, true);
  } finally {
    await client.close();
  }
});

test("a missing or broken skills folder leaves a server that still serves its tools", async () => {
  const work = await mkdtemp(path.join(os.tmpdir(), "mcp-skills-"));
  try {
    assert.equal(await loadMcpSkills(path.join(work, "absent")), undefined);
    // Without skills the catalogue still answers, without guides.
    const { registerSkillsTool } = await import("../../build/tools/skillsTool.js");
    const bare = new McpServer({ name: "bare", version: "1.0.0" });
    registerSkillsTool(bare, { guides: undefined });
    const [bareClient, bareServer] = InMemoryTransport.createLinkedPair();
    const plain = new Client({ name: "bare-client", version: "1.0.0" });
    await bare.connect(bareServer);
    await plain.connect(bareClient);
    try {
      const reply = await plain.callTool(
        { name: "civil3d_skills", arguments: { action: "search", query: "corridor_points_by_code" } },
        { timeout: 10_000 }
      );
      const hit = JSON.parse(reply.content[0].text).results.find((item) => item.name === "corridor_points_by_code");
      assert.ok(hit, "the recipe is still found");
      assert.equal("guides" in hit, false);
      const topic = (await plain.listTools()).tools[0].inputSchema.properties.topic;
      assert.deepEqual(topic.enum, [...GUIDE_TOPICS], "only the usage guide topics without skills");
    } finally {
      await plain.close();
      await bare.close();
    }

    // A folder whose SKILL.md has no frontmatter is skipped, not fatal.
    const broken = path.join(work, "broken");
    await mkdir(path.join(broken, "no-frontmatter"), { recursive: true });
    await writeFile(path.join(broken, "no-frontmatter", "SKILL.md"), "# No frontmatter\n");
    const loaded = await loadMcpSkills(broken);
    assert.deepEqual(loaded?.names ?? [], []);

    const server = new McpServer({ name: "no-skills", version: "1.0.0" });
    server.registerTool("ping", { description: "test" }, async () => ({ content: [{ type: "text", text: "ok" }] }));
    loaded?.attach(server);
    const [clientTransport, serverTransport] = InMemoryTransport.createLinkedPair();
    const client = new Client({ name: "no-skills-client", version: "1.0.0" });
    await server.connect(serverTransport);
    await client.connect(clientTransport);
    try {
      assert.deepEqual((await client.listTools()).tools.map((tool) => tool.name), ["ping"]);
    } finally {
      await client.close();
      await server.close();
    }
  } finally {
    await rm(work, { recursive: true, force: true });
  }
});
