import assert from "node:assert/strict";
import { execFileSync, spawnSync } from "node:child_process";
import { mkdtempSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { dirname, join, resolve } from "node:path";
import { test } from "node:test";
import { fileURLToPath } from "node:url";
import { nameHash, publicTextProblems, pullRequestProblems, repositoryProblems } from "../../scripts/check-public-text.mjs";

const repoRoot = resolve(dirname(fileURLToPath(import.meta.url)), "..", "..");
const script = join(repoRoot, "scripts", "check-public-text.mjs");
// Built here from parts: this file is checked as well.
const DRIVE = "M" + ":";
const BACKSLASH = "\\";
const FOLDER = `C:${BACKSLASH}Users${BACKSLASH}`;
const MAIL = ["jane", "firm.com"].join("@");

test("the repository holds no private path, address or name", () => {
  assert.deepEqual(repositoryProblems(), []);
});

test("private text is found and named with its line", () => {
  for (const [text, expected] of [
    [`first\nsee ${DRIVE}${BACKSLASH}2401_Road${BACKSLASH}plan.dwg`, /^x:2: path on a network drive: /],
    [`"${DRIVE}${BACKSLASH}${BACKSLASH}2401_Road"`, /network drive/],
    [`${DRIVE.toLowerCase()}/2401_Road`, /network drive/],
    [`${FOLDER}jane${BACKSLASH}source`, /user folder/],
    [`${FOLDER}jane`.replaceAll(BACKSLASH, BACKSLASH + BACKSLASH), /user folder/],
    [`${FOLDER}jane`.replaceAll(BACKSLASH, "/"), /user folder/],
    [`on ${BACKSLASH.repeat(2)}files01${BACKSLASH}projects`, /network share/],
    [`"${BACKSLASH.repeat(4)}files01${BACKSLASH.repeat(2)}projects"`, /network share/],
    [`write to ${MAIL}`, /e-mail address/],
    [`tested on ${"nezolder"}-${"pc1"}`, /computer name/],
  ]) {
    const problems = publicTextProblems("x", text);
    assert.equal(problems.length, 1, `${text}: ${problems.join("; ")}`);
    assert.match(problems[0], expected);
  }
});

test("ordinary paths, examples and public addresses pass", () => {
  for (const text of [
    `C:${BACKSLASH}Program Files${BACKSLASH}nodejs${BACKSLASH}node.exe`,
    `X:${BACKSLASH}Projects${BACKSLASH}plan.dwg`,
    `${FOLDER}<user>${BACKSLASH}AppData and ${FOLDER}me${BACKSLASH}AppData`,
    `%LOCALAPPDATA%${BACKSLASH}Civil3dMcpRoslyn${BACKSLASH}server`,
    `${BACKSLASH.repeat(2)}server${BACKSLASH}share`,
    "https://github.com/nezolder/civil3d-mcp-roslyn and https://api.github.com/users/nezolder",
    "nezolder-civil3d-mcp, nezolder-civil3d-mcp-v1.4.1, nezolder-ai",
    "Co-Authored-By: Claude <noreply@anthropic.com>, 1+me@users.noreply.github.com, git@github.com:a/b",
    `a JS text: "${BACKSLASH}${BACKSLASH}n0.5${BACKSLASH}${BACKSLASH}n"`,
  ]) assert.deepEqual(publicTextProblems("x", text), []);
});

test("a private name is found without case and accents, also in two words", () => {
  const names = new Set([nameHash("examplefirm"), nameHash("Mintafalú")]);
  for (const text of ["at ExampleFirm-01", "Example Firm Ltd.", "MINTAFALU", "the mintafalú model", "mintafalu\u0301 model"]) {
    assert.equal(publicTextProblems("x", text, names).length, 1, text);
  }
  assert.deepEqual(publicTextProblems("x", "an example of a firm, examplefirms", names), []);
});

test("a private name is found in the form it was entered in, or refused", () => {
  for (const name of ["Example Firm", "example-firm", "examplefirm-01", "Example_Firm 2", "Mintafalu\u0301"]) {
    assert.equal(publicTextProblems("x", `at ${name}.`, new Set([nameHash(name)])).length, 1, name);
  }
  for (const name of ["", "2401", "pc-1", "an example firm"]) assert.throws(() => nameHash(name), /one or two words/, name);
});

test("a pull request is checked with its texts and commit messages", (t) => {
  const dir = mkdtempSync(join(tmpdir(), "c3dmcp-public-text-"));
  t.after(() => rmSync(dir, { recursive: true, force: true }));
  const git = (...args) => execFileSync(
    "git", ["-c", "user.name=t", "-c", "user.email=t@example.invalid", "-c", "commit.gpgsign=false", ...args],
    { cwd: dir, encoding: "utf8" }
  ).trim();
  const commit = (message) => {
    git("commit", "--quiet", "--allow-empty", "-m", message);
    return git("rev-parse", "HEAD");
  };
  git("init", "--quiet");
  commit(`Before the branch: ${MAIL}`);
  const base = commit("Base");
  commit("Clean");
  const head = commit(`Subject\n\nTried in ${FOLDER}jane`);
  const event = (title, body) => ({ pull_request: { title, body, base: { sha: base }, head: { sha: head, ref: "topic" } } });

  const problems = pullRequestProblems(event("Title", `Text\nfrom ${DRIVE}${BACKSLASH}2401_Road`), dir);
  assert.equal(problems.length, 2, problems.join("; "));
  assert.match(problems[0], /^pull request description:2: path on a network drive/);
  assert.match(problems[1], /^commit message [0-9a-f]+:3: user folder/);
  assert.equal(pullRequestProblems(event(MAIL, null), dir).length, 2);
  assert.throws(() => pullRequestProblems({}, dir), /no pull request/);
});

test("the command line says what it found by its exit code", (t) => {
  const dir = mkdtempSync(join(tmpdir(), "c3dmcp-public-text-"));
  t.after(() => rmSync(dir, { recursive: true, force: true }));
  const sha = execFileSync("git", ["rev-parse", "HEAD"], { cwd: repoRoot, encoding: "utf8" }).trim();
  const run = (body) => {
    const file = join(dir, "event.json");
    writeFileSync(file, JSON.stringify({ pull_request: { title: "T", body, base: { sha }, head: { sha, ref: "topic" } } }));
    return spawnSync(process.execPath, [script, "--event", file], { encoding: "utf8" });
  };
  assert.equal(run("fine").status, 0);
  const found = run(`by ${MAIL}`);
  assert.equal(found.status, 1);
  assert.match(found.stderr, /pull request description:1: e-mail address/);
  assert.equal(spawnSync(process.execPath, [script, "--even"], { encoding: "utf8" }).status, 1);
});
