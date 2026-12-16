/* HEM-1074 HPRP Studio: report assignment (tenant → clinical-03 designer template) and "save as new template".
   Uses the helpers home.js exposes on window.HprpHome. Writes are enforced server-side (Studio admin + write flag). */
(function () {
  "use strict";

  const H = window.HprpHome;
  if (!H) return;
  const $ = (id) => document.getElementById(id);
  const REPORT = "clinical-03-hemodialysis-record";
  const SOURCE_LABEL = {
    binding: ["layer-global", "แม่แบบที่กำหนดใน Studio"],
    pdfLayoutVariant: ["kind-variant", "pdfLayoutVariant ใน HemoAdmin"],
    baseline: ["layer-file", "แบบพื้นฐานตาม layout profile"],
  };
  const state = { templates: [], effective: null };

  function err(e) { H.setStatus(e.message || String(e), "err"); }

  function tenant() { return $("aTenant").value.trim().toLowerCase(); }

  function fillTenants() {
    const list = $("aTenantList");
    list.innerHTML = "";
    (H.state.tenants || []).forEach((t) => {
      const o = document.createElement("option");
      o.value = t.tenantCode;
      if (t.displayName) o.label = t.displayName;
      list.appendChild(o);
    });
    if (!$("aTenant").value) $("aTenant").value = (document.getElementById("tenant").value || "").trim();
  }

  function sourceBadge(source) {
    const s = SOURCE_LABEL[source] || ["", source];
    return '<span class="badge ' + s[0] + '">' + H.esc(s[1]) + "</span>";
  }

  async function loadTemplates() {
    const t = tenant();
    state.templates = await H.api("/api/hprp/report-assignments/" + REPORT + "/templates" + (t ? "?tenant=" + encodeURIComponent(t) : ""));
    const sel = $("aTemplate");
    const keep = sel.value;
    sel.innerHTML = "";
    state.templates.forEach((tpl) => {
      const o = document.createElement("option");
      o.value = tpl.variant;
      o.textContent = tpl.displayName + " (" + tpl.variant + ")"
        + (tpl.builtIn ? " • ติดมากับระบบ" : tpl.tenantCode ? " • เฉพาะ " + tpl.tenantCode : " • สร้างใน Studio")
        + (tpl.layoutKind ? " • " + tpl.layoutKind : "");
      sel.appendChild(o);
    });
    if (keep && state.templates.some((x) => x.variant === keep)) sel.value = keep;
  }

  async function check() {
    const t = tenant();
    const box = $("aEffective");
    if (!t) {
      box.classList.add("hidden");
      return;
    }
    const qs = new URLSearchParams({ layoutProfile: $("aProfile").value });
    const lv = $("aLayoutVariant").value.trim();
    if (lv) qs.set("pdfLayoutVariant", lv);
    const [eff] = await Promise.all([
      H.api("/api/hprp/report-assignments/" + encodeURIComponent(t) + "/" + REPORT + "?" + qs.toString()),
      loadTemplates(),
    ]);
    state.effective = eff;
    const bound = eff.binding
      ? "กำหนดไว้: <b>" + H.esc(eff.binding.variant) + "</b> โดย " + H.esc(eff.binding.createdBy) + " · " + H.esc(H.fmtTime(eff.binding.createdAt))
      : "ยังไม่ได้กำหนดแม่แบบใน Studio";
    box.innerHTML = "<div><b>" + H.esc(eff.tenantCode) + "</b> — Clinical 03 พิมพ์ด้วย <b>" + H.esc(eff.displayName || eff.variant)
      + "</b> <span class=\"muted small\">(" + H.esc(eff.variant) + ")</span> " + sourceBadge(eff.source) + "</div>"
      + "<div class=\"small\">" + bound + "</div>"
      + (eff.bindingProblem
        ? "<div class=\"small\"><span class=\"badge off\">ใช้แม่แบบที่กำหนดไม่ได้</span> " + H.esc(eff.bindingProblem) + " — ตอนนี้พิมพ์ตามลำดับถัดไป</div>"
        : "")
      + (eff.source !== "binding"
        ? "<div class=\"muted small\">ผลลัพธ์ fallback คำนวณจาก profile “" + H.esc(eff.assumedLayoutProfile) + "”"
          + (eff.assumedPdfLayoutVariant ? " และ pdfLayoutVariant “" + H.esc(eff.assumedPdfLayoutVariant) + "”" : "")
          + " ที่ใส่ด้านบน (ค่าจริงอยู่ใน HemoAdmin)</div>"
        : "");
    box.classList.remove("hidden");
    if (eff.binding && state.templates.some((x) => x.variant === eff.binding.variant)) $("aTemplate").value = eff.binding.variant;
  }

  async function assign() {
    const t = tenant();
    const v = $("aTemplate").value;
    if (!t || !v) throw new Error("เลือก tenant และแม่แบบก่อน");
    await H.api("/api/hprp/report-assignments/" + encodeURIComponent(t) + "/" + REPORT, {
      method: "PUT",
      body: JSON.stringify({ variant: v, note: $("aNote").value.trim() || null }),
    });
    H.setStatus("กำหนดแม่แบบ " + v + " ให้ " + t + " แล้ว (instance อื่นเห็นภายในเวลา cache ของ TemplateDb)", "ok");
    await Promise.all([check(), loadTable(), loadLog()]);
  }

  async function clearAssignment() {
    const t = tenant();
    if (!t) throw new Error("ใส่รหัส tenant ก่อน");
    const ok = await H.confirmDialog("ยกเลิกการกำหนดแม่แบบ",
      "tenant <b>" + H.esc(t) + "</b> จะกลับไปพิมพ์ตาม <code>pdfLayoutVariant</code> ใน HemoAdmin หรือแบบพื้นฐานตาม profile", "ยกเลิกการกำหนด");
    if (!ok) return;
    await H.api("/api/hprp/report-assignments/" + encodeURIComponent(t) + "/" + REPORT
      + (ok.note ? "?note=" + encodeURIComponent(ok.note) : ""), { method: "DELETE" });
    H.setStatus("ยกเลิกการกำหนดของ " + t + " แล้ว", "ok");
    await Promise.all([check(), loadTable(), loadLog()]);
  }

  function openEditorFor(variant) {
    const tpl = state.templates.find((x) => x.variant === variant);
    window.location.href = H.editorUrl({
      id: REPORT,
      variant: variant,
      scope: tpl && tpl.tenantCode ? "tenant" : "global",
      tenant: tpl && tpl.tenantCode ? tpl.tenantCode : "",
    });
  }

  async function loadTable() {
    const rows = await H.api("/api/hprp/report-assignments");
    const table = $("assignTable");
    if (!rows.length) {
      table.innerHTML = "<tr><td class=\"empty\">ยังไม่มี tenant ที่กำหนดแม่แบบใน Studio</td></tr>";
      return;
    }
    table.innerHTML = "<thead><tr><th>tenant</th><th>แม่แบบที่กำหนด</th><th>สถานะ</th><th>โดย</th><th></th></tr></thead>";
    const body = document.createElement("tbody");
    rows.forEach((r) => {
      const tr = document.createElement("tr");
      tr.innerHTML = "<td>" + H.esc(r.tenantCode) + "</td>"
        + "<td>" + H.esc(r.binding ? r.binding.variant : "") + (r.displayName && r.source === "binding" ? "<div class=\"muted small\">" + H.esc(r.displayName) + "</div>" : "") + "</td>"
        + "<td>" + (r.bindingProblem ? "<span class=\"badge off\">ใช้ไม่ได้</span> <span class=\"small\">" + H.esc(r.bindingProblem) + "</span>" : sourceBadge(r.source)) + "</td>"
        + "<td class=\"small\">" + H.esc(r.binding ? r.binding.createdBy : "") + "<div class=\"muted\">" + H.esc(r.binding ? H.fmtTime(r.binding.createdAt) : "") + "</div></td>"
        + "<td><button type=\"button\">เลือก</button></td>";
      tr.querySelector("button").addEventListener("click", () => {
        $("aTenant").value = r.tenantCode;
        check().catch(err);
      });
      body.appendChild(tr);
    });
    table.appendChild(body);
  }

  async function loadLog() {
    const rows = await H.api("/api/hprp/report-assignments/log?take=30");
    const table = $("assignLog");
    if (!rows.length) {
      table.innerHTML = "<tr><td class=\"empty\">—</td></tr>";
      return;
    }
    table.innerHTML = "<thead><tr><th>เวลา</th><th>tenant</th><th>การกระทำ</th><th>โดย</th><th>หมายเหตุ</th></tr></thead><tbody>"
      + rows.map((r) => "<tr><td class=\"small\">" + H.esc(H.fmtTime(r.createdAt)) + "</td><td>" + H.esc(r.tenantCode) + "</td><td>"
        + (r.variant ? "กำหนด " + H.esc(r.variant) : "ยกเลิกการกำหนด") + "</td><td class=\"small\">" + H.esc(r.createdBy) + "</td><td class=\"small\">" + H.esc(r.note || "") + "</td></tr>").join("")
      + "</tbody>";
  }

  async function load() {
    if (!H.state.me.templateDb) {
      $("assignTable").innerHTML = "<tr><td class=\"empty\">ต้องเปิด Template DB (HemoPdf:TemplateDb:Provider) ก่อน</td></tr>";
      return;
    }
    fillTenants();
    const canWrite = H.canWrite();
    ["btnAssignSave", "btnAssignClear"].forEach((id) => { $(id).disabled = !canWrite; });
    await Promise.all([loadTable(), loadLog(), tenant() ? check() : loadTemplates()]);
  }

  // ---------- save as new template ----------
  function canSaveAsNew(row) {
    return H.state.overviewMode === "db"
      && row.id === REPORT
      && String(row.layoutMode || "").toLowerCase() === "designer";
  }

  function openSaveAsNew(row) {
    const dlg = $("dlgSaveAsNew");
    const form = $("formSaveAsNew");
    form.reset();
    fillTenants();
    const t = (document.getElementById("tenant").value || "").trim().toLowerCase();
    form.elements.tenant.value = t && t !== "local" ? t : "";
    form.elements.displayName.value = "";
    $("sanSource").textContent = "ต้นฉบับ: " + row.displayName + " (" + row.variant + ")";
    form.onsubmit = async (ev) => {
      ev.preventDefault();
      const key = form.elements.key.value.trim().toLowerCase();
      const scope = form.elements.scope.value;
      const tn = form.elements.tenant.value.trim().toLowerCase();
      if ((scope === "tenant" || form.elements.assign.checked) && !tn) {
        H.setStatus("ใส่รหัส tenant ก่อน", "err");
        return;
      }
      try {
        const result = await H.api("/api/hprp/templates/" + REPORT + "/save-as-new", {
          method: "POST",
          body: JSON.stringify({
            key: key,
            displayName: form.elements.displayName.value.trim() || null,
            sourceVariant: row.variant,
            scope: scope,
            tenantCode: scope === "tenant" ? tn : null,
            assignToTenant: form.elements.assign.checked ? tn : null,
          }),
        });
        dlg.close("ok");
        H.setStatus("สร้างแม่แบบ " + result.variant + " แล้ว"
          + (result.assignment ? " และกำหนดให้ " + result.assignment.tenantCode + " แล้ว" : "")
          + (result.warnings && result.warnings.length ? " — " + result.warnings.join(" ") : ""), "ok");
        window.location.href = H.editorUrl({
          id: REPORT,
          variant: result.variant,
          scope: result.scope,
          tenant: result.tenantCode || "",
        });
      } catch (e) {
        H.setStatus("บันทึกเป็นแม่แบบใหม่ไม่สำเร็จ: " + e.message, "err");
      }
    };
    dlg.showModal();
  }

  $("btnAssignCheck").addEventListener("click", () => check().catch(err));
  $("aTenant").addEventListener("change", () => check().catch(err));
  $("aProfile").addEventListener("change", () => tenant() && check().catch(err));
  $("btnAssignSave").addEventListener("click", () => assign().catch(err));
  $("btnAssignClear").addEventListener("click", () => clearAssignment().catch(err));
  $("btnAssignPreview").addEventListener("click", () => {
    const v = $("aTemplate").value;
    if (v) openEditorFor(v);
  });

  window.HprpAssignmentHome = { load, canSaveAsNew, openSaveAsNew };
})();
