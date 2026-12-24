/** Lists that a recipe pages item by item: the next page starts at the offset
 * plus the items listed. A cut list hands out fewer than the recipe counted,
 * so its own next offset would jump over the rest.
 */
interface Page { list: string; next: string; total: string; offset?: string; listed?: string; complete?: string }
const PAGES: Record<string, Page[]> = {
  corridor_target_audit: [{ list: "targetMappings", next: "nextTargetOffset", total: "targetMappingTotal", offset: "targetOffset", listed: "targetMappingsReturned" }],
  corridor_transition_audit: [
    { list: "entries", next: "nextTransitionOffset", total: "matching" },
    { list: "overlaps", next: "nextOverlapOffset", total: "candidateOverlaps" },
  ],
  corridor_section_check: [{ list: "findings", next: "nextFindingOffset", total: "findingCount", listed: "findingsListed", complete: "findingsComplete" }],
  change_impact: [{ list: "edges", next: "nextEdgeOffset", total: "edgeCount", offset: "edgeOffset" }],
  compare_profile_to_surface: ["rows", "runs"].map((list) => ({ list, next: "nextRowOffset", total: "total", offset: "rowOffset", listed: "delivered" })),
  compare_with_template: [{ list: "rows", next: "nextRowOffset", total: "findingTotal", offset: "rowOffset", listed: "rowsDelivered" }],
  as_built_check: [{ list: "rows", next: "nextRowOffset", total: "rowTotal", offset: "rowOffset", listed: "rowsDelivered" }],
};

/** A serializer limit can fall inside an otherwise complete station. Keep
 * the original truncation report, full-result file and measured scan totals.
 * Only named recipe shapes opt in. Never rewrite a caller's C# result.
 */
export function deliverSections(skill: string | undefined, reply: unknown): unknown {
  if (!skill || !record(reply) || !Array.isArray(reply.truncated) || !reply.truncated.length || !record(reply.result))
    return reply;
  const result = reply.result;
  const cuts = reply.truncated.map((entry) => record(entry) && typeof entry.path === "string" ? entry.path : "$");
  const cut = (field: string) => cuts.some((path) =>
    path === "$" || path === "$." + field || path.startsWith("$." + field + "[") || path.startsWith("$." + field + "."));

  // If the serializer cut an item, withhold that item and the following ones
  // so every visible row is complete and the page is a consecutive prefix.
  function whole(field: string, rows: unknown[]): unknown[] {
    let keep = rows.length;
    for (const path of cuts) {
      if (path === "$") return [];
      const start = "$." + field + "[";
      if (!path.startsWith(start)) continue;
      const index = Number.parseInt(path.slice(start.length), 10);
      if (!Number.isInteger(index) || index < 0) return [];
      keep = Math.min(keep, index);
    }
    return rows.slice(0, keep);
  }

  const shortened: Record<string, unknown> = {};
  for (const page of PAGES[skill.toLowerCase()] ?? []) {
    const listed = result[page.list];
    if (!cut(page.list) || (listed !== undefined && !Array.isArray(listed))) continue;
    const kept = whole(page.list, listed ?? []);
    const entry = (reply.truncated as unknown[]).find((item) => record(item) && item.path === "$." + page.list);
    const before = record(entry) && typeof entry.total === "number" ? entry.total : count(listed);
    // The last page has no next offset; it ends at the total.
    const start = page.offset ? result[page.offset] : Number(result[page.next] ?? result[page.total]) - before;
    const known = typeof start === "number" && Number.isInteger(start) && start >= 0;
    Object.assign(shortened, {
      [page.list]: kept, [page.next]: known && kept.length > 0 ? start + kept.length : null,
      ...(page.listed ? { [page.listed]: kept.length } : {}), ...(page.complete ? { [page.complete]: false } : {}),
      hint: "This page was cut to fit the reply. Go on with the next offset given here, which counts the listed items only, "
        + "or narrow the request when there is none. Totals and counts still cover what was read.",
    });
  }
  if (Object.keys(shortened).length > 0) return { ...reply, result: { ...result, ...shortened } };

  switch (skill.toLowerCase()) {
    case "section_inventory": {
      const groupsCut = cut("groups"), linesCut = cut("sampleLines");
      if (!groupsCut && !linesCut) break;
      const groups = Array.isArray(result.groups) ? whole("groups", result.groups) : [];
      const lines = Array.isArray(result.sampleLines) ? whole("sampleLines", result.sampleLines) : [];
      return { ...reply, result: {
        ...result,
        ...(groupsCut ? { groups, groupsReturned: groups.length, groupsTruncated: true,
          nextGroupOffset: null, retryGroupOffset: result.groupOffset ?? 0 } : {}),
        ...(linesCut ? { sampleLines: lines, returned: lines.length, truncated: true,
          nextLineOffset: null, retryLineOffset: result.lineOffset ?? 0 } : {}),
        hint: "Details were cut. Retry with smaller groupLimit or limit. Zero suppresses that page.",
      } };
    }
    case "road_locator":
    case "material_list_inventory":
    case "material_quantity_report": {
      const lists = skill.toLowerCase() === "material_list_inventory";
      const location = skill.toLowerCase() === "road_locator";
      const field = location ? "candidates" : lists ? "materialLists" : "rows";
      if (!cut(field)) break;
      const data = result[field];
      const rows = Array.isArray(data) ? whole(field, data) : [];
      return { ...reply, result: {
        ...result, [field]: rows, returned: rows.length, truncated: true,
        ...(location ? { nextCandidateOffset: null, retryCandidateOffset: result.candidateOffset ?? 0 }
          : lists ? { nextListOffset: null, retryListOffset: result.listOffset ?? 0 }
          : { nextRowOffset: null, retryRowOffset: result.rowOffset ?? 0 }),
        hint: "This page was cut. Retry with a smaller limit or inspect a complete fullResult.",
      } };
    }
    case "road_samples": {
      if (!cut("rows") && !cut("columns")) break;
      const rows = !cut("columns") && Array.isArray(result.rows) ? whole("rows", result.rows) : [];
      return { ...reply, result: {
        ...result, rows, rowsDelivered: rows.length, rowsComplete: false,
        nextRowOffset: null, retryRowOffset: result.rowOffset ?? 0,
        hint: "Totals cover the requested samples. Repeat this page with a smaller limit or inspect a complete fullResult.",
      } };
    }
    case "code_set_style_inventory":
    case "corridor_code_inventory": {
      // A context index, part number or surface reference alone is meaningless.
      // Even a cut inside a single label can change the identity of the item.
      const indices = ["contexts", "parts", "surfaces"].filter(field => field in result || cut(field));
      const brokenIndex = cut("columns") || indices.some(cut);
      const rows = !brokenIndex && Array.isArray(result.rows) ? whole("rows", result.rows) : [];
      return { ...reply, result: {
        ...result, rows, rowsComplete: false, nextStationOffset: null, nextRowOffset: null,
        ...Object.fromEntries(indices.filter(cut).map(field => [field, []])),
        ...(cut("columns") ? { columns: [] } : {}),
        retryRowOffset: result.rowOffset ?? 0, retryStationOffset: result.stationOffset ?? 0,
        hint: "Code evidence cut. Narrow kind, codes or subassembly, reduce limit, or inspect a complete fullResult.",
      } };
    }
    case "corridor_applied_section":
      if (!cut("subassemblies")) break;
      return { ...reply, result: {
        ...result, geometryComplete: false, itemsListed: 0, subassemblies: [],
        hint: "Section geometry exceeded the reply limit. Narrow codeFilter or inspect a complete fullResult.",
      } };
    case "road_section":
    case "corridor_points_by_code": {
      if (!cut("rows") && !cut("columns")) break;
      const rows = !cut("columns") && Array.isArray(result.rows) ? whole("rows", result.rows) : [];
      const items = rows.reduce<number>((total, row) => {
        if (Array.isArray(row)) return total + count(row[5]) + count(row[6]);
        return record(row) ? total + count(row.points) + count(row.shapes) : total;
      }, 0);
      return { ...reply, result: {
        ...result, rows, ...(skill.toLowerCase() === "corridor_points_by_code" ? { itemsListed: items } : {}),
        rowsDelivered: rows.length, rowsComplete: false,
        nextStationOffset: null, retryStationOffset: result.stationOffset ?? 0,
        hint: "Scan totals include withheld rows. Repeat this page with fewer stations or codes, or inspect a complete fullResult.",
      } };
    }
    case "add_sample_line_stations_to_corridor": {
      const readbackCut = cut("stationPlan") || cut("sampleLineHandlesByRow");
      const additionsCut = cut("planned");
      if (!readbackCut && !additionsCut) break;
      const plan = Array.isArray(result.stationPlan) ? whole("stationPlan", result.stationPlan) : [];
      const handles = Array.isArray(result.sampleLineHandlesByRow) ? whole("sampleLineHandlesByRow", result.sampleLineHandlesByRow) : [];
      const keep = Math.min(plan.length, handles.length);
      return { ...reply, result: {
        ...result,
        ...(readbackCut ? { stationPlan: plan.slice(0, keep), sampleLineHandlesByRow: handles.slice(0, keep),
          stationPlanComplete: false, nextPlanOffset: null } : {}),
        ...(additionsCut ? { planned: Array.isArray(result.planned) ? whole("planned", result.planned) : [],
          plannedComplete: false, nextAdditionOffset: null } : {}),
        hint: "Plan page cut. Inspect the full result if available. Use planOnly with preview and a smaller planLimit for a fresh plan. Do not repeat the write.",
      } };
    }
  }
  return reply;
}

function record(item: unknown): item is Record<string, unknown> {
  return typeof item === "object" && item !== null && !Array.isArray(item);
}
function count(item: unknown): number {
  return Array.isArray(item) ? item.length : 0;
}
