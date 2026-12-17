#!/usr/bin/env node
/**
 * HEM-1074 pre-staging: Studio "Add Field row" defaults (schema-picker.js defaultFieldRowSegments, used by
 * designer-studio.js addFieldRow / "+ Options segment" / "+ Text segment").
 * The clinical-10 example binds ($.demographics.gender / birthDate) are only kept when the active schema has them;
 * on clinical-03 hemosheet a new field-row starts unbound so strict publish never reports bind-unknown.
 *
 * Usage: node tests/js/hprp-studio-field-row-defaults.test.js
 *        node tests/js/hprp-studio-field-row-defaults.test.js --emit-unbound   (JSON for the C# wrapper test)
 */
"use strict";
const fs = require("fs");
const path = require("path");
const assert = require("assert");

const repo = path.resolve(__dirname, "..", "..");
const studio = path.join(repo, "src", "Hemo.Pdf.Api", "wwwroot", "hprp-studio");
const SP = require(path.join(studio, "schema-picker.js"));

if (process.argv.includes("--emit-unbound")) {
  process.stdout.write(JSON.stringify(SP.defaultFieldRowSegments(null)));
  process.exit(0);
}

const backend = JSON.parse(fs.readFileSync(path.join(__dirname, "fixtures", "hemosheet-record.backend-schema.json"), "utf8").replace(/^\uFEFF/, ""));
// clinical-03 hemosheet as the bridge serves it: BE fields + a computed branch, authoritative.
const hemosheet = SP.buildCatalog([{
  source: "backend-live",
  authoritative: true,
  schemaVersion: backend.schemaVersion,
  fields: backend.fields.concat([
    { path: "thaiur", type: "object", kind: "object", origin: "computed", children: [
      { path: "thaiur.footer.note3", type: "string", kind: "scalar", origin: "computed" },
    ] },
  ]),
}]);
// clinical-10-like schema (synthetic): has demographics.gender / birthDate.
const clinical10 = SP.buildCatalog([{
  source: "local-model-fallback",
  authoritative: true,
  fields: [
    { path: "demographics", type: "object", kind: "object", children: [
      { path: "demographics.gender", type: "string", kind: "scalar" },
      { path: "demographics.birthDate", type: "string", kind: "date" },
    ] },
    { path: "patient", type: "object", kind: "object", children: [{ path: "patient.name", type: "string", kind: "scalar" }] },
  ],
}]);
const genderOnly = SP.buildCatalog([{
  source: "local-model-fallback",
  authoritative: true,
  fields: [{ path: "demographics", type: "object", kind: "object", children: [{ path: "demographics.gender", type: "string", kind: "scalar" }] }],
}]);

function fieldRowLayout(segments) {
  return { elements: [{ id: "frow_qa", type: "field-row", band: "content", place: "below", segments }] };
}

// Same structural rules as HprpValidator.ValidateFieldRowSegments (C#).
function structuralErrors(segments) {
  const errs = [];
  segments.forEach((s, i) => {
    if (s.kind === "options") {
      if (!Array.isArray(s.options) || !s.options.length) errs.push(i + ": options required");
      else s.options.forEach((o, j) => { if (!String(o.value || "").trim() && !String(o.label || "").trim()) errs.push(i + "." + j + ": value/label"); });
    } else if (!String(s.label || "").trim() && !String(s.bind || "").trim() && !String(s.text || "").trim()) {
      errs.push(i + ": text segment needs label, bind or text");
    }
  });
  return errs;
}

let passed = 0;
let total = 0;
const results = [];
function test(name, fn) {
  total++;
  try {
    fn();
    passed++;
    results.push("  ok   " + name);
  } catch (e) {
    results.push("  FAIL " + name + "\n       " + (e && e.stack ? e.stack : e));
  }
}

test("regression: the old hardcoded clinical-10 binds ARE unknown on clinical-03 hemosheet", () => {
  const old = fieldRowLayout([
    { kind: "options", label: "เพศ", bind: "$.demographics.gender", options: [{ value: "ชาย" }] },
    { kind: "text", label: "วันเกิด", bind: "$.demographics.birthDate" },
  ]);
  const issues = SP.validateLayout(hemosheet, old);
  assert.deepStrictEqual(issues.map((i) => i.bind).sort(), ["$.demographics.birthDate", "$.demographics.gender"]);
});

test("clinical-03 hemosheet: new field-row is unbound, 0 unknown binds, structurally valid", () => {
  const segs = SP.defaultFieldRowSegments(hemosheet);
  assert.strictEqual(segs.length, 2);
  assert.deepStrictEqual(segs.map((s) => s.kind), ["options", "text"]);
  segs.forEach((s) => assert.ok(!s.bind, "unexpected bind " + s.bind));
  assert.deepStrictEqual(SP.validateLayout(hemosheet, fieldRowLayout(segs)), []);
  assert.deepStrictEqual(SP.collectBinds(fieldRowLayout(segs)), []);
  assert.deepStrictEqual(structuralErrors(segs), []);
  segs.forEach((s) => assert.ok(String(s.label).trim(), "placeholder label"));
});

test("clinical-10 schema: keeps the gender / birthDate example binds (all known)", () => {
  const segs = SP.defaultFieldRowSegments(clinical10);
  assert.deepStrictEqual(segs.map((s) => s.bind), ["$.demographics.gender", "$.demographics.birthDate"]);
  assert.strictEqual(segs[0].label, "เพศ");
  assert.strictEqual(segs[1].label, "วันเกิด");
  assert.deepStrictEqual(SP.validateLayout(clinical10, fieldRowLayout(segs)), []);
  assert.deepStrictEqual(structuralErrors(segs), []);
});

test("per-segment decision: only the binds the schema knows are pre-filled", () => {
  assert.strictEqual(SP.defaultFieldRowSegment("options", genderOnly).bind, "$.demographics.gender");
  assert.strictEqual(SP.defaultFieldRowSegment("text", genderOnly).bind, undefined);
  assert.deepStrictEqual(SP.validateLayout(genderOnly, fieldRowLayout(SP.defaultFieldRowSegments(genderOnly))), []);
});

test("schema not loaded (null / empty catalog): unbound, never a guessed bind", () => {
  [null, undefined, SP.buildCatalog([])].forEach((c) => {
    SP.defaultFieldRowSegments(c).forEach((s) => assert.ok(!s.bind));
  });
  assert.strictEqual(SP.isKnownBind(null, "$.demographics.gender"), false);
  assert.strictEqual(SP.isKnownBind(hemosheet, "$.patient.name"), true);
  assert.strictEqual(SP.isKnownBind(hemosheet, "$.demographics.gender"), false);
});

test("defaults are fresh copies (editing one row never mutates the next)", () => {
  const a = SP.defaultFieldRowSegments(clinical10);
  a[0].options.push({ value: "x" });
  a[1].label = "changed";
  const b = SP.defaultFieldRowSegments(clinical10);
  assert.strictEqual(b[0].options.length, 2);
  assert.strictEqual(b[1].label, "วันเกิด");
});

test("designer-studio.js no longer hardcodes the clinical-10 binds for new field-rows", () => {
  const src = fs.readFileSync(path.join(studio, "designer-studio.js"), "utf8");
  assert.ok(!/bind:\s*"\$\.demographics\./.test(src), "hardcoded demographics bind still present");
  assert.ok(/segments:\s*newFieldRowSegments\(\)/.test(src), "addFieldRow must use newFieldRowSegments()");
  assert.ok(/SP\.defaultFieldRowSegment\(kind, bindCatalog/.test(src), "must use the active schema catalog");
});

console.log("HPRP Studio field-row defaults (HEM-1074)");
results.forEach((r) => console.log(r));
console.log(passed + "/" + total + " passed");
process.exit(passed === total ? 0 : 1);
