// Deliberately simple fixture answers for the runner. These test its checks and
// control flow. None of these are evidence of native Civil behavior.
import assert from "node:assert/strict";

const baseline = "33333333-3333-3333-3333-333333333333";
const region = "44444444-4444-4444-4444-444444444444";
const geometryKey = "a".repeat(64);
const targetKey = "b".repeat(64);
export const instanceId = "d".repeat(32);
export const writeId = "c".repeat(32);
const resultRef = instanceId + "." + "e".repeat(32);

// Include a lower course, reversed left link and a second label on each top
// link. Only the upper points agree with the axis profile.
function stockParts(civil) {
  const [inner, outer, top, pave] = civil.codes ?? ["Crown", "ETW", "Top", "Pave"];
  return [-1, 1].map((dir, i) => {
    const crown = { codes: [inner], offset: 0, elevation: 101.9333 };
    const edge = { codes: [outer], offset: dir * 3.6, elevation: 101.8613 };
    const [a, b] = dir === 1 ? [crown, edge] : [edge, crown];
    return { handle: String(91 + i),
      points: [
        { ...crown, codes: [inner + "_Ágyazat"], elevation: 101.7333 },
        { ...edge, codes: [outer + "_Ágyazat"], elevation: 101.6613 },
        edge, crown,
      ],
      shapes: [{ codes: [inner, "Layer 1"], area: 0.72 }],
      links: [{ codes: dir < 0 ? [pave, top] : [top, pave], pointCount: 2, startOffset: a.offset, startElevation: a.elevation,
        endOffset: b.offset, endElevation: b.elevation },
      { codes: civil.lowerLabels ?? ["Datum"], pointCount: 2, startOffset: 0, startElevation: 101.7333,
        endOffset: edge.offset, endElevation: 101.6613 }],
    };
  });
}

function expectedLinks(civil) {
  return (civil.codes?.slice(2) ?? ["Top", "Pave"]).filter(c => !(civil.lowerLabels ?? ["Datum"]).includes(c)).sort();
}

export function roadData(civil, args) {
  const { alignment, design, surface, corridor, assembly } = civil.handles;
  const drawing = {
    databaseFilename: args.drawingFile ?? civil.active, storage: args.drawingFile ? "saved" : "active",
  };
  const make = fields => ({ success: true, drawing, ...fields });
  const params = args.params;
  const fresh = { corridorOutOfDate: false, referenceUnavailable: false,
    baselineRebuildEnabled: true, rebuildDisabledStations: 0, uncertainRegions: 0 };
  switch (args.skill) {
    case "compare_surface_elevations": {
      assert.deepEqual(params, { surfaceAHandle: surface, surfaceBHandle: civil.handles.comparison,
        samplePoints: [[1100, 2050], [1220, 2050], [1300, 2050]], tolerance: 0.001, detailLimit: 3 });
      return make({
        surfaceA: { handle: surface, isOutOfDate: false },
        surfaceB: { handle: civil.handles.comparison, isOutOfDate: false },
        total: 3, valid: 3, truncated: false, units: "Meters",
        samples: params.samplePoints.map(([x, y]) => {
          const elevationA = 101 + (x - 1000) * 0.015;
          const difference = (x - 1220) / 100;
          return { x, y, elevationA, elevationB: elevationA + difference, difference,
            statusA: "available", statusB: "available" };
        }),
      });
    }
    case "surface_volume": {
      assert.equal(params.surfaceName, "MCP_Volume");
      const { handle, drawingUnits, volumeUnits, cutFactor, fillFactor } = civil.volume;
      return {
        handle, drawingUnits, volumeUnits, cutFactor, fillFactor, isOutOfDate: false,
        baseSurfaceHandle: surface, comparisonSurfaceHandle: civil.handles.comparison,
        cutVolume: 38720, fillVolume: 25920, netVolume: -12800, fillMinusCut: -12800,
        adjustedCut: 46464, adjustedFill: 23328, adjustedNet: -23136, adjustedFillMinusCut: -23136,
      };
    }
    case "bounded_volumes": {
      const { volume, comparison, cut, fill } = civil.handles;
      assert.equal(params.volumeSurfaceHandle, volume);
      assert.deepEqual(params.boundaries, [{ handle: cut, label: "cut" }, { handle: fill, label: "fill" }]);
      return {
        success: true, complete: true, measured: 2, failed: 0, drawingUnits: "Meters", volumeUnits: "drawing units cubed",
        volumeSurface: { handle: volume, baseSurfaceHandle: surface, comparisonSurfaceHandle: comparison,
          isOutOfDate: false, cutFactor: 1.2, fillFactor: 0.9 },
        boundaries: [
          { handle: cut, label: "cut", boundaryArea: 100, cut: 120, fill: 0, net: -120, fillMinusCut: -120,
            adjustedCut: 144, adjustedFill: 0, adjustedFillMinusCut: -144 },
          { handle: fill, label: "fill", boundaryArea: 100, cut: 0, fill: 80, net: 80, fillMinusCut: 80,
            adjustedCut: 0, adjustedFill: 72, adjustedFillMinusCut: 72 },
        ],
        totals: { cut: 120, fill: 80, fillMinusCut: -40, adjustedCut: 144, adjustedFill: 72, adjustedFillMinusCut: -72 },
      };
    }

    case "profile_design_check":
      assert.equal(params.profileHandle, design);
      assert.equal(params.expectedAlignmentHandle, alignment);
      if (params.expectedGeometryKey) assert.equal(params.expectedGeometryKey, geometryKey);
      return make({
        status: "verified", geometryKey, pviCount: 3, checkedHeights: 5, differences: 0, unavailable: 0,
        keyStatus: params.expectedGeometryKey ? "same" : null, heights: [{ stationKey: "150", actual: 104.125 }],
      });

    case "road_samples": {
      assert.equal(params.profileHandle, design);
      assert.equal(params.alignmentHandle, alignment);
      assert.deepEqual(params.surfaceHandles, [surface]);
      const rows = [];
      const columns = ["index", "stationKey", "offset", "x", "y", "axisProfileZ", "z:" + surface, "issues"];
      for (let d = params.startStation; d <= params.endStation; d += params.step) {
        const angle = Math.atan2(25, 130);
        for (const offset of params.offsets) {
          const x = 1020 + Math.cos(angle) * d + Math.sin(angle) * offset;
          const y = 2000 + Math.sin(angle) * d - Math.cos(angle) * offset;
          const z = 45 + x * 0.015 + y * 0.02;
          rows.push([rows.length, String(d), offset, x, y, 100.8 + 3.4 * d / 150, z, null]);
        }
      }
      const fields = { status: "complete", rowsComplete: true, totalRows: rows.length, completeRows: rows.length };
      if (params.view === "archive") {
        civil.table = { rows, columns, drawing };
        return make({ ...fields, archive: { complete: true, rows: rows.length, resultRef } });
      }
      return make({ ...fields, rows, columns });
    }

    case "material_list_inventory":
      assert.equal(params.groupHandle, "AA12");
      return make({ alignmentHandle: alignment, groupHandle: "AA12", sampleLines: 19, total: 0, materialLists: [] });

    case "road_locator": {
      const theta = Math.atan2(25, 130);
      assert.ok(Math.abs((params.x - 1020) * Math.sin(theta) - (params.y - 2000) * Math.cos(theta) - 3) < 1e-8);
      assert.ok(Math.abs((params.x - 1020) * Math.cos(theta) + (params.y - 2000) * Math.sin(theta) - 50) < 1e-8);
      return make({ status: "complete", total: 1, candidates: [
        { method: "line", corridorHandle: corridor, alignmentHandle: alignment, baselineGuid: baseline,
          profileHandle: design, regions: [region], stationKey: "50.000000000000085", offset: 3,
          built: "notBuilt", beforeKey: "50", afterKey: "75", nearBuiltKey: "50" },
      ] });
    }

    case "road_context":
      assert.equal(params.corridorHandle, corridor);
      if (params.expectedTargetKeys) assert.deepEqual(params.expectedTargetKeys, [[region, targetKey]]);
      return make({
        status: args.drawingFile ? "partial" : "complete", corridor: { handle: corridor, outOfDate: true },
        baselines: [{ baselineGuid: baseline, alignment, profile: design }],
        regions: [{ assembly, built: { count: 15 }, regionGuid: region, mapping: { targetKey: args.drawingFile ? null : targetKey } }],
        coverage: { readErrors: args.drawingFile ? 1 : 0 },
        problems: args.drawingFile ? [{ field: "targets", key: region, reason: "notReadableFromFile" }] : [],
        verification: params.expectedTargetKeys ? { unchanged: 0, uncheckedCount: 1 } : null,
      });

    case "change_impact":
      assert.deepEqual(params.sourceHandles, [design]);
      return make({ status: "mapped", errors: 0, cycleCount: 0, affectedCorridorCount: 1,
        affectedCorridors: [corridor], dependencyKey: "1".repeat(64),
        edges: [{ source: design, dependent: corridor, role: "profile" }] });

    case "corridor_target_audit":
      return make({ regionMatched: 1, targetEnumerationComplete: true, targetObjectOpenErrorCount: 0, status: "noMappings" });

    case "corridor_transition_audit":
      return make({ status: "noMatch", readErrors: 0, inspected: 0, baselineGuid: baseline });

    case "code_set_style_inventory": {
      if (!params.styleHandle) return make({ view: "styles", coverage: "complete", errors: 0,
        total: 2, rows: [["A74", "名称"]] });
      assert.equal(params.styleHandle, "A74");
      return make({ view: "visibleItems", styleHandle: "A74", name: "名称", errors: 0, coverage: "visibleOnly",
        visibleKinds: ["shape"], total: 2, rows: [["shape", null, "DefaultItemType"], ["shape", "α", "NormalItemType"]] });
    }

    case "corridor_code_inventory": {
      assert.equal(civil.rebuilt, true);
      const parts = stockParts(civil);
      const [inner, outer, top, pave] = civil.codes ?? ["Crown", "ETW", "Top", "Pave"];
      const page = { view: params.view, coverage: "complete", rowsComplete: true, issueCount: 0 };
      if (params.view === "catalog") {
        assert.equal(params.corridorHandle, corridor);
        return make({ ...page, corridorHandle: corridor, corridorOutOfDate: false, total: 4,
          rows: [["point", inner, true], ["point", outer, true], ["link", top, true], ["link", pave, true]] });
      }
      if (params.view === "layout") {
        assert.equal(params.assemblyHandle, assembly);
        return make({ ...page, assemblyHandle: assembly, partsRead: 2, total: 0, rows: [] });
      }
      assert.equal(params.view, "built");
      assert.equal(params.baselineGuid, baseline);
      assert.deepEqual(params.stations, ["50"]);
      const rows = [];
      const contexts = parts.map((part, i) => {
        for (const kind of ["point", "link", "shape"]) {
          for (const item of part[kind + "s"]) {
            const geometry = kind === "point" ? null : kind === "shape" ? { area: [item.area, item.area] } :
              { vertices: 2, firstPointCodes: [inner], lastPointCodes: [outer] };
            rows.push([kind, item.codes, i, i ? "right" : "left", 1, 1, 1, "50", "50", null, geometry]);
          }
        }
        return { subassemblyHandle: part.handle, assemblyHandle: assembly, regionGuids: [region], rebuildEnabled: true };
      });
      return make({ ...page, ...fresh, corridorHandle: corridor, baselineGuid: baseline, stationsRead: 1,
        missingHandles: 0, contexts, rows, items: rows.length, total: rows.length, uncoded: 0 });
    }
    case "corridor_points_by_code": {
      assert.equal(civil.rebuilt, true);
      assert.equal(params.baselineGuid, baseline);
      assert.equal(params.pointCodes, undefined);
      const points = stockParts(civil).flatMap(part => part.points.map(p => ({ ...p, subassemblyHandle: part.handle })));
      return make({ coverage: "complete", baselineGuid: baseline, corridorOutOfDate: false,
        stationsRead: 1, stationsWithoutMatchingPoints: 0, pointCodesFound: [...new Set(points.flatMap(p => p.codes))],
        rows: [{ stationKey: "50", profileElevation: 101.9333, assemblyHandle: assembly, regionGuids: [region], points }] });
    }
    case "corridor_applied_section":
      assert.equal(params.stationSnapTolerance, 0);
      assert.equal(params.station, "50");
      assert.equal(params.baselineGuid, baseline);
      return make({ geometryComplete: true, corridorOutOfDate: false, baselineGuid: baseline, stationKey: "50",
        assemblyHandle: assembly, regions: [{ regionGuid: region }], subassemblies: stockParts(civil) });

    case "road_section":
      assert.equal(params.linkCode, expectedLinks(civil)[0]);
      if (params.innerCode == null) {
        assert.equal(params.view, "detail");
        assert.equal(params.outerCode, undefined);
      } else assert.deepEqual([params.innerCode, params.outerCode], (civil.codes ?? ["Crown", "ETW"]).slice(0, 2));
      assert.equal(params.exactCodes, true);
      assert.equal(params.baselineGuid, baseline);
      assert.deepEqual(params.stations, ["50"]);
      assert.ok(Math.abs(params.rightTargetPercent + 1) < 1e-8);
      assert.ok(Math.abs(params.leftTargetPercent + 2) < 1e-8);
      if (params.slopeSpans) {
        const [side, start, end, from, to, curve] = params.slopeSpans[0];
        assert.deepEqual([side, start, end, curve], ["right", 49, 51, "CubicOut"]);
        assert.ok(Math.abs(from + 2.25) < 1e-8 && Math.abs(to + 0.25) < 1e-8);
        assert.equal(params.view, "table");
        return make({ ...fresh, coverage: "complete", measured: 2, runCount: 0,
          statistics: [{ side: "right", schedule: { compared: 1, coverage: "complete" } }],
          columns: { sides: ["side", "status", "targetPercent"] },
          rows: [["50", null, [], "31", [["left", "within", -2], ["right", "within", -2]]]] });
      }
      if (params.view === "archive") {
        const key = instanceId + "." + (civil.sectionArchive ? "2" : "1").repeat(32);
        civil.sectionArchive = { key, drawing };
        return make({ ...fresh, archive: { complete: true, rows: 2, resultRef: key } });
      }
      return make({ ...fresh, linkOnly: params.innerCode == null, coverage: "complete", measured: 2, runCount: 1, deviations: [{ side: "right" }],
        rows: [{ stationKey: "50", sides: [
          { side: "left", subassembly: "91", direct: true, width: 3.6, slopePercent: -2, deltaPoints: 0 },
          { side: "right", subassembly: "92", direct: true, width: 3.6, slopePercent: -2, deltaPoints: -1 },
        ] }] });

    case "corridor_section_check":
      assert.deepEqual(params.stationPlan, [[baseline, "50"]]);
      assert.equal(params.stationSnapTolerance, 0);
      assert.equal(params.exactCodes, true);
      assert.deepEqual(params.overlapLinkCodes, expectedLinks(civil));
      assert.deepEqual(params.requiredShapeCodes, [civil.codes?.[0] ?? "Crown", "Layer 1"].sort());
      const ruleCoverage = [...params.overlapLinkCodes.map(code => ({ rule: "overlap", code, stationsEvaluated: 1 })),
        ...params.requiredShapeCodes.map(code => ({ rule: "shape", code, stationsEvaluated: 1 }))];
      return make({ corridorOutOfDate: false, ruleCoverage,
        stationSource: "stationPlan", stationsChecked: 1, stationsEligible: 1, stationReadErrors: 0,
        notCorridorStationCount: 0, unmatchedPlan: [], coverage: "complete", findingCount: 0 });
  }
}

export function readTable(civil, args) {
  if (args.slice.compareTo) {
    assert.equal(args.resultRef, civil.sectionArchive.key);
    assert.equal(args.slice.compareTo, instanceId + "." + "1".repeat(32));
    const { drawing } = civil.sectionArchive;
    return { snapshot: { before: drawing, after: drawing, comparison: {
      coverage: "complete", reviewed: 2, changed: 0, unknown: 0, movedInPlan: 0, maxPlanShift: 0, stillOutside: 1,
    } }, returned: 1, rows: [{ side: "right", changed: false, status: "outside" }] };
  }
  assert.equal(args.resultRef, resultRef);
  const { rows, columns, drawing } = civil.table;
  const { select, offset = 0, where } = args.slice;
  const indices = rows.map((r, i) => i)
    .filter(i => i >= offset && (!where || rows[i][2] === where.offset)).slice(0, args.limit);
  const last = indices.at(-1) + 1;
  return { snapshot: { ...drawing, truncated: false, call: "read" }, totalRows: rows.length,
    nextOffset: last < rows.length ? last : null, indices,
    rows: indices.map(i => select.map(key => rows[i][columns.indexOf(key)])), returned: indices.length, missingSelectedValues: 0 };
}
