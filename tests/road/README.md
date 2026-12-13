# Offline road workflow

Run `npm run test:road` from the repository root with Node dependencies installed and .NET 8.
No Autodesk installation or reference package is required. After building, `node tests/road/run.mjs --json`
prints one JSON object per successful call with its inputs and reply. File paths in those replies
are temporary. The child process removes its output directory on exit.

## What the test checks

1. Read a one-kilometre tangent at 10-unit intervals. Locate the corridor from XY, resolve
   the baseline and design profile, inspect the target slot and intersect its polyline. Both
   edges are 3.5 units from the axis.
2. Read transition controls and feed their raw station keys into a link check. Confirm the
   compact and named records agree over stations 500–700. Filter the archived points by
   side and station without reading the corridor again.
3. Check both outward slopes against −2.5% with a tolerance of 0.2 percentage points.
   The right edge is at −0.8% at 570, 580 and 590. Repeat with an alternative design
   that calls for the flatter section and check that the decision reverses. A large detail request reaches the inline
   limit. Only complete sections are visible. Read the last section from the complete file.
4. Re-run the same compiled query after a simulated repair and again with a stale corridor.
   Compare the stored observations. Require three corrections, 199 unchanged measurements and
   unknown coverage for all 202 stale observations. Also move both left endpoints at 600
   by (0.003, 0.004). Require one plan change at a tolerance of 0.0045 with zero slope change.
   Replace the reference to an otherwise
   identical target and require its mapping key to change.
5. Archive a three-offset grid. Feed selected XY positions back into station projection.
   Compare typed and literal inputs for identical readings.
6. Look up the group on the selected axis, then read one page of lines and resolve
   a material list by GUID. Distinguish the five increments ending at 560–600
   from the four intervals inside that window. Reconcile against a 101-row archive.
7. Run the six generated controls R15–R19 (including R16a) on a separate synthetic
   Hungarian BasicLane case. The upper links have two codes and reversed endpoints.
   Each half is 3.60 units wide at −2%. The independent comparison must evaluate
   both sides and preserve just the deliberate right-side discrepancy. Measure again with
   the link code alone and check the visible style rules separately.
8. Inspect a synthetic assembly with unrelated left and right labels, case-sensitive points
   and one label reused on all three kinds. Check the style list, layout, surface inputs,
   endpoints and shape boundaries. The design surface falls outward at 2% while the lower
   link named `Top` rises at 0.5%. Verify 42 measurements by both methods. Check 18 groups
   against all 378 occurrences (including 84 uncoded links) from 21 independent section reads.
   Test non-Latin characters, whitespace, commas, quotes and a backslash in code labels.
9. Page through actual style names in the fixture, then check six family/name pairs in
   one query with both parameter bindings. Keep the distinction between precomposed
   and decomposed accents, and between case variants across writing systems.
10. Count raw descriptions in 2,100 synthetic survey points. Select a single
    point by a returned literal code, including its spaces and wildcard characters.

`run.mjs` uses the real MCP client and tools. Its loopback listener forwards the expected read to
a private .NET child that uses the production Roslyn executor, serializer, file store and page
reader. `Drawing.cs` reconstructs each observation with stable identities. The fixture supplies the
host, drawing state, dispatcher and geometry responses. It never writes a DWG. Run the separate
[Civil 3D smoke test](../../docs/LIVE_SMOKE.md) to check native behavior.

## Compare regional settings

After `npm run test:road`, run `node tests/road/locales.mjs` from the repository root.
It compares the ordered MCP arguments and responses for English (US), Hungarian,
Turkish, Arabic (Egypt) and Japanese. It normalizes temporary paths, capture
timestamps and per-run result references. Reference relationships are preserved.

On Linux with full ICU data the check verifies the Node locale and the .NET
child's actual culture before accepting each result. On other platforms it
selects the .NET culture inside the test process and reports the Node locale,
which may follow the system setting. This check covers regional formatting
and string comparisons. It does not install or exercise Civil language packs.
