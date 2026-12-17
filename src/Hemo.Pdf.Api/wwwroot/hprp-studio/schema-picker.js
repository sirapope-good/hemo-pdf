/*
 * HEM-1074 Phase 2: context-aware bind picker + strict bind validation for HPRP Studio.
 * Pure helpers (no DOM needed except renderPopover) so tests can run them in Node.
 * Path rules match HprpJsonPath / HprpSchemaCatalog.cs: optional "$.", case-insensitive names,
 * [n] / [] / [*] indexes, ".length" on arrays and [name=a|b] lookups in named item arrays.
 */
(function (global) {
  "use strict";

  const ORIGIN_BADGE = { backend: "BE", computed: "Computed", sample: "Sample" };

  function normalizeBind(path) {
    let p = String(path == null ? "" : path).trim();
    if (!p) return "";
    if (p === "$" || p.indexOf("$.") === 0) return p;
    if (p.charAt(0) === "$") return p;
    return "$." + p.replace(/^\.+/, "");
  }

  /** Split "a.b[name=x.y].c" on dots that are outside brackets. */
  function splitTokens(rest) {
    const out = [];
    let depth = 0, start = 0;
    for (let i = 0; i < rest.length; i++) {
      const ch = rest.charAt(i);
      if (ch === "[") depth++;
      else if (ch === "]") depth = Math.max(0, depth - 1);
      else if (ch === "." && depth === 0) { out.push(rest.slice(start, i)); start = i + 1; }
    }
    out.push(rest.slice(start));
    return out.filter((t) => t.length > 0);
  }

  function parseToken(tok) {
    const m = /^([^\[]*)((?:\[[^\]]*\])*)$/.exec(tok);
    if (!m) return null;
    const idx = (m[2] || "").match(/\[[^\]]*\]/g) || [];
    return { name: m[1], indexes: idx.map((s) => s.slice(1, -1)) };
  }

  /** Schema notation, lower-cased key: "$.a.b[]" -> "a.b[]". Every index becomes []. */
  function canonKey(path) {
    let p = normalizeBind(path);
    if (p.indexOf("$.") === 0) p = p.slice(2);
    else if (p === "$") return "";
    const parts = [];
    for (const tok of splitTokens(p)) {
      const t = parseToken(tok);
      if (!t) return null;
      parts.push(t.name.toLowerCase() + t.indexes.map(() => "[]").join(""));
    }
    return parts.join(".");
  }

  function displayPath(path) {
    let p = String(path || "").trim();
    if (p.indexOf("$.") === 0) p = p.slice(2);
    return p;
  }

  function nameMatches(itemName, wanted) {
    const a = String(itemName || "").toLowerCase();
    const b = String(wanted || "").toLowerCase();
    if (!b) return false;
    return a === b || a.endsWith(":" + b) || a.endsWith("." + b);
  }

  function inferKind(f) {
    if (f.kind) return String(f.kind).toLowerCase();
    const t = String(f.type || "").toLowerCase();
    if (t === "array") return "array";
    if (t === "object") return "object";
    if (t === "boolean" || t === "bool") return "boolean";
    if (t === "date" || t === "datetime") return "date";
    return "scalar";
  }

  /**
   * Merge schemas (live BE schema from /packages/{id}/schema, adapter file schema) into one catalog.
   * The first authoritative schema (source backend-live / local-model-fallback) decides strictness.
   */
  function buildCatalog(schemas) {
    const list = (Array.isArray(schemas) ? schemas : [schemas]).filter((s) => s && Array.isArray(s.fields));
    const entries = [];
    const nodes = new Map();
    let source = null, authoritative = false, status = null, version = null;
    list.forEach((schema) => {
      if (schema.authoritative && !authoritative) {
        authoritative = true;
        source = schema.source || "backend-live";
        status = schema.schemaStatus || null;
        version = schema.schemaVersion || null;
      } else if (!source) {
        source = schema.source || (schema.derivedFromSample ? "sample" : "adapter-file");
      }
      const defaultOrigin = schema.derivedFromSample ? "sample" : (schema.authoritative ? "backend" : "sample");
      const walk = (fields) => (fields || []).forEach((f) => {
        if (!f) return;
        if (f.path) {
          const key = canonKey(f.path);
          if (key) {
            const kind = inferKind(f);
            const prev = nodes.get(key);
            if (prev) {
              if (!prev.dynamicKeys && Array.isArray(f.dynamicKeys)) {
                prev.dynamicKeys = f.dynamicKeys.slice();
                prev.dynamicKeysComplete = !!f.dynamicKeysComplete;
              }
              if (!prev.label && f.label) prev.label = f.label;
              if (prev.example == null && f.example != null) prev.example = f.example;
            } else {
              const e = {
                path: displayPath(f.path),
                key,
                label: f.label || "",
                group: f.group || "",
                kind,
                type: f.type || "",
                origin: f.origin || defaultOrigin,
                description: f.description || "",
                example: f.example,
                openKeys: !!f.openKeys,
                dynamicKeys: Array.isArray(f.dynamicKeys) ? f.dynamicKeys.slice() : null,
                dynamicKeysComplete: !!f.dynamicKeysComplete,
              };
              nodes.set(key, e);
              entries.push(e);
              if (kind === "array" && !nodes.has(key + "[]")) nodes.set(key + "[]", { key: key + "[]", kind: "object", pseudo: true, parent: e });
            }
          }
        }
        if (f.children) walk(f.children);
      });
      walk(schema.fields);
    });
    // Parents implied by deeper paths ("a.b[].c" implies "a", "a.b", "a.b[]").
    Array.from(nodes.keys()).forEach((key) => {
      const segs = key.split(".");
      for (let i = 1; i < segs.length; i++) {
        let prefix = segs.slice(0, i).join(".");
        while (prefix) {
          if (!nodes.has(prefix)) nodes.set(prefix, { key: prefix, kind: prefix.endsWith("[]") ? "object" : "object", pseudo: true });
          if (prefix.endsWith("[]")) {
            const base = prefix.slice(0, -2);
            if (!nodes.has(base)) nodes.set(base, { key: base, kind: "array", pseudo: true });
            prefix = base;
          } else break;
        }
      }
    });
    // Computed arrays without item fields (empty in the sample, e.g. hdRows on an HDF record): items are open.
    const allKeys = Array.from(nodes.keys());
    allKeys.forEach((k) => {
      const n = nodes.get(k);
      if (!k.endsWith("[]") || !n.parent || n.parent.origin !== "computed") return;
      if (!allKeys.some((o) => o.indexOf(k + ".") === 0)) n.openKeys = true;
    });
    return { entries, nodes, source: source || "none", authoritative, schemaStatus: status, schemaVersion: version };
  }

  function lookup(catalog, key) {
    return catalog && catalog.nodes ? catalog.nodes.get(key) || null : null;
  }

  function hasOpenAncestor(catalog, key) {
    const segs = key.split(".");
    for (let i = segs.length - 1; i > 0; i--) {
      const n = lookup(catalog, segs.slice(0, i).join("."));
      if (n && n.openKeys) return true;
    }
    return false;
  }

  /**
   * Validate one bind against the catalog. status: "ok" | "unknown" | "unknown-key" | "skip".
   * Only an authoritative catalog says "unknown"; otherwise every bind is "skip" (no false positives).
   */
  function validateBind(catalog, bind) {
    const p = normalizeBind(bind);
    if (!p || p === "$") return { status: "skip" };
    if (p.indexOf("$.") !== 0) return { status: "skip" }; // $branding.* etc.
    if (!catalog || !catalog.nodes || !catalog.nodes.size) return { status: "skip" };
    const tokens = splitTokens(p.slice(2));
    let key = "";
    for (let i = 0; i < tokens.length; i++) {
      const t = parseToken(tokens[i]);
      if (!t) return { status: "skip" };
      if (t.name === "length" && !t.indexes.length && i === tokens.length - 1) {
        const n = lookup(catalog, key);
        if (n && n.kind === "array") return { status: "ok", entry: n };
      }
      if (t.name) {
        const next = (key ? key + "." : "") + t.name.toLowerCase();
        if (!lookup(catalog, next)) {
          if (key && (lookup(catalog, key) || {}).openKeys) return { status: "ok" };
          if (hasOpenAncestor(catalog, next)) return { status: "ok" };
          if (!catalog.authoritative) return { status: "skip" };
          return { status: "unknown", message: "ไม่พบ field '" + displayPath(p) + "' ใน schema (" + catalog.source + ")" };
        }
        key = next;
      }
      for (const raw of t.indexes) {
        const arr = lookup(catalog, key);
        if (!arr) return catalog.authoritative ? { status: "unknown", message: "ไม่พบ array '" + key + "'" } : { status: "skip" };
        const nm = /^name\s*=\s*(.*)$/i.exec(raw.trim());
        if (nm) {
          const wanted = nm[1].split("|").map((s) => s.trim()).filter(Boolean);
          const keys = arr.dynamicKeys || (arr.parent && arr.parent.dynamicKeys);
          const complete = arr.dynamicKeysComplete || (arr.parent && arr.parent.dynamicKeysComplete);
          if (catalog.authoritative && keys && complete && wanted.length
            && !wanted.some((w) => keys.some((k) => nameMatches(k, w))))
            return { status: "unknown-key", message: "ไม่พบรายการ [name=" + wanted.join("|") + "] ใน '" + displayPath(arr.path || key) + "' (มี: " + keys.slice(0, 12).join(", ") + (keys.length > 12 ? ", …" : "") + ")" };
        }
        key = key + "[]";
        if (!lookup(catalog, key)) return catalog.authoritative ? { status: "unknown", message: "'" + displayPath(p) + "' ไม่ใช่ array ใน schema" } : { status: "skip" };
      }
    }
    return { status: "ok", entry: lookup(catalog, key) };
  }

  function containingArray(catalog, entry) {
    const k = entry.key;
    const at = k.lastIndexOf("[]");
    if (at < 0) return null;
    return { arrayKey: k.slice(0, at), rest: k.slice(at + 2) };
  }

  function toOption(e, path) {
    return {
      path,
      label: e.label || "",
      group: e.group || "",
      origin: e.origin || "",
      badge: ORIGIN_BADGE[e.origin] || "",
      kind: e.kind,
      type: e.type,
      description: e.description || "",
      example: e.example,
      isDate: e.kind === "date" || /date|time$/i.test(e.path.split(".").pop() || ""),
    };
  }

  /** Scalar path for one value: single-array item paths expand to [name=key] when names are known, else [0]. */
  function scalarPaths(catalog, e) {
    const path = e.path;
    const first = path.indexOf("[]");
    if (first < 0) return [path];
    if (path.indexOf("[]", first + 2) < 0) {
      const arr = lookup(catalog, e.key.slice(0, e.key.indexOf("[]")));
      if (arr && arr.dynamicKeys && arr.dynamicKeys.length) {
        return arr.dynamicKeys.map((k) => path.slice(0, first) + "[name=" + k + "]" + path.slice(first + 2));
      }
    }
    return [path.replace(/\[\]/g, "[0]")];
  }

  /**
   * Picker options for a context:
   *  scalar  - one value (text, field rows, headers)
   *  options - check/radio items: boolean / yesNo / [name=] leaves first
   *  rows    - array roots (bindRows / rowsFromBind)
   *  column  - item fields of ctx.rowsPath ("x[]" relative paths kept as schema notation)
   *  any     - every non-object leaf
   */
  function optionsFor(catalog, ctx) {
    ctx = ctx || {};
    const mode = ctx.mode || "scalar";
    if (!catalog || !catalog.entries) return [];
    const out = [];
    const seen = new Set();
    const push = (e, p) => {
      if (!p || seen.has(p.toLowerCase())) return;
      seen.add(p.toLowerCase());
      out.push(toOption(e, p));
    };
    if (mode === "rows") {
      catalog.entries.filter((e) => e.kind === "array").forEach((e) => push(e, e.path));
      return out;
    }
    if (mode === "column") {
      const rk = canonKey(ctx.rowsPath || "");
      catalog.entries.forEach((e) => {
        if (e.kind === "object" || e.kind === "array") return;
        if (rk) {
          if (e.key.indexOf(rk + "[].") !== 0) return;
          const rest = e.path.slice(e.path.toLowerCase().indexOf("[].", rk.length - 2) + 3);
          if (rest.indexOf("[]") >= 0) return;
          push(e, e.path);
        } else if (e.key.indexOf("[]") >= 0) push(e, e.path);
      });
      return out;
    }
    catalog.entries.forEach((e) => {
      if (e.kind === "object") return;
      if (e.kind === "array" && mode !== "any") return;
      scalarPaths(catalog, e).forEach((p) => push(e, p));
    });
    if (mode === "options") {
      const score = (o) => (o.kind === "boolean" ? 0 : /\[name=/.test(o.path) ? 1 : /(yesno|checked)$/i.test(o.path) ? 0 : 2);
      return out.map((o, i) => ({ o, i })).sort((a, b) => score(a.o) - score(b.o) || a.i - b.i).map((x) => x.o);
    }
    return out;
  }

  /** Every bind in a layout with where it lives (same walk as HprpSchemaBindValidator.CollectBinds). */
  function collectBinds(layout) {
    const out = [];
    const add = (where, bind) => { if (typeof bind === "string" && bind.trim()) out.push({ where, bind: bind.trim() }); };
    const visit = (el, where) => {
      if (!el || typeof el !== "object") return;
      const w = where + (el.id ? "#" + el.id : el.type ? "(" + el.type + ")" : "");
      add(w + ".bind", el.bind);
      add(w + ".bindRows", el.bindRows);
      add(w + ".columnHeadersBind", el.columnHeadersBind);
      (Array.isArray(el.bindParagraphs) ? el.bindParagraphs : []).forEach((b, i) => add(w + ".bindParagraphs[" + i + "]", b));
      (Array.isArray(el.omitWhenEmpty) ? el.omitWhenEmpty : []).forEach((b, i) => add(w + ".omitWhenEmpty[" + i + "]", b));
      if (typeof el.omitWhenEmpty === "string") add(w + ".omitWhenEmpty", el.omitWhenEmpty);
      if (el.chrome && typeof el.chrome === "object") add(w + ".chrome.rowsFromBind", el.chrome.rowsFromBind);
      (Array.isArray(el.items) ? el.items : []).forEach((it, i) => {
        if (!it || typeof it !== "object") return;
        add(w + ".items[" + i + "].bind", it.bind);
        add(w + ".items[" + i + "].bind2", it.bind2);
      });
      (Array.isArray(el.segments) ? el.segments : []).forEach((s, i) => { if (s && typeof s === "object") add(w + ".segments[" + i + "].bind", s.bind); });
      (Array.isArray(el.fields) ? el.fields : []).forEach((f, i) => {
        if (!f || typeof f !== "object") return;
        add(w + ".fields[" + i + "].bind", f.bind);
        (Array.isArray(f.segments) ? f.segments : []).forEach((s, j) => { if (s && typeof s === "object") add(w + ".fields[" + i + "].segments[" + j + "].bind", s.bind); });
      });
      (Array.isArray(el.bindings) ? el.bindings : []).forEach((b, i) => {
        if (!b || typeof b.path !== "string" || !b.path.trim()) return;
        add(w + ".bindings[" + i + "].path", b.path);
      });
      (Array.isArray(el.children) ? el.children : []).forEach((c, i) => visit(c, w + ".children[" + i + "]"));
    };
    const elements = layout && Array.isArray(layout.elements) ? layout.elements : [];
    elements.forEach((el, i) => visit(el, "elements[" + i + "]"));
    return out;
  }

  function joinRowPath(rows, col) {
    const c = String(col || "").trim();
    if (!c || c.charAt(0) === "$") return c;
    return normalizeBind(rows).replace(/\[\]$/, "") + "[]." + c.replace(/^\.+/, "");
  }

  /** Intentional blanks (designer spacers) are never problems. */
  function isIntentionalBlank(bind) {
    const k = canonKey(bind) || "";
    return k === "defaultform.blank" || /__blank$/.test(k);
  }

  function validateLayout(catalog, layout) {
    const issues = [];
    collectBinds(layout).forEach(({ where, bind }) => {
      if (isIntentionalBlank(bind)) return;
      const r = validateBind(catalog, bind);
      if (r.status === "unknown" || r.status === "unknown-key") issues.push({ where, bind, status: r.status, message: r.message });
    });
    return issues;
  }

  /** Sample check with [name=] support: true / false / null (can't tell). */
  function samplePathStatus(sample, path) {
    const p = normalizeBind(path);
    if (!p || !sample || typeof sample !== "object") return null;
    if (p === "$") return true;
    if (p.indexOf("$.") !== 0) return null;
    let cur = sample;
    const tokens = splitTokens(p.slice(2));
    for (let i = 0; i < tokens.length; i++) {
      const t = parseToken(tokens[i]);
      if (!t) return null;
      if (t.name) {
        if (t.name === "length" && Array.isArray(cur) && !t.indexes.length) return true;
        if (cur === null || cur === undefined) return null;
        if (typeof cur !== "object" || Array.isArray(cur)) return false;
        let key = Object.prototype.hasOwnProperty.call(cur, t.name) ? t.name : null;
        if (key === null) {
          const lower = t.name.toLowerCase();
          key = Object.keys(cur).find((k) => k.toLowerCase() === lower) || null;
        }
        if (key === null) return false;
        cur = cur[key];
      }
      for (const raw of t.indexes) {
        if (cur === null || cur === undefined) return null;
        if (!Array.isArray(cur)) return false;
        if (!cur.length) return null;
        const nm = /^name\s*=\s*(.*)$/i.exec(raw.trim());
        if (nm) {
          const wanted = nm[1].split("|").map((s) => s.trim()).filter(Boolean);
          const hit = cur.find((it) => it && typeof it === "object" && wanted.some((w) => nameMatches(it.name, w)));
          if (!hit) return null; // sample may simply lack this item; the schema decides
          cur = hit;
          continue;
        }
        const at = raw === "" || raw === "*" ? 0 : Number(raw);
        if (!Number.isInteger(at) || at < 0 || at >= cur.length) return null;
        cur = cur[at];
      }
    }
    return true;
  }

  function schemaStatusText(catalog) {
    if (!catalog || !catalog.entries || !catalog.entries.length) return { text: "No schema", tone: "warn" };
    const s = catalog.schemaStatus || {};
    if (catalog.source === "backend-live") return { text: "BE Live" + (s.cached ? " (cached)" : ""), tone: "ok", title: "schema " + (catalog.schemaVersion || "") };
    if (catalog.source === "local-model-fallback")
      return { text: "Local Fallback", tone: "warn", title: "ใช้ schema จาก model ใน Hemo-PDF" + (s.fallbackReason ? " — " + s.fallbackReason : "") };
    return { text: catalog.source === "sample" ? "Sample only" : "Adapter file", tone: "muted" };
  }

  /** Searchable popover (group, label, BE / Computed badge). onPick(path). Returns the element. */
  function renderPopover(doc, options, opts) {
    opts = opts || {};
    const box = doc.createElement("div");
    box.className = "hprp-bind-popover";
    const search = doc.createElement("input");
    search.type = "search";
    search.placeholder = "ค้นหา field (ชื่อ / path)…";
    search.value = opts.query || "";
    const list = doc.createElement("div");
    list.className = "hprp-bind-popover-list";
    box.appendChild(search);
    box.appendChild(list);
    const draw = () => {
      const q = search.value.trim().toLowerCase();
      list.innerHTML = "";
      let lastGroup = null, shown = 0;
      for (const o of options) {
        if (q && (o.path + " " + o.label + " " + o.group + " " + o.description).toLowerCase().indexOf(q) < 0) continue;
        if (shown++ > 300) break;
        if (o.group !== lastGroup) {
          lastGroup = o.group;
          const g = doc.createElement("div");
          g.className = "hprp-bind-group";
          g.textContent = o.group || "อื่น ๆ";
          list.appendChild(g);
        }
        const row = doc.createElement("button");
        row.type = "button";
        row.className = "hprp-bind-option";
        row.dataset.path = o.path;
        const lab = doc.createElement("span");
        lab.className = "hprp-bind-label";
        lab.textContent = o.label || o.path;
        const pth = doc.createElement("code");
        pth.textContent = o.path;
        row.appendChild(lab);
        if (o.badge) {
          const b = doc.createElement("span");
          b.className = "hprp-bind-badge hprp-bind-badge-" + o.badge.toLowerCase();
          b.textContent = o.badge;
          row.appendChild(b);
        }
        row.appendChild(pth);
        if (o.example != null && String(o.example).trim()) row.title = "ตัวอย่าง: " + String(o.example);
        row.addEventListener("mousedown", (ev) => { ev.preventDefault(); if (opts.onPick) opts.onPick(o.path, o); });
        list.appendChild(row);
      }
      if (!shown) {
        const none = doc.createElement("div");
        none.className = "muted";
        none.textContent = "ไม่พบ field";
        list.appendChild(none);
      }
    };
    search.addEventListener("input", draw);
    draw();
    return box;
  }

  // ── HEM-1074 pre-staging: defaults for a newly added field-row / segment ──
  // The classic example (gender ☑ options + birth date) belongs to clinical-10 (demographics.*). It is only pre-bound
  // when the ACTIVE schema really has that field; otherwise the segment starts unbound with a placeholder label so
  // strict publish never rejects a fresh row with bind-unknown (e.g. on clinical-03 hemosheet) and the user picks the
  // field from the Smart Picker (Ctrl+Space).
  const FIELD_ROW_EXAMPLE = {
    options: {
      kind: "options",
      label: "เพศ",
      bind: "$.demographics.gender",
      flex: 1,
      options: [
        { value: "ชาย", label: "ชาย", match: ["M", "Male", "ชาย"] },
        { value: "หญิง", label: "หญิง", match: ["F", "Female", "หญิง"] },
      ],
    },
    text: { kind: "text", label: "วันเกิด", bind: "$.demographics.birthDate", flex: 1.2, blankLine: true },
  };
  const FIELD_ROW_UNBOUND = {
    options: {
      kind: "options",
      label: "หัวข้อ",
      flex: 1,
      options: [
        { value: "ตัวเลือก 1", label: "ตัวเลือก 1" },
        { value: "ตัวเลือก 2", label: "ตัวเลือก 2" },
      ],
    },
    text: { kind: "text", label: "หัวข้อ", flex: 1.2, blankLine: true },
  };

  /** True only when the catalog has a node for the bind (not merely "can't tell" / open-keys ancestor). */
  function isKnownBind(catalog, bind) {
    if (!catalog || !catalog.nodes || !catalog.nodes.size) return false;
    const r = validateBind(catalog, bind);
    return r.status === "ok" && !!r.entry;
  }

  /** One new field-row segment ("options" | "text") for the active schema catalog (null = not loaded → unbound). */
  function defaultFieldRowSegment(kind, catalog) {
    const k = kind === "options" ? "options" : "text";
    const example = FIELD_ROW_EXAMPLE[k];
    return JSON.parse(JSON.stringify(isKnownBind(catalog, example.bind) ? example : FIELD_ROW_UNBOUND[k]));
  }

  /** Segments of a newly added field-row: [options, text]. */
  function defaultFieldRowSegments(catalog) {
    return [defaultFieldRowSegment("options", catalog), defaultFieldRowSegment("text", catalog)];
  }

  const api = {
    normalizeBind, splitTokens, canonKey, buildCatalog, validateBind, optionsFor, collectBinds,
    validateLayout, samplePathStatus, schemaStatusText, renderPopover, isIntentionalBlank, joinRowPath,
    isKnownBind, defaultFieldRowSegment, defaultFieldRowSegments,
  };
  global.HprpSchemaPicker = api;
  if (typeof module !== "undefined" && module.exports) module.exports = api;
})(typeof window !== "undefined" ? window : globalThis);
