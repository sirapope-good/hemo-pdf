#!/usr/bin/env node
/**
 * HEM-1074 Phase 3: Studio canvas parity for declarative prefix / suffix, field-row emptyText, config-table
 * binding format / emptyText and named column bindings on raw BE arrays (header-layout-engine.js,
 * table-layout-engine.js). Expected values mirror Hem1074Phase3AffixTests (C# engine).
 *
 * Usage: node tests/js/hprp-studio-phase3-affix.test.js
 */
"use strict";
const path = require("path");
const assert = require("assert");

const repo = path.resolve(__dirname, "..", "..");
const studio = path.join(repo, "src", "Hemo.Pdf.Api", "wwwroot", "hprp-studio");
global.window = global;
require(path.join(studio, "header-layout-engine.js"));
require(path.join(studio, "table-layout-engine.js"));
const H = global.HeaderLayoutEngine;
const T = global.TableLayoutEngine;

let passed = 0;
const results = [];
function test(name, fn) {
  try {
    fn();
    passed++;
    results.push("PASS " + name);
  } catch (e) {
    results.push("FAIL " + name + "\n  " + (e && e.stack ? e.stack : e));
  }
}

function freedom(rows, ...ids) {
  return { id: "qa-phase3", rowMode: "freedom", freedomRowCount: rows, columns: ids.map((id) => ({ id, title: id })) };
}
function cells(layout) {
  return layout.rows.map((r) => r.cells.map((c) => c.text));
}

test("applyAffix wraps only non-empty values", () => {
  assert.strictEqual(H.applyAffix("46.9", null, " Kg"), "46.9 Kg");
  assert.strictEqual(H.applyAffix("46.9", "W ", " Kg"), "W 46.9 Kg");
  assert.strictEqual(H.applyAffix("46.9", undefined, undefined), "46.9");
  assert.strictEqual(H.applyAffix("", null, " Kg"), "");
  assert.strictEqual(H.applyAffix("   ", "W ", " Kg"), "   ");
  assert.strictEqual(H.applyAffix(null, "W ", " Kg"), null);
});

test("field-row text segment: format, prefix / suffix, emptyText (no dangling suffix)", () => {
  const data = { dehydration: { preWeight: 46.9, postWeight: null }, t: "2026-06-24T06:27:00Z" };
  assert.strictEqual(H.resolveSegmentText({ bind: "dehydration.preWeight", suffix: " Kg" }, data), "46.9 Kg");
  assert.strictEqual(H.resolveSegmentText({ bind: "dehydration.preWeight", prefix: "BW ", suffix: " Kg" }, data), "BW 46.9 Kg");
  // blank bound value -> emptyText as-is (PDF prints "-", never "- Kg")
  assert.strictEqual(H.resolveSegmentText({ bind: "dehydration.postWeight", suffix: " Kg", emptyText: "-" }, data), "-");
  assert.strictEqual(H.resolveSegmentText({ bind: "dehydration.missing", suffix: " Kg" }, data), "");
  // fallback text of a bound segment: no suffix; unbound text: suffix
  assert.strictEqual(H.resolveSegmentText({ bind: "dehydration.postWeight", text: "n/a", suffix: " Kg" }, data), "n/a");
  assert.strictEqual(H.resolveSegmentText({ text: "Unit", suffix: " A" }, data), "Unit A");
  assert.strictEqual(H.resolveSegmentText({ bind: "t", format: "time:HH:mm", suffix: " น." }, data), "06:27 น.");
  // no data (Studio without sample) -> emptyText
  assert.strictEqual(H.resolveSegmentText({ bind: "x", emptyText: "-" }, null), "-");
});

test("config-table named columns on raw dialysisRecords: format, prefix / suffix, emptyText", () => {
  const data = { dialysisRecords: [
    { timestamp: "2026-06-24T06:27:00Z", bps: 124, bpd: 64, bfr: 248, note: "ok" },
    { timestamp: "2026-06-24T06:57:00Z", bps: 136, bpd: 55, bfr: null, note: null },
  ] };
  const element = { type: "config-table", bindRows: "dialysisRecords", bindings: [
    { path: "dialysisRecords[].timestamp", column: "time", context: "freedom-row", format: "time:HH:mm" },
    { path: "dialysisRecords[].bps", column: "bps", context: "freedom-row", prefix: "S ", suffix: " mmHg" },
    { path: "dialysisRecords[].bfr", column: "bfr", context: "freedom-row", suffix: " ml/min", emptyText: "-" },
    { path: "dialysisRecords[].note", column: "note", context: "freedom-row" },
  ] };
  const rows = cells(T.buildLayout(freedom(4, "time", "bps", "bfr", "note"), element, {}, data, 40));
  assert.deepStrictEqual(rows[0], ["06:27", "S 124 mmHg", "248 ml/min", "ok"]);
  assert.deepStrictEqual(rows[1], ["06:57", "S 136 mmHg", "-", " "]);
  assert.deepStrictEqual(rows[2], [" ", " ", " ", " "]);
  assert.deepStrictEqual(rows[3], [" ", " ", " ", " "]);
});

test("config-table named columns on raw medicineRecords ($. prefix, time format, suffix)", () => {
  const data = { medicineRecords: [{ timestamp: "2026-06-24T08:15:00", medicineName: "Heparin", quantity: 500, route: "IV" }] };
  const element = { type: "config-table", bindings: [
    { path: "medicineRecords[].medicineName", column: "medicineName", context: "freedom-row" },
    { path: "medicineRecords[].quantity", column: "quantity", context: "freedom-row", suffix: " unit" },
    { path: "$.medicineRecords[].timestamp", column: "time", context: "freedom-row", format: "time" },
  ] };
  const rows = cells(T.buildLayout(freedom(2, "medicineName", "quantity", "time"), element, {}, data, 20));
  assert.deepStrictEqual(rows[0], ["Heparin", "500 unit", "08:15"]);
  assert.deepStrictEqual(rows[1], [" ", " ", " "]);
});

test("config-table positional c0..cN bindings without new properties are unchanged (format now applied like C#)", () => {
  const data = { defaultForm: { dialysis: { hdRows: [{ c0: "2026-06-24T06:27:00Z", c1: "124/64" }, { c0: "", c1: null }] } } };
  const element = { type: "config-table", bindings: [
    { path: "defaultForm.dialysis.hdRows[].c0", column: "c0", context: "freedom-row", format: "time:HH:mm" },
    { path: "defaultForm.dialysis.hdRows[].c1", column: "c1", context: "freedom-row" },
  ] };
  const rows = cells(T.buildLayout(freedom(2, "c0", "c1"), element, {}, data, 20));
  assert.deepStrictEqual(rows[0], ["06:27", "124/64"]);
  assert.deepStrictEqual(rows[1], [" ", " "]);
});

test("rowExists: item present / past the end / plain path", () => {
  const data = { dialysisRecords: [{ bfr: null }] };
  assert.strictEqual(T.rowExists(data, "dialysisRecords[].bfr", 0, 0), true);
  assert.strictEqual(T.rowExists(data, "dialysisRecords[].bfr", 1, 0), false);
  assert.strictEqual(T.rowExists(data, "patient.name", 3, 0), true);
});

results.forEach((r) => console.log(r));
console.log(passed + "/" + results.length + " passed");
process.exit(passed === results.length ? 0 : 1);
