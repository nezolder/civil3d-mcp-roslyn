#!/usr/bin/env node
// Looks for text that does not belong in a public repository: paths and names of somebody's own
// computer or network, e-mail addresses, and private names.
//
//   node scripts/check-public-text.mjs                  # the files of the repository
//   node scripts/check-public-text.mjs --event <file>   # also the title, description, branch name and
//                                                       # commit messages of the pull request in a
//                                                       # GitHub event file ($GITHUB_EVENT_PATH)
//   node scripts/check-public-text.mjs --hash <word>    # the entry of a private name for PRIVATE_NAMES
//
// The connector plugin has a stricter check of its own (privacyProblems in package-connector.mjs).
import { execFileSync } from "node:child_process";
import { createHash } from "node:crypto";
import { existsSync, readFileSync } from "node:fs";
import { dirname, join, resolve } from "node:path";
import { fileURLToPath, pathToFileURL } from "node:url";

const REPO_ROOT = resolve(dirname(fileURLToPath(import.meta.url)), "..");

// C: and D: are ordinary local drives and X: is the drive of made-up examples. Any other letter is
// most likely a mapped network drive.
const MAPPED_DRIVE = /(?<![A-Za-z0-9])[ABE-WYZ]:(?:\\|\/(?!\/))[^\s"'`]*/gi;
const USER_FOLDER = /(?:\\[Uu]sers\\{1,2}|\/Users\/)([^\\/\s"'`),]+)/g;
const EXAMPLE_USERS = new Set(["<user>", "<name>", "me", "someone", "...", "%username%"]);
// \\server\share, or the same with every backslash doubled in a source text.
const NETWORK_SHARE = /(?<![\\\w>}])(?:\\{2}([\w.$-]{2,})\\|\\{4}([\w.$-]{2,})\\{2})\w[\w.$-]*/g;
const EXAMPLE_SERVERS = new Set(["server", "localhost"]);
const EMAIL = /[\w.+-]+@[\w-]+(?:\.[\w-]+)*\.[A-Za-z]{2,}/g;
const PUBLIC_EMAIL = /^(?:noreply@|git@)|@(?:[\w-]+\.)*(?:example\.(?:com|org|net)|[\w-]+\.(?:invalid|example)|users\.noreply\.github\.com)$/i;
// The owner's account name is public; with a suffix it names a computer, except for these.
const COMPUTER_NAME = /\bnezolder-(?!ai\b|civil3d\b)[a-z0-9]+/gi;

// Private names (companies, computers, projects, private packages) as the start of their SHA-256, so
// that this public file does not spell them out. A short hash can be guessed: enter only names whose
// guessing does no harm. Compared by letters alone, without case and accents: one word or two
// neighbouring words, whatever stands between them.
const PRIVATE_NAMES = new Set([
  "2e2ad7d96af3a4ca",
  "6ce1d300f0eca805",
  "cb15faddf7fcb7af",
]);

const plain = (word) => word.normalize("NFD").replace(/\p{M}/gu, "").toLowerCase();
const wordHash = (word) => createHash("sha256").update(word).digest("hex").slice(0, 16);
const WORD = /\p{L}+/gu;

// Refuses a name that the comparison could never find, or that would stand for an ordinary short word.
export function nameHash(name) {
  const words = name.normalize("NFC").match(WORD) ?? [];
  const letters = plain(words.join(""));
  if (words.length > 2 || letters.length < 5) {
    throw new Error("A private name needs one or two words and at least five letters; digits and punctuation do not count.");
  }
  return wordHash(letters);
}

export function publicTextProblems(label, source, privateNames = PRIVATE_NAMES) {
  const text = source.normalize("NFC");
  const problems = [];
  const add = (index, what) => problems.push(`${label}:${text.slice(0, index).split("\n").length}: ${what}`);
  for (const match of text.matchAll(MAPPED_DRIVE)) add(match.index, `path on a network drive: ${match[0]}`);
  for (const match of text.matchAll(USER_FOLDER)) {
    if (!EXAMPLE_USERS.has(match[1].toLowerCase())) add(match.index, `user folder: ${match[0]}`);
  }
  for (const match of text.matchAll(NETWORK_SHARE)) {
    if (!EXAMPLE_SERVERS.has((match[1] ?? match[2]).toLowerCase())) add(match.index, `network share: ${match[0]}`);
  }
  for (const match of text.matchAll(EMAIL)) {
    if (!PUBLIC_EMAIL.test(match[0])) add(match.index, `e-mail address: ${match[0]}`);
  }
  for (const match of text.matchAll(COMPUTER_NAME)) add(match.index, `computer name: ${match[0]}`);

  const known = new Map();
  const isPrivate = (word) => {
    if (!known.has(word)) known.set(word, privateNames.has(wordHash(word)));
    return known.get(word);
  };
  let previous;
  for (const match of text.matchAll(WORD)) {
    const word = plain(match[0]);
    if (isPrivate(word) || (previous && isPrivate(previous + word))) add(match.index, `private name: ${match[0]}`);
    previous = word;
  }
  return problems;
}

const git = (cwd, ...args) => execFileSync("git", args, { cwd, encoding: "utf8", maxBuffer: 64 * 1024 * 1024 });

// Tracked files and new ones that git does not ignore, so that a check before the commit sees them too.
export function repositoryProblems(root = REPO_ROOT) {
  const files = git(root, "ls-files", "-z", "--cached", "--others", "--exclude-standard").split("\0").filter(Boolean);
  if (files.length === 0) throw new Error(`git lists no file in ${root}`);
  return files.flatMap((file) => [
    ...publicTextProblems("file name", file),
    ...(existsSync(join(root, file)) ? publicTextProblems(file, readFileSync(join(root, file), "utf8")) : []),
  ]);
}

export function pullRequestProblems(event, root = REPO_ROOT) {
  const pull = event.pull_request;
  if (!pull) throw new Error("The event file holds no pull request.");
  const problems = [
    ...publicTextProblems("pull request title", pull.title ?? ""),
    ...publicTextProblems("pull request description", pull.body ?? ""),
    ...publicTextProblems("branch name", pull.head.ref),
  ];
  for (const commit of git(root, "log", "--format=%h%n%B%x00", `${pull.base.sha}..${pull.head.sha}`).split("\0")) {
    const [hash, ...message] = commit.trim().split("\n");
    if (hash) problems.push(...publicTextProblems(`commit message ${hash}`, message.join("\n")));
  }
  return problems;
}

function main(argv) {
  if (argv[0] === "--hash" && argv.length === 2) {
    console.log(nameHash(argv[1]));
    return;
  }
  if (argv.length !== 0 && !(argv[0] === "--event" && argv.length === 2)) {
    throw new Error("Usage: node scripts/check-public-text.mjs [--event <file> | --hash <word>]");
  }
  const problems = repositoryProblems();
  if (argv.length === 2) problems.push(...pullRequestProblems(JSON.parse(readFileSync(argv[1], "utf8"))));
  if (problems.length > 0) {
    console.error(`Text that does not belong in this public repository:\n  ${problems.join("\n  ")}`);
    process.exitCode = 1;
  } else {
    console.log("No private path, address or name found.");
  }
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) main(process.argv.slice(2));
