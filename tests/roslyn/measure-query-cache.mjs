// Run from the repository root after npm run build. There is no connection to Civil 3D.
import { execFileSync } from "node:child_process";
import { resolveScriptCode } from "../../build/tools/scriptSource.js";

const input = JSON.stringify(Array.from({ length: 100 }, (_, i) =>
  resolveScriptCode({
    skill: "station_offset",
    params: { alignmentName: "Főút", station: i + 0.125, offset: i % 2 === 0 ? 2.75 : -2.75 },
  }, "civil3d_query")));
const modes = ["literal", "prepared", "repeat"];
const runs = [];
execFileSync("dotnet", ["build", "tests/roslyn", "-c", "Release", "--nologo"], { stdio: ["ignore", 2, 2] });
for (let round = 0; round < 5; round++) {
  for (const mode of modes) {
    const stdout = execFileSync("dotnet", [
      "tests/roslyn/bin/Release/net8.0/Civil3dMcpPlugin.RoslynTests.dll", "--measure-queries", mode,
    ], { input, encoding: "utf8" });
    runs.push({ round: round + 1, ...JSON.parse(stdout) });
  }
  modes.push(modes.shift());
}
function median(rows, key) {
  return rows.map(row => row[key]).sort((a, b) => a - b)[Math.floor(rows.length / 2)];
}
const summary = modes.map(mode => {
  const rows = runs.filter(row => row.mode === mode);
  return { mode, ...Object.fromEntries(["attempts", "errors", "hits", "cacheSize", "elapsedMs", "allocatedMiB"].map(
    key => [key, median(rows, key)])) };
});
console.log(JSON.stringify({ summary, runs }, null, 2));
