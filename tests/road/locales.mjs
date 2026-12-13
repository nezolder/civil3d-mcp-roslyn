// Optional regression check after building the normal offline road workflow.
// It does not open a DWG, call Civil or change system language settings.
import assert from "node:assert/strict";
import { spawnSync } from "node:child_process";

// References can change per run but A/B comparisons and page reads must
// continue to point to the same logical captures. Keep every other field.
function stableCalls(calls) {
  const handles = new Map();
  function ref(value) {
    if (!handles.has(value)) handles.set(value, handles.size);
    return handles.get(value);
  }
  function capture(item) {
    if (!item) return;
    delete item.createdAtUtc;
    delete item.expiresAtUtc;
  }
  for (const { args, data } of calls) {
    for (const part of [data.archive, data.fullResult]) {
      if (!part?.resultRef) continue;
      part.resultRef = ref(part.resultRef);
      delete part.file;
      capture(part);
    }
    if (args.resultRef) args.resultRef = ref(args.resultRef);
    if (args.slice?.compareTo) args.slice.compareTo = ref(args.slice.compareTo);
    capture(data.snapshot);
    capture(data.snapshot?.before);
    capture(data.snapshot?.after);
  }
  return calls;
}

let reference;
for (const culture of ["en-US", "hu-HU", "tr-TR", "ar-EG", "ja-JP"]) {
  const locale = culture.replace("-", "_") + ".UTF-8";
  const env = { ...process.env, LANG: locale, LC_ALL: locale, LC_CTYPE: locale, LC_MESSAGES: locale, CIVIL3D_FIXTURE_CULTURE: culture };
  function node(...args) {
    const run = spawnSync(process.execPath, args, { env, encoding: "utf8", maxBuffer: 16 << 20 });
    if (run.error) throw run.error;
    assert.equal(run.status, 0, culture + " " + run.stderr);
    return run;
  }
  const host = node("-p", "new Intl.NumberFormat().resolvedOptions().locale").stdout.trim();
  if (process.platform === "linux") assert.equal(host, culture, "unexpected Node locale");
  const { stdout, stderr } = node("tests/road/run.mjs", "--json");
  const probe = stderr.split(/\r?\n/).find(line => line.startsWith("Road fixture .NET culture " + culture + " decimal "));
  assert.ok(probe, "rebuild the fixture with culture reporting enabled");
  const rows = stableCalls(stdout.trim().split(/\r?\n/).map(line => JSON.parse(line)));
  assert.ok(rows.some(x => x.label === "template-check") && rows.some(x => x.label === "survey-codes"));
  reference ??= rows;
  assert.equal(rows.length, reference.length, culture);
  for (const [i, row] of rows.entries()) assert.deepEqual(row, reference[i], culture + " " + i + " " + row.label);
  console.log("PASS", rows.length, "calls | Node", host, "|", probe);
}
