/* HPRP Studio home (Phase 4): shared library tab, portable .hprp import/export and seed export.
   Uses the helpers home.js exposes on window.HprpHome. Admin actions are enforced server-side as well. */
(function () {
  "use strict";

  const H = window.HprpHome;
  if (!H) return;
  const $ = (id) => document.getElementById(id);
  const esc = H.esc;

  const KIND_LABEL = { tables: "ตาราง", headers: "หัวรายงาน", fragments: "ส่วนประกอบ" };
  const ACTION_LABEL = {
    create: "สร้าง", save: "บันทึก", revert: "ย้อนกลับ", archive: "เก็บเข้าคลัง", restore: "กู้คืน", import: "นำเข้า",
  };
  const STATUS_LABEL = { new: "ใหม่", same: "เหมือนกัน", conflict: "ขัดกัน" };
  const lib = { items: [], categories: [], sampleFor: null, dupFor: null, plan: null, file: null };

  function fail(err) { H.setStatus(err.message || String(err), "err"); }

  // ---------- downloads (fetch with auth → blob) ----------
  async function download(path, fallbackName) {
    const res = await fetch(path, { headers: H.headers() });
    if (!res.ok) {
      let msg = res.statusText;
      try { const b = await res.json(); msg = b.error || b.title || msg; } catch (_) { /* keep */ }
      throw new Error(msg);
    }
    const blob = await res.blob();
    const cd = res.headers.get("Content-Disposition") || "";
    const m = /filename\*=UTF-8''([^;]+)|filename="?([^";]+)"?/i.exec(cd);
    const name = m ? decodeURIComponent(m[1] || m[2]) : fallbackName;
    const url = URL.createObjectURL(blob);
    const a = document.createElement("a");
    a.href = url;
    a.download = name;
    document.body.appendChild(a);
    a.click();
    a.remove();
    setTimeout(() => URL.revokeObjectURL(url), 2000);
    return { name, res };
  }

  // tenant: export that tenant's override (Phase 4.5 M3); omitted = global layer / file seed.
  async function exportHprp(row, tenant) {
    const qs = new URLSearchParams();
    if (row.variant && row.variant !== "default") qs.set("variant", row.variant);
    if (tenant) qs.set("tenant", tenant);
    const fallback = row.id + (tenant ? "__tenant-" + tenant : "") + ".hprp";
    const { name, res } = await download(`/api/hprp/packages/${encodeURIComponent(row.id)}/export?${qs}`, fallback);
    const embedded = (res.headers.get("X-Hprp-Embedded") || "").split(",").filter(Boolean);
    const missing = (res.headers.get("X-Hprp-Missing") || "").split(",").filter(Boolean);
    const layer = res.headers.get("X-Hprp-Layer") || "";
    const gotTenant = res.headers.get("X-Hprp-Tenant") || "";
    const what = layer === "tenant" ? `override ของ tenant ${gotTenant}` : layer === "global" ? "ค่ากลาง (DB)" : "ไฟล์ต้นฉบับ";
    const noOverride = tenant && layer !== "tenant";
    H.setStatus(`ดาวน์โหลด ${name} แล้ว (${what}) · v${res.headers.get("X-Hprp-Version") || "?"} · engine ${res.headers.get("X-Hprp-Engine-Version") || "?"}`
      + ` · แนบส่วนประกอบ ${embedded.length} รายการ` + (missing.length ? ` · หาไม่พบ: ${missing.join(", ")}` : "")
      + (noOverride ? ` · tenant ${tenant} ไม่มี override — ไฟล์นี้คือ${what}` : ""),
      missing.length || noOverride ? "err" : "ok");
    return { name, layer, tenant: gotTenant };
  }

  async function exportSeed(row) {
    const qs = new URLSearchParams();
    if (row.variant && row.variant !== "default") qs.set("variant", row.variant);
    const { name, res } = await download(`/api/hprp/packages/${encodeURIComponent(row.id)}/seed-export?${qs}`, "seed-" + row.id + ".zip");
    H.setStatus(`ดาวน์โหลด ${name} แล้ว (${res.headers.get("X-Hprp-Seed-Files") || "?"} ไฟล์) — แตก zip ที่ root ของ hemo-pdf แล้วตรวจ diff ก่อน commit (ดู SEED-README.txt)`, "ok");
  }

  // ---------- library list ----------
  async function load() {
    const table = $("libraryTable");
    if (!H.state.me.templateDb) {
      table.innerHTML = `<tr><td class="empty">คลังกลางต้องเปิด Template DB (ตอนนี้ editor ใช้ไฟล์ packages/library/ แทน)</td></tr>`;
      return;
    }
    table.innerHTML = `<tr><td class="empty">กำลังโหลด…</td></tr>`;
    const [items, categories] = await Promise.all([
      H.api("/api/hprp/library?includeArchived=true"),
      H.api("/api/hprp/library/categories"),
    ]);
    lib.items = items || [];
    lib.categories = categories || [];
    fillCategories();
    render();
  }

  function categoryLabel(code) {
    if (!code) return "";
    const c = lib.categories.find((x) => x.code === code);
    return c && c.displayName ? c.displayName : code;
  }

  function fillCategories() {
    const sel = $("libCategory");
    const keep = sel.value;
    sel.innerHTML = `<option value="">ทุกหมวด</option><option value="-">(ไม่มีหมวด)</option>`
      + lib.categories.map((c) => `<option value="${esc(c.code)}">${esc(c.displayName || c.code)} (${esc(c.itemCount || 0)})</option>`).join("");
    sel.value = keep;
    $("libNewCategory").innerHTML = `<option value="">(ไม่มีหมวด)</option>`
      + lib.categories.map((c) => `<option value="${esc(c.code)}">${esc(c.displayName || c.code)}</option>`).join("");
  }

  function matches(item) {
    const q = $("libSearch").value.trim().toLowerCase();
    if (q && !(item.id.toLowerCase().includes(q) || String(item.displayName || "").toLowerCase().includes(q)
      || (item.tags || []).some((t) => String(t).toLowerCase().includes(q)))) return false;
    const kind = $("libKind").value;
    if (kind && item.kind !== kind) return false;
    const cat = $("libCategory").value;
    if (cat === "-" && item.category) return false;
    if (cat && cat !== "-" && item.category !== cat) return false;
    if (!$("libArchived").checked && item.status === "archived") return false;
    return true;
  }

  function render() {
    const table = $("libraryTable");
    const rows = lib.items.filter(matches);
    if (!rows.length) {
      table.innerHTML = `<tr><td class="empty">ไม่พบส่วนประกอบที่ตรงกับตัวกรอง</td></tr>`;
      return;
    }
    const write = H.canWrite();
    table.innerHTML = `<thead><tr><th>ส่วนประกอบ</th><th>ชนิด / หมวด</th><th>สถานะ</th><th>ใช้ในแม่แบบ</th><th>แก้ไขล่าสุด</th><th>การกระทำ</th></tr></thead><tbody></tbody>`;
    const tbody = table.querySelector("tbody");
    rows.forEach((item) => {
      const tr = document.createElement("tr");
      if (item.status === "archived") tr.className = "archived";
      const layer = item.layer === "db"
        ? `<span class="badge layer-global" title="คลังกลาง (DB)">คลังกลาง r${esc(item.revision)}</span>`
        : `<span class="badge layer-file" title="${esc(item.fileSource || "")}">ไฟล์ต้นฉบับ</span>`;
      const status = item.status === "archived" ? `<span class="badge off">เก็บเข้าคลังแล้ว</span>` : "";
      const sample = item.hasSample ? `<span class="badge" title="มีข้อมูลตัวอย่างของตัวเอง">ตัวอย่าง</span>` : "";
      const last = item.lastEditor
        ? `<div>${esc(item.lastEditor)}</div><div class="muted small">${esc(H.fmtTime(item.lastEditedAt))}</div>`
        : `<span class="muted small">—</span>`;
      tr.innerHTML = `<td><div class="t-name">${esc(item.displayName)}</div><div class="t-id">${esc(item.kind)}/${esc(item.id)}</div>`
        + (item.elementCount ? `<div class="muted small">${esc(item.elementCount)} element</div>` : "") + `</td>`
        + `<td><span class="badge kind-${esc(item.kind)}">${esc(KIND_LABEL[item.kind] || item.kind)}</span> `
        + (item.category ? `<span class="badge">${esc(categoryLabel(item.category))}</span>` : "") + `</td>`
        + `<td>${layer} ${status} ${sample}</td>`
        + `<td>${item.usageCount ? `<button type="button" class="link" data-usage>${esc(item.usageCount)} แม่แบบ</button>` : `<span class="muted small">ยังไม่มี</span>`}</td>`
        + `<td>${last}</td><td><div class="actions-cell"></div></td>`;
      const cell = tr.querySelector(".actions-cell");
      const add = (label, handler, opts) => {
        const b = document.createElement("button");
        b.type = "button";
        b.textContent = label;
        if (opts && opts.cls) b.className = opts.cls;
        if (opts && opts.title) b.title = opts.title;
        b.addEventListener("click", () => Promise.resolve(handler()).catch(fail));
        cell.appendChild(b);
      };
      add(write ? "เปิดแก้ไข" : "เปิดดู", () => {
        window.location.href = "/hprp-studio/editor.html?library=" + encodeURIComponent(item.kind + ":" + item.id);
      }, { cls: "primary", title: "เปิดส่วนประกอบนี้บน canvas (ใช้ข้อมูลตัวอย่างของตัวเองถ้ามี)" });
      add("ข้อมูลตัวอย่าง", () => openSample(item), { title: "ดู/แก้ข้อมูลตัวอย่างที่ใช้ preview ส่วนประกอบนี้" });
      if (write) {
        add("ทำสำเนา", () => openDuplicate(item));
        if (item.status === "archived") add("กู้คืน", () => setStatus(item, "restore"));
        else add("เก็บเข้าคลัง", () => setStatus(item, "archive"), { cls: "danger", title: "ซ่อนจากรายการเลือก — แม่แบบที่ใช้อยู่ยังพิมพ์ได้" });
      }
      add("ประวัติ", () => openHistory(item));
      if (write) add("ส่งออกเป็น seed", () => download(`/api/hprp/library/${item.kind}/${encodeURIComponent(item.id)}/seed-export`, `seed-library-${item.id}.zip`)
        .then(({ name }) => H.setStatus(`ดาวน์โหลด ${name} แล้ว → assets/templates/presets/${item.kind}/${item.id}.json`, "ok")),
      { title: "zip ตามโครง assets/templates/presets/… ของ repo" });
      const usage = tr.querySelector("[data-usage]");
      if (usage) usage.addEventListener("click", () => openUsage(item).catch(fail));
      tbody.appendChild(tr);
    });
    H.setStatus(`คลังกลาง: แสดง ${rows.length} จาก ${lib.items.length} รายการ`, "");
  }

  // ---------- actions ----------
  async function setStatus(item, action) {
    const ok = await H.confirmDialog(action === "archive" ? "เก็บเข้าคลัง" : "กู้คืน",
      action === "archive"
        ? `ซ่อน <b>${esc(item.displayName)}</b> จากรายการเลือกใน editor — แม่แบบที่ใช้อยู่ (${esc(item.usageCount || 0)}) ยังพิมพ์ได้ตามเดิม • กู้คืนได้ภายหลัง`
        : `นำ <b>${esc(item.displayName)}</b> กลับมาในรายการเลือก`,
      action === "archive" ? "เก็บเข้าคลัง" : "กู้คืน");
    if (!ok) return;
    const r = await H.api(`/api/hprp/library/${item.kind}/${encodeURIComponent(item.id)}/${action}`, {
      method: "POST", body: JSON.stringify({ note: ok.note || null }),
    });
    await load();
    H.setStatus(`${ACTION_LABEL[action]} ${item.kind}/${item.id} → r${r.revision}`, "ok");
  }

  async function openNew() {
    $("formLibNew").reset();
    fillCategories();
    $("dlgLibNew").showModal();
  }

  async function createNew(form) {
    const data = Object.fromEntries(new FormData(form).entries());
    const r = await H.api("/api/hprp/library", {
      method: "POST",
      body: JSON.stringify({ kind: data.kind, id: data.id.trim(), displayName: data.displayName || null, category: data.category || null }),
    });
    $("dlgLibNew").close();
    H.setStatus(`สร้าง ${r.kind}/${r.id} แล้ว — กำลังเปิดตัวแก้ไข…`, "ok");
    window.location.href = "/hprp-studio/editor.html?library=" + encodeURIComponent(r.kind + ":" + r.id);
  }

  function openDuplicate(item) {
    lib.dupFor = item;
    $("formLibDuplicate").reset();
    $("libDupSource").textContent = `จาก ${item.kind}/${item.id} (${item.displayName})`;
    $("formLibDuplicate").elements.newId.value = item.id + "-copy";
    $("dlgLibDuplicate").showModal();
  }

  async function duplicate(form) {
    const item = lib.dupFor;
    const data = Object.fromEntries(new FormData(form).entries());
    const r = await H.api(`/api/hprp/library/${item.kind}/${encodeURIComponent(item.id)}/duplicate`, {
      method: "POST", body: JSON.stringify({ newId: data.newId.trim(), displayName: data.displayName || null }),
    });
    $("dlgLibDuplicate").close();
    await load();
    H.setStatus(`ทำสำเนาเป็น ${r.kind}/${r.id} แล้ว`, "ok");
  }

  async function addCategory(form) {
    const data = Object.fromEntries(new FormData(form).entries());
    await H.api("/api/hprp/library/categories", { method: "POST", body: JSON.stringify({ code: data.code.trim(), displayName: data.displayName || null }) });
    $("dlgLibCategory").close();
    await load();
    H.setStatus(`เพิ่มหมวด ${data.code} แล้ว`, "ok");
  }

  async function importSeeds() {
    const ok = await H.confirmDialog("นำเข้าจากไฟล์ต้นฉบับ",
      "คัดลอก preset ทั้งหมดใน assets/templates/presets (และ packages/library) เข้าคลังกลาง — รายการที่มีใน DB แล้วจะข้าม • หลังจากนี้แก้ใน Studio จะมีประวัติทุกครั้ง",
      "นำเข้า");
    if (!ok) return;
    const r = await H.api("/api/hprp/library/import-seeds", { method: "POST" });
    await load();
    H.setStatus(`นำเข้า ${r.imported.length} · ข้าม ${r.skipped.length} · ไม่สำเร็จ ${r.failed.length}`, r.failed.length ? "err" : "ok");
  }

  async function openSample(item) {
    lib.sampleFor = item;
    const res = await fetch(`/api/hprp/library/${item.kind}/${encodeURIComponent(item.id)}/sample-data`, { headers: H.headers() });
    const source = res.headers.get("X-Hprp-Sample-Source");
    const text = res.ok ? JSON.stringify(await res.json(), null, 2) : "{}";
    $("libSampleTitle").textContent = `ข้อมูลตัวอย่าง · ${item.kind}/${item.id}`;
    $("libSampleHint").textContent = source === "item"
      ? "ข้อมูลตัวอย่างของส่วนประกอบนี้ (ใช้ตอนเปิดแก้ไข/preview ในคลัง)"
      : "ยังไม่มีข้อมูลตัวอย่างของตัวเอง — แสดงตัวอย่างของ clinical-01 แทน • แก้แล้วบันทึก = ตั้งเป็นตัวอย่างของส่วนประกอบนี้";
    $("libSampleText").value = text;
    $("libSampleText").readOnly = !H.canWrite();
    $("btnLibSampleClear").classList.toggle("hidden", !H.canWrite() || source !== "item");
    $("formLibSample").querySelector("button[type=submit]").classList.toggle("hidden", !H.canWrite());
    $("dlgLibSample").showModal();
  }

  async function saveSample(clear) {
    const item = lib.sampleFor;
    let body;
    if (clear) body = { clearSample: true, note: "sample removed" };
    else {
      let sample;
      try { sample = JSON.parse($("libSampleText").value || "{}"); } catch (e) { throw new Error("JSON ไม่ถูกต้อง: " + e.message); }
      body = { sample, note: "sample data updated" };
    }
    const r = await H.api(`/api/hprp/library/${item.kind}/${encodeURIComponent(item.id)}`, { method: "PUT", body: JSON.stringify(body) });
    $("dlgLibSample").close();
    await load();
    H.setStatus(`บันทึกข้อมูลตัวอย่าง ${item.kind}/${item.id} → r${r.revision}`, "ok");
  }

  async function openUsage(item) {
    const list = await H.api(`/api/hprp/library/${item.kind}/${encodeURIComponent(item.id)}/usage`);
    $("libInfoTitle").textContent = `ใช้ในแม่แบบ · ${item.kind}/${item.id}`;
    $("libInfoBody").innerHTML = (list || []).length
      ? `<table class="grid"><thead><tr><th>แม่แบบ</th><th>ชั้น</th><th>ตำแหน่ง</th></tr></thead><tbody>`
        + list.map((u) => `<tr><td><div class="t-name">${esc(u.displayName)}</div><div class="t-id">${esc(u.templateId)}${u.variant && u.variant !== "default" ? " · " + esc(u.variant) : ""}</div></td>`
          + `<td>${u.tenantCode ? `<span class="badge tenant">${esc(u.tenantCode)}</span>` : u.layer === "file" ? `<span class="badge layer-file">ไฟล์ต้นฉบับ</span>` : `<span class="badge layer-global">ค่ากลาง</span>`}${u.revision ? " r" + esc(u.revision) : ""}</td>`
          + `<td class="small">${esc((u.elementPaths || []).join(", "))}<div class="muted">${esc((u.via || []).join(", "))}</div></td></tr>`).join("")
        + `</tbody></table>`
      : `<p class="muted">ยังไม่มีแม่แบบที่ใช้</p>`;
    $("dlgLibInfo").showModal();
  }

  async function openHistory(item) {
    if (item.layer !== "db") {
      $("libInfoTitle").textContent = `ประวัติ · ${item.kind}/${item.id}`;
      $("libInfoBody").innerHTML = `<p class="muted">ยังเป็นไฟล์ต้นฉบับ (${esc(item.fileSource || "")}) — ประวัติเริ่มเมื่อแก้ไขครั้งแรกในคลังกลาง</p>`;
      $("dlgLibInfo").showModal();
      return;
    }
    const page = await H.api(`/api/hprp/library/${item.kind}/${encodeURIComponent(item.id)}/revisions?take=100`);
    const write = H.canWrite();
    $("libInfoTitle").textContent = `ประวัติ · ${item.kind}/${item.id} (${page.total} revision)`;
    $("libInfoBody").innerHTML = `<table class="grid" id="libHistoryTable"><thead><tr><th>เวลา</th><th>rev</th><th>การกระทำ</th><th>ผู้แก้ไข</th><th>สรุป</th><th>หมายเหตุ</th><th></th></tr></thead><tbody></tbody></table>`;
    const tbody = $("libHistoryTable").querySelector("tbody");
    (page.items || []).forEach((r, index) => {
      const tr = document.createElement("tr");
      tr.innerHTML = `<td>${esc(H.fmtTime(r.createdAt))}</td><td>r${esc(r.revision)}${r.sourceRevision ? ` <span class="muted small">← r${esc(r.sourceRevision)}</span>` : ""}</td>`
        + `<td>${esc(ACTION_LABEL[r.action] || r.action)}</td><td>${esc(r.createdBy)}</td>`
        + `<td class="summary-text small">${esc(r.changeSummary)}</td><td class="small">${esc(r.note || "")}</td><td><div class="actions-cell"></div></td>`;
      const cell = tr.querySelector(".actions-cell");
      const seed = document.createElement("button");
      seed.type = "button";
      seed.textContent = "seed";
      seed.title = "ดาวน์โหลด revision นี้เป็นไฟล์ seed";
      seed.addEventListener("click", () => download(`/api/hprp/library/revisions/${r.revisionId}/seed-export`, "seed.zip").catch(fail));
      if (write) cell.appendChild(seed);
      if (write && index > 0) {
        const rv = document.createElement("button");
        rv.type = "button";
        rv.className = "danger";
        rv.textContent = "ย้อนกลับเป็นเวอร์ชันนี้";
        rv.addEventListener("click", async () => {
          try {
            const res = await H.api(`/api/hprp/library/revisions/${r.revisionId}/revert`, { method: "POST", body: JSON.stringify({ note: null }) });
            $("dlgLibInfo").close();
            await load();
            H.setStatus(`ย้อนกลับ ${item.kind}/${item.id} เป็น r${r.revision} → r${res.revision} (ทุกแม่แบบที่ใช้จะเห็นทันที)`, "ok");
          } catch (err) { fail(err); }
        });
        cell.appendChild(rv);
      }
      tbody.appendChild(tr);
    });
    $("dlgLibInfo").showModal();
  }

  // ---------- .hprp import ----------
  function openImport() {
    $("formImport").reset();
    lib.plan = null;
    $("importPlan").innerHTML = "";
    $("btnImportRun").disabled = true;
    $("dlgImport").showModal();
  }

  function importForm(options) {
    const form = new FormData();
    form.append("file", $("importFile").files[0]);
    if (options) form.append("options", JSON.stringify(options));
    return form;
  }

  async function postImport(dryRun, options) {
    const h = H.headers();
    delete h["Content-Type"];
    const res = await fetch("/api/hprp/packages/import" + (dryRun ? "?dryRun=true" : ""), { method: "POST", headers: h, body: importForm(options) });
    // Errors may be plain text (400 from the handler) or JSON; 413 = over the upload size cap (Phase 4.5 S10).
    const text = await res.text().catch(() => "");
    let body;
    try { body = text ? JSON.parse(text) : {}; } catch (_) { body = { error: text }; }
    if (res.status === 413 && !body.error) body.error = "นำเข้าไม่ได้: ไฟล์ .hprp ใหญ่เกิน 10 MB";
    return { res, body };
  }

  async function checkImport() {
    if (!$("importFile").files.length) throw new Error("เลือกไฟล์ .hprp ก่อน");
    const target = $("importTarget").value.trim();
    const { res, body } = await postImport(true, target ? { targetTemplateId: target } : null);
    if (!res.ok) {
      const msg = body.error || (body.errors || []).join(" ") || res.statusText;
      // Show it inside the dialog too (the status bar is behind the modal).
      $("importPlan").innerHTML = `<div class="save-problem" role="alert">${esc(msg)}</div>`;
      throw new Error(msg);
    }
    lib.plan = body;
    renderPlan(body);
  }

  function renderPlan(plan) {
    const items = plan.items || [];
    const rows = items.map((i) => {
      const key = i.kind + "/" + i.id;
      const choice = i.status === "conflict"
        ? `<select data-resolution="${esc(key)}">
             <option value="keep-both">เก็บทั้งคู่ → ${esc(i.keepBothId)}</option>
             <option value="use-library">ใช้ของในคลัง (r${esc(i.libraryRevision || "ไฟล์")})</option>
             <option value="overwrite">เขียนทับคลัง (กระทบ ${esc(i.usageCount)} แม่แบบ)</option>
           </select>`
        : `<span class="muted">${i.status === "new" ? "เพิ่มเข้าคลัง" : "ใช้ของเดิม"}</span>`;
      return `<tr><td><span class="t-id">${esc(key)}</span><div class="small">${esc(i.displayName || "")}</div></td>`
        + `<td><span class="badge ${i.status === "conflict" ? "warn" : i.status === "new" ? "layer-global" : ""}">${esc(STATUS_LABEL[i.status] || i.status)}</span></td><td>${choice}</td></tr>`;
    }).join("");
    const errs = (plan.errors || []).map((e) => `<li class="err">${esc(e)}</li>`).join("");
    const missing = (plan.missing || []).map((m) => `<li class="err">หาไม่พบ: ${esc(m)}</li>`).join("");
    const warns = (plan.warnings || []).slice(0, 8).map((w) => `<li class="muted">${esc(w)}</li>`).join("")
      + ((plan.warnings || []).length > 8 ? `<li class="muted">… อีก ${(plan.warnings.length - 8)} รายการ</li>` : "");
    $("importPlan").innerHTML = `<p><b>${esc(plan.displayName)}</b> <span class="t-id">${esc(plan.templateId)}${plan.variant !== "default" ? " · " + esc(plan.variant) : ""}</span>`
      + ` · v${esc(plan.version || "?")} · engine ${esc(plan.engineVersion)} · ${esc(plan.layoutMode || "composition")}`
      + (plan.templateExists ? ` · <span class="badge warn">มีแม่แบบนี้แล้ว → บันทึกเป็น revision ใหม่</span>` : ` · <span class="badge layer-global">แม่แบบใหม่ (ปิดใช้ทุก tenant)</span>`)
      + (plan.hasSample ? ` · มีข้อมูลตัวอย่าง` : "") + `</p>`
      + (items.length ? `<table class="grid"><thead><tr><th>ส่วนประกอบที่แนบมา</th><th>เทียบกับคลัง</th><th>เลือก</th></tr></thead><tbody>${rows}</tbody></table>` : `<p class="muted">ไม่มีส่วนประกอบจากคลังแนบมา</p>`)
      + (errs || missing || warns ? `<ul>${errs}${missing}${warns}</ul>` : "");
    $("btnImportRun").disabled = !H.canWrite() || (plan.errors || []).length > 0;
  }

  async function runImport() {
    if (!lib.plan) await checkImport();
    const resolutions = {};
    document.querySelectorAll("#importPlan [data-resolution]").forEach((s) => { resolutions[s.dataset.resolution] = s.value; });
    const target = $("importTarget").value.trim();
    const scope = $("importScope").value;
    const options = {
      targetTemplateId: target || null,
      scope,
      tenantCode: scope === "tenant" ? (document.getElementById("tenant").value.trim() || null) : null,
      resolutions,
      allowMissing: $("importAllowMissing").checked,
    };
    const { res, body } = await postImport(false, options);
    if (res.status === 409 && body.plan) {
      lib.plan = body.plan;
      renderPlan(body.plan);
      throw new Error("ยังมีรายการที่ขัดกัน — เลือกวิธีจัดการแล้วกดนำเข้าอีกครั้ง");
    }
    if (!res.ok) throw new Error(body.error || (body.errors || []).join(" ") || res.statusText);
    $("dlgImport").close();
    const renamed = (body.library || []).filter((a) => a.newId).map((a) => `${a.kind}/${a.id} → ${a.newId}`);
    await H.reloadTemplates();
    H.setStatus(`นำเข้า ${body.templateId} แล้ว → r${body.revision.revision} (v${body.revision.version || "?"})`
      + (body.startsDisabled ? " · ปิดใช้ทุก tenant (เปิดได้ในแท็บ “เปิดใช้ตาม tenant”)" : "")
      + (renamed.length ? " · เก็บทั้งคู่: " + renamed.join(", ") : ""), "ok");
  }

  // ---------- wire ----------
  const on = (id, ev, fn) => { const el = $(id); if (el) el.addEventListener(ev, (e) => Promise.resolve(fn(e)).catch(fail)); };
  ["libSearch", "libKind", "libCategory", "libArchived"].forEach((id) => on(id, "input", render));
  on("btnLibReload", "click", load);
  on("btnLibNew", "click", openNew);
  on("btnLibCategory", "click", () => { $("formLibCategory").reset(); $("dlgLibCategory").showModal(); });
  on("btnLibImportSeeds", "click", importSeeds);
  on("btnImportHprp", "click", openImport);
  on("btnImportCheck", "click", checkImport);
  on("importFile", "change", () => { lib.plan = null; $("btnImportRun").disabled = true; $("importPlan").innerHTML = ""; });
  on("btnLibSampleClear", "click", () => saveSample(true));
  const submit = (formId, fn) => on(formId, "submit", (e) => { e.preventDefault(); return fn(e.target); });
  submit("formLibNew", createNew);
  submit("formLibDuplicate", duplicate);
  submit("formLibCategory", addCategory);
  submit("formLibSample", () => saveSample(false));
  submit("formImport", runImport);

  window.HprpLibraryHome = { load, exportHprp, exportSeed };
})();
