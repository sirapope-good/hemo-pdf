/**
 * Port of HprpTableLayoutEngine (C#) — shared rules for Studio HTML canvas.
 */
(function (global) {
  const ROW_ANNUAL = "annual";
  const ROW_MONTHLY = "monthly";
  const ROW_FREEDOM = "freedom";
  const ROW_MATRIX = "matrix";
  const CTX_ENTRY = "entry";
  const CTX_GROUP = "group-label";
  const CTX_FREEDOM = "freedom-row";
  const CTX_LAB = "lab-historical";
  const THAI_MONTHS = ["ม.ค.", "ก.พ.", "มี.ค.", "เม.ย.", "พ.ค.", "มิ.ย.", "ก.ค.", "ส.ค.", "ก.ย.", "ต.ค.", "พ.ย.", "ธ.ค."];

  function mergeColumns(baseCols, overrides) {
    if (!overrides || !overrides.length) return (baseCols || []).slice();
    const map = {};
    (baseCols || []).forEach((c) => { map[c.id] = { ...c }; });
    overrides.forEach((o) => { if (o.id) map[o.id] = { ...map[o.id], ...o }; });
    const ordered = (baseCols || []).map((c) => map[c.id]);
    overrides.forEach((o) => {
      if (o.id && !(baseCols || []).some((b) => b.id === o.id)) ordered.push(map[o.id]);
    });
    return ordered;
  }

  function resolvePreset(preset, element) {
    const date = preset.dateColumns || { monthWeight: 0.45, dayWeight: 1.35 };
    return {
      id: preset.id,
      rowMode: preset.rowMode || ROW_ANNUAL,
      groupCount: preset.groupCount || 12,
      slotsPerGroup: preset.slotsPerGroup || 3,
      freedomRowCount: preset.freedomRowCount || 10,
      dateColumns: date,
      columns: mergeColumns(preset.columns, element && element.columnOverrides),
      staticRows: preset.staticRows || null,
      chrome: (element && element.chrome) || preset.chrome || {},
    };
  }

  // Review fix 4: same rules as the unified C# HprpJsonPath — optional "$.", exact then case-insensitive
  // names, [] wildcard (slot for *entries*, else group), booleans print Yes / No.
  // qe11: split on "." outside [...] so a lookup key may contain dots (assessments.post[name=complication.hypo]).
  function splitPathTokens(p) {
    const out = [];
    let depth = 0, start = 0;
    for (let i = 0; i < p.length; i++) {
      const ch = p[i];
      if (ch === "[") depth++;
      else if (ch === "]" && depth > 0) depth--;
      else if (ch === "." && depth === 0) { out.push(p.slice(start, i)); start = i + 1; }
    }
    out.push(p.slice(start));
    return out.map((x) => x.trim()).filter(Boolean);
  }
  // qe11: [name=a|b] lookup — item.name equals a key or ends with ":key" / ".key" (case-insensitive), keys in order.
  function findByName(arr, raw) {
    const keys = raw.slice(5).split("|").map((k) => k.trim()).filter(Boolean);
    for (const key of keys) {
      for (const item of arr) {
        if (!item || typeof item !== "object" || Array.isArray(item)) continue;
        let n = Object.prototype.hasOwnProperty.call(item, "name") ? item.name : undefined;
        if (n === undefined) {
          const k = Object.keys(item).find((x) => x.toLowerCase() === "name");
          n = k === undefined ? undefined : item[k];
        }
        if (typeof n !== "string" || !n.trim() || !key) continue;
        const ln = n.toLowerCase(), lk = key.toLowerCase();
        if (ln === lk || ln.endsWith(":" + lk) || ln.endsWith("." + lk)) return item;
      }
    }
    return undefined;
  }
  function readRaw(data, path, groupIndex, slotIndex) {
    if (!data || !path) return null;
    let p = String(path).trim();
    if (p.startsWith("$.")) p = p.slice(2);
    else if (p.startsWith("$")) return null;
    const parts = splitPathTokens(p);
    let cur = data;
    for (let i = 0; i < parts.length; i++) {
      let seg = parts[i];
      const lk = /^([^\[]*)((?:\[name=[^\]]*\])+)$/i.exec(seg);
      if (lk) {
        if (cur == null || typeof cur !== "object" || Array.isArray(cur)) return null;
        let k0 = lk[1];
        let key = Object.prototype.hasOwnProperty.call(cur, k0) ? k0 : Object.keys(cur).find((k) => k.toLowerCase() === k0.toLowerCase());
        if (!lk[1] || key === undefined || key === null) return null;
        cur = cur[key];
        for (const br of (lk[2].match(/\[([^\]]*)\]/g) || [])) {
          if (!Array.isArray(cur)) return null;
          const hit = findByName(cur, br.slice(1, -1).trim());
          if (hit === undefined) return null;
          cur = hit;
        }
        continue;
      }
      const wild = seg.endsWith("[]") || seg.endsWith("[*]");
      if (wild) seg = seg.slice(0, seg.lastIndexOf("["));
      if (cur == null || typeof cur !== "object") return null;
      if (Array.isArray(cur)) {
        const idx = seg.toLowerCase().includes("entries") ? slotIndex : groupIndex;
        cur = cur[idx];
        continue;
      }
      let key = Object.prototype.hasOwnProperty.call(cur, seg) ? seg : null;
      if (key === null) {
        const lower = seg.toLowerCase();
        key = Object.keys(cur).find((k) => k.toLowerCase() === lower) || null;
      }
      if (key === null) return null;
      cur = cur[key];
      if (wild && Array.isArray(cur)) {
        const idx = seg.toLowerCase().includes("entries") ? slotIndex : groupIndex;
        cur = cur[idx];
      }
    }
    return cur == null ? null : cur;
  }

  function readAt(data, path, groupIndex, slotIndex) {
    const cur = readRaw(data, path, groupIndex, slotIndex);
    if (cur == null) return null;
    if (typeof cur === "boolean") return cur ? "Yes" : "No";
    return String(cur);
  }

  function readBool(data, path, g, s) {
    const cur = readRaw(data, path, g, s);
    return cur === true || (typeof cur === "string" && cur.trim().toLowerCase() === "true");
  }

  function label(labels, key, fallback) {
    if (!labels || !key) return fallback || "";
    return labels[key] || fallback || key;
  }

  function freedomRowCount(p) {
    if (p.staticRows && p.staticRows.length) return p.staticRows.length;
    return Math.max(1, p.freedomRowCount || 1);
  }

  function countMatrixVisualRows(data) {
    const items = data && Array.isArray(data.checklistItems) ? data.checklistItems : [];
    if (!items.length) return 8;
    let count = 0;
    let lastGroup = null;
    items.forEach((item) => {
      const group = item && item.group;
      if (group && group !== lastGroup) {
        lastGroup = group;
        count++;
      }
      count++;
    });
    return Math.max(1, count);
  }

  function budgetSlotHeight(boxHeightMm, rowMode, groupCount, slotsPerGroup, freeRows, matrixRows) {
    const headerMm = rowMode === ROW_MATRIX ? 14 : 5;
    const available = Math.max(0, boxHeightMm - headerMm);
    if (rowMode === ROW_FREEDOM) {
      const rows = Math.max(1, freeRows || slotsPerGroup || 1);
      return Math.max(available / rows, 4);
    }
    if (rowMode === ROW_MATRIX) {
      const rows = Math.max(1, matrixRows || slotsPerGroup || 1);
      return Math.max(available / rows, 4);
    }
    const groups = Math.max(1, groupCount);
    const perBlock = available / groups;
    return Math.max(perBlock / Math.max(1, slotsPerGroup), 4);
  }

  // HEM-1074 Phase 3: binding.format uses the HprpBindFormat port in header-layout-engine.js (same rules as C#).
  function applyCellFormat(value, format) {
    const H = global.HeaderLayoutEngine;
    return format && H && H.applyBindFormat ? H.applyBindFormat(value, format) : value;
  }

  // HEM-1074 Phase 3: port of HprpTableLayoutEngine.RowExists — the array item of a rows[].field path exists.
  function rowExists(data, path, g, s) {
    const p = String(path || "").trim();
    if (!p) return false;
    const cut = p.lastIndexOf("[]");
    if (cut < 0) return true;
    return readRaw(data, p.slice(0, cut + 2), g, s) != null;
  }

  function resolveBinding(bindings, data, g, s, column, context) {
    if (!data || !bindings) return null;
    for (let i = 0; i < bindings.length; i++) {
      const b = bindings[i];
      if (b.column !== column || b.context !== context) continue;
      // HEM-1074 Phase 3: same order as C# ResolveBinding — format, prefix / suffix around a non-empty value,
      // emptyText only for a row that exists (slots past the bound array stay blank).
      const v = applyCellFormat(readAt(data, b.path, g, s), b.format);
      if (v != null && String(v).trim() !== "")
        return (b.prefix || b.suffix) ? String(b.prefix || "") + String(v) + String(b.suffix || "") : v;
      if (b.emptyText != null && String(b.emptyText) !== "" && rowExists(data, b.path, g, s)) return String(b.emptyText);
      return v;
    }
    return null;
  }

  function buildLayout(preset, element, labels, data, boxHeightMm) {
    const p = resolvePreset(preset, element);
    const bindings = (element && element.bindings) || [];
    const rowMode = (p.rowMode || ROW_ANNUAL).toLowerCase();
    const freeRows = freedomRowCount(p);
    const matrixRows = rowMode === ROW_MATRIX ? countMatrixVisualRows(data) : 0;
    const slots = rowMode === ROW_FREEDOM
      ? freeRows
      : (rowMode === ROW_MATRIX ? Math.max(1, matrixRows) : Math.max(1, p.slotsPerGroup));
    const customHeaderMm = p.chrome && Number(p.chrome.headerHeightMm) > 0 ? Number(p.chrome.headerHeightMm) : null;
    const customRowMm = p.chrome && Number(p.chrome.rowHeightMm) > 0 ? Number(p.chrome.rowHeightMm) : null;
    const headerHeightMm = customHeaderMm != null ? customHeaderMm : (rowMode === ROW_MATRIX ? 14 : 5);
    let slotHeight = customHeaderMm != null && rowMode === ROW_FREEDOM
      ? Math.max(Math.max(0, boxHeightMm - customHeaderMm) / Math.max(1, freeRows), 4)
      : budgetSlotHeight(boxHeightMm, rowMode, p.groupCount, slots, freeRows, matrixRows);
    if (customRowMm != null && rowMode === ROW_FREEDOM) slotHeight = customRowMm;

    const headerLabels = (rowMode === ROW_FREEDOM || rowMode === ROW_MATRIX)
      ? p.columns.map((c) => label(labels, c.labelKey, c.title || c.id))
      : [label(labels, p.dateColumns.dateHeaderLabelKey || "colDate", "วัน/เดือน/ปี")]
          .concat(p.columns.map((c) => label(labels, c.labelKey, c.title || c.id)));

    const rows = [];
    if (rowMode === ROW_MATRIX) {
      const items = data && Array.isArray(data.checklistItems) ? data.checklistItems : [];
      const monthCount = data && Array.isArray(data.columns) ? data.columns.length : 0;
      let lastGroup = null;
      items.forEach((item, index) => {
        const group = item && item.group;
        if (group && group !== lastGroup) {
          lastGroup = group;
          rows.push({
            kind: "group",
            groupIndex: index,
            slotIndex: 0,
            groupLabel: group,
            cells: [{ text: group, historical: false, center: false }],
          });
        }
        const cells = [{ text: (item && item.label) || " ", historical: false, center: false }];
        const marks = (item && Array.isArray(item.marks)) ? item.marks : [];
        for (let m = 0; m < Math.max(monthCount, marks.length); m++) {
          cells.push({
            text: marks[m] != null && String(marks[m]) !== "" ? String(marks[m]) : " ",
            historical: false,
            center: true,
          });
        }
        rows.push({ kind: "matrix", groupIndex: index, slotIndex: 0, groupLabel: null, cells });
      });
    } else if (rowMode === ROW_FREEDOM) {
      if (p.staticRows && p.staticRows.length) {
        p.staticRows.forEach((src, r) => {
          const cells = p.columns.map((col, ci) => ({
            text: (src && src[ci] != null && String(src[ci]) !== "") ? String(src[ci]) : " ",
            historical: false,
            center: !!col.center,
          }));
          rows.push({ kind: "freedom", groupIndex: 0, slotIndex: r, groupLabel: null, cells });
        });
      } else {
        // Paging window (HprpDesignerFreedomPaging): chrome.rowFrom offsets the bound array index.
        const rowFrom = Math.max(0, Number(p.chrome && p.chrome.rowFrom) || 0);
        const bindRows = (element && element.bindRows) ? String(element.bindRows).trim() : "";
        for (let r = 0; r < freeRows; r++) {
          const cells = p.columns.map((col) => {
            let txt = resolveBinding(bindings, data, r + rowFrom, 0, col.id, CTX_FREEDOM);
            if (txt == null && data && col.bind && !bindings.some((b) => b.column === col.id && b.context === CTX_FREEDOM)) {
              const cb = String(col.bind).trim();
              const path = (cb.includes("[]") || cb.includes(".") || !bindRows) ? cb : (bindRows + "[]." + cb);
              txt = readAt(data, path, r + rowFrom, 0);
            }
            return {
              text: txt || " ",
              historical: false,
              center: !!col.center,
            };
          });
          rows.push({ kind: "freedom", groupIndex: 0, slotIndex: r + rowFrom, groupLabel: null, cells });
        }
      }
    } else {
      const groups = Math.max(1, p.groupCount);
      for (let g = 0; g < groups; g++) {
        const groupLabel =
          resolveBinding(bindings, data, g, 0, "month", CTX_GROUP)
          || (g < THAI_MONTHS.length ? THAI_MONTHS[g] : String(g + 1));
        for (let s = 0; s < Math.max(1, p.slotsPerGroup); s++) {
          const historical = bindings.some((b) => b.context === CTX_LAB && readBool(data, b.path, g, s))
            || readBool(data, "months[].entries[].labIsHistorical", g, s);
          const cells = [{
            text: resolveBinding(bindings, data, g, s, "day", CTX_ENTRY) || " ",
            historical,
            center: true,
          }];
          p.columns.forEach((col) => {
            cells.push({
              text: resolveBinding(bindings, data, g, s, col.id, CTX_ENTRY) || " ",
              historical: col.isLab && historical,
              center: !!col.center,
            });
          });
          rows.push({
            kind: "entry",
            groupIndex: g,
            slotIndex: s,
            groupLabel: s === 0 ? groupLabel : null,
            cells,
          });
        }
      }
    }

    return {
      preset: p,
      headerHeightMm,
      slotHeightMm: slotHeight,
      blockHeightMm: slotHeight * (rowMode === ROW_FREEDOM || rowMode === ROW_MATRIX
        ? Math.max(1, rows.length || slots)
        : Math.max(1, p.slotsPerGroup)),
      headerLabels,
      rows,
    };
  }

  function countArray(data, path) {
    if (!data || !path) return 0;
    let p = String(path).trim();
    if (p.startsWith("$.")) p = p.slice(2);
    const cut = p.indexOf("[]");
    if (cut <= 0) return 0;
    let cur = data;
    const names = p.slice(0, cut).split(".").filter(Boolean);
    for (let i = 0; i < names.length; i++) {
      if (cur == null || typeof cur !== "object" || Array.isArray(cur)) return 0;
      const name = names[i];
      if (name in cur) cur = cur[name];
      else {
        const key = Object.keys(cur).find((k) => k.toLowerCase() === name.toLowerCase());
        if (key == null) return 0;
        cur = cur[key];
      }
    }
    return Array.isArray(cur) ? cur.length : 0;
  }

  /**
   * Port of HprpDesignerFreedomPaging.Windows: a freedom-row config-table whose bound array has more
   * items than preset slots is split into windows (chrome.rowFrom / rowCount) — one per page in the
   * flow, same as the PDF. Returns null when no paging is needed.
   */
  function freedomWindows(element, preset, data) {
    if (!element || String(element.type || "").toLowerCase() !== "config-table") return null;
    if (element.chrome && element.chrome.rowFrom != null) return null;
    if (!preset || String(preset.rowMode || "").toLowerCase() !== ROW_FREEDOM) return null;
    if (preset.staticRows && preset.staticRows.length) return null;
    const slots = Math.max(1, Number(preset.freedomRowCount) || 1);
    let items = 0;
    (element.bindings || []).forEach((b) => {
      if (String(b.context || "").toLowerCase() !== CTX_FREEDOM) return;
      items = Math.max(items, countArray(data, b.path));
    });
    if (items <= slots) return null;
    const pages = Math.ceil(items / slots);
    const windows = [];
    for (let i = 0; i < pages; i++) {
      windows.push({ rowFrom: i * slots, rowCount: slots });
    }
    return windows;
  }

  global.TableLayoutEngine = {
    resolveBinding,
    rowExists,
    countArray,
    freedomWindows,
    mergeColumns,
    resolvePreset,
    buildLayout,
    budgetSlotHeight,
    ROW_ANNUAL,
    ROW_MONTHLY,
    ROW_FREEDOM,
    ROW_MATRIX,
  };
})(window);
