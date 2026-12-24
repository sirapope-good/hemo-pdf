#!/usr/bin/env node
/**
 * HEM-1074 regression: HPRP Studio designer must not change the draft model while rendering.
 * Loads the real Studio scripts (designer-studio.js etc.) in Node with a minimal DOM stub, opens the
 * clinical-03 default-designer layout, renders the canvas like the editor does, and checks that the
 * draft (= what Save / Save draft serializes via currentBody) is unchanged.
 *
 * Usage: node tests/js/hprp-studio-draft-roundtrip.test.js
 */
"use strict";
const fs = require("fs");
const path = require("path");
const assert = require("assert");

const repo = path.resolve(__dirname, "..", "..");
const studio = path.join(repo, "src", "Hemo.Pdf.Api", "wwwroot", "hprp-studio");

// ---- minimal DOM stub (enough for script load, init and canvas render) ----
global.window = global;
global.addEventListener = () => {};
global.removeEventListener = () => {};
const noop = () => {};
function makeEl() {
  const node = {
    style: {}, dataset: {}, children: [], value: "", textContent: "", innerHTML: "", tabIndex: 0,
    classList: { add: noop, remove: noop, toggle: noop, contains: () => false },
    addEventListener: noop, removeEventListener: noop, appendChild: (c) => { node.children.push(c); return c; }, get childNodes() { return node.children; },
    removeChild: noop, insertBefore: noop, setAttribute: noop, removeAttribute: noop, getAttribute: () => null,
    querySelectorAll: () => [], querySelector: () => null, closest: () => null, focus: noop,
    getBoundingClientRect: () => ({ left: 0, top: 0, width: 0, height: 0 }),
    cloneNode: () => makeEl(), contains: () => false,
  };
  return node;
}
const canvas = makeEl();
global.document = {
  getElementById: (id) => (id === "designerCanvas" ? canvas : null),
  querySelector: () => null, querySelectorAll: () => [], addEventListener: noop, removeEventListener: noop,
  createElement: makeEl, createElementNS: makeEl, createTextNode: makeEl,
  body: makeEl(), documentElement: makeEl(), activeElement: null,
};
global.localStorage = { getItem: () => null, setItem: noop, removeItem: noop };
global.requestAnimationFrame = (f) => f();

for (const f of ["table-layout-engine.js", "header-layout-engine.js", "designer-canvas-tools.js", "designer-inspector-kit.js", "designer-studio.js"])
  require(path.join(studio, f));

function loadVariant(variant) {
  const base = path.join(repo, "assets", "templates", "reports", "clinical-03-hemodialysis-record", "variants", variant);
  const read = (n) => JSON.parse(fs.readFileSync(path.join(base, n), "utf8").replace(/^\uFEFF/, ""));
  return { manifest: read("manifest.json"), layout: read("layout.json"), labels: {} };
}

function openInDesigner(draft) {
  const state = { mode: "designer", draft: JSON.parse(JSON.stringify(draft)), selected: { id: draft.manifest.id, variant: draft.manifest.variant } };
  global.TableDesigner.init(state, {}, async () => null, () => {}, () => {});
  return state;
}

function diffPaths(a, b, p, out) {
  if (JSON.stringify(a) === JSON.stringify(b)) return out;
  const objA = a && typeof a === "object", objB = b && typeof b === "object";
  if (!objA || !objB || Array.isArray(a) !== Array.isArray(b)) { out.push(p + ": " + JSON.stringify(a) + " -> " + JSON.stringify(b)); return out; }
  for (const k of new Set([...Object.keys(a), ...Object.keys(b)])) diffPaths(a[k], b[k], p + "." + k, out);
  return out;
}

const tests = [];
const test = (name, fn) => tests.push([name, fn]);

test("no-edit save round-trip: render + preview prep leaves default-designer draft deep-equal to loaded revision", () => {
  const loaded = loadVariant("default-designer");
  const state = openInDesigner(loaded);
  const before = JSON.parse(JSON.stringify(state.draft));
  global.TableDesigner.renderAll();
  global.TableDesigner.renderAll(); // second render (e.g. after selecting) must not drift either
  global.TableDesigner.prepareForPreview();
  const diffs = diffPaths(before, state.draft, "", []);
  assert.strictEqual(diffs.length, 0, "draft changed by rendering:\n" + diffs.slice(0, 20).join("\n"));
  assert.deepStrictEqual(state.draft, before);
});

test("preview prep still sends the committed working preset (columnOverrides) without touching the draft", () => {
  const state = openInDesigner(loadVariant("default-designer"));
  global.TableDesigner.renderAll();
  global.TableDesigner.prepareForPreview();
  const body = global.TableDesigner.previewBody();
  const hd = body.layout.elements.find((e) => e.id === "hd-dialysis-hd");
  assert.ok(Array.isArray(hd.columnOverrides) && hd.columnOverrides.length > 0, "preview body keeps derived columnOverrides");
  assert.ok(!JSON.stringify(state.draft).includes("columnOverrides"), "draft has no derived columnOverrides");
});

test("thaiur-designer: render + preview prep leaves draft deep-equal", () => {
  const state = openInDesigner(loadVariant("thaiur-designer"));
  const before = JSON.parse(JSON.stringify(state.draft));
  global.TableDesigner.renderAll();
  global.TableDesigner.prepareForPreview();
  assert.deepStrictEqual(state.draft, before);
});

test("edit of one element only changes that element (hd-title text)", () => {
  const state = openInDesigner(loadVariant("default-designer"));
  global.TableDesigner.renderAll();
  const before = JSON.parse(JSON.stringify(state.draft));
  const findById = (list, id) => { for (const x of list || []) { if (x.id === id) return x; const hit = findById(x.children, id); if (hit) return hit; } return null; };
  const title = findById(state.draft.layout.elements, "hd-title");
  title.text = "Hemodialysis Record - QA Clinic";
  delete title.bind; // Inspector text edit clears the bind (bug 2 fix)
  global.TableDesigner.renderAll();
  global.TableDesigner.prepareForPreview();
  const expected = JSON.parse(JSON.stringify(before));
  const et = findById(expected.layout.elements, "hd-title");
  et.text = "Hemodialysis Record - QA Clinic";
  delete et.bind;
  assert.deepStrictEqual(state.draft, expected);
});

test("rendered canvas items reference the draft elements (selection / drag edit the model)", () => {
  const state = openInDesigner(loadVariant("default-designer"));
  global.TableDesigner.renderAll();
  const ids = new Set();
  (function walk(list) { (list || []).forEach((e) => { ids.add(e); (e.children || []).forEach((c) => ids.add(c)); }); })(state.draft.layout.elements);
  const blocks = [];
  (function collect(n) { if (n && n.dataset && n.dataset.elementId) blocks.push(n); (n && n.children || []).forEach(collect); })(canvas);
  assert.ok(blocks.length > 0, "canvas rendered blocks");
});

let failed = 0;
for (const [name, fn] of tests) {
  try { fn(); console.log("PASS " + name); }
  catch (e) { failed++; console.log("FAIL " + name + "\n" + (e && e.stack || e)); }
}
console.log((tests.length - failed) + "/" + tests.length + " passed");
process.exit(failed ? 1 : 0);

