import type { SkillFile } from "./skillsTool.js";

interface SearchResult {
  skills: SkillFile[];
  partial?: { matchedWords: number; queryWords: number };
}

function normalize(text: string): string {
  return text.normalize("NFD").replace(/\p{M}/gu, "").toLowerCase()
    // Engineering station notation is itself a useful word in a request.
    .replace(/\b\d+\+\d{2,}(?:[.,]\d+)?\b/g, " station ")
    .replace(/[^\p{L}\p{N}]+/gu, " ").trim()
    .replace(/\bhossz szelveny/g, "hosszszelveny")
    .replace(/\bkereszt szelveny/g, "keresztszelveny")
    .replace(/\b(nyomterv|korridor)(atmenet|regio|cel|alapvonal)/g, "$1 $2")
    .replace(/\b(terep|nyomterv|korridor)(felulet|modell|magassag)/g, "$1 $2")
    .replace(/\b(kereszt|oldal)eses[a-z]*\b|\bcross (?:fall|slope)s?\b/g, "crossfall")
    .replace(/\b(mintakeresztszelveny|alkotoelem|nyomvonal|tengely)(nev|tipus|stilus|hossz|magassag)/g, "$1 $2")
    .replace(/\b(?:sample lines?|mintavonal[a-z]*)\b/g, "sampleline")
    .replace(/\b(?:center|centre) lines?\b/g, "centerline")
    .replace(/\bfed(?:i|ik|nek)? at\b/g, "overlap")
    .replace(/\b(?:hozz(?:al)? letre|keszits(?:el)?)\b/g, "create")
    // Keep both concepts in compounds like "szélességcél". Splitting
    // before stem matching avoids treating it as any mention of width.
    .replace(/\b(szelesseg|eltolas|magassag|szint|felulet)(?:i? )?cel[a-z]*\b/g, "$1 target")
    .replace(/\bx y\b/g, "xy");
}

// Small, explicit vocabulary of Civil terms with common Hungarian inflections.
// Match only word starts. In particular a sample line, a section, a station
// and an assembly are four different objects. Task phrases live in aliases.
const families: [RegExp, string][] = [
  [/^single$/, "one"],
  [/^(?:make|build|created?|letrehozas.*)$/, "create"],
  [/^(?:centreline|centerline)$/, "alignment"],
  [/^(?:terrain|terep)$/, "terrain"],
  [/^(?:alapvonal|baseline)/, "baseline"],
  [/^(?:atmenetiiv|clothoid)/, "spiral"],
  [/^(?:atmenet|transition)/, "transition"],
  [/^(?:tervezett|design)$/, "design"],
  [/^(?:meglevo|existing)$/, "existing"],
  [/^(?:elavult|stale|outdated)$/, "stale"],
  [/^(?:kivalaszt|kijelol)|^(picked|selected|selection)$/, "selected"],
  [/^(?:object|objektum)/, "object"],
  [/^(?:entity|entities)$/, "object"],
  [/^(?:affect|erint|hatas|impact)/, "impact"],
  [/^(?:valtoz|megvaltoz|modosit)|^(?:changing|changes?|changed|edits?)$/, "change"],
  [/^(?:hianyz|missing)/, "missing"],
  [/^(?:hozzarendel|assignment|mapping)/, "mapping"],
  [/^(?:length|hossz(?:a|u|ak|at|$))/, "length"],
  [/^(?:utmodell|utszakasz|road)/, "road"],
  [/^(?:szakasz|interval)/, "range"],
  [/^(?:nev|nevei|neveket|neveit|neve|names?)$/, "name"],
  [/^levels?$/, "elevation"],
  [/^(nyomterv|korridor)/, "corridor"],
  [/^(nyomvonal|tengely)/, "alignment"],
  [/^(hosszszelveny|profil)/, "profile"],
  [/^(mintakeresztszelveny|szerelveny)/, "assembly"],
  [/^(alszerelveny|alkotoelem)/, "subassembly"],
  [/^oldal(?:on|i|an|anak|at|ra|rol|nal|hoz|akat)?$/, "side"],
  [/^(rossz|hibas|wrong)$/, "wrong"],
  [/^keresztszelveny/, "section"],
  [/^(szelveny|chainage)/, "station"],
  [/^(kulpont|eltolas)/, "offset"],
  [/^(celhozzarendel|celkioszt|celobjektum|celpont|target)/, "target"],
  [/^regio/, "region"],
  [/^ujraepit/, "rebuild"],
  [/^frissit/, "refresh"],
  [/^forras/, "source"],
  [/^szamol|^darabszam/, "count"],
  [/^klotoid/, "spiral"],
  [/^sugar(a|u|ak|at|$)|^ivsugar|^radii$/, "radius"],
  [/^hasznal/, "usage"],
  [/^szelesseg/, "width"],
  [/^(magassag|height)|^szint$/, "elevation"],
  [/^felulet/, "surface"],
  [/^terfogatfelulet/, "volumesurface"],
  [/^terfogat/, "volume"],
  [/^bevagas/, "cut"],
  [/^toltes/, "fill"],
  [/^hatar(vonal|ok|on|a|$)/, "boundary"],
  [/^(?:atfed|overlap)/, "overlap"],
  [/^hezag/, "gap"],
  [/^link(je|ek|et)/, "link"],
  [/^pont(ok|ot|jai|ja|ban|hoz|nal|kent|bol|$)/, "point"],
  [/^(ellenoriz|ellenorz|audit)/, "audit"],
  [/^adathivatkoz/, "dref"],
  [/^adatkapcsolat/, "adatkapcsolat"],
  [/^kulcs/, "key"],
  [/^geometria/, "geometry"],
  [/^lap(ok|on|hoz|ra|$)/, "sheet"],
  [/^nezet/, "view"],
  [/^rajz(o|b|u|t|$)/, "drawing"],
];

function term(word: string): string {
  for (const [pattern, concept] of families) {
    if (pattern.test(word)) return concept;
  }
  if (word.endsWith("ies") && word.length > 4) return word.slice(0, -3) + "y";
  if (word.length >= 4 && !/(ss|us|is)$/.test(word)) return word.replace(/s$/, "");
  return word;
}

const filler = new Set((
  "a an the of to for by at and with on in from is are do does i this please how what which where no such " +
  "get show including include includes me can you give " +
  "am could would should will have has be been my these those their we it its tell between every " +
  "az es egy ezen ez azt van vannak hol hogy milyen melyik melyek mennyi hany osszes kerem mutasd " +
  "egyik egyes megadott adott meg fel le e mi mely mik ha ebben ennel szerint"
).split(" "));

function terms(normalized: string): string[] {
  return [...new Set(normalized.split(" ").filter(word =>
    word && !filler.has(word) && !/^\d+$/.test(word)
  ).map(term))];
}

// Intent breaks close calls. It never removes a read or a write from a page.
function preferredScope(query: string): boolean | undefined {
  if (/\b(mennyi|melyik|melyek|milyen|hol|hany|szukseges|szamold|ellenorizd|mutasd|list|which|read|check|show|count|find|what|where|tell)\b/.test(query)) return false;
  if (/^(create|build|make|add|replace|delete|rename|rebuild|insert|epitsd|frissitsd|nevezd|torold)\b/.test(query)) return true;
  return undefined;
}

function indexTerms(skill: SkillFile) {
  const m = skill.metadata;
  const name = normalize(m.name);
  const aliases = m.aliases.map(normalize);
  // The strongest occurrence wins. Repeating a word in many parameters
  // must not beat its occurrence in a name or an authored alias.
  const weights = new Map<string, number>();
  const fields: [string, number][] = [
    [name, 10],
    [aliases.join(" "), 7],
    [normalize(m.workflow_tags.join(" ")), 5],
    [normalize(m.description), 4],
    [normalize(m.category), 3],
    [normalize(m.parameters.map(p =>
      p.name + " " + p.name.replace(/([a-z])([A-Z])/g, "$1 $2") + " " + (p.description ?? "")
    ).join(" ")), 2],
  ];
  for (const [text, weight] of fields) {
    for (const token of terms(text)) if (!weights.has(token)) weights.set(token, weight);
  }
  // Abbreviated words may match at a word boundary. Incidental substrings
  // like TIN in existing, ETW in network or get in target do not count.
  const allText = " " + fields.map(([text]) => text).join(" ");
  return { name, aliases, weights, allText };
}

// Each parsed file is private to the catalogue and replaced when its text
// changes. Removed and superseded files must not be retained by this index.
const index = new WeakMap<SkillFile, ReturnType<typeof indexTerms>>();

function score(skill: SkillFile, query: string, words: string[], write: boolean | undefined) {
  let entry = index.get(skill);
  if (!entry) {
    entry = indexTerms(skill);
    index.set(skill, entry);
  }
  const { name, aliases, weights, allText } = entry;
  let matched = 0;
  let relevance = 0;
  for (const word of words) {
    const weight = weights.get(word) ?? (word.length >= 3 && allText.includes(" " + word) ? 1 : 0);
    if (!weight) continue;
    matched++;
    relevance += weight;
  }
  const exact = query === name ? 2 : aliases.includes(query) ? 1 : 0;
  if (write === skill.metadata.requires_write) relevance += 6;
  if (matched === 1 && /^(list |.* (summary|inventory)$)/.test(name)) relevance += 2;
  // Prefer a specific short name over one with additional unrelated terms.
  relevance += 1 / name.split(" ").length;
  return { skill, matched, relevance, exact };
}

/** Rank before slicing pages. Equal scores retain deterministic catalogue order. */
export function searchSkills(skills: SkillFile[], text: string): SearchResult {
  const query = normalize(text);
  const words = terms(query);
  if (!words.length) return { skills: [] };
  const intent = preferredScope(query);
  const scored = skills.map(skill => score(skill, query, words, intent));
  const matched = scored.reduce((best, item) => Math.max(best, item.matched), 0);
  if (!matched) return { skills: [] };
  const closest = scored.filter(item => item.matched === matched)
    .sort((a, b) => b.exact - a.exact || b.relevance - a.relevance);
  return {
    skills: closest.map(item => item.skill),
    ...(matched < words.length ? { partial: { matchedWords: matched, queryWords: words.length } } : {}),
  };
}
