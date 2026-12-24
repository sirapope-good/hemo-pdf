const state = {
  list: [],
  selected: null,
  /** When set, canvas edits a library preset (not a report .hprp). */
  libraryEdit: null, // { kind: "headers", id, displayName }
  tab: "manifest",
  mode: "designer",
  draft: { manifest: {}, layout: { body: [] }, labels: {} },
  catalog: { widgets: [], blockTypes: [], sampleTemplateIds: [] },
  selectedKey: null,
  previewUrl: null,
  previewBlob: null,
  previewTimer: null,
  sampleScenario: "",
};

const DIALYSIS_WIDGET = "hemosheet.dialysis-records";
const DENSE_HEMOSHEET_KINDS = new Set(["DefaultForm", "ThaiUrForm"]);

const els = {
  token: document.getElementById("token"),
  tenant: document.getElementById("tenant"),
  list: document.getElementById("packageList"),
  editor: document.getElementById("jsonEditor"),
  title: document.getElementById("editorTitle"),
  status: document.getElementById("status"),
  palette: document.getElementById("palette"),
  bodyList: document.getElementById("bodyList"),
  inspector: document.getElementById("inspector"),
  pageCanvas: document.getElementById("pageCanvas"),
  preview: document.getElementById("previewFrame"),
  btnPreview: document.getElementById("btnPreview"),
  btnDownloadPdf: document.getElementById("btnDownloadPdf"),
  btnExport: document.getElementById("btnExport"),
  btnImport: document.getElementById("btnImport"),
  btnLabels: document.getElementById("btnLabels"),
  fileImport: document.getElementById("fileImportHprp"),
  sampleScenario: document.getElementById("sampleScenario"),
  previewEntityId: document.getElementById("previewEntityId"),
};

/* Phase 3: deep links from the Studio home (?id=&variant=&scope=global|tenant&tenant=),
   edit target (global vs tenant override) and admin-only write controls. */
const studioParams = new URLSearchParams(window.location.search);
const studioAccess = { isAdmin: true, writeEnabled: true, templateDb: false, loaded: false };
const WRITE_CONTROL_IDS = [
  "btnSave", "btnSaveJson", "btnPackThis", "btnPackThisJson", "btnPackAll", "btnImport",
  "btnLibSaveSelection", "btnLibDelete", "btnAddToLibrary",
  "btnSaveDraft", "btnPublishDraft", "btnDiscardDraft", "btnSaveAsNew",
];

function initAuthInputs() {
  try {
    const token = localStorage.getItem("hprp.token");
    if (token && els.token) els.token.value = token;
    const tenant = studioParams.get("tenant") || localStorage.getItem("hprp.tenant");
    if (tenant && els.tenant) els.tenant.value = tenant;
  } catch (_) { /* storage blocked */ }
  if (els.token)
    els.token.addEventListener("change", () => {
      try { localStorage.setItem("hprp.token", els.token.value.trim()); } catch (_) { /* ignore */ }
      loadAccess();
    });
  if (els.tenant)
    els.tenant.addEventListener("change", () => {
      try { localStorage.setItem("hprp.tenant", els.tenant.value.trim()); } catch (_) { /* ignore */ }
    });
  const scopeEl = document.getElementById("editScope");
  if (scopeEl) {
    const scope = studioParams.get("scope");
    if (scope === "tenant" || scope === "global") scopeEl.value = scope;
    let lastScope = scopeEl.value;
    scopeEl.addEventListener("change", () => {
      if (!confirmDiscard("การเปลี่ยนชั้นที่แก้ไข (ค่ากลาง/tenant)")) {
        scopeEl.value = lastScope;
        return;
      }
      lastScope = scopeEl.value;
      if (state.selected && !state.libraryEdit)
        openPackage(state.selected).catch((err) => setStatus(err.message, "err"));
    });
  }
}

function editScope() {
  const el = document.getElementById("editScope");
  return el && el.value === "tenant" ? "tenant" : "global";
}

function packageQuery(item) {
  const qs = new URLSearchParams();
  if (item.variant) qs.set("variant", item.variant);
  if (studioAccess.templateDb) {
    qs.set("scope", editScope());
    if (editScope() === "tenant") qs.set("tenant", els.tenant.value.trim() || "local");
  }
  const text = qs.toString();
  return text ? "?" + text : "";
}

function showEditLayer(layer, revision) {
  const el = document.getElementById("editLayer");
  if (!el) return;
  if (!layer) { el.textContent = ""; return; }
  const names = { file: "ไฟล์ต้นฉบับ (file seed)", global: "ค่ากลางที่แก้ไขแล้ว (global)", tenant: "override ของ tenant" };
  el.textContent = "แสดงจาก: " + (names[layer] || layer) + (revision ? " r" + revision : "");
  el.dataset.layer = layer;
}

function applyAccess() {
  const canWrite = studioAccess.isAdmin && studioAccess.writeEnabled;
  document.body.classList.toggle("studio-readonly", !canWrite);
  const badge = document.getElementById("readonlyBadge");
  if (badge) {
    badge.classList.toggle("hidden", canWrite);
    badge.textContent = studioAccess.isAdmin ? "ปิดการเขียน (writes disabled)" : "อ่านอย่างเดียว (read-only)";
  }
  if (!canWrite) {
    WRITE_CONTROL_IDS.forEach((id) => {
      const el = document.getElementById(id);
      if (el) { el.disabled = true; el.title = "ต้องเป็นผู้ดูแลระบบ (system admin) จึงจะบันทึกได้"; }
    });
    if (els.editor) els.editor.readOnly = true;
  }
  const scopeEl = document.getElementById("editScope");
  const target = document.getElementById("editTarget");
  if (target) target.classList.toggle("hidden", !studioAccess.templateDb);
  if (scopeEl) scopeEl.disabled = !studioAccess.templateDb;
}

async function loadAccess() {
  try {
    const me = await api("/api/hprp/me");
    studioAccess.isAdmin = !!(me && me.isAdmin);
    studioAccess.writeEnabled = !!(me && me.writeEnabled);
    studioAccess.templateDb = !!(me && me.templateDb);
  } catch (_) {
    studioAccess.isAdmin = false;
  }
  studioAccess.loaded = true;
  applyAccess();
}

async function openFromUrl() {
  // Phase 4: Studio home → คลังส่วนประกอบ → "เปิดแก้ไข" opens editor.html?library=kind:id
  const lib = studioParams.get("library");
  if (lib && lib.indexOf(":") > 0) {
    const kind = lib.slice(0, lib.indexOf(":"));
    const libId = lib.slice(lib.indexOf(":") + 1);
    if (kind === "headers" || kind === "header") return invokeOpenLibraryHeader(libId);
    if (kind === "tables" || kind === "table") return invokeOpenLibraryTable(libId);
    if (kind === "fragments" || kind === "fragment") return invokeOpenLibraryFragment(libId);
  }
  const id = studioParams.get("id");
  if (!id) return;
  const variant = studioParams.get("variant") || "";
  const norm = (v) => (!v || v === "default" ? "" : v);
  const item = (state.list || []).find((i) => i.id === id && norm(i.variant) === norm(variant))
    || { id, variant: norm(variant) || null, displayName: id };
  await openPackage(item);
}

function humanizeId(id) {
  if (!id) return "(empty)";
  const raw = String(id);
  const leaf = raw.includes(".") ? raw.split(".").pop() : raw;
  return leaf.replace(/[-_]/g, " ").replace(/\b\w/g, (c) => c.toUpperCase());
}

function recipeTitle(recipe) {
  if (!recipe) return "";
  return recipe.title || recipe.displayName || humanizeId(recipe.id);
}

function nodeKind(node) {
  if (!node) return "block";
  if (node.widget) return "dense";
  return "block";
}

function headers() {
  const token = els.token.value.trim() || "dev";
  return {
    Authorization: `Bearer ${token}`,
    "Content-Type": "application/json",
    "X-Tenant-Code": els.tenant.value.trim() || "local",
  };
}

function setStatus(text, kind) {
  els.status.textContent = text;
  els.status.className = "status" + (kind ? ` ${kind}` : "");
}

async function api(path, options) {
  const res = await fetch(path, { ...options, headers: { ...headers(), ...(options && options.headers) } });
  const text = await res.text();
  let body = null;
  try { body = text ? JSON.parse(text) : null; } catch { body = { raw: text }; }
  if (!res.ok) {
    const list = body && Array.isArray(body.errors)
      ? body.errors.map((e) => (typeof e === "string" ? e : (e && (e.messageTh || e.message)) || JSON.stringify(e)))
      : null;
    const errors = list
      ? list.join("\n")
      : (body && (body.message || body.error || body.title || body.raw)) || text || res.statusText;
    const err = new Error(typeof errors === "string" ? errors : JSON.stringify(errors));
    err.status = res.status;
    if (body && (body.code === "layout-invalid" || body.code === "bind-unknown")) err.problem = body;
    throw err;
  }
  return body;
}

function pretty(value) {
  return JSON.stringify(value ?? {}, null, 2);
}

function keyOf(item) {
  return `${item.id}#${item.variant || "default"}`;
}

function ensureLayout() {
  if (!state.draft.layout || typeof state.draft.layout !== "object")
    state.draft.layout = {};
  if (!Array.isArray(state.draft.layout.body))
    state.draft.layout.body = [];
  if (!Array.isArray(state.draft.layout.sections))
    state.draft.layout.sections = [];
  if (!Array.isArray(state.draft.layout.elements))
    state.draft.layout.elements = [];
  if (!state.draft.labels || typeof state.draft.labels !== "object")
    state.draft.labels = {};
}

/** Hemosheet packages edit layout.sections[]; clinical-01 style edits body[]. */
function usesSectionsMode() {
  ensureLayout();
  if ((state.draft.layout.sections || []).length > 0)
    return true;
  const id = (state.selected && state.selected.id) || "";
  return String(id).toLowerCase().includes("hemodialysis-record")
    || String(id).toLowerCase() === "clinical-03-hemodialysis-record"
    || String(id).toLowerCase() === "template-04-hemosheet";
}

function manifestLayoutKind() {
  return state.draft.manifest && state.draft.manifest.layoutKind;
}

function isDenseHemosheetForm() {
  return usesSectionsMode() && DENSE_HEMOSHEET_KINDS.has(manifestLayoutKind() || "");
}

function profileLabel(item) {
  if (!item) return "default";
  return item.profileLabel || item.layoutProfile || item.variant || "default";
}

function findDialysisSectionKey() {
  ensureLayout();
  const idx = state.draft.layout.sections.findIndex((n) => n && n.widget === DIALYSIS_WIDGET);
  return idx >= 0 ? "sections:" + idx : null;
}

function listSlot() {
  return usesSectionsMode() ? "sections" : "body";
}

function nodeList() {
  ensureLayout();
  return usesSectionsMode() ? state.draft.layout.sections : state.draft.layout.body;
}

function labelLang() {
  const fromManifest = state.draft.manifest && state.draft.manifest.language;
  if (fromManifest) return fromManifest;
  const keys = Object.keys(state.draft.labels || {});
  return keys[0] || "th";
}

function labelMap() {
  const lang = labelLang();
  if (!state.draft.labels[lang] || typeof state.draft.labels[lang] !== "object")
    state.draft.labels[lang] = {};
  return state.draft.labels[lang];
}

function recipeFor(node) {
  if (!node) return null;
  if (node.widget)
    return (state.catalog.widgets || []).find((w) => w.id === node.widget) || null;
  if (node.type)
    return (state.catalog.blockTypes || []).find((b) => b.id === node.type) || null;
  return null;
}

function allowedOn(recipe, templateId) {
  if (!recipe) return false;
  if (!recipe.allowedOn || recipe.allowedOn.length === 0) return true;
  const id = (templateId || "").toLowerCase();
  return recipe.allowedOn.some((x) => String(x).toLowerCase() === id);
}

function nodeAt(key) {
  ensureLayout();
  if (!key || key === "page")
    return pageObject();
  if (key === "header") return state.draft.layout.header || null;
  const hit = locate(key);
  return hit ? hit.value : null;
}

function pageObject() {
  if (!state.draft.layout.page || typeof state.draft.layout.page !== "object")
    state.draft.layout.page = { size: "A4" };
  return state.draft.layout.page;
}

function parsePath(key) {
  if (!key || key === "page") return [{ kind: "page" }];
  if (key === "header") return [{ kind: "header" }];
  return String(key).split("/").map((seg) => {
    const colon = seg.indexOf(":");
    if (colon < 0) return { kind: seg, index: 0 };
    return { kind: seg.slice(0, colon), index: Number(seg.slice(colon + 1)) };
  });
}

function locate(key) {
  ensureLayout();
  if (!key || key === "page") return { parent: state.draft.layout, prop: "page", value: pageObject() };
  if (key === "header") return { parent: state.draft.layout, prop: "header", value: state.draft.layout.header || null };
  const parts = parsePath(key);
  let parent = state.draft.layout;
  let value = parent;
  let prop = null;
  let index = null;
  for (const part of parts) {
    if (part.kind === "body" || part.kind === "sections" || part.kind === "nodes" || part.kind === "cells") {
      const list = part.kind === "body" ? parent.body
        : part.kind === "sections" ? parent.sections
        : part.kind === "cells" ? (parent.cells || [])
        : (parent.nodes || []);
      parent = list;
      index = part.index;
      prop = part.kind;
      value = list[part.index];
    } else {
      return null;
    }
  }
  return { parent, prop, index, value };
}

function setNodeAt(key, node) {
  ensureLayout();
  if (key === "page") {
    state.draft.layout.page = node;
    return;
  }
  if (key === "header") {
    state.draft.layout.header = node;
    return;
  }
  const hit = locate(key);
  if (!hit || !Array.isArray(hit.parent) || hit.index == null) return;
  if (node == null)
    hit.parent.splice(hit.index, 1);
  else
    hit.parent[hit.index] = node;
}

function parentKey(key) {
  if (!key || key === "page" || key === "header") return null;
  const i = key.lastIndexOf("/");
  if (i < 0) return "page";
  return key.slice(0, i);
}

function nodeTitle(node) {
  if (!node) return "(empty)";
  if (node.widget) return node.widget;
  if (node.type) return node.type;
  return "(untitled)";
}

function flushJsonEditor() {
  if (state.mode !== "json" || !state.selected) return;
  state.draft[state.tab] = JSON.parse(els.editor.value);
  ensureLayout();
}

function showJsonTab() {
  els.editor.value = pretty(state.draft[state.tab]);
}

function setMode(mode) {
  if (mode === "designer" && state.mode === "json") {
    try { flushJsonEditor(); } catch (err) {
      setStatus("Fix JSON before leaving advanced mode: " + err.message, "err");
      return;
    }
  }
  state.mode = mode;
  document.body.classList.toggle("mode-designer", mode === "designer");
  document.body.classList.toggle("mode-json", mode === "json");
  document.getElementById("btnModeDesigner").classList.toggle("active", mode === "designer");
  document.getElementById("btnModeJson").classList.toggle("active", mode === "json");
  if (mode === "json")
    showJsonTab();
  else {
    renderDesigner();
    if (!(window.TableDesigner && TableDesigner.isDesignerMode()))
      schedulePreview();
  }
}

function selectPackage(item) {
  state.selected = item;
  [...els.list.children].forEach((li) => {
    li.classList.toggle("active", li.dataset.key === keyOf(item));
  });
}

function sampleScenarioEl() {
  if (window.TableDesigner && TableDesigner.isDesignerMode())
    return document.getElementById("designerSampleScenario");
  return els.sampleScenario;
}

function setButtonsEnabled(on) {
  const lib = !!state.libraryEdit;
  [
    "btnValidate", "btnSave", "btnPackThis", "btnValidateJson", "btnSaveJson", "btnPackThisJson",
    "btnPreview", "btnDownloadPdf", "btnDesignerDownloadPdf", "btnExport", "btnLabels",
  ].forEach((id) => {
    const el = document.getElementById(id);
    if (!el) return;
    if (!on) {
      el.disabled = true;
      return;
    }
    // Library edit: Save only (no pack / export / PDF against a report id)
    if (lib && id !== "btnSave" && id !== "btnSaveJson") {
      el.disabled = true;
      return;
    }
    el.disabled = false;
  });
  els.editor.disabled = !on;
  if (studioAccess.loaded) applyAccess();
  if (typeof updateDraftControls === "function" && draftUi) {
    if (lib || !on) draftUi.pending = null;
    updateDraftControls();
  }
}

async function enterLibraryEditMode(opened) {
  state.libraryEdit = {
    kind: opened.kind,
    id: opened.id,
    displayName: opened.displayName || opened.id,
  };
  state.selected = {
    id: "__library__/" + opened.kind + "/" + opened.id,
    displayName: opened.displayName,
    library: true,
  };
  state.selectedKey = null;
  [...els.list.children].forEach((li) => li.classList.remove("active"));
  els.title.textContent = "Library · " + (opened.displayName || opened.id);
  setButtonsEnabled(true);
  const btnSave = document.getElementById("btnSave");
  const folder = opened.kind === "headers"
    ? "headers"
    : opened.kind === "tables"
      ? "tables"
      : "fragments";
  const label = opened.kind === "headers" ? "header" : opened.kind === "tables" ? "table" : "fragment";
  const target = libraryTargetLabel(folder, opened.id);
  if (btnSave) {
    btnSave.textContent = "Save library " + label;
    btnSave.title = studioAccess.templateDb
      ? "บันทึกเป็น revision ใหม่ในคลังกลาง (DB): " + folder + "/" + opened.id + " — แม่แบบที่ใช้อยู่จะเห็นทันที"
      : "Write " + target;
  }
  state.mode = "designer";
  document.body.classList.add("mode-designer");
  document.body.classList.remove("mode-json");
  const btnDes = document.getElementById("btnModeDesigner");
  const btnJson = document.getElementById("btnModeJson");
  if (btnDes) btnDes.classList.add("active");
  if (btnJson) btnJson.classList.remove("active");
  if (typeof TableDesigner.renderAll === "function") TableDesigner.renderAll();
  else renderDesigner();
  setStatus("แก้ไข " + label + " บน canvas · Save → " + target, "ok");
}

/** Where a library save goes: shared library in the template DB (Phase 4), else packages/library files. */
function libraryTargetLabel(folder, id) {
  return studioAccess.templateDb
    ? "คลังกลาง (DB) " + folder + "/" + id
    : "packages/library/" + folder + "/" + id + ".json";
}
window.StudioLibraryTarget = libraryTargetLabel;
window.StudioAccess = studioAccess;

async function openLibraryHeaderImpl(presetId) {
  setStatus("กำลังเปิด Library header: " + presetId + "…", "ok");
  if (els.title) els.title.textContent = "Library · loading…";
  if (window.StudioUi) StudioUi.showCanvasSkeleton();

  const run = async () => {
    if (!window.TableDesigner || typeof TableDesigner.openLibraryHeader !== "function") {
      throw new Error("TableDesigner.openLibraryHeader is not available — hard refresh (Ctrl+F5)");
    }
    await TableDesigner.loadCatalogExtras({ silent: true });
    const opened = await TableDesigner.openLibraryHeader(presetId);
    if (!opened) throw new Error("Header preset not found: " + presetId);
    await enterLibraryEditMode({ kind: "headers", id: opened.id, displayName: opened.displayName });
  };
  if (window.StudioUi) await StudioUi.withBusy("Opening header…", run);
  else await run();
}

async function openLibraryTableImpl(presetId) {
  setStatus("กำลังเปิด Library table: " + presetId + "…", "ok");
  if (els.title) els.title.textContent = "Library · loading…";
  if (window.StudioUi) StudioUi.showCanvasSkeleton();

  const run = async () => {
    if (!window.TableDesigner || typeof TableDesigner.openLibraryTable !== "function") {
      throw new Error("TableDesigner.openLibraryTable is not available — hard refresh (Ctrl+F5)");
    }
    await TableDesigner.loadCatalogExtras({ silent: true });
    const opened = await TableDesigner.openLibraryTable(presetId);
    if (!opened) throw new Error("Table preset not found: " + presetId);
    await enterLibraryEditMode({ kind: "tables", id: opened.id, displayName: opened.displayName });
  };
  if (window.StudioUi) await StudioUi.withBusy("Opening table…", run);
  else await run();
}

async function openLibraryFragmentImpl(presetId) {
  setStatus("กำลังเปิด Library fragment: " + presetId + "…", "ok");
  if (els.title) els.title.textContent = "Library · loading…";
  if (window.StudioUi) StudioUi.showCanvasSkeleton();

  const run = async () => {
    if (!window.TableDesigner || typeof TableDesigner.openLibraryFragment !== "function") {
      throw new Error("TableDesigner.openLibraryFragment is not available — hard refresh (Ctrl+F5)");
    }
    await TableDesigner.loadCatalogExtras({ silent: true });
    const opened = await TableDesigner.openLibraryFragment(presetId);
    if (!opened) throw new Error("Fragment preset not found: " + presetId);
    await enterLibraryEditMode({ kind: "fragments", id: opened.id, displayName: opened.displayName });
  };
  if (window.StudioUi) await StudioUi.withBusy("Opening fragment…", run);
  else await run();
}

/**
 * Global entry for Library tab. Must NOT reuse the impl function name on window —
 * classic scripts share function declarations with window.* and recurse forever.
 */
function invokeOpenLibraryHeader(presetId) {
  if (!confirmDiscard("การเปิดส่วนประกอบในคลัง")) return Promise.resolve();
  return openLibraryHeaderImpl(presetId).catch((err) => {
    console.error("[openLibraryHeader]", err);
    setStatus(err.message || String(err), "err");
  });
}
function invokeOpenLibraryTable(presetId) {
  if (!confirmDiscard("การเปิดส่วนประกอบในคลัง")) return Promise.resolve();
  return openLibraryTableImpl(presetId).catch((err) => {
    console.error("[openLibraryTable]", err);
    setStatus(err.message || String(err), "err");
  });
}
function invokeOpenLibraryFragment(presetId) {
  if (!confirmDiscard("การเปิดส่วนประกอบในคลัง")) return Promise.resolve();
  return openLibraryFragmentImpl(presetId).catch((err) => {
    console.error("[openLibraryFragment]", err);
    setStatus(err.message || String(err), "err");
  });
}

window.openLibraryHeader = invokeOpenLibraryHeader;
window.openLibraryTable = invokeOpenLibraryTable;
window.openLibraryFragment = invokeOpenLibraryFragment;
if (window.LibraryStudio && typeof LibraryStudio.setOpenHandlers === "function") {
  LibraryStudio.setOpenHandlers({
    headers: invokeOpenLibraryHeader,
    tables: invokeOpenLibraryTable,
    fragments: invokeOpenLibraryFragment,
  });
} else if (window.LibraryStudio && typeof LibraryStudio.setOpenHeader === "function") {
  LibraryStudio.setOpenHeader(invokeOpenLibraryHeader);
}

async function loadList() {
  if (window.StudioUi) StudioUi.showListSkeleton(els.list, 6);
  else els.list.innerHTML = `<li class="muted">Loading…</li>`;
  try {
    const items = await api("/api/hprp/packages");
    state.list = items || [];
    els.list.innerHTML = "";
    if (window.StudioUi) StudioUi.clearListLoading(els.list);
    if (!state.list.length) {
      els.list.innerHTML = `<li class="muted">No packages found</li>`;
      return;
    }
    for (const item of state.list) {
      const li = document.createElement("li");
      li.dataset.key = keyOf(item);
      const label = profileLabel(item);
      li.innerHTML = `<span class="id">${item.displayName || item.id}</span><span class="meta">${label}${item.variant ? " · " + item.variant : ""} · ${item.packed ? "packed" : "folder"}</span>`;
      li.addEventListener("click", () => {
        if (!confirmDiscard("การเปิดแม่แบบอื่น")) return;
        openPackage(item).catch((err) => setStatus(err.message, "err"));
      });
      els.list.appendChild(li);
    }
  } catch (err) {
    if (window.StudioUi) StudioUi.clearListLoading(els.list);
    throw err;
  }
}

async function loadCatalog() {
  state.catalog = await api("/api/hprp/catalog");
}

function renderPalette() {
  const templateId = state.selected && state.selected.id;
  const slot = listSlot();
  const widgets = (state.catalog.widgets || []).filter((w) => {
    if (!allowedOn(w, templateId)) return false;
    const recipeSlot = w.slot || "body";
    return recipeSlot === slot;
  });
  els.palette.innerHTML = "";
  const addGroup = (title) => {
    const g = document.createElement("div");
    g.className = "group";
    g.textContent = title;
    els.palette.appendChild(g);
  };
  const addRecipeButton = (recipe, onClick) => {
    const btn = document.createElement("button");
    btn.type = "button";
    const title = recipeTitle(recipe);
    btn.innerHTML = `<strong>${title}</strong><span class="pid">${recipe.id}</span>`;
    btn.title = (recipe.kind || "") + (recipe.allowedOn && recipe.allowedOn.length ? " · " + recipe.allowedOn.join(", ") : "");
    btn.addEventListener("click", onClick);
    els.palette.appendChild(btn);
  };
  if (slot === "sections")
    addGroup("Hemosheet sections");
  else
    addGroup("Clinical widgets");
  for (const recipe of widgets)
    addRecipeButton(recipe, () => addNode(newWidgetNode(recipe)));
  if (slot === "body") {
    addGroup("Body blocks");
    for (const recipe of state.catalog.blockTypes || [])
      addRecipeButton(recipe, () => addNode(newBlock(recipe.id)));
  }
}

function newWidgetNode(recipe) {
  const node = { widget: recipe.id };
  if (recipe.defaultColumns && recipe.defaultColumns.length)
    node.columns = recipe.defaultColumns.slice();
  if (recipe.defaultColumnsWhen && typeof recipe.defaultColumnsWhen === "object")
    node.columnsWhen = JSON.parse(JSON.stringify(recipe.defaultColumnsWhen));
  if (recipe.chromeDefaults && recipe.chromeDefaults.headerFill)
    node.chrome = { headerFill: recipe.chromeDefaults.headerFill };
  return node;
}

function newBlock(type) {
  if (type === "key-value-table")
    return { type, rows: [{ label: "", content: "" }] };
  if (type === "field-grid")
    return { type, columns: 2, fields: [] };
  if (type === "text")
    return { type, content: "" };
  if (type === "row")
    return {
      type: "row",
      gapMm: 2,
      cells: [
        { width: "*", nodes: [{ type: "text", content: "" }] },
        { width: "*", nodes: [{ type: "text", content: "" }] },
      ],
    };
  if (type === "column-stack")
    return { type: "column-stack", nodes: [{ type: "text", content: "" }] };
  return { type };
}

function addNode(node) {
  if (!state.selected) return;
  ensureLayout();
  if (!usesSectionsMode() && node.widget === "thaiur.header" && !state.draft.layout.header) {
    state.draft.layout.header = node;
    state.selectedKey = "header";
  } else if (usesSectionsMode()) {
    state.draft.layout.sections.push(node);
    state.selectedKey = "sections:" + (state.draft.layout.sections.length - 1);
  } else {
    const sel = state.selectedKey && locate(state.selectedKey);
    const target = sel && sel.value;
    if (target && Array.isArray(target.cells)) {
      target.cells.push({ width: "*", nodes: [node] });
      state.selectedKey = state.selectedKey + "/cells:" + (target.cells.length - 1);
    } else if (target && Array.isArray(target.nodes) && target.type === "column-stack") {
      target.nodes.push(node);
      state.selectedKey = state.selectedKey + "/nodes:" + (target.nodes.length - 1);
    } else if (sel && sel.prop === "cells" && sel.value && Array.isArray(sel.value.nodes)) {
      sel.value.nodes.push(node);
      state.selectedKey = state.selectedKey + "/nodes:" + (sel.value.nodes.length - 1);
    } else {
      state.draft.layout.body.push(node);
      state.selectedKey = "body:" + (state.draft.layout.body.length - 1);
    }
  }
  renderDesigner();
  schedulePreview();
}

function moveInParent(key, delta) {
  const hit = locate(key);
  if (!hit || !Array.isArray(hit.parent) || hit.index == null) return;
  const next = hit.index + delta;
  if (next < 0 || next >= hit.parent.length) return;
  const [item] = hit.parent.splice(hit.index, 1);
  hit.parent.splice(next, 0, item);
  const parent = parentKey(key);
  const last = parsePath(key).pop();
  state.selectedKey = (!parent || parent === "page")
    ? last.kind + ":" + next
    : parent + "/" + last.kind + ":" + next;
  renderDesigner();
  schedulePreview();
}

function moveListItem(index, delta) {
  const slot = listSlot();
  moveInParent(slot + ":" + index, delta);
}

function removeNode(key) {
  if (key === "header") {
    state.draft.layout.header = undefined;
    state.selectedKey = "page";
  } else if (key === "page") {
    return;
  } else {
    const parent = parentKey(key);
    setNodeAt(key, null);
    state.selectedKey = parent && parent !== "page" ? parent : "page";
  }
  renderDesigner();
  schedulePreview();
}

function renderBodyList() {
  ensureLayout();
  els.bodyList.innerHTML = "";
  const titleEl = document.getElementById("orderListTitle");
  const slot = listSlot();
  if (titleEl) {
    const variant = state.selected && state.selected.variant ? state.selected.variant : "default";
    titleEl.textContent = slot === "sections"
      ? `Sections order · ${variant}`
      : "Structure";
  }

  const pageLi = document.createElement("li");
  pageLi.className = (!state.selectedKey || state.selectedKey === "page") ? "active" : "";
  pageLi.innerHTML = `<span class="id">Page</span><span class="meta">size / margin / font</span>`;
  pageLi.addEventListener("click", () => { state.selectedKey = "page"; renderDesigner(); });
  els.bodyList.appendChild(pageLi);

  const labelsLi = document.createElement("li");
  labelsLi.className = state.selectedKey === "labels" ? "active" : "";
  labelsLi.innerHTML = `<span class="id">Labels</span><span class="meta">labels.${labelLang()}</span>`;
  labelsLi.addEventListener("click", () => { state.selectedKey = "labels"; renderDesigner(); });
  els.bodyList.appendChild(labelsLi);

  if (slot === "body") {
    const header = state.draft.layout.header;
    if (header)
      els.bodyList.appendChild(bodyItem("header", header, { header: true }));
  }
  const list = nodeList();
  list.forEach((node, i) => appendTree(els.bodyList, slot + ":" + i, node, {
    index: i,
    count: list.length,
    slot,
  }));
  renderPageCanvas();
}

function appendTree(ul, key, node, opts) {
  ul.appendChild(bodyItem(key, node, opts));
  if (!node) return;
  if (Array.isArray(node.cells)) {
    node.cells.forEach((cell, i) => {
      const cellKey = key + "/cells:" + i;
      ul.appendChild(bodyItem(cellKey, cell, {
        index: i,
        count: node.cells.length,
        slot: "cells",
        cell: true,
        width: cell.width,
      }));
      (cell.nodes || []).forEach((child, n) => {
        appendTree(ul, cellKey + "/nodes:" + n, child, {
          index: n,
          count: (cell.nodes || []).length,
          slot: "nodes",
          nested: true,
        });
      });
    });
  } else if (node.type === "column-stack" && Array.isArray(node.nodes)) {
    node.nodes.forEach((child, n) => {
      appendTree(ul, key + "/nodes:" + n, child, {
        index: n,
        count: node.nodes.length,
        slot: "nodes",
        nested: true,
      });
    });
  }
}

function bodyItem(key, node, opts) {
  const li = document.createElement("li");
  li.className = key === state.selectedKey ? "active" : "";
  if (opts.header) li.classList.add("header-node");
  if (opts.nested || opts.cell) li.classList.add("nested");
  if (opts.cell) li.classList.add("cell-node");
  if (isDenseHemosheetForm() && node && node.widget === DIALYSIS_WIDGET)
    li.classList.add("preview-affects");
  const title = opts.cell
    ? "cell " + (opts.width || "*")
    : nodeTitle(node);
  const slotLabel = opts.header ? "header" : ((opts.slot || "body") + "[" + opts.index + "]");
  li.innerHTML = `<span class="id">${title}</span><span class="meta">${slotLabel}</span>`;
  if (!opts.header) {
    li.draggable = true;
    li.addEventListener("dragstart", () => { state.dragKey = key; });
    li.addEventListener("dragover", (e) => e.preventDefault());
    li.addEventListener("drop", (e) => {
      e.preventDefault();
      if (!state.dragKey || state.dragKey === key) return;
      dropOnto(state.dragKey, key, opts);
      state.dragKey = null;
    });
  }
  li.addEventListener("click", () => {
    state.selectedKey = key;
    renderDesigner();
  });
  const actions = document.createElement("div");
  actions.className = "node-actions";
  if (!opts.header) {
    const up = document.createElement("button");
    up.type = "button";
    up.textContent = "Up";
    up.disabled = opts.index === 0;
    up.addEventListener("click", (e) => { e.stopPropagation(); moveInParent(key, -1); });
    const down = document.createElement("button");
    down.type = "button";
    down.textContent = "Down";
    down.disabled = opts.index === opts.count - 1;
    down.addEventListener("click", (e) => { e.stopPropagation(); moveInParent(key, 1); });
    actions.append(up, down);
    if (!usesSectionsMode() && !opts.cell) {
      const beside = document.createElement("button");
      beside.type = "button";
      beside.textContent = "Place beside";
      beside.addEventListener("click", (e) => { e.stopPropagation(); placeBeside(key); });
      actions.append(beside);
      if (String(key).includes("/cells:")) {
        const br = document.createElement("button");
        br.type = "button";
        br.textContent = "Break row";
        br.addEventListener("click", (e) => { e.stopPropagation(); breakRow(key); });
        actions.append(br);
      }
    }
  }
  const del = document.createElement("button");
  del.type = "button";
  del.textContent = "Remove";
  del.addEventListener("click", (e) => { e.stopPropagation(); removeNode(key); });
  actions.append(del);
  li.appendChild(actions);
  return li;
}

function dropOnto(fromKey, toKey) {
  const from = locate(fromKey);
  if (!from || from.value == null || !Array.isArray(from.parent)) return;
  const moving = from.value;
  from.parent.splice(from.index, 1);
  const to = locate(toKey);
  if (to && to.value && Array.isArray(to.value.cells)) {
    to.value.cells.push({ width: "*", nodes: [moving] });
  } else if (to && Array.isArray(to.parent)) {
    to.parent.splice(Math.min(to.index + 1, to.parent.length), 0, moving);
  } else {
    nodeList().push(moving);
  }
  renderDesigner();
  schedulePreview();
}

function placeBeside(key) {
  if (usesSectionsMode()) return;
  const hit = locate(key);
  if (!hit || !hit.value || hit.prop === "cells") return;
  const node = hit.value;
  if (!Array.isArray(hit.parent)) return;
  const row = {
    type: "row",
    gapMm: 2,
    cells: [
      { width: "*", nodes: [node] },
      { width: "*", nodes: [{ type: "text", content: "" }] },
    ],
  };
  hit.parent[hit.index] = row;
  state.selectedKey = key + "/cells:1/nodes:0";
  renderDesigner();
  schedulePreview();
}

function breakRow(key) {
  const parts = parsePath(key);
  const cellPart = parts.findIndex((p) => p.kind === "cells");
  if (cellPart < 0) return;
  const rowKey = parts.slice(0, cellPart).map((p) => p.kind + ":" + p.index).join("/");
  const nodeKey = key.includes("/nodes:") ? key : null;
  const rowHit = locate(rowKey);
  const nodeHit = nodeKey ? locate(nodeKey) : locate(key);
  if (!rowHit || !rowHit.value || !Array.isArray(rowHit.parent)) return;
  const lifted = nodeHit && nodeHit.value && nodeHit.prop === "nodes"
    ? nodeHit.value
    : (nodeHit && nodeHit.value && nodeHit.value.nodes && nodeHit.value.nodes[0]);
  if (!lifted) return;
  if (nodeHit && Array.isArray(nodeHit.parent) && nodeHit.prop === "nodes")
    nodeHit.parent.splice(nodeHit.index, 1);
  rowHit.parent.splice(rowHit.index + 1, 0, lifted);
  const parent = parentKey(rowKey);
  const last = parsePath(rowKey).pop();
  state.selectedKey = (!parent || parent === "page")
    ? last.kind + ":" + (rowHit.index + 1)
    : parent + "/" + last.kind + ":" + (rowHit.index + 1);
  renderDesigner();
  schedulePreview();
}

function renderSchematic() {
  /* Schematic pane replaced by Page canvas; kept as no-op for callers. */
}

function pageOrientation() {
  const page = pageObject();
  return String(page.orientation || "").toLowerCase() === "landscape" ? "landscape" : "portrait";
}

function selectCanvasKey(key) {
  state.selectedKey = key;
  renderDesigner();
}

function pageCardMeta(node, key) {
  const bits = [key];
  if (node && node.when) bits.push("when: " + node.when);
  if (node && node.widget) bits.push("dense C#");
  return bits.join(" · ");
}

function buildPageCard(key, node) {
  if (node && node.type === "row" && Array.isArray(node.cells)) {
    const wrap = document.createElement("div");
    wrap.className = "page-card-row";
    node.cells.forEach((cell, i) => {
      const cellKey = key + "/cells:" + i;
      const cellEl = document.createElement("div");
      cellEl.className = "page-card-cell" + (state.selectedKey === cellKey ? " active" : "");
      cellEl.style.flex = cell.width && String(cell.width).endsWith("%")
        ? String(cell.width).slice(0, -1)
        : "1";
      cellEl.addEventListener("click", (e) => {
        e.stopPropagation();
        selectCanvasKey(cellKey);
      });
      (cell.nodes || []).forEach((child, n) => {
        cellEl.appendChild(buildPageCard(cellKey + "/nodes:" + n, child));
      });
      wrap.appendChild(cellEl);
    });
    return wrap;
  }

  if (node && node.type === "column-stack" && Array.isArray(node.nodes)) {
    const stack = document.createElement("div");
    stack.className = "page-card block" + (key === state.selectedKey ? " active" : "");
    stack.innerHTML = `<div>${nodeTitle(node)}</div><div class="meta">${pageCardMeta(node, key)}</div>`;
    stack.addEventListener("click", (e) => {
      e.stopPropagation();
      selectCanvasKey(key);
    });
    node.nodes.forEach((child, n) => {
      stack.appendChild(buildPageCard(key + "/nodes:" + n, child));
    });
    return stack;
  }

  const el = document.createElement("div");
  const kind = nodeKind(node);
  el.className = "page-card " + kind + (key === state.selectedKey ? " active" : "");
  el.innerHTML = `<div>${nodeTitle(node)}</div><div class="meta">${pageCardMeta(node, key)}</div>`;
  el.draggable = true;
  el.addEventListener("click", (e) => {
    e.stopPropagation();
    selectCanvasKey(key);
  });
  el.addEventListener("dragstart", (e) => {
    e.dataTransfer.setData("text/plain", key);
    e.dataTransfer.effectAllowed = "move";
  });
  el.addEventListener("dragover", (e) => {
    e.preventDefault();
    e.dataTransfer.dropEffect = "move";
  });
  el.addEventListener("drop", (e) => {
    e.preventDefault();
    e.stopPropagation();
    const from = e.dataTransfer.getData("text/plain");
    if (from) dropOnto(from, key);
  });
  return el;
}

function renderPageCanvas() {
  if (!els.pageCanvas) return;
  els.pageCanvas.innerHTML = "";
  if (!state.selected) {
    els.pageCanvas.innerHTML = `<p class="muted">Select a package</p>`;
    return;
  }
  ensureLayout();
  const sheet = document.createElement("div");
  sheet.className = "page-sheet " + pageOrientation();
  const label = document.createElement("div");
  label.className = "page-sheet-label";
  label.textContent = "A4 " + pageOrientation() + " · " + (usesSectionsMode() ? "sections" : "body");
  sheet.appendChild(label);

  if (!usesSectionsMode() && state.draft.layout.header) {
    sheet.appendChild(buildPageCard("header", state.draft.layout.header));
  }

  const nodes = usesSectionsMode()
    ? (state.draft.layout.sections || [])
    : (state.draft.layout.body || []);
  const prefix = usesSectionsMode() ? "sections:" : "body:";
  if (!nodes.length) {
    const empty = document.createElement("p");
    empty.className = "muted";
    empty.textContent = usesSectionsMode()
      ? "No sections — add from palette (stacked order only; Place beside is off)."
      : "No body nodes — add from palette.";
    sheet.appendChild(empty);
  } else {
    nodes.forEach((node, i) => sheet.appendChild(buildPageCard(prefix + i, node)));
  }

  els.pageCanvas.appendChild(sheet);
}

function field(label, input) {
  const wrap = document.createElement("label");
  wrap.textContent = label;
  wrap.appendChild(input);
  return wrap;
}

function textInput(value, onChange) {
  const input = document.createElement("input");
  input.type = "text";
  input.value = value == null ? "" : String(value);
  input.addEventListener("change", () => onChange(input.value));
  return input;
}

function numberInput(value, onChange) {
  const input = document.createElement("input");
  input.type = "number";
  input.step = "0.1";
  input.value = value == null ? "" : String(value);
  input.addEventListener("change", () => {
    const n = Number(input.value);
    onChange(Number.isFinite(n) && input.value !== "" ? n : null);
  });
  return input;
}

function selectInput(value, options, onChange) {
  const sel = document.createElement("select");
  for (const opt of options) {
    const o = document.createElement("option");
    o.value = opt.value;
    o.textContent = opt.label;
    sel.appendChild(o);
  }
  sel.value = value == null ? "" : String(value);
  sel.addEventListener("change", () => onChange(sel.value));
  return sel;
}

function checkboxRow(label, checked, onChange) {
  const row = document.createElement("div");
  row.className = "row-inline";
  const input = document.createElement("input");
  input.type = "checkbox";
  input.checked = !!checked;
  input.addEventListener("change", () => onChange(input.checked));
  const span = document.createElement("span");
  span.textContent = label;
  row.append(input, span);
  return row;
}

function mutateSelected(mutator) {
  if (!state.selectedKey || state.selectedKey === "page") {
    const page = pageObject();
    mutator(page);
    state.draft.layout.page = page;
    renderDesigner();
    schedulePreview();
    return;
  }
  const node = nodeAt(state.selectedKey);
  if (!node) return;
  mutator(node);
  setNodeAt(state.selectedKey, node);
  renderDesigner();
  schedulePreview();
}

function workingColumnPlan(node, recipe) {
  if (node.columnPlan && node.columnPlan.length)
    return node.columnPlan.map((c) => ({ ...c }));
  return (recipe.defaultColumnPlan || []).map((c) => ({ ...c }));
}

function plansEqual(a, b) {
  if (!a || !b || a.length !== b.length) return false;
  return a.every((c, i) =>
    (c.bind || "") === (b[i].bind || "")
    && (c.labelKey || "") === (b[i].labelKey || "")
    && Number(c.weight || 0) === Number(b[i].weight || 0)
    && !!c.center === !!b[i].center
    && !!c.isLab === !!b[i].isLab);
}

function persistColumnPlan(node, recipe, plan) {
  if (plansEqual(plan, recipe.defaultColumnPlan || []))
    delete node.columnPlan;
  else
    node.columnPlan = plan;
}

function workingStringColumns(node, recipe) {
  if (Array.isArray(node.columns) && node.columns.length)
    return node.columns.map((c) => String(c));
  return ((recipe && recipe.defaultColumns) || []).map((c) => String(c));
}

function stringColsEqual(a, b) {
  if (!a || !b || a.length !== b.length) return false;
  return a.every((c, i) => String(c) === String(b[i]));
}

function persistStringColumns(node, recipe, cols) {
  if (stringColsEqual(cols, (recipe && recipe.defaultColumns) || []))
    delete node.columns;
  else
    node.columns = cols.slice();
}

function renderPageInspector() {
  const page = pageObject();
  const head = document.createElement("p");
  head.innerHTML = "<strong>Page</strong><br/><span class=\"muted\">มีผลเมื่อไฟล์ระบุค่า — ว่าง = ค่า C# เดิม</span>";
  els.inspector.appendChild(head);
  els.inspector.appendChild(field("size", textInput(page.size || "A4", (v) => mutateSelected((p) => { p.size = v.trim() || "A4"; }))));
  const margin = page.margin || {};
  const setSide = (side, v) => mutateSelected((p) => {
    p.margin = { ...(p.margin || {}) };
    if (v == null) delete p.margin[side];
    else p.margin[side] = v;
    if (!p.margin.top && p.margin.top !== 0 && !p.margin.right && p.margin.right !== 0
      && !p.margin.bottom && p.margin.bottom !== 0 && !p.margin.left && p.margin.left !== 0)
      delete p.margin;
  });
  els.inspector.appendChild(field("margin.top mm", numberInput(margin.top, (v) => setSide("top", v))));
  els.inspector.appendChild(field("margin.right mm", numberInput(margin.right, (v) => setSide("right", v))));
  els.inspector.appendChild(field("margin.bottom mm", numberInput(margin.bottom, (v) => setSide("bottom", v))));
  els.inspector.appendChild(field("margin.left mm", numberInput(margin.left, (v) => setSide("left", v))));
  els.inspector.appendChild(field("marginMm (shorthand ทุกด้าน)", numberInput(page.marginMm, (v) => mutateSelected((p) => {
    if (v == null) delete p.marginMm;
    else p.marginMm = v;
  }))));
  els.inspector.appendChild(field("spacingMm", numberInput(page.spacingMm, (v) => mutateSelected((p) => {
    if (v == null) delete p.spacingMm;
    else p.spacingMm = v;
  }))));
  const spacingHint = document.createElement("p");
  spacingHint.className = "muted";
  spacingHint.textContent = "clinical-05: ระยะใต้ thaiur.header ก่อนตาราง — ใส่ 0 เพื่อให้กรอบชิดกัน";
  els.inspector.appendChild(spacingHint);
  els.inspector.appendChild(field("fontSize", numberInput(page.fontSize, (v) => mutateSelected((p) => {
    if (v == null) delete p.fontSize;
    else p.fontSize = v;
  }))));
}

function renderCellInspector(cell) {
  const head = document.createElement("p");
  head.innerHTML = "<strong>Row cell</strong><br/><span class=\"muted\">width: * / 40% / 32mm</span>";
  els.inspector.appendChild(head);
  els.inspector.appendChild(field("width", textInput(cell.width || "*", (v) => mutateSelected((n) => {
    n.width = v.trim() || "*";
  }))));
}

function renderCapabilityStrip(node, recipe) {
  const note = document.createElement("p");
  note.className = "inspector-note";
  if (node.type === "row") {
    note.textContent = "แถว: ลูกใน cells อยู่แถวเดียวกัน — Place beside สร้างแถวนี้ / Break row ดึงบล็อกออกมา";
  } else if (recipe && (recipe.inspectorFields || []).includes("chrome.headerAlign")) {
    note.textContent = "แถบหัวคอลัมน์: headerAlign=top ชิดขอบบน · headerHeightMm / headerPaddingMm ปรับความสูงและ inset";
  } else if (recipe && recipe.kind === "dense" && !(recipe.inspectorFields || []).includes("columnPlan")
      && !(recipe.inspectorFields || []).includes("columns")) {
    note.textContent = "Widget หนาแน่น: แก้ได้เฉพาะ knobs ใน inspector (chrome/when) — พิกเซลในตารางยังเป็น C#";
  } else if (recipe && (recipe.inspectorFields || []).includes("columnPlan")) {
    note.textContent = "คอลัมน์ตารางข้อมูล (columnPlan) — เพิ่ม/ลบได้เฉพาะ bind ที่สูตรยอม";
  } else if (node.type === "field-grid") {
    note.textContent = "คอลัมน์กริด label/value — จำนวนช่อง + columnSpan ต่อฟิลด์ ไม่ใช่คอลัมน์ตารางข้อมูล";
  } else {
    return;
  }
  els.inspector.appendChild(note);
}

function renderBoxInspector(node) {
  const box = node.box || {};
  const title = document.createElement("p");
  title.innerHTML = "<strong>box</strong>";
  els.inspector.appendChild(title);
  const marginVal = box.marginMm == null ? "" : (Array.isArray(box.marginMm) ? box.marginMm.join(",") : String(box.marginMm));
  els.inspector.appendChild(field("box.marginMm", textInput(marginVal, (v) => mutateSelected((n) => {
    n.box = { ...(n.box || {}) };
    const parsed = parseInset(v);
    if (parsed == null) delete n.box.marginMm;
    else n.box.marginMm = parsed;
    if (!n.box.marginMm && n.box.paddingMm == null) delete n.box;
  }))));
  const padVal = box.paddingMm == null ? "" : (Array.isArray(box.paddingMm) ? box.paddingMm.join(",") : String(box.paddingMm));
  els.inspector.appendChild(field("box.paddingMm", textInput(padVal, (v) => mutateSelected((n) => {
    n.box = { ...(n.box || {}) };
    const parsed = parseInset(v);
    if (parsed == null) delete n.box.paddingMm;
    else n.box.paddingMm = parsed;
    if (!n.box.paddingMm && n.box.marginMm == null) delete n.box;
  }))));
}

function parseInset(raw) {
  const v = String(raw || "").trim();
  if (!v) return null;
  if (v.includes(",")) {
    const parts = v.split(",").map((s) => Number(s.trim())).filter((n) => Number.isFinite(n));
    return parts.length ? parts : null;
  }
  const n = Number(v);
  return Number.isFinite(n) ? n : null;
}

function renderFieldGridFields(node) {
  const title = document.createElement("p");
  title.innerHTML = "<strong>fields</strong>";
  els.inspector.appendChild(title);
  const fields = Array.isArray(node.fields) ? node.fields : [];
  fields.forEach((item, i) => {
    const card = document.createElement("div");
    card.className = "col-card";
    const labelVal = item && item.label && typeof item.label === "object" && item.label.$label
      ? "$" + item.label.$label
      : (item && typeof item.label === "string" ? item.label : "");
    card.appendChild(field("label", textInput(labelVal, (v) => mutateSelected((n) => {
      const copy = [...(n.fields || [])];
      const next = { ...(copy[i] || {}) };
      if (v.startsWith("$") && v.length > 1) next.label = { $label: v.slice(1) };
      else next.label = v;
      copy[i] = next;
      n.fields = copy;
    }))));
    card.appendChild(field("bind", textInput((item && item.bind) || "", (v) => mutateSelected((n) => {
      const copy = [...(n.fields || [])];
      copy[i] = { ...(copy[i] || {}), bind: v };
      n.fields = copy;
    }))));
    card.appendChild(field("columnSpan", numberInput((item && item.columnSpan) || 1, (v) => mutateSelected((n) => {
      const copy = [...(n.fields || [])];
      copy[i] = { ...(copy[i] || {}), columnSpan: v && v > 0 ? Math.round(v) : 1 };
      n.fields = copy;
    }))));
    const del = document.createElement("button");
    del.type = "button";
    del.textContent = "Remove field";
    del.addEventListener("click", () => mutateSelected((n) => {
      n.fields = (n.fields || []).filter((_, idx) => idx !== i);
    }));
    card.appendChild(del);
    els.inspector.appendChild(card);
  });
  const add = document.createElement("button");
  add.type = "button";
  add.textContent = "Add field";
  add.addEventListener("click", () => mutateSelected((n) => {
    n.fields = [...(n.fields || []), { label: "", bind: "", columnSpan: 1 }];
  }));
  els.inspector.appendChild(add);
}

function renderLabelsInspector() {
  ensureLayout();
  const lang = labelLang();
  const map = labelMap();
  const wrap = document.createElement("div");
  wrap.className = "labels-editor";
  const head = document.createElement("p");
  head.innerHTML = `<strong>Labels · ${lang}</strong>`;
  wrap.appendChild(head);
  const hint = document.createElement("p");
  hint.className = "muted";
  hint.textContent = "แก้ข้อความที่ใช้ผ่าน $label โดยไม่ต้องเปิด JSON mode";
  wrap.appendChild(hint);

  const keys = Object.keys(map).sort((a, b) => a.localeCompare(b));
  if (!keys.length) {
    const empty = document.createElement("p");
    empty.className = "muted";
    empty.textContent = "ยังไม่มีคีย์ — เพิ่มด้านล่าง หรือเลือก dense widget ที่มี labelKeys";
    wrap.appendChild(empty);
  }
  for (const key of keys) {
    const row = document.createElement("div");
    row.className = "label-row";
    const keyEl = document.createElement("code");
    keyEl.textContent = key;
    const input = textInput(map[key] || "", (v) => {
      if (!state.draft.labels[lang]) state.draft.labels[lang] = {};
      if (v.trim()) state.draft.labels[lang][key] = v;
      else delete state.draft.labels[lang][key];
      schedulePreview();
    });
    row.append(keyEl, input);
    wrap.appendChild(row);
  }

  const addRow = document.createElement("div");
  addRow.className = "label-row";
  const newKey = document.createElement("input");
  newKey.type = "text";
  newKey.placeholder = "newKey";
  const newVal = document.createElement("input");
  newVal.type = "text";
  newVal.placeholder = "value";
  const addBtn = document.createElement("button");
  addBtn.type = "button";
  addBtn.textContent = "Add";
  addBtn.addEventListener("click", () => {
    const k = newKey.value.trim();
    if (!k) return;
    if (!state.draft.labels[lang]) state.draft.labels[lang] = {};
    state.draft.labels[lang][k] = newVal.value;
    renderDesigner();
    schedulePreview();
  });
  addRow.append(newKey, newVal);
  wrap.appendChild(addRow);
  wrap.appendChild(addBtn);
  els.inspector.appendChild(wrap);
}

function renderInspector() {
  const key = state.selectedKey;
  els.inspector.innerHTML = "";
  if (key === "labels") {
    renderLabelsInspector();
    return;
  }
  if (!key || key === "page") {
    renderPageInspector();
    return;
  }
  const node = nodeAt(key);
  if (!node) {
    els.inspector.innerHTML = `<p class="muted">เลือกบล็อกในรายการ Page canvas หรือกด Page / Labels</p>`;
    return;
  }
  if (String(key).includes("/cells:") && Array.isArray(node.nodes) && !node.type && !node.widget) {
    renderCellInspector(node);
    return;
  }
  const recipe = recipeFor(node);
  const head = document.createElement("p");
  head.innerHTML = `<strong>${nodeTitle(node)}</strong><br/><span class="muted">${recipe ? recipe.kind : "custom"} · ${humanizeId(node.widget || node.type || "")}</span>`;
  els.inspector.appendChild(head);

  if (node.widget) {
    const dense = document.createElement("p");
    dense.className = "inspector-dense-note";
    dense.textContent = "กล่องนี้วาดใน C# (dense widget) — ปรับ chrome / labels / ลำดับเท่านั้น ไม่วาดพิกเซลภายในที่นี่";
    els.inspector.appendChild(dense);
  }

  renderCapabilityStrip(node, recipe);

  if (isDenseHemosheetForm() && node.widget !== DIALYSIS_WIDGET) {
    const note = document.createElement("p");
    note.className = "inspector-note";
    note.textContent = "แบบ " + (manifestLayoutKind() || "dense") + ": บล็อกนี้ยังไม่ขับ preview (ลำดับ/when/chrome ไม่มีผล) — แก้ hemosheet.dialysis-records เพื่อดูผลใน PDF";
    els.inspector.appendChild(note);
  }

  const fields = (recipe && recipe.inspectorFields) || [];
  if (fields.includes("when")) {
    const whenVal = Array.isArray(node.when) ? node.when.join(",") : (node.when || "");
    els.inspector.appendChild(field("when", textInput(whenVal, (v) => mutateSelected((n) => {
      const trimmed = v.trim();
      if (!trimmed) delete n.when;
      else if (trimmed.includes(",")) n.when = trimmed.split(",").map((s) => s.trim()).filter(Boolean);
      else n.when = trimmed;
    }))));
  }

  if (fields.includes("variant")) {
    els.inspector.appendChild(field("variant", textInput(node.variant || "", (v) => mutateSelected((n) => {
      if (v.trim()) n.variant = v.trim();
      else delete n.variant;
    }))));
  }

  if (fields.includes("fixedLinesFrom")) {
    els.inspector.appendChild(field("fixedLinesFrom", textInput(node.fixedLinesFrom || "", (v) => mutateSelected((n) => {
      if (v.trim()) n.fixedLinesFrom = v.trim();
      else delete n.fixedLinesFrom;
    }))));
  }

  if (fields.some((f) => f.startsWith("chrome"))) {
    const chrome = node.chrome || {};
    const clearChromeIfEmpty = (n) => {
      const c = n.chrome || {};
      const empty = !c.headerFill && !c.border && c.fontSize == null
        && c.rowHeightMm == null
        && c.headerHeightMm == null
        && !c.headerAlign
        && c.headerPaddingMm == null
        && !(c.columnWidths && c.columnWidths.length)
        && !(c.bandWeights && c.bandWeights.length);
      if (empty) delete n.chrome;
    };
    const fillInput = textInput(chrome.headerFill || "", (v) => mutateSelected((n) => {
      n.chrome = { ...(n.chrome || {}), headerFill: v.trim() || undefined };
      clearChromeIfEmpty(n);
    }));
    fillInput.placeholder = "$branding.sectionHeaderBackground หรือ #384BA8";
    els.inspector.appendChild(field("chrome.headerFill", fillInput));
    els.inspector.appendChild(field("chrome.border", selectInput(chrome.border || "", [
      { value: "", label: "(default thin)" },
      { value: "none", label: "none" },
      { value: "thin", label: "thin" },
      { value: "medium", label: "medium" },
    ], (v) => mutateSelected((n) => {
      n.chrome = { ...(n.chrome || {}), border: v || undefined };
      clearChromeIfEmpty(n);
    }))));
    els.inspector.appendChild(field("chrome.fontSize", numberInput(chrome.fontSize, (v) => mutateSelected((n) => {
      n.chrome = { ...(n.chrome || {}), fontSize: v };
      clearChromeIfEmpty(n);
    }))));

    if (fields.includes("chrome.headerHeightMm")) {
      const h = numberInput(chrome.headerHeightMm, (v) => mutateSelected((n) => {
        n.chrome = { ...(n.chrome || {}), headerHeightMm: v };
        clearChromeIfEmpty(n);
      }));
      h.placeholder = "ว่าง = ความสูงแถบหัวเดิม (mm)";
      els.inspector.appendChild(field("chrome.headerHeightMm", h));
    }

    if (fields.includes("chrome.headerAlign")) {
      els.inspector.appendChild(field("chrome.headerAlign", selectInput(chrome.headerAlign || "", [
        { value: "", label: "(default middle)" },
        { value: "top", label: "top — ชิดขอบบน" },
        { value: "middle", label: "middle" },
        { value: "bottom", label: "bottom" },
      ], (v) => mutateSelected((n) => {
        n.chrome = { ...(n.chrome || {}), headerAlign: v || undefined };
        clearChromeIfEmpty(n);
      }))));
    }

    if (fields.includes("chrome.headerPaddingMm")) {
      const pad = numberInput(chrome.headerPaddingMm, (v) => mutateSelected((n) => {
        n.chrome = { ...(n.chrome || {}), headerPaddingMm: v };
        clearChromeIfEmpty(n);
      }));
      pad.placeholder = "inset ในเซลล์หัว (mm)";
      els.inspector.appendChild(field("chrome.headerPaddingMm", pad));
    }

    if (fields.includes("chrome.rowHeightMm")) {
      const rowH = numberInput(chrome.rowHeightMm, (v) => mutateSelected((n) => {
        n.chrome = { ...(n.chrome || {}), rowHeightMm: v };
        clearChromeIfEmpty(n);
      }));
      rowH.placeholder = "ว่าง = budget อัตโนมัติ (mm)";
      els.inspector.appendChild(field("chrome.rowHeightMm", rowH));
    }

    if (fields.includes("chrome.columnWidths")) {
      const widthsVal = Array.isArray(chrome.columnWidths) ? chrome.columnWidths.join(",") : "";
      const widthsInput = textInput(widthsVal, (v) => mutateSelected((n) => {
        const parts = v.split(",").map((s) => s.trim()).filter(Boolean);
        n.chrome = { ...(n.chrome || {}), columnWidths: parts.length ? parts : undefined };
        clearChromeIfEmpty(n);
      }));
      widthsInput.placeholder = "เช่น 18mm,2.4,1.1,1.1";
      els.inspector.appendChild(field("chrome.columnWidths", widthsInput));
    }

    if (fields.includes("chrome.bandWeights")) {
      const bandsVal = Array.isArray(chrome.bandWeights) ? chrome.bandWeights.join(",") : "";
      const bandsInput = textInput(bandsVal, (v) => mutateSelected((n) => {
        const parts = v.split(",").map((s) => s.trim()).filter(Boolean).map(Number).filter((x) => Number.isFinite(x) && x > 0);
        n.chrome = { ...(n.chrome || {}), bandWeights: parts.length ? parts : undefined };
        clearChromeIfEmpty(n);
      }));
      bandsInput.placeholder = "S,O,A,P เช่น 1,2.5,1,1";
      els.inspector.appendChild(field("chrome.bandWeights", bandsInput));
    }
  }

  if (fields.includes("columnPlan") && recipe) {
    const plan = workingColumnPlan(node, recipe);
    const title = document.createElement("p");
    title.innerHTML = "<strong>columnPlan</strong>";
    els.inspector.appendChild(title);
    plan.forEach((col, i) => {
      const card = document.createElement("div");
      card.className = "col-card";
      card.appendChild(field("bind", selectInput(col.bind || "", [
        { value: "", label: "(blank handwriting)" },
        ...(recipe.bindFields || []).map((b) => ({ value: b.bind, label: b.bind })),
      ], (v) => {
        plan[i].bind = v;
        const known = (recipe.bindFields || []).find((b) => b.bind === v);
        if (known && known.labelKey) plan[i].labelKey = known.labelKey;
        mutateSelected((n) => persistColumnPlan(n, recipe, plan));
      })));
      card.appendChild(field("labelKey", textInput(col.labelKey || "", (v) => {
        plan[i].labelKey = v.trim();
        mutateSelected((n) => persistColumnPlan(n, recipe, plan));
      })));
      card.appendChild(field("weight", numberInput(col.weight, (v) => {
        plan[i].weight = v;
        mutateSelected((n) => persistColumnPlan(n, recipe, plan));
      })));
      card.appendChild(checkboxRow("center", col.center, (v) => {
        plan[i].center = v;
        mutateSelected((n) => persistColumnPlan(n, recipe, plan));
      }));
      card.appendChild(checkboxRow("isLab", col.isLab, (v) => {
        plan[i].isLab = v;
        mutateSelected((n) => persistColumnPlan(n, recipe, plan));
      }));
      const nav = document.createElement("div");
      nav.className = "node-actions";
      const up = document.createElement("button");
      up.type = "button";
      up.textContent = "Up";
      up.disabled = i === 0;
      up.addEventListener("click", () => {
        if (i === 0) return;
        [plan[i - 1], plan[i]] = [plan[i], plan[i - 1]];
        mutateSelected((n) => persistColumnPlan(n, recipe, plan));
      });
      const down = document.createElement("button");
      down.type = "button";
      down.textContent = "Down";
      down.disabled = i === plan.length - 1;
      down.addEventListener("click", () => {
        if (i === plan.length - 1) return;
        [plan[i], plan[i + 1]] = [plan[i + 1], plan[i]];
        mutateSelected((n) => persistColumnPlan(n, recipe, plan));
      });
      const hide = document.createElement("button");
      hide.type = "button";
      hide.textContent = "Remove column";
      hide.addEventListener("click", () => {
        plan.splice(i, 1);
        mutateSelected((n) => persistColumnPlan(n, recipe, plan));
      });
      nav.append(up, down, hide);
      card.appendChild(nav);
      els.inspector.appendChild(card);
    });
    const add = document.createElement("button");
    add.type = "button";
    add.textContent = "Add blank column";
    add.addEventListener("click", () => {
      plan.push({ bind: "", labelKey: "", weight: 1, center: false, isLab: false });
      mutateSelected((n) => persistColumnPlan(n, recipe, plan));
    });
    els.inspector.appendChild(add);
  }

  if (fields.includes("columns") && node.type === "field-grid") {
    els.inspector.appendChild(field("field-grid columns", numberInput(node.columns || 2, (v) => mutateSelected((n) => {
      n.columns = v && v > 0 ? Math.round(v) : 2;
    }))));
  }

  if (fields.includes("columns") && !fields.includes("columnPlan") && node.type !== "field-grid"
      && recipe && (recipe.slot === "sections" || (recipe.defaultColumns || []).length || Array.isArray(node.columns))) {
    const cols = workingStringColumns(node, recipe);
    const title = document.createElement("p");
    title.innerHTML = "<strong>columns</strong>";
    els.inspector.appendChild(title);
    cols.forEach((label, i) => {
      const card = document.createElement("div");
      card.className = "col-card";
      card.appendChild(field("label", textInput(label, (v) => {
        cols[i] = v;
        mutateSelected((n) => persistStringColumns(n, recipe, cols));
      })));
      const nav = document.createElement("div");
      nav.className = "node-actions";
      const up = document.createElement("button");
      up.type = "button";
      up.textContent = "Up";
      up.disabled = i === 0;
      up.addEventListener("click", () => {
        if (i === 0) return;
        [cols[i - 1], cols[i]] = [cols[i], cols[i - 1]];
        mutateSelected((n) => persistStringColumns(n, recipe, cols));
      });
      const down = document.createElement("button");
      down.type = "button";
      down.textContent = "Down";
      down.disabled = i === cols.length - 1;
      down.addEventListener("click", () => {
        if (i === cols.length - 1) return;
        [cols[i], cols[i + 1]] = [cols[i + 1], cols[i]];
        mutateSelected((n) => persistStringColumns(n, recipe, cols));
      });
      const hide = document.createElement("button");
      hide.type = "button";
      hide.textContent = "Remove";
      hide.addEventListener("click", () => {
        cols.splice(i, 1);
        mutateSelected((n) => persistStringColumns(n, recipe, cols));
      });
      nav.append(up, down, hide);
      card.appendChild(nav);
      els.inspector.appendChild(card);
    });
    const addCol = document.createElement("button");
    addCol.type = "button";
    addCol.textContent = "Add column";
    addCol.addEventListener("click", () => {
      cols.push("");
      mutateSelected((n) => persistStringColumns(n, recipe, cols));
    });
    els.inspector.appendChild(addCol);
  }

  if (fields.includes("columnsWhen") && recipe) {
    const key = "feature:showHdfColumns";
    const whenMap = node.columnsWhen && typeof node.columnsWhen === "object"
      ? node.columnsWhen
      : (recipe.defaultColumnsWhen || {});
    const hdfCols = Array.isArray(whenMap[key])
      ? whenMap[key].slice()
      : ((recipe.defaultColumnsWhen && recipe.defaultColumnsWhen[key]) || []).slice();
    const title = document.createElement("p");
    title.innerHTML = "<strong>columnsWhen." + key + "</strong>";
    els.inspector.appendChild(title);
    hdfCols.forEach((label, i) => {
      const card = document.createElement("div");
      card.className = "col-card";
      card.appendChild(field("label", textInput(label, (v) => {
        hdfCols[i] = v;
        mutateSelected((n) => {
          n.columnsWhen = { ...(n.columnsWhen || {}), [key]: hdfCols.slice() };
        });
      })));
      const nav = document.createElement("div");
      nav.className = "node-actions";
      const up = document.createElement("button");
      up.type = "button";
      up.textContent = "Up";
      up.disabled = i === 0;
      up.addEventListener("click", () => {
        if (i === 0) return;
        [hdfCols[i - 1], hdfCols[i]] = [hdfCols[i], hdfCols[i - 1]];
        mutateSelected((n) => {
          n.columnsWhen = { ...(n.columnsWhen || {}), [key]: hdfCols.slice() };
        });
      });
      const down = document.createElement("button");
      down.type = "button";
      down.textContent = "Down";
      down.disabled = i === hdfCols.length - 1;
      down.addEventListener("click", () => {
        if (i === hdfCols.length - 1) return;
        [hdfCols[i], hdfCols[i + 1]] = [hdfCols[i + 1], hdfCols[i]];
        mutateSelected((n) => {
          n.columnsWhen = { ...(n.columnsWhen || {}), [key]: hdfCols.slice() };
        });
      });
      const hide = document.createElement("button");
      hide.type = "button";
      hide.textContent = "Remove";
      hide.addEventListener("click", () => {
        hdfCols.splice(i, 1);
        mutateSelected((n) => {
          n.columnsWhen = { ...(n.columnsWhen || {}), [key]: hdfCols.slice() };
        });
      });
      nav.append(up, down, hide);
      card.appendChild(nav);
      els.inspector.appendChild(card);
    });
    const addHdf = document.createElement("button");
    addHdf.type = "button";
    addHdf.textContent = "Add HDF column";
    addHdf.addEventListener("click", () => {
      hdfCols.push("");
      mutateSelected((n) => {
        n.columnsWhen = { ...(n.columnsWhen || {}), [key]: hdfCols.slice() };
      });
    });
    els.inspector.appendChild(addHdf);
  }

  if (fields.includes("rows")) {
    const rows = Array.isArray(node.rows) ? node.rows : [];
    const title = document.createElement("p");
    title.innerHTML = "<strong>rows</strong>";
    els.inspector.appendChild(title);
    rows.forEach((row, i) => {
      const card = document.createElement("div");
      card.className = "col-card";
      const labelVal = row && row.label && typeof row.label === "object" && row.label.$label
        ? "$" + row.label.$label
        : (row && (typeof row.label === "string" ? row.label : (row.label || "")));
      const contentVal = row && typeof row.content === "string" ? row.content : (row && row.content != null ? JSON.stringify(row.content) : "");
      card.appendChild(field("label ($key for $label)", textInput(labelVal, (v) => mutateSelected((n) => {
        const copy = [...(n.rows || [])];
        const next = { ...(copy[i] || {}) };
        if (v.startsWith("$") && v.length > 1) next.label = { $label: v.slice(1) };
        else next.label = v;
        copy[i] = next;
        n.rows = copy;
      }))));
      card.appendChild(field("content", textInput(contentVal, (v) => mutateSelected((n) => {
        const copy = [...(n.rows || [])];
        copy[i] = { ...(copy[i] || {}), content: v };
        n.rows = copy;
      }))));
      const del = document.createElement("button");
      del.type = "button";
      del.textContent = "Remove row";
      del.addEventListener("click", () => mutateSelected((n) => {
        n.rows = (n.rows || []).filter((_, idx) => idx !== i);
      }));
      card.appendChild(del);
      els.inspector.appendChild(card);
    });
    const addRow = document.createElement("button");
    addRow.type = "button";
    addRow.textContent = "Add row";
    addRow.addEventListener("click", () => mutateSelected((n) => {
      n.rows = [...(n.rows || []), { label: "", content: "" }];
    }));
    els.inspector.appendChild(addRow);
  }

  if (fields.includes("content")) {
    const content = typeof node.content === "string" ? node.content : "";
    els.inspector.appendChild(field("content", textInput(content, (v) => mutateSelected((n) => { n.content = v; }))));
  }

  if (fields.includes("title")) {
    const titleVal = typeof node.title === "string" ? node.title : "";
    els.inspector.appendChild(field("title", textInput(titleVal, (v) => mutateSelected((n) => { n.title = v; }))));
  }

  if (fields.includes("bind")) {
    els.inspector.appendChild(field("bind", textInput(node.bind || "", (v) => mutateSelected((n) => {
      if (v.trim()) n.bind = v.trim();
      else delete n.bind;
    }))));
  }

  if (fields.includes("style")) {
    els.inspector.appendChild(field("style", selectInput(node.style || "body", [
      { value: "body", label: "body" },
      { value: "title", label: "title" },
      { value: "subtitle", label: "subtitle" },
    ], (v) => mutateSelected((n) => { n.style = v; }))));
  }

  if (fields.includes("bindRows")) {
    els.inspector.appendChild(field("bindRows", textInput(node.bindRows || "", (v) => mutateSelected((n) => {
      if (v.trim()) n.bindRows = v.trim();
      else delete n.bindRows;
    }))));
  }

  if (fields.includes("fields") && node.type === "field-grid")
    renderFieldGridFields(node);

  if (fields.includes("gapMm") || node.type === "row") {
    els.inspector.appendChild(field("gapMm", numberInput(node.gapMm, (v) => mutateSelected((n) => {
      if (v == null) delete n.gapMm;
      else n.gapMm = v;
    }))));
  }

  if (!usesSectionsMode())
    renderBoxInspector(node);

  if (recipe && recipe.labelKeys && recipe.labelKeys.length) {
    const map = labelMap();
    const title = document.createElement("p");
    title.innerHTML = "<strong>labels." + labelLang() + "</strong>";
    els.inspector.appendChild(title);
    for (const key of recipe.labelKeys) {
      els.inspector.appendChild(field(key, textInput(map[key] || "", (v) => {
        const lang = labelLang();
        if (!state.draft.labels[lang]) state.draft.labels[lang] = {};
        if (v.trim()) state.draft.labels[lang][key] = v;
        else delete state.draft.labels[lang][key];
        renderDesigner();
        schedulePreview();
      })));
    }
  }
}

function renderDenseFormHint() {
  const el = document.getElementById("denseFormHint");
  if (!el) return;
  if (!isDenseHemosheetForm()) {
    el.classList.add("hidden");
    el.textContent = "";
    return;
  }
  const profile = state.draft.manifest.layoutProfile || profileLabel(state.selected);
  el.classList.remove("hidden");
  el.innerHTML = `<strong>Preview แบบ ${profile}</strong> — ตั้งค่า tenant (Thai UR) ไม่มีผลใน Studio ต้องเปิดแพ็กเกจ variant ที่ตรงกัน `
    + `(เช่น <code>thaiur</code> ไม่ใช่ <code>default</code>). `
    + `บน ${manifestLayoutKind()} แก้แล้วเห็นผลใน preview เฉพาะ <code>${DIALYSIS_WIDGET}</code> `
    + `(columns / columnsWhen / chrome.headerFill / fixedLinesFrom) และต้องคงจำนวนคอลัมน์ 12 (HD) หรือ 14 (HDF).<br>`
    + `พรีวิวใช้ renderer เดียวกับพิมพ์จริง — เลือก Sample (HD/HDF mock) หรือใส่ EntityId เพื่อดึง report-data จริงเหมือนแอป`;
}

function renderDesigner() {
  if (state.mode !== "designer") return;
  // Branch: Studio Canvas is always WYSIWYG (no tree / no PDF preview pane).
  if (window.TableDesigner) {
    TableDesigner.syncBodyClass();
    TableDesigner.renderAll();
    return;
  }
  renderDenseFormHint();
  renderPalette();
  renderBodyList();
  renderInspector();
}

function triggerDownload(blob, filename) {
  const link = document.createElement("a");
  link.href = URL.createObjectURL(blob);
  link.download = filename;
  link.click();
  setTimeout(() => URL.revokeObjectURL(link.href), 2000);
}

async function fetchPreviewBlob() {
  const item = state.selected;
  if (!item) throw new Error("Select a package first.");
  if (window.TableDesigner && typeof TableDesigner.prepareForPreview === "function")
    TableDesigner.prepareForPreview();
  const entityId = els.previewEntityId && els.previewEntityId.value.trim();
  const sampleScenario = sampleScenarioEl() ? sampleScenarioEl().value : "";
  state.sampleScenario = sampleScenario;
  const payload = {
    templateId: item.id,
    variant: item.variant || undefined,
    // HEM-1074: preview prep runs on a detached copy so previewing never changes what Save draft stores.
    package: window.TableDesigner && typeof TableDesigner.previewBody === "function" && state.mode !== "json"
      ? TableDesigner.previewBody()
      : currentBody(),
  };
  if (entityId)
    payload.entityId = entityId;
  else if (sampleScenario)
    payload.sampleScenario = sampleScenario;

  const res = await fetch("/api/hprp/preview", {
    method: "POST",
    headers: headers(),
    body: JSON.stringify(payload),
  });
  if (!res.ok) {
    const text = await res.text();
    let msg = text;
    try {
      const body = JSON.parse(text);
      msg = (body && body.errors && body.errors.join("\n")) || body.detail || body.title || text;
    } catch { /* keep text */ }
    throw new Error(msg || res.statusText);
  }
  showPdfClampWarnings(res);
  return res.blob();
}

// Phase 4.6 (S7): the server reports cells it had to clamp ("…") or grid rows it could not fit.
// The canvas uses its own JS layout, so this is the only place a real-PDF overflow shows up.
function parsePdfClampWarnings(res) {
  const count = Number(res.headers.get("X-Hprp-Render-Warning-Count") || 0) || 0;
  let items = [];
  try {
    const raw = res.headers.get("X-Hprp-Render-Warnings");
    if (raw) items = JSON.parse(raw) || [];
  } catch { items = []; }
  return { count: Math.max(count, items.length), items };
}

function describePdfClampWarning(w) {
  const where = [w.element, w.column].filter((x) => x && String(x).trim()).join(" / ");
  const row = w.row ? ` (แถว ${w.row})` : "";
  if (w.kind === "bind-missing")
    return `${where || "?"}: bind ${w.text || ""} \u0e44\u0e21\u0e48\u0e21\u0e35\u0e43\u0e19\u0e02\u0e49\u0e2d\u0e21\u0e39\u0e25 (\u0e0a\u0e48\u0e2d\u0e07\u0e27\u0e48\u0e32\u0e07)`;
  if (w.kind === "column-widths-mismatch")
    return `${w.element || "data-grid"}: columnWidths ${w.text || ""}`;
  return w.kind === "rows-hidden"
    ? `${where || "data-grid"}: แถวที่ไม่พอพื้นที่ ${w.row || ""}`.trim()
    : `${where || "?"}${row}`;
}

// Review fix 2: the render-warning header now also carries "bind-missing" (path not in the data → blank)
// and "column-widths-mismatch"; each kind gets its own heading so a blank field is not read as a clamp.
const PDF_WARNING_GROUPS = [
  {
    kinds: ["bind-missing"],
    title: (n) => `\u0e0a\u0e48\u0e2d\u0e07\u0e17\u0e35\u0e48 bind \u0e44\u0e21\u0e48\u0e40\u0e08\u0e2d\u0e02\u0e49\u0e2d\u0e21\u0e39\u0e25 ${n} \u0e08\u0e38\u0e14`,
    hint: " \u2014 \u0e1e\u0e34\u0e21\u0e1e\u0e4c\u0e2d\u0e2d\u0e01\u0e21\u0e32\u0e40\u0e1b\u0e47\u0e19\u0e0a\u0e48\u0e2d\u0e07\u0e27\u0e48\u0e32\u0e07 (\u0e15\u0e23\u0e27\u0e08 path \u0e2b\u0e23\u0e37\u0e2d\u0e40\u0e25\u0e37\u0e2d\u0e01\u0e08\u0e32\u0e01\u0e23\u0e32\u0e22\u0e01\u0e32\u0e23 field)",
  },
  {
    kinds: ["column-widths-mismatch"],
    title: (n) => `columnWidths \u0e44\u0e21\u0e48\u0e15\u0e23\u0e07\u0e08\u0e33\u0e19\u0e27\u0e19\u0e04\u0e2d\u0e25\u0e31\u0e21\u0e19\u0e4c ${n} \u0e15\u0e32\u0e23\u0e32\u0e07`,
    hint: " \u2014 \u0e04\u0e27\u0e32\u0e21\u0e01\u0e27\u0e49\u0e32\u0e07\u0e17\u0e35\u0e48\u0e40\u0e01\u0e34\u0e19/\u0e02\u0e32\u0e14\u0e16\u0e39\u0e01\u0e40\u0e14\u0e32\u0e43\u0e2b\u0e49",
  },
  {
    kinds: null, // text-clamped, rows-hidden and anything new
    title: (n) => `ข้อความถูกตัด ${n} จุด`,
    hint: " — PDF จริงย่อด้วย \u201c…\u201d เพราะข้อความยาวเกินช่อง (ขยายช่อง/ลดฟอนต์ หรือตั้ง cellMaxLines)",
  },
];

function groupPdfWarnings(items) {
  const known = PDF_WARNING_GROUPS.filter((g) => g.kinds).flatMap((g) => g.kinds);
  return PDF_WARNING_GROUPS.map((g) => ({
    group: g,
    items: items.filter((w) => (g.kinds ? g.kinds.indexOf(w && w.kind) >= 0 : known.indexOf(w && w.kind) < 0)),
  })).filter((x) => x.items.length);
}

function showPdfClampWarnings(res) {
  const box = document.getElementById("pdfClampBanner");
  if (!box) return;
  const { count, items } = parsePdfClampWarnings(res);
  state.pdfClampWarnings = { count, items };
  box.innerHTML = "";
  if (!count) {
    box.classList.add("hidden");
    return;
  }
  const groups = groupPdfWarnings(items);
  if (!groups.length) groups.push({ group: PDF_WARNING_GROUPS[PDF_WARNING_GROUPS.length - 1], items: [] });
  groups.forEach(({ group, items: list }, gi) => {
    const block = document.createElement("div");
    block.className = "pdf-warning-group";
    block.dataset.kind = group.kinds ? group.kinds[0] : "text-clamped";
    const n = groups.length === 1 ? count : list.length;
    const title = document.createElement("strong");
    title.textContent = group.title(n);
    block.appendChild(title);
    const hint = document.createElement("span");
    hint.className = "muted";
    hint.textContent = group.hint;
    block.appendChild(hint);
    const ul = document.createElement("ul");
    list.slice(0, 8).forEach((w) => {
      const li = document.createElement("li");
      li.textContent = describePdfClampWarning(w);
      ul.appendChild(li);
    });
    const shown = Math.min(list.length, 8);
    const more = groups.length === 1 ? count - shown : list.length - shown;
    if (more > 0) {
      const li = document.createElement("li");
      li.className = "muted";
      li.textContent = `และอีก ${more} จุด`;
      ul.appendChild(li);
    }
    block.appendChild(ul);
    box.appendChild(block);
    if (gi === 0) box.dataset.firstKind = block.dataset.kind;
  });
  box.classList.remove("hidden");
}
window.showPdfClampWarnings = showPdfClampWarnings;

async function preview() {
  const item = state.selected;
  if (!item) return null;
  const entityId = els.previewEntityId && els.previewEntityId.value.trim();
  const sampleScenario = sampleScenarioEl() ? sampleScenarioEl().value : "";
  const blob = await fetchPreviewBlob();
  state.previewBlob = blob;
  if (state.previewUrl)
    URL.revokeObjectURL(state.previewUrl);
  state.previewUrl = URL.createObjectURL(blob);
  if (els.preview) {
    els.preview.classList.add("has-pdf");
    els.preview.src = state.previewUrl;
  }
  setStatus(
    entityId
      ? `Preview from entity ${entityId} (same fetch path as print).`
      : `PDF ready from sample${sampleScenario ? "." + sampleScenario : ""} (QuestPDF verify).`,
    "ok"
  );
  return blob;
}

async function downloadPdf() {
  const item = state.selected;
  if (!item) return;
  const blob = await preview();
  if (!blob) return;
  const name = `${item.id}${item.variant ? "." + item.variant : ""}.pdf`;
  triggerDownload(blob, name);
  setStatus("Downloaded " + name + " (same bytes as preview).", "ok");
}

// Phase 4.5 (S14): the draft goes through the server packer (same as the home export): library items
// embedded + sample included, so the file opens on another machine. Validated first, nothing is saved.
async function exportHprp() {
  const body = currentBody();
  try {
    await api("/api/hprp/validate", { method: "POST", body: JSON.stringify(body) });
    clearSaveProblem();
  } catch (err) {
    showSaveProblem(err);
    throw err;
  }
  const id = (body.manifest && body.manifest.id) || (state.selected && state.selected.id) || "package";
  const qs = new URLSearchParams();
  if (studioAccess.templateDb && editScope() === "tenant") qs.set("tenant", els.tenant.value.trim() || "local");
  const res = await fetch(`/api/hprp/packages/${encodeURIComponent(id)}/export?${qs}`, {
    method: "POST",
    headers: { ...headers(), "Content-Type": "application/json" },
    body: JSON.stringify(body),
  });
  if (!res.ok) {
    let msg = res.statusText;
    try { const b = await res.json(); msg = b.error || b.detail || b.title || msg; } catch (_) { /* keep */ }
    throw new Error("Export failed: " + msg);
  }
  const cd = res.headers.get("Content-Disposition") || "";
  const m = /filename\*=UTF-8''([^;]+)|filename="?([^";]+)"?/i.exec(cd);
  const filename = m ? decodeURIComponent(m[1] || m[2]) : `${id}.hprp`;
  triggerDownload(await res.blob(), filename);
  const embedded = (res.headers.get("X-Hprp-Embedded") || "").split(",").filter(Boolean);
  const missing = (res.headers.get("X-Hprp-Missing") || "").split(",").filter(Boolean);
  setStatus(`ส่งออก ${filename} แล้ว (ฉบับร่างที่แก้ไขอยู่) · แนบส่วนประกอบ ${embedded.length} รายการ`
    + (missing.length ? ` · หาไม่พบ: ${missing.join(", ")}` : ""), missing.length ? "err" : "ok");
}

async function importHprpFile(file) {
  if (typeof JSZip === "undefined")
    throw new Error("JSZip failed to load.");
  const zip = await JSZip.loadAsync(file);
  const manifestStr = await zip.file("manifest.json")?.async("string");
  const layoutStr = await zip.file("layout.json")?.async("string");
  if (!manifestStr || !layoutStr)
    throw new Error("Invalid .hprp: need manifest.json and layout.json");
  const manifest = JSON.parse(manifestStr);
  const layout = JSON.parse(layoutStr);
  const labels = {};
  for (const [path, entry] of Object.entries(zip.files)) {
    if (entry.dir) continue;
    const name = path.split("/").pop();
    const m = /^labels\.([^.]+)\.json$/i.exec(name);
    if (!m) continue;
    labels[m[1]] = JSON.parse(await entry.async("string"));
  }
  const body = { manifest, layout, labels };
  try {
    await api("/api/hprp/validate", { method: "POST", body: JSON.stringify(body) });
  } catch (err) {
    throw new Error("Import failed validation:\n" + err.message);
  }
  state.draft = {
    manifest: manifest || {},
    layout: layout || { body: [] },
    labels: labels || {},
  };
  ensureLayout();
  const id = manifest.id;
  const variant = manifest.variant || null;
  let item = (state.list || []).find((p) =>
    p.id === id && (p.variant || null) === (variant || null));
  if (!item) {
    item = {
      id,
      variant,
      displayName: manifest.displayName || id,
      layoutKind: manifest.layoutKind,
      layoutProfile: manifest.layoutProfile,
      profileLabel: manifest.ui && manifest.ui.profileLabel,
      packed: false,
      sourcePath: file.name,
    };
  }
  state.selected = item;
  state.selectedKey = "page";
  selectPackage(item);
  const label = profileLabel(item);
  const kind = item.layoutKind || state.draft.manifest.layoutKind || "";
  els.title.textContent = `${item.id} · ${label}${kind ? " (" + kind + ")" : ""} (imported)`;
  setButtonsEnabled(true);
  if (state.mode === "json") showJsonTab();
  else renderDesigner();
  await loadSampleScenarios(item.id);
  schedulePreview();
  markImported();
  setStatus("Imported " + file.name + " (validated). Use Save and pack to write packages/.", "ok");
}

// ---------- Phase 4.5 (S3): unsaved-change guard ----------
// Dirty = the draft differs from what was last opened/saved (or the JSON editor was typed in).
const dirtyGuard = { snapshot: null, jsonTouched: false };

function draftText() {
  try {
    return JSON.stringify({ m: state.draft.manifest, l: state.draft.layout, b: state.draft.labels });
  } catch (_) {
    return "";
  }
}

function markClean() {
  dirtyGuard.snapshot = state.selected && !state.libraryEdit ? draftText() : null;
  dirtyGuard.jsonTouched = false;
  updateDirtyBadge();
}

function markImported() {
  dirtyGuard.snapshot = "\u0000imported";
  updateDirtyBadge();
}

function isDirty() {
  if (!state.selected || state.libraryEdit || dirtyGuard.snapshot === null) return false;
  return dirtyGuard.jsonTouched || draftText() !== dirtyGuard.snapshot;
}

function updateDirtyBadge() {
  const dirty = isDirty();
  document.querySelectorAll(".dirty-badge").forEach((el) => el.classList.toggle("hidden", !dirty));
  document.body.classList.toggle("draft-dirty", dirty);
}

/** True when it is fine to drop the draft (not dirty, or the user agreed). */
function confirmDiscard(action) {
  if (!isDirty()) return true;
  const ok = window.confirm(
    `มีการแก้ไขที่ยังไม่ได้บันทึก — ${action}จะทิ้งการแก้ไขนี้\n\nกด OK เพื่อทิ้งการแก้ไข หรือ Cancel เพื่อกลับไปกด Save ก่อน`);
  if (ok) {
    dirtyGuard.snapshot = null;
    updateDirtyBadge();
  }
  return ok;
}

window.HprpDirtyGuard = { isDirty, markClean, confirmDiscard };

window.addEventListener("beforeunload", (event) => {
  if (!isDirty()) return;
  event.preventDefault();
  event.returnValue = "";
});

// In-app links (← หน้าหลัก Studio, brand): ask before leaving with unsaved edits.
document.addEventListener("click", (event) => {
  const a = event.target && event.target.closest && event.target.closest("a[href]");
  if (!a || a.target === "_blank" || a.hasAttribute("download")) return;
  if (!confirmDiscard("การออกจากหน้านี้")) {
    event.preventDefault();
    event.stopPropagation();
  }
}, true);

if (els.editor) els.editor.addEventListener("input", () => { dirtyGuard.jsonTouched = true; updateDirtyBadge(); });
setInterval(updateDirtyBadge, 1000);

function saveNoteValue() {
  const el = document.getElementById("saveNote");
  return el ? el.value.trim() : "";
}

function currentBody() {
  if (state.mode === "json")
    flushJsonEditor();
  ensureLayout();
  return {
    manifest: state.draft.manifest,
    layout: state.draft.layout,
    labels: state.draft.labels,
  };
}

async function openPackage(item) {
  const run = async () => {
    state.libraryEdit = null;
    if (window.StudioUi) StudioUi.showCanvasSkeleton();
    const res = await fetch(`/api/hprp/packages/${encodeURIComponent(item.id)}${packageQuery(item)}`, { headers: headers() });
    const text = await res.text();
    let pkg = null;
    try { pkg = text ? JSON.parse(text) : null; } catch (_) { pkg = null; }
    if (!res.ok || !pkg)
      throw new Error((pkg && (pkg.error || pkg.title)) || ("Open failed: HTTP " + res.status));
    showEditLayer(res.headers.get("X-Hprp-Layer"), res.headers.get("X-Hprp-Revision"));
    state.draft = {
      manifest: pkg.manifest || {},
      layout: pkg.layout || { body: [] },
      labels: pkg.labels || {},
    };
    ensureLayout();
    state.selectedKey = "page";
    selectPackage(item);
    const label = profileLabel(item);
    const kind = item.layoutKind || state.draft.manifest.layoutKind || "";
    els.title.textContent = `${item.id} · ${label}${kind ? " (" + kind + ")" : ""}`;
    setButtonsEnabled(true);
    const btnSave = document.getElementById("btnSave");
    if (btnSave) {
      btnSave.textContent = "Save and pack";
      btnSave.title = "Write the editor JSON to packages/*.hprp";
    }
    if (state.mode === "json") showJsonTab();
    else renderDesigner();
    setStatus("Loaded " + item.id, "ok");
    await loadSampleScenarios(item.id);
    if (window.TableDesigner && TableDesigner.isDesignerMode())
      await TableDesigner.onPackageOpened();
    else
      schedulePreview();
    markClean();
    await refreshDraftState().catch(() => {});
  };
  if (window.StudioUi) await StudioUi.withBusy("Opening " + (item.id || "package") + "…", run);
  else await run();
}

async function loadSampleScenarios(templateId) {
  const targets = [els.sampleScenario, document.getElementById("designerSampleScenario")].filter(Boolean);
  if (!targets.length) return;
  try {
    const rows = await api(`/api/hprp/packages/${encodeURIComponent(templateId)}/samples`);
    for (const sel of targets) {
      sel.innerHTML = "";
      for (const row of rows || []) {
        const opt = document.createElement("option");
        opt.value = row.scenario || "";
        opt.textContent = row.label || row.id || "default";
        sel.appendChild(opt);
      }
      if (!sel.options.length) {
        const opt = document.createElement("option");
        opt.value = "";
        opt.textContent = "Full HD mock";
        sel.appendChild(opt);
      }
      sel.value = state.sampleScenario || "";
    }
  } catch {
    for (const sel of targets)
      sel.innerHTML = `<option value="">Full HD mock</option>`;
  }
}

/**
 * Review fix 1: /api/hprp/validate returns { valid, warnings[], checkedBinds } — warnings are binds that are not
 * in the sample data (a typo prints a blank on the real PDF). Shown instead of a bare "Valid package.".
 */
function validateWarningsOf(result) {
  const list = result && Array.isArray(result.warnings) ? result.warnings : [];
  return list.map((w) => (typeof w === "string" ? w : (w && (w.messageTh || w.message)) || "")).filter((w) => w.trim());
}

function showValidateWarnings(warnings) {
  const box = document.getElementById("saveProblem");
  if (!box) return;
  box.innerHTML = "";
  if (!warnings || !warnings.length) {
    box.classList.add("hidden");
    box.classList.remove("warn");
    return;
  }
  const title = document.createElement("strong");
  title.textContent = "\u0e04\u0e33\u0e40\u0e15\u0e37\u0e2d\u0e19 " + warnings.length
    + " \u0e08\u0e38\u0e14 (\u0e1a\u0e31\u0e19\u0e17\u0e36\u0e01\u0e44\u0e14\u0e49 \u0e41\u0e15\u0e48\u0e0a\u0e48\u0e2d\u0e07\u0e40\u0e2b\u0e25\u0e48\u0e32\u0e19\u0e35\u0e49\u0e08\u0e30\u0e27\u0e48\u0e32\u0e07\u0e43\u0e19 PDF)";
  box.appendChild(title);
  const ul = document.createElement("ul");
  warnings.slice(0, 12).forEach((t) => { const li = document.createElement("li"); li.textContent = t; ul.appendChild(li); });
  if (warnings.length > 12) {
    const li = document.createElement("li");
    li.textContent = "+" + (warnings.length - 12) + " more";
    ul.appendChild(li);
  }
  box.appendChild(ul);
  box.classList.add("warn");
  box.classList.remove("hidden");
}

async function validate() {
  const result = await api("/api/hprp/validate", { method: "POST", body: JSON.stringify(currentBody()) });
  clearSaveProblem();
  const warnings = validateWarningsOf(result);
  if (warnings.length) {
    showValidateWarnings(warnings);
    setStatus(`Valid package with ${warnings.length} warning(s):\n- ` + warnings.join("\n- "), "warn");
  } else {
    setStatus("Valid package." + (result && result.checkedBinds ? ` (${result.checkedBinds} binds checked)` : ""), "ok");
  }
  return result;
}

/** Review fix 1: before Save, ask when validate reports warnings. Returns false when the user cancels. */
async function confirmSaveWarnings(body) {
  let result = null;
  try {
    result = await api("/api/hprp/validate", { method: "POST", body: JSON.stringify(body) });
  } catch (_) {
    return true; // structural problems: the PUT save-guard (422) reports them in Thai
  }
  const warnings = validateWarningsOf(result);
  if (!warnings.length) return true;
  const shown = warnings.slice(0, 10).map((w) => "- " + w).join("\n")
    + (warnings.length > 10 ? `\n(+${warnings.length - 10} more)` : "");
  const ok = window.confirm(
    `Validate found ${warnings.length} warning(s):\n${shown}\n\n`
    + "\u0e0a\u0e48\u0e2d\u0e07\u0e17\u0e35\u0e48 bind \u0e44\u0e21\u0e48\u0e40\u0e08\u0e2d\u0e08\u0e30\u0e27\u0e48\u0e32\u0e07\u0e43\u0e19 PDF \u2014 \u0e1a\u0e31\u0e19\u0e17\u0e36\u0e01\u0e15\u0e48\u0e2d\u0e44\u0e2b\u0e21? (Save anyway?)"
  );
  if (!ok) {
    showValidateWarnings(warnings);
    setStatus("Save cancelled: fix the warnings above, or save again and confirm to keep them.", "warn");
  }
  return ok;
}

/** Phase 4.5: show the save-guard 422 (element/column + reason in Thai) right under Save. */
function showSaveProblem(err) {
  const box = document.getElementById("saveProblem");
  if (!box) return;
  const problem = err && err.problem;
  if (!problem) { clearSaveProblem(); return; }
  const items = (problem.errors || []).map((e) => (e && (e.messageTh || e.message)) || String(e));
  box.classList.remove("warn");
  box.innerHTML = "";
  const title = document.createElement("strong");
  title.textContent = problem.title || "ยังไม่ได้บันทึก";
  box.appendChild(title);
  const ul = document.createElement("ul");
  items.forEach((t) => { const li = document.createElement("li"); li.textContent = t; ul.appendChild(li); });
  box.appendChild(ul);
  box.classList.remove("hidden");
}

function clearSaveProblem() {
  const box = document.getElementById("saveProblem");
  if (!box) return;
  box.classList.remove("warn");
  box.classList.add("hidden");
  box.innerHTML = "";
}

function firstFileHeaderFill(layout) {
  const nodes = [...(layout && layout.body) || [], ...(layout && layout.sections) || []];
  for (const node of nodes) {
    const fill = node && node.chrome && node.chrome.headerFill;
    if (typeof fill === "string" && fill.trim() && !fill.trim().startsWith("$")) {
      return fill.trim();
    }
  }
  return null;
}

async function save() {
  const run = async () => {
  if (state.libraryEdit) {
    const kind = state.libraryEdit.kind;
    if (kind === "headers") {
      if (!window.TableDesigner || typeof TableDesigner.saveLibraryHeader !== "function")
        throw new Error("TableDesigner.saveLibraryHeader is not available");
      const result = await TableDesigner.saveLibraryHeader();
      const path = (result && result.outputPath) || libraryTargetLabel("headers", state.libraryEdit.id);
      setStatus("Saved library header → " + path, "ok");
    } else if (kind === "tables") {
      if (!window.TableDesigner || typeof TableDesigner.saveLibraryTable !== "function")
        throw new Error("TableDesigner.saveLibraryTable is not available");
      const result = await TableDesigner.saveLibraryTable();
      const path = (result && result.outputPath) || libraryTargetLabel("tables", state.libraryEdit.id);
      setStatus("Saved library table → " + path, "ok");
    } else if (kind === "fragments") {
      if (!window.TableDesigner || typeof TableDesigner.saveLibraryFragment !== "function")
        throw new Error("TableDesigner.saveLibraryFragment is not available");
      const result = await TableDesigner.saveLibraryFragment();
      const path = (result && result.outputPath) || libraryTargetLabel("fragments", state.libraryEdit.id);
      setStatus("Saved library fragment → " + path, "ok");
    } else {
      throw new Error("Unknown library edit kind: " + kind);
    }
    if (window.LibraryStudio && typeof LibraryStudio.refresh === "function")
      LibraryStudio.refresh();
    return;
  }

  const body = currentBody();
  const item = state.selected;
  if (!(await confirmSaveWarnings(body))) return;
  const query = packageQuery(item);
  const note = saveNoteValue();
  const putQuery = note ? query + (query ? "&" : "?") + "note=" + encodeURIComponent(note) : query;
  const result = await api(`/api/hprp/packages/${encodeURIComponent(item.id)}${putQuery}`, {
    method: "PUT",
    body: JSON.stringify(body),
  });
  clearSaveProblem();
  const packed = await api(`/api/hprp/packages/${encodeURIComponent(item.id)}${query}`);
  if (result && result.scope) showEditLayer(result.scope, result.revision);
  state.draft = {
    manifest: packed.manifest || {},
    layout: packed.layout || {},
    labels: packed.labels || {},
  };
  ensureLayout();
  if (state.mode === "json") showJsonTab();
  else renderDesigner();
  markClean();
  const noteEl = document.getElementById("saveNote");
  if (noteEl) noteEl.value = "";
  const fill = firstFileHeaderFill(state.draft.layout);
  setStatus(
    "Saved " + result.outputPath
      + (result.packagePath ? " · packed " + result.packagePath : "")
      + (fill ? " · headerFill " + fill : " · headerFill uses tenant branding"),
    "ok"
  );
  await loadList();
  schedulePreview();
  };
  if (window.StudioUi) await StudioUi.withBusy("Saving…", run);
  else await run();
}

async function packAll() {
  const run = async () => {
    const result = await api("/api/hprp/pack-from-templates", { method: "POST" });
    const count = Array.isArray(result) ? result.length : 0;
    await loadList();
    if (state.selected)
      await openPackage(state.selected);
    setStatus(`Packed ${count} package(s) from assets/templates/reports.`, "ok");
  };
  if (window.StudioUi) await StudioUi.withBusy("Packing all…", run);
  else await run();
}

async function packSelectedFromDisk() {
  const item = state.selected;
  if (!item)
    throw new Error("Select a package first.");

  const result = await api(
    `/api/hprp/pack-from-templates/${encodeURIComponent(item.id)}`,
    { method: "POST" }
  );
  const files = Array.isArray(result)
    ? result.map((r) => r.outputPath || r.OutputPath).filter(Boolean)
    : [];
  await loadList();
  await openPackage(item);
  setStatus(
    files.length
      ? `Packed from disk:\n${files.join("\n")}`
      : `Packed ${item.id} from assets/templates/reports.`,
    "ok"
  );
}

function schedulePreview(force) {
  if (!state.selected) return;
  if (!force && window.TableDesigner && TableDesigner.isDesignerMode()) return;
  clearTimeout(state.previewTimer);
  state.previewTimer = setTimeout(() => {
    if (force) downloadPdf().catch((err) => setStatus(err.message, "err"));
    else preview().catch((err) => setStatus(err.message, "err"));
  }, force ? 0 : 700);
}

document.querySelectorAll(".tab").forEach((btn) => {
  btn.addEventListener("click", () => {
    if (!state.selected) return;
    try { flushJsonEditor(); } catch (err) {
      setStatus("Fix JSON before switching tabs: " + err.message, "err");
      return;
    }
    document.querySelectorAll(".tab").forEach((t) => t.classList.toggle("active", t === btn));
    state.tab = btn.dataset.tab;
    showJsonTab();
  });
});

function onClick(id, handler) {
  const el = document.getElementById(id);
  if (!el) return;
  el.addEventListener("click", handler);
}

onClick("btnPage", () => { state.selectedKey = "page"; renderDesigner(); });
onClick("btnLabels", () => { state.selectedKey = "labels"; renderDesigner(); });
onClick("btnModeDesigner", () => setMode("designer"));
onClick("btnModeJson", () => setMode("json"));
onClick("btnReload", () => {
  const run = async () => {
    const libList = document.getElementById("libraryList");
    if (window.StudioUi && libList) StudioUi.showListSkeleton(libList, 5);
    await loadList();
    if (window.TableDesigner && typeof window.TableDesigner.loadCatalogExtras === "function") {
      await window.TableDesigner.loadCatalogExtras();
    }
    if (window.LibraryStudio && typeof window.LibraryStudio.refresh === "function") {
      window.LibraryStudio.refresh();
    }
  };
  const go = window.StudioUi ? StudioUi.withBusy("Reloading…", run) : run();
  go.catch((err) => setStatus(err.message, "err"));
});
onClick("btnPackAll", () => {
  if (!confirmDiscard("การ Pack ทั้งหมดใหม่")) return;
  packAll().catch((err) => setStatus(err.message, "err"));
});
onClick("btnExport", () => exportHprp().catch((err) => setStatus(err.message, "err")));
onClick("btnImport", () => {
  if (!confirmDiscard("การนำเข้าไฟล์")) return;
  if (els.fileImport) els.fileImport.click();
});
onClick("btnDownloadPdf", () => downloadPdf().catch((err) => setStatus(err.message, "err")));
onClick("btnDesignerDownloadPdf", () => downloadPdf().catch((err) => setStatus(err.message, "err")));
if (els.fileImport) {
  els.fileImport.addEventListener("change", () => {
    const file = els.fileImport.files && els.fileImport.files[0];
    if (!file) return;
    importHprpFile(file)
      .catch((err) => setStatus(err.message, "err"))
      .finally(() => { els.fileImport.value = ""; });
  });
}
["btnValidate", "btnValidateJson"].forEach((id) => {
  onClick(id, () => validate().catch((err) => { showSaveProblem(err); setStatus(err.message, "err"); }));
});
["btnPackThis", "btnPackThisJson"].forEach((id) => {
  onClick(id, () => {
    if (!confirmDiscard("การ Pack จากไฟล์บนดิสก์")) return;
    packSelectedFromDisk().catch((err) => setStatus(err.message, "err"));
  });
});
["btnSave", "btnSaveJson"].forEach((id) => {
  onClick(id, () => save().catch((err) => { showSaveProblem(err); setStatus(err.message, "err"); }));
});
if (els.btnPreview)
  els.btnPreview.addEventListener("click", () => preview().catch((err) => setStatus(err.message, "err")));
if (els.sampleScenario)
  els.sampleScenario.addEventListener("change", async () => {
    if (window.TableDesigner && TableDesigner.isDesignerMode())
      await TableDesigner.onPackageOpened();
    else
      schedulePreview();
  });
const designerSampleScenario = document.getElementById("designerSampleScenario");
if (designerSampleScenario)
  designerSampleScenario.addEventListener("change", async () => {
    if (window.TableDesigner && TableDesigner.isDesignerMode())
      await TableDesigner.onPackageOpened();
  });
if (els.previewEntityId) {
  els.previewEntityId.addEventListener("change", () => schedulePreview());
  els.previewEntityId.addEventListener("keydown", (ev) => {
    if (ev.key === "Enter") schedulePreview();
  });
}

// ---------- HEM-1074: draft / publish and "save as new template" ----------
var HEMOSHEET_ID = "clinical-03-hemodialysis-record";
var draftUi = { pending: null };

function draftControlsVisible() {
  const item = state.selected;
  return !!(studioAccess.templateDb && item && !item.library && !state.libraryEdit);
}

function updateDraftControls() {
  const canWrite = studioAccess.isAdmin && studioAccess.writeEnabled;
  const visible = draftControlsVisible();
  const pending = visible ? draftUi.pending : null;
  const show = (id, on, enabled) => {
    const el = document.getElementById(id);
    if (!el) return;
    el.classList.toggle("hidden", !on);
    el.disabled = !enabled;
  };
  show("btnSaveDraft", visible, visible && canWrite);
  show("btnPublishDraft", !!pending, !!pending && canWrite);
  show("btnLoadDraft", !!pending, !!pending);
  show("btnDiscardDraft", !!pending, !!pending && canWrite);
  const m = (state.draft && state.draft.manifest) || {};
  const saveAsNew = visible && state.selected.id === HEMOSHEET_ID && String(m.layoutMode || "").toLowerCase() === "designer";
  show("btnSaveAsNew", saveAsNew, saveAsNew && canWrite);
  const badge = document.getElementById("draftBadge");
  if (badge) {
    badge.classList.toggle("hidden", !pending);
    badge.textContent = pending ? "มี draft ยังไม่ publish (" + (pending.createdBy || "") + ")" : "";
    badge.title = pending
      ? "draft บันทึกเมื่อ " + new Date(pending.createdAt).toLocaleString("th-TH") + (pending.note ? " — " + pending.note : "") + " • การพิมพ์ยังใช้ revision ที่ publish ล่าสุด"
      : "";
  }
}

async function refreshDraftState() {
  draftUi.pending = null;
  if (draftControlsVisible()) {
    const item = state.selected;
    const res = await fetch("/api/hprp/packages/" + encodeURIComponent(item.id) + "/draft" + packageQuery(item), { headers: headers() });
    if (res.ok) {
      const body = await res.json();
      draftUi.pending = body && body.draft ? Object.assign({}, body.draft, { package: body.package }) : null;
    }
  }
  updateDraftControls();
}

async function saveDraft() {
  const item = state.selected;
  if (!item) throw new Error("Select a package first.");
  const body = currentBody();
  const query = packageQuery(item);
  const note = saveNoteValue();
  const result = await api("/api/hprp/packages/" + encodeURIComponent(item.id) + query + (query ? "&" : "?") + "mode=draft"
    + (note ? "&note=" + encodeURIComponent(note) : ""), { method: "PUT", body: JSON.stringify(body) });
  const issues = (result && result.issues) || [];
  if (issues.length)
    showSaveProblem(Object.assign(new Error(issues.map((i) => i.messageTh || i.message).join("\n")), { problem: { title: "บันทึก draft แล้ว — ต้องแก้ก่อน publish", errors: issues } }));
  else
    clearSaveProblem();
  markClean();
  await refreshDraftState();
  setStatus(issues.length
    ? "บันทึก draft แล้ว แต่ยัง publish ไม่ได้จนกว่าจะแก้ " + issues.length + " ปัญหา"
    : "บันทึก draft แล้ว — ยังไม่มีผลกับการพิมพ์ กด Publish draft เมื่อพร้อม", issues.length ? "err" : "ok");
}

async function publishDraft() {
  const item = state.selected;
  if (!item || !draftUi.pending) return;
  if (isDirty && isDirty() && !window.confirm("มีการแก้ไขใน editor ที่ยังไม่ได้บันทึกเป็น draft — publish เฉพาะ draft ที่บันทึกไว้?")) return;
  const query = packageQuery(item);
  const note = saveNoteValue();
  const base = "/api/hprp/packages/" + encodeURIComponent(item.id) + "/publish" + query
    + (note ? (query ? "&" : "?") + "note=" + encodeURIComponent(note) : "");
  // HEM-1074: publish checks every bind against the live data schema; unknown fields need an explicit override.
  const strictUrl = base + (base.indexOf("?") >= 0 ? "&" : "?") + "strictBinds=true";
  let result;
  try {
    result = await api(strictUrl, { method: "POST" });
  } catch (err) {
    if (!(err && err.status === 422 && err.problem && err.problem.code === "bind-unknown")) throw err;
    const problems = (err.problem.errors || []).map((e) => "\u2022 " + ((e && (e.messageTh || e.message)) || JSON.stringify(e)));
    const shown = problems.slice(0, 12).join("\n") + (problems.length > 12 ? "\n\u2026 (+" + (problems.length - 12) + ")" : "");
    if (!window.confirm("พบ field ที่ไม่มีในข้อมูลของระบบ (schema: " + (err.problem.schemaSource || "?") + ") — ช่องเหล่านี้จะพิมพ์เป็นค่าว่าง:\n\n"
      + shown + "\n\nยืนยัน publish ต่อหรือไม่?")) {
      setStatus("ยกเลิก publish — แก้ bind ที่ไม่รู้จักก่อน", "warn");
      return;
    }
    result = await api(base, { method: "POST" });
  }
  clearSaveProblem();
  if (result && result.scope) showEditLayer(result.scope, result.revision);
  await refreshDraftState();
  await loadList();
  setStatus("Publish แล้ว — พิมพ์ด้วยเวอร์ชันนี้ตั้งแต่ตอนนี้" + (result && result.revision ? " (r" + result.revision + ")" : ""), "ok");
}

async function loadDraftIntoEditor() {
  const pending = draftUi.pending;
  if (!pending || !pending.package) return;
  if (typeof confirmDiscard === "function" && !confirmDiscard("การโหลด draft")) return;
  state.draft = {
    manifest: pending.package.manifest || {},
    layout: pending.package.layout || {},
    labels: pending.package.labels || {},
  };
  ensureLayout();
  if (state.mode === "json") showJsonTab();
  else renderDesigner();
  if (window.TableDesigner && TableDesigner.isDesignerMode()) await TableDesigner.onPackageOpened();
  else schedulePreview();
  markClean();
  setStatus("โหลด draft แล้ว (preview แสดง draft) — การพิมพ์ยังใช้เวอร์ชันที่ publish", "ok");
}

async function discardDraft() {
  const item = state.selected;
  if (!item || !draftUi.pending) return;
  if (!window.confirm("ทิ้ง draft นี้? (สิ่งที่พิมพ์อยู่ไม่เปลี่ยน)")) return;
  await api("/api/hprp/packages/" + encodeURIComponent(item.id) + "/draft" + packageQuery(item), { method: "DELETE" });
  await refreshDraftState();
  setStatus("ทิ้ง draft แล้ว", "ok");
}

async function saveAsNewTemplate() {
  const item = state.selected;
  if (!item) return;
  const key = (window.prompt("รหัสแม่แบบใหม่ (a-z, 0-9, - หรือ _ เช่น newclinic)", "") || "").trim().toLowerCase();
  if (!key) return;
  const displayName = (window.prompt("ชื่อที่แสดง", "Clinical 03 – " + key) || "").trim();
  const tenantOnly = studioAccess.templateDb && editScope() === "tenant";
  const tenant = (els.tenant.value || "").trim().toLowerCase();
  const assign = tenant && tenant !== "local" && window.confirm("กำหนดแม่แบบใหม่นี้ให้ tenant “" + tenant + "” ทันทีหรือไม่?");
  const body = currentBody();
  const result = await api("/api/hprp/templates/" + HEMOSHEET_ID + "/save-as-new", {
    method: "POST",
    body: JSON.stringify({
      key: key,
      displayName: displayName || null,
      package: body,
      scope: tenantOnly ? "tenant" : "global",
      tenantCode: tenantOnly ? tenant : null,
      assignToTenant: assign ? tenant : null,
      note: saveNoteValue() || null,
    }),
  });
  markClean();
  const qs = new URLSearchParams({ id: HEMOSHEET_ID, variant: result.variant, scope: result.scope });
  if (result.tenantCode) qs.set("tenant", result.tenantCode);
  setStatus("สร้างแม่แบบ " + result.variant + " แล้ว" + (result.assignment ? " และกำหนดให้ " + result.assignment.tenantCode : ""), "ok");
  window.location.href = "/hprp-studio/editor.html?" + qs.toString();
}

onClick("btnSaveDraft", () => saveDraft().catch((err) => { showSaveProblem(err); setStatus(err.message, "err"); }));
onClick("btnPublishDraft", () => publishDraft().catch((err) => { showSaveProblem(err); setStatus(err.message, "err"); }));
onClick("btnLoadDraft", () => loadDraftIntoEditor().catch((err) => setStatus(err.message, "err")));
onClick("btnDiscardDraft", () => discardDraft().catch((err) => setStatus(err.message, "err")));
onClick("btnSaveAsNew", () => saveAsNewTemplate().catch((err) => { showSaveProblem(err); setStatus(err.message, "err"); }));
const editScopeEl = document.getElementById("editScope");
if (editScopeEl) editScopeEl.addEventListener("change", () => refreshDraftState().catch(() => {}));

initAuthInputs();
const accessReady = loadAccess();
loadList()
  .then(() => accessReady)
  .then(() => openFromUrl())
  .catch((err) => {
    if (!state.list || !state.list.length)
      els.list.innerHTML = `<li class="muted">Failed to load packages</li>`;
    setStatus(err.message, "err");
  });
loadCatalog().catch((err) => setStatus(err.message, "err"));
if (window.TableDesigner)
  TableDesigner.init(state, els, api, setStatus, schedulePreview);
// Re-bind after init in case LibraryStudio loaded first without handler.
if (window.LibraryStudio && typeof LibraryStudio.setOpenHandlers === "function") {
  LibraryStudio.setOpenHandlers({
    headers: invokeOpenLibraryHeader,
    tables: invokeOpenLibraryTable,
    fragments: invokeOpenLibraryFragment,
  });
} else if (window.LibraryStudio && typeof LibraryStudio.setOpenHeader === "function") {
  LibraryStudio.setOpenHeader(invokeOpenLibraryHeader);
}
