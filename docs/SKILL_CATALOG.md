# Recipe discovery and validation metadata

The recipes themselves are listed in [RECIPES.md](RECIPES.md). This page describes how `civil3d_skills` finds and returns them, how a recipe runs by name, the task guides served next to them, and the API lookup.

`civil3d_skills` keeps the same `list`, `search`, `get` and `api_lookup` actions and the same three-tool public interface. Catalogue `list`, `search` and `get` never execute a template or connect to a drawing; the separate `api_lookup` action still reads metadata through the connected Civil host, and the `status` action reads only the health replies of the running instances to report versions and active drawings. The server can also run known recipes by name or accept a custom script.

The [results guide](USAGE.md#reading-a-snapshot-without-another-drawing-call)
explains `action: "result"`. It reads rows from a previous output by `resultRef`
without running a script, opening the drawing or changing the active document.

## Find the required operation

Search ranks matches within the optional category. It ignores case, accents, separators,
standalone numbers and common filler words. Engineering notation such as `1+850` contributes
the term `station`. The ranker recognizes plurals, common Hungarian endings and compounds such
as `nyomtervátmenetek`. The forms `hossz-szelvény`, `hossz szelveny` and `HOSSZ–SZELVÉNY`
find the same recipes. Exact normalized names lead, followed by exact aliases. Matches in names
and task phrases carry more weight than mentions in parameter descriptions. Read or edit intent
influences ranking only. Nothing runs as part of search.

On `list` and `search`, set `requiresWrite: false` for read recipes or
`requiresWrite: true` for write recipes. Omit the field for both. The filter
applies before ranking and paging, so a matching write cannot displace a partial
read match in a read-only search. For example,
`{"action":"search","query":"surface elevation","requiresWrite":false,"view":"card"}`.
This filters catalogue metadata only. It has no effect on tool permissions.

When no recipe matches every search term, the page adds `partial: true`, `matchedWords` and
`queryWords`. Counts refer to distinct normalized terms. The page-level `matchedWords` is the
best coverage across the search. A strong match on one fewer term can appear as well, even
in first place. Such a result has its own `matchedWords`. This lets a name or task phrase
outrank a passing mention in several parameter notes. Without any match the page is empty.
Search ranks text and cannot assess whether a task is feasible.

Examples include `hossz-szelvény`, `keresztszelvény`, `cross section`, `közmű` and `mennyiség`. A match identifies a possible operation, not a complete engineering method: the pipe-network recipe is gravity QC, the quantity recipes read existing results, and profile/view creation has specific input and validation limits.

When the operation is familiar, use its stable name and parameters directly. For discovery,
`{"action":"search","query":"corridor targets","view":"card","limit":3}` returns parameters,
defaults and evidence on the first result of the page and short summaries for the rest. The
default page size is five for search and twenty for list. Both support up to fifty. Use
`get` for more detail or adapt C# directly when the available recipes do not fit.

## Response fields

Use `nextCursor` unchanged with the same action and filters. Cursors contain a position and short
fingerprints of the filters and ordered matching metadata. They remain short even for long
questions. If the matching catalogue changed or the server was upgraded, restart at page one.

Pagination fields remain. `list` and `search` pages are compact by default: `name`, `category`, `description`, `requires_write`, `run_by_name` and `guides`, so that inspection and authoring results are distinguishable before retrieving code. `view: "full"` returns the longer pages with `parameters` (list only), `workflow_tags`, `tested_civil_version` and `validation_summary`; the parameter card carries the evidence fields too.

| Added field | Meaning | Returned by |
| --- | --- | --- |
| `aliases` | Specific Hungarian/English task phrases used by the search index. | `get`; omitted from pages to keep discovery compact. |
| `workflow_tags` | A small set of task roles, such as `drawing_view`, `quantity_read` or `source_state`. | `get`; `list` and `search` with `view: "full"`. |
| `tested_civil_version` | Civil version covered by the recorded checks, including offline API compilation. It is not a live certification. | `get` (also the card); `list` and `search` with `view: "full"`. |
| `validation_summary` | Short scoped evidence and remaining limitations. Read the body for the full evidence. | `get` (also the card); `list` and `search` with `view: "full"`. |
| `verify_after` | Optional check after an applied write. Backticked recipe names identify available reads. | `get`, including cards, and the leading card in `search` with `view: "card"`. |
| `no_preview` | Why a run by name refuses `preview`, and what to use instead. For a write whose effect partly stays in the open drawing after it is taken back. | `get`, including cards. |
| `run_by_name` | Whether the recipe can run by name with bound parameters (see below). | `list`, `search`, `get`. |
| `guides` | URIs of the MCP skills (`skill://<name>/SKILL.md`, see [task guides](#task-guides-mcp-skills-extension)) that name this recipe: the order of work and the reading of the answers for its task. Read as a resource, or with `action: "guide"` and `<name>` as `topic`. Present only when a skill names the recipe. | `list`, `search`, `get` (also the card). |

Absent or invalid string evidence fields are `null`, meaning unknown; absent or invalid alias/tag arrays are empty. The loader does not infer live, saved or reopened success from an action name, the version, or a successful run. The read/write flag does not replace drawing guards, authorized scope, backups or independent saved-state checks.

The reviewed catalogue is compiled against Civil 3D 2025 API metadata. Some recipes have only an empty-fixture live check, some have a scoped data-bearing save/readback or reopen, and `create_surface_profile_view` has offline evidence while live creation/save/reopen remain unverified. These distinctions are intentionally visible on the card, before loading the full code.

Clients should tolerate additional metadata fields and follow `nextCursor`. Restart the server to pick up server code changes. Some recipes require matching plugin features, including `rejectWrite` for catalogue edits.

## Run a recipe by name

A recipe whose `run_by_name` is `true` does not have to be fetched and sent back as code. If the inputs are unfamiliar, read its card with `get` and `view: "card"`. Call `civil3d_query` (read recipes) or `civil3d_execute` (write recipes) with `skill` set to its name and `params` holding the values instead of `code`. The Node server binds the values into the reviewed template and sends that code; drawing guards, idempotency keys, save options and audit events behave exactly as for code sent directly. A write recipe is refused by `civil3d_query`.

Binding replaces only the default of each parameter's declaration, and every value becomes a C# literal, so a value can never add code. Unknown parameter names, a missing required parameter or a value of the wrong type is refused before anything reaches Civil 3D; an omitted optional parameter keeps the template default. A missing required parameter is reported together with one line that names every parameter of the recipe with its type, whether it is required, and its default, so the next call can be complete. Row parameters (tuple arrays) such as `samplePoints` accept objects with exactly the tuple's field names (`{"x": 1, "y": 2}`) or positional arrays (`[1, 2]`). Plain list parameters accept an array of values of the list's item type (`[0, 20, 40]` for a `double[]`).

A template is runnable by name when every parameter in its frontmatter is declared exactly once at the start of a top-level line as `var`, `string`, `int`, `long`, `double` or `bool` with a single literal default (`"text"`, `100`, `0.0`, `double.NaN`, `true`), as rows, `var name = new (double x, double y)[] { };`, or as a plain list, `var name = new double[] { };` (item type `string`, `int`, `long`, `double` or `bool`; the default may hold literals of that type). Other recipes stay available through `get` and adapted code.

`get` has three sizes. Without further input it returns the whole recipe and template. Use
`includeCode: false` for scope, limits and result notes when a side effect or an assumption
is unclear. `view: "card"` gives the name, description, write scope and evidence. Parameters
include their type, required flag, optional default, row fields and a short description.
Types, defaults and fields come from the template itself. A known recipe can run directly.

The write card's `verify_after` is a suggestion for checking the intended effect independently.
Adapt it to the drawing and controls. A preview is rolled back, so new handles in it expire.
Verification of geometry and confirmation of a disk save are separate checks.

### Passing raw stations between reads

When a parameter card says `accepts_station_key: true`, pass a number or copy a raw
`stationKey`, `startKey` or `endKey` string unchanged. A list can mix the two.
For example, `"stations": ["312.1234567890123", 330]` preserves the first station
even when the inline numeric column was rounded. Use keys from the same axis and
stationing. A displayed station such as `0+312.12` needs interpretation first.

The optional frontmatter flag applies to `double` and `double[]` inputs. The binder
checks the digits against a finite round-trip representation before generating the
same numeric C# literal it would for a JSON number. Other fields, including tolerances
and reported stations, keep their original types.

### Repeated reads with different inputs

The server still sends and hashes the complete C# with its literal arguments.
For a named query it also gives the plugin the names of supplied parameters.
Recent plugins can reuse one compiled script across different values of the
same typed inputs. Each call gets fresh arguments, a fresh context and a
fresh result. A change to the recipe body, a default left in the code,
the parameter types or the loaded assemblies changes the compiled key.
Omitting a parameter and supplying its default can therefore use two entries.

The plugin extracts simple scalar, array and tuple-array literals only.
Unsupported declarations keep their literal source. If the generated form
fails to compile, the plugin tries the original source before running anything.
A runtime failure never triggers another execution. Older plugins can ignore
the hint. Free C# and writes keep the original exact-source cache. Set
`CIVIL3D_MCP_QUERY_CACHE=literal` and restart the server to compare.

## Authoring the optional frontmatter

The existing lightweight parser is retained. New discovery fields use JSON-compatible inline YAML: string arrays and quoted single-line strings (or `null`). No new YAML dependency is installed.

```yaml
aliases: ["terep hossz-szelvény", "TIN surface profile view"]
workflow_tags: ["drawing_view", "modeling"]
tested_civil_version: "2025"
validation_summary: "Offline compilation checked. Live creation, save and reopen unverified."
```

Arrays are limited to eight nonempty strings of at most 100 characters. Version strings are limited to 40 characters and summaries to 280. Unicode control characters (category `Cc`), incorrect types or invalid JSON are treated as unknown/empty instead of creating a validation claim or dropping an otherwise valid legacy recipe. Keep authored aliases and summaries shorter than these limits and preserve the detailed evidence in the recipe body.

## Task guides (MCP Skills extension)

Besides the recipes, the server ships a few skills in the sense of the MCP Skills extension (`io.modelcontextprotocol/skills`): short instructions that tell an assistant which recipes answer which kind of question, and in what order. A client that supports the extension shows their names and descriptions without any call and loads the text when the task needs it; other clients see them as MCP resources (`skill://<name>/SKILL.md`), and the `civil3d_skills` catalogue works as before for every client. Since the clients tried so far (Claude Code 2.1.332, Codex CLI 0.172.0) do not show the skills by themselves, a recipe that a skill names carries that skill's URI in `guides` in `list`, `search` and `get` replies, so assistants can consult a task guide when useful. For a client that cannot read MCP resources, `civil3d_skills` with `action: "guide"` and the skill's name as `topic` returns the same text.

They live in `mcp-skills/<name>/SKILL.md` (frontmatter `name` equal to the folder name, and `description`) and are installed with the server, so they always match its recipes; a test fails when a skill names a recipe that is not in the catalogue. A skill holds no C#: code stays in the recipes. Shipped now: `civil3d-corridor-reading`, `civil3d-cross-sections`, `civil3d-surfaces` and `civil3d-alignments-profiles`.

The server uses the MCP TypeScript SDK v2 (`@modelcontextprotocol/server`) and answers both a client of the 2025 protocol and one that asks for revision 2026-07-28 from the same process.

## API lookup

`civil3d_skills` with `action: "api_lookup"` is a bounded, read-only search of public type and member names and signatures in the allowlisted Civil 3D host assemblies that are already loaded. It does not load assemblies, run C# code, or access the active drawing. Supply a query and optionally an assembly, namespace prefix, and result limit. Matches come grouped under their type (`types: [{assembly, type, members}]`, a type without `members` is a match on the type itself; `view: "full"` gives the flat list). The best match comes first: the type named exactly by a query word, then a member named exactly so, then types that start with the word, before the remaining matches in alphabetical order. Besides the core assemblies the search reads the pressure-pipe and data-shortcut assemblies when Civil 3D has loaded them.
