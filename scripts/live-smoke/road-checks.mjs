// Engineering controls for the generated fixture. All calls are read-only and
// go through the smoke driver's pinned connection and normal stop-on-loss rule.

function requireValue(ok, message) {
  if (!ok) throw new Error(message);
}

function near(value, expected, tolerance, field) {
  requireValue(Number.isFinite(value) && Math.abs(value - expected) <= tolerance,
    field + " was " + value + ", expected " + expected + " within " + tolerance);
}

function validKey(key) {
  return typeof key === "string" && /^[a-f0-9]{64}$/i.test(key);
}

// Straight first leg and constant incoming grade. Civil uses a positive
// offset on the right, looking along increasing raw station.
function checkGrid(values, { pvis, vertices, ground, start }) {
  const [[x0, y0], [x1, y1]] = vertices;
  const length = Math.hypot(x1 - x0, y1 - y0);
  const ux = (x1 - x0) / length;
  const uy = (y1 - y0) / length;
  const [[a, za], [b, zb, curve]] = pvis;
  requireValue(length > 75 && b - curve / 2 > start + 75, "The controls must precede the first curve");
  requireValue(values.length === 6, "Expected both offsets at each of three stations");
  for (const [index, [row, station, offset, x, y, profile, surface, issues]] of values.entries()) {
    const distance = 25 * (1 + Math.floor(index / 2));
    const side = index % 2 === 0 ? -3 : 3;
    const east = x0 + ux * distance + uy * side;
    const north = y0 + uy * distance - ux * side;
    requireValue(row === index && !issues, "Missing or out-of-order grid row " + index);
    near(Number(station), start + distance, 1e-8, "raw station");
    near(offset, side, 1e-8, "signed offset");
    near(x, east, 0.00001, "easting");
    near(y, north, 0.00001, "northing");
    near(profile, za + (start + distance - a) * (zb - za) / (b - a), 0.00001, "axis profile");
    near(surface, ground(east, north), 0.0006, "TIN plane at offset point");
  }
}

// Identify the top of the two mirrored BasicLane parts by geometry first.
// Point and link namespaces differ (Tető is both a point and a link).
// Never select a bedding code by prefix or the first label in a code list.
function commonCode(groups, preferred, field) {
  const lower = code => code.toLowerCase();
  const common = [...new Set(groups[0].map(lower))]
    .filter(code => groups.every(group => group.some(c => lower(c) === code)));
  const known = common.filter(code => preferred.includes(code));
  const options = known.length ? known : common;
  requireValue(options.length === 1, "No unique common " + field + " code: " + JSON.stringify(common));
  return groups[0].find(c => lower(c) === options[0]);
}

function stockLanes(row, section, details) {
  requireValue(Number.isFinite(row.profileElevation), "No profile elevation for the crown check");
  const parts = section.subassemblies;
  const isCrown = (offset, elevation) =>
    offset === 0 && Number.isFinite(elevation) && Math.abs(elevation - row.profileElevation) <= 0.0002;
  const lanes = [];
  for (const part of parts) {
    for (const link of part.links) {
      if (link.pointCount !== 2) continue;
      const ends = [[link.startOffset, link.startElevation], [link.endOffset, link.endElevation]];
      if (isCrown(...ends[1])) ends.reverse();
      const [[offset, crown], [outside, edge]] = ends;
      if (!isCrown(offset, crown) || !Number.isFinite(outside) || Math.abs(outside) <= 1 || !Number.isFinite(edge)) continue;
      const codes = (x, z) => part.points.filter(p => p.offset === x && p.elevation === z).flatMap(p => p.codes);
      lanes.push({ handle: part.handle, outside, crown, edge, link: link.codes,
        inner: codes(0, crown), outer: codes(outside, edge) });
    }
  }
  lanes.sort((a, b) => a.outside - b.outside);
  details.laneCandidates = lanes.slice(0, 4);
  requireValue(lanes.length === 2 && lanes[0].outside < 0 && lanes[1].outside > 0 &&
    lanes.every(lane => lane.handle) && lanes[0].handle !== lanes[1].handle,
    "Expected a unique direct top link on each of the two stock lanes");
  const innerCode = commonCode(lanes.map(lane => lane.inner), ["crown", "tető"], "inner point");
  const outerCode = commonCode(lanes.map(lane => lane.outer), ["etw", "fssz"], "outer point");
  const linkCode = commonCode(lanes.map(lane => lane.link), ["top", "tető"], "top link");
  requireValue(innerCode.toLowerCase() !== outerCode.toLowerCase(), "Indistinguishable lane point codes");
  const coded = (p, code) => p.codes.some(c => c.toLowerCase() === code.toLowerCase());
  // Independent offset and elevation measurements from the point inventory.
  const sides = lanes.map((lane, i) => {
    const side = i === 0 ? "left" : "right";
    const points = row.points.filter(p => p.subassemblyHandle === lane.handle);
    const crowns = points.filter(p => coded(p, innerCode) && p.offset === 0);
    const edges = points.filter(p => coded(p, outerCode) && (i === 0 ? p.offset < 0 : p.offset > 0));
    requireValue(crowns.length > 0 && edges.length === 1, "Missing or ambiguous stock lane points on the " + side);
    for (const p of crowns) near(p.elevation, lane.crown, 0.0001, "crown compared with link");
    const edge = edges[0];
    near(edge.offset, lane.outside, 0.0001, "edge offset compared with link");
    near(edge.elevation, lane.edge, 0.0001, "edge elevation compared with link");
    const width = Math.abs(edge.offset);
    return { side, width, slope: 100 * (edge.elevation - crowns[0].elevation) / width };
  });
  return { stationKey: row.stationKey, innerCode, outerCode, linkCode, sides };
}

function checkFresh(data, details) {
  const flags = {
    corridorOutOfDate: data.corridorOutOfDate, referenceStale: data.referenceStale,
    referenceUnavailable: data.referenceUnavailable, baselineRebuildEnabled: data.baselineRebuildEnabled,
    rebuildDisabledStations: data.rebuildDisabledStations, uncertainRegions: data.uncertainRegions,
  };
  Object.assign(details, flags);
  requireValue(flags.corridorOutOfDate === false && !flags.referenceStale && flags.referenceUnavailable === false &&
    flags.baselineRebuildEnabled === true && flags.rebuildDisabledStations === 0 && flags.uncertainRegions === 0,
    "The built measurement is stale, excluded from rebuild or has uncertain region identity");
}

function checkSource(drawing, storage, path, samePath) {
  requireValue(drawing?.storage === storage && samePath(drawing?.databaseFilename, path),
    "Unexpected source drawing for " + storage + " observations");
}

export async function inspectRoad({
  state, step, read, page, pvis, vertices, ground, saved = false, samePath,
}) {
  const { alignment, designProfile, surface, corridor, assembly } = state.handles;
  const start = state.alignment.startStation;
  const storage = saved ? "saved" : "active";
  const path = saved ? state.backupPath : state.expectedDrawing.databaseFilename;
  const source = drawing => checkSource(drawing, storage, path, samePath);

  await step(saved ? "D2" : "R10", "Design curve and tangent intersection (" + storage + ")", async ({ details }) => {
    const data = await read("profile_design_check", {
      profileHandle: designProfile, expectedAlignmentHandle: alignment, pviData: pvis,
      ...(saved && state.geometryKey ? { expectedGeometryKey: state.geometryKey } : {}),
    });
    source(data.drawing);
    const [[a, za], [b, zb, length], [c, zc]] = pvis;
    // At halfway on the symmetric parabola, quadratic Bezier weights
    // are 1/4, 1/2, 1/4. The tangent intersection itself is above the road.
    const expected = zb + length / 8 * ((zc - zb) / (c - b) - (zb - za) / (b - a));
    const mid = data.heights?.find(item => Number(item.stationKey) === b);
    Object.assign(details, { status: data.status, controls: data.checkedHeights, keyStatus: data.keyStatus,
      tangentIntersection: zb, expected, actual: mid?.actual, differences: data.differences, unavailable: data.unavailable });
    requireValue(data.status === "verified" && data.pviCount === 3 && data.checkedHeights >= 5
      && data.differences === 0 && data.unavailable === 0 && validKey(data.geometryKey),
      "Incomplete or different design profile " + JSON.stringify(data.issues?.slice(0, 3)));
    near(mid?.actual, expected, 0.00001, "curve midpoint");
    if (saved) requireValue(state.geometryKey && data.keyStatus === "same", "Saved geometry key did not match");
    else state.geometryKey = data.geometryKey;
  });

  await step(saved ? "D3" : "R11", "Three stations and two offsets (" + storage + ")", async ({ details }) => {
    const archived = saved && state.pages;
    const data = await read("road_samples", {
      alignmentHandle: alignment, profileHandle: designProfile, surfaceHandles: [surface],
      startStation: start + 25, endStation: start + 75, step: 25, offsets: [-3, 3],
      view: archived ? "archive" : "table",
    });
    source(data.drawing);
    Object.assign(details, { rows: data.totalRows, complete: data.completeRows, archive: archived, status: data.status });
    requireValue(data.status === "complete" && data.totalRows === 6 && data.completeRows === 6 && data.rowsComplete === true,
      "Sample grid is incomplete or has warnings");
    const columns = ["index", "stationKey", "offset", "x", "y", "axisProfileZ", "z:" + surface, "issues"];
    let values;
    if (archived) {
      requireValue(data.archive?.complete && data.archive.rows === 6 && data.archive.resultRef, "No complete sample archive");
      const first = await page(data.archive.resultRef, { select: columns }, 4);
      source(first.snapshot);
      requireValue(first.nextOffset === 4 && first.totalRows === 6 && first.returned === 4 &&
        first.snapshot.call === "read" && !first.snapshot.truncated && first.missingSelectedValues === 0,
        "Incorrect first archive page");
      const last = await page(data.archive.resultRef, { select: columns, offset: first.nextOffset }, 4);
      source(last.snapshot);
      requireValue(last.nextOffset == null && last.returned === 2 && last.missingSelectedValues === 0, "Incorrect last archive page");
      values = [...first.rows, ...last.rows];
      const right = await page(data.archive.resultRef, { select: ["stationKey", "offset"], where: { offset: 3 } }, 6);
      requireValue(right.indices?.join(",") === "1,3,5" && right.rows.every((r, i) =>
        r[0] === values[i * 2 + 1][1] && r[1] === 3), "Original row indices changed after selection");
    } else {
      const indices = columns.map(key => data.columns.indexOf(key));
      requireValue(!indices.includes(-1), "Sample columns missing");
      values = data.rows.map(row => indices.map(index => row[index]));
    }
    checkGrid(values, { pvis, vertices, ground, start });
    details.first = values[0];
    details.last = values.at(-1);
  });

  if (!saved) await step("R11a", "Material lists of the freshly sampled group", async ({ details }) => {
    const data = await read("material_list_inventory", { groupHandle: state.handles.lineGroup });
    Object.assign(details, { lines: data.sampleLines, lists: data.total });
    requireValue(data.alignmentHandle === alignment && data.groupHandle === state.handles.lineGroup &&
      data.sampleLines > 0 && data.sampleLines === state.sampleCount && data.total === 0 &&
      data.materialLists?.length === 0, "Expected the generated lines and no material list");
  });

  if (!state.corridor || !state.stockLanes) return;
  await step(saved ? "D4" : "R12", "Baseline, assembly and target identity (" + storage + ")", async ({ details }) => {
    const data = await read("road_context", {
      corridorHandle: corridor,
      ...(saved && state.target ? { expectedTargetKeys: [state.target] } : {}),
    });
    source(data.drawing);
    const baseline = data.baselines?.[0];
    const region = data.regions?.[0];
    Object.assign(details, { status: data.status, built: region?.built?.count, coverage: data.coverage,
      outOfDate: data.corridor?.outOfDate, baselineSelected: baseline?.needsProcessing,
      regionSelected: region?.needsProcessing, rebuildEnabled: region?.rebuildEnabled,
      verification: data.verification, assignments: data.assignments });
    requireValue(data.status === "complete" && data.corridor?.handle === corridor &&
      data.baselines?.length === 1 && data.regions?.length === 1 && baseline.alignment === alignment &&
      baseline.profile === designProfile && region.assembly === assembly && assembly && region.built?.count > 0,
      "The fixture corridor depends on a different source or has incomplete observations");
    requireValue(baseline.baselineGuid && region.regionGuid && validKey(region.mapping?.targetKey), "No region or target key");
    if (saved) requireValue(data.verification?.unchanged === 1 && data.verification?.uncheckedCount === 0 &&
      state.baseline === baseline.baselineGuid, "Backup baseline or assignments differ from the original");
    else {
      state.baseline = baseline.baselineGuid;
      state.target = [region.regionGuid, region.mapping.targetKey];
    }
  });

  if (saved) return;
  await step("R12a", "Identify the branch and station from an off-axis XY", async ({ details }) => {
    const [[a, b], [c, d]] = vertices;
    const length = Math.hypot(c - a, d - b);
    const ux = (c - a) / length;
    const uy = (d - b) / length;
    const data = await read("road_locator", { x: a + 50 * ux + 3 * uy, y: b + 50 * uy - 3 * ux, radius: 5 });
    source(data.drawing);
    const hit = data.candidates?.[0];
    Object.assign(details, { status: data.status, total: data.total, hit, diagnostics: data.diagnostics });
    requireValue(data.status === "complete" && data.total === 1 && hit?.method === "line" &&
      hit.corridorHandle === corridor && hit.alignmentHandle === alignment && hit.baselineGuid === state.baseline &&
      hit.profileHandle === designProfile && hit.regions?.includes(state.target[0]), "Wrong XY candidate");
    near(Number(hit.stationKey), start + 50, 0.00001, "projected station");
    near(hit.offset, 3, 0.00001, "projected offset");
    if (hit.built === "notBuilt" && [hit.beforeKey, hit.afterKey].some(k =>
      k != null && Math.abs(Number(k) - Number(hit.stationKey)) <= 1e-8)) {
      requireValue(typeof hit.nearBuiltKey === "string" && [hit.beforeKey, hit.afterKey].includes(hit.nearBuiltKey) &&
        Math.abs(Number(hit.nearBuiltKey) - Number(hit.stationKey)) <= 1e-8, "Missing nearby built key for the stock tangent");
    }
  });
  await step("R13", "Design profile reaches the generated corridor", async ({ details }) => {
    const data = await read("change_impact", { sourceHandles: [designProfile] });
    source(data.drawing);
    Object.assign(details, { status: data.status, count: data.affectedCorridorCount, cycles: data.cycleCount, errors: data.errors });
    requireValue(data.errors === 0 && data.cycleCount === 0 && data.affectedCorridorCount === 1 &&
      data.affectedCorridors?.[0] === corridor && data.edges.some(e => e.source === designProfile &&
        e.dependent === corridor && e.role === "profile") && validKey(data.dependencyKey), "Expected one direct profile consumer");
  });

  await step("R14", "Target coverage and empty transition set", async ({ details }) => {
    const target = await read("corridor_target_audit", { corridorHandle: corridor });
    details.targetStatus = target.status;
    requireValue(target.regionMatched === 1 && target.targetEnumerationComplete &&
      target.targetObjectOpenErrorCount === 0 && ["complete", "noMappings", "unassigned"].includes(target.status),
      "Target assignments were not fully inspected");
    const transitions = await read("corridor_transition_audit", { corridorHandle: corridor });
    details.transitionStatus = transitions.status;
    requireValue(transitions.status === "noMatch" && transitions.readErrors === 0 && transitions.inspected === 0 &&
      transitions.baselineGuid === state.baseline, "Unexpected or unreadable transitions on the stock lane");
  });

}

// Called after the existing explicit W8 rebuild and W9 settle. An in-transaction
// rebuild in F7 does not establish freshness after Civil processes dependencies.
export async function inspectBuiltLanes({ state, step, read, page, samePath }) {
  const { corridor, assembly } = state.handles;
  const start = state.alignment.startStation;
  const source = drawing => checkSource(drawing, "active", state.expectedDrawing.databaseFilename, samePath);
  let control;
  await step("R15", "Read the built lane points in the first tangent", async ({ details }) => {
    requireValue(state.baseline && state.target, "R12 did not establish the baseline and region");
    const points = await read("corridor_points_by_code", {
      corridorHandle: corridor, baselineGuid: state.baseline, startStation: start, endStation: start + 100,
    });
    Object.assign(details, { coverage: points.coverage, baselineMatches: points.baselineGuid === state.baseline,
      corridorOutOfDate: points.corridorOutOfDate, pointCodes: points.pointCodesFound,
      stationsRead: points.stationsRead, emptyStations: points.stationsWithoutMatchingPoints,
      delivered: points.rows?.length });
    requireValue(details.baselineMatches, "Unexpected point baseline after W8");
    requireValue(points.corridorOutOfDate === false, "Corridor freshness not confirmed after W8 and W9");
    requireValue(points.coverage === "complete" && points.rows?.length === points.stationsRead &&
      points.rowsComplete !== false, "Incomplete corridor point inventory");
    const row = points.rows.find(item => Number(item.stationKey) > start && Number(item.stationKey) < start + 100);
    requireValue(row, "Stock corridor has no internal station on the first tangent");
    details.stationKey = row.stationKey;
    const section = await read("corridor_applied_section", {
      corridorHandle: corridor, baselineGuid: state.baseline, station: row.stationKey, stationSnapTolerance: 0,
    });
    Object.assign(details, { geometryComplete: section.geometryComplete, sectionOutOfDate: section.corridorOutOfDate,
      sectionBaselineMatches: section.baselineGuid === state.baseline, codesAtStation: section.codesAtStation });
    requireValue(section.geometryComplete && section.corridorOutOfDate === false && details.sectionBaselineMatches &&
      section.stationKey === row.stationKey && section.assemblyHandle === assembly && row.assemblyHandle === assembly &&
      section.regions?.length === 1 && section.regions[0].regionGuid === state.target[0] &&
      row.regionGuids?.length === 1 && row.regionGuids[0] === state.target[0],
      "The applied section is incomplete, stale or comes from a different branch, region, assembly or station");
    control = stockLanes(row, section, details);
    Object.assign(details, control);
  });

  if (!control) return;
  const [left, right] = control.sides;
  const sectionInputs = {
    corridorHandle: corridor, baselineGuid: state.baseline, stations: [control.stationKey],
    innerCode: control.innerCode, outerCode: control.outerCode, linkCode: control.linkCode, leftTargetPercent: left.slope,
    rightTargetPercent: right.slope + 1, tolerancePoints: 0.03,
  };
  await step("R16", "Control crossfall and a deliberate right-side comparison difference", async ({ details }) => {
    const data = await read("road_section", { ...sectionInputs, view: "detail" });
    const row = data.rows?.[0];
    Object.assign(details, { coverage: data.coverage, station: row?.stationKey, measured: data.measured, runs: data.deviations });
    checkFresh(data, details);
    details.sides = row?.sides;
    requireValue(data.coverage === "complete" && row?.stationKey === control.stationKey && data.measured === 2 &&
      data.runCount === 1 && data.deviations?.[0]?.side === "right", "Only the right-hand comparison should differ");
    for (const expected of control.sides) {
      const side = row.sides.find(item => item.side === expected.side);
      requireValue(side?.direct === true, "No direct lane segment on the " + expected.side);
      near(side.width, expected.width, 0.0002, "lane width");
      near(side.slopePercent, expected.slope, 0.03, "outward grade");
      near(side.deltaPoints, expected.side === "left" ? 0 : -1, 0.03, "signed difference in percentage points");
    }
  });

  await step("R16a", "Check a varying design reference at the same built station", async ({ details }) => {
    const raw = Number(control.stationKey);
    // At halfway, CubicOut has traversed one eighth of a two-point change.
    const data = await read("road_section", { ...sectionInputs, view: "table",
      slopeSpans: [["right", raw - 1, raw + 1, right.slope - 0.25, right.slope + 1.75, "CubicOut"]] });
    const row = data.rows?.[0];
    const cols = data.columns?.sides ?? [];
    const measured = row?.[4]?.find(side => side[0] === "right");
    const key = cols.indexOf("targetPercent");
    const expected = measured?.[key];
    const check = data.statistics?.find(group => group.side === "right")?.schedule;
    Object.assign(details, { station: row?.[0], expected, check });
    checkFresh(data, details);
    requireValue(data.coverage === "complete" && data.measured === 2 && row?.[0] === control.stationKey &&
      data.runCount === 0 && measured?.[1] === "within" && check?.compared === 1 &&
      check.coverage === "complete" && key >= 0, "The reference span failed to override the side constant");
    near(expected, right.slope, 1e-7, "interpolated reference in percent");
  });

  await step("R17", "Recheck the station by baseline GUID and exact raw key", async ({ details }) => {
    const check = await read("corridor_section_check", {
      corridorHandle: corridor, stationPlan: [[state.baseline, control.stationKey]], stationSnapTolerance: 0,
      overlapLinkCodes: [control.linkCode], minLinkLength: 0,
    });
    Object.assign(details, { source: check.stationSource, coverage: check.coverage, checked: check.stationsChecked,
      rules: check.ruleCoverage, findings: check.findingCount });
    requireValue(check.corridorOutOfDate === false && check.ruleCoverage?.some(r =>
      r.rule === "overlap" && r.code === control.linkCode && r.stationsEvaluated === 1),
      "The chosen top-link code was not checked on a fresh corridor");
    requireValue(check.stationSource === "stationPlan" && check.stationsChecked === 1 && check.stationsEligible === 1 &&
      check.stationReadErrors === 0 && check.notCorridorStationCount === 0 && check.unmatchedPlan?.length === 0 &&
      check.coverage === "complete" && check.findingCount === 0, "The top-link check missed or flagged the control section");
  });
  if (state.compareSections) await step("R18", "Compare two independent section reads", async ({ details }) => {
    async function capture() {
      const data = await read("road_section", { ...sectionInputs, view: "archive" });
      checkFresh(data, details);
      const { archive } = data;
      requireValue(archive?.complete && archive.rows === 2 && archive.resultRef, "No complete section archive");
      return archive.resultRef;
    }
    const compareTo = await capture();
    const resultRef = await capture();
    requireValue(resultRef !== compareTo, "Expected distinct measurements");
    const data = await page(resultRef, { compareTo, distanceTolerance: 1e-6, slopeTolerancePoints: 1e-6 }, 2);
    source(data.snapshot?.before);
    source(data.snapshot?.after);
    const comparison = data.snapshot?.comparison;
    Object.assign(details, { coverage: comparison?.coverage, reviewed: comparison?.reviewed,
      changed: comparison?.changed, unknown: comparison?.unknown, reasons: comparison?.reasons,
      maxPlanShift: comparison?.maxPlanShift, stillOutside: comparison?.stillOutside });
    requireValue(comparison?.coverage === "complete" && comparison.reviewed === 2 && comparison.changed === 0 &&
      comparison.unknown === 0 && comparison.movedInPlan === 0 && Number.isFinite(comparison.maxPlanShift) &&
      comparison.maxPlanShift >= 0 && comparison.maxPlanShift <= 1e-6 &&
      comparison.stillOutside === 1 && data.returned === 1 && data.rows[0].side === "right" &&
      data.rows[0].status === "outside" && data.rows[0].changed === false, "Different geometry or missing control deviation");
  });
}
