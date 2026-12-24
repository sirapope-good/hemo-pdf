/**
 * HPRP Studio — WYSIWYG page canvas.
 * Flow layout (no overlap), page margins/border, delete, drag beside/below,
 * resize block edges + column dividers.
 */
(function (global) {
  const DISPLAY_W = 520;
  const A4_W = 210;
  const A4_H = 297;
  const MIN_BLOCK_W = 20;
  const MIN_BLOCK_H = 12;
  /** Banner / single-line box-text can be much shorter than tables. */
  const MIN_BOX_TEXT_H = 4;
  const MIN_COL_WEIGHT = 0.25;
  /** Max children in one column stack (inner section). */
  const MAX_GROUP_CHILDREN = 24;

  function isGroup(el) {
    return String(el && el.type || "").toLowerCase() === "group";
  }

  function resolveBand(el) {
    const b = String(el.band || "").toLowerCase().trim();
    if (BANDS.indexOf(b) >= 0) return b;
    const t = String(el.type || "").toLowerCase();
    if (t === "header") return "header";
    if (t === "page-of") return "super-footer";
    if (t === "group") return "content";
    return "content";
  }

  function minHeightForElement(el) {
    const t = String(el && el.type || "").toLowerCase();
    return t === "box-text" || t === "page-of" || t === "narrative" || t === "field-row" ? MIN_BOX_TEXT_H : MIN_BLOCK_H;
  }

  /** Locate element in top-level list or inside a group.children. */
  function findElementLocation(id) {
    ensureElements();
    const els = stateRef.draft.layout.elements;
    for (let i = 0; i < els.length; i++) {
      const e = els[i];
      if (e.id === id) return { list: els, index: i, parent: null, el: e };
      if (isGroup(e) && Array.isArray(e.children)) {
        for (let c = 0; c < e.children.length; c++) {
          if (e.children[c].id === id)
            return { list: e.children, index: c, parent: e, el: e.children[c] };
        }
      }
    }
    return null;
  }

  function findElementById(id) {
    const loc = findElementLocation(id);
    return loc ? loc.el : null;
  }

  /** Flatten leaf ids in document order (groups expand). */
  function flattenElementIds(list) {
    const out = [];
    (list || []).forEach((e) => {
      if (isGroup(e)) (e.children || []).forEach((c) => out.push(c.id));
      else out.push(e.id);
    });
    return out;
  }

  function packColumnGroup(group, widthMm, gaps, scale) {
    const all = (group.children || []).slice(0, MAX_GROUP_CHILDREN);
    group.children = all;
    group.direction = group.direction || "column";
    // Phase 6: hidden children (Layers eye) keep their box but take no space — same as PDF DropHidden.
    const kids = all.filter((k) => !k.hidden);
    if (!kids.length) {
      group.box = group.box || {};
      group.box.wMm = widthMm;
      group.box.hMm = MIN_BLOCK_H;
      return group;
    }
    const isRow = String(group.direction || "column").toLowerCase() === "row";
    if (isRow) {
      const gap = (gaps && typeof gaps.beside === "number") ? gaps.beside : 0;
      const totalGap = gap * Math.max(0, kids.length - 1);
      const availW = Math.max(4, widthMm - totalGap);
      const sumW = kids.reduce((s, c) => s + Math.max(4, Number(c.box && c.box.wMm) || (availW / kids.length)), 0);
      let x = 0;
      let maxH = MIN_BLOCK_H;
      kids.forEach((child, idx) => {
        child.box = child.box || { xMm: 0, yMm: 0, wMm: availW / kids.length, hMm: minHeightForElement(child) };
        const rawW = Math.max(4, Number(child.box.wMm) || (availW / kids.length));
        const cw = idx === kids.length - 1 ? Math.max(4, widthMm - x) : Math.max(4, (rawW / sumW) * availW);
        measurePacked(child, cw, gaps, scale);
        child.box.xMm = x;
        child.box.yMm = 0;
        if (child.box.hMm > maxH) maxH = child.box.hMm;
        x += cw + gap;
      });
      group.box = group.box || {};
      group.box.wMm = widthMm;
      group.box.hMm = maxH;
      return group;
    }
    let y = 0;
    kids.forEach((child, idx) => {
      child.box = child.box || { xMm: 0, yMm: 0, wMm: widthMm, hMm: minHeightForElement(child) };
      const minH = minHeightForElement(child);
      child.box.hMm = Math.max(minH, Number(child.box.hMm) || minH);
      child.box.wMm = widthMm;
      child.box.xMm = 0;
      child.box.yMm = y;
      if (idx < kids.length - 1) y += gapStep(child.box.hMm, gaps.below, scale);
      else y += child.box.hMm;
    });
    group.box = group.box || {};
    group.box.wMm = widthMm;
    group.box.hMm = y;
    return group;
  }

  function measurePacked(el, widthMm, gaps, scale) {
    if (isGroup(el)) return packColumnGroup(el, widthMm, gaps, scale);
    el.box = el.box || { xMm: 0, yMm: 0, wMm: widthMm, hMm: minHeightForElement(el) };
    const minH = minHeightForElement(el);
    el.box.hMm = Math.max(minH, Number(el.box.hMm) || minH);
    el.box.wMm = widthMm;
    return el;
  }

  function expandPageItems(e, originX, originY, outsideMargin) {
    const items = [];
    if (isGroup(e)) {
      const gx = originX + (Number(e.box.xMm) || 0);
      const gy = originY + (Number(e.box.yMm) || 0);
      const kids = (e.children || []).filter((k) => !k.hidden);
      kids.forEach((child, idx) => {
        items.push({
          kind: "element",
          el: child,
          xMm: gx + (Number(child.box.xMm) || 0),
          yMm: gy + (Number(child.box.yMm) || 0),
          wMm: child.box.wMm,
          hMm: child.box.hMm,
          outsideMargin: !!outsideMargin,
          groupId: e.id,
        });
        if (idx < kids.length - 1 && String(e.direction || "column").toLowerCase() !== "row") {
          const topChild = kids[idx];
          const splitY = gy + (Number(topChild.box.yMm) || 0) + (Number(topChild.box.hMm) || 0);
          items.push({
            kind: "stack-split",
            groupId: e.id,
            index: idx,
            xMm: gx,
            yMm: splitY,
            wMm: e.box.wMm,
            outsideMargin: !!outsideMargin,
          });
        }
      });
      // Frame after children — matches PDF paint order (stroke on top of fills).
      items.push({
        kind: "group-frame",
        el: e,
        xMm: gx,
        yMm: gy,
        wMm: e.box.wMm,
        hMm: e.box.hMm,
        outsideMargin: !!outsideMargin,
      });
      return items;
    }
    items.push({
      kind: "element",
      el: e,
      xMm: originX + (Number(e.box.xMm) || 0),
      yMm: originY + (Number(e.box.yMm) || 0),
      wMm: e.box.wMm,
      hMm: e.box.hMm,
      outsideMargin: !!outsideMargin,
    });
    return items;
  }

  const CLINICAL01_ANNUAL_BINDINGS = [
    { path: "months[].monthLabel", column: "month", context: "group-label" },
    { path: "months[].entries[].dayLabel", column: "day", context: "entry" },
    { path: "months[].entries[].hb", column: "hb", context: "entry" },
    { path: "months[].entries[].hct", column: "hct", context: "entry" },
    { path: "months[].entries[].epoName", column: "epoName", context: "entry" },
    { path: "months[].entries[].frequencyText", column: "frequencyText", context: "entry" },
    { path: "months[].entries[].injectionDate", column: "injectionDate", context: "entry" },
    { path: "months[].entries[].remarks", column: "remarks", context: "entry" },
    { path: "months[].entries[].labIsHistorical", column: "lab", context: "lab-historical" },
  ];

  let stateRef;
  let elsRef;
  let apiRef;
  let setStatusRef;
  let schedulePreviewRef;
  let selectedElementId = null;
  /** Multi-select set (layout order when saving fragments). Primary = selectedElementId. */
  let selectedElementIds = new Set();
  let tablePresets = {};
  let headerPresets = {};
  let fragmentPresets = {};
  let adapterSchema = null;
  /** Review fix 3: fields derived from this report's sample (+ field descriptions), for the bind picker. */
  let bindSchema = null;
  let sampleData = null;
  let dragState = null;
  let suppressClick = false;
  let canvasTools = null;
  let lastFlow = null;

  const BANDS = ["super-header", "header", "content", "footer", "super-footer"];

  function clearElementSelection() {
    selectedElementId = null;
    selectedElementIds = new Set();
  }

  function setSingleSelection(id) {
    selectedElementId = id || null;
    selectedElementIds = id ? new Set([id]) : new Set();
  }

  function toggleAdditiveSelection(id) {
    if (!id) return;
    if (selectedElementIds.has(id)) {
      selectedElementIds.delete(id);
      if (selectedElementId === id) {
        selectedElementId = selectedElementIds.size
          ? selectedElementIds.values().next().value
          : null;
      }
    } else {
      selectedElementIds.add(id);
      selectedElementId = id;
    }
  }

  /** Selected ids in layout order (groups expand to children). */
  function getSelectedIdsInLayoutOrder() {
    ensureElements();
    return flattenElementIds(stateRef.draft.layout.elements || [])
      .filter((id) => selectedElementIds.has(id));
  }

  function isElementSelected(id) {
    return selectedElementIds.has(id);
  }

  function isStudioCanvas() {
    return !stateRef || stateRef.mode !== "json";
  }

  function isDesignerPackage() {
    return String((stateRef.draft.manifest && stateRef.draft.manifest.layoutMode) || "").toLowerCase() === "designer";
  }

  /**
   * Phase 5 (S9): clinical-03 C# variants (default / thaiur / rama) print through the C# hemosheet
   * forms, not designer elements. Never fake a designer canvas for them (the old tbl_main promotion);
   * show a notice and point at the PDF preview / the default-designer variant instead.
   */
  function isCSharpHemosheet() {
    const manifest = stateRef.draft && stateRef.draft.manifest;
    if (!manifest || isDesignerPackage()) return false;
    const packId = String(manifest.id || "");
    return packId.indexOf("clinical-03-hemodialysis-record") === 0
      || String(manifest.dataAdapter || "") === "hemosheet-record";
  }

  function hemosheetLocked() {
    if (!isCSharpHemosheet()) return false;
    const msg = "clinical-03 variant นี้พิมพ์ด้วยฟอร์ม C# — แก้ element ไม่ได้ (ดู PDF preview หรือเปิด variant default-designer)";
    if (typeof window !== "undefined" && window.console) window.console.info(msg);
    const banner = document.getElementById("designerOverflowBanner");
    if (banner) {
      banner.classList.remove("hidden");
      banner.textContent = msg;
    }
    return true;
  }

  function ensureElements() {
    if (!stateRef.draft.layout) stateRef.draft.layout = {};
    if (!stateRef.draft.layout.elements) stateRef.draft.layout.elements = [];
    if (!stateRef.draft.layout.page) {
      stateRef.draft.layout.page = { size: "A4", marginMm: 2, spacingMm: 2, border: "none" };
    }
    const page = stateRef.draft.layout.page;
    if (page.marginMm == null) page.marginMm = 2;
    if (page.spacingMm == null) page.spacingMm = 2;
    if (page.border == null) page.border = "none";
  }

  /** Canvas cfg-* borders are 0.5px; convert to mm at current zoom scale. */
  function borderCollapseMm(scale) {
    return 0.5 / Math.max(0.01, scale);
  }

  function resolveDesignerGaps(page, margins) {
    const mode = String(page.spacingMode || "custom").toLowerCase();
    if (mode === "none") return { below: 0, beside: 0 };
    if (mode === "margin") {
      const m = page.marginMm != null ? Number(page.marginMm) : Number(margins.left);
      return { below: m, beside: m };
    }
    const shared = page.spacingMm != null ? Number(page.spacingMm) : 2;
    const below = page.spacingBelowMm != null ? Number(page.spacingBelowMm) : shared;
    const beside = page.spacingBesideMm != null ? Number(page.spacingBesideMm) : shared;
    return { below, beside };
  }

  function gapStep(sizeMm, gapMm, scale) {
    if (gapMm > 0) return sizeMm + gapMm;
    if (gapMm === 0) return sizeMm - borderCollapseMm(scale);
    return sizeMm;
  }

  /** Flow-relative X within the content column (not page-absolute). */
  function contentRelativeX(boxXMm, margins, contentW) {
    const x = Number(boxXMm) || 0;
    if (x >= margins.left - 0.01 && x <= margins.left + contentW + 0.01)
      return Math.max(0, x - margins.left);
    return Math.max(0, x);
  }

  /**
   * Max width for east-resize of el within its beside-row.
   * Manual siblings keep their widths; auto siblings only reserve MIN_BLOCK_W
   * so shrinking a manual block does not permanently lock free space into autos
   * (which previously made maxW == currentW and blocked growing back).
   */
  function maxWidthInRow(el, contentW, margins, gaps, scale) {
    const loc = findElementLocation(el.id);
    if (loc && loc.parent && isGroup(loc.parent)) {
      return Math.max(MIN_BLOCK_W, Number(loc.parent.box && loc.parent.box.wMm) || contentW);
    }
    const target = loc && loc.parent ? loc.parent : el;
    const els = stateRef.draft.layout.elements;
    const idx = els.indexOf(target);
    if (idx < 0) return contentW;

    let start = idx;
    while (start > 0 && String(els[start].place || "below").toLowerCase() === "beside") start--;
    let end = idx;
    while (end + 1 < els.length && String(els[end + 1].place || "below").toLowerCase() === "beside") end++;

    const n = end - start + 1;
    let gapTotal = gaps.beside * Math.max(0, n - 1);
    if (gaps.beside <= 0 && n > 1) gapTotal = -borderCollapseMm(scale) * (n - 1);

    let others = 0;
    for (let i = start; i <= end; i++) {
      if (i === idx) continue;
      const sib = els[i];
      if (sib.manualWidth) {
        others += Math.max(MIN_BLOCK_W, Math.min(Number(sib.box && sib.box.wMm) || MIN_BLOCK_W, contentW));
      } else {
        // Auto columns can shrink — only reserve the floor while resizing this block.
        others += MIN_BLOCK_W;
      }
    }
    return Math.max(MIN_BLOCK_W, contentW - gapTotal - others);
  }

  function pageMetrics() {
    ensureElements();
    const page = stateRef.draft.layout.page;
    const landscape = String(page.orientation || "").toLowerCase() === "landscape";
    const pageW = landscape ? A4_H : A4_W;
    const pageH = landscape ? A4_W : A4_H;
    const u = Number(page.marginMm != null ? page.marginMm : 2);
    const m = page.margin || {};
    const margins = {
      top: m.top != null ? Number(m.top) : u,
      right: m.right != null ? Number(m.right) : u,
      bottom: m.bottom != null ? Number(m.bottom) : u,
      left: m.left != null ? Number(m.left) : u,
    };
    const contentW = Math.max(MIN_BLOCK_W, pageW - margins.left - margins.right);
    const contentH = Math.max(MIN_BLOCK_H, pageH - margins.top - margins.bottom);
    const gaps = resolveDesignerGaps(page, margins);
    const spacing = gaps.below; // legacy alias
    const zoom = canvasTools ? canvasTools.getZoom() : 1;
    const scale = (DISPLAY_W * zoom) / pageW;
    const sheetW = DISPLAY_W * zoom;
    return { page, pageW, pageH, margins, contentW, contentH, spacing, gaps, scale, landscape, sheetW, zoom };
  }

  /**
   * Band-aware pack (parity with HprpDesignerFlow):
   * chrome bands repeat; content flows and may create extra pages.
   * Optional blocks with omitWhenEmpty / checklist text-notes are skipped when sample data is empty
   * so the canvas does not invent a chrome-only trailing page.
   */
  function pathIsTruthy(data, path) {
    if (!data || !path) return false;
    let p = String(path).trim();
    if (p.startsWith("$.")) p = p.slice(2);
    else if (p === "$") return !!data;
    else if (p.startsWith("$")) p = p.slice(1).replace(/^\./, "");
    const parts = p.split(".").filter(Boolean);
    let cur = data;
    for (let i = 0; i < parts.length; i++) {
      if (cur == null || typeof cur !== "object") return false;
      cur = cur[parts[i]];
    }
    if (cur == null) return false;
    if (Array.isArray(cur)) return cur.length > 0;
    if (typeof cur === "boolean") return cur;
    if (typeof cur === "number") return cur !== 0;
    return String(cur).trim() !== "";
  }

  function shouldIncludeInFlow(el, data) {
    if (!el) return false;
    // Phase 6 Layers: hidden never prints (HprpDesignerOmit); a group whose children are all hidden drops too.
    if (el.hidden) return false;
    if (isGroup(el) && Array.isArray(el.children) && el.children.length && el.children.every((k) => k.hidden))
      return false;
    if (data == null) return true;
    const omitPath = el.omitWhenEmpty != null ? String(el.omitWhenEmpty).trim() : "";
    if (omitPath) return pathIsTruthy(data, omitPath);
    const widget = String(el.widget || "").toLowerCase();
    if (String(el.type || "").toLowerCase() === "dense" && widget === "clinical.checklist-text-notes") {
      return pathIsTruthy(data, "$.textNotes");
    }
    return true;
  }

  /**
   * Preview parity with HprpDesignerFreedomPaging (PDF): a freedom-row config-table (e.g. SOAP
   * progress-note-soap-v1) with more sample rows than slots is shown as one window per page.
   * Windows are transient clones (chrome.rowFrom/rowCount) — never written back to the draft.
   */
  function expandFreedomWindows(list) {
    if (!global.TableLayoutEngine || !global.TableLayoutEngine.freedomWindows || !sampleData) return list;
    const out = [];
    list.forEach((el) => {
      const preset = el && el.type === "config-table" ? resolveTablePreset(el) : null;
      const windows = preset ? global.TableLayoutEngine.freedomWindows(el, preset, sampleData) : null;
      if (!windows) {
        out.push(el);
        return;
      }
      windows.forEach((w, i) => {
        const clone = Object.assign({}, el, {
          chrome: Object.assign({}, el.chrome || {}, { rowFrom: w.rowFrom, rowCount: w.rowCount }),
          box: Object.assign({}, el.box || {}),
        });
        Object.defineProperty(clone, "__pagingOf", { value: el, enumerable: false });
        Object.defineProperty(clone, "__pagingIndex", { value: i, enumerable: false });
        out.push(clone);
      });
    });
    return out;
  }

  /**
   * HEM-1074: canvas reflow is preview-only. packRows / measurePacked / packColumnGroup write the
   * computed flow boxes (and stripGroupChildSegmentBorders drops child segmentBorder), so they run on a
   * deep clone of the draft elements — never on the draft itself, which is what Save / Save draft sends.
   * Rendered items are mapped back to the draft elements by id (edits / drags act on the model).
   */
  function cloneElementsForReflow(list) {
    return JSON.parse(JSON.stringify(list || []));
  }

  function indexDraftElementsById(list, map) {
    (list || []).forEach((e) => {
      if (!e) return;
      if (e.id != null && !map.has(e.id)) map.set(e.id, e);
      if (Array.isArray(e.children)) indexDraftElementsById(e.children, map);
    });
    return map;
  }

  function reflowElements() {
    ensureElements();
    const draftElements = stateRef.draft.layout.elements;
    const flowElements = cloneElementsForReflow(draftElements);
    stripGroupChildSegmentBorders(flowElements);
    const draftById = indexDraftElementsById(draftElements, new Map());
    const { contentW, contentH, gaps, pageH, margins, scale } = pageMetrics();
    const els = expandFreedomWindows(
      flowElements.filter((e) => shouldIncludeInFlow(e, sampleData)));
    const collapseMm = borderCollapseMm(scale);

    function filterBand(name) {
      return els.filter((e) => resolveBand(e) === name);
    }

    function packRows(source, maxH) {
      const result = [];
      let cursorY = 0;
      let i = 0;
      let consumed = 0;
      while (i < source.length) {
        const row = [source[i]];
        let j = i + 1;
        while (j < source.length && String(source[j].place || "below").toLowerCase() === "beside") {
          row.push(source[j]);
          j++;
        }
        let gapTotal = gaps.beside * Math.max(0, row.length - 1);
        if (gaps.beside <= 0 && row.length > 1) gapTotal = -collapseMm * (row.length - 1);
        const autoCount = row.filter((e) => !e.manualWidth).length;
        let fixedW = 0;
        row.forEach((e) => {
          e.box = e.box || { xMm: 0, yMm: 0, wMm: contentW, hMm: 40 };
          if (e.manualWidth) {
            e.box.wMm = Math.max(MIN_BLOCK_W, Math.min(Number(e.box.wMm) || MIN_BLOCK_W, contentW));
            fixedW += e.box.wMm;
          }
        });
        const remain = Math.max(MIN_BLOCK_W * autoCount, contentW - fixedW - gapTotal);
        const autoW = autoCount > 0 ? remain / autoCount : 0;
        let maxRowH = 0;
        row.forEach((e) => {
          const w = e.manualWidth
            ? Math.max(MIN_BLOCK_W, Math.min(Number(e.box.wMm) || MIN_BLOCK_W, contentW))
            : Math.max(MIN_BLOCK_W, autoW);
          measurePacked(e, w, gaps, scale);
          maxRowH = Math.max(maxRowH, e.box.hMm);
        });
        if (cursorY + maxRowH > maxH + 0.01 && result.length > 0) break;

        let x = 0;
        row.forEach((e) => {
          e.box.xMm = x;
          e.box.yMm = cursorY;
          x += gapStep(e.box.wMm, gaps.beside, scale);
          result.push(e);
        });
        cursorY += gapStep(maxRowH, gaps.below, scale);
        i = j;
        consumed = i;
      }
      return {
        rows: result,
        consumed,
        height: cursorY > 0 ? cursorY - (gaps.below > 0 ? gaps.below : -collapseMm) : 0,
      };
    }

    function bandHeight(packed) {
      if (!packed.length) return 0;
      return Math.max.apply(null, packed.map((e) => e.box.yMm + e.box.hMm));
    }

    const superHeader = packRows(filterBand("super-header"), 1e9).rows;
    const header = packRows(filterBand("header"), 1e9).rows;
    const footer = packRows(filterBand("footer"), 1e9).rows;
    const superFooter = packRows(filterBand("super-footer"), 1e9).rows;
    const contentSrc = filterBand("content");

    const sh = bandHeight(superHeader);
    const sf = bandHeight(superFooter);
    const headerH = bandHeight(header);
    const footerH = bandHeight(footer);

    // Supers sit outside the margin guide (in the margin gutter / beyond dashed box).
    const guideTop = Math.max(margins.top, sh);
    const guideBottomPad = Math.max(margins.bottom, sf);
    const guideHeight = Math.max(MIN_BLOCK_H, pageH - guideTop - guideBottomPad);
    const contentFlowH = Math.max(MIN_BLOCK_H, guideHeight - headerH - footerH);

    const contentPages = [];
    let remaining = contentSrc.slice();
    while (remaining.length > 0) {
      const packed = packRows(remaining, contentFlowH);
      if (packed.consumed === 0) {
        const forced = packRows(remaining.slice(0, 1), 1e9).rows;
        contentPages.push(forced);
        remaining = remaining.slice(1);
        continue;
      }
      contentPages.push(packed.rows);
      remaining = remaining.slice(packed.consumed);
    }
    if (contentPages.length === 0) contentPages.push([]);
    while (contentPages.length > 1 && contentPages[contentPages.length - 1].length === 0) {
      contentPages.pop();
    }

    contentPages.forEach((rows) => {
      rows.forEach((e) => {
        const v = String((e.chrome && e.chrome.vAlign) || "").toLowerCase();
        if (v !== "bottom" && v !== "end") return;
        const packedY = Number(e.box && e.box.yMm) || 0;
        const h = Number(e.box && e.box.hMm) || 0;
        const snappedY = Math.max(0, contentFlowH - h);
        if (snappedY > packedY + 0.01) e.box.yMm = snappedY;
      });
    });

    const pageCount = Math.max(1, contentPages.length);
    const pages = [];
    for (let p = 0; p < pageCount; p++) {
      const pageEls = [];
      function placeBandAbs(band, originX, originY) {
        band.forEach((e) => {
          const outside = originY < guideTop - 0.01 || originY >= guideTop + guideHeight - 0.01;
          expandPageItems(e, originX, originY, outside).forEach((item) => pageEls.push(item));
        });
      }

      placeBandAbs(superHeader, margins.left, guideTop - sh);
      let innerY = guideTop;
      placeBandAbs(header, margins.left, innerY);
      innerY += headerH;
      (contentPages[p] || []).forEach((e) => {
        expandPageItems(e, margins.left, innerY, false).forEach((item) => pageEls.push(item));
      });
      placeBandAbs(footer, margins.left, guideTop + guideHeight - footerH);
      placeBandAbs(superFooter, margins.left, guideTop + guideHeight);
      pages.push(pageEls);
    }

    // packRows already wrote flow-relative box on each element — do not overwrite with page-absolute coords.
    // HEM-1074: reflow ran on clones; point every rendered item back at its draft element so selection,
    // drags and inline edits keep acting on the model. Paging windows stay preview-only clones.
    pages.forEach((pageEls) => {
      pageEls.forEach((item) => {
        const e = item.el;
        if (!e || e.__pagingOf) return;
        const model = e.id != null ? draftById.get(e.id) : null;
        if (model) item.el = model;
      });
    });

    lastFlow = {
      pages,
      pageCount,
      contentFlowH,
      guideTop,
      guideHeight,
      superHeaderH: sh,
      headerH,
      footerH,
      superFooterH: sf,
      pageH,
      margins,
      contentW,
      contentH,
    };
  }

  function clinical01CopayPieces() {
    const frag = fragmentPresets["copay-duo-v1"];
    if (frag && Array.isArray(frag.elements) && frag.elements.length) {
      return JSON.parse(JSON.stringify(frag.elements));
    }
    return [
      {
        id: "copay-banner",
        type: "box-text",
        band: "content",
        place: "below",
        box: { xMm: 0, yMm: 0, wMm: 206, hMm: 5 },
        text: "ปริมาณยาที่มีสิทธิได้รับโดยไม่ต้องร่วมจ่าย",
        bind: "$.coPayCriteria.title",
        align: "center",
        chrome: { headerFill: "$branding.sectionHeaderBackground", border: "thin", fontSize: 7.5 },
      },
      {
        id: "copay-nhso",
        type: "config-table",
        band: "content",
        presetId: "copay-nhso-v1",
        place: "below",
        manualWidth: true,
        box: { xMm: 0, yMm: 0, wMm: 78, hMm: 27 },
        chrome: { border: "thin", headerFill: "$branding.sectionHeaderBackground" },
      },
      {
        id: "copay-sso",
        type: "config-table",
        band: "content",
        presetId: "copay-sso-v1",
        place: "beside",
        manualWidth: true,
        box: { xMm: 0, yMm: 0, wMm: 127, hMm: 27 },
        chrome: { border: "thin", headerFill: "$branding.sectionHeaderBackground" },
      },
    ];
  }

  function isLegacyDenseCopay(el) {
    if (!el) return false;
    const widget = String(el.widget || "").toLowerCase();
    const type = String(el.type || "").toLowerCase();
    return widget === "clinical.hct-epo-copay"
      || type === "clinical.hct-epo-copay"
      || (type === "dense" && widget.indexOf("hct-epo-copay") >= 0);
  }

  /** Replace legacy dense clinical.hct-epo-copay with box-text + duo tables. */
  function migrateLegacyDenseCopay() {
    ensureElements();
    const els = stateRef.draft.layout.elements;
    let changed = false;

    // Drop stale dense + any half-migrated ids so we can insert a clean trio once.
    const hasLegacy = els.some(isLegacyDenseCopay);
    if (!hasLegacy) return false;

    const insertAt = Math.max(0, els.findIndex(isLegacyDenseCopay));
    const next = els.filter((e) =>
      !isLegacyDenseCopay(e)
      && e.id !== "copay-banner"
      && e.id !== "copay-nhso"
      && e.id !== "copay-sso"
      && e.id !== "copay");
    const pieces = clinical01CopayPieces();
    next.splice(insertAt, 0, pieces[0], pieces[1], pieces[2]);
    stateRef.draft.layout.elements = next;
    changed = true;
    if (setStatusRef) {
      setStatusRef("แทนที่ dense clinical.hct-epo-copay → box-text + ตาราง NHSO/SSO แล้ว", "ok");
    }
    return changed;
  }

  function clinical05ChecklistMatrixElement(gridChrome) {
    const chrome = Object.assign({
      headerFill: "#E8EEF5",
      border: "thin",
      fontSize: 9,
      columnWidths: ["46mm", "*"],
    }, gridChrome || {});
    if (!chrome.columnWidths) chrome.columnWidths = ["46mm", "*"];
    return {
      id: "grid",
      type: "config-table",
      band: "content",
      presetId: "progress-note-checklist-matrix-v1",
      place: "below",
      box: { xMm: 0, yMm: 0, wMm: 269, hMm: 118 },
      chrome: chrome,
    };
  }

  /** Upgrade legacy dense clinical.checklist-grid → config-table matrix preset. */
  function migrateDenseChecklistGridToConfigTable() {
    ensureElements();
    const layout = stateRef.draft.layout;
    const els = layout.elements || [];
    const denseIdx = els.findIndex((e) =>
      e
      && e.type === "dense"
      && String(e.widget || "").toLowerCase() === "clinical.checklist-grid");
    if (denseIdx < 0) return false;

    const dense = els[denseIdx];
    const replacement = clinical05ChecklistMatrixElement(dense.chrome);
    replacement.id = dense.id || "grid";
    replacement.box = Object.assign({}, dense.box || replacement.box);
    replacement.place = dense.place || "below";
    replacement.band = dense.band || "content";
    els[denseIdx] = replacement;
    layout.elements = els;
    if (setStatusRef) setStatusRef("อัปเกรด dense checklist-grid → config-table matrix แล้ว", "ok");
    return true;
  }

  function clinical05SoapConfigTableElement(soapChrome) {
    const chrome = Object.assign({
      border: "thin",
      headerFill: "$branding.sectionHeaderBackground",
      bandWeights: [1, 2.5, 1, 1],
    }, soapChrome || {});
    if (!chrome.bandWeights) chrome.bandWeights = [1, 2.5, 1, 1];
    return {
      id: "soap",
      type: "config-table",
      band: "content",
      presetId: "progress-note-soap-v1",
      place: "below",
      box: { xMm: 0, yMm: 0, wMm: 206, hMm: 255 },
      chrome: chrome,
      bindings: [
        { path: "sessions[].dateLabel", column: "date", context: "freedom-row" },
        { path: "sessions[].orderForOneDay", column: "orderOneDay", context: "freedom-row" },
        { path: "sessions[].orderForContinuation", column: "orderContinuation", context: "freedom-row" },
      ],
    };
  }

  function clinical04DateSeg(bind) {
    if (bind)
      return { kind: "text", bind: bind, flex: 0.158, align: "center", blankLine: false };
    return { kind: "text", text: "\u200b", flex: 0.158, align: "center", blankLine: false };
  }

  function clinical04BodyChrome() {
    return { border: "none", headerFill: "#ffffff", fontSize: 7.5 };
  }

  function clinical04DateItem() {
    return { text: "\u200b", flex: 0.158, align: "center" };
  }

  function clinical04LineRow(id, widthMm, label, bind, dateBind, blankLine) {
    const content = { kind: "text", bind: bind, flex: 1, blankLine: blankLine !== false };
    if (label) content.label = label;
    return {
      id: id,
      type: "field-row",
      band: "content",
      place: "below",
      box: { xMm: 0, yMm: 0, wMm: widthMm, hMm: 6 },
      segments: [
        clinical04DateSeg(dateBind),
        content,
      ],
      chrome: clinical04BodyChrome(),
    };
  }

  function clinical04ColumnHead(id, widthMm, title) {
    return {
      id: id,
      type: "box-text",
      band: "content",
      place: "below",
      box: { xMm: 0, yMm: 0, wMm: widthMm, hMm: 12 },
      align: "center",
      items: [
        { text: "Date\nTime", flex: 0.158, align: "center" },
        { text: title, flex: 1, align: "center" },
      ],
      chrome: {
        headerFill: "$branding.sectionHeaderBackground",
        border: "none",
        fontSize: 7.5,
      },
    };
  }

  function clinical04TitleRow(id, widthMm, title) {
    return {
      id: id,
      type: "box-text",
      band: "content",
      place: "below",
      box: { xMm: 0, yMm: 0, wMm: widthMm, hMm: 6 },
      items: [
        clinical04DateItem(),
        { text: title, flex: 1, align: "left" },
      ],
      chrome: clinical04BodyChrome(),
    };
  }

  function clinical04Fill(id, widthMm, hMm) {
    return {
      id: id,
      type: "box-text",
      band: "content",
      place: "below",
      box: { xMm: 0, yMm: 0, wMm: widthMm, hMm: hMm },
      items: [
        clinical04DateItem(),
        { bind: "$.writingSpace", flex: 1, align: "left" },
      ],
      chrome: clinical04BodyChrome(),
    };
  }

  function clinical04Sig(id, widthMm, bind, text, hMm) {
    const content = { flex: 1, align: "center" };
    if (bind) content.bind = bind;
    if (text) content.text = text;
    return {
      id: id,
      type: "box-text",
      band: "content",
      place: "below",
      box: { xMm: 0, yMm: 0, wMm: widthMm, hMm: hMm },
      items: [clinical04DateItem(), content],
      chrome: clinical04BodyChrome(),
    };
  }

  /** Two equal prescription columns as selectable group + field-row stacks. */
  function clinical04ColumnGroups(contentW, blockH, chrome) {
    const gap = 1;
    const colW = Math.max(20, Math.round(((Number(contentW) || 206) - gap) * 10) / 10 / 2);
    const height = Number(blockH) || 255;
    const border = (chrome && chrome.border) || "thin";
    const leftLines = [
      ["left-hd", "☐ HD", "$.dialysisFields[0].value", "$.orderDate"],
      ["left-duration", "Duration", "$.dialysisFields[1].value", null],
      ["left-dialyzer", "Dialyzer", "$.dialysisFields[2].value", null],
      ["left-access", "Vascular Access", "$.dialysisFields[3].value", null],
      ["left-dialysate", "Dialysate", "$.dialysisFields[6].value", null],
      ["left-bfr", "☐ Blood Flow Rate", "$.dialysisFields[7].value", null],
      ["left-dfr", "☐ Dialysate Flow", "$.dialysisFields[8].value", null],
      ["left-dw", "☐ Dry Weight", "$.dialysisFields[9].value", null],
      ["left-anticoag", "☐ Anticoagulant", "$.dialysisFields[10].value", null],
      ["left-heparin-total", "2. Heparin Total", "$.dialysisFields[12].value", null],
      ["left-loading", "Loading", "$.dialysisFields[13].value", null],
      ["left-maint", "Maintenance", "$.dialysisFields[14].value", null],
      ["left-note", "Note", "$.dialysisFields[15].value", null],
    ];
    const leftKids = [clinical04ColumnHead("left-head", colW, "Prescription\nReview of Treatment")];
    leftLines.forEach((row) => leftKids.push(clinical04LineRow(row[0], colW, row[1], row[2], row[3])));
    leftKids.push(
      {
        id: "left-side",
        type: "field-row",
        band: "content",
        place: "below",
        box: { xMm: 0, yMm: 0, wMm: colW, hMm: 6 },
        segments: [
          clinical04DateSeg(null),
          {
            kind: "options",
            flex: 1,
            bind: "$.dialysisFields[4].label",
            options: [
              { value: "Lt", label: "Lt", match: ["Lt", "Left"] },
              { value: "Rt", label: "Rt", match: ["Rt", "Right"] },
            ],
          },
        ],
        chrome: clinical04BodyChrome(),
      },
      clinical04Fill("left-fill", colW, 80),
      clinical04Sig("left-sig", colW, "$.doctorName", "(นพ/พญ. ........................................)", 12),
      clinical04Sig("left-sig-date", colW, "$.doctorUpdated", null, 8)
    );
    const rightKids = [
      clinical04ColumnHead("right-head", colW, "Physicians Order"),
      clinical04LineRow("right-date", colW, "", "$.writingSpace", "$.orderDate", false),
      clinical04TitleRow("right-med-title", colW, "Medication"),
      clinical04LineRow("right-med-0", colW, "☐", "$.medicinePrescriptionLines[0]", null),
      clinical04LineRow("right-med-1", colW, "☐", "$.medicinePrescriptionLines[1]", null),
      clinical04LineRow("right-med-2", colW, "☐", "$.medicinePrescriptionLines[2]", null),
      clinical04TitleRow("right-hist-title", colW, "Medication History"),
      clinical04LineRow("right-hist-0", colW, "", "$.medHistoryLines[0]", null),
      clinical04LineRow("right-hist-1", colW, "", "$.medHistoryLines[1]", null),
      clinical04Fill("right-fill", colW, 90),
      clinical04Sig("right-sig", colW, "$.doctorName", "(นพ/พญ. ........................................)", 12),
      clinical04Sig("right-sig-date", colW, "$.doctorUpdated", null, 8),
    ];
    return [
      {
        id: "col-left",
        type: "group",
        direction: "column",
        band: "content",
        place: "below",
        manualWidth: true,
        box: { xMm: 0, yMm: 0, wMm: colW, hMm: height },
        chrome: { border: border, headerFill: "#ffffff", splitAtMm: 14 },
        children: leftKids,
      },
      {
        id: "col-right",
        type: "group",
        direction: "column",
        band: "content",
        place: "beside",
        manualWidth: true,
        box: { xMm: colW + gap, yMm: 0, wMm: colW, hMm: height },
        chrome: { border: border, headerFill: "#ffffff", splitAtMm: 14 },
        children: rightKids,
      },
    ];
  }

  function migrateDensePrescriptionToColumns() {
    ensureElements();
    const layout = stateRef.draft.layout;
    const els = layout.elements || [];
    const denseIdx = els.findIndex((e) =>
      e
      && e.type === "dense"
      && String(e.widget || "").toLowerCase() === "clinical.prescription-columns");
    if (denseIdx < 0) return false;

    const dense = els[denseIdx];
    const w = Number(dense.box && dense.box.wMm) || 206;
    const h = Number(dense.box && dense.box.hMm) || 255;
    const cols = clinical04ColumnGroups(w, h, dense.chrome);
    els.splice(denseIdx, 1, cols[0], cols[1]);
    layout.elements = els;
    if (setStatusRef) setStatusRef("แยก prescription เป็นสองคอลัมน์ (field-row) แล้ว — คลิกแถวเพื่อแก้โครง", "ok");
    return true;
  }

  function migratePrescriptionDateColumnSplit() {
    ensureElements();
    const layout = stateRef.draft.layout;
    const groups = (layout.elements || []).filter((e) =>
      e && (e.id === "col-left" || e.id === "col-right") && Array.isArray(e.children));
    if (groups.length < 2) return false;
    const needs = groups.some((g) => !(Number(g.chrome && g.chrome.splitAtMm) > 0))
      || groups.some((g) => (g.children || []).some((c) => c && c.chrome && c.chrome.segmentBorder));
    if (!needs) return false;

    groups.forEach((g) => {
      g.chrome = g.chrome || {};
      g.chrome.splitAtMm = 14;
      (g.children || []).forEach((child) => {
        if (!child) return;
        if (child.chrome && child.chrome.segmentBorder) delete child.chrome.segmentBorder;
        if (child.type === "field-row" && Array.isArray(child.segments) && child.segments.length === 1) {
          child.segments = [clinical04DateSeg(null), child.segments[0]];
        }
        if (child.type !== "box-text") return;
        if (Array.isArray(child.items) && child.items.length >= 2) {
          if (String(child.id || "").endsWith("-head")) {
            child.items[0].text = "Date\nTime";
            child.items[0].flex = 0.158;
            child.box = child.box || {};
            child.box.hMm = Math.max(Number(child.box.hMm) || 8, 12);
          }
          return;
        }
        const isHead = String(child.id || "").endsWith("-head");
        const content = { flex: 1, align: isHead ? "center" : (child.align || "left") };
        if (child.bind) content.bind = child.bind;
        if (child.text) content.text = child.text;
        else if (Array.isArray(child.items) && child.items[0] && child.items[0].text) content.text = child.items[0].text;
        child.items = isHead
          ? [
              { text: "Date\nTime", flex: 0.158, align: "center" },
              { text: content.text || "", flex: 1, align: "center" },
            ]
          : [clinical04DateItem(), content];
        if (isHead) {
          child.box = child.box || {};
          child.box.hMm = Math.max(Number(child.box.hMm) || 8, 12);
        }
        delete child.bind;
        delete child.text;
      });
    });
    if (setStatusRef) setStatusRef("เส้น Date/Time เป็นเส้นเดียวตลอดคอลัมน์แล้ว", "ok");
    return true;
  }

  /** Upgrade legacy dense clinical.soap-table → config-table progress-note-soap-v1. */
  function migrateDenseSoapToConfigTable() {
    ensureElements();
    const layout = stateRef.draft.layout;
    const els = layout.elements || [];
    const denseIdx = els.findIndex((e) =>
      e
      && e.type === "dense"
      && String(e.widget || "").toLowerCase() === "clinical.soap-table");
    if (denseIdx < 0) return false;

    const dense = els[denseIdx];
    const replacement = clinical05SoapConfigTableElement(dense.chrome);
    replacement.id = dense.id || "soap";
    replacement.box = Object.assign({}, dense.box || replacement.box);
    replacement.place = dense.place || "below";
    replacement.band = dense.band || "content";
    els[denseIdx] = replacement;
    layout.elements = els;
    if (setStatusRef) setStatusRef("อัปเกรด dense SOAP → config-table progress-note-soap-v1 แล้ว", "ok");
    return true;
  }

  /** Replace checklist title box-texts with clinical-header-thaiur (landscape-aware). */
  function migrateChecklistToThaiUrHeader() {
    const manifest = stateRef.draft.manifest || {};
    const packId = String(manifest.id || "");
    const adapter = String(manifest.dataAdapter || "");
    const isChecklist =
      packId.indexOf("clinical-05-progress-note-checklist") === 0
      || adapter === "clinical-05-progress-note-checklist";
    if (!isChecklist) return false;

    ensureElements();
    const layout = stateRef.draft.layout;
    const els = layout.elements || [];
    const hasThaiUr = els.some((e) =>
      e
      && e.type === "header"
      && (e.preset === "clinical-header-thaiur"
        || (e.headerPreset && e.headerPreset.id === "clinical-header-thaiur")));
    if (hasThaiUr) return false;

    const contentW = String((layout.page && layout.page.orientation) || "").toLowerCase() === "landscape" ? 269 : 206;
    const keepBody = els.filter((e) =>
      e && (e.type === "dense" || e.type === "page-of" || e.type === "config-table"));
    const rangeEl = els.find((e) => e && e.type === "box-text" && e.bind === "$.rangeLabel");
    const codeEl = els.find((e) => e && e.type === "box-text" && e.bind === "$.reportCodeValue");

    const next = [
      {
        id: "hdr",
        type: "header",
        band: "header",
        preset: "clinical-header-thaiur",
        bottomMode: "checklist-patient",
        place: "below",
        box: { xMm: 0, yMm: 0, wMm: contentW, hMm: 32.4 },
      },
      Object.assign({}, codeEl || {}, {
        id: (codeEl && codeEl.id) || "report-code",
        type: "box-text",
        band: "super-header",
        place: "below",
        box: {
          xMm: Math.max(0, contentW - 69),
          yMm: 2,
          wMm: 69,
          hMm: 5,
        },
        bind: "$.reportCodeValue",
        align: "right",
        chrome: { border: "none", headerFill: "#ffffff", fontSize: 9 },
      }),
      Object.assign({}, rangeEl || {}, {
        id: (rangeEl && rangeEl.id) || "range",
        type: "box-text",
        band: "content",
        place: "below",
        box: { xMm: 0, yMm: 0, wMm: contentW, hMm: 5 },
        bind: "$.rangeLabel",
        align: "center",
        chrome: { border: "none", headerFill: "#ffffff", fontSize: 10 },
      }),
    ];

    keepBody.forEach((e) => {
      next.push(Object.assign({}, e, {
        box: Object.assign({}, e.box, { wMm: contentW }),
      }));
    });

    layout.page = Object.assign({
      size: "A4",
      orientation: "landscape",
      marginMm: 14,
      spacingMode: "custom",
      spacingMm: 2,
    }, layout.page || {});
    layout.elements = next;
    if (setStatusRef) setStatusRef("อัปเกรด Default checklist → clinical-header-thaiur (landscape) แล้ว", "ok");
    return true;
  }

  /** Move Default patient KV into ThaiUR header bottomMode=checklist-patient. */
  function migrateChecklistPatientIntoHeaderBottom() {
    const manifest = stateRef.draft.manifest || {};
    const packId = String(manifest.id || "");
    const adapter = String(manifest.dataAdapter || "");
    const isChecklist =
      packId.indexOf("clinical-05-progress-note-checklist") === 0
      || adapter === "clinical-05-progress-note-checklist";
    if (!isChecklist) return false;

    ensureElements();
    const layout = stateRef.draft.layout;
    const els = layout.elements || [];
    const hdr = els.find((e) =>
      e
      && e.type === "header"
      && (e.preset === "clinical-header-thaiur"
        || (e.headerPreset && e.headerPreset.id === "clinical-header-thaiur")));
    if (!hdr) return false;

    const patientIdx = els.findIndex((e) =>
      e
      && e.type === "dense"
      && String(e.widget || "").toLowerCase() === "clinical.checklist-patient");

    const already = String(hdr.bottomMode || "").toLowerCase() === "checklist-patient";
    if (already && patientIdx < 0) return false;

    if (canvasTools) canvasTools.pushHistory();
    hdr.bottomMode = "checklist-patient";
    const titleH = 21.6;
    const bottomH = 10.8;
    hdr.box = Object.assign({}, hdr.box || {}, {
      hMm: titleH + bottomH,
      wMm: hdr.box && hdr.box.wMm ? hdr.box.wMm : 269,
    });
    if (patientIdx >= 0) els.splice(patientIdx, 1);
    layout.elements = els;
    if (setStatusRef) {
      setStatusRef("ย้าย checklist patient → header bottomMode=checklist-patient แล้ว", "ok");
    }
    return true;
  }

  /** Ensure checklist text-notes declare omitWhenEmpty so empty samples do not invent page 2. */
  function migrateOmitWhenEmptyOnChecklistNotes() {
    ensureElements();
    const els = stateRef.draft.layout.elements || [];
    let changed = false;
    els.forEach((e) => {
      if (!e || String(e.type || "").toLowerCase() !== "dense") return;
      if (String(e.widget || "").toLowerCase() !== "clinical.checklist-text-notes") return;
      if (e.omitWhenEmpty != null && String(e.omitWhenEmpty).trim() !== "") return;
      e.omitWhenEmpty = "$.textNotes";
      changed = true;
    });
    return changed;
  }

  function promoteToDesignerIfNeeded() {
    ensureElements();
    if (isCSharpHemosheet()) return false;
    const manifest = stateRef.draft.manifest || (stateRef.draft.manifest = {});
    const layout = stateRef.draft.layout;

    if (isDesignerPackage() && layout.elements.length > 0) {
      migrateLegacyDenseCopay();
      migrateChecklistToThaiUrHeader();
      migrateDenseSoapToConfigTable();
      migrateDenseChecklistGridToConfigTable();
      migrateDensePrescriptionToColumns();
      migratePrescriptionDateColumnSplit();
      migrateChecklistPatientIntoHeaderBottom();
      migrateOmitWhenEmptyOnChecklistNotes();
      reflowElements();
      return false;
    }

    const body = layout.body || [];
    const packId = String(manifest.id || "");
    const adapter = String(manifest.dataAdapter || "");
    const hasAnnual = body.some((n) => n && n.widget === "clinical.hct-epo-annual-table");
    const isClinical01 =
      packId.indexOf("clinical-01-hct-epo") === 0
      || adapter === "clinical-01-hct-epo"
      || hasAnnual;
    const isProgressChecklist =
      packId.indexOf("clinical-05-progress-note-checklist") === 0
      || adapter === "clinical-05-progress-note-checklist";
    const isProgressSoap =
      !isProgressChecklist
      && (packId.indexOf("clinical-05-progress-note") === 0
        || adapter === "clinical-05-progress-note"
        || body.some((n) => n && n.widget === "clinical.soap-table"));
    const isClinical07 =
      packId.indexOf("clinical-07-lab") === 0
      || adapter === "clinical-07-lab"
      || body.some((n) => n && n.type === "data-grid" && n.bindRows);
    const isClinical04 =
      packId.indexOf("clinical-04-prescription") === 0
      || adapter === "clinical-04-prescription"
      || body.some((n) => n && n.widget === "clinical.prescription-columns");

    if (isClinical01 && layout.elements.length === 0) {
      layout.elements = [
        {
          id: "hdr",
          type: "header",
          band: "header",
          preset: "clinical-header-thaiur",
          place: "below",
          box: { xMm: 0, yMm: 0, wMm: 206, hMm: 27 },
        },
        {
          id: "annual",
          type: "config-table",
          band: "content",
          presetId: "hct-epo-annual-v1",
          place: "below",
          box: { xMm: 0, yMm: 0, wMm: 206, hMm: 228 },
          bindings: CLINICAL01_ANNUAL_BINDINGS.slice(),
          chrome: { border: "thin", headerFill: "$branding.sectionHeaderBackground" },
        },
      ].concat(clinical01CopayPieces());
    } else if (isProgressSoap && layout.elements.length === 0) {
      const soapChrome = (body.find((n) => n && n.widget === "clinical.soap-table") || {}).chrome || {};
      layout.page = Object.assign({ size: "A4", orientation: "portrait", marginMm: 2, spacingMode: "custom", spacingMm: 2 }, layout.page || {});
      layout.elements = [
        {
          id: "hdr",
          type: "header",
          band: "header",
          preset: "clinical-header-thaiur",
          place: "below",
          box: { xMm: 0, yMm: 0, wMm: 206, hMm: 27 },
        },
        clinical05SoapConfigTableElement(soapChrome),
        {
          id: "page-of",
          type: "page-of",
          band: "super-footer",
          place: "below",
          box: { xMm: 2, yMm: 292, wMm: 206, hMm: 5 },
          text: "{current} / {total}",
          align: "center",
          chrome: { border: "none", fontSize: 8 },
        },
      ];
    } else if (isProgressChecklist && layout.elements.length === 0) {
      const gridChrome = (body.find((n) => n && n.widget === "clinical.checklist-grid") || {}).chrome || {
        headerFill: "#E8EEF5",
        border: "thin",
        fontSize: 9,
      };
      layout.page = Object.assign({
        size: "A4",
        orientation: "landscape",
        marginMm: 14,
        spacingMode: "custom",
        spacingMm: 2,
      }, layout.page || {});
      layout.elements = [
        {
          id: "hdr",
          type: "header",
          band: "header",
          preset: "clinical-header-thaiur",
          bottomMode: "checklist-patient",
          place: "below",
          box: { xMm: 0, yMm: 0, wMm: 269, hMm: 32.4 },
        },
        {
          id: "report-code",
          type: "box-text",
          band: "super-header",
          place: "below",
          box: { xMm: 200, yMm: 2, wMm: 69, hMm: 5 },
          bind: "$.reportCodeValue",
          align: "right",
          chrome: { border: "none", headerFill: "#ffffff", fontSize: 9 },
        },
        {
          id: "range",
          type: "box-text",
          band: "content",
          place: "below",
          box: { xMm: 0, yMm: 0, wMm: 269, hMm: 5 },
          bind: "$.rangeLabel",
          align: "center",
          chrome: { border: "none", headerFill: "#ffffff", fontSize: 10 },
        },
        clinical05ChecklistMatrixElement(gridChrome),
        {
          id: "text-notes",
          type: "dense",
          band: "content",
          widget: "clinical.checklist-text-notes",
          place: "below",
          omitWhenEmpty: "$.textNotes",
          box: { xMm: 0, yMm: 0, wMm: 269, hMm: 4 },
        },
        {
          id: "page-of",
          type: "page-of",
          band: "super-footer",
          place: "below",
          box: { xMm: 14, yMm: 202, wMm: 269, hMm: 5 },
          text: "Page {current} of {total}",
          align: "right",
          chrome: { border: "none", fontSize: 8 },
        },
      ];
    } else if (isClinical07 && layout.elements.length === 0) {
      const gridNode = body.find((n) => n && n.type === "data-grid") || {};
      const gridChrome = gridNode.chrome || {
        headerFill: "$branding.sectionHeaderBackground",
        border: "thin",
        fontSize: 7,
        columnWidths: ["3", "*", "*", "*", "*", "*", "*"],
      };
      const marginMm = Number((layout.page && layout.page.marginMm) || 8);
      const contentW = Math.max(10, 210 - 2 * marginMm);
      layout.page = Object.assign({
        size: "A4",
        orientation: "portrait",
        marginMm: marginMm,
        spacingMode: "custom",
        spacingMm: 0,
        spacingBelowMm: 0,
        spacingBesideMm: 0,
        border: "none",
      }, layout.page || {});
      layout.elements = [
        {
          id: "hdr",
          type: "header",
          band: "header",
          preset: "clinical-header-thaiur",
          place: "below",
          box: { xMm: 0, yMm: 0, wMm: contentW, hMm: 27 },
        },
        {
          id: "lab-grid",
          type: "data-grid",
          band: "content",
          place: "below",
          bindRows: gridNode.bindRows || "$.rows",
          columnHeadersBind: gridNode.columnHeadersBind || "$.columnHeaders",
          box: { xMm: 0, yMm: 0, wMm: contentW, hMm: 254 },
          chrome: JSON.parse(JSON.stringify(gridChrome)),
        },
      ];
    } else if (isClinical04 && layout.elements.length === 0) {
      const columnsNode = body.find((n) => n && n.widget === "clinical.prescription-columns") || {};
      const columnsChrome = columnsNode.chrome || {
        headerFill: "$branding.sectionHeaderBackground",
        border: "thin",
        fontSize: 7.5,
      };
      const marginMm = Number((layout.page && layout.page.marginMm) || 2);
      const contentW = Math.max(10, 210 - 2 * marginMm);
      layout.page = Object.assign({
        size: "A4",
        orientation: "portrait",
        marginMm: marginMm,
        spacingMode: "custom",
        spacingMm: 2,
        spacingBelowMm: 2,
        spacingBesideMm: 1,
        border: "none",
      }, layout.page || {});
      layout.elements = [
        {
          id: "hdr",
          type: "header",
          band: "header",
          preset: "clinical-header-thaiur",
          place: "below",
          box: { xMm: 0, yMm: 0, wMm: contentW, hMm: 27 },
        },
      ].concat(clinical04ColumnGroups(contentW, 255, columnsChrome)).concat([
        {
          id: "page-of",
          type: "page-of",
          band: "super-footer",
          place: "below",
          box: { xMm: 2, yMm: 292, wMm: contentW, hMm: 5 },
          text: "{current} / {total}",
          align: "center",
          chrome: { border: "none", fontSize: 8 },
        },
      ]);
    }

    if (layout.elements.length === 0) {
      layout.elements.push({
        id: "tbl_main",
        type: "config-table",
        band: "content",
        presetId: "hct-epo-annual-v1",
        place: "below",
        box: { xMm: 0, yMm: 0, wMm: 206, hMm: 200 },
        bindings: [],
        chrome: { border: "thin" },
      });
    }

    migrateLegacyDenseCopay();
    manifest.layoutMode = "designer";
    reflowElements();
    return true;
  }

  function selectedElement() {
    ensureElements();
    return findElementById(selectedElementId);
  }

  function resolveTablePreset(el) {
    if (el.tablePreset && (el.tablePreset.id || (el.tablePreset.columns && el.tablePreset.columns.length)))
      return el.tablePreset;
    if (el.presetId && tablePresets[el.presetId]) return tablePresets[el.presetId];
    return el.tablePreset || null;
  }

  async function loadCatalogExtras(opts) {
    if (!apiRef) return;
    const silent = opts && opts.silent;
    try {
      const presets = await apiRef("/api/hprp/presets/tables");
      tablePresets = {};
      (presets || []).forEach((p) => { tablePresets[p.id] = p; });
    } catch (_) { /* optional */ }

    try {
      const headers = await apiRef("/api/hprp/presets/headers");
      headerPresets = {};
      (headers || []).forEach((p) => { headerPresets[p.id] = p; });
    } catch (_) { /* optional */ }

    try {
      const frags = await apiRef("/api/hprp/presets/fragments");
      fragmentPresets = {};
      (frags || []).forEach((p) => { fragmentPresets[p.id] = p; });
    } catch (_) { /* optional */ }

    if (!silent && global.LibraryStudio && typeof global.LibraryStudio.refresh === "function") {
      global.LibraryStudio.refresh();
    }

    const adapter = stateRef && stateRef.draft && stateRef.draft.manifest && stateRef.draft.manifest.dataAdapter;
    adapterSchema = null;
    if (adapter) {
      try {
        adapterSchema = await apiRef(`/api/hprp/adapters/${encodeURIComponent(adapter)}/schema`);
      } catch (_) {
        adapterSchema = null;
      }
    }
    // Review fix 3 (was Phase 3, DB-only templates): every report gets the field list derived from its sample
    // (file or DB) so the bind picker works for all reports, not only the four with an adapter schema file.
    const opened = stateRef && stateRef.selected;
    bindSchema = null;
    if (opened && opened.id && String(opened.id).indexOf("__library__/") !== 0) {
      const vq = opened.variant ? "?variant=" + encodeURIComponent(opened.variant) : "";
      try {
        const rq = schemaRefreshNext ? (vq ? "&" : "?") + "refresh=true" : "";
        bindSchema = await apiRef(`/api/hprp/packages/${encodeURIComponent(opened.id)}/schema${vq}${rq}`);
      } catch (_) {
        bindSchema = null;
      }
    }
    schemaRefreshNext = false;
    rebuildBindCatalog();
    refreshBindPathList();
    renderSchemaStatus();
    remarkBindInputs();
  }

  // ── Review fix 3: bind picker (one <datalist> for every bind input; free typing still allowed) ──
  const BIND_LIST_ID = "hprpBindPaths";

  // ── HEM-1074 Phase 2: schema catalog (live BE schema + computed branches) for context-aware picking ──
  let bindCatalog = null;
  let schemaRefreshNext = false;
  const contextLists = new Map(); // datalist id -> ctx

  function schemaPicker() {
    return global.HprpSchemaPicker || null;
  }

  function rebuildBindCatalog() {
    const SP = schemaPicker();
    bindCatalog = SP ? SP.buildCatalog([bindSchema, adapterSchema]) : null;
    if (bindCatalog && !bindCatalog.entries.length) bindCatalog = null;
    return bindCatalog;
  }

  function contextOptions(ctx) {
    const SP = schemaPicker();
    if (!SP || !bindCatalog) return null;
    return SP.optionsFor(bindCatalog, ctx || { mode: "scalar" });
  }

  function optionValue(o) {
    return normalizeBindPath(o.path);
  }

  function optionHint(o) {
    return [o.badge, o.label, o.example != null && typeof o.example !== "object" ? exampleText(o.example) : ""]
      .filter((x) => x != null && String(x).trim()).join(" · ");
  }

  function datalistIdFor(ctx) {
    if (!bindCatalog || !ctx || !ctx.mode) return BIND_LIST_ID;
    let id = "hprpBindPaths-" + ctx.mode;
    if (ctx.rowsPath) id += "-" + String(ctx.rowsPath).toLowerCase().replace(/[^a-z0-9]+/g, "_");
    if (!contextLists.has(id)) {
      contextLists.set(id, { mode: ctx.mode, rowsPath: ctx.rowsPath });
      fillContextList(id);
    }
    return id;
  }

  function fillContextList(id) {
    const doc = global.document;
    if (!doc || !doc.body) return;
    const ctx = contextLists.get(id);
    let dl = doc.getElementById(id);
    if (!dl) {
      dl = doc.createElement("datalist");
      dl.id = id;
      doc.body.appendChild(dl);
    }
    dl.innerHTML = "";
    (contextOptions(ctx) || []).forEach((o) => {
      const opt = doc.createElement("option");
      opt.value = optionValue(o);
      const hint = optionHint(o);
      if (hint) opt.label = hint;
      dl.appendChild(opt);
    });
  }

  function remarkBindInputs() {
    const doc = global.document;
    if (!doc || !doc.querySelectorAll) return;
    doc.querySelectorAll("input[data-bind-picker]").forEach((inp) => markBindInput(inp));
  }

  /** Header badge: "BE Live" / "Local Fallback" + refresh (re-fetches the BE schema, bypassing the 60 s cache). */
  function renderSchemaStatus() {
    const doc = global.document;
    const SP = schemaPicker();
    if (!doc || !doc.getElementById || !SP) return;
    let badge = doc.getElementById("hprpSchemaStatus");
    if (!badge) {
      const anchor = doc.getElementById("designerSampleScenario");
      if (!anchor || !anchor.parentNode) return;
      badge = doc.createElement("span");
      badge.id = "hprpSchemaStatus";
      badge.className = "hprp-schema-status";
      const text = doc.createElement("span");
      text.className = "hprp-schema-status-text";
      const btn = doc.createElement("button");
      btn.type = "button";
      btn.className = "hprp-schema-refresh";
      btn.textContent = "↻";
      btn.title = "โหลด schema จาก backend ใหม่ (refresh field list)";
      btn.addEventListener("click", () => refreshBindSchema());
      badge.appendChild(text);
      badge.appendChild(btn);
      anchor.parentNode.appendChild(badge);
    }
    const st = SP.schemaStatusText(bindCatalog);
    const text = badge.querySelector(".hprp-schema-status-text");
    if (text) text.textContent = "Schema: " + st.text;
    badge.dataset.tone = st.tone || "";
    badge.title = st.title || "";
  }

  async function refreshBindSchema() {
    schemaRefreshNext = true;
    await loadCatalogExtras({ silent: true });
  }

  function closeBindPopover() {
    const doc = global.document;
    const old = doc && doc.getElementById && doc.getElementById("hprpBindPopover");
    if (old && old.parentNode) old.parentNode.removeChild(old);
  }

  function openBindPopover(input) {
    const doc = global.document;
    const SP = schemaPicker();
    const ctx = input._bindCtx || { mode: "scalar" };
    const options = contextOptions(ctx);
    if (!doc || !SP || !options) return;
    closeBindPopover();
    const pop = SP.renderPopover(doc, options, {
      onPick: (path, o) => {
        input.value = optionValue(o);
        closeBindPopover();
        input.dispatchEvent(new Event("input", { bubbles: true }));
        input.dispatchEvent(new Event("change", { bubbles: true }));
      },
    });
    pop.id = "hprpBindPopover";
    const r = input.getBoundingClientRect ? input.getBoundingClientRect() : { left: 0, bottom: 0, width: 320 };
    pop.style.position = "fixed";
    pop.style.left = Math.max(4, r.left) + "px";
    pop.style.top = r.bottom + 2 + "px";
    pop.style.minWidth = Math.max(320, r.width) + "px";
    doc.body.appendChild(pop);
    const search = pop.querySelector("input");
    if (search) {
      search.focus();
      search.addEventListener("keydown", (ev) => { if (ev.key === "Escape") closeBindPopover(); });
    }
    const outside = (ev) => {
      if (!pop.contains(ev.target) && ev.target !== input) {
        closeBindPopover();
        doc.removeEventListener("mousedown", outside, true);
      }
    };
    doc.addEventListener("mousedown", outside, true);
  }

  function normalizeBindPath(path) {
    let p = String(path == null ? "" : path).trim();
    if (!p) return "";
    if (p === "$" || p.indexOf("$.") === 0) return p;
    if (p.charAt(0) === "$") return p; // $branding.* and other tokens are not data paths
    return "$." + p.replace(/^\.+/, "");
  }

  /** Non-table binds read one value: "rows[].x" (schema notation) is offered as the first row "rows[0].x". */
  function pickerPath(path) {
    return normalizeBindPath(path).replace(/\[\]/g, "[0]");
  }

  function lastSegment(path) {
    const parts = String(path || "").split(".");
    return parts[parts.length - 1] || "";
  }

  function exampleText(value) {
    if (value == null) return "";
    if (Array.isArray(value)) return value.length + " items";
    if (typeof value === "object") return "";
    const s = String(value);
    return s.length > 40 ? s.slice(0, 37) + "..." : s;
  }

  /** Paths for the picker: adapter schema (DTO key list) first, then the sample-derived schema, else the sample. */
  function bindPathOptions() {
    const fromCatalog = contextOptions({ mode: "any" });
    if (fromCatalog && fromCatalog.length)
      return fromCatalog.map((o) => ({ path: normalizeBindPath(o.path).replace(/\[\]/g, "[0]"), hint: optionHint(o) }));
    const seen = new Map();
    const add = (path, hint) => {
      const p = pickerPath(path);
      if (!p || p === "$") return;
      if (!seen.has(p) || (!seen.get(p) && hint)) seen.set(p, hint || "");
    };
    const walkSchema = (fields) => (fields || []).forEach((f) => {
      if (!f) return;
      if (f.path) {
        const label = f.label && f.label !== lastSegment(f.path) ? f.label : "";
        add(f.path, [f.description || label, f.example].filter((x) => x != null && String(x).trim()).join(" \u00b7 "));
      }
      if (f.children) walkSchema(f.children);
    });
    const walkSample = (value, prefix, depth) => {
      if (depth > 6 || seen.size > 600 || value == null || typeof value !== "object") return;
      if (Array.isArray(value)) {
        if (value.length && value[0] && typeof value[0] === "object" && !Array.isArray(value[0]))
          walkSample(value[0], prefix + "[0]", depth + 1);
        return;
      }
      Object.keys(value).forEach((k) => {
        const p = prefix + "." + k;
        add(p, exampleText(value[k]));
        walkSample(value[k], p, depth + 1);
      });
    };
    if (adapterSchema && adapterSchema.fields) walkSchema(adapterSchema.fields);
    if (bindSchema && bindSchema.fields) walkSchema(bindSchema.fields);
    if (!bindSchema && sampleData && typeof sampleData === "object") walkSample(sampleData, "$", 0);
    return Array.from(seen, ([path, hint]) => ({ path, hint }));
  }

  function refreshBindPathList() {
    const doc = global.document;
    if (!doc || !doc.body) return;
    let dl = doc.getElementById(BIND_LIST_ID);
    if (!dl) {
      dl = doc.createElement("datalist");
      dl.id = BIND_LIST_ID;
      doc.body.appendChild(dl);
    }
    dl.innerHTML = "";
    bindPathOptions().forEach(({ path, hint }) => {
      const opt = doc.createElement("option");
      opt.value = path;
      if (hint) opt.label = hint;
      dl.appendChild(opt);
    });
    Array.from(contextLists.keys()).forEach(fillContextList);
  }

  /**
   * True / false when the sample can answer (same rules as the server validator: optional "$.", case-insensitive,
   * [n] / [] indexes); null when it cannot (no sample, empty array, null on the way, non-data token).
   */
  function sampleHasPath(path) {
    const SP = schemaPicker();
    if (SP) return SP.samplePathStatus(sampleData, path); // same rules + [name=a|b] lookups
    const p = normalizeBindPath(path);
    if (!p || !sampleData || typeof sampleData !== "object") return null;
    if (p === "$") return true;
    if (p.indexOf("$.") !== 0) return null;
    let cur = sampleData;
    const tokens = p.slice(2).split(".").filter(Boolean);
    for (let i = 0; i < tokens.length; i++) {
      const m = /^([^\[]*)((?:\[[^\]]*\])*)$/.exec(tokens[i]);
      if (!m) return null;
      const name = m[1];
      if (name) {
        if (name === "length" && Array.isArray(cur) && !m[2]) return true;
        if (cur === null) return null;
        if (typeof cur !== "object" || Array.isArray(cur)) return false;
        let key = Object.prototype.hasOwnProperty.call(cur, name) ? name : null;
        if (key === null) {
          const lower = name.toLowerCase();
          key = Object.keys(cur).find((k) => k.toLowerCase() === lower) || null;
        }
        if (key === null) return false;
        cur = cur[key];
      }
      const idx = (m[2] || "").match(/\[[^\]]*\]/g) || [];
      for (let j = 0; j < idx.length; j++) {
        if (cur === null) return null;
        if (!Array.isArray(cur)) return false;
        if (!cur.length) return null;
        const raw = idx[j].slice(1, -1);
        const at = raw === "" || raw === "*" ? 0 : Number(raw);
        if (!Number.isInteger(at) || at < 0 || at >= cur.length) return null;
        cur = cur[at];
      }
    }
    return true;
  }

  function markBindInput(input) {
    const v = String(input.value || "").trim();
    const SP = schemaPicker();
    if (v && SP && bindCatalog && bindCatalog.authoritative && !SP.isIntentionalBlank(v)) {
      const r = SP.validateBind(bindCatalog, v);
      if (r.status !== "skip") {
        const bad = r.status === "unknown" || r.status === "unknown-key";
        input.classList.toggle("bind-unknown", bad);
        if (bad) {
          input.title = (r.message || "") + " — Publish จะถูกเตือน (unknown field)";
        } else {
          const e = r.entry || {};
          const parts = [e.label, e.origin === "computed" ? "Computed" : e.origin === "backend" ? "BE" : ""];
          if (e.kind === "date") parts.push("แนะนำ format: date:be:dd/MM/yyyy (พ.ศ.)");
          input.title = parts.filter(Boolean).join(" · ") || v;
        }
        return;
      }
    }
    const unknown = !!v && sampleHasPath(v) === false;
    input.classList.toggle("bind-unknown", unknown);
    input.title = unknown
      ? "\u0e44\u0e21\u0e48\u0e1e\u0e1a path \u0e19\u0e35\u0e49\u0e43\u0e19 sample \u2014 \u0e08\u0e30\u0e1e\u0e34\u0e21\u0e1e\u0e4c\u0e40\u0e1b\u0e47\u0e19\u0e0a\u0e48\u0e2d\u0e07\u0e27\u0e48\u0e32\u0e07 (not in the sample data)"
      : "\u0e40\u0e25\u0e37\u0e2d\u0e01 field \u0e08\u0e32\u0e01\u0e23\u0e32\u0e22\u0e01\u0e32\u0e23 \u0e2b\u0e23\u0e37\u0e2d\u0e1e\u0e34\u0e21\u0e1e\u0e4c path \u0e40\u0e2d\u0e07 (pick a field or type a path)";
  }

  // ── Review fix 4: per-bind display format (date ค.ศ. / พ.ศ. + pattern), same spec as HprpBindFormat.cs ──
  const FORMAT_ERAS = [
    ["", "\u0e44\u0e21\u0e48\u0e08\u0e31\u0e14\u0e23\u0e39\u0e1b\u0e41\u0e1a\u0e1a"],
    ["date:ce", "\u0e27\u0e31\u0e19\u0e17\u0e35\u0e48 \u0e04.\u0e28."],
    ["date:be", "\u0e27\u0e31\u0e19\u0e17\u0e35\u0e48 \u0e1e.\u0e28."],
    ["date:ce-en", "Date (EN, CE)"],
  ];

  /**
   * HEM-1074 Phase 3: optional prefix / suffix inputs (box-text, box-text item, field-row text segment, table
   * binding). Printed only around a non-empty value — e.g. raw BE dehydration.preWeight + suffix " Kg".
   * Spaces are kept; a value typed with surrounding double quotes (" Kg") is unquoted.
   */
  function affixInputs(obj) {
    const wrap = document.createElement("div");
    wrap.className = "insp-affix-row";
    wrap.dataset.affix = "1";
    [["prefix", "prefix เช่น \"BP \""], ["suffix", "suffix เช่น \" Kg\", \" ml\""]].forEach(([key, ph]) => {
      const inp = document.createElement("input");
      inp.type = "text";
      inp.className = "insp-affix insp-affix-" + key;
      inp.dataset.affix = key;
      inp.placeholder = ph;
      inp.title = key + " (ค่าว่าง = no " + key + ")";
      inp.style.width = "46%";
      inp.style.marginRight = "4px";
      inp.value = obj[key] != null ? String(obj[key]) : "";
      inp.addEventListener("change", () => {
        if (canvasTools) canvasTools.pushHistory();
        let v = inp.value;
        const q = /^"(.*)"$/.exec(v);
        if (q) v = q[1];
        if (v === "") delete obj[key];
        else obj[key] = v;
        renderAll();
      });
      wrap.appendChild(inp);
    });
    return wrap;
  }

  function splitFormat(format) {
    const s = String(format || "").trim();
    const m = /^(date:(?:ce-en|ce|be))(?::(.*))?$/i.exec(s);
    return m ? { era: m[1].toLowerCase(), pattern: m[2] || "" } : { era: s ? "custom" : "", pattern: "" };
  }

  /**
   * Format control: era select + optional pattern ("d MMMM yyyy"). onChange(newFormat | undefined).
   * An unknown stored format is kept (shown as "custom") until the user picks another option.
   */
  function formatPicker(current, onChange) {
    const wrap = document.createElement("span");
    wrap.className = "bind-format";
    wrap.dataset.bindFormat = "1";
    const parts = splitFormat(current);
    const sel = document.createElement("select");
    sel.title = "\u0e23\u0e39\u0e1b\u0e41\u0e1a\u0e1a\u0e04\u0e48\u0e32 (format)";
    FORMAT_ERAS.forEach(([v, label]) => {
      const o = document.createElement("option");
      o.value = v;
      o.textContent = label;
      sel.appendChild(o);
    });
    if (parts.era === "custom") {
      const o = document.createElement("option");
      o.value = "custom";
      o.textContent = String(current);
      sel.appendChild(o);
    }
    sel.value = parts.era;
    const pat = document.createElement("input");
    pat.type = "text";
    pat.placeholder = "dd/MM/yyyy";
    pat.title = "pattern: d dd M MM MMM MMMM yy yyyy HH mm";
    pat.value = parts.pattern;
    pat.disabled = !parts.era || parts.era === "custom";
    const emit = () => {
      if (sel.value === "custom") return;
      pat.disabled = !sel.value;
      const p = pat.value.trim();
      onChange(sel.value ? sel.value + (p ? ":" + p : "") : undefined);
    };
    sel.addEventListener("change", emit);
    pat.addEventListener("change", emit);
    wrap.appendChild(sel);
    wrap.appendChild(pat);
    return wrap;
  }

  /** Turn a plain text input into a bind picker: datalist suggestions + "not in sample" marker. */
  /**
   * ctx.mode: scalar (one value) | options (check items) | rows (array roots) | column (item fields of ctx.rowsPath)
   * | any. Ctrl+Space / Alt+Down / double-click opens the searchable field popover (group, label, BE / Computed).
   */
  function attachBindPicker(input, ctx) {
    if (!input) return input;
    if (!global.document || !global.document.getElementById(BIND_LIST_ID)) refreshBindPathList();
    input._bindCtx = ctx || { mode: "scalar" };
    input.setAttribute("list", datalistIdFor(input._bindCtx));
    input.setAttribute("autocomplete", "off");
    input.dataset.bindPicker = "1";
    input.dataset.bindMode = input._bindCtx.mode || "scalar";
    markBindInput(input);
    input.addEventListener("input", () => markBindInput(input));
    input.addEventListener("keydown", (ev) => {
      if ((ev.ctrlKey && (ev.key === " " || ev.code === "Space")) || (ev.altKey && ev.key === "ArrowDown")) {
        ev.preventDefault();
        openBindPopover(input);
      }
    });
    input.addEventListener("dblclick", () => openBindPopover(input));
    return input;
  }

  function resolveHeaderPreset(el) {
    if (el.headerPreset && (el.headerPreset.id || (el.headerPreset.columns && el.headerPreset.columns.length)))
      return el.headerPreset;
    if (el.preset && headerPresets[el.preset]) return headerPresets[el.preset];
    return el.headerPreset || null;
  }

  function ensureWorkingHeaderPreset(el, preset) {
    if (el.headerPreset) return el.headerPreset;
    el.headerPreset = JSON.parse(JSON.stringify(preset));
    if (!el.headerPreset.id) el.headerPreset.id = el.preset || "inline-header";
    delete el.preset;
    return el.headerPreset;
  }

  /** HEM-1074: while prepareForPreview commits into its detached copy, layoutMode goes there, not the draft. */
  let previewCommitTarget = null;
  function commitManifest() {
    const d = previewCommitTarget || stateRef.draft;
    if (!d.manifest) d.manifest = {};
    return d.manifest;
  }

  function commitHeaderWorking(el, working) {
    el.headerPreset = working;
    delete el.preset;
    commitManifest().layoutMode = "designer";
  }

  async function loadSampleData() {
    const item = stateRef.selected;
    if (!item) return;
    const scenarioEl = document.getElementById("designerSampleScenario");
    const scenario = scenarioEl && scenarioEl.value ? scenarioEl.value : "";
    const qs = new URLSearchParams();
    if (item.variant) qs.set("variant", item.variant);
    if (scenario) qs.set("scenario", scenario);
    const q = qs.toString() ? "?" + qs.toString() : "";
    const useClinical01Sample =
      (stateRef.libraryEdit && (stateRef.libraryEdit.kind === "headers"
        || stateRef.libraryEdit.kind === "tables"
        || stateRef.libraryEdit.kind === "fragments"))
      || String(item.id || "").indexOf("__library__/") === 0;
    try {
      if (useClinical01Sample) {
        sampleData = await apiRef(`/api/hprp/packages/clinical-01-hct-epo/sample-data${q}`);
        return;
      }
      sampleData = await apiRef(`/api/hprp/packages/${encodeURIComponent(item.id)}/sample-data${q}`);
    } catch (_) {
      if (useClinical01Sample || (String(item.id).indexOf("clinical-01") === 0 && item.id !== "clinical-01-hct-epo")) {
        try {
          sampleData = await apiRef(`/api/hprp/packages/clinical-01-hct-epo/sample-data${q}`);
        } catch (__) {
          sampleData = null;
        }
      } else sampleData = null;
    }
    sampleData = normalizeSampleForThaiUrHeader(sampleData);
    refreshBindPathList();
  }

  /** Checklist wire uses top-level patient; ThaiUR header binds $.header.patient.*. */
  function normalizeSampleForThaiUrHeader(data) {
    if (!data || typeof data !== "object") return data;
    if (data.header && data.header.patient) return data;
    const p = data.patient;
    if (!p || typeof p !== "object") return data;
    const next = Object.assign({}, data);
    next.header = Object.assign({}, data.header || {}, {
      patient: {
        name: p.name || "",
        hn: p.hospitalNumber || p.hn || "",
        age: p.age,
        coverage: p.coverageScheme || p.coverage || "",
        identityNumber: p.identityNumber || "",
        diagnosis: p.underlying || p.diagnosis || "",
        allergies: p.allergies || [],
        hdPerWeek: p.sessionsPerWeekLabel || p.hdPerWeek || "",
      },
      unit: (data.header && data.header.unit) || { fullName: "" },
    });
    return next;
  }

  function escapeHtml(s) {
    return String(s == null ? "" : s)
      .replace(/&/g, "&amp;")
      .replace(/</g, "&lt;")
      .replace(/>/g, "&gt;")
      .replace(/"/g, "&quot;");
  }

  function readJsonPathRaw(data, path) {
    if (!data || !path) return null;
    let p = String(path).trim();
    if (p.startsWith("$.")) p = p.slice(2);
    else if (p.startsWith("$")) p = p.slice(1).replace(/^\./, "");
    // qe11: split on "." outside [...] (lookup-by-name keys may contain dots).
    const parts = p.split(/\.(?![^\[]*\])/).filter(Boolean);
    let cur = data;
    for (let i = 0; i < parts.length; i++) {
      if (cur == null || typeof cur !== "object") return null;
      cur = cur[parts[i]];
    }
    return cur;
  }

  function parseDataGridColumnWeights(columnWidths, columnCount) {
    return resolveDataGridColumnWeights(columnWidths, columnCount);
  }

  function parseDataGridWeightToken(raw, fallback) {
    let token = String(raw == null ? "" : raw).trim();
    if (!token || token === "*") return fallback;
    if (token.toLowerCase().endsWith("mm")) token = token.slice(0, -2).trim();
    const n = Number(token);
    return Number.isFinite(n) && n > 0 ? n : fallback;
  }

  function formatDataGridWeightToken(weight, previousToken) {
    const prev = String(previousToken || "").trim();
    if (prev === "*" && weight >= 0.999 && weight <= 1.001) return "*";
    if (prev.toLowerCase().endsWith("mm")) {
      const n = Math.round(weight * 100) / 100;
      return n.toFixed(2).replace(/\.?0+$/, "") + "mm";
    }
    if (weight >= 0.999 && weight <= 1.001 && (!prev || prev === "*")) return "*";
    return String(Math.round(weight * 100) / 100);
  }

  /** Mirrors HprpDataGridColumnPlan.Resolve (C#). */
  function resolveDataGridColumnWeights(columnWidths, columnCount) {
    if (!columnCount || columnCount <= 0) return [1];
    const tokens = (columnWidths || []).slice();
    if (tokens.length === columnCount) {
      const weights = [];
      for (let i = 0; i < columnCount; i++) {
        weights.push(parseDataGridWeightToken(tokens[i], 1));
      }
      return weights;
    }
    const src = tokens.length ? tokens : ["3", "*"];
    const lab = parseDataGridWeightToken(src[0], 3);
    const date = src.length > 1 ? parseDataGridWeightToken(src[1], 1) : 1;
    const weights = [lab];
    for (let i = 1; i < columnCount; i++) weights.push(date);
    return weights;
  }

  function normalizeDataGridColumnTokens(columnWidths, columnCount) {
    const weights = resolveDataGridColumnWeights(columnWidths, columnCount);
    const src = columnWidths && columnWidths.length ? columnWidths : ["3", "*"];
    const out = [];
    for (let i = 0; i < columnCount; i++) {
      const raw = i < src.length ? src[i] : (i === 0 ? src[0] : (src.length > 1 ? src[1] : "*"));
      out.push(formatDataGridWeightToken(weights[i], raw));
    }
    return out;
  }

  function ensureDataGridColumnWidths(el, columnCount) {
    if (!columnCount || columnCount <= 0) return;
    el.chrome = el.chrome || {};
    el.chrome.columnWidths = normalizeDataGridColumnTokens(el.chrome.columnWidths, columnCount);
  }

  function writeDataGridWeightsToChrome(el, weights) {
    el.chrome = el.chrome || {};
    const prev = el.chrome.columnWidths || [];
    el.chrome.columnWidths = weights.map((w, i) => formatDataGridWeightToken(w, prev[i]));
  }

  const DATA_GRID_EMPTY_DATE_HEADER = "DATE";

  function normalizeDataGridHeaders(headers) {
    if (!headers || !headers.length) return [DATA_GRID_EMPTY_DATE_HEADER];
    const out = headers.map((h) => (h == null ? "" : String(h).trim()));
    if (!out[0] || out[0].toLowerCase() === "content") out[0] = DATA_GRID_EMPTY_DATE_HEADER;
    return out;
  }

  function resolveDataGridModel(el, data) {
    let headers = Array.isArray(el.columnHeaders) ? el.columnHeaders.slice() : [];
    if (!headers.length && el.columnHeadersBind) {
      const bound = readJsonPathRaw(data, el.columnHeadersBind);
      if (Array.isArray(bound)) {
        headers = bound.map((h) => (h == null ? "" : String(h)));
      }
    }
    const rawRows = readJsonPathRaw(data, el.bindRows);
    const rows = [];
    if (Array.isArray(rawRows)) {
      rawRows.forEach((item) => {
        if (Array.isArray(item)) {
          rows.push(item.map((cell) => (cell == null ? "" : String(cell))));
          return;
        }
        if (item != null && typeof item === "object") {
          rows.push(Object.values(item).map((cell) => (cell == null ? "" : String(cell))));
        }
      });
    }
    if (!headers.length && rows.length) {
      headers = rows[0].map((_, i) => (i === 0 ? DATA_GRID_EMPTY_DATE_HEADER : ""));
    }
    headers = normalizeDataGridHeaders(headers);
    return { headers, rows };
  }

  function borderOn(chrome) {
    const b = String((chrome && chrome.border) || "thin").toLowerCase();
    return b !== "none" && b !== "off" && b !== "false";
  }

  function segmentBorderOn(chrome) {
    const v = String((chrome && chrome.segmentBorder) || "").toLowerCase();
    return v === "thin" || v === "medium" || v === "true" || v === "1";
  }

  function lookupLayoutElement(id) {
    const els = (stateRef.draft && stateRef.draft.layout && stateRef.draft.layout.elements) || [];
    for (let i = 0; i < els.length; i++) {
      const el = els[i];
      if (el && el.id === id) return el;
      const kids = el && el.children;
      if (!Array.isArray(kids)) continue;
      for (let k = 0; k < kids.length; k++) {
        if (kids[k] && kids[k].id === id) return kids[k];
      }
    }
    return null;
  }

  function groupSplitMm(groupId) {
    if (!groupId) return 0;
    const group = lookupLayoutElement(groupId);
    return Number(group && group.chrome && group.chrome.splitAtMm) || 0;
  }

  function stripGroupChildSegmentBorders(flowElements) {
    const els = flowElements
      || (stateRef.draft && stateRef.draft.layout && stateRef.draft.layout.elements)
      || [];
    els.forEach((group) => {
      if (!group || group.type !== "group" || !(Number(group.chrome && group.chrome.splitAtMm) > 0))
        return;
      (group.children || []).forEach((child) => {
        if (child && child.chrome && child.chrome.segmentBorder)
          delete child.chrome.segmentBorder;
      });
    });
  }

  function applyGroupSplitGutter(root, groupId, scale) {
    const splitMm = groupSplitMm(groupId);
    if (!(splitMm > 0) || !root || !root.firstElementChild) return;
    root.classList.add("cfg-group-split-row");
    const first = root.firstElementChild;
    const px = (splitMm * scale).toFixed(2) + "px";
    first.style.flex = "0 0 " + px;
    first.style.width = px;
    first.style.maxWidth = px;
    first.style.minWidth = px;
  }

  function setGroupSplitAtMm(group, nextMm) {
    const w = Math.max(40, Number(group.box && group.box.wMm) || 102.5);
    const min = 8;
    const max = Math.max(min + 1, w - 20);
    const split = Math.round(Math.max(min, Math.min(max, Number(nextMm) || min)) * 10) / 10;
    group.chrome = group.chrome || {};
    group.chrome.splitAtMm = split;
    const flex = split / Math.max(8, w - split);
    (group.children || []).forEach((child) => {
      if (!child) return;
      if (child.segments && child.segments.length >= 2 && child.segments[0])
        child.segments[0].flex = flex;
      if (child.items && child.items.length >= 2 && child.items[0])
        child.items[0].flex = flex;
    });
    return split;
  }

  function renderCanvas() {
    const host = document.getElementById("designerCanvas");
    if (!host || !isStudioCanvas()) return;
    ensureElements();
    reflowElements();
    // a11y: keep keyboard focus on the canvas across the full re-render.
    const hadFocus = !!(document.activeElement && host.contains(document.activeElement));
    host.innerHTML = "";
    host.setAttribute("role", "listbox");
    host.setAttribute("aria-multiselectable", "true");
    host.setAttribute("aria-label", "Designer canvas — ลูกศรเลือก block, Shift+ลูกศรปรับขนาด, Alt+↑/↓ ย้าย, Delete ลบ, Esc ยกเลิก");

    if (isCSharpHemosheet()) {
      const note = document.createElement("div");
      note.className = "designer-csharp-note";
      note.style.cssText = "margin:24px;padding:16px 18px;border:1px dashed #b45309;background:#fffbeb;color:#78350f;border-radius:8px;font-size:13px;line-height:1.6;max-width:640px";
      note.innerHTML =
        "<strong>Hemodialysis Record — ฟอร์ม C#</strong><br>"
        + "variant นี้พิมพ์ด้วย C# composer (DefaultHemosheetForm / ThaiUr / Rama) ไม่ได้ใช้ designer element จึงไม่แสดง canvas ปลอม "
        + "ดูผลจริงที่ <em>PDF preview</em> · ถ้าต้องการจัดลำดับ / ซ่อน section ในดีไซเนอร์ ให้เปิด variant <code>default-designer</code>";
      host.appendChild(note);
      const banner = document.getElementById("designerOverflowBanner");
      if (banner) {
        banner.classList.add("hidden");
        banner.textContent = "";
      }
      return;
    }

    const m = pageMetrics();
    const { page, pageH, margins, contentW, scale, landscape, sheetW, gaps } = m;
    const flow = lastFlow || {
      pages: [[]],
      pageCount: 1,
      guideTop: margins.top,
      guideHeight: pageH - margins.top - margins.bottom,
      headerH: 0,
      superHeaderH: 0,
      footerH: 0,
      superFooterH: 0,
      contentFlowH: 0,
    };

    const banner = document.getElementById("designerOverflowBanner");
    if (banner) {
      if (flow.pageCount > 1) {
        banner.classList.remove("hidden");
        banner.textContent =
          "เนื้อหาเกิน 1 หน้า — แสดง " + flow.pageCount + " หน้าอัตโนมัติ (Header/Footer ซ้ำทุกหน้า · Content ไหลต่อ · Super อยู่นอกเส้น margin)";
      } else {
        banner.classList.add("hidden");
        banner.textContent = "";
      }
    }

    const stack = document.createElement("div");
    stack.className = "designer-sheet-stack";

    const lang = Object.keys(stateRef.draft.labels || {})[0] || "th";
    const labels = (stateRef.draft.labels && stateRef.draft.labels[lang]) || {};

    for (let p = 0; p < flow.pageCount; p++) {
      const sheet = document.createElement("div");
      sheet.className = "designer-sheet" + (landscape ? " landscape" : "") + (p > 0 ? " overflow-page" : "");
      sheet.style.width = sheetW + "px";
      sheet.style.height = pageH * scale + "px";
      if (String(page.border || "none").toLowerCase() === "thin")
        sheet.classList.add("has-page-border");

      const pageLabel = document.createElement("div");
      pageLabel.className = "designer-sheet-label";
      pageLabel.textContent = "หน้า " + (p + 1) + " / " + flow.pageCount;
      sheet.appendChild(pageLabel);

      const guideTop = flow.guideTop != null ? flow.guideTop : margins.top;
      const guideHeight = flow.guideHeight != null
        ? flow.guideHeight
        : Math.max(MIN_BLOCK_H, pageH - margins.top - margins.bottom);

      const guide = document.createElement("div");
      guide.className = "designer-margin-guide";
      guide.style.left = margins.left * scale + "px";
      guide.style.top = guideTop * scale + "px";
      guide.style.width = contentW * scale + "px";
      guide.style.height = guideHeight * scale + "px";
      sheet.appendChild(guide);

      if (String(page.contentBorder || "none").toLowerCase() === "thin" && flow.contentFlowH > 0) {
        const contentFrame = document.createElement("div");
        contentFrame.className = "designer-content-frame";
        contentFrame.style.left = margins.left * scale + "px";
        contentFrame.style.top = (guideTop + (flow.headerH || 0)) * scale + "px";
        contentFrame.style.width = contentW * scale + "px";
        contentFrame.style.height = flow.contentFlowH * scale + "px";
        sheet.appendChild(contentFrame);
      }

      // Inner band guides (inside margin box only — supers are outside)
      let bandY = 0;
      function addBandGuide(label, hMm, cls) {
        if (hMm <= 0) return;
        const g = document.createElement("div");
        g.className = "designer-band-guide " + (cls || "");
        g.style.left = margins.left * scale + "px";
        g.style.top = (guideTop + bandY) * scale + "px";
        g.style.width = contentW * scale + "px";
        g.style.height = Math.max(1, hMm * scale) + "px";
        g.textContent = label;
        sheet.appendChild(g);
        bandY += hMm;
      }
      if (flow.superHeaderH > 0) {
        const g = document.createElement("div");
        g.className = "designer-band-guide band-super";
        g.style.left = margins.left * scale + "px";
        g.style.top = (guideTop - flow.superHeaderH) * scale + "px";
        g.style.width = contentW * scale + "px";
        g.style.height = Math.max(1, flow.superHeaderH * scale) + "px";
        g.textContent = "super-header (นอก margin)";
        sheet.appendChild(g);
      }
      addBandGuide("header", flow.headerH || 0);
      addBandGuide("content", flow.contentFlowH || 0, "band-content band-guide-outline-only");
      addBandGuide("footer", flow.footerH || 0);
      if (flow.superFooterH > 0) {
        const g = document.createElement("div");
        g.className = "designer-band-guide band-super";
        g.style.left = margins.left * scale + "px";
        g.style.top = (guideTop + guideHeight) * scale + "px";
        g.style.width = contentW * scale + "px";
        g.style.height = Math.max(1, flow.superFooterH * scale) + "px";
        g.textContent = "super-footer (นอก margin)";
        sheet.appendChild(g);
      }

      if (p === 0) {
        const dropHint = document.createElement("div");
        dropHint.className = "designer-drop-hint hidden";
        dropHint.id = "designerDropHint";
        sheet.appendChild(dropHint);
      }

      sheet.addEventListener("click", () => {
        if (suppressClick) return;
        clearElementSelection();
        stateRef.selectedKey = null;
        renderInspector();
        document.querySelectorAll(".designer-element.selected").forEach((n) => n.classList.remove("selected"));
      });

      (flow.pages[p] || []).forEach((item, index) => {
        if (item.kind === "group-frame") {
          const frame = document.createElement("div");
          const printBorder = borderOn(item.el && item.el.chrome);
          frame.className =
            "designer-group-frame" +
            (printBorder ? " print-border" : "") +
            (isElementSelected(item.el.id) ? " selected" : "");
          frame.style.left = item.xMm * scale + "px";
          frame.style.top = item.yMm * scale + "px";
          frame.style.width = item.wMm * scale + "px";
          frame.style.height = item.hMm * scale + "px";
          frame.dataset.groupId = item.el.id;
          frame.dataset.elementId = item.el.id;
          const splitAtMm = Number(item.el.chrome && item.el.chrome.splitAtMm);
          frame.title = printBorder
            ? "Section frame (พิมพ์กรอบนอก) · " + (item.el.children || []).length + " items — คลิกเพื่อแก้ขอบ"
            : "Column stack · " + (item.el.children || []).length + " items — เปิดเส้นขอบที่ Inspector เพื่อพิมพ์กรอบนอก";
          frame.addEventListener("click", (e) => {
            e.stopPropagation();
            stateRef.selectedKey = null;
            setSingleSelection(item.el.id);
            renderAll();
          });
          sheet.appendChild(frame);
          if (splitAtMm > 0) {
            const splitLine = document.createElement("div");
            splitLine.className = "designer-group-split";
            splitLine.style.left = ((item.xMm + splitAtMm) * scale) + "px";
            splitLine.style.top = item.yMm * scale + "px";
            splitLine.style.height = item.hMm * scale + "px";
            splitLine.dataset.groupId = item.el.id;
            splitLine.title = "ลากเพื่อปรับความกว้างคอลัมน์วันที่ (" + splitAtMm + " mm)";
            splitLine.addEventListener("pointerdown", (e) => {
              e.preventDefault();
              e.stopPropagation();
              startGroupSplitDrag(e, item.el.id, m);
            });
            sheet.appendChild(splitLine);
          }
          return;
        }
        if (item.kind === "stack-split") {
          const split = document.createElement("div");
          split.className = "stack-split";
          split.style.left = item.xMm * scale + "px";
          split.style.top = (item.yMm * scale - 4) + "px";
          split.style.width = item.wMm * scale + "px";
          split.title = "ลากเพื่อปรับความสูงชิ้นบน/ล่าง";
          split.dataset.groupId = item.groupId;
          split.dataset.splitIndex = String(item.index);
          split.addEventListener("pointerdown", (e) => {
            e.preventDefault();
            e.stopPropagation();
            startStackSplitDrag(e, item.groupId, item.index, m);
          });
          sheet.appendChild(split);
          return;
        }

        const el = item.el;
        if (!el) return;
        const wrap = document.createElement("div");
        wrap.className = "designer-element" + (isElementSelected(el.id) ? " selected" : "");
        if (item.outsideMargin || resolveBand(el) === "super-header" || resolveBand(el) === "super-footer") {
          wrap.classList.add("outside-margin");
        }
        if (!borderOn(el.chrome)) wrap.classList.add("no-border");
        if (el.locked) wrap.classList.add("locked");
        // Page-absolute coordinates
        wrap.style.left = item.xMm * scale + "px";
        wrap.style.top = item.yMm * scale + "px";
        wrap.style.width = item.wMm * scale + "px";
        wrap.style.height = item.hMm * scale + "px";
        wrap.dataset.elementId = el.id;
        wrap.dataset.index = String(index);
        wrap.dataset.band = resolveBand(el);
        // a11y: each block is a selectable option; roving tabindex keeps one in the Tab order.
        wrap.setAttribute("role", "option");
        wrap.setAttribute("aria-selected", isElementSelected(el.id) ? "true" : "false");
        wrap.setAttribute("aria-label",
          el.type + " " + el.id + " · " + resolveBand(el)
          + " · " + (Number(el.box && el.box.wMm) || 0).toFixed(1) + "×" + (Number(el.box && el.box.hMm) || 0).toFixed(1) + " mm"
          + (el.locked ? " · locked" : ""));
        wrap.tabIndex = el.id === selectedElementId ? 0 : -1;
        wrap.addEventListener("keydown", (e) => {
          if ((e.key === "Enter" || e.key === " ") && e.target === wrap) {
            e.preventDefault();
            stateRef.selectedKey = null;
            if (e.shiftKey) toggleAdditiveSelection(el.id);
            else setSingleSelection(el.id);
            renderAll();
            focusSelectedOnCanvas();
          }
        });
        if (item.groupId) wrap.dataset.groupId = item.groupId;
        if (groupSplitMm(item.groupId) > 0) wrap.classList.add("in-column-split");

        wrap.addEventListener("click", (e) => {
          e.stopPropagation();
          // Selection handled in pointerdown (incl. Shift); avoid double-toggle.
        });

        wrap.addEventListener("pointerdown", (e) => {
          if (e.target.closest(".resize-handle") || e.target.closest(".col-resize") || e.target.closest(".el-toolbar") || e.target.closest(".stack-split"))
            return;
          if (e.button !== 0) return;
          e.preventDefault();
          e.stopPropagation();
          // pointerdown preventDefault skips the native focus — give keyboard focus to the block.
          if (wrap.focus) wrap.focus({ preventScroll: true });
          stateRef.selectedKey = null;
          if (e.shiftKey) {
            toggleAdditiveSelection(el.id);
            renderAll();
            return;
          }
          // Keep multi-selection if dragging one of the already-selected group.
          if (!(selectedElementIds.size > 1 && selectedElementIds.has(el.id))) {
            setSingleSelection(el.id);
            document.querySelectorAll(".designer-element").forEach((n) => {
              n.classList.toggle("selected", n.dataset.elementId === el.id);
            });
          } else {
            selectedElementId = el.id;
          }
          // Sync inspector immediately — startMoveDrag only re-renders after a real drag.
          renderInspector();
          renderLayers();
          if (el.locked) return; // Layers lock: select only, no drag
          startMoveDrag(e, el, wrap, sheet, m);
        });

        const toolbar = document.createElement("div");
        toolbar.className = "el-toolbar";
        toolbar.innerHTML =
          `<span class="el-tag">${escapeHtml(el.type)} · ${escapeHtml(resolveBand(el))}${item.groupId ? " · stack" : ""}</span>`;
        const delBtn = document.createElement("button");
        delBtn.type = "button";
        delBtn.className = "el-del";
        delBtn.title = "ลบ widget";
        delBtn.textContent = "×";
        delBtn.setAttribute("aria-label", "ลบ " + el.id);
        delBtn.tabIndex = -1;
        delBtn.addEventListener("pointerdown", (e) => e.stopPropagation());
        delBtn.addEventListener("click", (e) => {
          e.stopPropagation();
          deleteElement(el.id);
        });
        if (!el.locked) toolbar.appendChild(delBtn);
        else {
          const lockTag = document.createElement("span");
          lockTag.className = "el-lock";
          lockTag.textContent = "🔒";
          lockTag.title = "ล็อกอยู่ — ปลดที่ Layers";
          toolbar.appendChild(lockTag);
        }
        wrap.appendChild(toolbar);

        const body = document.createElement("div");
        body.className = "el-body";
        const collapsePx = borderCollapseMm(scale) * scale;
        if (gaps.below <= 0 && (Number(el.box.yMm) || 0) > 0.01) {
          body.style.marginTop = collapsePx.toFixed(2) + "px";
          body.style.height = "calc(100% - " + collapsePx.toFixed(2) + "px)";
        }
        if (gaps.beside <= 0 && String(el.place || "below").toLowerCase() === "beside") {
          body.style.marginLeft = collapsePx.toFixed(2) + "px";
          body.style.width = "calc(100% - " + collapsePx.toFixed(2) + "px)";
        }
        if (el.type === "config-table") {
          const catalogOrInline = resolveTablePreset(el);
          if (catalogOrInline) {
            const rowMode = String((catalogOrInline.rowMode
              || (el.tablePreset && el.tablePreset.rowMode)
              || "")).toLowerCase();
            if (rowMode === "matrix") {
              body.appendChild(renderChecklistGridHtml(el, sampleData, scale));
            } else if (global.TableLayoutEngine) {
              const preset = ensureWorkingPreset(el, catalogOrInline);
              const model = global.TableLayoutEngine.buildLayout(preset, el, labels, sampleData, item.hMm);
              body.appendChild(renderTableHtml(model, el, scale, item.hMm));
            } else {
              body.innerHTML = `<div class="ph-dense">config-table</div>`;
            }
          } else {
            body.innerHTML = `<div class="ph-dense">config-table</div>`;
          }
        } else if (el.type === "box-text") {
          body.appendChild(renderBoxTextHtml(el, sampleData, scale, item.groupId));
        } else if (el.type === "field-row") {
          body.appendChild(renderFieldRowHtml(el, sampleData, scale, item.groupId));
        } else if (el.type === "page-of") {
          body.appendChild(renderPageOfHtml(el, p + 1, flow.pageCount, scale));
        } else if (el.type === "header") {
          const catalogOrInline = resolveHeaderPreset(el);
          if (catalogOrInline && global.HeaderLayoutEngine) {
            const preset = ensureWorkingHeaderPreset(el, catalogOrInline);
            const titleFallback = (sampleData && sampleData.title) || "Header";
            const model = global.HeaderLayoutEngine.buildLayout(
              preset,
              sampleData,
              titleFallback,
              el.bottomMode);
            body.appendChild(renderHeaderHtml(model, el, scale));
          } else {
            const patient = sampleData && sampleData.header && sampleData.header.patient;
            const title = (sampleData && sampleData.title) || "Header";
            body.classList.add("designer-header-placeholder");
            body.innerHTML =
              `<div class="ph-title">${escapeHtml(title)}</div>` +
              `<div class="ph-meta">${escapeHtml((patient && patient.name) || "Patient")} · HN ${escapeHtml((patient && patient.hn) || "—")}</div>`;
          }
        } else if (el.type === "dense") {
          body.appendChild(renderDenseWidgetHtml(el, sampleData, scale, item.hMm, labels));
        } else if (el.type === "data-grid") {
          body.appendChild(renderDataGridHtml(el, sampleData, scale, item.hMm));
        } else if (el.type === "narrative") {
          body.appendChild(renderNarrativeHtml(el, sampleData, scale));
        } else {
          body.innerHTML = `<div class="ph-dense">${escapeHtml(el.type)}: ${escapeHtml(el.widget || el.id)}</div>`;
        }
        wrap.appendChild(body);

        (el.locked ? [] : ["e", "s", "se"]).forEach((dir) => {
          const h = document.createElement("div");
          h.className = "resize-handle rh-" + dir;
          h.setAttribute("aria-hidden", "true");
          h.dataset.dir = dir;
          h.addEventListener("pointerdown", (e) => {
            e.preventDefault();
            e.stopPropagation();
            startResizeDrag(e, el, dir, m);
          });
          wrap.appendChild(h);
        });

        sheet.appendChild(wrap);
      });

      if (pdfOverlay.on) attachPdfOverlay(sheet, p);
      stack.appendChild(sheet);
    }

    host.appendChild(stack);
    if (hadFocus) focusSelectedOnCanvas(host);
  }

  /** a11y: focus the selected block (or the canvas itself) without scrolling. */
  function focusSelectedOnCanvas(host) {
    const h = host || document.getElementById("designerCanvas");
    if (!h) return;
    const node = selectedElementId
      ? h.querySelector('.designer-element[data-element-id="' + selectedElementId + '"]')
      : null;
    (node || h).focus({ preventScroll: true });
  }

  // ── Phase 6: real-PDF overlay (POST /api/hprp/preview-image, one PNG per page) ──
  const pdfOverlay = { on: false, loading: false, pages: [], pageCount: 0, key: "", opacity: 0.5, error: "" };

  function overlayPackageBody() {
    // HEM-1074: overlay uses the detached preview copy (refreshPdfOverlay calls prepareForPreview first).
    return previewBody();
  }

  function overlayKey() {
    try {
      return JSON.stringify(overlayPackageBody()) + "|" + overlayScenario();
    } catch (_) {
      return "";
    }
  }

  function overlayScenario() {
    const sel = document.getElementById("designerSampleScenario");
    return sel ? sel.value : "";
  }

  function overlayHeaders() {
    const token = (elsRef && elsRef.token && elsRef.token.value.trim()) || "dev";
    const tenant = (elsRef && elsRef.tenant && elsRef.tenant.value.trim()) || "local";
    return { Authorization: "Bearer " + token, "Content-Type": "application/json", "X-Tenant-Code": tenant };
  }

  function attachPdfOverlay(sheet, pageIndex) {
    const src = pdfOverlay.pages[pageIndex];
    if (!src) return;
    const img = document.createElement("img");
    img.className = "pdf-overlay" + (pdfOverlay.key && pdfOverlay.key !== overlayKey() ? " stale" : "");
    img.src = src;
    img.alt = "";
    img.setAttribute("aria-hidden", "true");
    img.style.opacity = String(pdfOverlay.opacity);
    sheet.appendChild(img);
  }

  function updateOverlayControls() {
    const btn = document.getElementById("btnCanvasOverlay");
    const op = document.getElementById("canvasOverlayOpacity");
    const re = document.getElementById("btnCanvasOverlayRefresh");
    if (btn) {
      btn.setAttribute("aria-pressed", pdfOverlay.on ? "true" : "false");
      btn.classList.toggle("active", pdfOverlay.on);
      btn.textContent = pdfOverlay.loading ? "PDF overlay…" : "PDF overlay";
    }
    if (op) op.classList.toggle("hidden", !pdfOverlay.on);
    if (re) re.classList.toggle("hidden", !pdfOverlay.on);
  }

  async function fetchOverlayPage(page, body) {
    const res = await fetch("/api/hprp/preview-image?page=" + page + "&dpi=96", {
      method: "POST",
      headers: overlayHeaders(),
      body: JSON.stringify(body),
    });
    if (!res.ok) {
      let msg = res.statusText || ("HTTP " + res.status);
      try {
        const t = await res.text();
        const j = t ? JSON.parse(t) : null;
        msg = (j && (j.title || j.detail)) || t || msg;
      } catch (_) { /* keep msg */ }
      throw new Error(msg);
    }
    const count = Number(res.headers.get("X-Hprp-Page-Count") || 1) || 1;
    // Review fix 2: the overlay render reports the same warnings as the PDF preview (bind-missing, clamps).
    if (page === 1 && typeof window.showPdfClampWarnings === "function") window.showPdfClampWarnings(res);
    const blob = await res.blob();
    return { url: URL.createObjectURL(blob), count };
  }

  async function refreshPdfOverlay() {
    if (!stateRef || !stateRef.selected || pdfOverlay.loading) return;
    prepareForPreview();
    const body = {
      templateId: stateRef.selected.id,
      variant: stateRef.selected.variant || undefined,
      package: overlayPackageBody(),
    };
    const scenario = overlayScenario();
    if (scenario) body.sampleScenario = scenario;
    const key = overlayKey();
    pdfOverlay.loading = true;
    pdfOverlay.error = "";
    updateOverlayControls();
    try {
      const first = await fetchOverlayPage(1, body);
      const urls = [first.url];
      const want = Math.min(first.count, Math.max(1, (lastFlow && lastFlow.pageCount) || 1), 6);
      for (let pg = 2; pg <= want; pg++) urls.push((await fetchOverlayPage(pg, body)).url);
      pdfOverlay.pages.forEach((u) => { try { URL.revokeObjectURL(u); } catch (_) { /* ignore */ } });
      pdfOverlay.pages = urls;
      pdfOverlay.pageCount = first.count;
      pdfOverlay.key = key;
      if (setStatusRef) {
        setStatusRef("PDF overlay: " + first.count + " หน้า (ทับบน canvas — เส้นชมพู/เลื่อนไม่ตรง = canvas กับ PDF ต่างกัน)", "ok");
      }
    } catch (err) {
      pdfOverlay.error = err.message || String(err);
      pdfOverlay.on = false;
      if (setStatusRef) setStatusRef("PDF overlay ไม่ได้: " + pdfOverlay.error, "err");
    } finally {
      pdfOverlay.loading = false;
      updateOverlayControls();
      renderCanvas();
    }
  }

  function togglePdfOverlay(force) {
    pdfOverlay.on = typeof force === "boolean" ? force : !pdfOverlay.on;
    updateOverlayControls();
    if (pdfOverlay.on && (!pdfOverlay.pages.length || pdfOverlay.key !== overlayKey())) {
      return refreshPdfOverlay();
    }
    renderCanvas();
    return Promise.resolve();
  }

  /** Mirrors DataGridRows.IsSectionBand — known frequency titles only (1/3/6/12 month, Other). */
  const DATA_GRID_SECTION_TITLES = {
    "1 month": true,
    "3 month": true,
    "6 month": true,
    "1 year": true,
    other: true,
  };

  function isDataGridSectionBand(row) {
    if (!row || row.length < 2) return false;
    const title = String(row[0] || "").trim();
    if (!title || !DATA_GRID_SECTION_TITLES[title.toLowerCase()]) return false;
    for (let i = 1; i < row.length; i++) {
      if (row[i] != null && String(row[i]).trim() !== "") return false;
    }
    return true;
  }

  function renderDataGridHtml(el, data, scale, boxHeightMm) {
    const root = document.createElement("div");
    root.className = "cfg-table" + (borderOn(el.chrome) ? "" : " cfg-no-border");
    const fill = (el.chrome && el.chrome.headerFill) || "#c8b8e8";
    const headerFill = String(fill).indexOf("$") !== 0 ? fill : "#c8b8e8";
    const fs = (el.chrome && el.chrome.fontSize) || 7;
    root.style.fontSize = (fs * (scale / 2.5)).toFixed(1) + "px";
    root.style.height = "100%";

    const model = resolveDataGridModel(el, data);
    const headers = model.headers.length ? model.headers : [""];
    const rows = model.rows.length ? model.rows : [headers.map(() => "")];
    ensureDataGridColumnWidths(el, headers.length);
    const weights = resolveDataGridColumnWeights(el.chrome && el.chrome.columnWidths, headers.length);
    const sum = weights.reduce((a, b) => a + b, 0) || 1;
    const bodyRowCount = rows.length;
    const boxPx = Math.max(0, Number(boxHeightMm) || 0) * scale;
    const chromeRowMm = el.chrome && Number(el.chrome.rowHeightMm);
    let headerPx;
    let slotPx;
    if (chromeRowMm > 0 && chromeRowMm <= 200) {
      const fixedPx = Math.max(3, chromeRowMm * scale);
      headerPx = fixedPx;
      slotPx = fixedPx;
    } else {
      headerPx = Math.max(4, (boxPx / (bodyRowCount + 1)) || 4);
      slotPx = Math.max(3, headerPx);
      if (boxPx > 0) {
        headerPx = Math.max(4, boxPx / (bodyRowCount + 1));
        slotPx = headerPx;
      }
    }

    const table = document.createElement("table");
    table.className = "cfg-table-grid";
    table.style.height = boxPx > 0 ? boxPx.toFixed(2) + "px" : "100%";

    const colgroup = document.createElement("colgroup");
    weights.forEach((w) => {
      const col = document.createElement("col");
      col.style.width = ((w / sum) * 100).toFixed(3) + "%";
      colgroup.appendChild(col);
    });
    table.appendChild(colgroup);

    const thead = document.createElement("thead");
    thead.className = "dg-date-head";
    const hr = document.createElement("tr");
    hr.style.height = headerPx.toFixed(2) + "px";
    headers.forEach((h) => {
      const th = document.createElement("th");
      th.textContent = String(h || "").trim() ? String(h) : "\u00A0";
      th.style.height = headerPx.toFixed(2) + "px";
      th.style.background = headerFill;
      hr.appendChild(th);
    });
    thead.appendChild(hr);
    table.appendChild(thead);

    const tbody = document.createElement("tbody");
    const bandFill = headerFill;
    rows.forEach((row) => {
      const tr = document.createElement("tr");
      tr.style.height = slotPx.toFixed(2) + "px";
      if (isDataGridSectionBand(row)) {
        tr.className = "dg-section-band";
        const td = document.createElement("td");
        td.colSpan = headers.length;
        td.textContent = String(row[0]).trim();
        if (bandFill) td.style.background = bandFill;
        tr.appendChild(td);
      } else {
        headers.forEach((_, i) => {
          const td = document.createElement("td");
          td.textContent = (row[i] != null && String(row[i]).trim() !== "") ? String(row[i]) : "\u00A0";
          tr.appendChild(td);
        });
      }
      tbody.appendChild(tr);
    });
    table.appendChild(tbody);
    root.appendChild(table);
    attachDataGridColumnResizers(root, table, el, weights.slice());
    return root;
  }

  function attachDataGridColumnResizers(root, table, el, headerWeights) {
    requestAnimationFrame(() => {
      const ths = table.querySelectorAll("thead th");
      if (ths.length < 2) return;
      const overlay = document.createElement("div");
      overlay.className = "col-resize-layer";
      root.appendChild(overlay);
      const rootRect = root.getBoundingClientRect();
      ths.forEach((th, hi) => {
        if (hi >= ths.length - 1) return;
        const rect = th.getBoundingClientRect();
        const handle = document.createElement("div");
        handle.className = "col-resize";
        handle.style.left = (rect.right - rootRect.left - 3) + "px";
        handle.title = "ลากปรับความกว้างคอลัมน์ data-grid (ส่งผลต่อ PDF)";
        handle.addEventListener("pointerdown", (e) => {
          e.preventDefault();
          e.stopPropagation();
          startDataGridColumnResize(e, el, hi, headerWeights.slice(), table, handle, root);
        });
        overlay.appendChild(handle);
      });
    });
  }

  function startDataGridColumnResize(e, el, headerIndex, headerWeights, table, handle, root) {
    if (canvasTools) canvasTools.pushHistory();
    const startX = e.clientX;
    const leftW = headerWeights[headerIndex];
    const rightW = headerWeights[headerIndex + 1];
    const pair = leftW + rightW;
    const metrics = pageMetrics();

    function applyColgroup() {
      const sum = headerWeights.reduce((a, b) => a + b, 0) || 1;
      const cols = table.querySelectorAll("colgroup col");
      headerWeights.forEach((w, i) => {
        if (cols[i]) cols[i].style.width = ((w / sum) * 100).toFixed(3) + "%";
      });
    }

    function onMove(ev) {
      const dxMm = (ev.clientX - startX) / metrics.scale;
      const total = headerWeights.reduce((a, b) => a + b, 0);
      const dWeight = (dxMm / Math.max(1, el.box.wMm)) * total;
      let newLeft = Math.max(MIN_COL_WEIGHT, leftW + dWeight);
      let newRight = Math.max(MIN_COL_WEIGHT, pair - newLeft);
      headerWeights[headerIndex] = newLeft;
      headerWeights[headerIndex + 1] = newRight;
      writeDataGridWeightsToChrome(el, headerWeights);
      applyColgroup();
      const ths = table.querySelectorAll("thead th");
      const th = ths[headerIndex];
      if (th && handle && root) {
        const rootRect = root.getBoundingClientRect();
        const rect = th.getBoundingClientRect();
        handle.style.left = (rect.right - rootRect.left - 3) + "px";
      }
    }
    function onUp() {
      document.removeEventListener("pointermove", onMove);
      document.removeEventListener("pointerup", onUp);
      suppressClick = true;
      setTimeout(() => { suppressClick = false; }, 0);
      renderAll();
      if (setStatusRef) setStatusRef("data-grid columnWidths อัปเดต — Download PDF จะใช้ชุดนี้", "ok");
    }
    document.addEventListener("pointermove", onMove);
    document.addEventListener("pointerup", onUp);
  }

  /**
   * HTML table that mirrors ConfigurableTableComposer (QuestPDF):
   * - Header: DATE (month+day width) | data columns
   * - Body: month rowspan | day | data columns
   * - Row heights locked to layout engine mm (parity with Download PDF)
   */
  function renderTableHtml(model, el, scale, boxHeightMm) {
    const root = document.createElement("div");
    root.className = "cfg-table" + (borderOn(el.chrome) ? "" : " cfg-no-border");
    const p = model.preset;
    const isGrouped = String(p.rowMode || "").toLowerCase() !== "freedom";
    const monthW = Number((p.dateColumns && p.dateColumns.monthWeight) || 0.45);
    const dayW = Number((p.dateColumns && p.dateColumns.dayWeight) || 0);
    const dayWSafe = dayW > 0 ? dayW : 1.35;
    const cols = p.columns || [];
    const colWeights = cols.map((c) => Math.max(0.1, Number(c.weight) || 1));

    // Visual header weights match PDF RelativeItem list: [month+day, ...cols]
    const headerWeights = isGrouped
      ? [monthW + dayWSafe].concat(colWeights)
      : colWeights.slice();
    const sum = headerWeights.reduce((a, b) => a + b, 0) || 1;

    const bodyRowCount = Math.max(1, (model.rows && model.rows.length) || 1);
    const boxPx = Math.max(0, Number(boxHeightMm) || 0) * scale;
    let headerPx = Math.max(4, model.headerHeightMm * scale);
    let slotPx = Math.max(3, model.slotHeightMm * scale);
    let tablePx = headerPx + slotPx * bodyRowCount;
    // Stretch rows to fill box so bottom border meets the block edge (no corner gap).
    if (boxPx > tablePx + 0.5) {
      tablePx = boxPx;
      slotPx = Math.max(3, (boxPx - headerPx) / bodyRowCount);
    }
    const nbsp = "\u00A0";

    const table = document.createElement("table");
    table.className = "cfg-table-grid";
    table.style.height = tablePx.toFixed(2) + "px";
    table.style.maxHeight = tablePx.toFixed(2) + "px";
    root.style.height = "100%";

    const colgroup = document.createElement("colgroup");
    if (isGrouped) {
      const bodySum = monthW + dayWSafe + colWeights.reduce((a, b) => a + b, 0);
      [monthW, dayWSafe].concat(colWeights).forEach((w) => {
        const col = document.createElement("col");
        col.style.width = ((w / (bodySum || 1)) * 100).toFixed(3) + "%";
        colgroup.appendChild(col);
      });
    } else {
      colWeights.forEach((w) => {
        const col = document.createElement("col");
        col.style.width = ((w / sum) * 100).toFixed(3) + "%";
        colgroup.appendChild(col);
      });
    }
    table.appendChild(colgroup);

    const thead = document.createElement("thead");
    const hr = document.createElement("tr");
    hr.style.height = headerPx.toFixed(2) + "px";
    if (isGrouped) {
      const thDate = document.createElement("th");
      thDate.colSpan = 2;
      thDate.textContent = model.headerLabels[0] || "วัน/เดือน/ปี";
      thDate.style.height = headerPx.toFixed(2) + "px";
      hr.appendChild(thDate);
      cols.forEach((c, i) => {
        const th = document.createElement("th");
        th.textContent = model.headerLabels[i + 1] || c.title || c.id;
        th.style.height = headerPx.toFixed(2) + "px";
        hr.appendChild(th);
      });
    } else {
      cols.forEach((c, i) => {
        const th = document.createElement("th");
        th.textContent = model.headerLabels[i] || c.title || c.id;
        th.style.height = headerPx.toFixed(2) + "px";
        hr.appendChild(th);
      });
    }
    thead.appendChild(hr);
    table.appendChild(thead);

    const tbody = document.createElement("tbody");
    if (!isGrouped) {
      model.rows.forEach((row, rowIndex) => {
        const tr = document.createElement("tr");
        tr.style.height = slotPx.toFixed(2) + "px";
        cols.forEach((colDef, ci) => {
          const cell = (row.cells && row.cells[ci]) || { text: " " };
          const td = document.createElement("td");
          const kind = String((colDef && colDef.cellKind) || "text").toLowerCase();
          if (kind === "soap-progress") {
            td.className = "soap-progress-cell";
            td.appendChild(buildSoapProgressSchematic(
              sampleData,
              row.slotIndex != null ? row.slotIndex : rowIndex,
              slotPx,
              el));
          } else {
            td.textContent = cellText(cell.text, nbsp);
            if (cell.historical) td.className = "historical";
            if (cell.center || (colDef && colDef.center)) td.classList.add("center");
          }
          tr.appendChild(td);
        });
        tbody.appendChild(tr);
      });
    } else {
      let g = -1;
      model.rows.forEach((row) => {
        const tr = document.createElement("tr");
        tr.style.height = slotPx.toFixed(2) + "px";
        if (row.groupIndex !== g) {
          g = row.groupIndex;
          if (row.slotIndex === 0) {
            const tdMonth = document.createElement("td");
            tdMonth.rowSpan = Math.max(1, p.slotsPerGroup);
            tdMonth.className = "month-cell";
            tdMonth.textContent = cellText(row.groupLabel, nbsp);
            tr.appendChild(tdMonth);
          }
        }
        row.cells.forEach((cell, ci) => {
          const td = document.createElement("td");
          td.textContent = cellText(cell.text, nbsp);
          if (cell.historical) td.className = "historical";
          if (cell.center || ci === 0) td.classList.add("center");
          tr.appendChild(td);
        });
        tbody.appendChild(tr);
      });
    }
    table.appendChild(tbody);
    root.appendChild(table);

    attachColumnResizers(root, table, el, p, headerWeights, isGrouped, monthW, dayWSafe);
    if (cols.some((c) => String((c && c.cellKind) || "").toLowerCase() === "soap-progress")) {
      attachSoapBandSplitters(root, el);
    }
    return root;
  }

  function mergeTableChrome(el) {
    const preset = resolveTablePreset(el) || {};
    return Object.assign({}, preset.chrome || {}, (el && el.chrome) || {});
  }

  function buildSoapProgressSchematic(data, sessionIndex, slotPx, el) {
    const wrap = document.createElement("div");
    wrap.className = "soap-progress-schematic";
    wrap.style.height = "100%";
    const chrome = mergeTableChrome(el);
    const bands = soapBandWeights(chrome);
    const bandSum = bands.reduce((a, b) => a + b, 0) || 1;
    const sessions = (data && Array.isArray(data.sessions) ? data.sessions : []);
    const session = sessions[sessionIndex] || null;
    const bandDefs = [
      { letter: "S", text: session && session.subjective },
      { letter: "O", text: formatSoapObjective(session) },
      { letter: "A", text: session && session.assessment },
      { letter: "P", text: session && session.plan },
    ];
    wrap.style.display = "grid";
    wrap.style.gridTemplateRows = bands.map((b) => (b / bandSum).toFixed(4) + "fr").join(" ");
    bandDefs.forEach((b, bi) => {
      const band = document.createElement("div");
      band.className = "dense-soap-band";
      band.dataset.bandIndex = String(bi);
      band.innerHTML = `<span class="dense-soap-letter">${escapeHtml(b.letter)}</span>` +
        `<span class="dense-soap-text">${escapeHtml(b.text || "")}</span>`;
      wrap.appendChild(band);
    });
    void slotPx;
    return wrap;
  }

  /** Drag horizontal splitters inside soap-progress cells to edit chrome.bandWeights. */
  function attachSoapBandSplitters(root, el) {
    requestAnimationFrame(() => {
      const firstSchematic = root.querySelector(".soap-progress-schematic");
      if (!firstSchematic) return;
      const bands = firstSchematic.querySelectorAll(".dense-soap-band");
      if (bands.length < 2) return;
      const overlay = document.createElement("div");
      overlay.className = "soap-band-resize-layer";
      root.appendChild(overlay);
      const rootRect = root.getBoundingClientRect();
      const cellRect = firstSchematic.getBoundingClientRect();
      for (let i = 0; i < bands.length - 1; i++) {
        const rect = bands[i].getBoundingClientRect();
        const handle = document.createElement("div");
        handle.className = "soap-band-resize";
        handle.style.left = (cellRect.left - rootRect.left) + "px";
        handle.style.width = cellRect.width + "px";
        handle.style.top = (rect.bottom - rootRect.top - 3) + "px";
        handle.title = "ลากปรับสัดส่วนแถบ S/O/A/P (bandWeights)";
        handle.dataset.splitIndex = String(i);
        handle.addEventListener("pointerdown", (e) => {
          e.preventDefault();
          e.stopPropagation();
          startSoapBandResize(e, el, i, root);
        });
        overlay.appendChild(handle);
      }
    });
  }

  function startSoapBandResize(e, el, splitIndex, root) {
    if (canvasTools) canvasTools.pushHistory();
    el.chrome = mergeTableChrome(el);
    const weights = soapBandWeights(el.chrome).slice();
    const startY = e.clientY;
    const above = weights[splitIndex];
    const below = weights[splitIndex + 1];
    const pair = above + below;
    const cell = root.querySelector(".soap-progress-schematic");
    const cellH = cell ? cell.getBoundingClientRect().height : 100;

    function onMove(ev) {
      const dy = ev.clientY - startY;
      const dW = (dy / Math.max(1, cellH)) * pair;
      const newAbove = Math.max(0.2, above + dW);
      const newBelow = Math.max(0.2, pair - newAbove);
      weights[splitIndex] = newAbove;
      weights[splitIndex + 1] = newBelow;
      el.chrome.bandWeights = weights.map((w) => Math.round(w * 100) / 100);
      const working = el.tablePreset;
      if (working) {
        working.chrome = working.chrome || {};
        working.chrome.bandWeights = el.chrome.bandWeights.slice();
      }
      // Live update grid rows on all schematics
      const sum = weights.reduce((a, b) => a + b, 0) || 1;
      root.querySelectorAll(".soap-progress-schematic").forEach((sch) => {
        sch.style.gridTemplateRows = weights.map((b) => (b / sum).toFixed(4) + "fr").join(" ");
      });
    }
    function onUp() {
      document.removeEventListener("pointermove", onMove);
      document.removeEventListener("pointerup", onUp);
      renderAll();
    }
    document.addEventListener("pointermove", onMove);
    document.addEventListener("pointerup", onUp);
  }

  function cellText(text, nbsp) {
    if (text == null || text === "" || text === " ") return nbsp;
    return String(text);
  }

  function applyColgroupWidths(table, working, isGrouped) {
    const colgroup = table.querySelector("colgroup");
    if (!colgroup) return;
    const monthW = Number((working.dateColumns && working.dateColumns.monthWeight) || 0.45);
    const dayW = Number((working.dateColumns && working.dateColumns.dayWeight) || 1.35);
    const colWeights = (working.columns || []).map((c) => Math.max(0.1, Number(c.weight) || 1));
    const widths = isGrouped
      ? [monthW, dayW].concat(colWeights)
      : colWeights.slice();
    const total = widths.reduce((a, b) => a + b, 0) || 1;
    const cols = colgroup.querySelectorAll("col");
    widths.forEach((w, i) => {
      if (cols[i]) cols[i].style.width = ((w / total) * 100).toFixed(3) + "%";
    });
  }

  function attachColumnResizers(root, table, el, preset, headerWeights, isGrouped, monthW, dayW) {
    const working = ensureWorkingPreset(el, preset);

    requestAnimationFrame(() => {
      const ths = table.querySelectorAll("thead th");
      if (!ths.length) return;
      const overlay = document.createElement("div");
      overlay.className = "col-resize-layer";
      root.appendChild(overlay);
      const rootRect = root.getBoundingClientRect();
      ths.forEach((th, hi) => {
        if (hi >= ths.length - 1) return;
        const rect = th.getBoundingClientRect();
        const handle = document.createElement("div");
        handle.className = "col-resize";
        handle.style.left = (rect.right - rootRect.left - 3) + "px";
        handle.title = "ลากปรับความกว้างคอลัมน์ (ส่งผลต่อ PDF)";
        handle.addEventListener("pointerdown", (e) => {
          e.preventDefault();
          e.stopPropagation();
          startColumnResize(e, el, working, hi, headerWeights.slice(), isGrouped, monthW, dayW, table, handle, root);
        });
        overlay.appendChild(handle);
      });
    });
  }

  function startColumnResize(e, el, working, headerIndex, headerWeights, isGrouped, monthW, dayW, table, handle, root) {
    if (canvasTools) canvasTools.pushHistory();
    const startX = e.clientX;
    const leftW = headerWeights[headerIndex];
    const rightW = headerWeights[headerIndex + 1];
    const pair = leftW + rightW;
    const metrics = pageMetrics();
    const dateRatioMonth = (monthW + dayW) > 0 ? monthW / (monthW + dayW) : 0.25;

    function onMove(ev) {
      const dxMm = (ev.clientX - startX) / metrics.scale;
      const total = headerWeights.reduce((a, b) => a + b, 0);
      const dWeight = (dxMm / Math.max(1, el.box.wMm)) * total;
      let newLeft = Math.max(MIN_COL_WEIGHT, leftW + dWeight);
      let newRight = Math.max(MIN_COL_WEIGHT, pair - newLeft);
      headerWeights[headerIndex] = newLeft;
      headerWeights[headerIndex + 1] = newRight;
      applyHeaderWeightsToPreset(working, headerWeights, isGrouped, dateRatioMonth);
      commitWorking(el, working);
      applyColgroupWidths(table, working, isGrouped);
      // Move handle with divider (approx from header cell)
      const ths = table.querySelectorAll("thead th");
      const th = ths[headerIndex];
      if (th && handle && root) {
        const rootRect = root.getBoundingClientRect();
        const rect = th.getBoundingClientRect();
        handle.style.left = (rect.right - rootRect.left - 3) + "px";
      }
    }
    function onUp() {
      document.removeEventListener("pointermove", onMove);
      document.removeEventListener("pointerup", onUp);
      suppressClick = true;
      setTimeout(() => { suppressClick = false; }, 0);
      renderAll();
      if (setStatusRef) setStatusRef("คอลัมน์อัปเดต — Download PDF จะใช้ความกว้างชุดนี้", "ok");
    }
    document.addEventListener("pointermove", onMove);
    document.addEventListener("pointerup", onUp);
  }

  /** headerWeights: grouped = [month+day, ...cols]; freedom = [...cols] */
  function applyHeaderWeightsToPreset(working, headerWeights, isGrouped, dateRatioMonth) {
    if (isGrouped) {
      const dateTotal = headerWeights[0];
      working.dateColumns = working.dateColumns || {};
      working.dateColumns.monthWeight = Math.max(MIN_COL_WEIGHT, dateTotal * dateRatioMonth);
      working.dateColumns.dayWeight = Math.max(MIN_COL_WEIGHT, dateTotal * (1 - dateRatioMonth));
      (working.columns || []).forEach((c, i) => {
        c.weight = headerWeights[i + 1] || c.weight || 1;
      });
    } else {
      (working.columns || []).forEach((c, i) => {
        c.weight = headerWeights[i] || c.weight || 1;
      });
    }
  }

  function applyWeightsToPreset(working, weights, isGrouped, dataOffset) {
    // kept for compatibility; prefer applyHeaderWeightsToPreset
    if (isGrouped) {
      working.dateColumns = working.dateColumns || {};
      working.dateColumns.monthWeight = weights[0];
      working.dateColumns.dayWeight = weights[1];
    }
    (working.columns || []).forEach((c, i) => {
      c.weight = weights[dataOffset + i] || c.weight || 1;
    });
  }

  function nbspOr(text) {
    if (text == null || text === "") return "\u00A0";
    return String(text);
  }

  function renderDenseWidgetHtml(el, data, scale, boxHeightMm, packLabels) {
    const widget = String(el.widget || "").toLowerCase();
    if (widget === "clinical.soap-table")
      return renderSoapTableHtml(el, data, scale, boxHeightMm, packLabels);
    if (widget === "clinical.checklist-patient")
      return renderChecklistPatientHtml(data, scale);
    if (widget === "clinical.checklist-grid")
      return renderChecklistGridHtml(el, data, scale);
    if (widget === "clinical.checklist-text-notes")
      return renderChecklistTextNotesHtml(data, scale);
    if (widget === "clinical.consent-narrative")
      return renderConsentDenseHtml(el, data, scale);
    if (widget === "clinical.prescription-columns")
      return renderPrescriptionColumnsHtml(el, data, scale, packLabels);

    if (widget.indexOf("hemosheet-default.") === 0 || widget.indexOf("hemosheet-thaiur.") === 0
      || widget.indexOf("hemosheet-rama.") === 0)
      return renderHemosheetSectionBlockHtml(el, widget, boxHeightMm);

    const root = document.createElement("div");
    root.className = "ph-dense";
    root.textContent = "dense: " + (el.widget || el.id);
    return root;
  }

  /** Phase 5 (S9): clinical-03 default-designer / thaiur-designer / rama-designer sections — labeled blocks at the printed height. */
  const HEMOSHEET_SECTION_LABELS = {
    "hemosheet-default.header": "Header — โลโก้ · ชื่อรายงาน · ข้อมูลผู้ป่วย",
    "hemosheet-default.top-band": "Assessment · Volume · Hemodialysis Prescription · Anticoagulant",
    "hemosheet-default.dialysis": "Dialysis table — Time / BP / MAP / Pulse / … (แถวขยายตามพื้นที่ที่เหลือ)",
    "hemosheet-default.vitals": "Pre / Post vital signs",
    "hemosheet-default.fluid-summary": "Fluid summary — NSS · Glucose · Extra fluid · UF",
    "hemosheet-default.footer": "Complication · Nursing · Health education · Medication · Nurse notes",
    "hemosheet-thaiur.header": "Header (ThaiUR) — ชื่อรายงาน · ข้อมูลผู้ป่วย",
    "hemosheet-thaiur.top-band": "Pre-dialysis · Assessment · Prescription (ThaiUR)",
    "hemosheet-thaiur.nursing-plan": "Nursing diagnosis / intervention / evaluation",
    "hemosheet-thaiur.dialysis": "Dialysis table — เวลา / BP / MAP / … (แถวขยายตามพื้นที่ที่เหลือ)",
    "hemosheet-thaiur.footer": "Fluid summary · Checks · Nephrologist · Nurse notes · Post vital",
    // HEM-1074 Rama variant (rama-designer): Rama block-planner sections.
    "hemosheet-rama.page-header": "Header (RAMA) — โลโก้ · ชื่อรายงาน (ซ้ำทุกหน้า)",
    "hemosheet-rama.sub-header-bar": "Diagnosis · Allergy (เมื่อมีข้อมูล)",
    "hemosheet-rama.patient": "ข้อมูลผู้ป่วย",
    "hemosheet-rama.session-meta": "Session — วันที่ · รอบ · เครื่อง",
    "hemosheet-rama.predialysis": "Pre-dialysis · Prescription",
    "hemosheet-rama.vascular-access": "Vascular access — AV fistula / Perm cath",
    "hemosheet-rama.assessment-pre-re": "Assessment (pre / re)",
    "hemosheet-rama.assessment-post": "Assessment (post)",
    "hemosheet-rama.nursing-care-plan": "Nursing care plan",
    "hemosheet-rama.assessment-other": "Assessment (other)",
    "hemosheet-rama.labs": "Lab",
    "hemosheet-rama.dialysis-records": "Dialysis table — เวลา / BP / HR / … (columnHeaders = column keys)",
    "hemosheet-rama.uf-summary": "UF summary",
    "hemosheet-rama.nurse-records": "Nurse records",
    "hemosheet-rama.doctor-records": "Doctor records",
    "hemosheet-rama.medicine-records": "Medicine records",
    "hemosheet-rama.progress-notes": "Progress note",
    "hemosheet-rama.footer-checklists": "Post / medication checklists",
    "hemosheet-rama.pre-post-hd-notes": "Pre / Post HD notes",
    "hemosheet-rama.post-vitals": "Post vital signs",
    "hemosheet-rama.avf-assessment": "AVF assessment",
    "hemosheet-rama.consent": "Consent — ลายเซ็นผู้ป่วย / แพทย์ (RAMA)",
    "hemosheet-rama.page-footer": "Footer (RAMA) — ซ้ำทุกหน้า",
  };

  function renderHemosheetSectionBlockHtml(el, widget, boxHeightMm) {
    const root = document.createElement("div");
    root.className = "ph-dense ph-hemosheet-section";
    root.style.cssText = "height:100%;display:flex;flex-direction:column;justify-content:center;gap:2px;padding:4px 8px;background:repeating-linear-gradient(135deg,#f8fafc,#f8fafc 8px,#eef2f7 8px,#eef2f7 16px);color:#334155;font-size:11px";
    const title = document.createElement("div");
    title.style.fontWeight = "600";
    title.textContent = HEMOSHEET_SECTION_LABELS[widget] || widget;
    const meta = document.createElement("div");
    meta.style.opacity = "0.75";
    meta.textContent = "C# section · " + widget + " · ~" + Number(boxHeightMm || 0).toFixed(1) + " mm (ความสูงจริงตาม PDF preview)";
    root.appendChild(title);
    root.appendChild(meta);
    return root;
  }

  function prescriptionLabel(packLabels, key, fallback) {
    if (packLabels && packLabels[key]) return String(packLabels[key]);
    return fallback;
  }

  function prescriptionLineText(field) {
    const label = String((field && field.label) || "").trim();
    const value = String((field && field.value) || "").trim();
    if (!label) return value;
    if (!value) return label;
    return label + " " + value;
  }

  function renderPrescriptionColumn(opts) {
    const col = document.createElement("div");
    col.className = "dense-prescription-col";
    const head = document.createElement("div");
    head.className = "dense-prescription-head";
    head.style.background = opts.headerFill;
    head.style.minHeight = opts.headerPx.toFixed(1) + "px";
    const dateHead = document.createElement("div");
    dateHead.className = "dense-prescription-date";
    dateHead.textContent = opts.dateTitle;
    const titleHead = document.createElement("div");
    titleHead.className = "dense-prescription-title";
    titleHead.textContent = opts.title;
    head.appendChild(dateHead);
    head.appendChild(titleHead);
    col.appendChild(head);

    const body = document.createElement("div");
    body.className = "dense-prescription-body";
    const dateCell = document.createElement("div");
    dateCell.className = "dense-prescription-date dense-prescription-date-body";
    dateCell.textContent = opts.dateLabel || "";
    const linesWrap = document.createElement("div");
    linesWrap.className = "dense-prescription-lines";
    const lines = opts.lines.slice();
    const minLines = Math.max(lines.length, 18);
    while (lines.length < minLines) lines.push({ text: "", kind: "blank", indent: 0 });
    lines.forEach((line) => {
      const row = document.createElement("div");
      row.className = "dense-prescription-line" + (line.kind === "section" ? " section" : "");
      if (line.indent) row.style.paddingLeft = (3 + line.indent * 8) + "px";
      row.textContent = line.kind === "check" ? ("☐  " + line.text) : (line.text || "\u00A0");
      linesWrap.appendChild(row);
    });
    body.appendChild(dateCell);
    body.appendChild(linesWrap);
    col.appendChild(body);

    const sig = document.createElement("div");
    sig.className = "dense-prescription-sig";
    const namedTpl = opts.namedSignature || "(นพ/พญ. {0})";
    const blankTpl = opts.blankSignature || "(นพ/พญ. ........................................)";
    sig.appendChild(document.createTextNode(
      opts.doctorName ? namedTpl.replace("{0}", opts.doctorName) : blankTpl));
    if (opts.doctorUpdated) {
      sig.appendChild(document.createElement("br"));
      sig.appendChild(document.createTextNode(opts.doctorUpdated));
    }
    col.appendChild(sig);
    return col;
  }

  function renderPrescriptionColumnsHtml(el, data, scale, packLabels) {
    const root = document.createElement("div");
    root.className = "dense-prescription";
    const chrome = el.chrome || {};
    const fillRaw = chrome.headerFill || "#c8b8e8";
    const headerFill = String(fillRaw).indexOf("$") !== 0 ? fillRaw : "#c8b8e8";
    const headerPx = Math.max(14, (Number(chrome.headerHeightMm) || 8) * (scale || 2.5));
    const fontPx = Math.max(7, (Number(chrome.fontSize) || 7.5) * (scale / 2.5));
    root.style.fontSize = fontPx.toFixed(1) + "px";

    const fields = (data && Array.isArray(data.dialysisFields)) ? data.dialysisFields : [];
    const leftLines = fields
      .map((f) => ({
        text: prescriptionLineText(f),
        kind: "text",
        indent: Math.max(0, Number(f && f.indent) || 0),
      }))
      .filter((l) => l.text);

    const med = (data && Array.isArray(data.medicinePrescriptionLines))
      ? data.medicinePrescriptionLines.filter((s) => String(s || "").trim())
      : [];
    const hist = (data && Array.isArray(data.medHistoryLines))
      ? data.medHistoryLines.filter((s) => String(s || "").trim())
      : [];
    const rightLines = [];
    if (med.length) {
      rightLines.push({
        text: prescriptionLabel(packLabels, "sectionMedPresc", "Medication"),
        kind: "section",
        indent: 0,
      });
      med.forEach((s) => rightLines.push({ text: String(s).trim(), kind: "check", indent: 0 }));
    }
    if (hist.length) {
      if (rightLines.length) rightLines.push({ text: "", kind: "blank", indent: 0 });
      rightLines.push({
        text: prescriptionLabel(packLabels, "sectionMedHist", "Medication History"),
        kind: "section",
        indent: 0,
      });
      hist.forEach((s) => rightLines.push({ text: String(s).trim(), kind: "text", indent: 0 }));
    }

    const shared = {
      headerFill: headerFill,
      headerPx: headerPx,
      dateTitle: prescriptionLabel(packLabels, "colDateTime", "Date / Time"),
      dateLabel: (data && data.orderDate) || "",
      doctorName: data && data.isSigned ? (data.doctorName || "") : "",
      doctorUpdated: data && data.isSigned ? (data.doctorUpdated || "") : "",
      namedSignature: prescriptionLabel(packLabels, "doctorSignatureNamed", "(นพ/พญ. {0})"),
      blankSignature: prescriptionLabel(packLabels, "doctorSignatureBlank", "(นพ/พญ. ........................................)"),
    };
    root.appendChild(renderPrescriptionColumn(Object.assign({}, shared, {
      title: prescriptionLabel(packLabels, "colPrescription", "Prescription / Review of Treatment"),
      lines: leftLines,
    })));
    root.appendChild(renderPrescriptionColumn(Object.assign({}, shared, {
      title: prescriptionLabel(packLabels, "colPhysiciansOrder", "Physicians Order"),
      lines: rightLines,
    })));
    return root;
  }

  function renderConsentDenseHtml(el, data, scale) {
    const mode = String((el.chrome && el.chrome.contentMode) || "full").toLowerCase();
    const root = document.createElement("div");
    root.className = "narrative-block narrative-no-border consent-dense-mock";
    root.style.fontSize = Math.max(8, 10 * (scale / 2.5)).toFixed(1) + "px";
    const title = (data && data.title) || "Consent";
    if (mode === "closing") {
      root.innerHTML =
        `<div class="narrative-p muted">ลายเซ็น 2×2 · ผู้ป่วย|แพทย์ / พยาน|พยาบาล (C#)</div>` +
        `<div class="narrative-p muted">หมายเหตุอายุเอกสาร 6 เดือน</div>`;
      return root;
    }
    if (mode === "intro") {
      root.innerHTML =
        `<div class="narrative-p">ข้าพเจ้า นาย/นาง/นางสาว … (fill-in C#)</div>` +
        `<div class="narrative-p muted">intro · contentMode=intro · ไม่ซ้ำชื่อเอกสาร</div>`;
      return root;
    }
    root.innerHTML =
      `<div class="narrative-p role-title">${escapeHtml(title)}</div>` +
      `<div class="narrative-p">intro + body + signatures (full)</div>` +
      `<div class="narrative-p muted">ใช้ narrative element สำหรับย่อหน้า body</div>`;
    return root;
  }

  /** Studio prefers pack paragraphs so Word-lite edits show; PDF may still bind. */
  function resolveNarrativeParagraphs(el, data) {
    let paras = [];
    if (Array.isArray(el.paragraphs) && el.paragraphs.length) {
      paras = el.paragraphs;
    } else {
      const sibling = findSiblingNarrativeParagraphs(el);
      if (sibling.length) {
        paras = sibling;
      } else if (el.bindParagraphs && data && global.HeaderLayoutEngine) {
        const v = global.HeaderLayoutEngine.readAt(data, el.bindParagraphs);
        if (Array.isArray(v) && v.length) {
          paras = v.map((item) => {
            if (typeof item === "string") return { text: item, sub: false };
            return {
              text: (item && item.text) || "",
              sub: !!(item && item.sub),
              align: (item && item.align) || undefined,
              role: (item && item.role) || undefined,
            };
          }).filter((p) => p.text && String(p.text).trim());
        }
      }
    }
    return sliceNarrativeParagraphs(el, paras);
  }

  /** Continuation boxes can slice the same pack list as the first narrative with the same bind. */
  function findSiblingNarrativeParagraphs(el) {
    const bind = String(el.bindParagraphs || "").trim();
    if (!bind || !stateRef || !stateRef.draft || !stateRef.draft.layout) return [];
    const els = stateRef.draft.layout.elements || [];
    for (let i = 0; i < els.length; i++) {
      const other = els[i];
      if (other === el) continue;
      if (String(other.type || "").toLowerCase() !== "narrative") continue;
      if (String(other.bindParagraphs || "").trim() !== bind) continue;
      if (Array.isArray(other.paragraphs) && other.paragraphs.length) return other.paragraphs;
    }
    return [];
  }

  function sliceNarrativeParagraphs(el, paras) {
    if (!Array.isArray(paras) || !paras.length) return paras;
    const fromRaw = el.chrome && el.chrome.paragraphFrom;
    const countRaw = el.chrome && el.chrome.paragraphCount;
    const from = Number.isFinite(Number(fromRaw)) ? Math.max(0, Number(fromRaw)) : 0;
    const count = Number.isFinite(Number(countRaw)) ? Number(countRaw) : null;
    if (from <= 0 && (count == null || count < 0)) return paras;
    const sliced = paras.slice(from);
    if (count != null && count >= 0) return sliced.slice(0, count);
    return sliced;
  }

  function renderNarrativeHtml(el, data, scale) {
    const root = document.createElement("div");
    root.className = "narrative-block" + (borderOn(el.chrome) ? "" : " narrative-no-border");
    const fs = (el.chrome && el.chrome.fontSize) || 11;
    root.style.fontSize = Math.max(8, fs * (scale / 2.5)).toFixed(1) + "px";
    const paras = resolveNarrativeParagraphs(el, data);
    if (!paras.length) {
      root.innerHTML = `<div class="narrative-p muted">(empty narrative — แก้ใน Inspector)</div>`;
      return root;
    }
    paras.forEach((p) => {
      const div = document.createElement("div");
      const role = String(p.role || "body").toLowerCase();
      div.className = "narrative-p" + (p.sub ? " sub" : "") + (role === "title" ? " role-title" : "") + (role === "note" ? " role-note" : "");
      const align = String(p.align || (role === "title" ? "center" : "left")).toLowerCase();
      div.style.textAlign = align === "right" || align === "center" ? align : "left";
      div.textContent = p.text || "\u00A0";
      root.appendChild(div);
    });
    return root;
  }

  function renderNarrativeInspector(insp, el) {
    const tip = document.createElement("p");
    tip.className = "muted";
    tip.textContent =
      "Narrative (Word-lite) — แก้ย่อหน้า / จัดบรรทัด / เยื้อง sub / จัดชิด. Soft break ใช้ Enter ในช่องข้อความ.";
    insp.appendChild(tip);

    const bindLab = document.createElement("label");
    bindLab.textContent = "bindParagraphs (optional, PDF override body)";
    const bindIn = document.createElement("input");
    bindIn.type = "text";
    bindIn.value = el.bindParagraphs || "";
    bindIn.placeholder = "$.bodyParagraphs";
    attachBindPicker(bindIn, { mode: "any" });
    bindIn.addEventListener("change", () => {
      if (canvasTools) canvasTools.pushHistory();
      el.bindParagraphs = bindIn.value.trim() || undefined;
      renderAll();
    });
    bindLab.appendChild(bindIn);
    insp.appendChild(bindLab);

    const fbLab = document.createElement("label");
    fbLab.textContent = "fallbackBind (ถ้า bind ว่าง / รูปไม่มี)";
    const fbIn = document.createElement("input");
    fbIn.type = "text";
    fbIn.value = el.fallbackBind || "";
    fbIn.placeholder = "เช่น unit.fullName";
    attachBindPicker(fbIn);
    fbIn.addEventListener("change", () => {
      if (canvasTools) canvasTools.pushHistory();
      const v = fbIn.value.trim();
      if (v) el.fallbackBind = v;
      else delete el.fallbackBind;
      renderAll();
    });
    fbLab.appendChild(fbIn);
    insp.appendChild(fbLab);

    const fsLab = document.createElement("label");
    fsLab.textContent = "fontSize";
    const fsIn = document.createElement("input");
    fsIn.type = "number";
    fsIn.step = "0.5";
    fsIn.value = String((el.chrome && el.chrome.fontSize) || 11);
    fsIn.addEventListener("change", () => {
      if (canvasTools) canvasTools.pushHistory();
      el.chrome = el.chrome || {};
      el.chrome.fontSize = Number(fsIn.value) || 11;
      renderAll();
    });
    fsLab.appendChild(fsIn);
    insp.appendChild(fsLab);

    const spaceLab = document.createElement("label");
    spaceLab.textContent = "paragraph spacing (rowHeightMm)";
    const spaceIn = document.createElement("input");
    spaceIn.type = "number";
    spaceIn.step = "0.5";
    spaceIn.value = String((el.chrome && el.chrome.rowHeightMm) || 3.5);
    spaceIn.addEventListener("change", () => {
      if (canvasTools) canvasTools.pushHistory();
      el.chrome = el.chrome || {};
      el.chrome.rowHeightMm = Number(spaceIn.value) || 3.5;
      renderAll();
    });
    spaceLab.appendChild(spaceIn);
    insp.appendChild(spaceLab);

    const fromLab = document.createElement("label");
    fromLab.textContent = "paragraphFrom (slice start)";
    const fromIn = document.createElement("input");
    fromIn.type = "number";
    fromIn.min = "0";
    fromIn.step = "1";
    fromIn.value = String((el.chrome && el.chrome.paragraphFrom) || 0);
    fromIn.addEventListener("change", () => {
      if (canvasTools) canvasTools.pushHistory();
      el.chrome = el.chrome || {};
      const n = Number(fromIn.value);
      el.chrome.paragraphFrom = Number.isFinite(n) && n > 0 ? n : undefined;
      renderAll();
    });
    fromLab.appendChild(fromIn);
    insp.appendChild(fromLab);

    const countLab = document.createElement("label");
    countLab.textContent = "paragraphCount (slice length, empty = rest)";
    const countIn = document.createElement("input");
    countIn.type = "number";
    countIn.min = "0";
    countIn.step = "1";
    countIn.value = el.chrome && el.chrome.paragraphCount != null ? String(el.chrome.paragraphCount) : "";
    countIn.addEventListener("change", () => {
      if (canvasTools) canvasTools.pushHistory();
      el.chrome = el.chrome || {};
      const n = Number(countIn.value);
      el.chrome.paragraphCount = Number.isFinite(n) && n >= 0 && countIn.value !== "" ? n : undefined;
      renderAll();
    });
    countLab.appendChild(countIn);
    insp.appendChild(countLab);

    const flowLab = document.createElement("label");
    flowLab.className = "chk";
    const flowIn = document.createElement("input");
    flowIn.type = "checkbox";
    flowIn.checked = !!(el.chrome && el.chrome.flowParagraphs);
    flowIn.addEventListener("change", () => {
      if (canvasTools) canvasTools.pushHistory();
      el.chrome = el.chrome || {};
      el.chrome.flowParagraphs = flowIn.checked ? true : undefined;
      renderAll();
    });
    flowLab.appendChild(flowIn);
    flowLab.appendChild(document.createTextNode(" ต่อหน้าอัตโนมัติ (flowParagraphs): ข้อความยาวเกินกล่องจะขึ้นหน้าถัดไป ไม่ถูกตัด"));
    insp.appendChild(flowLab);

    const head = document.createElement("p");
    head.innerHTML = "<strong>Paragraphs</strong>";
    insp.appendChild(head);

    if (!Array.isArray(el.paragraphs)) el.paragraphs = [];

    el.paragraphs.forEach((para, idx) => {
      const box = document.createElement("div");
      box.className = "box-text-item-edit narrative-para-edit";

      const ta = document.createElement("textarea");
      ta.rows = 3;
      ta.value = para.text || "";
      ta.placeholder = "ข้อความย่อหน้า…";
      ta.addEventListener("change", () => {
        if (canvasTools) canvasTools.pushHistory();
        para.text = ta.value;
        renderAll();
      });
      box.appendChild(ta);

      const row = document.createElement("div");
      row.className = "col-row";

      const roleSel = document.createElement("select");
      roleSel.title = "role";
      ["body", "title", "note"].forEach((r) => {
        const o = document.createElement("option");
        o.value = r;
        o.textContent = r;
        if (String(para.role || "body") === r) o.selected = true;
        roleSel.appendChild(o);
      });
      roleSel.addEventListener("change", () => {
        if (canvasTools) canvasTools.pushHistory();
        para.role = roleSel.value === "body" ? undefined : roleSel.value;
        renderAll();
      });
      row.appendChild(roleSel);

      const alignSel = document.createElement("select");
      alignSel.title = "align";
      ["left", "center", "right"].forEach((a) => {
        const o = document.createElement("option");
        o.value = a;
        o.textContent = a;
        if (String(para.align || "left") === a) o.selected = true;
        alignSel.appendChild(o);
      });
      alignSel.addEventListener("change", () => {
        if (canvasTools) canvasTools.pushHistory();
        para.align = alignSel.value;
        renderAll();
      });
      row.appendChild(alignSel);

      const subLab = document.createElement("label");
      subLab.className = "inline-check";
      const subCb = document.createElement("input");
      subCb.type = "checkbox";
      subCb.checked = !!para.sub;
      subCb.addEventListener("change", () => {
        if (canvasTools) canvasTools.pushHistory();
        para.sub = subCb.checked;
        renderAll();
      });
      subLab.appendChild(subCb);
      subLab.appendChild(document.createTextNode(" sub"));
      row.appendChild(subLab);

      const up = document.createElement("button");
      up.type = "button";
      up.textContent = "↑";
      up.title = "Move up";
      up.disabled = idx === 0;
      up.addEventListener("click", () => {
        if (idx === 0) return;
        if (canvasTools) canvasTools.pushHistory();
        const tmp = el.paragraphs[idx - 1];
        el.paragraphs[idx - 1] = el.paragraphs[idx];
        el.paragraphs[idx] = tmp;
        renderAll();
      });
      row.appendChild(up);

      const down = document.createElement("button");
      down.type = "button";
      down.textContent = "↓";
      down.title = "Move down";
      down.disabled = idx >= el.paragraphs.length - 1;
      down.addEventListener("click", () => {
        if (idx >= el.paragraphs.length - 1) return;
        if (canvasTools) canvasTools.pushHistory();
        const tmp = el.paragraphs[idx + 1];
        el.paragraphs[idx + 1] = el.paragraphs[idx];
        el.paragraphs[idx] = tmp;
        renderAll();
      });
      row.appendChild(down);

      const del = document.createElement("button");
      del.type = "button";
      del.textContent = "✕";
      del.title = "Remove";
      del.addEventListener("click", () => {
        if (canvasTools) canvasTools.pushHistory();
        el.paragraphs.splice(idx, 1);
        renderAll();
      });
      row.appendChild(del);

      box.appendChild(row);
      insp.appendChild(box);
    });

    const add = document.createElement("button");
    add.type = "button";
    add.textContent = "+ ย่อหน้า";
    add.addEventListener("click", () => {
      if (canvasTools) canvasTools.pushHistory();
      el.paragraphs.push({ text: "ย่อหน้าใหม่", sub: false, align: "left" });
      renderAll();
    });
    insp.appendChild(add);
  }

  function soapColWidths(chrome) {
    const raw = (chrome && chrome.columnWidths) || ["18mm", "2.4", "1.1", "1.1"];
    const parsed = raw.map((v) => {
      const s = String(v);
      if (s.endsWith("mm")) return { kind: "mm", value: parseFloat(s) || 18 };
      return { kind: "rel", value: parseFloat(s) || 1 };
    });
    while (parsed.length < 4) parsed.push({ kind: "rel", value: 1 });
    let fixed = 0;
    let weightSum = 0;
    parsed.forEach((p) => {
      if (p.kind === "mm") fixed += p.value;
      else weightSum += p.value;
    });
    const remain = Math.max(1, 100 - (fixed > 0 ? 0 : 0));
    // Use CSS grid: fixed mm columns as fr approximations via % of typical 206mm.
    const baseW = 206;
    return parsed.map((p) => {
      if (p.kind === "mm") return ((p.value / baseW) * 100).toFixed(2) + "%";
      const pct = ((100 - (fixed / baseW) * 100) * (p.value / (weightSum || 1)));
      return Math.max(4, pct).toFixed(2) + "%";
    });
  }

  function soapBandWeights(chrome) {
    const w = (chrome && chrome.bandWeights) || [1, 2.5, 1, 1];
    const nums = w.map((x) => Math.max(0.1, Number(x) || 1));
    while (nums.length < 4) nums.push(1);
    return nums.slice(0, 4);
  }

  function renderSoapTableHtml(el, data, scale, boxHeightMm, packLabels) {
    const root = document.createElement("div");
    root.className = "dense-soap";
    root.style.height = "100%";
    const chrome = el.chrome || {};
    const cols = soapColWidths(chrome);
    const bands = soapBandWeights(chrome);
    const bandSum = bands.reduce((a, b) => a + b, 0) || 1;
    const labelsMap = packLabels || {};
    const hDate = labelsMap.colDate || "DATE";
    const hProg = labelsMap.colProgress || "PROGRESS NOTE";
    const hOne = labelsMap.colOrderOneDay || "ORDER FOR ONE DAY";
    const hCont = labelsMap.colOrderContinuation || "ORDER FOR CONTINUATION";
    const headerH = Math.max(10, (Number(chrome.headerHeightMm) || 5) * scale);
    const sessions = (data && Array.isArray(data.sessions) ? data.sessions : []).slice();
    while (sessions.length < 2) sessions.push(null);
    const rowH = Math.max(40, ((Number(boxHeightMm) || 255) - (Number(chrome.headerHeightMm) || 5)) / sessions.length * scale);

    const table = document.createElement("div");
    table.className = "dense-soap-table";
    table.style.display = "grid";
    table.style.gridTemplateColumns = cols.join(" ");
    table.style.height = "100%";

    [hDate, hProg, hOne, hCont].forEach((text) => {
      const cell = document.createElement("div");
      cell.className = "dense-soap-th";
      cell.style.minHeight = headerH.toFixed(2) + "px";
      cell.textContent = text;
      table.appendChild(cell);
    });

    sessions.forEach((session) => {
      const date = document.createElement("div");
      date.className = "dense-soap-td dense-soap-date";
      date.style.minHeight = rowH.toFixed(2) + "px";
      date.textContent = (session && session.dateLabel) || "";
      table.appendChild(date);

      const soap = document.createElement("div");
      soap.className = "dense-soap-td dense-soap-bands";
      soap.style.minHeight = rowH.toFixed(2) + "px";
      soap.style.display = "grid";
      soap.style.gridTemplateRows = bands.map((b) => (b / bandSum).toFixed(4) + "fr").join(" ");
      const bandDefs = [
        { letter: "S", text: session && session.subjective },
        { letter: "O", text: formatSoapObjective(session) },
        { letter: "A", text: session && session.assessment },
        { letter: "P", text: session && session.plan },
      ];
      bandDefs.forEach((b) => {
        const band = document.createElement("div");
        band.className = "dense-soap-band";
        band.innerHTML = `<span class="dense-soap-letter">${escapeHtml(b.letter)}</span>` +
          `<span class="dense-soap-text">${escapeHtml(b.text || "")}</span>`;
        soap.appendChild(band);
      });
      table.appendChild(soap);

      const one = document.createElement("div");
      one.className = "dense-soap-td";
      one.style.minHeight = rowH.toFixed(2) + "px";
      one.textContent = (session && session.orderForOneDay) || "";
      table.appendChild(one);

      const cont = document.createElement("div");
      cont.className = "dense-soap-td";
      cont.style.minHeight = rowH.toFixed(2) + "px";
      cont.textContent = (session && session.orderForContinuation) || "";
      table.appendChild(cont);
    });

    root.appendChild(table);
    return root;
  }

  function formatSoapObjective(session) {
    if (!session) return "";
    const bits = [];
    if (session.generalAppearance) bits.push(String(session.generalAppearance));
    if (session.heent) bits.push("HEENT:" + session.heent);
    if (session.lung) bits.push("Lung:" + session.lung);
    if (session.extremities) bits.push("Ext:" + session.extremities);
    if (session.objectiveOther) bits.push(session.objectiveOther);
    return bits.join(" · ");
  }

  function renderChecklistPatientHtml(data, scale) {
    const root = document.createElement("div");
    root.className = "dense-checklist-patient";
    const p = (data && data.patient) || {};
    const cells = [
      ["Patient name:", p.name],
      ["DOB:", p.birthDateLabel],
      ["HN:", p.hospitalNumber],
      ["Sessions per week:", p.sessionsPerWeekLabel],
      ["Dialysis days:", p.dialysisDays],
      ["Coverage scheme:", p.coverageScheme],
      ["Dialysis mode:", p.dialysisMode],
      ["Underlying:", p.underlying],
    ];
    root.style.display = "grid";
    root.style.gridTemplateColumns = "1fr 1fr 1fr 1fr";
    root.style.height = "100%";
    root.style.fontSize = Math.max(7, 9 * Math.min(1, scale / 3.2)) + "px";
    cells.forEach((pair) => {
      const cell = document.createElement("div");
      cell.className = "dense-checklist-cell";
      cell.innerHTML = `<strong>${escapeHtml(pair[0])}</strong> ${escapeHtml(pair[1] || "—")}`;
      root.appendChild(cell);
    });
    return root;
  }

  /** Port of HprpMatrixColumnPlan — 2 zones (item + month-band) → physical columns. */
  function parseMixedColumnToken(raw) {
    let token = String(raw == null ? "" : raw).trim();
    if (!token) return null;
    let constant = false;
    if (/mm$/i.test(token)) {
      constant = true;
      token = token.slice(0, -2).trim();
    } else if (token === "*") {
      token = "1";
    }
    const value = Number(token);
    if (!Number.isFinite(value) || value <= 0) return null;
    return { constantMm: constant, value: value };
  }

  function formatMatrixWidthToken(zone) {
    if (!zone) return "*";
    if (zone.constantMm) {
      const n = Math.round(zone.value * 100) / 100;
      return n + "mm";
    }
    if (Math.abs(zone.value - 1) < 0.001) return "*";
    return String(Math.round(zone.value * 100) / 100);
  }

  function resolveMatrixColumnPlan(columnWidths, monthCount) {
    const months = Math.max(0, Number(monthCount) || 0);
    let zones = (columnWidths || []).map(parseMixedColumnToken).filter(Boolean);
    if (zones.length < 2) {
      zones = [parseMixedColumnToken("46mm"), parseMixedColumnToken("*")];
    }
    const item = zones[0];
    const band = zones[1];
    const cols = [{ constantMm: item.constantMm, value: item.value }];
    if (months === 0) return { zones: [item, band], columns: cols };
    const per = Math.max(0.1, band.value / months);
    for (let i = 0; i < months; i++) {
      cols.push({ constantMm: band.constantMm, value: per });
    }
    return { zones: [item, band], columns: cols };
  }

  function matrixColgroupCss(plan, tableWidthMm) {
    const cols = plan.columns || [];
    const wMm = Math.max(1, Number(tableWidthMm) || 269);
    let fixed = 0;
    let rel = 0;
    cols.forEach((c) => {
      if (c.constantMm) fixed += c.value;
      else rel += c.value;
    });
    const remain = Math.max(0.1, wMm - fixed);
    return cols.map((c) => {
      if (c.constantMm) {
        const pct = (c.value / wMm) * 100;
        return Math.max(0.5, pct).toFixed(3) + "%";
      }
      const share = rel > 0 ? (c.value / rel) * remain : remain / Math.max(1, cols.length);
      return Math.max(0.5, (share / wMm) * 100).toFixed(3) + "%";
    });
  }

  function readMatrixZoneTokens(el) {
    const chrome = mergeTableChrome(el);
    const widths = (chrome && chrome.columnWidths) || ["46mm", "*"];
    const item = parseMixedColumnToken(widths[0]) || parseMixedColumnToken("46mm");
    const band = parseMixedColumnToken(widths[1]) || parseMixedColumnToken("*");
    return { chrome: chrome, item: item, band: band, widths: widths };
  }

  function writeMatrixZoneTokens(el, working, itemZone, bandZone) {
    el.chrome = mergeTableChrome(el);
    el.chrome.columnWidths = [formatMatrixWidthToken(itemZone), formatMatrixWidthToken(bandZone)];
    if (working) {
      working.chrome = working.chrome || {};
      working.chrome.columnWidths = el.chrome.columnWidths.slice();
    }
  }

  function renderChecklistGridHtml(el, data, scale) {
    const root = document.createElement("div");
    root.className = "dense-checklist-grid";
    root.style.height = "100%";
    root.style.position = "relative";
    const title = document.createElement("div");
    title.className = "dense-checklist-grid-title";
    title.textContent = "Check lists";
    root.appendChild(title);

    const columns = (data && data.columns) || [];
    const yearSpans = (data && data.yearSpans) || [];
    const items = (data && data.checklistItems) || [];
    if (!columns.length || !items.length) {
      const empty = document.createElement("div");
      empty.className = "ph-dense";
      empty.textContent = "No progress note data available for the selected range.";
      root.appendChild(empty);
      return root;
    }

    const plan = resolveMatrixColumnPlan(
      (el.chrome && el.chrome.columnWidths)
        || (el.tablePreset && el.tablePreset.chrome && el.tablePreset.chrome.columnWidths),
      columns.length);
    const tableW = Math.max(1, Number(el.box && el.box.wMm) || 269);
    const cssWidths = matrixColgroupCss(plan, tableW);

    const table = document.createElement("table");
    table.className = "dense-checklist-table dense-checklist-table-plan";
    const colgroup = document.createElement("colgroup");
    cssWidths.forEach((w) => {
      const col = document.createElement("col");
      col.style.width = w;
      colgroup.appendChild(col);
    });
    table.appendChild(colgroup);

    const thead = document.createElement("thead");
    const yearRow = document.createElement("tr");
    yearRow.appendChild(document.createElement("th"));
    yearSpans.forEach((span) => {
      const th = document.createElement("th");
      th.colSpan = Math.max(1, Number(span.colSpan) || 1);
      th.textContent = String(span.year || "");
      yearRow.appendChild(th);
    });
    thead.appendChild(yearRow);
    const monthRow = document.createElement("tr");
    const itemTh = document.createElement("th");
    itemTh.textContent = "Item";
    monthRow.appendChild(itemTh);
    columns.forEach((c) => {
      const th = document.createElement("th");
      th.textContent = String(c.calendarMonth || "");
      monthRow.appendChild(th);
    });
    thead.appendChild(monthRow);
    table.appendChild(thead);

    const tbody = document.createElement("tbody");
    let lastGroup = null;
    items.forEach((item) => {
      if (item.group && item.group !== lastGroup) {
        lastGroup = item.group;
        const gr = document.createElement("tr");
        const gd = document.createElement("td");
        gd.colSpan = columns.length + 1;
        gd.className = "dense-checklist-group";
        gd.textContent = item.group;
        gr.appendChild(gd);
        tbody.appendChild(gr);
      }
      const tr = document.createElement("tr");
      const label = document.createElement("td");
      label.textContent = item.label || "";
      tr.appendChild(label);
      const marks = item.marks || [];
      for (let i = 0; i < columns.length; i++) {
        const td = document.createElement("td");
        td.textContent = marks[i] || "";
        tr.appendChild(td);
      }
      tbody.appendChild(tr);
    });
    table.appendChild(tbody);
    root.appendChild(table);
    attachMatrixZoneResizer(root, table, el, scale);
    void scale;
    return root;
  }

  /** Drag the Item | Month-band boundary (2-zone chrome.columnWidths). */
  function attachMatrixZoneResizer(root, table, el, scale) {
    const working = resolveTablePreset(el);
    requestAnimationFrame(() => {
      const itemTh = table.querySelector("thead tr:last-child th");
      if (!itemTh) return;
      const overlay = document.createElement("div");
      overlay.className = "col-resize-layer";
      root.appendChild(overlay);
      const rootRect = root.getBoundingClientRect();
      const rect = itemTh.getBoundingClientRect();
      const handle = document.createElement("div");
      handle.className = "col-resize";
      handle.style.left = (rect.right - rootRect.left - 3) + "px";
      handle.title = "ลากปรับ Item ↔ แถบเดือน (columnWidths)";
      handle.addEventListener("pointerdown", (e) => {
        e.preventDefault();
        e.stopPropagation();
        startMatrixZoneResize(e, el, working, table, handle, root, scale);
      });
      overlay.appendChild(handle);
    });
  }

  function startMatrixZoneResize(e, el, working, table, handle, root, scale) {
    if (canvasTools) canvasTools.pushHistory();
    const startX = e.clientX;
    const zones = readMatrixZoneTokens(el);
    const tableW = Math.max(1, Number(el.box && el.box.wMm) || 269);
    const itemTh = table.querySelector("thead tr:last-child th");
    const tableRect = table.getBoundingClientRect();
    const startItemPx = itemTh ? itemTh.getBoundingClientRect().width : tableRect.width * 0.2;
    const pxPerMm = scale > 0 ? scale : (tableRect.width / tableW);

    function onMove(ev) {
      const dxPx = ev.clientX - startX;
      let itemMm = (startItemPx + dxPx) / Math.max(0.01, pxPerMm);
      itemMm = Math.max(20, Math.min(tableW - 20, itemMm));
      const bandMm = Math.max(10, tableW - itemMm);
      const itemShare = itemMm / tableW;
      const bandShare = bandMm / tableW;

      let nextItem = Object.assign({}, zones.item);
      let nextBand = Object.assign({}, zones.band);

      if (zones.item.constantMm && zones.band.constantMm) {
        nextItem.value = Math.round(itemMm * 10) / 10;
        nextBand.value = Math.round(bandMm * 10) / 10;
      } else if (zones.item.constantMm && !zones.band.constantMm) {
        nextItem.value = Math.round(itemMm * 10) / 10;
      } else if (!zones.item.constantMm && zones.band.constantMm) {
        nextBand.value = Math.round(bandMm * 10) / 10;
      } else {
        const pair = Math.max(0.2, zones.item.value + zones.band.value);
        nextItem.value = Math.max(0.1, pair * itemShare);
        nextBand.value = Math.max(0.1, pair * bandShare);
      }

      writeMatrixZoneTokens(el, working, nextItem, nextBand);
      if (working) commitWorking(el, working);

      const plan = resolveMatrixColumnPlan(el.chrome.columnWidths, (sampleData && sampleData.columns || []).length || 12);
      const css = matrixColgroupCss(plan, tableW);
      const cols = table.querySelectorAll("colgroup col");
      css.forEach((w, i) => { if (cols[i]) cols[i].style.width = w; });
      if (itemTh && handle && root) {
        const rootRect = root.getBoundingClientRect();
        const rect = itemTh.getBoundingClientRect();
        handle.style.left = (rect.right - rootRect.left - 3) + "px";
      }
    }
    function onUp() {
      document.removeEventListener("pointermove", onMove);
      document.removeEventListener("pointerup", onUp);
      suppressClick = true;
      setTimeout(() => { suppressClick = false; }, 0);
      renderAll();
      if (setStatusRef) setStatusRef("Matrix columnWidths อัปเดต — Download PDF จะใช้ชุดนี้", "ok");
    }
    document.addEventListener("pointermove", onMove);
    document.addEventListener("pointerup", onUp);
  }

  function renderChecklistTextNotesHtml(data, scale) {
    const root = document.createElement("div");
    root.className = "dense-checklist-notes";
    const notes = (data && data.textNotes) || [];
    if (!notes.length) {
      root.innerHTML = `<div class="ph-dense">text notes (empty)</div>`;
      return root;
    }
    root.innerHTML = `<div class="dense-checklist-grid-title">Text note</div>`;
    notes.forEach((n) => {
      const block = document.createElement("div");
      block.className = "dense-checklist-note";
      block.innerHTML = `<strong>${escapeHtml(n.monthLabel || "")}</strong><div>${escapeHtml(n.content || "")}</div>`;
      root.appendChild(block);
    });
    void scale;
    return root;
  }

  function renderHeaderHtml(model, el, scale) {
    const root = document.createElement("div");
    root.className = "cfg-header" + (borderOn(el.chrome) || borderOn(model.preset.chrome) ? "" : " cfg-no-border");
    const preset = model.preset;
    const cols = preset.columns || [];
    const wMm = Math.max(1, el.box.wMm);
    const fracs = global.HeaderLayoutEngine.bandFractions(cols, wMm);
    const titlePx = Math.max(8, model.titleRowHeightMm * scale);
    const bottomPx = Math.max(0, model.bottomRowHeightMm * scale);
    root.style.height = "100%";

    const top = document.createElement("div");
    top.className = "cfg-header-top";
    top.style.height = titlePx.toFixed(2) + "px";
    top.style.display = "grid";
    top.style.gridTemplateColumns = fracs.map((f) => (f * 100).toFixed(3) + "%").join(" ");

    cols.forEach((band, bi) => {
      const cell = document.createElement("div");
      cell.className = "cfg-header-band kind-" + String(band.kind || "title").toLowerCase();
      const kind = String(band.kind || "").toLowerCase();
      if (kind === "logo") {
        cell.textContent = model.logoFallbackText || "Logo";
      } else if (kind === "title") {
        cell.classList.add("cfg-header-title");
        cell.textContent = nbspOr(model.titleText);
        const fs = el.chrome && el.chrome.fontSize;
        if (fs) cell.style.fontSize = Number(fs) + "px";
      } else if (kind === "meta") {
        const meta = document.createElement("div");
        meta.className = "cfg-header-meta";
        const lineH = titlePx / Math.max(1, model.metaLines.length);
        model.metaLines.forEach((line) => {
          const row = document.createElement("div");
          row.className = "cfg-header-meta-line";
          row.style.height = lineH.toFixed(2) + "px";
          let html = `<strong>${escapeHtml(line.label)}</strong> ${escapeHtml(nbspOr(line.value))}`;
          if (line.label2) {
            html += ` <strong>${escapeHtml(line.label2)}</strong> ${escapeHtml(nbspOr(line.value2))}`;
          }
          row.innerHTML = html;
          meta.appendChild(row);
        });
        cell.appendChild(meta);
      } else {
        cell.textContent = band.id;
      }
      top.appendChild(cell);
      if (bi < cols.length - 1) {
        // resizer attached after layout
      }
    });
    root.appendChild(top);

    if (bottomPx > 0.5 && (model.bottomFields || []).length) {
      const bottom = document.createElement("div");
      bottom.className = "cfg-header-bottom";
      bottom.style.height = bottomPx.toFixed(2) + "px";
      const rowCount = Math.max(1, Number(model.bottomRowCount) || 1);
      if (rowCount <= 1) {
        const fieldsWrap = document.createElement("div");
        fieldsWrap.className = "cfg-header-bottom-fields";
        model.bottomFields.forEach((f) => {
          const span = document.createElement("span");
          span.className = "cfg-header-field";
          span.innerHTML = `<strong>${escapeHtml(f.label)}</strong> ${escapeHtml(nbspOr(f.value))}`;
          fieldsWrap.appendChild(span);
        });
        if (model.showDateAndHdNo) {
          const date = document.createElement("span");
          date.className = "cfg-header-field";
          date.innerHTML = `<strong>Date</strong> ${escapeHtml(nbspOr(model.dateText))} <strong>HD NO.</strong> ${escapeHtml(nbspOr(model.hdNoText))}`;
          fieldsWrap.appendChild(date);
        }
        bottom.appendChild(fieldsWrap);
      } else {
        bottom.classList.add("cfg-header-bottom-multi");
        bottom.style.display = "grid";
        bottom.style.gridTemplateRows = "repeat(" + rowCount + ", 1fr)";
        for (let ri = 0; ri < rowCount; ri++) {
          const fieldsWrap = document.createElement("div");
          fieldsWrap.className = "cfg-header-bottom-fields";
          model.bottomFields.filter((f) => (Number(f.row) || 0) === ri).forEach((f) => {
            const span = document.createElement("span");
            span.className = "cfg-header-field";
            span.innerHTML = `<strong>${escapeHtml(f.label)}</strong> ${escapeHtml(nbspOr(f.value))}`;
            fieldsWrap.appendChild(span);
          });
          bottom.appendChild(fieldsWrap);
        }
      }
      root.appendChild(bottom);
    }

    attachHeaderBandResizers(root, top, el, preset, fracs, wMm);
    return root;
  }

  function attachHeaderBandResizers(root, topRow, el, preset, fracs, wMm) {
    const working = ensureWorkingHeaderPreset(el, preset);
    requestAnimationFrame(() => {
      const bands = topRow.querySelectorAll(".cfg-header-band");
      if (bands.length < 2) return;
      const overlay = document.createElement("div");
      overlay.className = "col-resize-layer";
      root.appendChild(overlay);
      const rootRect = root.getBoundingClientRect();
      bands.forEach((band, hi) => {
        if (hi >= bands.length - 1) return;
        const rect = band.getBoundingClientRect();
        const handle = document.createElement("div");
        handle.className = "col-resize";
        handle.style.left = (rect.right - rootRect.left - 3) + "px";
        handle.style.height = topRow.style.height;
        handle.title = "ลากปรับความกว้างแถบ header (ส่งผลต่อ PDF)";
        handle.addEventListener("pointerdown", (e) => {
          e.preventDefault();
          e.stopPropagation();
          startHeaderBandResize(e, el, working, hi, fracs.slice(), wMm);
        });
        overlay.appendChild(handle);
      });
    });
  }

  function startHeaderBandResize(e, el, working, index, fracs, wMm) {
    if (canvasTools) canvasTools.pushHistory();
    const startX = e.clientX;
    const leftF = fracs[index];
    const rightF = fracs[index + 1];
    const pair = leftF + rightF;
    const metrics = pageMetrics();

    function onMove(ev) {
      const dxMm = (ev.clientX - startX) / metrics.scale;
      const dFrac = dxMm / Math.max(1, wMm);
      let newLeft = Math.max(0.05, leftF + dFrac);
      let newRight = Math.max(0.05, pair - newLeft);
      fracs[index] = newLeft;
      fracs[index + 1] = newRight;
      applyBandFractionsToPreset(working, fracs, wMm);
      commitHeaderWorking(el, working);
      selectedElementId = el.id;
      const top = document.querySelector('.designer-element[data-element-id="' + el.id + '"] .cfg-header-top');
      if (top) {
        top.style.gridTemplateColumns = fracs.map((f) => (f * 100).toFixed(3) + "%").join(" ");
      }
    }
    function onUp() {
      document.removeEventListener("pointermove", onMove);
      document.removeEventListener("pointerup", onUp);
      suppressClick = true;
      setTimeout(() => { suppressClick = false; }, 0);
      renderAll();
      if (setStatusRef) setStatusRef("Header columns อัปเดต — Download PDF จะใช้ความกว้างชุดนี้", "ok");
    }
    document.addEventListener("pointermove", onMove);
    document.addEventListener("pointerup", onUp);
  }

  /** Persist fractions as absolute mm widths (QuestPDF ConstantItem) for PDF parity. */
  function applyBandFractionsToPreset(working, fracs, wMm) {
    (working.columns || []).forEach((c, i) => {
      c.widthMm = Math.round(fracs[i] * wMm * 10) / 10;
      c.weight = 1;
    });
  }

  function startMoveDrag(e, el, wrap, sheet, metrics) {
    const els = stateRef.draft.layout.elements;
    const fromIndex = els.indexOf(el);
    dragState = { type: "move", el, fromIndex, startX: e.clientX, startY: e.clientY };
    wrap.classList.add("dragging");
    const hint = document.getElementById("designerDropHint");

    function onMove(ev) {
      const dx = Math.abs(ev.clientX - dragState.startX);
      const dy = Math.abs(ev.clientY - dragState.startY);
      if (dx + dy < 4) return;
      dragState.moved = true;
      const target = hitTestElement(ev.clientX, ev.clientY, el.id);
      if (hint) {
        hint.classList.remove("hidden");
        if (!target) {
          hint.textContent = "วางต่อล่าง (ท้ายรายการ)";
          hint.dataset.mode = "end";
        } else {
          const tRect = target.getBoundingClientRect();
          const beside = ev.clientX > tRect.left + tRect.width * 0.55;
          hint.textContent = beside ? "วางข้าง →" : "วางต่อล่าง ↓";
          hint.dataset.mode = beside ? "beside" : "below";
          hint.dataset.targetId = target.dataset.elementId;
          hint.style.left = (tRect.left - sheet.getBoundingClientRect().left) + "px";
          hint.style.top = (tRect.top - sheet.getBoundingClientRect().top - 22) + "px";
        }
      }
    }

    function onUp(ev) {
      document.removeEventListener("pointermove", onMove);
      document.removeEventListener("pointerup", onUp);
      wrap.classList.remove("dragging");
      if (hint) hint.classList.add("hidden");
      if (!dragState.moved) {
        dragState = null;
        // Click-select (no drag): keep inspector in sync with canvas selection.
        renderInspector();
        return;
      }
      suppressClick = true;
      setTimeout(() => { suppressClick = false; }, 0);

      const target = hitTestElement(ev.clientX, ev.clientY, el.id);
      reorderElement(el, target, hint && hint.dataset.mode);
      dragState = null;
      renderAll();
    }

    document.addEventListener("pointermove", onMove);
    document.addEventListener("pointerup", onUp);
  }

  function hitTestElement(clientX, clientY, excludeId) {
    const nodes = document.querySelectorAll(".designer-element");
    for (const n of nodes) {
      if (n.dataset.elementId === excludeId) continue;
      const r = n.getBoundingClientRect();
      if (clientX >= r.left && clientX <= r.right && clientY >= r.top && clientY <= r.bottom)
        return n;
    }
    return null;
  }

  function reorderElement(el, targetNode, mode) {
    if (canvasTools) canvasTools.pushHistory();
    // Lift out of a column stack when reordering at top level.
    const fromLoc = findElementLocation(el.id);
    if (!fromLoc) return;

    if (fromLoc.parent && isGroup(fromLoc.parent)) {
      fromLoc.list.splice(fromLoc.index, 1);
      if (!fromLoc.parent.children.length) {
        const gLoc = findElementLocation(fromLoc.parent.id);
        if (gLoc && !gLoc.parent) {
          const besideFix = gLoc.list[gLoc.index + 1];
          gLoc.list.splice(gLoc.index, 1);
          if (besideFix && String(besideFix.place).toLowerCase() === "beside")
            besideFix.place = "below";
        }
      }
    } else {
      fromLoc.list.splice(fromLoc.index, 1);
    }

    const els = stateRef.draft.layout.elements;

    if (!targetNode || mode === "end") {
      el.place = "below";
      els.push(el);
      reflowElements();
      return;
    }

    const targetId = targetNode.dataset.elementId;
    const toLoc = findElementLocation(targetId);
    if (!toLoc) {
      el.place = "below";
      els.push(el);
      reflowElements();
      return;
    }

    // Drop onto a stack child → insert into that column (inner below / beside→below in stack).
    if (toLoc.parent && isGroup(toLoc.parent)) {
      if (toLoc.parent.children.length >= MAX_GROUP_CHILDREN && !toLoc.parent.children.includes(el)) {
        el.place = "below";
        els.push(el);
        reflowElements();
        if (setStatusRef) setStatusRef("คอลัมน์เต็ม (max " + MAX_GROUP_CHILDREN + ") — วางเป็นแถวนอก", "err");
        return;
      }
      el.place = "below";
      const insertAt = mode === "beside" ? toLoc.index + 1 : toLoc.index + 1;
      toLoc.parent.children.splice(insertAt, 0, el);
      reflowElements();
      return;
    }

    const to = els.findIndex((e) => e.id === targetId);
    if (to < 0) {
      el.place = "below";
      els.push(el);
      reflowElements();
      return;
    }

    if (mode === "beside") {
      el.place = "beside";
      els.splice(to + 1, 0, el);
    } else {
      el.place = "below";
      els.splice(to + 1, 0, el);
    }
    reflowElements();
  }

  /** Phase 6 snap: widths that land the right edge on another block's edge / page fractions, or match a width. */
  function widthSnapTargets(target, contentW) {
    const x0 = Number(target.box && target.box.xMm) || 0;
    const edges = [contentW, contentW / 2, contentW / 3, (contentW * 2) / 3, contentW / 4, (contentW * 3) / 4];
    const widths = [];
    (stateRef.draft.layout.elements || []).forEach((e) => {
      if (e === target || e.hidden || !e.box) return;
      const w = Number(e.box.wMm) || 0;
      if (w > 0) {
        edges.push((Number(e.box.xMm) || 0) + w);
        widths.push(w);
      }
    });
    return edges.map((x) => x - x0).filter((w) => w >= MIN_BLOCK_W).concat(widths);
  }

  /** Phase 6 snap: heights of blocks in the same row (or the same column stack). */
  function heightSnapTargets(el) {
    const loc = findElementLocation(el.id);
    const out = [];
    if (loc && loc.parent && isGroup(loc.parent)) {
      loc.list.forEach((c) => { if (c !== el && !c.hidden && c.box) out.push(Number(c.box.hMm) || 0); });
      return out;
    }
    const band = resolveBand(el);
    const y = Number(el.box && el.box.yMm) || 0;
    (stateRef.draft.layout.elements || []).forEach((e) => {
      if (e === el || e.hidden || !e.box || resolveBand(e) !== band) return;
      if (Math.abs((Number(e.box.yMm) || 0) - y) < 0.01) out.push(Number(e.box.hMm) || 0);
    });
    return out;
  }

  /** Live size badge + snap guide lines while resizing (removed by the next full render). */
  function drawResizeGuides(el, snappedW, snappedH) {
    const node = document.querySelector('.designer-element[data-element-id="' + el.id + '"]');
    if (!node || !node.parentNode) return;
    const sheet = node.parentNode;
    const left = parseFloat(node.style.left) || 0;
    const top = parseFloat(node.style.top) || 0;
    const w = parseFloat(node.style.width) || 0;
    const h = parseFloat(node.style.height) || 0;
    if (snappedW) {
      const g = document.createElement("div");
      g.className = "snap-guide snap-guide-v";
      g.style.left = (left + w) + "px";
      sheet.appendChild(g);
    }
    if (snappedH) {
      const g = document.createElement("div");
      g.className = "snap-guide snap-guide-h";
      g.style.top = (top + h) + "px";
      sheet.appendChild(g);
    }
    const loc = findElementLocation(el.id);
    const wt = loc && loc.parent && isGroup(loc.parent) ? loc.parent : el;
    const badge = document.createElement("div");
    badge.className = "snap-badge";
    badge.textContent = (Number(wt.box.wMm) || 0).toFixed(1) + " × " + (Number(el.box.hMm) || 0).toFixed(1) + " mm";
    badge.style.left = (left + w + 4) + "px";
    badge.style.top = (top + h + 4) + "px";
    sheet.appendChild(badge);
  }

  function startResizeDrag(e, el, dir, metrics) {
    if (canvasTools) canvasTools.pushHistory();
    const startX = e.clientX;
    const startY = e.clientY;
    const startW = el.box.wMm;
    const startH = el.box.hMm;
    const { contentW, margins, gaps } = metrics;
    const loc0 = findElementLocation(el.id);
    const widthTarget = loc0 && loc0.parent && isGroup(loc0.parent) ? loc0.parent : el;
    const startWidthTarget = Number(widthTarget.box.wMm) || startW;

    // If east-resizing a block that has a beside neighbor to the right, treat the
    // shared edge as a splitter: keep the pair's total width constant so the
    // neighbor can reclaim space (fixes "can't drag back to the right").
    let pairSibling = null;
    let pairStartW = 0;
    let pairTotal = 0;
    if ((dir === "e" || dir === "se") && !(loc0 && loc0.parent)) {
      const els = stateRef.draft.layout.elements;
      const idx = els.indexOf(widthTarget);
      if (idx >= 0 && idx + 1 < els.length
        && String(els[idx + 1].place || "below").toLowerCase() === "beside") {
        pairSibling = els[idx + 1];
        pairStartW = Math.max(MIN_BLOCK_W, Number(pairSibling.box && pairSibling.box.wMm) || MIN_BLOCK_W);
        pairTotal = startWidthTarget + pairStartW;
      }
    }

    const frozenMaxW = (dir === "e" || dir === "se")
      ? (pairSibling
        ? Math.max(MIN_BLOCK_W, pairTotal - MIN_BLOCK_W)
        : maxWidthInRow(widthTarget, contentW, margins, gaps, metrics.scale))
      : contentW;

    function onMove(ev) {
      const dx = (ev.clientX - startX) / metrics.scale;
      const dy = (ev.clientY - startY) / metrics.scale;
      // Phase 6 snapping: 0.5 mm grid + edges / widths / row heights of other blocks (6 px). Alt = free.
      const kit = global.DesignerInspectorKit;
      const snapOn = !!kit && !ev.altKey;
      const thr = 6 / metrics.scale;
      let snappedW = false;
      let snappedH = false;
      let rawW = startWidthTarget + dx;
      if (snapOn && (dir === "e" || dir === "se")) {
        const r = kit.snap(rawW, widthSnapTargets(widthTarget, contentW), thr, 0.5);
        rawW = r.value;
        snappedW = r.target != null;
      }
      if (dir === "e" || dir === "se") {
        if (pairSibling) {
          let nextW = Math.max(MIN_BLOCK_W, Math.min(frozenMaxW, rawW));
          let sibW = pairTotal - nextW;
          if (sibW < MIN_BLOCK_W) {
            sibW = MIN_BLOCK_W;
            nextW = pairTotal - sibW;
          }
          widthTarget.box.wMm = nextW;
          widthTarget.manualWidth = true;
          pairSibling.box.wMm = sibW;
          pairSibling.manualWidth = true;
        } else {
          widthTarget.box.wMm = Math.max(MIN_BLOCK_W, Math.min(frozenMaxW, rawW));
          widthTarget.manualWidth = true;
        }
      }
      if (dir === "s" || dir === "se") {
        let rawH = startH + dy;
        if (snapOn) {
          const r = kit.snap(rawH, heightSnapTargets(el), thr, 0.5);
          rawH = r.value;
          snappedH = r.target != null;
        }
        el.box.hMm = Math.max(minHeightForElement(el), rawH);
      }
      reflowElements();
      renderCanvas();
      selectedElementId = el.id;
      drawResizeGuides(el, snappedW, snappedH);
    }
    function onUp() {
      document.removeEventListener("pointermove", onMove);
      document.removeEventListener("pointerup", onUp);
      suppressClick = true;
      setTimeout(() => { suppressClick = false; }, 0);
      renderAll();
    }
    document.addEventListener("pointermove", onMove);
    document.addEventListener("pointerup", onUp);
  }

  function deleteElement(id, opts) {
    const batch = !!(opts && opts.batch);
    ensureElements();
    if (canvasTools && !batch) canvasTools.pushHistory();
    const loc = findElementLocation(id);
    if (!loc) return;
    loc.list.splice(loc.index, 1);
    if (loc.parent && isGroup(loc.parent)) {
      if (!loc.parent.children.length) {
        const gLoc = findElementLocation(loc.parent.id);
        if (gLoc && !gLoc.parent) {
          const besideFix = gLoc.list[gLoc.index + 1];
          gLoc.list.splice(gLoc.index, 1);
          if (besideFix && String(besideFix.place).toLowerCase() === "beside")
            besideFix.place = "below";
        }
      }
    } else {
      const els = stateRef.draft.layout.elements;
      if (els[loc.index] && String(els[loc.index].place).toLowerCase() === "beside") {
        els[loc.index].place = "below";
      }
    }
    if (selectedElementId === id) selectedElementId = null;
    selectedElementIds.delete(id);
    if (!selectedElementIds.has(selectedElementId)) {
      selectedElementId = selectedElementIds.size
        ? selectedElementIds.values().next().value
        : null;
    }
    if (batch) return;
    reflowElements();
    renderAll();
    if (setStatusRef) setStatusRef("ลบ widget แล้ว", "ok");
  }

  /** Phase 6: move one step earlier/later inside its own list (row order = flow order). */
  function moveElementInList(id, delta) {
    const loc = findElementLocation(id);
    if (!loc) return false;
    const to = loc.index + delta;
    if (to < 0 || to >= loc.list.length) return false;
    if (canvasTools) canvasTools.pushHistory();
    const tmp = loc.list[to];
    loc.list[to] = loc.list[loc.index];
    loc.list[loc.index] = tmp;
    if (loc.list[0] && String(loc.list[0].place || "").toLowerCase() === "beside") loc.list[0].place = "below";
    reflowElements();
    renderAll();
    return true;
  }

  /** Phase 6: keyboard resize (Shift+arrows) for the selection, one undo step per key. */
  function nudgeSelectionSize(dwMm, dhMm) {
    const primary = selectedElement();
    if (!primary) return;
    const targets = inspectorTargets(primary).filter((t) => !t.locked);
    if (!targets.length) return;
    if (canvasTools) canvasTools.pushHistory();
    const m = pageMetrics();
    targets.forEach((t) => {
      t.box = t.box || {};
      if (dwMm) {
        const loc = findElementLocation(t.id);
        const wt = loc && loc.parent && isGroup(loc.parent) ? loc.parent : t;
        wt.box = wt.box || {};
        const maxW = maxWidthInRow(wt, m.contentW, m.margins, m.gaps, m.scale);
        wt.box.wMm = Math.max(MIN_BLOCK_W, Math.min(maxW, (Number(wt.box.wMm) || MIN_BLOCK_W) + dwMm));
        wt.manualWidth = true;
      }
      if (dhMm) {
        t.box.hMm = Math.max(minHeightForElement(t), (Number(t.box.hMm) || 0) + dhMm);
      }
    });
    reflowElements();
    renderAll();
    if (setStatusRef) {
      setStatusRef(
        primary.id + " · w " + (Number(primary.box.wMm) || 0).toFixed(1) + " mm · h " + (Number(primary.box.hMm) || 0).toFixed(1) + " mm",
        "ok");
    }
  }

  function selectAdjacentElement(delta) {
    const order = flattenElementIds(stateRef.draft.layout.elements || []);
    if (!order.length) return;
    const cur = order.indexOf(selectedElementId);
    const next = cur < 0 ? (delta > 0 ? 0 : order.length - 1) : Math.max(0, Math.min(order.length - 1, cur + delta));
    stateRef.selectedKey = null;
    setSingleSelection(order[next]);
    renderAll();
    const node = document.querySelector('.designer-element[data-element-id="' + order[next] + '"]');
    if (node && node.scrollIntoView) node.scrollIntoView({ block: "nearest", inline: "nearest" });
    if (node) node.focus({ preventScroll: true });
    if (setStatusRef) {
      const el = findElementById(order[next]);
      if (el) setStatusRef((next + 1) + "/" + order.length + " · " + el.type + " " + el.id + (el.hidden ? " (ซ่อน)" : ""), "ok");
    }
  }

  /**
   * Phase 6 canvas keyboard (focus not in a form field):
   *   ↑/↓/←/→ select prev/next · Alt+↑/↓ move earlier/later · Shift+arrows resize 1 mm
   *   (Ctrl/⌘+Shift 5 mm, Alt+Shift 0.5 mm) · Delete remove · Esc deselect.
   */
  function onCanvasKeyDown(e) {
    if (!isStudioCanvas() || !isDesignerPackage() || e.defaultPrevented) return;
    const t = e.target;
    const tag = (t && t.tagName) || "";
    if (tag === "INPUT" || tag === "TEXTAREA" || tag === "SELECT" || (t && t.isContentEditable)) return;
    if (t && t.closest && (t.closest("#jsonPane") || t.closest(".layers-panel"))) return;
    const pane = document.getElementById("designerStudioPane");
    if (pane && pane.classList.contains("hidden")) return;
    const hasSel = !!selectedElement();
    const key = e.key;

    if (key === "Escape" && hasSel) {
      e.preventDefault();
      clearElementSelection();
      renderAll();
      return;
    }
    if ((key === "Delete" || key === "Backspace") && hasSel && !e.ctrlKey && !e.metaKey) {
      e.preventDefault();
      const ids = getSelectedIdsInLayoutOrder();
      const all = ids.length ? ids : [selectedElementId];
      const deletable = all.filter((id) => { const el = findElementById(id); return el && !el.locked; });
      if (!deletable.length) {
        if (setStatusRef) setStatusRef("ชิ้นที่เลือกถูกล็อก (Layers) — ปลดล็อกก่อนลบ", "err");
        return;
      }
      if (deletable.length > 1) deleteElements(deletable);
      else deleteElement(deletable[0]);
      return;
    }
    if (key !== "ArrowUp" && key !== "ArrowDown" && key !== "ArrowLeft" && key !== "ArrowRight") return;
    if (!hasSel) {
      if (key === "ArrowDown" || key === "ArrowRight") {
        const host = document.getElementById("designerCanvas");
        if (host && host.contains(t)) {
          e.preventDefault();
          selectAdjacentElement(1);
        }
      }
      return;
    }
    e.preventDefault();
    const back = key === "ArrowUp" || key === "ArrowLeft";
    if (e.shiftKey) {
      const step = e.ctrlKey || e.metaKey ? 5 : e.altKey ? 0.5 : 1;
      if (key === "ArrowLeft" || key === "ArrowRight") nudgeSelectionSize(back ? -step : step, 0);
      else nudgeSelectionSize(0, back ? -step : step);
      return;
    }
    if (e.altKey && (key === "ArrowUp" || key === "ArrowDown")) {
      const el = selectedElement();
      if (el && el.locked) {
        if (setStatusRef) setStatusRef("ชิ้นนี้ถูกล็อก (Layers)", "err");
        return;
      }
      if (!moveElementInList(selectedElementId, back ? -1 : 1) && setStatusRef)
        setStatusRef("อยู่ต้น/ท้ายรายการแล้ว", "ok");
      return;
    }
    selectAdjacentElement(back ? -1 : 1);
  }

  /** Phase 6: delete the whole multi-selection as one undo step. */
  function deleteElements(ids) {
    const list = (ids || []).filter((id) => findElementById(id));
    if (!list.length) return;
    if (canvasTools) canvasTools.pushHistory();
    list.forEach((id) => deleteElement(id, { batch: true }));
    reflowElements();
    renderAll();
    if (setStatusRef) setStatusRef("ลบ " + list.length + " widget แล้ว", "ok");
  }

  function startGroupSplitDrag(e, groupId, metrics) {
    const gLoc = findElementLocation(groupId);
    if (!gLoc || !isGroup(gLoc.el)) return;
    if (canvasTools) canvasTools.pushHistory();
    const group = gLoc.el;
    const startX = e.clientX;
    const startSplit = Number(group.chrome && group.chrome.splitAtMm) || 14;
    function onMove(ev) {
      const dx = (ev.clientX - startX) / metrics.scale;
      setGroupSplitAtMm(group, startSplit + dx);
      renderCanvas();
    }
    function onUp() {
      document.removeEventListener("pointermove", onMove);
      document.removeEventListener("pointerup", onUp);
      suppressClick = true;
      setTimeout(() => { suppressClick = false; }, 0);
      renderAll();
      if (setStatusRef) {
        const mm = Number(group.chrome && group.chrome.splitAtMm) || 0;
        setStatusRef("ความกว้างคอลัมน์วันที่ " + mm + " mm", "ok");
      }
    }
    document.addEventListener("pointermove", onMove);
    document.addEventListener("pointerup", onUp);
  }

  function startStackSplitDrag(e, groupId, splitIndex, metrics) {
    const gLoc = findElementLocation(groupId);
    if (!gLoc || !isGroup(gLoc.el)) return;
    const kids = gLoc.el.children || [];
    if (splitIndex < 0 || splitIndex >= kids.length - 1) return;
    if (canvasTools) canvasTools.pushHistory();
    const above = kids[splitIndex];
    const below = kids[splitIndex + 1];
    const startY = e.clientY;
    const startAboveH = Number(above.box.hMm) || minHeightForElement(above);
    const startBelowH = Number(below.box.hMm) || minHeightForElement(below);
    const minA = minHeightForElement(above);
    const minB = minHeightForElement(below);
    const total = startAboveH + startBelowH;

    function onMove(ev) {
      const dy = (ev.clientY - startY) / metrics.scale;
      let nextAbove = startAboveH + dy;
      nextAbove = Math.max(minA, Math.min(total - minB, nextAbove));
      above.box.hMm = nextAbove;
      below.box.hMm = total - nextAbove;
      reflowElements();
      renderCanvas();
    }
    function onUp() {
      document.removeEventListener("pointermove", onMove);
      document.removeEventListener("pointerup", onUp);
      suppressClick = true;
      setTimeout(() => { suppressClick = false; }, 0);
      renderAll();
    }
    document.addEventListener("pointermove", onMove);
    document.addEventListener("pointerup", onUp);
  }

  /**
   * Insert element below selection inside a column stack (wrap into group if needed).
   * Soft-capped at MAX_GROUP_CHILDREN.
   */
  function insertElementInnerBelow(newEl) {
    ensureElements();
    promoteToDesignerIfNeeded();
    if (hemosheetLocked()) return;
    if (canvasTools) canvasTools.pushHistory();
    newEl.band = newEl.band || "content";
    newEl.place = "below";
    newEl.box = newEl.box || { xMm: 0, yMm: 0, wMm: 80, hMm: 40 };

    const selId = selectedElementId;
    const loc = selId ? findElementLocation(selId) : null;
    if (!loc) {
      newEl.place = "below";
      stateRef.draft.layout.elements.push(newEl);
      setSingleSelection(newEl.id);
      reflowElements();
      renderAll();
      if (setStatusRef) setStatusRef("ไม่มี selection — แทรกเป็นแถวนอก", "ok");
      return;
    }

    if (loc.parent && isGroup(loc.parent)) {
      if (loc.parent.children.length >= MAX_GROUP_CHILDREN) {
        if (setStatusRef)
          setStatusRef("คอลัมน์นี้มีครบ " + MAX_GROUP_CHILDREN + " ชิ้นแล้ว (inner stack max)", "err");
        return;
      }
      loc.parent.children.splice(loc.index + 1, 0, newEl);
      setSingleSelection(newEl.id);
      reflowElements();
      renderAll();
      if (setStatusRef) setStatusRef("แทรก inner below ใน column stack", "ok");
      return;
    }

    if (isGroup(loc.el)) {
      if ((loc.el.children || []).length >= MAX_GROUP_CHILDREN) {
        if (setStatusRef)
          setStatusRef("คอลัมน์นี้มีครบ " + MAX_GROUP_CHILDREN + " ชิ้นแล้ว (inner stack max)", "err");
        return;
      }
      loc.el.children = loc.el.children || [];
      loc.el.children.push(newEl);
      setSingleSelection(newEl.id);
      reflowElements();
      renderAll();
      if (setStatusRef) setStatusRef("แทรกท้าย column stack", "ok");
      return;
    }

    // Wrap selected leaf into a new group and append newEl.
    const selected = loc.el;
    const groupId = "grp_" + Math.random().toString(36).slice(2, 7);
    const group = {
      id: groupId,
      type: "group",
      direction: "column",
      band: resolveBand(selected) || "content",
      place: selected.place || "below",
      manualWidth: !!selected.manualWidth,
      box: {
        xMm: 0,
        yMm: 0,
        wMm: Number(selected.box && selected.box.wMm) || 80,
        hMm: Number(selected.box && selected.box.hMm) || 40,
      },
      chrome: { border: "none" },
      children: [selected, newEl],
    };
    selected.place = "below";
    loc.list[loc.index] = group;
    setSingleSelection(newEl.id);
    stateRef.draft.manifest.layoutMode = "designer";
    reflowElements();
    renderAll();
    if (setStatusRef) setStatusRef("สร้าง column stack + แทรก inner below", "ok");
  }

  /**
   * Wrap current multi/single selection into a bordered group (outer print frame).
   * Child chrome.border is forced to none so only the outer frame shows.
   */
  function wrapSelectionInFrame() {
    ensureElements();
    promoteToDesignerIfNeeded();
    if (hemosheetLocked()) return;
    const ids = getSelectedIdsInLayoutOrder();
    if (!ids.length) {
      if (setStatusRef) setStatusRef("เลือกอย่างน้อย 1 block ก่อนห่อกรอบ", "err");
      return;
    }

    const roots = stateRef.draft.layout.elements || [];
    const picked = [];
    const indexes = [];
    for (let i = 0; i < ids.length; i++) {
      const loc = findElementLocation(ids[i]);
      if (!loc || loc.parent) {
        if (setStatusRef)
          setStatusRef("ห่อกรอบได้เฉพาะแถวนอก (ยังไม่รองรับชิ้นใน stack ซ้อน)", "err");
        return;
      }
      if (isGroup(loc.el)) {
        if (setStatusRef) setStatusRef("เลือก leaf blocks — อย่าเลือก group ซ้อน", "err");
        return;
      }
      picked.push(loc.el);
      indexes.push(loc.index);
    }
    if (picked.length > MAX_GROUP_CHILDREN) {
      if (setStatusRef) setStatusRef("เกิน max " + MAX_GROUP_CHILDREN + " ชิ้นต่อกรอบ", "err");
      return;
    }

    indexes.sort((a, b) => a - b);
    for (let i = 1; i < indexes.length; i++) {
      if (indexes[i] !== indexes[i - 1] + 1) {
        if (setStatusRef) setStatusRef("เลือกบล็อกติดกันในแถวนอกเท่านั้น", "err");
        return;
      }
    }

    if (canvasTools) canvasTools.pushHistory();
    const start = indexes[0];
    const band = resolveBand(picked[0]) || "content";
    const groupId = "frame_" + Math.random().toString(36).slice(2, 7);
    const children = picked.map((el) => {
      el.chrome = el.chrome || {};
      el.chrome.border = "none";
      el.place = "below";
      return el;
    });
    const group = {
      id: groupId,
      type: "group",
      direction: "column",
      band,
      place: "below",
      box: {
        xMm: 0,
        yMm: 0,
        wMm: Number(picked[0].box && picked[0].box.wMm) || 194,
        hMm: 40,
      },
      chrome: { border: "thin", headerFill: "#ffffff" },
      children,
    };
    roots.splice(start, picked.length, group);
    setSingleSelection(groupId);
    stateRef.draft.manifest.layoutMode = "designer";
    reflowElements();
    renderAll();
    if (setStatusRef)
      setStatusRef("ห่อ " + picked.length + " ชิ้นในกรอบนอก (group.chrome.border=thin)", "ok");
  }

  /** Phase 6: types whose chrome.headerFill paints the block (Studio + PDF). */
  const HEADER_FILL_TYPES = ["box-text", "field-row", "data-grid"];
  const HEADER_FILL_DEFAULT = { "box-text": "#c8b8e8", "field-row": "#ffffff", "data-grid": "#c8b8e8" };

  /** Elements the generic Layout / Appearance / Size groups edit: the whole selection. */
  function inspectorTargets(primary) {
    if (selectedElementIds.size <= 1) return [primary];
    const out = [];
    selectedElementIds.forEach((id) => {
      const e = findElementById(id);
      if (e && out.indexOf(e) < 0) out.push(e);
    });
    if (out.indexOf(primary) < 0) out.unshift(primary);
    return out;
  }

  /** One undo step for an edit applied to every target. */
  function editTargets(targets, fn, reflow) {
    if (canvasTools) canvasTools.pushHistory();
    targets.forEach(fn);
    if (reflow !== false) reflowElements();
    renderAll();
  }

  function mixedSelect(labelText, options, values, onPick) {
    const kit = global.DesignerInspectorKit;
    const m = kit ? kit.mixed(values) : { mixed: false, value: values[0] };
    const lab = document.createElement("label");
    lab.textContent = labelText;
    const sel = document.createElement("select");
    if (m.mixed) {
      const o = document.createElement("option");
      o.value = "";
      o.textContent = kit.MIXED;
      o.selected = true;
      o.disabled = true;
      sel.appendChild(o);
    }
    options.forEach(([v, t]) => {
      const o = document.createElement("option");
      o.value = v;
      o.textContent = t;
      if (!m.mixed && String(m.value) === v) o.selected = true;
      sel.appendChild(o);
    });
    sel.addEventListener("change", () => {
      if (sel.value) onPick(sel.value);
    });
    lab.appendChild(sel);
    return lab;
  }

  function mixedCheck(labelText, values, onSet) {
    const kit = global.DesignerInspectorKit;
    const m = kit ? kit.mixed(values) : { mixed: false, value: values[0] };
    const lab = document.createElement("label");
    lab.className = "check-lab";
    const cb = document.createElement("input");
    cb.type = "checkbox";
    cb.checked = !m.mixed && !!m.value;
    cb.indeterminate = m.mixed;
    if (m.mixed) cb.setAttribute("aria-checked", "mixed");
    cb.addEventListener("change", () => onSet(cb.checked));
    lab.appendChild(cb);
    lab.appendChild(document.createTextNode(labelText + (m.mixed ? " (Mixed)" : "")));
    return lab;
  }

  function mixedNumber(labelText, values, attrs, onSet) {
    const kit = global.DesignerInspectorKit;
    const m = kit ? kit.mixed(values) : { mixed: false, value: values[0] };
    const lab = document.createElement("label");
    lab.textContent = labelText;
    const input = document.createElement("input");
    input.type = "number";
    Object.keys(attrs || {}).forEach((k) => { input[k] = attrs[k]; });
    if (m.mixed) {
      input.value = "";
      input.placeholder = kit.MIXED;
    } else {
      input.value = m.value == null ? "" : String(m.value);
    }
    input.addEventListener("change", () => {
      if (input.value === "") return;
      const v = Number(input.value);
      if (Number.isFinite(v)) onSet(v);
    });
    lab.appendChild(input);
    return lab;
  }

  /** Rebuild the inspector, then add Figma-like number scrub / arrow nudge to every number field. */
  function renderInspector() {
    renderInspectorPanel();
    const kit = global.DesignerInspectorKit;
    if (kit && elsRef && elsRef.inspector) kit.enhanceNumbers(elsRef.inspector);
    applyInspectorLock();
  }

  /** Phase 6 Layers lock: the inspector of a locked element is read-only (unlock button on top). */
  function applyInspectorLock() {
    const insp = elsRef && elsRef.inspector;
    const el = selectedElement();
    if (!insp || !el || !el.locked || stateRef.selectedKey || selectedElementIds.size > 1) return;
    insp.querySelectorAll("input, select, textarea, button").forEach((n) => { n.disabled = true; });
    const note = document.createElement("div");
    note.className = "insp-locked";
    note.setAttribute("role", "note");
    note.textContent = "🔒 ล็อกอยู่ (Layers) — แก้/ลาก/ลบไม่ได้ ";
    const unlock = document.createElement("button");
    unlock.type = "button";
    unlock.textContent = "ปลดล็อก";
    unlock.addEventListener("click", () => setLayerFlag(el.id, "locked", false));
    note.appendChild(unlock);
    insp.insertBefore(note, insp.firstChild);
  }

  function renderInspectorPanel() {
    const insp = elsRef.inspector;
    if (!insp || !isStudioCanvas()) return;
    insp.innerHTML = "";

    if (stateRef.selectedKey === "page") {
      renderPageInspector(insp);
      return;
    }
    if (stateRef.selectedKey === "labels") {
      insp.innerHTML = "<p class=\"muted\">ใช้แท็บ JSON → labels สำหรับข้อความละเอียด</p>";
      return;
    }

    const el = selectedElement();
    if (!el) {
      insp.innerHTML = "<p class=\"muted\">คลิก block บน canvas · Shift+คลิกเลือกหลายชิ้น · Add to library</p>";
      return;
    }

    const kit = global.DesignerInspectorKit;
    const targets = inspectorTargets(el);
    const multi = targets.length > 1;

    const head = document.createElement("div");
    head.className = "insp-head";
    head.innerHTML = multi
      ? `<strong>${targets.length} selected</strong> <span class="muted">${escapeHtml(el.type)} · ${escapeHtml(el.id)} …</span>`
      : `<strong>${escapeHtml(el.type)}</strong> <span class="muted">${escapeHtml(el.id)}</span>`;
    insp.appendChild(head);

    if (multi) {
      const multiNote = document.createElement("p");
      multiNote.className = "muted";
      multiNote.textContent = "ค่าที่ต่างกันแสดงเป็น Mixed · แก้ตรงนี้ = แก้ทุกชิ้นที่เลือก · Shift+คลิกเพิ่ม/ถอด · Add to library จะบันทึกเป็น Fragment";
      insp.appendChild(multiNote);
    }

    const del = document.createElement("button");
    del.type = "button";
    del.className = "danger-btn";
    del.textContent = multi ? "ลบ " + targets.length + " widget" : "ลบ widget";
    del.addEventListener("click", () => {
      if (multi) deleteElements(targets.map((t) => t.id));
      else deleteElement(el.id);
    });
    insp.appendChild(del);

    // ── Layout ──────────────────────────────────────────────
    const layout = kit ? kit.section(insp, "layout", "Layout · การวาง", true) : insp;

    layout.appendChild(mixedSelect(
      "วาง (place)",
      [["below", "ต่อล่าง"], ["beside", "ต่อข้าง"]],
      targets.map((t) => String(t.place || "below")),
      (v) => editTargets(targets, (t) => { t.place = v; })));

    layout.appendChild(mixedSelect(
      "โซนหน้า (band)",
      [
        ["content", "Content (ไหลหลายหน้า)"],
        ["header", "Header (ซ้ำทุกหน้า)"],
        ["super-header", "Super header (ชื่อรายงาน ฯลฯ)"],
        ["footer", "Footer (ซ้ำทุกหน้า)"],
        ["super-footer", "Super footer (Page of ฯลฯ)"],
      ],
      targets.map((t) => resolveBand(t)),
      (v) => editTargets(targets, (t) => { t.band = v; })));
    const bandHint = document.createElement("p");
    bandHint.className = "muted";
    bandHint.textContent = "Header/Footer ซ้ำทุกหน้า · Content เกินสูงสุดจะเปิดหน้าถัดไปอัตโนมัติ";
    layout.appendChild(bandHint);

    layout.appendChild(mixedCheck(
      " ชิดล่างโซนเนื้อหา (snap footer เมื่อมีที่ว่าง)",
      targets.map((t) => {
        const v = String((t.chrome && t.chrome.vAlign) || "top").toLowerCase();
        return v === "bottom" || v === "end";
      }),
      (on) => editTargets(targets, (t) => {
        t.chrome = t.chrome || {};
        if (on) t.chrome.vAlign = "bottom";
        else delete t.chrome.vAlign;
      })));

    if (!multi && !isDenseHemosheetSection(el)) {
      const omitLab = document.createElement("label");
      omitLab.textContent = "ซ่อนเมื่อข้อมูลว่าง (omitWhenEmpty)";
      const omitIn = document.createElement("input");
      omitIn.type = "text";
      omitIn.placeholder = "ว่าง = แสดงตลอด (เช่น thaiur.dialysis.showHd)";
      omitIn.value = el.omitWhenEmpty || "";
      attachBindPicker(omitIn);
      omitIn.addEventListener("change", () => {
        if (canvasTools) canvasTools.pushHistory();
        const v = omitIn.value.trim();
        if (v) el.omitWhenEmpty = v;
        else delete el.omitWhenEmpty;
        renderAll();
      });
      omitLab.appendChild(omitIn);
      layout.appendChild(omitLab);
    }

    if (!multi && el.type === "group") {
      const gHint = document.createElement("p");
      gHint.className = "muted";
      gHint.textContent =
        "Group = กรอบห่อลูก " +
        ((el.children && el.children.length) || 0) +
        " ชิ้น · เปิดเส้นขอบตรงนี้เพื่อตีกรอบนอกสุดแม้ลูกเป็น border:none";
      layout.appendChild(gHint);

      const dirLab = document.createElement("label");
      dirLab.textContent = "ทิศทางลูกใน Group (direction)";
      const dirSel = document.createElement("select");
      [["column", "แนวตั้ง (column)"], ["row", "แนวนอน (row)"]].forEach(([val, txt]) => {
        const o = document.createElement("option");
        o.value = val;
        o.textContent = txt;
        if (String(el.direction || "column").toLowerCase() === val) o.selected = true;
        dirSel.appendChild(o);
      });
      dirSel.addEventListener("change", () => {
        if (canvasTools) canvasTools.pushHistory();
        el.direction = dirSel.value;
        reflowElements();
        renderAll();
      });
      dirLab.appendChild(dirSel);
      layout.appendChild(dirLab);

      const splitLab = document.createElement("label");
      splitLab.textContent = "splitAtMm (คอลัมน์วันที่)";
      const splitIn = document.createElement("input");
      splitIn.type = "number";
      splitIn.min = "0";
      splitIn.step = "0.5";
      splitIn.value = String((el.chrome && el.chrome.splitAtMm) || 0);
      splitIn.title = "0 = ไม่มีเส้นแบ่ง · หรือลากเส้นตั้งบนแคนวาส";
      splitIn.addEventListener("change", () => {
        if (canvasTools) canvasTools.pushHistory();
        el.chrome = el.chrome || {};
        const v = Number(splitIn.value);
        if (!(v > 0)) delete el.chrome.splitAtMm;
        else setGroupSplitAtMm(el, v);
        renderAll();
      });
      splitLab.appendChild(splitIn);
      layout.appendChild(splitLab);
    }

    const btnRow = document.createElement("div");
    btnRow.className = "insp-btn-row";
    const wrapBtn = document.createElement("button");
    wrapBtn.type = "button";
    wrapBtn.textContent = "ห่อ selection เป็นกรอบนอก (frame)";
    wrapBtn.title = "สร้าง group ขอบ thin รอบชิ้นที่เลือก และปิดขอบลูก";
    wrapBtn.addEventListener("click", () => {
      wrapSelectionInFrame();
    });
    btnRow.appendChild(wrapBtn);

    const fitBtn = document.createElement("button");
    fitBtn.type = "button";
    fitBtn.textContent = "กว้างพอดีขอบ (auto width)";
    fitBtn.addEventListener("click", () => {
      editTargets(targets, (t) => { t.manualWidth = false; });
    });
    btnRow.appendChild(fitBtn);

    if (!multi) {
      const fillRowBtn = document.createElement("button");
      fillRowBtn.type = "button";
      fillRowBtn.textContent = "กว้างเต็มแถว (fill row)";
      fillRowBtn.title = "ขยาย block นี้ให้เต็มพื้นที่แนวนอนที่เหลือในแถว";
      fillRowBtn.addEventListener("click", () => {
        if (canvasTools) canvasTools.pushHistory();
        const m = pageMetrics();
        el.box.wMm = maxWidthInRow(el, m.contentW, m.margins, m.gaps, m.scale);
        el.manualWidth = true;
        reflowElements();
        renderAll();
      });
      btnRow.appendChild(fillRowBtn);
    }
    layout.appendChild(btnRow);

    // ── Appearance ─────────────────────────────────────────
    const look = kit ? kit.section(insp, "appearance", "Appearance · เส้น / สี", true) : insp;
    look.appendChild(mixedCheck(
      !multi && el.type === "group" ? " กรอบนอก section (พิมพ์ได้ — ลูกปิดขอบเองได้)" : " เส้นขอบ block",
      targets.map((t) => borderOn(t.chrome)),
      (on) => editTargets(targets, (t) => {
        t.chrome = t.chrome || {};
        t.chrome.border = on ? "thin" : "none";
      }, false)));

    const fillTargets = targets.filter((t) => HEADER_FILL_TYPES.indexOf(String(t.type)) >= 0);
    if (kit && fillTargets.length) {
      const fills = kit.mixed(fillTargets.map((t) => (t.chrome && t.chrome.headerFill) || ""));
      look.appendChild(kit.colorField({
        label: fillTargets.length === targets.length ? "สีพื้น (headerFill)" : "สีพื้น (headerFill · " + fillTargets.length + " ชิ้น)",
        value: fills.value,
        mixed: fills.mixed,
        previewHex: HEADER_FILL_DEFAULT[String(fillTargets[0].type)] || "#ffffff",
        tokens: [["$branding.sectionHeaderBackground", "Branding"], ["", "Default"]],
        onChange: (v) => editTargets(fillTargets, (t) => {
          t.chrome = t.chrome || {};
          if (v) t.chrome.headerFill = v;
          else delete t.chrome.headerFill;
        }, false),
      }));
    }

    if (multi) {
      look.appendChild(mixedNumber(
        "fontSize (pt)",
        targets.map((t) => (t.chrome && t.chrome.fontSize != null ? Number(t.chrome.fontSize) : null)),
        { step: "0.5", min: "4" },
        (v) => editTargets(targets, (t) => {
          t.chrome = t.chrome || {};
          t.chrome.fontSize = v;
        }, false)));
    }

    // ── Content (type-specific) ────────────────────────────
    if (!multi) {
      const typeBody = kit ? kit.section(insp, "content:" + el.type, "Content · " + el.type, true) : insp;
      if (el.type === "config-table") renderTableInspector(typeBody, el);
      if (el.type === "data-grid") renderDataGridInspector(typeBody, el);
      if (el.type === "header") renderHeaderInspector(typeBody, el);
      if (el.type === "box-text") renderBoxTextInspector(typeBody, el);
      if (el.type === "field-row") renderFieldRowInspector(typeBody, el);
      if (el.type === "narrative") renderNarrativeInspector(typeBody, el);
      if (el.type === "page-of") renderPageOfInspector(typeBody, el);
      if (!typeBody.childNodes.length && typeBody.parentNode && typeBody.parentNode.parentNode === insp)
        insp.removeChild(typeBody.parentNode);
    } else {
      const note = document.createElement("p");
      note.className = "muted";
      note.textContent = "รายละเอียดเฉพาะชนิด (คอลัมน์ / ข้อความ / binding) แก้ได้เมื่อเลือกชิ้นเดียว";
      insp.appendChild(note);
    }

    // ── Size ───────────────────────────────────────────────
    const size = kit ? kit.section(insp, "size", "Size · ขนาด (mm)", !multi) : insp;
    if (!multi) {
      renderBoxFields(size, el);
    } else {
      size.appendChild(mixedNumber(
        "box.hMm",
        targets.map((t) => (t.box ? Number(t.box.hMm) || 0 : 0)),
        { step: "0.5", min: String(MIN_BOX_TEXT_H) },
        (v) => editTargets(targets, (t) => {
          t.box = t.box || {};
          t.box.hMm = Math.max(minHeightForElement(t), v);
        })));
    }

    // ── Advanced layout (collapsible, default closed) ──────
    if (!multi && !isDenseHemosheetSection(el)) {
      const adv = kit ? kit.section(insp, "advanced", "ขั้นสูง · Advanced layout", false) : insp;
      const setChrome = (key, val) => {
        if (canvasTools) canvasTools.pushHistory();
        el.chrome = el.chrome || {};
        if (val === undefined || val === null || val === "" || val === false) delete el.chrome[key];
        else el.chrome[key] = val;
        reflowElements();
        renderAll();
      };
      const addAdvSelect = (label, key, options) => {
        const lab = document.createElement("label");
        lab.textContent = label;
        const sel = document.createElement("select");
        options.forEach(([v, txt]) => {
          const o = document.createElement("option");
          o.value = v;
          o.textContent = txt;
          if (String((el.chrome && el.chrome[key]) || "") === v) o.selected = true;
          sel.appendChild(o);
        });
        sel.addEventListener("change", () => setChrome(key, sel.value || undefined));
        lab.appendChild(sel);
        adv.appendChild(lab);
      };
      const addAdvNum = (label, key, step, min, max, isInt) => {
        const lab = document.createElement("label");
        lab.textContent = label;
        const inp = document.createElement("input");
        inp.type = "number";
        inp.step = step || "0.5";
        if (min != null) inp.min = String(min);
        if (max != null) inp.max = String(max);
        inp.placeholder = "auto";
        const cur = el.chrome && el.chrome[key];
        inp.value = cur != null ? String(cur) : "";
        inp.addEventListener("change", () => {
          const raw = inp.value.trim();
          if (!raw) { setChrome(key, undefined); return; }
          const n = isInt ? parseInt(raw, 10) : Number(raw);
          setChrome(key, Number.isFinite(n) ? n : undefined);
        });
        lab.appendChild(inp);
        adv.appendChild(lab);
      };
      const addAdvBool = (label, key) => {
        const lab = document.createElement("label");
        lab.className = "chk-row";
        const ck = document.createElement("input");
        ck.type = "checkbox";
        ck.checked = !!(el.chrome && el.chrome[key]);
        ck.addEventListener("change", () => setChrome(key, ck.checked ? true : undefined));
        lab.appendChild(ck);
        lab.appendChild(document.createTextNode(" " + label));
        adv.appendChild(lab);
      };

      addAdvSelect("สไตล์ฟอร์ม (chrome.style)", "style", [["", "default"], ["thaiur", "thaiur (dense 0.4pt)"]]);
      addAdvNum("ระยะบน (padTopPt, pt)", "padTopPt", "0.5", 0, 72, false);
      addAdvBool("ขยายตามเนื้อหา (grow)", "grow");
      addAdvBool("ตัวดันช่องว่าง (spacer)", "spacer");
      addAdvSelect("บาลานซ์คอลัมน์ (balance)", "balance", [["", "none"], ["column", "column"]]);
      addAdvNum("เผื่อระยะงบหน้า (budgetSlackMm, mm)", "budgetSlackMm", "0.5", 0, 80, false);

      const wrLab = document.createElement("label");
      wrLab.textContent = "เผื่อบรรทัดห่อข้อความ (wrapReserveBind)";
      const wrIn = document.createElement("input");
      wrIn.type = "text";
      wrIn.placeholder = "bind path (optional)";
      wrIn.value = (el.chrome && el.chrome.wrapReserveBind) || "";
      attachBindPicker(wrIn);
      wrIn.addEventListener("change", () => setChrome("wrapReserveBind", wrIn.value.trim() || undefined));
      wrLab.appendChild(wrIn);
      adv.appendChild(wrLab);

      if (el.type === "config-table" || el.type === "data-grid") {
        addAdvBool("ตัดข้อความเกินด้วย … โดยตั้งใจ (ellipsisByDesign)", "ellipsisByDesign");
        addAdvNum("จำนวนบรรทัดสูงสุดในเซลล์ (cellMaxLines)", "cellMaxLines", "1", 1, 20, true);
      }
    }

    // qe11: honest inspector — dense clinical-03 C# sections are drawn by the C# form, which ignores
    // placement beside, width, height, snap, border and (except the dialysis table) header fill.
    if (targets.length && targets.every(isDenseHemosheetSection)) markDenseHemosheetInspector(insp);
  }

  function isDenseHemosheetSection(t) {
    if (!t || String(t.type) !== "dense") return false;
    const w = String(t.widget || "");
    return w.indexOf("hemosheet-default.") === 0 || w.indexOf("hemosheet-thaiur.") === 0 || w.indexOf("hemosheet-rama.") === 0;
  }

  function markDenseHemosheetInspector(insp) {
    const note = document.createElement("p");
    note.className = "muted insp-dense-note";
    note.textContent = "ส่วนนี้วาดด้วยฟอร์ม C# ทั้งก้อน — ย้ายลำดับ / ซ่อน / ลบได้ แต่ขนาด ความกว้าง วางต่อข้าง ชิดล่าง และเส้นขอบ ไม่มีผลกับการพิมพ์ (ความสูงคำนวณจากเนื้อหา C#)";
    const head = insp.querySelector(".insp-head");
    if (head && head.nextSibling) insp.insertBefore(note, head.nextSibling);
    else insp.appendChild(note);

    const ineffective = ["วาง (place)", "ชิดล่างโซนเนื้อหา", "เส้นขอบ block", "box.hMm", "box.wMm", "box.xMm", "box.yMm"];
    insp.querySelectorAll("label, .kit-field, .insp-field").forEach((lab) => {
      const text = (lab.textContent || "").trim();
      if (!ineffective.some((k) => text.indexOf(k) === 0 || text.indexOf(k) >= 0 && k.indexOf("box.") === 0)) return;
      lab.querySelectorAll("input, select").forEach((c) => { c.disabled = true; });
      lab.style.opacity = "0.55";
      lab.title = "ไม่มีผลกับส่วน C# นี้";
      if (!lab.querySelector(".insp-noeffect")) {
        const tag = document.createElement("span");
        tag.className = "muted insp-noeffect";
        tag.textContent = " (ไม่มีผล)";
        lab.appendChild(tag);
      }
    });
    insp.querySelectorAll("button").forEach((b) => {
      const t = (b.textContent || "").trim();
      if (t === "กว้างพอดีขอบ (auto width)" || t === "กว้างเต็มแถว (fill row)" || t.indexOf("ห่อ selection") === 0) {
        b.disabled = true;
        b.title = "ไม่มีผลกับส่วน C# นี้";
        b.style.opacity = "0.55";
      }
    });
  }

  function resolveBoxText(el, data) {
    if (Array.isArray(el.items) && el.items.length) {
      return el.items.map((item) => formatBoxTextItemPlain(item, data)).filter(Boolean).join("  ");
    }
    if (el.bind && data && global.HeaderLayoutEngine) {
      const v = applyFormat(global.HeaderLayoutEngine.readAt(data, el.bind), el.format);
      if (v != null && String(v).trim() !== "") return String(applyAffix(String(v), el.prefix, el.suffix));
    }
    // HEM-1074 Phase 3 (= C# ResolveText): text of a bound box is the fallback (no prefix / suffix).
    return el.bind ? (el.text || "") : String(applyAffix(el.text || "", el.prefix, el.suffix) || "");
  }

  function applyAffix(value, prefix, suffix) {
    const H = global.HeaderLayoutEngine;
    if (H && H.applyAffix) return H.applyAffix(value, prefix, suffix);
    if (value == null || String(value).trim() === "" || (!prefix && !suffix)) return value;
    return String(prefix || "") + String(value) + String(suffix || "");
  }

  function applyFormat(value, format) {
    return format && global.HeaderLayoutEngine && global.HeaderLayoutEngine.applyBindFormat
      ? global.HeaderLayoutEngine.applyBindFormat(value, format)
      : value;
  }

  function resolveBoxItemValue(bind, text, data, format, prefix, suffix) {
    if (bind && data && global.HeaderLayoutEngine) {
      const v = applyFormat(global.HeaderLayoutEngine.readAt(data, bind), format);
      if (v != null && String(v).trim() !== "") return String(applyAffix(String(v), prefix, suffix));
    }
    if (!(text && String(text).trim())) return "";
    return bind ? String(text) : String(applyAffix(String(text), prefix, suffix));
  }

  function formatBoxTextItemPlain(item, data) {
    const parts = [];
    const v1 = resolveBoxItemValue(item.bind, item.text, data, item.format, item.prefix, item.suffix);
    const v2 = resolveBoxItemValue(item.bind2, item.text2, data, item.format, item.prefix, item.suffix);
    if (item.label) parts.push(String(item.label).trim());
    if (v1) parts.push(v1);
    if (item.label2) parts.push(String(item.label2).trim());
    if (v2) parts.push(v2);
    return parts.join(" ");
  }

  function appendBoxTextItemSpans(host, item, data) {
    function addLabel(text) {
      if (!text) return;
      const s = document.createElement("span");
      s.className = "cfg-box-text-label";
      s.textContent = String(text).trimEnd() + " ";
      host.appendChild(s);
    }
    function addValue(text) {
      if (!text) return;
      const s = document.createElement("span");
      s.className = "cfg-box-text-value";
      s.textContent = text;
      host.appendChild(s);
    }
    addLabel(item.label);
    addValue(resolveBoxItemValue(item.bind, item.text, data, item.format, item.prefix, item.suffix));
    addLabel(item.label2);
    addValue(resolveBoxItemValue(item.bind2, item.text2, data, item.format, item.prefix, item.suffix));
    if (!host.childNodes.length) host.textContent = "\u00A0";
  }

  function renderBoxTextHtml(el, data, scale, groupId) {
    const root = document.createElement("div");
    root.className = "cfg-box-text" + (borderOn(el.chrome) ? "" : " cfg-no-border");
    const fill = (el.chrome && el.chrome.headerFill) || "#c8b8e8";
    if (String(fill).indexOf("$") !== 0) root.style.background = fill;
    else root.style.background = "#c8b8e8";
    const fs = (el.chrome && el.chrome.fontSize) || 7.5;
    root.style.fontSize = (fs * (scale / 2.5)).toFixed(1) + "px";
    root.style.height = "100%";

    if (Array.isArray(el.items) && el.items.length) {
      root.classList.add("cfg-box-text-multi");
      if (segmentBorderOn(el.chrome) && !(groupSplitMm(groupId) > 0))
        root.classList.add("cfg-segment-split");
      el.items.forEach((item) => {
        const seg = document.createElement("div");
        seg.className = "cfg-box-text-item";
        const flex = item.flex != null && Number(item.flex) > 0 ? Number(item.flex) : 1;
        seg.style.flex = String(flex);
        const align = String(item.align || "left").toLowerCase();
        seg.style.justifyContent =
          align === "right" ? "flex-end" : align === "center" ? "center" : "flex-start";
        seg.style.textAlign = align;
        appendBoxTextItemSpans(seg, item, data);
        root.appendChild(seg);
      });
      applyGroupSplitGutter(root, groupId, scale);
      return root;
    }

    root.style.textAlign = el.align || "center";
    root.style.justifyContent =
      el.align === "left" ? "flex-start" : el.align === "right" ? "flex-end" : "center";
    root.textContent = resolveBoxText(el, data) || "\u00A0";
    return root;
  }

  function fieldOptionSelected(bound, opt) {
    if (bound == null || String(bound).trim() === "") return false;
    const raw = String(bound).trim().toLowerCase();
    if (opt.value != null && String(opt.value).trim().toLowerCase() === raw) return true;
    if (opt.label != null && String(opt.label).trim().toLowerCase() === raw) return true;
    const match = Array.isArray(opt.match) ? opt.match : [];
    return match.some((m) => m != null && String(m).trim().toLowerCase() === raw);
  }

  function resolveFieldSegmentValue(seg, data) {
    // HEM-1074 Phase 3: text segments follow the PDF rules (format, prefix / suffix, emptyText).
    if (String(seg.kind || "text").toLowerCase() !== "options" && global.HeaderLayoutEngine
      && global.HeaderLayoutEngine.resolveSegmentText)
      return global.HeaderLayoutEngine.resolveSegmentText(seg, data);
    if (seg.bind && data && global.HeaderLayoutEngine) {
      const raw = global.HeaderLayoutEngine.readAt(data, seg.bind);
      const v = String(seg.kind || "text") === "options" ? raw : applyFormat(raw, seg.format);
      if (v != null && String(v).trim() !== "") return String(v);
    }
    return seg.text && String(seg.text).trim() ? String(seg.text) : "";
  }

  function renderFieldRowHtml(el, data, scale, groupId) {
    const root = document.createElement("div");
    root.className = "cfg-field-row" + (borderOn(el.chrome) ? "" : " cfg-no-border");
    const fill = (el.chrome && el.chrome.headerFill) || "#ffffff";
    if (String(fill).indexOf("$") !== 0) root.style.background = fill;
    else root.style.background = "#ffffff";
    const fs = (el.chrome && el.chrome.fontSize) || 8;
    root.style.fontSize = (fs * (scale / 2.5)).toFixed(1) + "px";
    root.style.height = "100%";

    const segments = Array.isArray(el.segments) ? el.segments : [];
    if (!segments.length) {
      root.textContent = "\u00A0";
      return root;
    }

    if (segmentBorderOn(el.chrome) && !(groupSplitMm(groupId) > 0))
      root.classList.add("cfg-segment-split");

    segments.forEach((seg) => {
      const cell = document.createElement("div");
      cell.className = "cfg-field-row-seg";
      const flex = seg.flex != null && Number(seg.flex) > 0 ? Number(seg.flex) : 1;
      cell.style.flex = String(flex);
      const align = String(seg.align || "left").toLowerCase();
      cell.style.justifyContent =
        align === "right" ? "flex-end" : align === "center" ? "center" : "flex-start";
      cell.style.textAlign = align;

      const kind = String(seg.kind || "text").toLowerCase();
      if (kind === "options") {
        if (seg.label) {
          const lab = document.createElement("span");
          lab.className = "cfg-box-text-label";
          lab.textContent = String(seg.label).trimEnd() + " ";
          cell.appendChild(lab);
        }
        const bound = resolveFieldSegmentValue(seg, data);
        const opts = Array.isArray(seg.options) ? seg.options : [];
        opts.forEach((opt, i) => {
          const on = fieldOptionSelected(bound, opt || {});
          const s = document.createElement("span");
          s.className = on ? "cfg-box-text-value" : "cfg-box-text-label";
          const label = (opt && (opt.label || opt.value)) || "";
          s.textContent = (on ? "[✓] " : "[ ] ") + label + (i < opts.length - 1 ? "  " : "");
          cell.appendChild(s);
        });
      } else {
        if (seg.label) {
          const lab = document.createElement("span");
          lab.className = "cfg-box-text-label";
          lab.textContent = String(seg.label).trimEnd() + " ";
          cell.appendChild(lab);
        }
        const val = resolveFieldSegmentValue(seg, data);
        const s = document.createElement("span");
        if (val) {
          s.className = "cfg-box-text-value";
          s.textContent = val;
        } else {
          s.className = "cfg-box-text-label";
          s.textContent = seg.blankLine === false ? "\u00A0" : "........................";
        }
        cell.appendChild(s);
      }
      if (!cell.childNodes.length) cell.textContent = "\u00A0";
      root.appendChild(cell);
    });
    applyGroupSplitGutter(root, groupId, scale);
    return root;
  }


  // qe11: generic editors for the element/segment layout properties (no element-id rules in the engine).
  function qe11PropInput(obj, key, label, kind, choices, onDone) {
    const lab = document.createElement("label");
    lab.className = kind === "bool" ? "chk-row" : "";
    lab.style.marginRight = "6px";
    const cur = obj[key];
    let inp;
    if (kind === "bool") {
      inp = document.createElement("input");
      inp.type = "checkbox";
      inp.checked = cur === true;
      lab.appendChild(inp);
      lab.appendChild(document.createTextNode(" " + label));
    } else if (kind === "select") {
      lab.appendChild(document.createTextNode(label + " "));
      inp = document.createElement("select");
      [""].concat(choices).forEach((v) => {
        const o = document.createElement("option");
        o.value = v;
        o.textContent = v === "" ? "(default)" : v;
        if (String(cur == null ? "" : cur) === v) o.selected = true;
        inp.appendChild(o);
      });
      lab.appendChild(inp);
    } else {
      lab.appendChild(document.createTextNode(label + " "));
      inp = document.createElement("input");
      inp.type = kind === "number" ? "number" : "text";
      if (kind === "number") inp.step = "0.1";
      inp.style.width = kind === "number" ? "56px" : "80px";
      inp.value = cur == null ? "" : String(cur);
      lab.appendChild(inp);
    }
    inp.title = key;
    inp.addEventListener("change", () => {
      if (canvasTools) canvasTools.pushHistory();
      if (kind === "bool") {
        if (inp.checked) obj[key] = true; else delete obj[key];
      } else if (kind === "number") {
        const n = Number(inp.value);
        if (inp.value.trim() === "" || !isFinite(n)) delete obj[key]; else obj[key] = n;
      } else if (inp.value === "") {
        delete obj[key];
      } else {
        obj[key] = inp.value;
      }
      onDone();
    });
    return lab;
  }

  function qe11PropBox(title, obj, props, onDone) {
    const det = document.createElement("details");
    det.className = "qe11-props";
    const sum = document.createElement("summary");
    sum.textContent = title;
    det.appendChild(sum);
    const row = document.createElement("div");
    row.className = "col-row";
    row.style.flexWrap = "wrap";
    props.forEach((p) => row.appendChild(qe11PropInput(obj, p[0], p[1] || p[0], p[2], p[3], onDone)));
    det.appendChild(row);
    return det;
  }

  function renderFieldRowInspector(insp, el) {
    const tip = document.createElement("p");
    tip.className = "muted";
    tip.textContent =
      "Field row — segments เป็น options (checkbox) หรือ text (เส้นจุดเมื่อว่าง). ค่าว่าง = ฟอร์มเปล่า";
    insp.appendChild(tip);

    const fsLab = document.createElement("label");
    fsLab.textContent = "fontSize";
    const fsIn = document.createElement("input");
    fsIn.type = "number";
    fsIn.step = "0.5";
    fsIn.value = String((el.chrome && el.chrome.fontSize) || 8);
    fsIn.addEventListener("change", () => {
      if (canvasTools) canvasTools.pushHistory();
      el.chrome = el.chrome || {};
      el.chrome.fontSize = Number(fsIn.value) || 8;
      renderAll();
    });
    fsLab.appendChild(fsIn);
    insp.appendChild(fsLab);

    const borderLab = document.createElement("label");
    borderLab.textContent = "border";
    const borderSel = document.createElement("select");
    ["thin", "none"].forEach((b) => {
      const o = document.createElement("option");
      o.value = b;
      o.textContent = b;
      if (String((el.chrome && el.chrome.border) || "thin") === b) o.selected = true;
      borderSel.appendChild(o);
    });
    borderSel.addEventListener("change", () => {
      if (canvasTools) canvasTools.pushHistory();
      el.chrome = el.chrome || {};
      el.chrome.border = borderSel.value;
      renderAll();
    });
    borderLab.appendChild(borderSel);
    insp.appendChild(borderLab);

    // qe11: row-level layout properties.
    el.chrome = el.chrome || {};
    insp.appendChild(qe11PropBox("Row layout (qe11)", el.chrome, [
      ["padLeftPt", "padLeftPt", "number"],
      ["padRightPt", "padRightPt", "number"],
      ["textVAlign", "textVAlign", "select", ["baseline"]],
      ["borderBottom", "borderBottom", "select", ["thin", "medium", "none"]],
      ["fitFullHeight", "fitFullHeight", "bool"],
    ], () => renderAll()));

    const head = document.createElement("p");
    head.innerHTML = "<strong>Segments</strong>";
    insp.appendChild(head);
    if (!Array.isArray(el.segments)) el.segments = [];

    el.segments.forEach((seg, idx) => {
      const box = document.createElement("div");
      box.className = "box-text-item-edit";

      const kindRow = document.createElement("div");
      kindRow.className = "col-row";
      const kindSel = document.createElement("select");
      ["options", "text"].forEach((k) => {
        const o = document.createElement("option");
        o.value = k;
        o.textContent = k;
        if (String(seg.kind || "text") === k) o.selected = true;
        kindSel.appendChild(o);
      });
      kindSel.title = "kind";
      kindSel.addEventListener("change", () => {
        if (canvasTools) canvasTools.pushHistory();
        seg.kind = kindSel.value;
        if (seg.kind === "options" && !Array.isArray(seg.options)) {
          seg.options = [
            { value: "ชาย", label: "ชาย", match: ["M", "Male", "ชาย"] },
            { value: "หญิง", label: "หญิง", match: ["F", "Female", "หญิง"] },
          ];
        }
        renderAll();
      });
      kindRow.appendChild(kindSel);

      const labelIn = document.createElement("input");
      labelIn.type = "text";
      labelIn.placeholder = "label";
      labelIn.value = seg.label || "";
      labelIn.addEventListener("change", () => {
        if (canvasTools) canvasTools.pushHistory();
        seg.label = labelIn.value;
        renderAll();
      });
      kindRow.appendChild(labelIn);

      const bindIn = document.createElement("input");
      bindIn.type = "text";
      bindIn.placeholder = "bind (Ctrl+Space เลือก field)";
      bindIn.value = seg.bind || "";
      attachBindPicker(bindIn);
      bindIn.addEventListener("change", () => {
        if (canvasTools) canvasTools.pushHistory();
        seg.bind = bindIn.value.trim() || undefined;
        renderAll();
      });
      kindRow.appendChild(bindIn);

      const flexIn = document.createElement("input");
      flexIn.type = "number";
      flexIn.step = "0.1";
      flexIn.placeholder = "flex";
      flexIn.value = seg.flex != null ? String(seg.flex) : "1";
      flexIn.addEventListener("change", () => {
        if (canvasTools) canvasTools.pushHistory();
        seg.flex = Number(flexIn.value) || 1;
        renderAll();
      });
      kindRow.appendChild(flexIn);
      box.appendChild(kindRow);

      if (String(seg.kind || "text") !== "options") {
        box.appendChild(formatPicker(seg.format, (v) => {
          if (canvasTools) canvasTools.pushHistory();
          seg.format = v;
          renderAll();
        }));
        box.appendChild(affixInputs(seg));
      }

      if (String(seg.kind || "text") === "options") {
        const optLab = document.createElement("label");
        optLab.textContent = "options (value|label|match,comma)";
        const optTa = document.createElement("textarea");
        optTa.rows = Math.max(2, (seg.options || []).length || 2);
        optTa.value = (seg.options || [])
          .map((o) => {
            const match = Array.isArray(o.match) ? o.match.join(",") : "";
            return [o.value || "", o.label || "", match].join("|");
          })
          .join("\n");
        optTa.addEventListener("change", () => {
          if (canvasTools) canvasTools.pushHistory();
          seg.options = String(optTa.value || "")
            .split("\n")
            .map((line) => line.trim())
            .filter(Boolean)
            .map((line) => {
              const [value, label, matchRaw] = line.split("|");
              const match = (matchRaw || "")
                .split(",")
                .map((m) => m.trim())
                .filter(Boolean);
              return {
                value: (value || "").trim(),
                label: (label || value || "").trim(),
                match: match.length ? match : undefined,
              };
            });
          renderAll();
        });
        optLab.appendChild(optTa);
        box.appendChild(optLab);
      } else {
        const blankLab = document.createElement("label");
        blankLab.className = "chk-row";
        const blankCk = document.createElement("input");
        blankCk.type = "checkbox";
        blankCk.checked = seg.blankLine !== false;
        blankCk.addEventListener("change", () => {
          if (canvasTools) canvasTools.pushHistory();
          seg.blankLine = blankCk.checked;
          renderAll();
        });
        blankLab.appendChild(blankCk);
        blankLab.appendChild(document.createTextNode(" blankLine (dotted when empty)"));
        box.appendChild(blankLab);
      }

      const del = document.createElement("button");
      del.type = "button";
      del.textContent = "Remove segment";
      del.addEventListener("click", () => {
        if (canvasTools) canvasTools.pushHistory();
        el.segments.splice(idx, 1);
        renderAll();
      });
      // qe11: per-segment layout properties.
      const isOpts = String(seg.kind || "text") === "options";
      const segProps = [
        ["padLeftPt", "padLeftPt", "number"],
        ["padRightPt", "padRightPt", "number"],
        ["fontSize", "fontSize", "number"],
        ["bold", "bold", "bool"],
        ["dividerBefore", "dividerBefore", "bool"],
      ];
      if (isOpts) {
        segProps.push(
          ["checkboxFirst", "checkboxFirst", "bool"],
          ["checkboxEnd", "checkboxEnd", "bool"],
          ["checkboxSizePt", "checkboxSizePt", "number"],
          ["checkboxGapPt", "checkboxGapPt", "number"],
          ["optionLabelWidthMm", "optionLabelWidthMm", "number"],
          ["optionGapPt", "optionGapPt", "number"],
          ["optionTrailGapPt", "optionTrailGapPt", "number"]);
      } else {
        segProps.push(["emptyText", "emptyText", "text"], ["labelAuto", "labelAuto", "bool"], ["labelSpaces", "labelSpaces", "number"]);
      }
      box.appendChild(qe11PropBox("Segment layout (qe11)", seg, segProps, () => renderAll()));

      box.appendChild(del);
      insp.appendChild(box);
    });

    const addOpts = document.createElement("button");
    addOpts.type = "button";
    addOpts.textContent = "+ Options segment";
    addOpts.addEventListener("click", () => {
      if (canvasTools) canvasTools.pushHistory();
      el.segments.push(newFieldRowSegment("options"));
      renderAll();
    });
    insp.appendChild(addOpts);

    const addText = document.createElement("button");
    addText.type = "button";
    addText.textContent = "+ Text segment";
    addText.addEventListener("click", () => {
      if (canvasTools) canvasTools.pushHistory();
      el.segments.push(Object.assign(newFieldRowSegment("text"), { flex: 1 }));
      renderAll();
    });
    insp.appendChild(addText);
  }

  function formatPageOf(el, current, total) {
    const fmt = el.text || "{current} / {total}";
    return String(fmt)
      .replace(/\{current\}/gi, String(current))
      .replace(/\{total\}/gi, String(total));
  }

  function renderPageOfHtml(el, current, total, scale) {
    const root = document.createElement("div");
    root.className = "cfg-page-of" + (borderOn(el.chrome) ? "" : " cfg-no-border");
    const fs = (el.chrome && el.chrome.fontSize) || 8;
    root.style.fontSize = (fs * (scale / 2.5)).toFixed(1) + "px";
    root.style.textAlign = el.align || "center";
    root.style.height = "100%";
    root.textContent = formatPageOf(el, current, total);
    return root;
  }

  function renderPageOfInspector(insp, el) {
    const tip = document.createElement("p");
    tip.className = "muted";
    tip.textContent = "Page of — วางที่ Super footer (นอกเส้น margin) · ใช้ {current} และ {total}";
    insp.appendChild(tip);

    if (!el.band) el.band = "super-footer";

    const textLab = document.createElement("label");
    textLab.textContent = "format";
    const textIn = document.createElement("input");
    textIn.type = "text";
    textIn.value = el.text || "{current} / {total}";
    textIn.addEventListener("change", () => {
      if (canvasTools) canvasTools.pushHistory();
      el.text = textIn.value || "{current} / {total}";
      renderAll();
    });
    textLab.appendChild(textIn);
    insp.appendChild(textLab);

    const alignLab = document.createElement("label");
    alignLab.textContent = "align";
    const alignSel = document.createElement("select");
    ["left", "center", "right"].forEach((v) => {
      const o = document.createElement("option");
      o.value = v;
      o.textContent = v;
      if (String(el.align || "center") === v) o.selected = true;
      alignSel.appendChild(o);
    });
    alignSel.addEventListener("change", () => {
      if (canvasTools) canvasTools.pushHistory();
      el.align = alignSel.value;
      renderAll();
    });
    alignLab.appendChild(alignSel);
    insp.appendChild(alignLab);
  }

  function renderBoxTextInspector(insp, el) {
    const tip = document.createElement("p");
    tip.className = "muted";
    tip.textContent = "Box text — hardcode / bind เดียว หรือ items[] หลาย value ในแถว";
    insp.appendChild(tip);

    const textLab = document.createElement("label");
    textLab.textContent = "text (hardcode, ถ้าไม่มี items)";
    const textIn = document.createElement("input");
    textIn.type = "text";
    textIn.value = el.text || "";
    textIn.addEventListener("change", () => {
      if (canvasTools) canvasTools.pushHistory();
      el.text = textIn.value;
      // HEM-1074: a non-empty bind value wins over text at print time (ConfigurableBoxTextComposer.ResolveText),
      // so an explicit text edit on a bound box-text replaces the binding; otherwise the edit never prints.
      if (el.bind && String(textIn.value).trim() !== "") delete el.bind;
      renderAll();
    });
    textLab.appendChild(textIn);
    insp.appendChild(textLab);

    if (el.bind) {
      const boundNote = document.createElement("p");
      boundNote.className = "muted insp-bound-note";
      boundNote.textContent = "ผูกข้อมูล (bind): " + el.bind
        + " — ตอนพิมพ์ใช้ค่าจากข้อมูลก่อน text; ถ้าแก้ text ด้านบน bind จะถูกล้างและพิมพ์ text ที่แก้ (ล้าง bind เองได้ที่ช่อง bind)";
      insp.appendChild(boundNote);
    }

    const bindLab = document.createElement("label");
    bindLab.textContent = "bind (optional)";
    const bindIn = document.createElement("input");
    bindIn.type = "text";
    bindIn.value = el.bind || "";
    bindIn.placeholder = "$.coPayCriteria.title";
    attachBindPicker(bindIn);
    bindIn.addEventListener("change", () => {
      if (canvasTools) canvasTools.pushHistory();
      el.bind = bindIn.value.trim() || undefined;
      renderAll();
    });
    bindLab.appendChild(bindIn);
    insp.appendChild(bindLab);

    const fmtLab = document.createElement("label");
    fmtLab.textContent = "format (bind)";
    fmtLab.appendChild(formatPicker(el.format, (v) => {
      if (canvasTools) canvasTools.pushHistory();
      el.format = v;
      renderAll();
    }));
    insp.appendChild(fmtLab);
    insp.appendChild(affixInputs(el));

    const alignLab = document.createElement("label");
    alignLab.textContent = "align (single)";
    const alignSel = document.createElement("select");
    ["left", "center", "right"].forEach((a) => {
      const o = document.createElement("option");
      o.value = a;
      o.textContent = a;
      if ((el.align || "center") === a) o.selected = true;
      alignSel.appendChild(o);
    });
    alignSel.addEventListener("change", () => {
      if (canvasTools) canvasTools.pushHistory();
      el.align = alignSel.value;
      renderAll();
    });
    alignLab.appendChild(alignSel);
    insp.appendChild(alignLab);

    const fsLab = document.createElement("label");
    fsLab.textContent = "fontSize";
    const fsIn = document.createElement("input");
    fsIn.type = "number";
    fsIn.step = "0.5";
    fsIn.value = String((el.chrome && el.chrome.fontSize) || 7.5);
    fsIn.addEventListener("change", () => {
      if (canvasTools) canvasTools.pushHistory();
      el.chrome = el.chrome || {};
      el.chrome.fontSize = Number(fsIn.value) || 7.5;
      renderAll();
    });
    fsLab.appendChild(fsIn);
    insp.appendChild(fsLab);

    const itemsHead = document.createElement("p");
    itemsHead.innerHTML = "<strong>Items (multi-value)</strong>";
    insp.appendChild(itemsHead);

    if (!Array.isArray(el.items)) el.items = [];

    el.items.forEach((item, idx) => {
      const box = document.createElement("div");
      box.className = "box-text-item-edit";

      const row1 = document.createElement("div");
      row1.className = "col-row";
      [["label", "label"], ["bind", "bind"], ["align", "align"]].forEach(([key, ph]) => {
        if (key === "align") {
          const sel = document.createElement("select");
          ["left", "center", "right"].forEach((a) => {
            const o = document.createElement("option");
            o.value = a;
            o.textContent = a;
            if (String(item.align || "left") === a) o.selected = true;
            sel.appendChild(o);
          });
          sel.title = "align";
          sel.addEventListener("change", () => {
            if (canvasTools) canvasTools.pushHistory();
            item.align = sel.value;
            renderAll();
          });
          row1.appendChild(sel);
          return;
        }
        const inp = document.createElement("input");
        inp.type = "text";
        inp.placeholder = ph;
        inp.value = item[key] || "";
        if (key === "bind") attachBindPicker(inp, { mode: "options" });
        inp.addEventListener("change", () => {
          if (canvasTools) canvasTools.pushHistory();
          item[key] = inp.value.trim() || undefined;
          renderAll();
        });
        row1.appendChild(inp);
      });
      box.appendChild(row1);

      const row2 = document.createElement("div");
      row2.className = "col-row";
      [["label2", "label2"], ["bind2", "bind2"], ["flex", "flex"]].forEach(([key, ph]) => {
        const inp = document.createElement("input");
        inp.type = key === "flex" ? "number" : "text";
        if (key === "flex") inp.step = "0.1";
        inp.placeholder = ph;
        inp.value = item[key] != null ? String(item[key]) : "";
        if (key === "bind2") attachBindPicker(inp);
        inp.addEventListener("change", () => {
          if (canvasTools) canvasTools.pushHistory();
          if (key === "flex") {
            const n = Number(inp.value);
            item.flex = Number.isFinite(n) && n > 0 ? n : undefined;
          } else {
            item[key] = inp.value.trim() || undefined;
          }
          renderAll();
        });
        row2.appendChild(inp);
      });
      box.appendChild(row2);
      box.appendChild(formatPicker(item.format, (v) => {
        if (canvasTools) canvasTools.pushHistory();
        item.format = v;
        renderAll();
      }));
      box.appendChild(affixInputs(item));

      const rm = document.createElement("button");
      rm.type = "button";
      rm.className = "ghost";
      rm.textContent = "Remove item " + (idx + 1);
      rm.addEventListener("click", () => {
        if (canvasTools) canvasTools.pushHistory();
        el.items.splice(idx, 1);
        if (!el.items.length) delete el.items;
        renderAll();
      });
      box.appendChild(rm);
      insp.appendChild(box);
    });

    const addItem = document.createElement("button");
    addItem.type = "button";
    addItem.textContent = "+ Item";
    addItem.addEventListener("click", () => {
      if (canvasTools) canvasTools.pushHistory();
      if (!Array.isArray(el.items)) el.items = [];
      el.items.push({ label: "", bind: "", align: "left", flex: 1 });
      renderAll();
    });
    insp.appendChild(addItem);
  }

  function renderHeaderInspector(insp, el) {
    const preset = resolveHeaderPreset(el) || {
      columns: [],
      metaLines: [],
      bottomFields: [],
      showHdPerWeek: true,
    };
    const working = ensureWorkingHeaderPreset(el, preset);

    const tip = document.createElement("p");
    tip.className = "muted";
    tip.textContent = "ลากเส้นแบ่งบน canvas · แก้ field / bind ด้านล่าง";
    insp.appendChild(tip);

    const fsLab = document.createElement("label");
    fsLab.textContent = "title fontSize (pt)";
    const fsIn = document.createElement("input");
    fsIn.type = "number";
    fsIn.step = "0.5";
    fsIn.min = "1";
    fsIn.placeholder = "18";
    fsIn.value = el.chrome && el.chrome.fontSize ? String(el.chrome.fontSize) : "";
    fsIn.addEventListener("change", () => {
      if (canvasTools) canvasTools.pushHistory();
      el.chrome = el.chrome || {};
      const n = Number(fsIn.value);
      if (n > 0) el.chrome.fontSize = n;
      else delete el.chrome.fontSize;
      renderAll();
    });
    fsLab.appendChild(fsIn);
    insp.appendChild(fsLab);

    const modeLab = document.createElement("label");
    modeLab.textContent = "Bottom mode";
    const modeSel = document.createElement("select");
    [
      ["diagnosis", "diagnosis (Diagnosis / Allergy / HD)"],
      ["checklist-patient", "checklist-patient (DOB / sessions / days / mode / underlying)"],
      ["none", "none (hide bottom)"],
    ].forEach(([v, t]) => {
      const o = document.createElement("option");
      o.value = v;
      o.textContent = t;
      const cur = String(el.bottomMode || working.bottomMode || "diagnosis").toLowerCase();
      if (cur === v) o.selected = true;
      modeSel.appendChild(o);
    });
    modeSel.addEventListener("change", () => {
      if (canvasTools) canvasTools.pushHistory();
      el.bottomMode = modeSel.value;
      // Keep box height in sync with selected profile height when known
      const sets = working.bottomFieldSets || (preset && preset.bottomFieldSets) || {};
      const set = sets[el.bottomMode];
      const titleH = Number(working.titleRowHeightMm || 21.6);
      const bottomH = el.bottomMode === "none"
        ? 0
        : (set && Number(set.heightMm) > 0
          ? Number(set.heightMm)
          : Number(working.bottomRowHeightMm || 5.4));
      el.box = Object.assign({}, el.box, { hMm: titleH + bottomH });
      renderAll();
    });
    modeLab.appendChild(modeSel);
    insp.appendChild(modeLab);

    const tog = document.createElement("label");
    tog.className = "check-lab";
    const hdCb = document.createElement("input");
    hdCb.type = "checkbox";
    hdCb.checked = !!working.showHdPerWeek;
    hdCb.addEventListener("change", () => {
      working.showHdPerWeek = hdCb.checked;
      commitHeaderWorking(el, working);
      renderAll();
    });
    tog.appendChild(hdCb);
    tog.appendChild(document.createTextNode(" showHdPerWeek"));
    insp.appendChild(tog);

    const dateTog = document.createElement("label");
    dateTog.className = "check-lab";
    const dateCb = document.createElement("input");
    dateCb.type = "checkbox";
    dateCb.checked = !!working.showDateAndHdNo;
    dateCb.addEventListener("change", () => {
      working.showDateAndHdNo = dateCb.checked;
      commitHeaderWorking(el, working);
      renderAll();
    });
    dateTog.appendChild(dateCb);
    dateTog.appendChild(document.createTextNode(" showDateAndHdNo"));
    insp.appendChild(dateTog);

    const colHead = document.createElement("p");
    colHead.innerHTML = "<strong>Band columns</strong>";
    insp.appendChild(colHead);
    (working.columns || []).forEach((col, idx) => {
      const row = document.createElement("div");
      row.className = "col-row";
      const kind = document.createElement("input");
      kind.type = "text";
      kind.value = col.kind || "";
      kind.title = "kind: logo | title | meta";
      kind.addEventListener("change", () => {
        col.kind = kind.value.trim() || col.kind;
        commitHeaderWorking(el, working);
        renderAll();
      });
      const w = document.createElement("input");
      w.type = "number";
      w.step = "0.1";
      w.value = col.widthMm != null ? String(col.widthMm) : "";
      w.placeholder = "mm";
      w.title = "widthMm";
      w.addEventListener("change", () => {
        const n = Number(w.value);
        if (n > 0) { col.widthMm = n; col.weight = 1; }
        else { delete col.widthMm; }
        commitHeaderWorking(el, working);
        renderAll();
      });
      row.appendChild(kind);
      row.appendChild(w);
      insp.appendChild(row);
    });

    const metaHead = document.createElement("p");
    metaHead.innerHTML = "<strong>Meta lines</strong>";
    insp.appendChild(metaHead);
    (working.metaLines || []).forEach((line) => {
      const row = document.createElement("div");
      row.className = "col-row";
      const lab = document.createElement("input");
      lab.type = "text";
      lab.value = line.label || "";
      lab.addEventListener("change", () => {
        line.label = lab.value;
        commitHeaderWorking(el, working);
        renderAll();
      });
      const bind = document.createElement("input");
      bind.type = "text";
      bind.value = line.bind || "";
      bind.placeholder = "$.header.patient.name";
      attachBindPicker(bind);
      bind.addEventListener("change", () => {
        line.bind = bind.value.trim();
        commitHeaderWorking(el, working);
        renderAll();
      });
      row.appendChild(lab);
      row.appendChild(bind);
      row.appendChild(formatPicker(line.format, (v) => {
        line.format = v;
        commitHeaderWorking(el, working);
        renderAll();
      }));
      insp.appendChild(row);
    });

    const addMeta = document.createElement("button");
    addMeta.type = "button";
    addMeta.textContent = "+ Meta line";
    addMeta.addEventListener("click", () => {
      working.metaLines = working.metaLines || [];
      working.metaLines.push({ id: "m" + Math.random().toString(36).slice(2, 5), label: "Label", bind: "" });
      commitHeaderWorking(el, working);
      renderAll();
    });
    insp.appendChild(addMeta);

    const botHead = document.createElement("p");
    botHead.innerHTML = "<strong>Bottom fields</strong>";
    insp.appendChild(botHead);
    (working.bottomFields || []).forEach((line) => {
      const row = document.createElement("div");
      row.className = "col-row";
      const lab = document.createElement("input");
      lab.type = "text";
      lab.value = line.label || "";
      lab.addEventListener("change", () => {
        line.label = lab.value;
        commitHeaderWorking(el, working);
        renderAll();
      });
      const bind = document.createElement("input");
      bind.type = "text";
      bind.value = line.bind || "";
      bind.placeholder = "$.header.patient.diagnosis";
      attachBindPicker(bind);
      bind.addEventListener("change", () => {
        line.bind = bind.value.trim();
        commitHeaderWorking(el, working);
        renderAll();
      });
      row.appendChild(lab);
      row.appendChild(bind);
      row.appendChild(formatPicker(line.format, (v) => {
        line.format = v;
        commitHeaderWorking(el, working);
        renderAll();
      }));
      insp.appendChild(row);
    });

    const addBot = document.createElement("button");
    addBot.type = "button";
    addBot.textContent = "+ Bottom field";
    addBot.addEventListener("click", () => {
      working.bottomFields = working.bottomFields || [];
      working.bottomFields.push({ id: "b" + Math.random().toString(36).slice(2, 5), label: "Field", bind: "", weight: 1 });
      commitHeaderWorking(el, working);
      renderAll();
    });
    insp.appendChild(addBot);

    renderHeaderPresetActions(insp, el, working);
  }

  function renderHeaderPresetActions(insp, el, working) {
    if (el.preset && !el.headerPreset) {
      const detach = document.createElement("button");
      detach.type = "button";
      detach.textContent = "Detach preset (edit inline)";
      detach.addEventListener("click", () => {
        if (canvasTools) canvasTools.pushHistory();
        ensureWorkingHeaderPreset(el, resolveHeaderPreset(el) || working);
        renderAll();
      });
      insp.appendChild(detach);
    }

    const save = document.createElement("button");
    save.type = "button";
    save.textContent = "Save as preset";
    save.addEventListener("click", async () => {
      const id = prompt("Header preset id", working.id || el.preset || "my-header-preset");
      if (!id) return;
      const body = Object.assign({}, working, { id, displayName: working.displayName || id });
      await apiRef(`/api/hprp/presets/headers/${encodeURIComponent(id)}`, {
        method: "PUT",
        body: JSON.stringify(body),
      });
      headerPresets[id] = body;
      el.preset = id;
      delete el.headerPreset;
      setStatusRef("Saved header preset " + id, "ok");
      if (global.LibraryStudio && typeof global.LibraryStudio.refresh === "function") {
        global.LibraryStudio.refresh();
      }
      renderAll();
    });
    insp.appendChild(save);

    const load = document.createElement("button");
    load.type = "button";
    load.textContent = "Load preset";
    load.addEventListener("click", () => {
      const ids = Object.keys(headerPresets);
      const id = prompt("Header preset id\n" + ids.join(", "), el.preset || ids[0] || "");
      if (!id || !headerPresets[id]) return;
      if (canvasTools) canvasTools.pushHistory();
      el.preset = id;
      delete el.headerPreset;
      renderAll();
    });
    insp.appendChild(load);
  }

  function renderDataGridInspector(insp, el) {
    const model = resolveDataGridModel(el, sampleData);
    const colCount = Math.max(1, (model.headers && model.headers.length) || 1);
    ensureDataGridColumnWidths(el, colCount);

    const tip = document.createElement("p");
    tip.className = "muted";
    tip.textContent =
      "Lab data-grid — ลากเส้นคั่นคอลัมน์บน canvas หรือแก้ token ด้านล่าง (3 / * / 12mm / 1.5)";
    insp.appendChild(tip);

    [["bindRows", el.bindRows || ""], ["columnHeadersBind", el.columnHeadersBind || ""]].forEach(([label, val]) => {
      const lab = document.createElement("label");
      lab.textContent = label + " (read-only)";
      const inp = document.createElement("input");
      inp.type = "text";
      inp.readOnly = true;
      inp.value = val;
      lab.appendChild(inp);
      insp.appendChild(lab);
    });

    const syncBtn = document.createElement("button");
    syncBtn.type = "button";
    syncBtn.textContent = "Sync columnWidths จาก sample (" + colCount + " cols)";
    syncBtn.addEventListener("click", () => {
      if (canvasTools) canvasTools.pushHistory();
      ensureDataGridColumnWidths(el, colCount);
      renderAll();
      if (setStatusRef) setStatusRef("columnWidths sync แล้ว (" + colCount + " คอลัมน์)", "ok");
    });
    insp.appendChild(syncBtn);

    const widthsHead = document.createElement("p");
    widthsHead.innerHTML = "<strong>Column widths</strong>";
    insp.appendChild(widthsHead);

    if (!el.chrome) el.chrome = {};
    if (!Array.isArray(el.chrome.columnWidths)) el.chrome.columnWidths = ["3", "*"];
    while (el.chrome.columnWidths.length < colCount) {
      el.chrome.columnWidths.push(el.chrome.columnWidths.length === 0 ? "3" : "*");
    }

    for (let i = 0; i < colCount; i++) {
      const lab = document.createElement("label");
      const hdr = (model.headers && model.headers[i]) || ("Col " + (i + 1));
      lab.textContent = (i === 0 ? "Lab" : "Col " + i) + " · " + (hdr || "—");
      const inp = document.createElement("input");
      inp.type = "text";
      inp.placeholder = i === 0 ? "3 หรือ 12mm" : "* หรือ 1.5";
      inp.value = el.chrome.columnWidths[i] || (i === 0 ? "3" : "*");
      inp.addEventListener("change", () => {
        if (canvasTools) canvasTools.pushHistory();
        el.chrome.columnWidths[i] = inp.value.trim() || (i === 0 ? "3" : "*");
        renderAll();
      });
      lab.appendChild(inp);
      insp.appendChild(lab);
    }

    const fsLab = document.createElement("label");
    fsLab.textContent = "fontSize";
    const fsIn = document.createElement("input");
    fsIn.type = "number";
    fsIn.step = "0.5";
    fsIn.value = String((el.chrome && el.chrome.fontSize) || 7);
    fsIn.addEventListener("change", () => {
      if (canvasTools) canvasTools.pushHistory();
      el.chrome = el.chrome || {};
      el.chrome.fontSize = Number(fsIn.value) || 7;
      renderAll();
    });
    fsLab.appendChild(fsIn);
    insp.appendChild(fsLab);

    [["ความสูงหัวตาราง (headerHeightMm)", "headerHeightMm"], ["ความสูงแถว (rowHeightMm)", "rowHeightMm"]].forEach(([lbl, key]) => {
      const lab = document.createElement("label");
      lab.textContent = lbl;
      const inp = document.createElement("input");
      inp.type = "number";
      inp.step = "0.5";
      inp.min = "1";
      inp.max = "80";
      inp.placeholder = "auto";
      inp.value = (el.chrome && el.chrome[key] != null) ? String(el.chrome[key]) : "";
      inp.addEventListener("change", () => {
        if (canvasTools) canvasTools.pushHistory();
        el.chrome = el.chrome || {};
        const v = Number(inp.value);
        if (inp.value.trim() && Number.isFinite(v) && v > 0) el.chrome[key] = v;
        else delete el.chrome[key];
        renderAll();
      });
      lab.appendChild(inp);
      insp.appendChild(lab);
    });
  }

  function renderTableInspector(insp, el) {
    const preset = resolveTablePreset(el) || { rowMode: "annual", groupCount: 12, slotsPerGroup: 3, columns: [] };
    if (!el.tablePreset && el.presetId) {
      const detach = document.createElement("button");
      detach.type = "button";
      detach.textContent = "Detach preset (edit inline)";
      detach.addEventListener("click", () => {
        el.tablePreset = JSON.parse(JSON.stringify(preset));
        delete el.presetId;
        renderAll();
      });
      insp.appendChild(detach);
    }
    const working = ensureWorkingPreset(el, preset);

    const rowModeLabel = document.createElement("label");
    rowModeLabel.textContent = "Row mode";
    const rowModeSel = document.createElement("select");
    ["annual", "monthly", "freedom", "matrix"].forEach((m) => {
      const opt = document.createElement("option");
      opt.value = m;
      opt.textContent = m;
      if (working.rowMode === m) opt.selected = true;
      rowModeSel.appendChild(opt);
    });
    rowModeSel.addEventListener("change", () => {
      working.rowMode = rowModeSel.value;
      if (working.rowMode === "annual") working.groupCount = 12;
      commitWorking(el, working);
      renderAll();
    });
    rowModeLabel.appendChild(rowModeSel);
    insp.appendChild(rowModeLabel);

    if (String(working.rowMode || "").toLowerCase() === "matrix") {
      const tip = document.createElement("p");
      tip.className = "muted";
      tip.textContent =
        "Matrix 2 โซน (Item | แถบเดือน) — columnWidths รับ 46mm / * / 1.5 · ลากเส้นบน canvas · Library: progress-note-checklist-matrix-v1";
      insp.appendChild(tip);

      el.chrome = mergeTableChrome(el);
      const zones = readMatrixZoneTokens(el);

      function addZoneField(labelText, zoneKey) {
        const lab = document.createElement("label");
        lab.textContent = labelText;
        const inp = document.createElement("input");
        inp.type = "text";
        inp.placeholder = "46mm หรือ * หรือ 1.5";
        inp.value = formatMatrixWidthToken(zones[zoneKey]);
        inp.addEventListener("change", () => {
          if (canvasTools) canvasTools.pushHistory();
          const parsed = parseMixedColumnToken(inp.value);
          if (!parsed) {
            if (setStatusRef) setStatusRef("รูปแบบความกว้างไม่ถูกต้อง (ใช้ 46mm / * / 1.5)", "warn");
            inp.value = formatMatrixWidthToken(zones[zoneKey]);
            return;
          }
          zones[zoneKey] = parsed;
          writeMatrixZoneTokens(el, working, zones.item, zones.band);
          commitWorking(el, working);
          renderAll();
        });
        lab.appendChild(inp);
        insp.appendChild(lab);
      }

      addZoneField("Item width", "item");
      addZoneField("Month band width", "band");
    }

    if (String(working.rowMode || "").toLowerCase() === "freedom") {
      const freeLab = document.createElement("label");
      freeLab.textContent = "Freedom rows";
      const freeIn = document.createElement("input");
      freeIn.type = "number";
      freeIn.min = "1";
      freeIn.max = "40";
      freeIn.value = String(working.freedomRowCount || 2);
      freeIn.addEventListener("change", () => {
        working.freedomRowCount = Math.max(1, Number(freeIn.value) || 2);
        commitWorking(el, working);
        renderAll();
      });
      freeLab.appendChild(freeIn);
      insp.appendChild(freeLab);
    }

    const hasSoapProgress = (working.columns || []).some(
      (c) => String((c && c.cellKind) || "").toLowerCase() === "soap-progress");
    if (hasSoapProgress) {
      const tip = document.createElement("p");
      tip.className = "muted";
      tip.textContent =
        "SOAP progress — ลากเส้นคอลัมน์บน canvas · ลากเส้นแนวนอนในช่อง Progress เพื่อปรับ bandWeights S/O/A/P";
      insp.appendChild(tip);

      el.chrome = mergeTableChrome(el);
      const weights = soapBandWeights(el.chrome);
      const bandLab = document.createElement("label");
      bandLab.textContent = "bandWeights (S,O,A,P)";
      const bandIn = document.createElement("input");
      bandIn.type = "text";
      bandIn.value = weights.join(", ");
      bandIn.addEventListener("change", () => {
        if (canvasTools) canvasTools.pushHistory();
        const parts = String(bandIn.value || "")
          .split(/[, ]+/)
          .map((x) => Number(x))
          .filter((n) => Number.isFinite(n) && n > 0);
        while (parts.length < 4) parts.push(1);
        el.chrome = mergeTableChrome(el);
        el.chrome.bandWeights = parts.slice(0, 4);
        if (working.chrome) working.chrome.bandWeights = el.chrome.bandWeights.slice();
        commitWorking(el, working);
        renderAll();
      });
      bandLab.appendChild(bandIn);
      insp.appendChild(bandLab);
    }

    const slotsLabel = document.createElement("label");
    slotsLabel.textContent = "Slots per group";
    const slotsInput = document.createElement("input");
    slotsInput.type = "number";
    slotsInput.min = "1";
    slotsInput.max = "10";
    slotsInput.value = String(working.slotsPerGroup || 3);
    slotsInput.addEventListener("change", () => {
      working.slotsPerGroup = Number(slotsInput.value) || 3;
      commitWorking(el, working);
      renderAll();
    });
    slotsLabel.appendChild(slotsInput);
    insp.appendChild(slotsLabel);

    [["ความสูงหัวตาราง (headerHeightMm)", "headerHeightMm"], ["ความสูงแถว (rowHeightMm)", "rowHeightMm"]].forEach(([lbl, key]) => {
      const lab = document.createElement("label");
      lab.textContent = lbl;
      const inp = document.createElement("input");
      inp.type = "number";
      inp.step = "0.5";
      inp.min = "1";
      inp.max = "80";
      inp.placeholder = "auto";
      const cur = (el.chrome && el.chrome[key] != null) ? el.chrome[key] : (working.chrome && working.chrome[key]);
      inp.value = cur != null ? String(cur) : "";
      inp.addEventListener("change", () => {
        if (canvasTools) canvasTools.pushHistory();
        el.chrome = el.chrome || {};
        const v = Number(inp.value);
        if (inp.value.trim() && Number.isFinite(v) && v > 0) {
          el.chrome[key] = v;
          if (working.chrome) working.chrome[key] = v;
        } else {
          delete el.chrome[key];
          if (working.chrome) delete working.chrome[key];
        }
        commitWorking(el, working);
        renderAll();
      });
      lab.appendChild(inp);
      insp.appendChild(lab);
    });

    const hsLab = document.createElement("label");
    hsLab.textContent = "สไตล์หัวตาราง (headerStyle)";
    const hsSel = document.createElement("select");
    [["", "default"], ["dialysis-units", "dialysis-units (ชื่อ + หน่วย)"]].forEach(([v, txt]) => {
      const o = document.createElement("option");
      o.value = v;
      o.textContent = txt;
      const cur = String((el.chrome && el.chrome.headerStyle) || (working.chrome && working.chrome.headerStyle) || "");
      if (cur === v) o.selected = true;
      hsSel.appendChild(o);
    });
    hsSel.addEventListener("change", () => {
      if (canvasTools) canvasTools.pushHistory();
      el.chrome = el.chrome || {};
      if (hsSel.value) el.chrome.headerStyle = hsSel.value;
      else delete el.chrome.headerStyle;
      if (working.chrome) {
        if (hsSel.value) working.chrome.headerStyle = hsSel.value;
        else delete working.chrome.headerStyle;
      }
      commitWorking(el, working);
      renderAll();
    });
    hsLab.appendChild(hsSel);
    insp.appendChild(hsLab);

    const colHead = document.createElement("p");
    colHead.innerHTML = "<strong>Columns</strong> <span class=\"muted\">ลากเส้นคอลัมน์บน canvas ได้</span>";
    insp.appendChild(colHead);

    (working.columns || []).forEach((col, idx) => {
      const row = document.createElement("div");
      row.className = "col-row";
      const name = document.createElement("input");
      name.type = "text";
      name.title = "ชื่อที่แสดงบนหัวตาราง (title)";
      name.placeholder = "title";
      name.value = col.title || col.labelKey || col.id || "";
      name.addEventListener("change", () => {
        const v = name.value.trim() || col.id;
        col.title = v;
        if (!col.labelKey || col.labelKey === col.id) col.labelKey = v;
        commitWorking(el, working);
        renderAll();
      });
      const idInp = document.createElement("input");
      idInp.type = "text";
      idInp.className = "col-id";
      idInp.title = "column id (binding key)";
      idInp.placeholder = "id";
      idInp.value = col.id || "";
      idInp.addEventListener("change", () => {
        const nextId = idInp.value.trim() || col.id;
        const prevId = col.id;
        col.id = nextId;
        if (col.labelKey === prevId) col.labelKey = nextId;
        if ((col.title || "") === prevId) col.title = nextId;
        // Keep bindings in sync when id changes
        (el.bindings || []).forEach((b) => {
          if (b.column === prevId) b.column = nextId;
        });
        commitWorking(el, working);
        renderAll();
      });
      const kindSel = document.createElement("select");
      kindSel.className = "col-kind";
      kindSel.title = "cellKind";
      [["text", "text"], ["soap-progress", "soap"]].forEach(([v, t]) => {
        const o = document.createElement("option");
        o.value = v;
        o.textContent = t;
        if (String(col.cellKind || "text").toLowerCase() === v) o.selected = true;
        kindSel.appendChild(o);
      });
      kindSel.addEventListener("change", () => {
        col.cellKind = kindSel.value === "text" ? "text" : kindSel.value;
        commitWorking(el, working);
        renderAll();
      });
      const syncColWidths = (op, a, b) => {
        const list = el.chrome && Array.isArray(el.chrome.columnWidthsMm) ? el.chrome.columnWidthsMm : null;
        if (!list) return;
        if (op === "swap" && a >= 0 && b >= 0 && a < list.length && b < list.length) {
          const tmp = list[a]; list[a] = list[b]; list[b] = tmp;
        } else if (op === "del" && a >= 0 && a < list.length) {
          list.splice(a, 1);
        }
      };
      const upBtn = document.createElement("button");
      upBtn.type = "button";
      upBtn.textContent = "↑";
      upBtn.title = "เลื่อนคอลัมน์ขึ้น";
      upBtn.disabled = idx === 0;
      upBtn.addEventListener("click", () => {
        if (idx <= 0) return;
        if (canvasTools) canvasTools.pushHistory();
        const oldLen = working.columns.length;
        const tmp = working.columns[idx - 1];
        working.columns[idx - 1] = working.columns[idx];
        working.columns[idx] = tmp;
        if (el.chrome && Array.isArray(el.chrome.columnWidthsMm) && el.chrome.columnWidthsMm.length === oldLen)
          syncColWidths("swap", idx - 1, idx);
        commitWorking(el, working);
        renderAll();
      });
      const downBtn = document.createElement("button");
      downBtn.type = "button";
      downBtn.textContent = "↓";
      downBtn.title = "เลื่อนคอลัมน์ลง";
      downBtn.disabled = idx >= working.columns.length - 1;
      downBtn.addEventListener("click", () => {
        if (idx >= working.columns.length - 1) return;
        if (canvasTools) canvasTools.pushHistory();
        const oldLen = working.columns.length;
        const tmp = working.columns[idx + 1];
        working.columns[idx + 1] = working.columns[idx];
        working.columns[idx] = tmp;
        if (el.chrome && Array.isArray(el.chrome.columnWidthsMm) && el.chrome.columnWidthsMm.length === oldLen)
          syncColWidths("swap", idx, idx + 1);
        commitWorking(el, working);
        renderAll();
      });
      const del = document.createElement("button");
      del.type = "button";
      del.textContent = "−";
      del.title = "ลบคอลัมน์";
      del.addEventListener("click", () => {
        if (canvasTools) canvasTools.pushHistory();
        const oldLen = working.columns.length;
        const removedId = col.id;
        working.columns.splice(idx, 1);
        if (el.chrome && Array.isArray(el.chrome.columnWidthsMm) && el.chrome.columnWidthsMm.length === oldLen)
          syncColWidths("del", idx);
        if (Array.isArray(el.bindings) && removedId) {
          el.bindings = el.bindings.filter((b) => String(b.column || "").toLowerCase() !== String(removedId).toLowerCase());
        }
        commitWorking(el, working);
        renderAll();
      });
      row.appendChild(name);
      row.appendChild(idInp);
      row.appendChild(kindSel);
      row.appendChild(upBtn);
      row.appendChild(downBtn);
      row.appendChild(del);
      insp.appendChild(row);
    });

    const addCol = document.createElement("button");
    addCol.type = "button";
    addCol.textContent = "+ Column";
    addCol.addEventListener("click", () => {
      if (canvasTools) canvasTools.pushHistory();
      const id = "col_" + Math.random().toString(36).slice(2, 6);
      working.columns = working.columns || [];
      const oldLen = working.columns.length;
      working.columns.push({ id, labelKey: id, title: id, weight: 1, center: false, isLab: false, cellKind: "text" });
      if (el.chrome && Array.isArray(el.chrome.columnWidthsMm) && el.chrome.columnWidthsMm.length === oldLen) {
        const last = el.chrome.columnWidthsMm[el.chrome.columnWidthsMm.length - 1];
        if (String(last || "").trim() === "*") el.chrome.columnWidthsMm.splice(el.chrome.columnWidthsMm.length - 1, 0, "14");
        else el.chrome.columnWidthsMm.push("14");
      }
      commitWorking(el, working);
      renderAll();
    });
    insp.appendChild(addCol);

    renderBindings(insp, el, working);
    renderPresetActions(insp, el, working);

    // qe11: table layout properties.
    el.chrome = el.chrome || {};
    insp.appendChild(qe11PropBox("Table layout (qe11)", el.chrome, [
      ["cellVAlign", "cellVAlign", "select", ["middle", "top"]],
      ["rowBorders", "rowBorders", "select", ["vertical", "all"]],
      ["rowsFromBind", "rowsFromBind", "text"],
    ], () => renderAll()));
    const cwLab = document.createElement("label");
    cwLab.textContent = "columnWidthsMm (comma, * = rest) ";
    const cwIn = document.createElement("input");
    cwIn.type = "text";
    cwIn.value = Array.isArray(el.chrome.columnWidthsMm) ? el.chrome.columnWidthsMm.join(", ") : "";
    cwIn.addEventListener("change", () => {
      if (canvasTools) canvasTools.pushHistory();
      const parts = cwIn.value.split(",").map((v) => v.trim()).filter(Boolean);
      if (parts.length) el.chrome.columnWidthsMm = parts; else delete el.chrome.columnWidthsMm;
      renderAll();
    });
    cwLab.appendChild(cwIn);
    insp.appendChild(cwLab);
  }

  function ensureWorkingPreset(el, preset) {
    if (el.tablePreset) return el.tablePreset;
    el.tablePreset = JSON.parse(JSON.stringify(preset));
    if (!el.tablePreset.id) el.tablePreset.id = el.presetId || "inline-table";
    delete el.presetId;
    return el.tablePreset;
  }

  function commitWorking(el, working) {
    // Persist inline preset so Download PDF uses the same weights as canvas
    if (el.chrome && el.chrome.columnWidths) {
      working.chrome = Object.assign({}, working.chrome || {}, {
        columnWidths: el.chrome.columnWidths.slice(),
      });
    }
    el.tablePreset = working;
    delete el.presetId;
    el.columnOverrides = (working.columns || []).map((c) => ({
      id: c.id,
      labelKey: c.labelKey,
      title: c.title,
      weight: Number(c.weight) || 1,
      center: !!c.center,
      isLab: !!c.isLab,
    }));
    if (working.dateColumns) {
      el.tablePreset.dateColumns = {
        monthWeight: Number(working.dateColumns.monthWeight) || 0.45,
        dayWeight: Number(working.dateColumns.dayWeight) || 1.35,
        dateHeaderLabelKey: working.dateColumns.dateHeaderLabelKey || "colDate",
      };
    }
    commitManifest().layoutMode = "designer";
  }

  function renderPageInspector(insp) {
    ensureElements();
    const page = stateRef.draft.layout.page;
    const tip = document.createElement("p");
    tip.className = "muted";
    tip.textContent = "ขอบหน้า (margin) · ช่องว่างระหว่าง block · เส้นกรอบหน้า";
    insp.appendChild(tip);

    const mLab = document.createElement("label");
    mLab.textContent = "marginMm (รอบด้าน)";
    const mi = document.createElement("input");
    mi.type = "number";
    mi.min = "0";
    mi.max = "40";
    mi.step = "0.5";
    mi.value = String(page.marginMm != null ? page.marginMm : 2);
    mi.addEventListener("change", () => {
      page.marginMm = Number(mi.value);
      page.margin = undefined;
      reflowElements();
      renderAll();
    });
    mLab.appendChild(mi);
    insp.appendChild(mLab);

    ["top", "right", "bottom", "left"].forEach((side) => {
      const lab = document.createElement("label");
      lab.textContent = "margin." + side;
      const input = document.createElement("input");
      input.type = "number";
      input.min = "0";
      input.step = "0.5";
      const cur = (page.margin && page.margin[side] != null)
        ? page.margin[side]
        : (page.marginMm != null ? page.marginMm : 2);
      input.value = String(cur);
      input.addEventListener("change", () => {
        page.margin = page.margin || {};
        page.margin[side] = Number(input.value);
        reflowElements();
        renderAll();
      });
      lab.appendChild(input);
      insp.appendChild(lab);
    });

    const modeLab = document.createElement("label");
    modeLab.textContent = "spacing ระหว่าง block";
    const modeSel = document.createElement("select");
    [
      ["custom", "กำหนดเอง (custom)"],
      ["margin", "เท่า margin ขอบ"],
      ["none", "ไม่เว้น (ขอบติดกัน)"],
    ].forEach(([v, t]) => {
      const o = document.createElement("option");
      o.value = v;
      o.textContent = t;
      if (String(page.spacingMode || "custom").toLowerCase() === v) o.selected = true;
      modeSel.appendChild(o);
    });
    modeSel.addEventListener("change", () => {
      if (canvasTools) canvasTools.pushHistory();
      page.spacingMode = modeSel.value;
      reflowElements();
      renderAll();
    });
    modeLab.appendChild(modeSel);
    insp.appendChild(modeLab);

    const modeHint = document.createElement("p");
    modeHint.className = "muted";
    const modeNow = String(page.spacingMode || "custom").toLowerCase();
    if (modeNow === "none") {
      modeHint.textContent = "ชิดกันและทับขอบเล็กน้อยให้เส้นดูเป็นเส้นเดียว (canvas ↔ PDF)";
    } else if (modeNow === "margin") {
      modeHint.textContent = "ใช้ค่า marginMm เดียวกันทั้งข้างและล่าง";
    } else {
      modeHint.textContent =
        "ตั้ง below / beside แยกได้ · 0 = ชิดขอบ (collapse) · ลอง 0.2–0.5 ถ้าต้องการช่องว่างบาง ๆ";
    }
    insp.appendChild(modeHint);

    if (modeNow === "custom") {
      const sharedLab = document.createElement("label");
      sharedLab.textContent = "spacingMm (ทั้งคู่ ถ้าไม่แยก)";
      const sharedIn = document.createElement("input");
      sharedIn.type = "number";
      sharedIn.min = "0";
      sharedIn.step = "0.1";
      sharedIn.value = String(page.spacingMm != null ? page.spacingMm : 2);
      sharedIn.addEventListener("change", () => {
        if (canvasTools) canvasTools.pushHistory();
        page.spacingMm = Number(sharedIn.value);
        reflowElements();
        renderAll();
      });
      sharedLab.appendChild(sharedIn);
      insp.appendChild(sharedLab);

      const belowLab = document.createElement("label");
      belowLab.textContent = "spacingBelowMm (block ล่าง)";
      const belowIn = document.createElement("input");
      belowIn.type = "number";
      belowIn.min = "0";
      belowIn.step = "0.1";
      belowIn.placeholder = "ใช้ spacingMm";
      belowIn.value = page.spacingBelowMm != null ? String(page.spacingBelowMm) : "";
      belowIn.addEventListener("change", () => {
        if (canvasTools) canvasTools.pushHistory();
        if (belowIn.value === "") delete page.spacingBelowMm;
        else page.spacingBelowMm = Number(belowIn.value);
        reflowElements();
        renderAll();
      });
      belowLab.appendChild(belowIn);
      insp.appendChild(belowLab);

      const besideLab = document.createElement("label");
      besideLab.textContent = "spacingBesideMm (block ข้าง)";
      const besideIn = document.createElement("input");
      besideIn.type = "number";
      besideIn.min = "0";
      besideIn.step = "0.1";
      besideIn.placeholder = "ใช้ spacingMm";
      besideIn.value = page.spacingBesideMm != null ? String(page.spacingBesideMm) : "";
      besideIn.addEventListener("change", () => {
        if (canvasTools) canvasTools.pushHistory();
        if (besideIn.value === "") delete page.spacingBesideMm;
        else page.spacingBesideMm = Number(besideIn.value);
        reflowElements();
        renderAll();
      });
      besideLab.appendChild(besideIn);
      insp.appendChild(besideLab);
    }

    const borderLab = document.createElement("label");
    borderLab.className = "check-lab";
    const borderCb = document.createElement("input");
    borderCb.type = "checkbox";
    borderCb.checked = String(page.border || "none").toLowerCase() === "thin";
    borderCb.addEventListener("change", () => {
      if (canvasTools) canvasTools.pushHistory();
      page.border = borderCb.checked ? "thin" : "none";
      renderAll();
    });
    borderLab.appendChild(borderCb);
    borderLab.appendChild(document.createTextNode(" เส้นขอบหน้า (page border)"));
    insp.appendChild(borderLab);

    const contentBorderLab = document.createElement("label");
    contentBorderLab.className = "check-lab";
    const contentBorderCb = document.createElement("input");
    contentBorderCb.type = "checkbox";
    contentBorderCb.checked = String(page.contentBorder || "none").toLowerCase() === "thin";
    contentBorderCb.addEventListener("change", () => {
      if (canvasTools) canvasTools.pushHistory();
      page.contentBorder = contentBorderCb.checked ? "thin" : "none";
      renderAll();
    });
    contentBorderLab.appendChild(contentBorderCb);
    contentBorderLab.appendChild(document.createTextNode(" กรอบโซนเนื้อหา (content border — ไม่มีเส้นนอนแบ่ง block)"));
    insp.appendChild(contentBorderLab);

    const orient = document.createElement("label");
    orient.textContent = "orientation";
    const os = document.createElement("select");
    ["portrait", "landscape"].forEach((v) => {
      const o = document.createElement("option");
      o.value = v;
      o.textContent = v;
      if (String(page.orientation || "portrait") === v) o.selected = true;
      os.appendChild(o);
    });
    os.addEventListener("change", () => {
      if (canvasTools) canvasTools.pushHistory();
      page.orientation = os.value;
      reflowElements();
      renderAll();
    });
    orient.appendChild(os);
    insp.appendChild(orient);

    // qe11: page.pageNumber — automatic "n / m" under designer pages without a footer band.
    const pn = document.createElement("label");
    pn.textContent = "pageNumber (เลขหน้าอัตโนมัติ n / m) ";
    const pns = document.createElement("select");
    [["auto", "auto (แสดง)"], ["none", "none (ไม่แสดง)"]].forEach(([v, t]) => {
      const o = document.createElement("option");
      o.value = v;
      o.textContent = t;
      if (String(page.pageNumber || "auto").toLowerCase() === v) o.selected = true;
      pns.appendChild(o);
    });
    pns.addEventListener("change", () => {
      if (canvasTools) canvasTools.pushHistory();
      if (pns.value === "auto") delete page.pageNumber;
      else page.pageNumber = pns.value;
      renderAll();
    });
    pn.appendChild(pns);
    insp.appendChild(pn);
  }

  /** HEM-1074 Phase 3: columns of a config-table (inline / catalog preset + columnOverrides), like the canvas. */
  function tableColumnsFor(el, working) {
    if (working && Array.isArray(working.columns)) return working.columns;
    const p = resolveTablePreset(el);
    const base = (p && p.columns) || [];
    const TLE = global.TableLayoutEngine;
    return TLE && TLE.mergeColumns ? TLE.mergeColumns(base, el.columnOverrides) : base;
  }

  function tableRowMode(el, working) {
    const p = working || resolveTablePreset(el);
    return String((p && p.rowMode) || "").toLowerCase();
  }

  function bindingContextFor(el, working, path) {
    if (String(path).includes("monthLabel")) return "group-label";
    return tableRowMode(el, working) === "freedom" ? "freedom-row" : "entry";
  }

  /**
   * HEM-1074 Phase 3: map a picked row field onto a column by name (no c0..cN): target column = chosen id, else
   * the field name (dialysisRecords[].bloodFlow -> "bloodFlow"), created when missing (title = field label);
   * a blank / id-only title is filled. One binding per column + context (re-picking replaces the path).
   */
  function addColumnBinding(el, working, path, opt, targetColumn) {
    const context = bindingContextFor(el, working, path);
    let column = targetColumn || guessColumn(path);
    const title = (opt && opt.label ? String(opt.label) : "") || column;
    const special = column === "month" || column === "day" || column === "lab";
    if (!special) {
      const cols = tableColumnsFor(el, working);
      const hit = cols.find((c) => String(c.id || "").toLowerCase() === column.toLowerCase());
      if (working) {
        working.columns = working.columns || [];
        const w = working.columns.find((c) => String(c.id || "").toLowerCase() === column.toLowerCase());
        if (w) {
          column = w.id;
          if (!w.title || w.title === w.id) w.title = title;
        } else {
          const oldLen = working.columns.length;
          working.columns.push({ id: column, title, weight: 1, center: false, isLab: false, cellKind: "text" });
          if (el.chrome && Array.isArray(el.chrome.columnWidthsMm) && el.chrome.columnWidthsMm.length === oldLen) {
            const last = el.chrome.columnWidthsMm[el.chrome.columnWidthsMm.length - 1];
            if (String(last || "").trim() === "*") el.chrome.columnWidthsMm.splice(el.chrome.columnWidthsMm.length - 1, 0, "14");
            else el.chrome.columnWidthsMm.push("14");
          }
        }
        commitWorking(el, working);
      } else if (hit) {
        column = hit.id;
        if (!hit.title || hit.title === hit.id) {
          el.columnOverrides = (el.columnOverrides || []).filter((o) => o.id !== hit.id)
            .concat([Object.assign({}, hit, { title })]);
        }
      } else {
        el.columnOverrides = (el.columnOverrides || []).concat([{ id: column, title, weight: 1 }]);
      }
    }
    el.bindings = el.bindings || [];
    const same = el.bindings.find((b) => String(b.column).toLowerCase() === column.toLowerCase() && b.context === context);
    if (same) same.path = path;
    else el.bindings.push({ path, column, context });
    return column;
  }

  /**
   * HEM-1074 Phase 3: same test as HprpLayoutRules.DialysisSpec — the HD / HDF tables on
   * defaultForm.dialysis.hdRows / hdfRows are positional (c0..cN): Save / Publish reject added, removed or
   * re-pointed columns, so the field picker does not offer them there.
   */
  function isPositionalDialysisTable(el) {
    const rows = String(el.bindRows || "").trim().toLowerCase();
    const hit = (sfx) => rows === sfx || rows.endsWith("." + sfx);
    if (hit("dialysis.hdrows") || hit("dialysis.hdfrows")) return true;
    return (el.bindings || []).some((b) => /dialysis\.hdf?rows\[\]\./i.test(String((b && b.path) || "")));
  }

  function rowsPathOf(el, b) {
    const p = String((b && b.path) || "");
    if (p.indexOf("[]") > 0) return p.slice(0, p.indexOf("[]"));
    return el._bindRowsScope || el.bindRows || "";
  }

  function renderBindings(insp, el, working) {
    const head = document.createElement("p");
    head.innerHTML = "<strong>Field mapping</strong>";
    insp.appendChild(head);
    (el.bindings || []).forEach((b, i) => {
      const row = document.createElement("div");
      row.className = "bind-row";
      row.dataset.bindIndex = String(i);
      row.innerHTML = "<span class=\"muted\">" + escapeHtml(b.column) + " ← " + escapeHtml(b.path) + "</span>";
      const del = document.createElement("button");
      del.type = "button";
      del.textContent = "×";
      del.addEventListener("click", () => {
        el.bindings.splice(i, 1);
        renderAll();
      });
      row.appendChild(del);
      insp.appendChild(row);
      insp.appendChild(renderBindingEditor(el, working, b));
    });

    if (bindCatalog && schemaPicker()) {
      renderScopedBindingPicker(insp, el, working);
      return;
    }
    const tableSchema = (adapterSchema && adapterSchema.fields) ? adapterSchema : bindSchema;
    if (tableSchema && tableSchema.fields) {
      const pick = document.createElement("select");
      pick.innerHTML = "<option value=\"\">Map field…</option>";
      flattenFields(tableSchema.fields).forEach((f) => {
        const opt = document.createElement("option");
        opt.value = JSON.stringify(f);
        opt.textContent = f.path;
        pick.appendChild(opt);
      });
      pick.addEventListener("change", () => {
        if (!pick.value) return;
        const f = JSON.parse(pick.value);
        if (canvasTools) canvasTools.pushHistory();
        addColumnBinding(el, working, f.path, f, null);
        pick.value = "";
        renderAll();
      });
      insp.appendChild(pick);
    }
  }

  /** HEM-1074 Phase 3: per-binding editor — column, path (scoped picker), context, format, emptyText, prefix / suffix. */
  function renderBindingEditor(el, working, b) {
    const box = document.createElement("div");
    box.className = "bind-row-edit";
    box.style.marginLeft = "8px";
    const set = (key, v) => {
      if (canvasTools) canvasTools.pushHistory();
      if (v === undefined || v === "") delete b[key];
      else b[key] = v;
      renderAll();
    };

    const colIn = document.createElement("select");
    colIn.className = "bind-col";
    colIn.title = "column id";
    const ids = tableColumnsFor(el, working).map((c) => String(c.id || "")).filter(Boolean);
    if (b.column && ids.indexOf(b.column) < 0) ids.push(b.column);
    ids.forEach((id) => {
      const o = document.createElement("option");
      o.value = id;
      o.textContent = id;
      if (id === b.column) o.selected = true;
      colIn.appendChild(o);
    });
    colIn.value = b.column || "";
    colIn.addEventListener("change", () => set("column", colIn.value));
    box.appendChild(colIn);

    const pathIn = document.createElement("input");
    pathIn.type = "text";
    pathIn.className = "bind-path";
    pathIn.value = b.path || "";
    pathIn.placeholder = "dialysisRecords[].bp";
    const rowsPath = rowsPathOf(el, b);
    attachBindPicker(pathIn, rowsPath ? { mode: "column", rowsPath } : { mode: "any" });
    pathIn.addEventListener("change", () => set("path", normalizeBindPath(pathIn.value.trim()) || b.path));
    box.appendChild(pathIn);

    const ctxSel = document.createElement("select");
    ctxSel.className = "bind-context";
    ["freedom-row", "entry", "group-label", "lab-historical"].forEach((c) => {
      const o = document.createElement("option");
      o.value = c;
      o.textContent = c;
      if (c === b.context) o.selected = true;
      ctxSel.appendChild(o);
    });
    ctxSel.value = b.context || "entry";
    ctxSel.addEventListener("change", () => set("context", ctxSel.value));
    box.appendChild(ctxSel);

    box.appendChild(formatPicker(b.format, (v) => set("format", v)));

    const emptyIn = document.createElement("input");
    emptyIn.type = "text";
    emptyIn.className = "bind-empty";
    emptyIn.placeholder = "emptyText (-)";
    emptyIn.value = b.emptyText != null ? String(b.emptyText) : "";
    emptyIn.style.width = "30%";
    emptyIn.addEventListener("change", () => set("emptyText", emptyIn.value));
    box.appendChild(emptyIn);
    box.appendChild(affixInputs(b));
    return box;
  }

  /** HEM-1074: pick the row array first, then only that array's item fields (no cross-array mixing). */
  function renderScopedBindingPicker(insp, el, working) {
    const guessRows = () => {
      if (el.bindRows) return el.bindRows;
      const first = (el.bindings || []).map((b) => String(b.path || "")).find((p) => p.indexOf("[]") > 0);
      return first ? first.slice(0, first.indexOf("[]")) : "";
    };
    const rowsLab = document.createElement("label");
    rowsLab.textContent = "แถวข้อมูล (rows array)";
    const rowsIn = document.createElement("input");
    rowsIn.type = "text";
    rowsIn.className = "hprp-scoped-rows";
    rowsIn.placeholder = "$.dialysisRecords";
    rowsIn.value = el._bindRowsScope || guessRows();
    attachBindPicker(rowsIn, { mode: "rows" });
    // HEM-1074 Phase 3: target column — a new named column (from the field) or an existing column id.
    const target = document.createElement("select");
    target.className = "hprp-scoped-target";
    target.title = "column";
    const positional = isPositionalDialysisTable(el);
    const t0 = document.createElement("option");
    t0.value = "";
    t0.textContent = "+ คอลัมน์ใหม่ (ชื่อ field)";
    target.appendChild(t0);
    tableColumnsFor(el, working).forEach((c) => {
      if (!c || !c.id) return;
      const o = document.createElement("option");
      o.value = String(c.id);
      o.textContent = String(c.id) + (c.title && c.title !== c.id ? " · " + c.title : "");
      target.appendChild(o);
    });
    const pick = document.createElement("select");
    pick.className = "hprp-scoped-field";
    let byPath = {};
    const fill = () => {
      pick.innerHTML = "<option value=\"\">Map field…</option>";
      byPath = {};
      const rowsPath = rowsIn.value.trim();
      (contextOptions({ mode: "column", rowsPath }) || []).forEach((o) => {
        const opt = document.createElement("option");
        opt.value = normalizeBindPath(o.path);
        byPath[opt.value] = o;
        opt.textContent = (o.badge ? "[" + o.badge + "] " : "") + (o.label ? o.label + " — " : "") + o.path;
        pick.appendChild(opt);
      });
    };
    rowsIn.addEventListener("change", () => {
      // UI-only scope (non-enumerable: never saved into the layout JSON).
      Object.defineProperty(el, "_bindRowsScope", { value: rowsIn.value.trim(), configurable: true, enumerable: false, writable: true });
      fill();
    });
    pick.addEventListener("change", () => {
      if (!pick.value) return;
      const path = pick.value;
      if (canvasTools) canvasTools.pushHistory();
      addColumnBinding(el, working, path, byPath[path], target.value || null);
      pick.value = "";
      renderAll();
    });
    fill();
    rowsLab.appendChild(rowsIn);
    insp.appendChild(rowsLab);
    if (positional) {
      const note = document.createElement("p");
      note.className = "muted hprp-dialysis-hint";
      note.textContent = "ตาราง Dialysis: เพิ่ม / ลบ / สลับลำดับคอลัมน์ (↑/↓) และเลือก field ที่จะผูกได้อิสระ (เช่น time, bp, map, pulse, bfr, ap, vp, subTotal, subRate, tmp, cond, ufr, totalUf, note หรือ c0..cN เดิม)";
      insp.appendChild(note);
    }
    insp.appendChild(target);
    insp.appendChild(pick);
  }

  function flattenFields(fields, out) {
    out = out || [];
    (fields || []).forEach((f) => {
      if (f.path) out.push(f);
      if (f.children) flattenFields(f.children, out);
    });
    return out;
  }

  function guessColumn(path) {
    if (path.includes("monthLabel")) return "month";
    if (path.includes("dayLabel")) return "day";
    if (path.includes("labIsHistorical")) return "lab";
    return path.split(".").pop().replace("[]", "");
  }

  function renderPresetActions(insp, el, working) {
    const save = document.createElement("button");
    save.type = "button";
    save.textContent = "Save as preset";
    save.addEventListener("click", async () => {
      const id = prompt("Preset id", working.id || "my-table-preset");
      if (!id) return;
      const body = Object.assign({}, working, { id, displayName: working.displayName || id });
      await apiRef(`/api/hprp/presets/tables/${encodeURIComponent(id)}`, {
        method: "PUT",
        body: JSON.stringify(body),
      });
      tablePresets[id] = body;
      el.presetId = id;
      el.tablePreset = undefined;
      setStatusRef("Saved preset " + id, "ok");
      renderAll();
    });
    insp.appendChild(save);

    const load = document.createElement("button");
    load.type = "button";
    load.textContent = "Load preset";
    load.addEventListener("click", () => {
      const ids = Object.keys(tablePresets);
      const id = prompt("Preset id\n" + ids.join(", "), el.presetId || ids[0] || "");
      if (!id || !tablePresets[id]) return;
      el.presetId = id;
      el.tablePreset = undefined;
      renderAll();
    });
    insp.appendChild(load);
  }

  function renderBoxFields(insp, el) {
    const note = document.createElement("p");
    note.className = "muted";
    note.textContent = "ขนาด (mm) — ลากขอบบน canvas หรือแก้ตรงนี้";
    insp.appendChild(note);
    ["xMm", "yMm", "wMm", "hMm"].forEach((key) => {
      const lab = document.createElement("label");
      lab.textContent = "box." + key;
      const input = document.createElement("input");
      input.type = "number";
      input.step = "0.5";
      if (key === "hMm") input.min = String(minHeightForElement(el));
      if (key === "wMm") input.min = String(MIN_BLOCK_W);
      input.value = String((el.box && el.box[key]) || 0);
      input.addEventListener("change", () => {
        if (canvasTools) canvasTools.pushHistory();
        el.box = el.box || {};
        let v = Number(input.value);
        if (key === "hMm") v = Math.max(minHeightForElement(el), v);
        if (key === "wMm") {
          v = Math.max(MIN_BLOCK_W, v);
          const m = pageMetrics();
          v = Math.min(maxWidthInRow(el, m.contentW, m.margins, m.gaps, m.scale), v);
        }
        el.box[key] = v;
        if (key === "wMm") el.manualWidth = true;
        reflowElements();
        renderAll();
      });
      lab.appendChild(input);
      insp.appendChild(lab);
    });
  }

  function addDataGrid() {
    ensureElements();
    promoteToDesignerIfNeeded();
    if (hemosheetLocked()) return;
    if (canvasTools) canvasTools.pushHistory();
    const m = pageMetrics();
    const id = "grid_" + Math.random().toString(36).slice(2, 7);
    const el = {
      id,
      type: "data-grid",
      band: "content",
      place: "below",
      bindRows: "$.rows",
      columnHeadersBind: "$.columnHeaders",
      box: { xMm: 0, yMm: 0, wMm: m.contentW, hMm: 120 },
      chrome: {
        border: "thin",
        fontSize: 7,
        headerFill: "$branding.sectionHeaderBackground",
        columnWidths: ["3", "*"],
      },
    };
    stateRef.draft.layout.elements.push(el);
    stateRef.draft.manifest.layoutMode = "designer";
    setSingleSelection(id);
    stateRef.selectedKey = null;
    reflowElements();
    renderAll();
    setStatusRef("Inserted data-grid (lab matrix). Save pack to persist.", "ok");
  }

  function addConfigTable(opts) {
    const inner = !!(opts && opts.inner);
    ensureElements();
    promoteToDesignerIfNeeded();
    if (hemosheetLocked()) return;
    const id = "tbl_" + Math.random().toString(36).slice(2, 7);
    const el = {
      id,
      type: "config-table",
      band: "content",
      presetId: "hct-epo-annual-v1",
      place: "below",
      box: { xMm: 0, yMm: 0, wMm: 100, hMm: 80 },
      bindings: [],
      chrome: { border: "thin" },
    };
    if (inner) {
      insertElementInnerBelow(el);
      return;
    }
    if (canvasTools) canvasTools.pushHistory();
    stateRef.draft.layout.elements.push(el);
    stateRef.draft.manifest.layoutMode = "designer";
    setSingleSelection(id);
    stateRef.selectedKey = null;
    reflowElements();
    renderAll();
  }

  function addHeader(presetId) {
    ensureElements();
    promoteToDesignerIfNeeded();
    if (hemosheetLocked()) return;
    if (canvasTools) canvasTools.pushHistory();
    const ids = Object.keys(headerPresets);
    const pid = presetId || "clinical-header-thaiur";
    if (!headerPresets[pid] && ids.length && !presetId) {
      // fall through — still reference id; catalog may load later
    }
    const id = "hdr_" + Math.random().toString(36).slice(2, 7);
    const el = {
      id,
      type: "header",
      band: "header",
      preset: headerPresets[pid] ? pid : (ids[0] || pid),
      place: "below",
      box: { xMm: 0, yMm: 0, wMm: 206, hMm: 27 },
    };
    const els = stateRef.draft.layout.elements;
    let insertAt = 0;
    for (let i = 0; i < els.length; i++) {
      if (resolveBand(els[i]) === "header" || resolveBand(els[i]) === "super-header") {
        insertAt = i + 1;
      }
    }
    els.splice(insertAt, 0, el);
    stateRef.draft.manifest.layoutMode = "designer";
    setSingleSelection(id);
    stateRef.selectedKey = null;
    reflowElements();
    renderAll();
    setStatusRef("Inserted header (" + el.preset + "). Save pack to persist.", "ok");
  }

  /**
   * Open a library header preset alone on the canvas for edit/save
   * (writes packages/library/headers/{id}.json — not a report .hprp).
   */
  /**
   * Phase 4: preview a library item with its own sample (shared library) when it has one; null otherwise
   * (callers keep their previous fallback sample).
   */
  function libraryTarget(kind, id) {
    return typeof global.StudioLibraryTarget === "function"
      ? global.StudioLibraryTarget(kind, id)
      : "packages/library/" + kind + "/" + id + ".json";
  }

  async function librarySample(kind, id) {
    try {
      return await apiRef(`/api/hprp/library/${encodeURIComponent(kind)}/${encodeURIComponent(id)}/sample-data?fallback=none`);
    } catch (_) {
      return null;
    }
  }

  async function openLibraryHeader(presetId) {
    await loadCatalogExtras({ silent: true });
    const pid = String(presetId || "").trim();
    let preset = headerPresets[pid];
    if (!preset) {
      try {
        preset = await apiRef(`/api/hprp/presets/headers/${encodeURIComponent(pid)}`);
        if (preset && preset.id) headerPresets[preset.id] = preset;
      } catch (_) {
        preset = null;
      }
    }
    if (!preset) return null;

    const working = JSON.parse(JSON.stringify(preset));
    const id = working.id || pid;
    working.id = id;
    const hMm = Number(working.titleRowHeightMm || 21.6) + Number(working.bottomRowHeightMm || 5.4);

    if (!stateRef) {
      console.error("[TableDesigner.openLibraryHeader] stateRef missing — init not called");
      return null;
    }

    stateRef.draft = {
      manifest: {
        id: "__library__/headers/" + id,
        displayName: working.displayName || id,
        layoutMode: "designer",
        layoutKind: "LibraryHeader",
      },
      layout: {
        page: { size: "A4", marginMm: 2, spacingMm: 2, border: "none" },
        elements: [
          {
            id: "hdr_lib",
            type: "header",
            band: "header",
            preset: id,
            headerPreset: working,
            place: "below",
            box: { xMm: 0, yMm: 0, wMm: 206, hMm: hMm > 0 ? hMm : 27 },
          },
        ],
        body: [],
      },
      labels: {},
    };
    selectedElementId = "hdr_lib";
    selectedElementIds = new Set(["hdr_lib"]);
    stateRef.selectedKey = null;

    sampleData = await librarySample("headers", id);
    if (!sampleData) {
      try {
        sampleData = await apiRef("/api/hprp/packages/clinical-01-hct-epo/sample-data");
      } catch (_) {
        sampleData = null;
      }
    }

    if (canvasTools) canvasTools.resetHistory();
    return { id: id, displayName: working.displayName || id };
  }

  async function saveLibraryHeader() {
    ensureElements();
    const el = (stateRef.draft.layout.elements || []).find((e) => e.type === "header");
    if (!el) throw new Error("No header element on canvas");
    const working = resolveHeaderPreset(el);
    if (!working) throw new Error("Header preset missing");
    ensureWorkingHeaderPreset(el, working);
    commitHeaderWorking(el, el.headerPreset);

    const id = (stateRef.libraryEdit && stateRef.libraryEdit.id)
      || el.preset
      || (el.headerPreset && el.headerPreset.id)
      || working.id;
    if (!id) throw new Error("Header preset id missing");

    const body = Object.assign({}, JSON.parse(JSON.stringify(el.headerPreset || working)), {
      id: id,
      displayName: (el.headerPreset && el.headerPreset.displayName)
        || working.displayName
        || (stateRef.libraryEdit && stateRef.libraryEdit.displayName)
        || id,
    });

    const result = await apiRef(`/api/hprp/presets/headers/${encodeURIComponent(id)}`, {
      method: "PUT",
      body: JSON.stringify(body),
    });
    const saved = (result && result.preset) || body;
    headerPresets[id] = saved;
    el.preset = id;
    el.headerPreset = JSON.parse(JSON.stringify(saved));
    renderAll();
    return result || {
      preset: saved,
      outputPath: libraryTarget("headers", id),
    };
  }

  async function deleteLibraryHeader(presetId) {
    const id = String(presetId || "").trim();
    if (!id) throw new Error("Header id required");
    if (!apiRef) throw new Error("API not ready");
    const result = await apiRef(`/api/hprp/presets/headers/${encodeURIComponent(id)}`, {
      method: "DELETE",
    });
    delete headerPresets[id];
    // If seed remains, reload catalog so seed reappears.
    await loadCatalogExtras({ silent: true });
    if (stateRef && stateRef.libraryEdit && stateRef.libraryEdit.id === id) {
      stateRef.libraryEdit = null;
    }
    if (global.LibraryStudio && typeof global.LibraryStudio.refresh === "function") {
      global.LibraryStudio.refresh();
    }
    return result;
  }

  async function openLibraryTable(presetId) {
    await loadCatalogExtras({ silent: true });
    const pid = String(presetId || "").trim();
    let preset = tablePresets[pid];
    if (!preset) {
      try {
        preset = await apiRef(`/api/hprp/presets/tables/${encodeURIComponent(pid)}`);
        if (preset && preset.id) tablePresets[preset.id] = preset;
      } catch (_) {
        preset = null;
      }
    }
    if (!preset) return null;

    const working = JSON.parse(JSON.stringify(preset));
    const id = working.id || pid;
    working.id = id;
    if (!stateRef) {
      console.error("[TableDesigner.openLibraryTable] stateRef missing — init not called");
      return null;
    }

    stateRef.draft = {
      manifest: {
        id: "__library__/tables/" + id,
        displayName: working.displayName || id,
        layoutMode: "designer",
        layoutKind: "LibraryTable",
      },
      layout: {
        page: { size: "A4", marginMm: 2, spacingMm: 2, border: "none" },
        elements: [
          {
            id: "tbl_lib",
            type: "config-table",
            band: "content",
            presetId: id,
            tablePreset: working,
            place: "below",
            box: { xMm: 0, yMm: 0, wMm: 206, hMm: 140 },
            bindings: [],
            chrome: Object.assign(
              { border: "thin" },
              working.chrome && working.chrome.columnWidths
                ? { columnWidths: working.chrome.columnWidths.slice() }
                : {}),
          },
        ],
        body: [],
      },
      labels: {},
    };
    selectedElementId = "tbl_lib";
    selectedElementIds = new Set(["tbl_lib"]);
    stateRef.selectedKey = null;

    const isMatrix =
      String(working.rowMode || "").toLowerCase() === "matrix"
      || id.indexOf("progress-note-checklist-matrix") === 0;
    sampleData = await librarySample("tables", id);
    if (!sampleData) {
      try {
        sampleData = await apiRef(
          isMatrix
            ? "/api/hprp/packages/clinical-05-progress-note-checklist/sample-data"
            : "/api/hprp/packages/clinical-01-hct-epo/sample-data");
      } catch (_) {
        sampleData = null;
      }
    }
    if (isMatrix && sampleData) {
      sampleData = normalizeSampleForThaiUrHeader(sampleData);
    }

    if (canvasTools) canvasTools.resetHistory();
    return { id: id, displayName: working.displayName || id };
  }

  async function saveLibraryTable() {
    ensureElements();
    const el = (stateRef.draft.layout.elements || []).find((e) => e.type === "config-table");
    if (!el) throw new Error("No config-table on canvas");
    const working = resolveTablePreset(el);
    if (!working) throw new Error("Table preset missing");
    ensureWorkingPreset(el, working);
    commitWorking(el, el.tablePreset);

    const id = (stateRef.libraryEdit && stateRef.libraryEdit.id)
      || el.presetId
      || (el.tablePreset && el.tablePreset.id)
      || working.id;
    if (!id) throw new Error("Table preset id missing");

    const body = Object.assign({}, JSON.parse(JSON.stringify(el.tablePreset || working)), {
      id: id,
      displayName: (el.tablePreset && el.tablePreset.displayName)
        || working.displayName
        || (stateRef.libraryEdit && stateRef.libraryEdit.displayName)
        || id,
    });

    const result = await apiRef(`/api/hprp/presets/tables/${encodeURIComponent(id)}`, {
      method: "PUT",
      body: JSON.stringify(body),
    });
    const saved = (result && result.preset) || body;
    tablePresets[id] = saved;
    el.presetId = id;
    el.tablePreset = JSON.parse(JSON.stringify(saved));
    renderAll();
    return result || {
      preset: saved,
      outputPath: libraryTarget("tables", id),
    };
  }

  async function deleteLibraryTable(presetId) {
    const id = String(presetId || "").trim();
    if (!id) throw new Error("Table id required");
    if (!apiRef) throw new Error("API not ready");
    const result = await apiRef(`/api/hprp/presets/tables/${encodeURIComponent(id)}`, {
      method: "DELETE",
    });
    delete tablePresets[id];
    await loadCatalogExtras({ silent: true });
    if (stateRef && stateRef.libraryEdit && stateRef.libraryEdit.id === id) {
      stateRef.libraryEdit = null;
    }
    if (global.LibraryStudio && typeof global.LibraryStudio.refresh === "function") {
      global.LibraryStudio.refresh();
    }
    return result;
  }

  async function openLibraryFragment(presetId) {
    await loadCatalogExtras({ silent: true });
    const pid = String(presetId || "").trim();
    let frag = fragmentPresets[pid];
    if (!frag) {
      try {
        frag = await apiRef(`/api/hprp/presets/fragments/${encodeURIComponent(pid)}`);
        if (frag && frag.id) fragmentPresets[frag.id] = frag;
      } catch (_) {
        frag = null;
      }
    }
    if (!frag || !Array.isArray(frag.elements) || !frag.elements.length) return null;

    const id = frag.id || pid;
    if (!stateRef) {
      console.error("[TableDesigner.openLibraryFragment] stateRef missing — init not called");
      return null;
    }

    const elements = JSON.parse(JSON.stringify(frag.elements));
    stateRef.draft = {
      manifest: {
        id: "__library__/fragments/" + id,
        displayName: frag.displayName || id,
        layoutMode: "designer",
        layoutKind: "LibraryFragment",
      },
      layout: {
        page: { size: "A4", marginMm: 2, spacingMm: 2, border: "none" },
        elements: elements,
        body: [],
      },
      labels: {},
    };
    const firstId = elements[0] && elements[0].id ? elements[0].id : null;
    setSingleSelection(firstId);
    stateRef.selectedKey = null;

    sampleData = await librarySample("fragments", id);
    if (!sampleData) {
      try {
        sampleData = await apiRef("/api/hprp/packages/clinical-01-hct-epo/sample-data");
      } catch (_) {
        sampleData = null;
      }
    }

    if (canvasTools) canvasTools.resetHistory();
    return { id: id, displayName: frag.displayName || id };
  }

  async function saveLibraryFragment() {
    ensureElements();
    const id = (stateRef.libraryEdit && stateRef.libraryEdit.id) || null;
    if (!id) throw new Error("Fragment id missing");
    const els = stateRef.draft.layout.elements || [];
    if (!els.length) throw new Error("No elements on canvas");

    const body = {
      id: id,
      displayName: (stateRef.libraryEdit && stateRef.libraryEdit.displayName)
        || (fragmentPresets[id] && fragmentPresets[id].displayName)
        || id,
      tags: (fragmentPresets[id] && fragmentPresets[id].tags) || [],
      elements: stripLibraryRefs(els),
    };

    const result = await apiRef(`/api/hprp/presets/fragments/${encodeURIComponent(id)}`, {
      method: "PUT",
      body: JSON.stringify(body),
    });
    const saved = (result && result.preset) || body;
    fragmentPresets[id] = saved;
    renderAll();
    return result || {
      preset: saved,
      outputPath: libraryTarget("fragments", id),
    };
  }

  async function deleteLibraryFragment(presetId) {
    const id = String(presetId || "").trim();
    if (!id) throw new Error("Fragment id required");
    if (!apiRef) throw new Error("API not ready");
    const result = await apiRef(`/api/hprp/presets/fragments/${encodeURIComponent(id)}`, {
      method: "DELETE",
    });
    delete fragmentPresets[id];
    await loadCatalogExtras({ silent: true });
    if (stateRef && stateRef.libraryEdit && stateRef.libraryEdit.id === id) {
      stateRef.libraryEdit = null;
    }
    if (global.LibraryStudio && typeof global.LibraryStudio.refresh === "function") {
      global.LibraryStudio.refresh();
    }
    return result;
  }

  function uniqueElementId(base, taken) {
    let id = base || "el";
    let n = 0;
    while (taken.has(id)) {
      n += 1;
      id = base + "_" + n;
    }
    taken.add(id);
    return id;
  }

  function insertFragment(fragmentId) {
    ensureElements();
    promoteToDesignerIfNeeded();
    if (hemosheetLocked()) return;
    const frag = fragmentPresets[fragmentId];
    if (!frag || !Array.isArray(frag.elements) || !frag.elements.length) {
      setStatusRef("Fragment not found: " + fragmentId, "err");
      return;
    }
    if (canvasTools) canvasTools.pushHistory();
    const taken = new Set(stateRef.draft.layout.elements.map((e) => e.id));
    const clones = frag.elements.map((src) => {
      const c = JSON.parse(JSON.stringify(src));
      c.id = uniqueElementId(c.id || c.type || "frag", taken);
      // Phase 4: fragments are copied inline; the ref only records where they came from (usage tracking).
      c.libraryRef = { kind: "fragments", id: fragmentId };
      return c;
    });
    const els = stateRef.draft.layout.elements;
    let insertAt = els.length;
    if (selectedElementId) {
      const idx = els.findIndex((e) => e.id === selectedElementId);
      if (idx >= 0) insertAt = idx + 1;
    }
    els.splice(insertAt, 0, ...clones);
    stateRef.draft.manifest.layoutMode = "designer";
    setSingleSelection(clones[0].id);
    stateRef.selectedKey = null;
    reflowElements();
    renderAll();
    setStatusRef("Inserted fragment " + fragmentId + " (" + clones.length + " elements)", "ok");
  }

  function addFragmentPrompt() {
    const ids = Object.keys(fragmentPresets);
    if (!ids.length) {
      setStatusRef("No fragments in catalog yet", "err");
      return;
    }
    const id = prompt("Fragment id\n" + ids.join(", "), ids.indexOf("copay-duo-v1") >= 0 ? "copay-duo-v1" : ids[0]);
    if (!id) return;
    insertFragment(id);
  }

  function getCatalogSnapshot() {
    return {
      headers: headerPresets,
      tables: tablePresets,
      fragments: fragmentPresets,
    };
  }

  function getSelectedElement() {
    return findElementById(selectedElementId);
  }

  function collectElementsByIds(ids) {
    const want = new Set(ids || []);
    const out = [];
    function walk(list) {
      (list || []).forEach((e) => {
        if (isGroup(e)) walk(e.children);
        else if (want.has(e.id)) out.push(e);
      });
    }
    walk(stateRef.draft.layout.elements || []);
    return out;
  }

  // A fragment is stored without the libraryRef stamps its elements got when inserted elsewhere
  // (the stamp is re-applied with the new fragment id on the next insert).
  function stripLibraryRefs(els) {
    return JSON.parse(JSON.stringify(els)).map((e) => { delete e.libraryRef; return e; });
  }

  function saveFragmentFromSelection(ids) {
    return (async () => {
      ensureElements();
      const want = Array.isArray(ids) && ids.length
        ? ids
        : getSelectedIdsInLayoutOrder();
      if (!want.length) {
        setStatusRef("Select element(s) first (Shift+click for multi)", "err");
        return;
      }
      const els = collectElementsByIds(want);
      if (!els.length) {
        setStatusRef("No matching selection", "err");
        return;
      }
      const id = prompt("Fragment id", "my-fragment-v1");
      if (!id) return;
      const displayName = prompt("Display name", id) || id;
      const body = {
        id,
        displayName,
        tags: [],
        elements: stripLibraryRefs(els),
      };
      const result = await apiRef(`/api/hprp/presets/fragments/${encodeURIComponent(id)}`, {
        method: "PUT",
        body: JSON.stringify(body),
      });
      const saved = (result && result.preset) || body;
      fragmentPresets[id] = saved;
      const path = (result && result.outputPath) || libraryTarget("fragments", id);
      setStatusRef("Saved fragment " + id + " → " + path, "ok");
      if (global.LibraryStudio && typeof global.LibraryStudio.refresh === "function") {
        global.LibraryStudio.refresh();
      }
      return result;
    })();
  }

  /**
   * Add current canvas selection to Library:
   * - 1 header → header preset
   * - 1 config-table → table preset
   * - otherwise (1+ any / mixed / multi) → fragment
   */
  function addSelectionToLibrary() {
    return (async () => {
      ensureElements();
      const ids = getSelectedIdsInLayoutOrder();
      if (!ids.length) {
        setStatusRef("Select element(s) first — Shift+click to multi-select", "err");
        return;
      }
      const els = (stateRef.draft.layout.elements || []).filter((e) => ids.indexOf(e.id) >= 0);
      if (els.length === 1 && els[0].type === "header") {
        await saveHeaderPresetFromElement(els[0]);
        return;
      }
      if (els.length === 1 && els[0].type === "config-table") {
        await saveTablePresetFromElement(els[0]);
        return;
      }
      await saveFragmentFromSelection(ids);
    })();
  }

  function saveHeaderPresetFromElement(el) {
    return (async () => {
      if (!el || el.type !== "header") {
        setStatusRef("Select a header element", "err");
        return;
      }
      const working = resolveHeaderPreset(el) || { columns: [], metaLines: [], bottomFields: [] };
      const id = prompt("Header preset id", working.id || el.preset || "my-header-preset");
      if (!id) return;
      const body = Object.assign({}, JSON.parse(JSON.stringify(working)), {
        id,
        displayName: working.displayName || id,
      });
      await apiRef(`/api/hprp/presets/headers/${encodeURIComponent(id)}`, {
        method: "PUT",
        body: JSON.stringify(body),
      });
      headerPresets[id] = body;
      el.preset = id;
      delete el.headerPreset;
      setStatusRef("Saved header preset " + id, "ok");
      if (global.LibraryStudio && typeof global.LibraryStudio.refresh === "function") {
        global.LibraryStudio.refresh();
      }
      renderAll();
    })();
  }

  function saveTablePresetFromElement(el) {
    return (async () => {
      if (!el || el.type !== "config-table") {
        setStatusRef("Select a table element", "err");
        return;
      }
      const working = resolveTablePreset(el) || { columns: [] };
      const id = prompt("Table preset id", working.id || el.presetId || "my-table-preset");
      if (!id) return;
      const body = Object.assign({}, JSON.parse(JSON.stringify(working)), {
        id,
        displayName: working.displayName || id,
      });
      await apiRef(`/api/hprp/presets/tables/${encodeURIComponent(id)}`, {
        method: "PUT",
        body: JSON.stringify(body),
      });
      tablePresets[id] = body;
      el.presetId = id;
      delete el.tablePreset;
      setStatusRef("Saved table preset " + id, "ok");
      if (global.LibraryStudio && typeof global.LibraryStudio.refresh === "function") {
        global.LibraryStudio.refresh();
      }
      renderAll();
    })();
  }

  function addGroup() {
    ensureElements();
    promoteToDesignerIfNeeded();
    if (hemosheetLocked()) return;
    if (canvasTools) canvasTools.pushHistory();
    const id = "group_" + Math.random().toString(36).slice(2, 7);
    const childId = "box_" + Math.random().toString(36).slice(2, 7);
    const el = {
      id,
      type: "group",
      direction: "column",
      band: "content",
      place: "below",
      box: { xMm: 0, yMm: 0, wMm: 206, hMm: 10 },
      chrome: { border: "thin" },
      children: [
        {
          id: childId,
          type: "box-text",
          band: "content",
          place: "below",
          box: { xMm: 0, yMm: 0, wMm: 206, hMm: 6 },
          text: "หัวข้อกลุ่ม",
          align: "left",
          chrome: { border: "none", fontSize: 7.5 },
        },
      ],
    };
    stateRef.draft.layout.elements.push(el);
    stateRef.draft.manifest.layoutMode = "designer";
    setSingleSelection(id);
    stateRef.selectedKey = null;
    reflowElements();
    renderAll();
  }

  function addBoxText(opts) {
    const inner = !!(opts && opts.inner);
    ensureElements();
    promoteToDesignerIfNeeded();
    if (hemosheetLocked()) return;
    const id = "box_" + Math.random().toString(36).slice(2, 7);
    const el = {
      id,
      type: "box-text",
      band: "content",
      place: "below",
      box: { xMm: 0, yMm: 0, wMm: inner ? 100 : 206, hMm: 5 },
      text: "หัวข้อ",
      align: "center",
      chrome: { border: "thin", headerFill: "$branding.sectionHeaderBackground", fontSize: 7.5 },
    };
    if (inner) {
      insertElementInnerBelow(el);
      return;
    }
    if (canvasTools) canvasTools.pushHistory();
    stateRef.draft.layout.elements.push(el);
    stateRef.draft.manifest.layoutMode = "designer";
    setSingleSelection(id);
    stateRef.selectedKey = null;
    reflowElements();
    renderAll();
  }

  // HEM-1074: new field-row segments come from the active schema catalog (schema-picker.js). The clinical-10
  // example binds are kept only when that schema has them; otherwise segments start unbound (no bind-unknown on
  // strict publish) and the user picks the field via the Smart Picker.
  function newFieldRowSegment(kind) {
    const SP = schemaPicker();
    if (SP && SP.defaultFieldRowSegment) return SP.defaultFieldRowSegment(kind, bindCatalog || rebuildBindCatalog());
    return kind === "options"
      ? { kind: "options", label: "หัวข้อ", flex: 1, options: [{ value: "ตัวเลือก 1", label: "ตัวเลือก 1" }, { value: "ตัวเลือก 2", label: "ตัวเลือก 2" }] }
      : { kind: "text", label: "หัวข้อ", flex: 1.2, blankLine: true };
  }

  function newFieldRowSegments() {
    return [newFieldRowSegment("options"), newFieldRowSegment("text")];
  }

  function addFieldRow(opts) {
    const inner = !!(opts && opts.inner);
    ensureElements();
    promoteToDesignerIfNeeded();
    if (hemosheetLocked()) return;
    const id = "frow_" + Math.random().toString(36).slice(2, 7);
    const el = {
      id,
      type: "field-row",
      band: "content",
      place: "below",
      box: { xMm: 0, yMm: 0, wMm: inner ? 100 : 206, hMm: 7 },
      segments: newFieldRowSegments(),
      chrome: { border: "thin", headerFill: "#ffffff", fontSize: 8 },
    };
    if (inner) {
      insertElementInnerBelow(el);
      return;
    }
    if (canvasTools) canvasTools.pushHistory();
    stateRef.draft.layout.elements.push(el);
    stateRef.draft.manifest.layoutMode = "designer";
    setSingleSelection(id);
    stateRef.selectedKey = null;
    reflowElements();
    renderAll();
    setStatusRef("Inserted field-row (☑ options / fill-in). Save pack to persist.", "ok");
  }

  function addNarrative() {
    ensureElements();
    promoteToDesignerIfNeeded();
    if (hemosheetLocked()) return;
    if (canvasTools) canvasTools.pushHistory();
    const m = pageMetrics();
    const id = "narr_" + Math.random().toString(36).slice(2, 7);
    const el = {
      id,
      type: "narrative",
      band: "content",
      place: "below",
      box: { xMm: 0, yMm: 0, wMm: m.contentW, hMm: 40 },
      paragraphs: [
        { text: "หัวข้อเอกสาร", role: "title", align: "center", sub: false },
        { text: "ย่อหน้าแรก — แก้ข้อความได้ใน Inspector", align: "left", sub: false },
      ],
      chrome: { border: "thin", fontSize: 11, rowHeightMm: 3.5 },
    };
    stateRef.draft.layout.elements.push(el);
    stateRef.draft.manifest.layoutMode = "designer";
    setSingleSelection(id);
    stateRef.selectedKey = null;
    reflowElements();
    renderAll();
    setStatusRef("Inserted narrative (Word-lite). Save pack to persist.", "ok");
  }

  function addPageOf() {
    ensureElements();
    promoteToDesignerIfNeeded();
    if (hemosheetLocked()) return;
    if (canvasTools) canvasTools.pushHistory();
    const id = "pageof_" + Math.random().toString(36).slice(2, 7);
    stateRef.draft.layout.elements.push({
      id,
      type: "page-of",
      band: "super-footer",
      place: "below",
      box: { xMm: 0, yMm: 0, wMm: 206, hMm: 5 },
      text: "{current} / {total}",
      align: "center",
      chrome: { border: "none", fontSize: 8 },
    });
    stateRef.draft.manifest.layoutMode = "designer";
    setSingleSelection(id);
    stateRef.selectedKey = null;
    reflowElements();
    renderAll();
  }

  function syncBodyClass() {
    document.body.classList.toggle("mode-wysiwyg", isStudioCanvas());
    document.body.classList.toggle("mode-designer-layout", isStudioCanvas());
    document.body.classList.remove("mode-composition");
    const pane = document.getElementById("designerStudioPane");
    if (pane) pane.classList.remove("hidden");
  }

  function renderAll() {
    if (!isStudioCanvas()) return;
    promoteToDesignerIfNeeded();
    syncBodyClass();
    renderCanvas();
    renderInspector();
    renderLayers();
  }

  /** Phase 6: hidden (never printed) / locked (Studio-only) flags from the Layers panel. */
  function setLayerFlag(id, flag, on) {
    const el = findElementById(id);
    if (!el) return;
    if (canvasTools) canvasTools.pushHistory();
    if (on) el[flag] = true;
    else delete el[flag];
    reflowElements();
    renderAll();
    if (setStatusRef) {
      const what = flag === "hidden" ? (on ? "ซ่อน (ไม่พิมพ์)" : "แสดง") : (on ? "ล็อก" : "ปลดล็อก");
      setStatusRef(id + " · " + what, "ok");
    }
  }

  function layerLabel(el) {
    let text = "";
    if (typeof el.text === "string") text = el.text;
    else if (Array.isArray(el.items) && el.items[0]) text = String(el.items[0].text || el.items[0].bind || "");
    else if (Array.isArray(el.segments) && el.segments[0]) text = String(el.segments[0].label || el.segments[0].bind || "");
    text = text.replace(/\s+/g, " ").trim();
    if (text.length > 28) text = text.slice(0, 27) + "…";
    return text;
  }

  /**
   * Phase 6 Layers panel (Figma-like): every element by band in flow order, groups expanded.
   * Click select (Shift add) · eye = hidden · lock = locked · keyboard: ↑/↓ focus, Enter select,
   * Alt+↑/↓ move, H hide, L lock, Delete remove.
   */
  function renderLayers() {
    const host = document.getElementById("layersPanel");
    if (!host) return;
    if (!isStudioCanvas() || !isDesignerPackage() || isCSharpHemosheet()) {
      host.innerHTML = "";
      host.classList.add("hidden");
      return;
    }
    host.classList.remove("hidden");
    const focusedId = host.contains(document.activeElement) && document.activeElement.dataset
      ? document.activeElement.dataset.layerId
      : null;
    ensureElements();
    const els = stateRef.draft.layout.elements || [];
    host.innerHTML = "";
    host.setAttribute("aria-label", "Layers");

    const head = document.createElement("div");
    head.className = "layers-head";
    head.innerHTML = "<strong>Layers</strong> <span class=\"muted\">" + flattenElementIds(els).length + " · 👁 ซ่อน = ไม่พิมพ์ · 🔒 ล็อกในสตูดิโอ</span>";
    host.appendChild(head);

    const tree = document.createElement("div");
    tree.className = "layers-tree";
    tree.setAttribute("role", "tree");
    tree.setAttribute("aria-label", "Layers");
    tree.setAttribute("aria-multiselectable", "true");
    host.appendChild(tree);

    const rows = [];
    function addRow(el, level) {
      const row = document.createElement("div");
      const selected = isElementSelected(el.id);
      row.className = "layer-row" + (selected ? " selected" : "") + (el.hidden ? " is-hidden" : "") + (el.locked ? " is-locked" : "");
      row.setAttribute("role", "treeitem");
      row.setAttribute("aria-level", String(level));
      row.setAttribute("aria-selected", selected ? "true" : "false");
      if (isGroup(el)) row.setAttribute("aria-expanded", "true");
      row.dataset.layerId = el.id;
      row.tabIndex = -1;
      row.style.paddingLeft = (6 + (level - 1) * 14) + "px";

      const eye = document.createElement("button");
      eye.type = "button";
      eye.className = "layer-flag layer-eye";
      eye.textContent = el.hidden ? "◌" : "👁";
      eye.title = el.hidden ? "แสดง (พิมพ์)" : "ซ่อน (ไม่พิมพ์)";
      eye.setAttribute("aria-label", (el.hidden ? "Show " : "Hide ") + el.id);
      eye.setAttribute("aria-pressed", el.hidden ? "true" : "false");
      eye.tabIndex = -1;
      eye.addEventListener("click", (e) => {
        e.stopPropagation();
        setLayerFlag(el.id, "hidden", !el.hidden);
      });
      const lock = document.createElement("button");
      lock.type = "button";
      lock.className = "layer-flag layer-lock";
      lock.textContent = el.locked ? "🔒" : "🔓";
      lock.title = el.locked ? "ปลดล็อก" : "ล็อก (กันลาก/แก้/ลบในสตูดิโอ)";
      lock.setAttribute("aria-label", (el.locked ? "Unlock " : "Lock ") + el.id);
      lock.setAttribute("aria-pressed", el.locked ? "true" : "false");
      lock.tabIndex = -1;
      lock.addEventListener("click", (e) => {
        e.stopPropagation();
        setLayerFlag(el.id, "locked", !el.locked);
      });

      const name = document.createElement("span");
      name.className = "layer-name";
      const label = layerLabel(el);
      name.innerHTML = "<span class=\"layer-type\">" + escapeHtml(el.type) + "</span> " + escapeHtml(el.id)
        + (label ? " <span class=\"muted\">" + escapeHtml(label) + "</span>" : "");

      row.appendChild(eye);
      row.appendChild(lock);
      row.appendChild(name);
      row.addEventListener("click", (e) => {
        stateRef.selectedKey = null;
        if (e.shiftKey) toggleAdditiveSelection(el.id);
        else setSingleSelection(el.id);
        renderAll();
        const again = host.querySelector('[data-layer-id="' + el.id + '"]');
        if (again) again.focus({ preventScroll: true });
        const node = document.querySelector('.designer-element[data-element-id="' + el.id + '"], .designer-group-frame[data-element-id="' + el.id + '"]');
        if (node && node.scrollIntoView) node.scrollIntoView({ block: "nearest", inline: "nearest" });
      });
      tree.appendChild(row);
      rows.push(row);
      if (isGroup(el)) (el.children || []).forEach((c) => addRow(c, level + 1));
    }

    BANDS.forEach((band) => {
      const inBand = els.filter((e) => resolveBand(e) === band);
      if (!inBand.length) return;
      const bh = document.createElement("div");
      bh.className = "layers-band";
      bh.setAttribute("role", "presentation");
      bh.textContent = band;
      tree.appendChild(bh);
      inBand.forEach((e) => addRow(e, 1));
    });

    // Roving tabindex: one row in the tab order (focused → selected → first).
    const tabRow = rows.find((r) => r.dataset.layerId === focusedId)
      || rows.find((r) => r.classList.contains("selected"))
      || rows[0];
    if (tabRow) tabRow.tabIndex = 0;
    if (focusedId) {
      const f = rows.find((r) => r.dataset.layerId === focusedId);
      if (f) f.focus({ preventScroll: true });
    }

    tree.addEventListener("keydown", (e) => {
      const row = e.target.closest && e.target.closest(".layer-row");
      if (!row) return;
      const i = rows.indexOf(row);
      const id = row.dataset.layerId;
      const el = findElementById(id);
      if (e.key === "ArrowDown" || e.key === "ArrowUp") {
        e.preventDefault();
        if (e.altKey) {
          if (el && el.locked) return;
          moveElementInList(id, e.key === "ArrowUp" ? -1 : 1);
          const again = document.querySelector('#layersPanel [data-layer-id="' + id + '"]');
          if (again) again.focus();
          return;
        }
        const next = rows[Math.max(0, Math.min(rows.length - 1, i + (e.key === "ArrowDown" ? 1 : -1)))];
        if (next) {
          rows.forEach((r) => { r.tabIndex = -1; });
          next.tabIndex = 0;
          next.focus();
        }
        return;
      }
      if (e.key === "Enter" || e.key === " ") {
        e.preventDefault();
        row.dispatchEvent(new MouseEvent("click", { bubbles: true, shiftKey: e.shiftKey }));
        return;
      }
      if (!el || e.ctrlKey || e.metaKey) return;
      if (e.key === "h" || e.key === "H") {
        e.preventDefault();
        setLayerFlag(id, "hidden", !el.hidden);
      } else if (e.key === "l" || e.key === "L") {
        e.preventDefault();
        setLayerFlag(id, "locked", !el.locked);
      } else if (e.key === "Delete") {
        e.preventDefault();
        if (el.locked) {
          if (setStatusRef) setStatusRef("ชิ้นนี้ถูกล็อก — ปลดล็อกก่อนลบ", "err");
          return;
        }
        deleteElement(id);
      } else {
        return;
      }
      const again = document.querySelector('#layersPanel [data-layer-id="' + id + '"]');
      if (again) again.focus();
    });
  }

  async function onPackageOpened() {
    pdfOverlay.pages.forEach((u) => { try { URL.revokeObjectURL(u); } catch (_) { /* ignore */ } });
    pdfOverlay.pages = [];
    pdfOverlay.key = "";
    pdfOverlay.on = false;
    updateOverlayControls();
    clearElementSelection();
    stateRef.selectedKey = null;
    promoteToDesignerIfNeeded();
    await loadCatalogExtras();
    await loadSampleData();
    renderAll();
    if (canvasTools) canvasTools.resetHistory();
    if (setStatusRef) {
      setStatusRef("ลาก block วางข้าง/ล่าง · Shift+คลิกเลือกหลายชิ้น · Add to library", "ok");
    }
  }

  /**
   * HEM-1074: used by the PDF preview / overlay / download. It used to commit working presets into the
   * draft, which wrote derived columnOverrides (and layoutMode) into the model, so a later Save draft
   * stored them. Preview prep now runs on a detached copy (previewDraft); the draft is never changed here.
   * User edits still commit through the inspector / column handlers as before.
   */
  let previewDraft = null;
  let previewSourceJson = null;

  function prepareForPreview() {
    ensureElements();
    const copy = JSON.parse(JSON.stringify(stateRef.draft));
    if (!copy.layout) copy.layout = {};
    previewCommitTarget = copy;
    try {
    (copy.layout.elements || []).forEach((el) => {
      if (el.type === "config-table") {
        const preset = resolveTablePreset(el);
        if (preset) {
          ensureWorkingPreset(el, preset);
          commitWorking(el, el.tablePreset);
        }
      }
      if (el.type === "header") {
        const preset = resolveHeaderPreset(el);
        if (preset) {
          ensureWorkingHeaderPreset(el, preset);
          commitHeaderWorking(el, el.headerPreset);
        }
      }
    });
    } finally {
      previewCommitTarget = null;
    }
    if (!copy.manifest) copy.manifest = {};
    copy.manifest.layoutMode = "designer";
    previewDraft = copy;
    previewSourceJson = JSON.stringify(stateRef.draft);
  }

  /** Body for preview requests: the prepared copy if the draft has not changed since prepareForPreview. */
  function previewBody() {
    const d = stateRef.draft || {};
    if (previewDraft && previewSourceJson === JSON.stringify(d))
      return { manifest: previewDraft.manifest, layout: previewDraft.layout, labels: previewDraft.labels };
    return { manifest: d.manifest, layout: d.layout, labels: d.labels };
  }

  function isDesignerMode() {
    return isStudioCanvas();
  }

  global.TableDesigner = {
    isDesignerMode,
    isStudioCanvas,
    syncBodyClass,
    renderAll,
    onPackageOpened,
    prepareForPreview,
    ensureElements,
    promoteToDesignerIfNeeded,
    reflowElements,
    addConfigTable,
    addDataGrid,
    addHeader,
    openLibraryHeader,
    saveLibraryHeader,
    deleteLibraryHeader,
    openLibraryTable,
    saveLibraryTable,
    deleteLibraryTable,
    openLibraryFragment,
    saveLibraryFragment,
    deleteLibraryFragment,
    addBoxText,
    addFieldRow,
    addNarrative,
    addPageOf,
    addFragmentPrompt,
    insertFragment,
    getCatalogSnapshot,
    previewBody,
    getSelectedElement,
    bindPathOptions,
    refreshBindPathList,
    attachBindPicker,
    sampleHasPath,
    formatPicker,
    getBindCatalog: () => bindCatalog,
    refreshBindSchema,
    openBindPopover,
    getSelectedElementId: () => selectedElementId,
    getSelectedElementIds: () => getSelectedIdsInLayoutOrder(),
    addSelectionToLibrary,
    saveFragmentFromSelection,
    saveHeaderPresetFromElement,
    saveTablePresetFromElement,
    deleteElement,
    deleteElements,
    renderLayers,
    setLayerFlag,
    togglePdfOverlay,
    refreshPdfOverlay,
    loadCatalogExtras,
  };

  global.TableDesigner.init = function (state, els, api, setStatus, schedulePreview) {
    stateRef = state;
    elsRef = els;
    apiRef = api;
    setStatusRef = setStatus;
    schedulePreviewRef = schedulePreview;

    if (global.DesignerCanvasTools) {
      canvasTools = global.DesignerCanvasTools.create({
        getHost: () => document.getElementById("designerCanvas"),
        isActive: () => isStudioCanvas() && isDesignerPackage(),
        getSnapshot: () => {
          ensureElements();
          return {
            page: stateRef.draft.layout.page,
            elements: stateRef.draft.layout.elements,
            selectedElementId,
            selectedElementIds: [...selectedElementIds],
          };
        },
        applySnapshot: (snap) => {
          ensureElements();
          // Fresh deep clone — never share refs with history stack strings' parse trees across edits.
          const page = snap.page ? JSON.parse(JSON.stringify(snap.page)) : stateRef.draft.layout.page;
          const elements = Array.isArray(snap.elements)
            ? JSON.parse(JSON.stringify(snap.elements))
            : stateRef.draft.layout.elements;
          stateRef.draft.layout.page = page;
          stateRef.draft.layout.elements = elements;
          if (Array.isArray(snap.selectedElementIds) && snap.selectedElementIds.length) {
            selectedElementIds = new Set(snap.selectedElementIds);
            selectedElementId = snap.selectedElementId && selectedElementIds.has(snap.selectedElementId)
              ? snap.selectedElementId
              : snap.selectedElementIds[0];
          } else {
            setSingleSelection(snap.selectedElementId || null);
          }
          lastFlow = null;
        },
        onViewChanged: () => renderAll(),
      });
      canvasTools.wire();
    }

    window.addEventListener("keydown", onCanvasKeyDown);

    const overlayBtn = document.getElementById("btnCanvasOverlay");
    if (overlayBtn) overlayBtn.addEventListener("click", () => { togglePdfOverlay(); });
    const overlayRe = document.getElementById("btnCanvasOverlayRefresh");
    if (overlayRe) overlayRe.addEventListener("click", () => { refreshPdfOverlay(); });
    const overlayOp = document.getElementById("canvasOverlayOpacity");
    if (overlayOp) {
      overlayOp.addEventListener("input", () => {
        pdfOverlay.opacity = Math.max(0.1, Math.min(0.9, Number(overlayOp.value) / 100 || 0.5));
        document.querySelectorAll("#designerCanvas img.pdf-overlay").forEach((n) => { n.style.opacity = String(pdfOverlay.opacity); });
      });
    }

    const addBtn = document.getElementById("btnAddConfigTable");
    if (addBtn) addBtn.addEventListener("click", () => addConfigTable());
    const addGridBtn = document.getElementById("btnAddDataGrid");
    if (addGridBtn) addGridBtn.addEventListener("click", () => addDataGrid());
    const addTblInner = document.getElementById("btnAddConfigTableInner");
    if (addTblInner) addTblInner.addEventListener("click", () => addConfigTable({ inner: true }));
    const hdrBtn = document.getElementById("btnAddHeader");
    if (hdrBtn) hdrBtn.addEventListener("click", () => addHeader());
    const boxBtn = document.getElementById("btnAddBoxText");
    if (boxBtn) boxBtn.addEventListener("click", () => addBoxText());
    const boxInner = document.getElementById("btnAddBoxTextInner");
    if (boxInner) boxInner.addEventListener("click", () => addBoxText({ inner: true }));
    const fieldRowBtn = document.getElementById("btnAddFieldRow");
    if (fieldRowBtn) fieldRowBtn.addEventListener("click", () => addFieldRow());
    const groupBtn = document.getElementById("btnAddGroup");
    if (groupBtn) groupBtn.addEventListener("click", () => addGroup());
    const narrBtn = document.getElementById("btnAddNarrative");
    if (narrBtn) narrBtn.addEventListener("click", () => addNarrative());
    const pageOfBtn = document.getElementById("btnAddPageOf");
    if (pageOfBtn) pageOfBtn.addEventListener("click", () => addPageOf());
    const fragBtn = document.getElementById("btnAddFragment");
    if (fragBtn) fragBtn.addEventListener("click", () => addFragmentPrompt());
    const addLibBtn = document.getElementById("btnAddToLibrary");
    if (addLibBtn) {
      addLibBtn.addEventListener("click", () => {
        addSelectionToLibrary().catch((err) => {
          if (setStatusRef) setStatusRef(err.message || String(err), "err");
          else alert(err.message || err);
        });
      });
    }
  };
})(window);
