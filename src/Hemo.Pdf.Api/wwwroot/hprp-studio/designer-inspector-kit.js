/**
 * HPRP Studio — Phase 6 inspector kit (Figma-like controls, no framework).
 * Pure helpers (snap / mixed / step math) + small DOM builders used by designer-studio.js:
 *   section()        collapsible property group (<details>, open state remembered per key)
 *   colorField()     swatch + hex text + optional "branding" token, Mixed aware
 *   enhanceNumbers() label scrub (drag left/right) + ArrowUp/Down step that commits at once
 */
(function (global) {
  const MIXED = "\u2014 Mixed \u2014";
  const openState = Object.create(null);

  function roundTo(v, step) {
    const s = Number(step) > 0 ? Number(step) : 1;
    const r = Math.round(Number(v) / s) * s;
    // Kill float noise (0.1 + 0.2) without changing integer-ish steps.
    return Math.round(r * 1000) / 1000;
  }

  /**
   * Snap v to the nearest candidate within threshold, else to the grid.
   * Returns { value, target } — target is the candidate hit (null when only grid-snapped).
   */
  function snap(v, candidates, threshold, grid) {
    let best = null;
    let bestD = Number(threshold) > 0 ? Number(threshold) : 0;
    (candidates || []).forEach((c) => {
      const n = Number(c);
      if (!Number.isFinite(n)) return;
      const d = Math.abs(n - v);
      if (d <= bestD) {
        bestD = d;
        best = n;
      }
    });
    if (best != null) return { value: best, target: best };
    return { value: grid ? roundTo(v, grid) : v, target: null };
  }

  /** { mixed, value } — value is the shared value, or the first one when mixed. */
  function mixed(values) {
    const list = (values || []).map((x) => (x === undefined ? null : x));
    if (!list.length) return { mixed: false, value: null };
    const first = JSON.stringify(list[0]);
    const isMixed = list.some((x) => JSON.stringify(x) !== first);
    return { mixed: isMixed, value: list[0] };
  }

  /** Step multiplier for keyboard / scrub: Shift ×10, Alt ×0.1. */
  function stepFor(baseStep, ev) {
    const s = Number(baseStep) > 0 ? Number(baseStep) : 1;
    if (ev && ev.shiftKey) return s * 10;
    if (ev && ev.altKey) return s / 10;
    return s;
  }

  function clampToInput(input, v) {
    let out = v;
    if (input.min !== "" && Number.isFinite(Number(input.min))) out = Math.max(Number(input.min), out);
    if (input.max !== "" && Number.isFinite(Number(input.max))) out = Math.min(Number(input.max), out);
    return out;
  }

  function isHexColor(s) {
    return /^#([0-9a-f]{3}|[0-9a-f]{6})$/i.test(String(s || "").trim());
  }

  function toSixHex(s) {
    const t = String(s || "").trim();
    if (/^#[0-9a-f]{3}$/i.test(t)) return "#" + t.slice(1).split("").map((c) => c + c).join("").toLowerCase();
    return isHexColor(t) ? t.toLowerCase() : "#ffffff";
  }

  /**
   * Collapsible property group. Returns the body element to append controls into.
   * key: stable id for remembered open/closed state.
   */
  function section(parent, key, title, defaultOpen) {
    const det = document.createElement("details");
    det.className = "insp-group";
    det.dataset.group = key;
    det.open = key in openState ? openState[key] : defaultOpen !== false;
    const sum = document.createElement("summary");
    sum.className = "insp-group-title";
    sum.textContent = title;
    det.appendChild(sum);
    const body = document.createElement("div");
    body.className = "insp-group-body";
    det.appendChild(body);
    det.addEventListener("toggle", () => {
      openState[key] = det.open;
    });
    parent.appendChild(det);
    return body;
  }

  /**
   * Color field: native picker + hex text (+ optional token choice such as $branding.*).
   * opts: { label, value, mixed, tokens: [[value, text]], onChange(value) }
   */
  function colorField(opts) {
    const wrap = document.createElement("div");
    wrap.className = "insp-color";
    const lab = document.createElement("span");
    lab.className = "insp-color-label";
    lab.textContent = opts.label;
    wrap.appendChild(lab);

    const row = document.createElement("div");
    row.className = "insp-color-row";
    const raw = opts.value == null ? "" : String(opts.value);
    const isToken = raw.indexOf("$") === 0;

    const swatch = document.createElement("input");
    swatch.type = "color";
    swatch.className = "insp-color-swatch";
    swatch.value = toSixHex(isToken || opts.mixed ? (opts.previewHex || "#ffffff") : raw);
    swatch.setAttribute("aria-label", opts.label + " (color picker)");

    const hex = document.createElement("input");
    hex.type = "text";
    hex.className = "insp-color-hex";
    hex.spellcheck = false;
    hex.value = opts.mixed ? "" : raw;
    hex.placeholder = opts.mixed ? MIXED : "#rrggbb";
    hex.setAttribute("aria-label", opts.label + " (hex or token)");

    function commit(v) {
      const t = String(v || "").trim();
      if (t === "" || t.indexOf("$") === 0 || isHexColor(t)) opts.onChange(t);
      else hex.setCustomValidity("ใช้ #rrggbb หรือ $branding…");
    }
    swatch.addEventListener("change", () => commit(swatch.value));
    hex.addEventListener("change", () => {
      hex.setCustomValidity("");
      commit(hex.value);
    });
    row.appendChild(swatch);
    row.appendChild(hex);

    (opts.tokens || []).forEach(([value, text]) => {
      const b = document.createElement("button");
      b.type = "button";
      b.className = "insp-color-token" + (!opts.mixed && raw === value ? " active" : "");
      b.textContent = text;
      b.title = value || "ค่าเริ่มต้น";
      b.setAttribute("aria-pressed", !opts.mixed && raw === value ? "true" : "false");
      b.addEventListener("click", () => opts.onChange(value));
      row.appendChild(b);
    });
    wrap.appendChild(row);
    return wrap;
  }

  function numberInputs(root) {
    return Array.prototype.slice.call(root.querySelectorAll('input[type="number"]'));
  }

  /**
   * Fire change, then put focus back on the "same" input after the inspector re-rendered
   * (designer-studio rebuilds the panel on every commit).
   */
  function commitAndRefocus(root, input) {
    const idx = numberInputs(root).indexOf(input);
    input.dispatchEvent(new Event("change", { bubbles: true }));
    if (idx < 0 || document.body.contains(input)) return;
    const again = numberInputs(root)[idx];
    if (again) {
      again.focus({ preventScroll: true });
      try { again.select(); } catch (_) { /* number inputs may not support select */ }
    }
  }

  /**
   * Number inputs: drag the label to scrub (Shift ×10, Alt ×0.1) and ArrowUp/Down to nudge
   * with an immediate commit (native arrows only fire "input" until blur).
   */
  function enhanceNumbers(root) {
    if (!root) return;
    numberInputs(root).forEach((input) => {
      if (input.dataset.kit === "1") return;
      input.dataset.kit = "1";
      const baseStep = Number(input.step) > 0 ? Number(input.step) : 1;

      input.addEventListener("keydown", (e) => {
        if (e.key !== "ArrowUp" && e.key !== "ArrowDown") return;
        if (input.disabled || input.readOnly) return;
        e.preventDefault();
        const cur = Number(input.value) || 0;
        const delta = stepFor(baseStep, e) * (e.key === "ArrowUp" ? 1 : -1);
        input.value = String(clampToInput(input, roundTo(cur + delta, Math.min(baseStep, stepFor(baseStep, e)))));
        commitAndRefocus(root, input);
      });

      const lab = input.closest("label");
      if (!lab || lab.dataset.scrub === "1") return;
      lab.dataset.scrub = "1";
      lab.classList.add("insp-scrub");
      lab.title = (lab.title ? lab.title + " · " : "") + "ลากซ้าย/ขวาบนชื่อเพื่อปรับค่า (Shift ×10, Alt ×0.1) · ↑/↓ ในช่อง";
      lab.addEventListener("pointerdown", (e) => {
        if (e.target === input || e.button !== 0 || input.disabled) return;
        e.preventDefault();
        const startX = e.clientX;
        const startV = Number(input.value) || 0;
        let moved = false;
        lab.setPointerCapture && lab.setPointerCapture(e.pointerId);
        lab.classList.add("scrubbing");
        function onMove(ev) {
          const dx = ev.clientX - startX;
          if (!moved && Math.abs(dx) < 3) return;
          moved = true;
          const st = stepFor(baseStep, ev);
          const next = clampToInput(input, roundTo(startV + Math.round(dx / 4) * st, Math.min(baseStep, st)));
          input.value = String(next);
          input.dispatchEvent(new Event("input", { bubbles: true }));
        }
        function onUp() {
          lab.removeEventListener("pointermove", onMove);
          lab.removeEventListener("pointerup", onUp);
          lab.removeEventListener("pointercancel", onUp);
          lab.classList.remove("scrubbing");
          if (moved && Number(input.value) !== startV) commitAndRefocus(root, input);
          else input.focus();
        }
        lab.addEventListener("pointermove", onMove);
        lab.addEventListener("pointerup", onUp);
        lab.addEventListener("pointercancel", onUp);
      });
    });
  }

  global.DesignerInspectorKit = {
    MIXED,
    roundTo,
    snap,
    mixed,
    stepFor,
    isHexColor,
    toSixHex,
    section,
    colorField,
    enhanceNumbers,
  };
})(typeof window !== "undefined" ? window : globalThis);
