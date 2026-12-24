#!/usr/bin/env node
/**
 * HEM-1074 Phase 2: HPRP Studio schema picker (schema-picker.js).
 * Uses the real backend schema contract (fixture captured from GET api/Hemodialysis/report-data/schema with
 * synthetic assessment master keys) plus a computed branch the way HprpLiveSchemaBridge appends it.
 *
 * Usage: node tests/js/hprp-studio-schema-picker.test.js
 */
"use strict";
const fs = require("fs");
const path = require("path");
const assert = require("assert");

const repo = path.resolve(__dirname, "..", "..");
const SP = require(path.join(repo, "src", "Hemo.Pdf.Api", "wwwroot", "hprp-studio", "schema-picker.js"));
const backend = JSON.parse(fs.readFileSync(path.join(__dirname, "fixtures", "hemosheet-record.backend-schema.json"), "utf8").replace(/^\uFEFF/, ""));

// What the bridge serves: BE fields (origin backend) + computed defaultForm / thaiur branches, authoritative.
const live = {
  source: "backend-live",
  authoritative: true,
  schemaVersion: backend.schemaVersion,
  schemaStatus: { source: "backend-live", live: true, cached: false },
  fields: backend.fields.concat([
    { path: "thaiur", type: "object", kind: "object", origin: "computed", group: "Thai UR (computed)", children: [
      { path: "thaiur.footer.note3", type: "string", kind: "scalar", origin: "computed" },
      { path: "thaiur.hdRows", type: "array", kind: "array", origin: "computed" },
      { path: "thaiur.symptoms", type: "array", kind: "array", origin: "computed",
        dynamicKeys: ["musclecramp", "hypotension"], dynamicKeysComplete: true, children: [
          { path: "thaiur.symptoms[].name", type: "string", kind: "scalar", origin: "computed" },
          { path: "thaiur.symptoms[].yesNo", type: "string", kind: "scalar", origin: "computed" },
        ] },
    ] },
  ]),
};

let passed = 0;
const results = [];
function test(name, fn) {
  try {
    fn();
    passed++;
    results.push("  ok   " + name);
  } catch (e) {
    results.push("  FAIL " + name + "\n       " + (e && e.message));
  }
}

const cat = SP.buildCatalog([live]);

test("catalog: authoritative live schema with BE + computed origins", () => {
  assert.strictEqual(cat.authoritative, true);
  assert.strictEqual(cat.source, "backend-live");
  assert.ok(cat.entries.length > 150, "entries " + cat.entries.length);
  const name = cat.entries.find((e) => e.key === "patient.name");
  assert.ok(name && name.origin === "backend" && name.label, "patient.name has label + BE origin");
  assert.strictEqual(cat.entries.find((e) => e.key === "thaiur.symptoms").origin, "computed");
  assert.strictEqual(SP.schemaStatusText(cat).text, "BE Live");
});

test("validateBind: accepts BE scalars, arrays, item paths, .length, [n] and [name=] keys", () => {
  for (const b of ["patient.name", "$.patient.hn", "dialysisRecords", "dialysisRecords[0].bps", "dialysisRecords[].note",
    "dialysisRecords.length", "assessments.pre[name=edema].checked", "assessments.pre[name=pale|edema].text",
    "$.thaiur.symptoms[name=musclecramp].yesNo", "thaiur.footer.note3", "PATIENT.NAME", "thaiur.hdRows[].c3"])
    assert.strictEqual(SP.validateBind(cat, b).status, "ok", b);
});

test("validateBind: rejects invented paths and unknown [name=] keys; skips non-data tokens", () => {
  assert.strictEqual(SP.validateBind(cat, "patient.nickname").status, "unknown");
  assert.strictEqual(SP.validateBind(cat, "dialysisRecords[].pulse").status, "unknown");
  assert.strictEqual(SP.validateBind(cat, "patient[0].name").status, "unknown");
  assert.strictEqual(SP.validateBind(cat, "assessments.pre[name=fever].checked").status, "unknown-key");
  assert.strictEqual(SP.validateBind(cat, "thaiur.symptoms[name=nausea].yesNo").status, "unknown-key");
  assert.strictEqual(SP.validateBind(cat, "$branding.logo").status, "skip");
  assert.strictEqual(SP.validateBind(cat, "").status, "skip");
  // A non-authoritative (sample / adapter file) catalog never says unknown.
  const loose = SP.buildCatalog([{ derivedFromSample: true, fields: [{ path: "a.b", type: "string" }] }]);
  assert.strictEqual(loose.authoritative, false);
  assert.strictEqual(SP.validateBind(loose, "x.y").status, "skip");
});

test("optionsFor: context-aware lists (scalar / options / rows / column)", () => {
  const scalar = SP.optionsFor(cat, { mode: "scalar" }).map((o) => o.path);
  assert.ok(scalar.includes("patient.name"));
  assert.ok(scalar.includes("dialysisRecords[0].bps"), "item fields offered as first row");
  assert.ok(scalar.includes("assessments.pre[name=edema].checked"), "named arrays expand to [name=key]");
  assert.ok(!scalar.includes("dialysisRecords"), "arrays are not scalar values");
  const rows = SP.optionsFor(cat, { mode: "rows" }).map((o) => o.path);
  assert.ok(rows.includes("dialysisRecords") && rows.includes("assessments.pre"));
  assert.ok(!rows.includes("patient.name"));
  const cols = SP.optionsFor(cat, { mode: "column", rowsPath: "$.dialysisRecords" }).map((o) => o.path);
  assert.ok(cols.includes("dialysisRecords[].bps") && cols.includes("dialysisRecords[].timestamp"));
  assert.ok(cols.every((p) => p.toLowerCase().indexOf("dialysisrecords[].") === 0), "column picker only shows the row array's fields");
  const opts = SP.optionsFor(cat, { mode: "options" });
  assert.ok(opts.findIndex((o) => o.kind === "boolean") < opts.findIndex((o) => o.path === "patient.name"), "booleans first for check items");
  const ts = SP.optionsFor(cat, { mode: "column", rowsPath: "dialysisRecords" }).find((o) => o.path === "dialysisRecords[].timestamp");
  assert.ok(ts.isDate && ts.badge === "BE");
  assert.strictEqual(SP.optionsFor(cat, { mode: "scalar" }).find((o) => o.path === "thaiur.footer.note3").badge, "Computed");
});

test("validateLayout + samplePathStatus: designer layouts, blanks and [name=] samples", () => {
  const layout = { elements: [
    { id: "t1", type: "text", bind: "patient.name" },
    { id: "b1", type: "box-text", items: [{ bind: "assessments.pre[name=pale].checked", bind2: "patient.nick" }], omitWhenEmpty: "thaiur.footer.note3" },
    { id: "g1", type: "group", children: [{ id: "c1", type: "config-table", bindRows: "dialysisRecords",
      bindings: [{ path: "dialysisRecords[].bps", column: "bps" }, { path: "dialysisRecords[].pulse", column: "p" }] }] },
    { id: "sp", type: "text", bind: "defaultForm.blank" },
    { id: "sp2", type: "text", bind: "thaiur.__blank" },
  ] };
  const binds = SP.collectBinds(layout).map((b) => b.bind);
  assert.ok(binds.includes("dialysisRecords[].bps") && binds.includes("thaiur.footer.note3"));
  const issues = SP.validateLayout(cat, layout);
  assert.deepStrictEqual(issues.map((i) => i.bind).sort(), ["dialysisRecords[].pulse", "patient.nick"]);
  const sample = { patient: { name: "ทดสอบ" }, assessments: { pre: [{ name: "pale", checked: true }, { name: "Assessment:edema", checked: false }] } };
  assert.strictEqual(SP.samplePathStatus(sample, "assessments.pre[name=edema].checked"), true);
  assert.strictEqual(SP.samplePathStatus(sample, "assessments.pre[name=fever].checked"), null);
  assert.strictEqual(SP.samplePathStatus(sample, "patient.nick"), false);
  assert.strictEqual(SP.samplePathStatus(sample, "$.patient.name"), true);
});

console.log(results.join("\n"));
console.log(passed + "/" + results.length + " passed");
process.exit(passed === results.length ? 0 : 1);
