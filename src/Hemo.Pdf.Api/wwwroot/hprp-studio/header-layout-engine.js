/**
 * Port of HprpHeaderLayoutEngine (C#) — Studio HTML canvas for config-header.
 */
(function (global) {
  const BOTTOM_DIAGNOSIS = "diagnosis";
  const BOTTOM_CHECKLIST = "checklist-patient";
  const BOTTOM_NONE = "none";

  // Review fix 4: mirrors the unified C# HprpJsonPath (optional "$.", exact then case-insensitive names,
  // [n] indexes, booleans Yes / No) so the canvas prints what the PDF prints.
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
  function readAt(data, path) {
    if (!data || !path) return null;
    let p = String(path).trim();
    if (p.startsWith("$.")) p = p.slice(2);
    else if (p.startsWith("$")) return null;
    else p = p.replace(/^\.+/, "");
    const parts = splitPathTokens(p);
    let cur = data;
    for (let i = 0; i < parts.length; i++) {
      const m = /^([^\[]*)((?:\[(?:\d+|name=[^\]]*)\])*)$/i.exec(parts[i]);
      if (!m) return null;
      if (m[1]) {
        if (m[1].toLowerCase() === "length" && Array.isArray(cur) && !m[2]) { cur = cur.length; continue; }
        if (cur == null || typeof cur !== "object" || Array.isArray(cur)) return null;
        let key = Object.prototype.hasOwnProperty.call(cur, m[1]) ? m[1] : null;
        if (key === null) {
          const lower = m[1].toLowerCase();
          key = Object.keys(cur).find((k) => k.toLowerCase() === lower) || null;
        }
        if (key === null) return null;
        cur = cur[key];
      }
      const idx = ((m[2] || "").match(/\[([^\]]*)\]/g) || []).map((x) => x.slice(1, -1).trim());
      for (let j = 0; j < idx.length; j++) {
        if (!Array.isArray(cur)) return null;
        if (/^name=/i.test(idx[j])) {
          const hit = findByName(cur, idx[j]);
          if (hit === undefined) return null;
          cur = hit;
          continue;
        }
        cur = cur[Number(idx[j])];
      }
    }
    if (cur == null) return null;
    if (Array.isArray(cur)) {
      return cur.filter((x) => x != null && String(x).trim() !== "").map(String).join(", ") || null;
    }
    if (typeof cur === "boolean") return cur ? "Yes" : "No";
    return String(cur);
  }

  // ── Review fix 4: per-bind display format (port of HprpBindFormat.cs) ──
  const TH_MONTHS = ["\u0e21\u0e01\u0e23\u0e32\u0e04\u0e21", "\u0e01\u0e38\u0e21\u0e20\u0e32\u0e1e\u0e31\u0e19\u0e18\u0e4c", "\u0e21\u0e35\u0e19\u0e32\u0e04\u0e21", "\u0e40\u0e21\u0e29\u0e32\u0e22\u0e19", "\u0e1e\u0e24\u0e29\u0e20\u0e32\u0e04\u0e21", "\u0e21\u0e34\u0e16\u0e38\u0e19\u0e32\u0e22\u0e19",
    "\u0e01\u0e23\u0e01\u0e0e\u0e32\u0e04\u0e21", "\u0e2a\u0e34\u0e07\u0e2b\u0e32\u0e04\u0e21", "\u0e01\u0e31\u0e19\u0e22\u0e32\u0e22\u0e19", "\u0e15\u0e38\u0e25\u0e32\u0e04\u0e21", "\u0e1e\u0e24\u0e28\u0e08\u0e34\u0e01\u0e32\u0e22\u0e19", "\u0e18\u0e31\u0e19\u0e27\u0e32\u0e04\u0e21"];
  const TH_MONTHS_ABBR = ["\u0e21.\u0e04.", "\u0e01.\u0e1e.", "\u0e21\u0e35.\u0e04.", "\u0e40\u0e21.\u0e22.", "\u0e1e.\u0e04.", "\u0e21\u0e34.\u0e22.",
    "\u0e01.\u0e04.", "\u0e2a.\u0e04.", "\u0e01.\u0e22.", "\u0e15.\u0e04.", "\u0e1e.\u0e22.", "\u0e18.\u0e04."];
  const EN_MONTHS = ["January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December"];

  function parseBindDate(text) {
    const s = String(text || "").trim();
    let m = /^(\d{1,2})\/(\d{1,2})\/(\d{4})(?:\s+(\d{1,2}):(\d{2})(?::(\d{2}))?)?$/.exec(s);
    let d = null;
    if (m) d = { y: +m[3], M: +m[2], d: +m[1], H: +(m[4] || 0), m: +(m[5] || 0) };
    else if ((m = /^(\d{4})-(\d{2})-(\d{2})(?:[T\s](\d{2}):(\d{2}))?/.exec(s))) d = { y: +m[1], M: +m[2], d: +m[3], H: +(m[4] || 0), m: +(m[5] || 0) };
    if (!d || d.M < 1 || d.M > 12 || d.d < 1 || d.d > 31) return null;
    if (d.y > 2400) d.y -= 543;
    return d;
  }

  function pad(n, w) { return String(n).padStart(w, "0"); }

  /** Same spec as C#: "date:ce" | "date:be" | "date:ce-en" [":" pattern]; unknown → value unchanged. */
  // qe11 Phase 2: "time" / "time:HH:mm" — clock time as written (no zone conversion), same as HprpBindFormat.
  function applyTimeFormat(text, spec) {
    const pattern = (spec.length > 5 ? spec.slice(5).trim() : "") || "HH:mm";
    const m = /(?:^|T|\s)(\d{1,2}):(\d{2})(?::\d{2}(?:\.\d+)?)?\s*(Z|[+-]\d{2}:?\d{2})?$/.exec(text);
    if (!m) return null;
    const h = parseInt(m[1], 10);
    const mi = parseInt(m[2], 10);
    if (h > 23 || mi > 59) return null;
    return pattern.replace(/HH|H|mm/g, (t) => (t === "HH" ? pad(h, 2) : t === "H" ? String(h) : pad(mi, 2)));
  }

  function applyBindFormat(value, format) {
    if (value == null || String(value).trim() === "" || !format) return value;
    const spec = String(format).trim();
    const lower = spec.toLowerCase();
    if (lower === "time" || lower.indexOf("time:") === 0) {
      const t = applyTimeFormat(String(value).trim(), spec);
      return t == null ? value : t;
    }
    if (lower.indexOf("date:") !== 0) return value;
    const rest = spec.slice(5);
    const c = rest.indexOf(":");
    const era = (c < 0 ? rest : rest.slice(0, c)).trim().toLowerCase();
    const pattern = (c < 0 ? "" : rest.slice(c + 1)) || "dd/MM/yyyy";
    if (era !== "ce" && era !== "be" && era !== "ce-en") return value;
    const d = parseBindDate(value);
    if (!d) return value;
    const year = era === "be" ? d.y + 543 : d.y;
    const months = era === "ce-en" ? EN_MONTHS : TH_MONTHS;
    const abbr = era === "ce-en" ? EN_MONTHS.map((x) => x.slice(0, 3)) : TH_MONTHS_ABBR;
    return pattern.replace(/yyyy|yy|MMMM|MMM|MM|M|dd|d|HH|H|mm/g, (t) => {
      switch (t) {
        case "yyyy": return pad(year, 4);
        case "yy": return pad(year % 100, 2);
        case "MMMM": return months[d.M - 1];
        case "MMM": return abbr[d.M - 1];
        case "MM": return pad(d.M, 2);
        case "M": return String(d.M);
        case "dd": return pad(d.d, 2);
        case "d": return String(d.d);
        case "HH": return pad(d.H, 2);
        case "H": return String(d.H);
        case "mm": return pad(d.m, 2);
        default: return t;
      }
    });
  }

  function blank(v) {
    return v == null || String(v).trim() === "" ? "" : String(v).trim();
  }

  function resolveBottomMode(preset, bottomModeOverride) {
    const raw = (bottomModeOverride != null && String(bottomModeOverride).trim() !== "")
      ? String(bottomModeOverride)
      : (preset && preset.bottomMode) || BOTTOM_DIAGNOSIS;
    const mode = String(raw).trim().toLowerCase();
    if (mode === BOTTOM_CHECKLIST || mode === BOTTOM_NONE || mode === BOTTOM_DIAGNOSIS) return mode;
    return BOTTOM_DIAGNOSIS;
  }

  function resolveBottomSource(preset, mode) {
    if (mode === BOTTOM_NONE) return { heightMm: 0, fields: [] };
    const sets = preset && preset.bottomFieldSets;
    if (sets) {
      const key = Object.keys(sets).find((k) => String(k).toLowerCase() === mode);
      if (key && sets[key]) {
        const set = sets[key];
        return {
          heightMm: Number(set.heightMm) > 0
            ? Number(set.heightMm)
            : (Number(preset.bottomRowHeightMm) > 0 ? Number(preset.bottomRowHeightMm) : 5.4),
          fields: set.fields || [],
        };
      }
    }
    if (mode === BOTTOM_DIAGNOSIS && preset && preset.bottomFields && preset.bottomFields.length) {
      return {
        heightMm: Number(preset.bottomRowHeightMm) > 0 ? Number(preset.bottomRowHeightMm) : 5.4,
        fields: preset.bottomFields,
      };
    }
    return { heightMm: 0, fields: [] };
  }

  function buildLayout(preset, data, fallbackTitle, bottomModeOverride) {
    const cols = preset.columns || [];
    const titleCol = cols.find((c) => String(c.kind || "").toLowerCase() === "title");
    const logoCol = cols.find((c) => String(c.kind || "").toLowerCase() === "logo");
    const title = blank(readAt(data, (titleCol && titleCol.bind) || "$.title"))
      || fallbackTitle
      || "";
    const logo = blank(readAt(data, (logoCol && logoCol.bind) || "$.header.logoBase64"));
    const unitName = blank(readAt(data, "$.header.unit.fullName"));

    const metaLines = (preset.metaLines || []).map((line) => ({
      id: line.id,
      label: line.label || "",
      value: blank(applyBindFormat(readAt(data, line.bind), line.format)),
      label2: line.label2 || null,
      value2: line.bind2 ? blank(applyBindFormat(readAt(data, line.bind2), line.format)) : null,
      weight: Number(line.weight) || 1,
    }));

    const mode = resolveBottomMode(preset, bottomModeOverride);
    const bottomSrc = resolveBottomSource(preset, mode);
    const bottomFields = (bottomSrc.fields || [])
      .filter((f) => !f.whenHdPerWeek || preset.showHdPerWeek)
      .map((line) => ({
        id: line.id,
        label: line.label || "",
        value: blank(applyBindFormat(readAt(data, line.bind), line.format)),
        weight: Math.max(0.1, Number(line.weight) || 1),
        row: Math.max(0, Number(line.row) || 0),
      }));
    const bottomRowCount = bottomFields.length
      ? Math.max(1, ...bottomFields.map((f) => f.row + 1))
      : 0;

    return {
      preset,
      titleRowHeightMm: Number(preset.titleRowHeightMm) > 0 ? Number(preset.titleRowHeightMm) : 21.6,
      bottomRowHeightMm: bottomSrc.heightMm,
      titleText: title,
      logoBase64: logo || null,
      logoFallbackText: unitName,
      metaLines,
      bottomFields,
      bottomMode: mode,
      bottomRowCount,
      showDateAndHdNo: !!preset.showDateAndHdNo,
      dateText: blank(readAt(data, "$.header.cycleStartTime")),
      hdNoText: blank(readAt(data, "$.header.treatmentNo")),
    };
  }

  /** Convert band columns to display fractions for a given content width (mm).
   * Fixed mm columns scale with content width so landscape stays proportional to portrait (design base 206). */
  function bandFractions(columns, contentWMm) {
    const cols = columns || [];
    const designW = 206;
    const w = Math.max(1, Number(contentWMm) || designW);
    const scaleFixed = w / designW;
    let fixed = 0;
    let weightSum = 0;
    cols.forEach((c) => {
      if (c.widthMm != null && Number(c.widthMm) > 0) fixed += Number(c.widthMm) * scaleFixed;
      else weightSum += Math.max(0.1, Number(c.weight) || 1);
    });
    const remain = Math.max(1, w - fixed);
    return cols.map((c) => {
      if (c.widthMm != null && Number(c.widthMm) > 0)
        return (Number(c.widthMm) * scaleFixed) / w;
      const weight = Math.max(0.1, Number(c.weight) || 1);
      return (remain * (weight / (weightSum || 1))) / w;
    });
  }

  // HEM-1074 Phase 3: port of HprpBindFormat.Affix — prefix / suffix only around a non-empty value
  // (a blank bind never shows a dangling " Kg" / " ml").
  function applyAffix(value, prefix, suffix) {
    if (value == null || String(value).trim() === "") return value;
    if (!prefix && !suffix) return value;
    return String(prefix || "") + String(value) + String(suffix || "");
  }

  // HEM-1074 Phase 3: port of ConfigurableFieldRowComposer.ResolveSegmentValue + emptyText for a text segment:
  // bound value (format, then prefix / suffix) -> segment text (prefix / suffix only when unbound) -> emptyText
  // (never wrapped). "" when everything is blank, so the caller prints its blank filler.
  function resolveSegmentText(seg, data) {
    if (!seg) return "";
    const blankV = (v) => v == null || String(v).trim() === "";
    const v = seg.bind && data ? applyBindFormat(readAt(data, seg.bind), seg.format) : null;
    if (!blankV(v)) return String(applyAffix(String(v), seg.prefix, seg.suffix));
    if (!blankV(seg.text)) {
      const t = String(seg.text).trim();
      return seg.bind ? t : String(applyAffix(t, seg.prefix, seg.suffix));
    }
    if (!blankV(seg.emptyText)) return String(seg.emptyText);
    return "";
  }

  global.HeaderLayoutEngine = {
    applyAffix,
    resolveSegmentText,
    buildLayout,
    bandFractions,
    readAt,
    applyBindFormat,
    resolveBottomMode,
    BOTTOM_DIAGNOSIS,
    BOTTOM_CHECKLIST,
    BOTTOM_NONE,
  };
})(window);
