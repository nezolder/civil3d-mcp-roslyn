// Optional controls for two planes crossing at X = 1220. Plan extents are
// [1000, 1400] by [1920, 2080]. Each half is a triangular prism. A 10 by 10
// square fully inside each half has volume 100 times the centre depth.
const volumeName = "MCP_Volume";
const squares = [{ x: 1100, label: "cut", cut: 120, fill: 0 }, { x: 1300, label: "fill", cut: 0, fill: 80 }];
const cutFactor = 1.2;
const fillFactor = 0.9;

function check(ok, message) {
  if (!ok) throw new Error(message);
}

function near(value, expected, field, tolerance = 0.001) {
  check(Number.isFinite(value) && Math.abs(value - expected) <= tolerance,
    field + " was " + value + ", expected " + expected + " within " + tolerance);
}

function checkAmounts(row, cut, fill, cutField, fillField) {
  near(row[cutField], cut, cutField);
  near(row[fillField], fill, fillField);
  near(row.fillMinusCut, fill - cut, "fillMinusCut");
  near(row.adjustedCut, cutFactor * cut, "adjustedCut");
  near(row.adjustedFill, fillFactor * fill, "adjustedFill");
  near(row.adjustedFillMinusCut, fillFactor * fill - cutFactor * cut, "adjustedFillMinusCut");
}

function checkSources(state, data, source) {
  const { surface, comparison, volume } = state.handles;
  check(source?.handle === volume && source.baseSurfaceHandle === surface &&
    source.comparisonSurfaceHandle === comparison, "Wrong volume surface or source order");
  check(source.isOutOfDate === false, "Volume surface not confirmed current");
  check(state.units && data.drawingUnits === state.units && data.volumeUnits === "drawing units cubed",
    "Volume units do not match the drawing");
  near(source.cutFactor, cutFactor, "cutFactor", 1e-8);
  near(source.fillFactor, fillFactor, "fillFactor", 1e-8);
}

function checkWhole(data, created, details) {
  const nativeNet = created ? data.unadjustedNet : data.netVolume;
  Object.assign(details, {
    cut: created ? data.unadjustedCut : data.cutVolume, fill: created ? data.unadjustedFill : data.fillVolume,
    adjustedCut: data.adjustedCut, adjustedFill: data.adjustedFill,
    nativeNet, adjustedNet: data.adjustedNet, fillMinusCut: data.fillMinusCut,
    adjustedFillMinusCut: data.adjustedFillMinusCut, units: data.drawingUnits,
  });
  // The explicit balances have a fixed sign. Record the native signs independently.
  checkAmounts(data, 38720, 25920, created ? "unadjustedCut" : "cutVolume", created ? "unadjustedFill" : "fillVolume");
  near(Math.abs(nativeNet), 12800, "absolute native net");
  near(Math.abs(data.adjustedNet), 23136, "absolute adjusted net");
}

// These probes describe the active drawing immediately before the two
// intermittent failures. Neither probe changes a surface or retries a write.
async function inspectPlanes(state, read, details) {
  const { surface, comparison } = state.handles;
  const control = [[1100, 102.5, 101.3], [1220, 104.3, 104.3], [1300, 105.5, 106.3]];
  const data = await read("compare_surface_elevations", {
    surfaceAHandle: surface, surfaceBHandle: comparison,
    samplePoints: control.map(([x]) => [x, 2050]), tolerance: 0.001, detailLimit: control.length,
  });
  const { surfaceA, surfaceB, units, valid, total, samples, truncated } = data;
  details.beforeCreate = { surfaceA, surfaceB, units, valid, total, samples, truncated };
  check(surfaceA?.handle === surface && surfaceB?.handle === comparison, "Wrong plane order");
  check(surfaceA.isOutOfDate === false && surfaceB.isOutOfDate === false, "TINs not confirmed current");
  check(state.units && units === state.units, "Plane units do not match the drawing");
  check(valid === control.length && total === valid && truncated === false && samples?.length === valid,
    "Incomplete plane samples before volume creation");
  for (const [i, [x, a, b]] of control.entries()) {
    const row = samples[i];
    check(row?.x === x && row.y === 2050 && row.statusA === "available" && row.statusB === "available",
      "Missing plane sample at " + x);
    near(row.elevationA, a, "base Z at " + x);
    near(row.elevationB, b, "comparison Z at " + x);
    near(row.difference, b - a, "comparison minus base at " + x);
  }
}

export async function buildEarthwork({ state, required, read, write, points }) {
  const create = async (label, skill, params, step, key) => {
    const data = await write(skill, params, label, step);
    if (!data && step.problems.length) return;
    check(data?.success && typeof data.handle === "string" && /^[0-9a-f]+$/i.test(data.handle) &&
      !Object.values(state.handles).includes(data.handle), "Missing or duplicate handle for " + label);
    step.details.handle = state.handles[key] = data.handle;
    return data;
  };

  await required("V1", "Create a comparison TIN crossing the base plane", async step => {
    const data = await create("comparison plane", "create_tin_surface", {
      surfaceName: "MCP_Comparison", points: points.map(([x, y, z]) => [x, y, z + (x - 1220) / 100]),
    }, step, "comparison");
    step.details.pointCount = data?.pointCount;
    if (data) check(data.pointCount === points.length, "Comparison TIN point count");
  });
  await required("V2", "Create a volume surface and check both prisms", async step => {
    await inspectPlanes(state, read, step.details);
    const data = await create("volume surface", "create_tin_volume_surface", {
      baseSurfaceHandle: state.handles.surface, comparisonSurfaceHandle: state.handles.comparison,
      volumeSurfaceName: volumeName, cutFactor, fillFactor,
    }, step, "volume");
    if (!data) return;
    checkSources(state, data, { ...data, baseSurfaceHandle: data.baseSurface?.handle,
      comparisonSurfaceHandle: data.comparisonSurface?.handle });
    checkWhole(data, true, step.details);
  });
  for (const [i, { x, label }] of squares.entries()) {
    await required("V" + (3 + i), "Create a closed " + label + " boundary", async step => {
      if (i === 0) {
        const whole = await read("surface_volume", { surfaceName: volumeName });
        const { handle, baseSurfaceHandle, comparisonSurfaceHandle, isOutOfDate, cutFactor, fillFactor } = whole;
        const before = step.details.beforeBoundary = {
          handle, baseSurfaceHandle, comparisonSurfaceHandle, isOutOfDate, cutFactor, fillFactor,
        };
        checkWhole(whole, false, before);
        checkSources(state, whole, whole);
      }
      const vertices = [[x - 5, 2045, 0], [x + 5, 2045, 0], [x + 5, 2055, 0], [x - 5, 2055, 0]];
      const data = await create(label + " boundary", "create_polyline", { vertices, closed: true }, step, label);
      if (data) check(data.closed === true && data.vertexCount === 4, "Expected a closed four-vertex polyline");
    });
  }
}

export async function inspectEarthwork({ state, read, details }) {
  const whole = await read("surface_volume", { surfaceName: volumeName });
  checkSources(state, whole, whole);
  checkWhole(whole, false, details);
  const boundaries = squares.map(({ label }) => ({ handle: state.handles[label], label }));
  const regions = await read("bounded_volumes", { volumeSurfaceHandle: state.handles.volume, boundaries });
  checkSources(state, regions, regions.volumeSurface);
  details.totals = regions.totals;
  details.boundaries = regions.boundaries;
  check(regions.success && regions.complete && regions.measured === 2 && regions.failed === 0 &&
    regions.boundaries?.length === 2, "Expected two fully measured squares");
  for (const { label, cut, fill } of squares) {
    const row = regions.boundaries.find(r => r.label === label && r.handle === state.handles[label]);
    check(row, "Missing " + label + " boundary");
    near(row.boundaryArea, 100, label + " area");
    checkAmounts(row, cut, fill, "cut", "fill");
    near(Math.abs(row.net), cut + fill, "absolute " + label + " net");
  }
  checkAmounts(regions.totals, 120, 80, "cut", "fill");
}
