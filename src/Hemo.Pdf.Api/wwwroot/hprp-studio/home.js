/* HPRP Studio home (Phase 3): template list, template × tenant matrix, edit log.
   Thai-first labels. Admin actions are hidden for read-only users and enforced server-side anyway. */
(function () {
  "use strict";

  const $ = (id) => document.getElementById(id);
  const els = {
    token: $("token"),
    tenant: $("tenant"),
    status: $("homeStatus"),
    user: $("homeUser"),
    dbNotice: $("dbNotice"),
    body: $("templatesBody"),
    fSearch: $("fSearch"),
    fKind: $("fKind"),
    fLayer: $("fLayer"),
  };

  const state = {
    me: { isAdmin: false, writeEnabled: false, templateDb: false, user: "" },
    rows: [],
    overviewMode: "db", // db | files (template DB disabled)
    tenants: [],
    matrix: null,
    log: { skip: 0, take: 50, total: 0 },
    view: "templates",
  };

  const KIND_LABEL = { default: "ค่าเริ่มต้น", variant: "Variant", new: "สร้างใหม่" };
  const ACTION_LABEL = { save: "บันทึก", revert: "ย้อนกลับ", reset: "รีเซ็ต" };

  // ---------- helpers ----------
  function esc(value) {
    return String(value == null ? "" : value)
      .replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;")
      .replace(/"/g, "&quot;").replace(/'/g, "&#39;");
  }

  function fmtTime(value) {
    if (!value) return "";
    const d = new Date(value);
    if (isNaN(d.getTime())) return String(value);
    return d.toLocaleString("th-TH", { dateStyle: "medium", timeStyle: "short" });
  }

  function setStatus(text, kind) {
    els.status.textContent = text || "";
    els.status.className = "home-status" + (kind ? " " + kind : "");
  }

  function headers() {
    return {
      Authorization: "Bearer " + (els.token.value.trim() || "dev"),
      "Content-Type": "application/json",
      "X-Tenant-Code": els.tenant.value.trim() || "local",
    };
  }

  async function api(path, options) {
    const res = await fetch(path, Object.assign({}, options, { headers: Object.assign(headers(), options && options.headers) }));
    api.lastHeaders = res.headers;
    const text = await res.text();
    let body = null;
    try { body = text ? JSON.parse(text) : null; } catch (_) { body = { raw: text }; }
    if (!res.ok) {
      const msg = body && body.errors
        ? (Array.isArray(body.errors) ? body.errors.join("\n") : JSON.stringify(body.errors))
        : (body && (body.error || body.message || body.title || body.raw)) || res.statusText;
      const err = new Error(typeof msg === "string" ? msg : JSON.stringify(msg));
      err.status = res.status;
      throw err;
    }
    return body;
  }

  function canWrite() { return state.me.isAdmin && state.me.writeEnabled; }

  function editorUrl(params) {
    const qs = new URLSearchParams();
    Object.keys(params).forEach((k) => {
      if (params[k] != null && params[k] !== "") qs.set(k, params[k]);
    });
    return "/hprp-studio/editor.html?" + qs.toString();
  }

  function openEditor(row, scope, tenant) {
    window.location.href = editorUrl({
      id: row.id,
      variant: row.variant && row.variant !== "default" ? row.variant : "",
      scope: scope || "global",
      tenant: tenant || (scope === "tenant" ? els.tenant.value.trim() : ""),
    });
  }

  function confirmDialog(title, bodyHtml, okLabel) {
    return new Promise((resolve) => {
      const dlg = $("dlgConfirm");
      $("confirmTitle").textContent = title;
      $("confirmBody").innerHTML = bodyHtml;
      $("confirmOk").textContent = okLabel || "ยืนยัน";
      $("confirmNote").value = "";
      const onClose = () => {
        dlg.removeEventListener("close", onClose);
        resolve(dlg.returnValue === "ok" ? { note: $("confirmNote").value.trim() } : null);
      };
      dlg.addEventListener("close", onClose);
      dlg.returnValue = "";
      dlg.showModal();
    });
  }

  document.querySelectorAll("dialog [data-close]").forEach((b) =>
    b.addEventListener("click", () => b.closest("dialog").close("cancel")));
  $("formConfirm").addEventListener("submit", (ev) => {
    ev.preventDefault();
    $("dlgConfirm").close("ok");
  });

  // ---------- access ----------
  async function loadMe() {
    try {
      state.me = await api("/api/hprp/me");
    } catch (err) {
      state.me = { isAdmin: false, writeEnabled: false, templateDb: false, user: "" };
      setStatus("ตรวจสอบสิทธิ์ไม่สำเร็จ: " + err.message, "err");
    }
    const role = state.me.isAdmin
      ? `<span class="role admin">ผู้ดูแลระบบ</span>`
      : `<span class="role viewer">อ่านอย่างเดียว</span>`;
    els.user.innerHTML = `<span>${esc(state.me.user || "")}</span>${role}`
      + (state.me.isAdmin && !state.me.writeEnabled ? `<span class="role viewer" title="HemoPdf:EnableHprpStudioWrite=false">ปิดการเขียน</span>` : "");
    document.querySelectorAll(".admin-only").forEach((el) => el.classList.toggle("hidden", !canWrite()));
    if (!state.me.templateDb) {
      els.dbNotice.classList.remove("hidden");
      els.dbNotice.textContent = "Template DB ปิดอยู่ (HemoPdf:TemplateDb:Provider = None): แสดงรายการจากไฟล์เท่านั้น — "
        + "การสร้างใหม่, ทำสำเนา, override ของ tenant, การเปิด/ปิดตาม tenant และประวัติการแก้ไข ต้องเปิด Template DB";
    } else {
      els.dbNotice.classList.add("hidden");
    }
  }

  // ---------- templates ----------
  async function loadTemplates() {
    els.body.innerHTML = `<tr><td colspan="6" class="empty">กำลังโหลด…</td></tr>`;
    try {
      state.rows = await api("/api/hprp/overview");
      state.overviewMode = "db";
    } catch (err) {
      if (err.status !== 501) throw err;
      const items = await api("/api/hprp/packages");
      state.overviewMode = "files";
      state.rows = (items || []).map((i) => ({
        id: i.id,
        variant: i.variant || "default",
        displayName: i.displayName || i.id,
        kind: i.variant && i.variant !== "default" ? "variant" : "default",
        layer: "file",
        tenantOverrides: [],
        lastRevision: null,
        dataSource: "",
        enabledDefault: true,
        canDuplicate: false,
        origin: "file",
      }));
    }
    fillLogTemplateFilter();
    renderTemplates();
  }

  function rowMatches(row) {
    const q = els.fSearch.value.trim().toLowerCase();
    if (q && !(String(row.id).toLowerCase().includes(q) || String(row.displayName || "").toLowerCase().includes(q)
      || String(row.profileLabel || "").toLowerCase().includes(q)))
      return false;
    const kind = els.fKind.value;
    if (kind && row.kind !== kind) return false;
    const layer = els.fLayer.value;
    if (layer === "file" && row.layer !== "file") return false;
    if (layer === "global" && row.layer !== "global") return false;
    if (layer === "override" && !(row.tenantOverrides && row.tenantOverrides.length)) return false;
    if (layer === "disabled" && row.enabledDefault !== false) return false;
    return true;
  }

  function dataSourceLabel(row) {
    if (!row.dataSource) return "";
    if (row.dataSource === "sample-only")
      return `<span class="badge warn" title="ยังไม่มี endpoint ข้อมูลจริงใน Web.Api">ข้อมูลตัวอย่างเท่านั้น</span>`;
    const path = row.reportDataPath ? `<div class="t-id" title="Web.Api">${esc(row.reportDataPath)}</div>` : "";
    return `<span class="badge">${esc(row.dataSource)}</span>${path}`;
  }

  function renderTemplates() {
    const rows = state.rows.filter(rowMatches);
    if (!rows.length) {
      els.body.innerHTML = `<tr><td colspan="6" class="empty">ไม่พบแม่แบบที่ตรงกับตัวกรอง</td></tr>`;
      return;
    }
    const db = state.overviewMode === "db";
    const write = canWrite() && db;
    els.body.innerHTML = "";
    rows.forEach((row) => {
      const tr = document.createElement("tr");
      const layerBadge = row.layer === "global"
        ? `<span class="badge layer-global" title="ค่ากลางที่แก้ไขใน DB">แก้ไขค่ากลาง r${esc(row.globalRevision)}</span>`
        : row.origin === "db"
          ? `<span class="badge layer-file">ไม่มีเนื้อหา (ถูกรีเซ็ต)</span>`
          : `<span class="badge layer-file">ไฟล์ต้นฉบับ</span>`;
      const offBadge = row.enabledDefault === false
        ? `<span class="badge off" title="${esc(row.enabledDefaultSource || "")}">ปิดใช้ (ค่าเริ่มต้น)</span>` : "";
      const hiddenBadge = row.visibleInMenu === false ? `<span class="badge" title="ui.visibleInMenu=false">ไม่แสดงในเมนู</span>` : "";
      const overrides = (row.tenantOverrides || []).map((o) =>
        `<span class="badge tenant" title="r${esc(o.revision)} โดย ${esc(o.createdBy)} · ${esc(fmtTime(o.createdAt))}">${esc(o.tenantCode)} r${esc(o.revision)}`
        + (window.HprpLibraryHome ? ` <button type="button" class="link" data-export-tenant="${esc(o.tenantCode)}" title="Export override ของ tenant ${esc(o.tenantCode)} (.hprp)" aria-label="Export override ของ tenant ${esc(o.tenantCode)}">⤓</button>` : "")
        + (write ? ` <button type="button" class="link" data-reset-tenant="${esc(o.tenantCode)}" title="ลบ override ของ ${esc(o.tenantCode)}">×</button>` : "")
        + `</span>`).join(" ") || `<span class="muted small">—</span>`;
      const last = row.lastRevision
        ? `<div>${esc(ACTION_LABEL[row.lastRevision.action] || row.lastRevision.action)} r${esc(row.lastRevision.revision)}`
          + (row.lastRevision.tenantCode ? ` <span class="badge tenant">${esc(row.lastRevision.tenantCode)}</span>` : ` <span class="badge layer-global">ค่ากลาง</span>`)
          + `</div><div class="muted small">${esc(row.lastRevision.createdBy)} · ${esc(fmtTime(row.lastRevision.createdAt))}</div>`
        : `<span class="muted small">ยังไม่เคยแก้ไข</span>`;
      tr.innerHTML = `
        <td><div class="t-name">${esc(row.displayName)}</div><div class="t-id">${esc(row.id)}${row.variant && row.variant !== "default" ? " · " + esc(row.variant) : ""}</div>
          ${row.profileLabel ? `<div class="muted small">${esc(row.profileLabel)}</div>` : ""}</td>
        <td><span class="badge kind-${esc(row.kind)}">${esc(KIND_LABEL[row.kind] || row.kind)}</span> ${layerBadge} ${offBadge} ${hiddenBadge}</td>
        <td>${overrides}</td>
        <td>${last}</td>
        <td>${dataSourceLabel(row)}</td>
        <td><div class="actions-cell"></div></td>`;
      const actions = tr.querySelector(".actions-cell");
      const add = (label, handler, opts) => {
        const b = document.createElement("button");
        b.type = "button";
        b.textContent = label;
        if (opts && opts.cls) b.className = opts.cls;
        if (opts && opts.title) b.title = opts.title;
        if (opts && opts.disabled) b.disabled = true;
        b.addEventListener("click", () => Promise.resolve(handler()).catch((err) => setStatus(err.message, "err")));
        actions.appendChild(b);
        return b;
      };
      add(write ? "เปิดแก้ไข" : "เปิดดู", () => openEditor(row, "global"), { cls: "primary" });
      if (db) {
        add("Override ของ tenant…", () => openOverrideDialog(row), { title: "แก้ไขเฉพาะ tenant (ไม่กระทบ tenant อื่น)" });
        if (write) {
          add("ทำสำเนา", () => openDuplicateDialog(row), {
            disabled: !row.canDuplicate,
            title: row.canDuplicate ? "ทำสำเนาเป็นแม่แบบใหม่" : "ทำสำเนาได้เฉพาะแม่แบบโหมด designer",
          });
          // HEM-1074: clinical-03 designer templates → new assignable template (keeps role / data contract).
          if (window.HprpAssignmentHome && window.HprpAssignmentHome.canSaveAsNew(row))
            add("บันทึกเป็นแม่แบบใหม่…", () => window.HprpAssignmentHome.openSaveAsNew(row), {
              title: "คัดลอกเป็นแม่แบบ Clinical 03 ชื่อใหม่ แล้วกำหนดให้ tenant ได้ที่แท็บ “กำหนดแม่แบบให้ tenant”",
            });
          if (row.layer === "global")
            add(row.origin === "db" ? "ลบ (กู้คืนได้)" : "รีเซ็ตเป็นต้นฉบับ", () => resetLayer(row, "global"), {
              cls: "danger",
              title: row.origin === "db" ? "ซ่อนแม่แบบนี้ (append reset; ย้อนกลับได้จากประวัติ)" : "ลบการแก้ไขค่ากลาง กลับไปใช้ไฟล์ต้นฉบับ",
            });
        }
        if (state.me.isAdmin)
          add("ประวัติ", () => showLogFor(row.id), { title: "ดูประวัติการแก้ไขของแม่แบบนี้" });
        if (window.HprpLibraryHome) {
          add("ส่งออก .hprp (ค่ากลาง)", () => window.HprpLibraryHome.exportHprp(row), {
            title: "ดาวน์โหลด .hprp ของค่ากลาง พร้อมส่วนประกอบจากคลังและข้อมูลตัวอย่าง (ย้ายไปเครื่อง/ระบบอื่นได้) — override ของ tenant ใช้ปุ่ม ⤓ ที่ชื่อ tenant",
          });
          (row.tenantOverrides || []).forEach((o) =>
            add(`Export override ของ tenant ${o.tenantCode}`, () => window.HprpLibraryHome.exportHprp(row, o.tenantCode), {
              cls: "export-tenant",
              title: `ดาวน์โหลด .hprp ของ override tenant ${o.tenantCode} (r${o.revision}) — ชื่อไฟล์มีชื่อ tenant`,
            }));
          if (write)
            add("ส่งออกเป็น seed", () => window.HprpLibraryHome.exportSeed(row), {
              title: "ดาวน์โหลด zip ตามโครง assets/templates/reports/… ของ repo (ค่ากลาง; ไม่เขียนลง repo อัตโนมัติ)",
            });
        }
      }
      actions.parentElement.parentElement.querySelectorAll("[data-export-tenant]").forEach((b) =>
        b.addEventListener("click", () => window.HprpLibraryHome.exportHprp(row, b.dataset.exportTenant).catch((err) => setStatus(err.message, "err"))));
      actions.parentElement.parentElement.querySelectorAll("[data-reset-tenant]").forEach((b) =>
        b.addEventListener("click", () => resetLayer(row, "tenant", b.dataset.resetTenant).catch((err) => setStatus(err.message, "err"))));
      els.body.appendChild(tr);
    });
    setStatus(`แสดง ${rows.length} จาก ${state.rows.length} แม่แบบ`, "");
  }

  async function resetLayer(row, scope, tenant) {
    const what = scope === "tenant"
      ? `ลบ override ของ <b>${esc(tenant)}</b> สำหรับ <b>${esc(row.displayName)}</b> — tenant นี้จะกลับไปใช้ค่ากลาง/ไฟล์ต้นฉบับ`
      : row.origin === "db"
        ? `ซ่อนแม่แบบ <b>${esc(row.displayName)}</b> (บันทึก reset) — กู้คืนได้โดยย้อนกลับ revision ในหน้าประวัติ`
        : `ลบการแก้ไขค่ากลางของ <b>${esc(row.displayName)}</b> — ทุก tenant ที่ไม่มี override จะกลับไปใช้ไฟล์ต้นฉบับ`;
    const ok = await confirmDialog("ยืนยันการรีเซ็ต", what + "<br><span class='muted'>ประวัติเดิมยังอยู่ครบ</span>", "รีเซ็ต");
    if (!ok) return;
    const qs = new URLSearchParams({ scope });
    if (row.variant && row.variant !== "default") qs.set("variant", row.variant);
    if (tenant) qs.set("tenant", tenant);
    if (ok.note) qs.set("note", ok.note);
    const result = await api(`/api/hprp/packages/${encodeURIComponent(row.id)}/reset?${qs}`, { method: "POST" });
    setStatus(`รีเซ็ตแล้ว (r${result.revision})`, "ok");
    await loadTemplates();
  }

  // ---------- tenants ----------
  async function loadTenants() {
    if (!state.me.templateDb) { state.tenants = []; return; }
    state.tenants = await api("/api/hprp/tenants");
    state.tenantMaster = tenantMasterState();
  }

  /** Phase 7: X-Hprp-Tenant-Master = ok | error | off | no-token (HemoAdmin master tenant list). */
  function tenantMasterState() {
    const h = api.lastHeaders && api.lastHeaders.get("X-Hprp-Tenant-Master");
    return h || "off";
  }

  const TENANT_MASTER_NOTE = {
    ok: ["ok", "รายชื่อ tenant จาก HemoAdmin (master DB) + tenant ที่รู้จักใน Hemo-PDF"],
    error: ["err", "ดึงรายชื่อจาก HemoAdmin ไม่ได้ — แสดงเฉพาะ tenant ที่รู้จักใน Hemo-PDF"],
    "no-token": ["", "เปิด Studio จากปุ่มใน HemoAdmin (หรือใส่ token ของ HemoAdmin) เพื่อดึงรายชื่อ tenant จาก master DB"],
    off: ["", "ยังไม่ได้เชื่อม HemoAdmin (HemoPdf:HemoAdmin:BaseUrl) — แสดง tenant ที่รู้จักใน Hemo-PDF"],
  };

  const TENANT_STATUS_LABEL = { active: "ใช้งาน", suspended: "ระงับ", provisioning: "กำลังติดตั้ง" };

  function openOverrideDialog(row) {
    const sel = $("ovTenant");
    sel.innerHTML = "";
    const codes = state.tenants.map((t) => t.tenantCode);
    const current = els.tenant.value.trim();
    if (current && !codes.includes(current)) codes.unshift(current);
    codes.forEach((code) => {
      const t = state.tenants.find((x) => x.tenantCode === code);
      const o = document.createElement("option");
      o.value = code;
      const has = (row.tenantOverrides || []).some((x) => x.tenantCode === code);
      o.textContent = code + (t && t.displayName ? " — " + t.displayName : "") + (has ? " (มี override)" : "");
      sel.appendChild(o);
    });
    if (current) sel.value = current;
    $("ovSource").textContent = `${row.displayName} (${row.id}${row.variant && row.variant !== "default" ? " · " + row.variant : ""})`;
    const dlg = $("dlgOverride");
    $("formOverride").onsubmit = (ev) => {
      ev.preventDefault();
      dlg.close("ok");
      openEditor(row, "tenant", sel.value);
    };
    dlg.showModal();
  }

  // ---------- new blank ----------
  async function openBlankDialog() {
    const dlg = $("dlgBlank");
    const form = $("formBlank");
    form.reset();
    const headerSel = $("blankHeaderPreset");
    headerSel.length = 1;
    try {
      (await api("/api/hprp/presets/headers") || []).forEach((p) => {
        const o = document.createElement("option");
        o.value = p.id;
        o.textContent = (p.displayName || p.id) + " (" + p.id + ")";
        headerSel.appendChild(o);
      });
    } catch (_) { /* optional */ }
    const dsSel = $("blankDataSource");
    dsSel.innerHTML = "";
    const sources = await api("/api/hprp/templates/data-sources");
    sources.forEach((s) => {
      const o = document.createElement("option");
      o.value = s.kind === "report" ? s.templateId : "";
      o.textContent = s.kind === "report" ? `ใช้ข้อมูลของรายงาน: ${s.label} (${s.templateId})` : s.label;
      o.dataset.note = s.note || (s.reportDataPath ? "Web.Api: " + s.reportDataPath + (s.hasSample ? " • มีข้อมูลตัวอย่าง" : "") : "");
      dsSel.appendChild(o);
    });
    const hint = () => {
      const o = dsSel.selectedOptions[0];
      $("blankDataSourceHint").textContent = o ? o.dataset.note : "";
    };
    dsSel.onchange = hint;
    hint();
    form.onsubmit = async (ev) => {
      ev.preventDefault();
      const fd = new FormData(form);
      const body = {
        templateId: String(fd.get("templateId") || "").trim(),
        displayName: String(fd.get("displayName") || "").trim(),
        paperSize: fd.get("paperSize"),
        orientation: fd.get("orientation"),
        language: fd.get("language"),
        headerPreset: fd.get("headerPreset") || null,
        dataSourceTemplateId: fd.get("dataSource") || null,
      };
      try {
        const result = await api("/api/hprp/templates/blank", { method: "POST", body: JSON.stringify(body) });
        dlg.close("ok");
        setStatus("สร้างแล้ว: " + result.templateId + (result.warnings && result.warnings.length ? " — " + result.warnings.join(" ") : ""), "ok");
        openEditor({ id: result.templateId, variant: "" }, "global");
      } catch (err) {
        setStatus("สร้างไม่สำเร็จ: " + err.message, "err");
      }
    };
    dlg.showModal();
  }

  function openDuplicateDialog(row) {
    const dlg = $("dlgDuplicate");
    const form = $("formDuplicate");
    form.reset();
    form.elements.newTemplateId.value = row.id + "-copy";
    form.elements.displayName.value = (row.displayName || row.id) + " (สำเนา)";
    $("dupSource").textContent = "ต้นฉบับ: " + row.displayName + " (" + row.id + (row.variant && row.variant !== "default" ? " · " + row.variant : "") + ")";
    form.onsubmit = async (ev) => {
      ev.preventDefault();
      try {
        const result = await api(`/api/hprp/templates/${encodeURIComponent(row.id)}/duplicate`, {
          method: "POST",
          body: JSON.stringify({
            newTemplateId: form.elements.newTemplateId.value.trim(),
            displayName: form.elements.displayName.value.trim(),
            sourceVariant: row.variant && row.variant !== "default" ? row.variant : null,
          }),
        });
        dlg.close("ok");
        setStatus("ทำสำเนาแล้ว: " + result.templateId + (result.warnings && result.warnings.length ? " — " + result.warnings.join(" ") : ""), "ok");
        openEditor({ id: result.templateId, variant: "" }, "global");
      } catch (err) {
        setStatus("ทำสำเนาไม่สำเร็จ: " + err.message, "err");
      }
    };
    dlg.showModal();
  }

  // ---------- matrix ----------
  async function loadMatrix() {
    const table = $("matrixTable");
    if (!state.me.templateDb) {
      table.innerHTML = `<tr><td class="empty">ต้องเปิด Template DB</td></tr>`;
      return;
    }
    table.innerHTML = `<tr><td class="empty">กำลังโหลด…</td></tr>`;
    state.matrix = await api("/api/hprp/enablement");
    state.tenantMaster = tenantMasterState();
    state.tenants = state.matrix.tenants || [];
    renderTenantChips();
    renderBrandingTenants();
    renderMatrix();
    await loadEnablementLog();
  }

  // ---------- Phase 8: tenant section-header color (moved from HemoAdmin) ----------
  const HEX = /^#([0-9a-f]{6}|[0-9a-f]{8})$/i;

  function renderBrandingTenants() {
    const list = $("bTenantList");
    list.innerHTML = state.tenants.map((t) =>
      `<option value="${esc(t.tenantCode)}">${esc(t.displayName || "")}</option>`).join("");
    const input = $("bTenant");
    if (!input.value) {
      const preferred = els.tenant.value.trim().toLowerCase();
      const pick = state.tenants.find((t) => t.tenantCode === preferred) || state.tenants[0];
      if (pick) {
        input.value = pick.tenantCode;
        loadBranding().catch((err) => setStatus(err.message, "err"));
      }
    }
  }

  function showBrandingColor(hex) {
    const value = hex && HEX.test(hex) ? hex.toUpperCase() : "";
    $("bColorText").value = value;
    if (value) $("bColor").value = value.slice(0, 7).toLowerCase();
    $("bSwatch").style.background = value ? value.slice(0, 7) : "transparent";
    $("bSwatch").title = value || "สีตามแม่แบบ";
  }

  async function loadBranding() {
    const tenant = $("bTenant").value.trim().toLowerCase();
    $("bInfo").textContent = "";
    if (!tenant) return;
    const body = await api(`/api/hprp/branding?tenant=${encodeURIComponent(tenant)}`);
    state.branding = body;
    showBrandingColor(body.style && body.style.sectionHeaderBackground);
    $("bInfo").textContent = (body.ownProfile ? (body.displayName || tenant) : tenant + " — ยังไม่มีไฟล์ branding (ใช้ default)")
      + (body.style && body.style.sectionHeaderBackground ? "" : " • ใช้สีตามแม่แบบ");
  }

  async function saveBranding(clear) {
    const tenant = $("bTenant").value.trim().toLowerCase();
    if (!tenant) { setStatus("ใส่รหัส tenant ก่อน", "err"); return; }
    const color = clear ? "" : $("bColorText").value.trim();
    if (!clear && !HEX.test(color)) { setStatus("สีต้องเป็น hex เช่น #C0C0FF", "err"); return; }
    const body = await api(`/api/hprp/branding/style?tenant=${encodeURIComponent(tenant)}`, {
      method: "PUT",
      body: JSON.stringify({ sectionHeaderBackground: color }),
    });
    showBrandingColor(body.style && body.style.sectionHeaderBackground);
    setStatus(clear ? `${tenant}: กลับไปใช้สีตามแม่แบบแล้ว` : `${tenant}: บันทึกสีหัวข้อ ${color.toUpperCase()} แล้ว (มีผลกับการพิมพ์ครั้งถัดไป)`, "ok");
    await loadBranding();
  }

  function renderTenantChips() {
    const box = $("tenantList");
    const sourceLabel = { hemoadmin: "HemoAdmin", branding: "branding", manual: "เพิ่มเอง", revisions: "มี override", enablement: "มีการตั้งค่า" };
    box.innerHTML = "";
    const note = TENANT_MASTER_NOTE[state.tenantMaster || "off"] || TENANT_MASTER_NOTE.off;
    const noteEl = document.createElement("div");
    noteEl.className = "small tenant-master-note " + (note[0] === "err" ? "err" : "muted");
    noteEl.textContent = note[1];
    box.appendChild(noteEl);
    state.tenants.forEach((t) => {
      const chip = document.createElement("span");
      chip.className = "tenant-chip" + (t.status && t.status !== "active" ? " inactive" : "");
      const status = t.status ? ` <span class="badge${t.status === "active" ? "" : " off"}">${esc(TENANT_STATUS_LABEL[t.status] || t.status)}</span>` : "";
      chip.innerHTML = `<b>${esc(t.tenantCode)}</b>${t.displayName ? " " + esc(t.displayName) : ""}${status}`
        + `<span class="src">${esc((t.sources || []).map((s) => sourceLabel[s] || s).join(", "))}</span>`;
      if (t.removable && canWrite()) {
        const rm = document.createElement("button");
        rm.type = "button";
        rm.className = "link";
        rm.textContent = "×";
        rm.title = "เอาออกจากรายการที่เพิ่มเอง";
        rm.addEventListener("click", async () => {
          try {
            await api(`/api/hprp/tenants/${encodeURIComponent(t.tenantCode)}`, { method: "DELETE" });
            setStatus("เอา " + t.tenantCode + " ออกแล้ว", "ok");
            await loadMatrix();
          } catch (err) { setStatus(err.message, "err"); }
        });
        chip.appendChild(rm);
      }
      box.appendChild(chip);
    });
    if (!state.tenants.length) box.insertAdjacentHTML("beforeend", `<span class="muted small">ยังไม่มี tenant</span>`);
  }

  function renderMatrix() {
    const table = $("matrixTable");
    const q = $("mSearch").value.trim().toLowerCase();
    const tenants = state.tenants.map((t) => t.tenantCode);
    const rows = (state.matrix.templates || []).filter((r) =>
      !q || r.id.toLowerCase().includes(q) || String(r.displayName || "").toLowerCase().includes(q));
    const write = canWrite();
    let html = `<thead><tr><th class="name">แม่แบบ</th><th title="ใช้กับทุก tenant ที่ไม่ได้ตั้งค่าเอง">ค่าเริ่มต้น<br><span class="cell-src">ทุก tenant</span></th>`
      + tenants.map((c) => `<th>${esc(c)}</th>`).join("") + `</tr></thead><tbody>`;
    rows.forEach((r) => {
      const cell = (tenant, c) => {
        const explicit = c.source === (tenant ? "tenant" : "default");
        const cls = explicit ? (c.enabled ? "explicit-on" : "explicit-off") : "inherited";
        const src = c.source === "implicit" ? "ค่าเริ่มต้นระบบ" : c.source === "default" ? "สืบทอด" : "ตั้งค่าเอง";
        const title = (c.updatedBy ? `${c.updatedBy} · ${fmtTime(c.updatedAt)}` : src);
        return `<td class="${cls}" title="${esc(title)}"><label class="cell-toggle"><input type="checkbox" data-template="${esc(r.id)}" data-tenant="${esc(tenant || "")}"`
          + `${c.enabled ? " checked" : ""}${write ? "" : " disabled"} aria-label="${esc(r.id)} ${esc(tenant || "default")}">${c.enabled ? "เปิด" : "ปิด"}</label>`
          + `<span class="cell-src">${esc(src)}</span></td>`;
      };
      html += `<tr><td class="name"><div class="t-name">${esc(r.displayName)}</div><div class="t-id">${esc(r.id)}`
        + `${r.kind === "new" ? ` <span class="badge kind-new">สร้างใหม่</span>` : ""}${r.variants ? ` <span class="badge kind-variant">${esc(r.variants)} variant</span>` : ""}</div></td>`
        + cell("", r.default) + tenants.map((t) => cell(t, r.tenants[t])).join("") + `</tr>`;
    });
    html += `</tbody>`;
    table.innerHTML = html;
    table.querySelectorAll("input[type=checkbox]").forEach((cb) => cb.addEventListener("change", () => toggleCell(cb)));
  }

  async function toggleCell(cb) {
    const id = cb.dataset.template;
    const tenant = cb.dataset.tenant;
    const enabled = cb.checked;
    cb.disabled = true;
    try {
      const qs = tenant ? "?tenant=" + encodeURIComponent(tenant) : "";
      await api(`/api/hprp/enablement/${encodeURIComponent(id)}${qs}`, { method: "PUT", body: JSON.stringify({ enabled }) });
      setStatus(`${enabled ? "เปิด" : "ปิด"} ${id} สำหรับ ${tenant || "ค่าเริ่มต้น (ทุก tenant)"} แล้ว`, "ok");
      await loadMatrix();
    } catch (err) {
      cb.checked = !enabled;
      cb.disabled = false;
      setStatus(err.message, "err");
    }
  }

  async function loadEnablementLog() {
    const table = $("enablementLog");
    const items = await api("/api/hprp/enablement/log?take=30");
    if (!items.length) { table.innerHTML = `<tr><td class="empty">ยังไม่มีการเปิด/ปิด</td></tr>`; return; }
    table.innerHTML = `<thead><tr><th>เวลา</th><th>แม่แบบ</th><th>tenant</th><th>ค่า</th><th>ผู้แก้ไข</th><th>หมายเหตุ</th></tr></thead><tbody>`
      + items.map((e) => `<tr><td>${esc(fmtTime(e.createdAt))}</td><td class="t-id">${esc(e.templateId)}</td>`
        + `<td>${e.tenantCode ? `<span class="badge tenant">${esc(e.tenantCode)}</span>` : `<span class="badge">ค่าเริ่มต้น</span>`}</td>`
        + `<td>${e.enabled ? "เปิด" : `<span class="badge off">ปิด</span>`}</td><td>${esc(e.createdBy)}</td><td>${esc(e.note || "")}</td></tr>`).join("")
      + `</tbody>`;
  }

  async function addTenant() {
    const code = $("newTenantCode").value.trim();
    if (!code) return;
    await api("/api/hprp/tenants", { method: "POST", body: JSON.stringify({ tenantCode: code, displayName: $("newTenantName").value.trim() || null }) });
    $("newTenantCode").value = "";
    $("newTenantName").value = "";
    setStatus("เพิ่ม tenant " + code + " แล้ว", "ok");
    await loadMatrix();
  }

  // ---------- edit log ----------
  function fillLogTemplateFilter() {
    const sel = $("lTemplate");
    const current = sel.value;
    const ids = [...new Set(state.rows.map((r) => r.id))].sort();
    sel.innerHTML = `<option value="">ทุกแม่แบบ</option>` + ids.map((id) => `<option value="${esc(id)}">${esc(id)}</option>`).join("");
    sel.value = current;
  }

  async function loadLog() {
    const table = $("logTable");
    if (!state.me.templateDb) { table.innerHTML = `<tr><td class="empty">ต้องเปิด Template DB</td></tr>`; return; }
    if (!state.me.isAdmin) {
      table.innerHTML = `<tr><td class="empty">ประวัติการแก้ไขดูได้เฉพาะผู้ดูแลระบบ (HemoAdmin platform admin)</td></tr>`;
      return;
    }
    const qs = new URLSearchParams({ skip: String(state.log.skip), take: String(state.log.take) });
    const set = (k, v) => { if (v) qs.set(k, v); };
    set("templateId", $("lTemplate").value);
    set("scope", $("lScope").value);
    set("tenant", $("lTenant").value.trim());
    set("user", $("lUser").value.trim());
    if ($("lFrom").value) qs.set("from", new Date($("lFrom").value + "T00:00:00").toISOString());
    if ($("lTo").value) qs.set("to", new Date($("lTo").value + "T23:59:59").toISOString());
    table.innerHTML = `<tr><td class="empty">กำลังโหลด…</td></tr>`;
    const page = await api("/api/hprp/revisions?" + qs);
    state.log.total = page.total;
    const items = page.items || [];
    if (!items.length) {
      table.innerHTML = `<tr><td class="empty">ไม่พบประวัติตามตัวกรอง</td></tr>`;
    } else {
      table.innerHTML = `<thead><tr><th>เวลา</th><th>แม่แบบ</th><th>ขอบเขต</th><th>rev</th><th>เวอร์ชัน</th><th>การกระทำ</th><th>ผู้แก้ไข</th><th>สรุปการเปลี่ยนแปลง</th><th>หมายเหตุ</th><th></th></tr></thead><tbody></tbody>`;
      const tbody = table.querySelector("tbody");
      items.forEach((r) => {
        const tr = document.createElement("tr");
        tr.innerHTML = `<td>${esc(fmtTime(r.createdAt))}</td>`
          + `<td><span class="t-id">${esc(r.templateId)}${r.variant && r.variant !== "default" ? " · " + esc(r.variant) : ""}</span></td>`
          + `<td>${r.tenantCode ? `<span class="badge tenant">${esc(r.tenantCode)}</span>` : `<span class="badge layer-global">ค่ากลาง</span>`}</td>`
          + `<td>r${esc(r.revision)}${r.sourceRevision ? ` <span class="muted small">← r${esc(r.sourceRevision)}</span>` : ""}</td>`
          + `<td>${r.version ? `<span class="badge" title="manifest.version">v${esc(r.version)}</span>` : `<span class="muted small">—</span>`}</td>`
          + `<td>${esc(ACTION_LABEL[r.action] || r.action)}</td><td>${esc(r.createdBy)}</td>`
          + `<td class="summary-text small">${esc(r.changeSummary)}</td><td class="small">${esc(r.note || "")}</td><td><div class="actions-cell"></div></td>`;
        const cell = tr.querySelector(".actions-cell");
        const view = document.createElement("button");
        view.type = "button";
        view.textContent = "ดู";
        view.addEventListener("click", () => showRevision(r.id).catch((err) => setStatus(err.message, "err")));
        cell.appendChild(view);
        if (r.action !== "reset" && canWrite()) {
          const rv = document.createElement("button");
          rv.type = "button";
          rv.className = "danger";
          rv.textContent = "ย้อนกลับเป็นเวอร์ชันนี้";
          rv.addEventListener("click", () => revertTo(r).catch((err) => setStatus(err.message, "err")));
          cell.appendChild(rv);
        }
        tbody.appendChild(tr);
      });
    }
    const from = state.log.total ? state.log.skip + 1 : 0;
    const to = Math.min(state.log.skip + state.log.take, state.log.total);
    $("logPage").textContent = `${from}–${to} จาก ${state.log.total}`;
    $("btnLogPrev").disabled = state.log.skip <= 0;
    $("btnLogNext").disabled = state.log.skip + state.log.take >= state.log.total;
  }

  async function showRevision(id) {
    const detail = await api(`/api/hprp/revisions/${id}`);
    $("detailTitle").textContent = `revision #${id} · ${detail.revision.templateId} r${detail.revision.revision}`;
    $("detailBody").textContent = JSON.stringify(detail, null, 2);
    $("dlgDetail").showModal();
  }

  async function revertTo(r) {
    const scope = r.tenantCode ? `override ของ <b>${esc(r.tenantCode)}</b>` : "<b>ค่ากลาง</b>";
    const ok = await confirmDialog("ยืนยันการย้อนกลับ",
      `นำเนื้อหาของ <b>${esc(r.templateId)}</b> r${esc(r.revision)} (${scope}) กลับมาใช้ — จะสร้าง revision ใหม่ ประวัติเดิมยังอยู่`,
      "ย้อนกลับ");
    if (!ok) return;
    const qs = ok.note ? "?note=" + encodeURIComponent(ok.note) : "";
    const result = await api(`/api/hprp/revisions/${r.id}/revert${qs}`, { method: "POST" });
    setStatus(`ย้อนกลับแล้ว → r${result.revision}`, "ok");
    await loadLog();
    loadTemplates().catch(() => {});
  }

  function showLogFor(id) {
    $("lTemplate").value = id;
    state.log.skip = 0;
    switchView("log");
  }

  // ---------- views ----------
  function switchView(view) {
    state.view = view;
    document.querySelectorAll(".home-tabs button").forEach((b) => b.classList.toggle("active", b.dataset.view === view));
    document.querySelectorAll(".home-section").forEach((s) => s.classList.toggle("hidden", s.dataset.view !== view));
    const run = view === "matrix" ? loadMatrix : view === "log" ? loadLog
      : view === "library" && window.HprpLibraryHome ? window.HprpLibraryHome.load
      : view === "assign" && window.HprpAssignmentHome ? window.HprpAssignmentHome.load : null;
    if (run) run().catch((err) => setStatus(err.message, "err"));
    const url = new URL(window.location.href);
    url.searchParams.set("view", view);
    window.history.replaceState(null, "", url);
  }

  async function reloadAll() {
    await loadMe();
    await loadTenants().catch(() => {});
    await loadTemplates();
    if (state.view !== "templates") switchView(state.view);
  }

  // ---------- wire ----------
  // Phase 7: the HemoAdmin "Report Studio" button opens /hprp-studio/?tenant=CODE#token=… — the token
  // rides in the URL fragment (never sent to a server or written to access logs); keep it like a pasted
  // token, then strip it from the address bar and history.
  (function takeHemoAdminHandoff() {
    const query = new URLSearchParams(window.location.search);
    const fragment = new URLSearchParams(window.location.hash ? window.location.hash.slice(1) : "");
    const handoff = fragment.get("token");
    const tenant = fragment.get("tenant") || query.get("tenant");
    try {
      if (handoff) localStorage.setItem("hprp.token", handoff.trim());
      if (tenant) localStorage.setItem("hprp.tenant", tenant.trim());
    } catch (_) { /* storage blocked */ }
    if (handoff && window.history && window.history.replaceState)
      window.history.replaceState(null, "", window.location.pathname + window.location.search);
    if (handoff) state.handoff = true;
  })();
  try {
    const t = localStorage.getItem("hprp.token");
    if (t) els.token.value = t;
    const tn = localStorage.getItem("hprp.tenant");
    if (tn) els.tenant.value = tn;
  } catch (_) { /* ignore */ }
  els.token.addEventListener("change", () => {
    try { localStorage.setItem("hprp.token", els.token.value.trim()); } catch (_) { /* ignore */ }
    reloadAll().catch((err) => setStatus(err.message, "err"));
  });
  els.tenant.addEventListener("change", () => {
    try { localStorage.setItem("hprp.tenant", els.tenant.value.trim()); } catch (_) { /* ignore */ }
  });
  [els.fSearch, els.fKind, els.fLayer].forEach((el) => el.addEventListener("input", renderTemplates));
  $("mSearch").addEventListener("input", () => state.matrix && renderMatrix());
  $("btnReloadHome").addEventListener("click", () => reloadAll().catch((err) => setStatus(err.message, "err")));
  $("btnNewBlank").addEventListener("click", () => openBlankDialog().catch((err) => setStatus(err.message, "err")));
  $("btnAddTenant").addEventListener("click", () => addTenant().catch((err) => setStatus(err.message, "err")));
  $("bTenant").addEventListener("change", () => loadBranding().catch((err) => setStatus(err.message, "err")));
  $("bColor").addEventListener("input", () => showBrandingColor($("bColor").value));
  $("bColorText").addEventListener("change", () => {
    const v = $("bColorText").value.trim();
    if (HEX.test(v)) showBrandingColor(v);
  });
  $("btnBrandingSave").addEventListener("click", () => saveBranding(false).catch((err) => setStatus(err.message, "err")));
  $("btnBrandingClear").addEventListener("click", () => saveBranding(true).catch((err) => setStatus(err.message, "err")));
  $("btnLogSearch").addEventListener("click", () => { state.log.skip = 0; loadLog().catch((err) => setStatus(err.message, "err")); });
  $("btnLogPrev").addEventListener("click", () => { state.log.skip = Math.max(0, state.log.skip - state.log.take); loadLog().catch((err) => setStatus(err.message, "err")); });
  $("btnLogNext").addEventListener("click", () => { state.log.skip += state.log.take; loadLog().catch((err) => setStatus(err.message, "err")); });
  document.querySelectorAll(".home-tabs button").forEach((b) => b.addEventListener("click", () => switchView(b.dataset.view)));

  const initialView = new URLSearchParams(window.location.search).get("view");
  if (initialView === "matrix" || initialView === "log" || initialView === "library" || initialView === "assign") state.view = initialView;
  // Phase 4: shared helpers for library-home.js (library tab, .hprp import/export, seed export).
  window.HprpHome = { api, headers, esc, fmtTime, setStatus, confirmDialog, canWrite, editorUrl, state, reloadTemplates: loadTemplates, switchView };
  reloadAll().catch((err) => setStatus(err.message, "err"));
})();
