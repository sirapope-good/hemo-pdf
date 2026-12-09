# Hemopro Report Package (`.hprp`)

Composition documents for Hemo-PDF. The engine (QuestPDF widgets, `ReportBlock` types, data adapters) stays in C#. `.hprp` files describe **which widgets to use, in what order, with which labels and bindings**.

See also: [PDF-REPORT-SYSTEM.md §6](../.cursor/docs/PDF-REPORT-SYSTEM.md) (maintenance levels) and [§6.1 HPRP flow](../.cursor/docs/PDF-REPORT-SYSTEM.md).

## Package layout

Runtime loads packed files in `packages/` first, then the unpacked folders in `assets/templates/reports/`. **An unpacked folder overrides a packed file with the same id/variant**, so the folder is the single source of truth; `packages/` is a derived artifact.

```
packages/                         # derived packed .hprp (scanned first, overridden by folders)
  clinical-01-hct-epo.hprp
  clinical-03-hemodialysis-record.default.hprp
  clinical-03-hemodialysis-record.rama.hprp
  clinical-03-hemodialysis-record.thaiur.hprp

assets/templates/
  schema/                 # JSON schema
  _shared/                # copy-paste layout reference (not loaded)
  reports/                # unpacked source of truth (wins over packages/)
    clinical-01-hct-epo/
      manifest.json
      layout.json
      labels.th.json
    clinical-03-hemodialysis-record/
      variants/
        default/
        rama/
        thaiur/
```

- `packages/{id}.hprp` → single-package report (ZIP of the JSON files)
- `packages/{id}.{variant}.hprp` → hospital layout of the same report
- `reports/{id}/` is the editable source. Studio **Save** writes it (and regenerates the matching `packages/` file); `POST /api/hprp/pack-from-templates` regenerates all of `packages/`
- Scan of unpacked folders skips `schema`, `_shared`, `tenants`

Changing `layout.json` / labels in the unpacked folder does **not** require a C# rebuild and takes effect on the next load (the store watches file timestamps). Re-pack to keep `packages/` in sync for distribution. Rebuild C# only when adding a widget id or a new `layoutKind`.

**Where Save writes** (`PUT /api/hprp/packages/{id}?variant=`):

| Report shape | Variant | Folder written |
|---|---|---|
| has `variants/` | any | `reports/{id}/variants/{variant}/` |
| single folder | `default` | `reports/{id}/` |
| single folder | other | rejected (400) — move the report to `variants/` first |
| new id | `default` / other | `reports/{id}/` / `reports/{id}/variants/{variant}/` |

Save writes `manifest.json`, `layout.json` and `labels.{lang}.json` (indented, UTF-8), removes `labels.*.json` no longer in the package, leaves other files (e.g. `sample.json`) untouched, then writes `packages/{id}[.variant].hprp`. The response has `outputPath` (folder) and `packagePath` (packed copy). The first Save of a hand-written folder may reformat JSON and add default fields.

**Path resolution:** relative `TemplatesRootPath` / `PackagesRootPath` resolve against the repo root first when `Hemo.Pdf.sln` is found above the working or app directory (`dotnet run`, tests), so Studio never reads the stale copy under `bin/`. In Docker (`/app`, no solution file) the configured absolute paths are used; `docker-compose.yml` mounts `assets/templates` read-write so Save can write it (recreate the container after changing the mount).

Open **HPRP Studio** (Visual Designer) at `http://localhost:5090/` or `http://localhost:5090/hprp-studio/` (Development). Use Bearer `dev` with mock auth. Writes require `HemoPdf:EnableHprpStudioWrite=true`.

## Template DB (server store, HEM-1074 Phase 2)

When `HemoPdf:TemplateDb:Provider` is `Postgres` (docker-compose) or `Sqlite`, edits live in a database owned by Hemo-PDF and the files stay the **seed**:

```
render / Studio GET  →  tenant override (DB)  >  edited default/variant (DB, "global")  >  file seed (reports/ + packages/)
```

Each step is tried for the requested variant, then for `default` (same fallback as the file store). A file variant (e.g. `rama`) therefore still beats an edited `default`, while a tenant override of `rama` beats both. With `Provider=None` (default in appsettings) nothing changes: Save writes the unpacked folder as described above.

**Table `hprp_template_revisions`** (append-only; the highest `revision` per layer is the head that renders):

| column | meaning |
|---|---|
| `id` | identity, used by `GET/POST /api/hprp/revisions/{id}` |
| `template_id`, `variant` | engine id + normalised variant (`default`, `rama`, …) |
| `tenant_code` | `''` = global layer; otherwise the tenant override |
| `revision` | 1..n per (template, variant, tenant); unique |
| `action` | `save` · `revert` (content copied from `source_revision`) · `reset` (layer removed, content null) |
| `content`, `content_sha256` | `{manifest, layout, labels}` JSON |
| `change_summary`, `note` | auto diff (manifest/layout keys, element ids, label keys) + optional `?note=` |
| `created_by`, `created_at` | editor user name (HemoAdmin `ClaimTypes.Name` = username) and UTC time |

Migrations are additive and idempotent (`hprp_schema_migrations`, `IF NOT EXISTS`, Postgres advisory lock) and run at startup (`TemplateDb:AutoMigrate`). File templates are never copied into the DB, so there is no seed step and nothing to lose. Invalid DB content (e.g. newer engine) is skipped with a warning and the next layer renders. Each instance caches DB heads for `TemplateDb:CacheSeconds` (default 15); writes invalidate the writing instance immediately.

**API** (writes and the edit log require the `HprpStudioAdmin` policy — see *Who may write* below):

| Method | Route | Notes |
|---|---|---|
| `PUT` | `/api/hprp/packages/{id}?variant=&scope=global\|tenant&tenant=&note=` | Save → new revision. `scope=tenant` uses `tenant` or the request tenant |
| `GET` | `/api/hprp/packages/{id}?variant=&scope=&tenant=` | scope: (empty) what renders for the tenant · `global` · `tenant` · `file`. Headers `X-Hprp-Layer`, `X-Hprp-Revision`, `X-Hprp-Revision-Id` |
| `GET` | `/api/hprp/revisions?templateId=&variant=&tenant=&scope=&user=&from=&to=&skip=&take=` | Edit log, newest first, `{total, items}` (no content) |
| `GET` | `/api/hprp/revisions/{id}` | One revision + its package |
| `POST` | `/api/hprp/revisions/{id}/revert?note=` | Copies that content into a **new** revision on the same layer |
| `POST` | `/api/hprp/packages/{id}/reset?variant=&scope=&tenant=&note=` | Removes the layer (reset revision) → falls back |

Revision endpoints return `501` when the DB is disabled (as do the Phase 3 overview/enablement/tenant endpoints). Preset/library writes and `pack-from-templates` also require the admin policy (they still write files).

### Who may write (system admin, HEM-1074 Phase 2b)

The "system admin" is a **HemoAdmin platform admin**, not a Hemopro user role. Hemo-PDF accepts two bearer schemes:

| Scheme | Token | Used for |
|---|---|---|
| `Bearer` (default) | Hemopro access token (`HemoPdf:Jwt`, requires `tenant_code`) — or the Development mock | everything; Studio/template **reads** only |
| `HemoAdmin` | HemoAdmin.Api access token (`HemoPdf:HemoAdminJwt`): HS256, `iss = aud = Authentication:Issuer`, claims `ClaimTypes.Name` (username), `ClaimTypes.NameIdentifier` (admin id), `ClaimTypes.Role` (staff role), `Permission`; no tenant claim | `api/hprp/*` and `api/templates` only (other endpoints answer 401) |

`HprpStudioAdmin` = an identity authenticated by the `HemoAdmin` scheme whose role is `PlatformAdmin` or `SuperPlatformAdmin` (the same pair as HemoAdmin's own `backend-admin-platform` policy). Hemopro tokens never qualify, whatever their role. HemoAdmin tokens are cross-tenant, so `X-Tenant-Code` (optional) selects the request tenant; `scope=tenant&tenant=` targets an override explicitly.

Configuration (`HemoPdf:HemoAdminJwt`): `Issuer` (HemoAdmin `Authentication:Issuer`, e.g. `hemo-admin-local`), `Key` (HemoAdmin `Authentication:Key`, min 16 chars — supply via env `HemoPdf__HemoAdminJwt__Key` or a secret, never commit), optional `Audience` (defaults to `Issuer`). **Issuer or Key empty = scheme disabled = nobody can write** (production default). Development ships `Issuer=hemo-admin-local` with an empty key, so real HemoAdmin tokens work locally once the key is set.

Development mock (`UseMockServices=true`, Development only): `Bearer dev` = mock platform admin `mock-user`, `Bearer dev:alice` = platform admin named `alice`, `Bearer dev-viewer` = ordinary user (reads only). A real HemoAdmin JWT is passed through to the `HemoAdmin` scheme, so its username is logged.

### Studio home, new templates and tenant enablement (HEM-1074 Phase 3)

`/hprp-studio/` is now the **Studio home**; the canvas/JSON editor moved to `/hprp-studio/editor.html` (unchanged, plus deep links and an edit-target bar). The home has three tabs (Thai labels): **แม่แบบรายงาน** (every default, variant and Studio-created template with layer, tenant overrides, last revision/editor/time, data source; search + filters; open / tenant override / duplicate / reset / history), **เปิดใช้ตาม tenant** (template × tenant matrix + tenant registry + enablement log) and **ประวัติการแก้ไข** (edit log over `api/hprp/revisions` with template/scope/tenant/user/date filters, view, revert with confirm). Admin-only controls are hidden for read-only users (`GET /api/hprp/me`); the server still enforces `HprpStudioAdmin`. The edit log is admin-only (Phase 2 policy).

Editor deep link: `editor.html?id=&variant=&scope=global|tenant&tenant=`. With the template DB the editor shows which layer it opened (`X-Hprp-Layer`) and saves to the selected target (`scope=global` = all tenants, `scope=tenant` = override for the *Tenant* box). Non-admins get a read-only badge and disabled Save/Pack/Import/library-write buttons.

**New blank template** (`POST /api/hprp/templates/blank`, admin): `{templateId, displayName, paperSize: "A4", orientation: portrait|landscape, language: th|en, headerPreset?, dataSourceTemplateId?}` → a `layoutMode: designer` package saved as revision 1 of the global DB layer: optional library header + title box (`$.title`), a content placeholder box, a footer box and `page-of` in the super-footer. Only A4 (the designer page composer supports A4 portrait/landscape only). Data source:

- *sample only* (default): `dataAdapter: flatten-dto`, no `ui.reportDataPath`, `ui.visibleInMenu: false`. A generic sample payload is stored with the revision. HemoPro **cannot print it with real data** — an unknown id with `flatten-dto` maps to `api/Patients/{patientId}/reports/{id}/report-data`, which Web.Api does not have. A real data source needs a Web.Api endpoint (or a new adapter) — out of scope here.
- *reuse an existing patient-form report* (`GET /api/hprp/templates/data-sources`: reports whose fetch kind is `FormPatientByAdapter`, e.g. 04, 06, 07, 10–15): `ui.reportDataPath` is set to that report's literal Web.Api path and its `sample.json` is copied, so the new template prints the same data.

**Duplicate** (`POST /api/hprp/templates/{id}/duplicate {newTemplateId, displayName?, sourceVariant?}`, admin): designer-mode templates only (other layouts are rendered by id-specific code). Patient-form sources keep their data endpoint via a literal `ui.reportDataPath`; others become sample-only and hidden. New and duplicated templates start **disabled for all tenants**.

**Sample data in the DB**: revision content may carry an extra `sample` object next to `{manifest, layout, labels}`. Saves without a `sample` carry the current one forward; revert restores the sample of that revision. `GET packages/{id}/sample-data`, `GET packages/{id}/samples` and Studio preview fall back to it when there is no `sample.json`. `GET /api/hprp/packages/{id}/schema` returns a field tree derived from the sample (used by the designer only for DB-created templates without an adapter schema).

**Enablement** (migration 2, table `hprp_template_enablement`, append-only: `template_id`, `tenant_code` (`''` = default for every tenant), `enabled`, `note`, `created_by`, `created_at`). Resolution per request: tenant row > default row > **enabled** (no rows = today's behaviour). Disabled → omitted from `api/report-catalog?menuOnly=true` (each catalog item now has `enabled`) and `POST /api/pdf/generate` / `POST /api/report/preview` return **403** (`ReportRequestPipeline`). Studio preview is not blocked so admins can test before enabling. Reads are cached for `CacheSeconds` and fail open (a DB outage never hides reports). `GET /api/hprp/enablement` (matrix), `PUT /api/hprp/enablement/{id}?tenant=` `{enabled, note}` (admin; empty/`default` tenant = all tenants), `GET /api/hprp/enablement/log?templateId=&tenant=`.

**Tenants** (`GET /api/hprp/tenants`): HemoAdmin's master DB owns the authoritative tenant list. The Studio list is the union of the **HemoAdmin master list** (Phase 7, below), `assets/branding/*.json` (except `default`), a manual registry (table `hprp_tenant_registry`, append-only add/remove; `POST /api/hprp/tenants {tenantCode, displayName}`, `DELETE /api/hprp/tenants/{code}`, admin) and tenants that already have overrides or enablement rows.

**HemoAdmin master tenant list (Phase 7).** Set `HemoPdf:HemoAdmin:BaseUrl` (e.g. `HemoPdf__HemoAdmin__BaseUrl=http://localhost:8600`; optional `TenantsPath` = `api/tenants`, `TimeoutSeconds` = 5, `CacheSeconds` = 60). When the Studio caller is a HemoAdmin identity (`HemoAdmin` JWT scheme), `GET /api/hprp/tenants` and `GET /api/hprp/enablement` forward the caller's own Bearer token to HemoAdmin `GET api/tenants`, so HemoAdmin applies its own `Tenants.VIEW` permission and region scope — Hemo-PDF holds no HemoAdmin secret. Master tenants get source `hemoadmin` and their `status` (`active` / `suspended` / `provisioning`; `deleted` is skipped); master display names win over branding/manual names. Results are cached per token for `CacheSeconds`. It fails open: errors/timeouts fall back to the local sources. The response header `X-Hprp-Tenant-Master` is `ok`, `error`, `off` (no BaseUrl) or `no-token` (caller is not a HemoAdmin identity); the Studio home shows it above the tenant chips. Note: with `UseMockServices` the `dev*` tokens count as HemoAdmin identities, so a configured BaseUrl will be called with them and show `error`.

**Tenant report header color (Phase 8).** The tenant's section / column header fill (`style.sectionHeaderBackground` in `assets/branding/{tenant}.json`, used by every Hemo-PDF report and by `headerFill: $branding.sectionHeaderBackground`) is edited in the Studio home (tab *เปิดใช้ตาม tenant* → *สีหัวตาราง / หัวข้อรายงานของ tenant*) instead of HemoAdmin. `GET /api/hprp/branding?tenant=` (read policy) returns `{tenantCode, displayName, ownProfile, style}` (`ownProfile=false` = no branding file yet, `default.json` applies); `PUT /api/hprp/branding/style?tenant=` `{sectionHeaderBackground}` (Studio admin + `EnableHprpStudioWrite`) uses the same validation/merge and the same Studio-admin policy (`HprpStudioAdmin`) as `PUT /api/branding/style` (`#RRGGBB`/`#RRGGBBAA`, empty = clear → layout default) and creates `{tenant}.json` from `default.json`'s header/footer when missing. `tenant=default` is rejected. HemoAdmin no longer edits the color; it shows a link to the Studio. The legacy `PUT /api/branding/style` (request tenant) is now Studio-admin only as well (HemoPro users, and the HemoAdmin BE proxy when it uses a non-admin `HemoPdf:ServiceBearer`, get 403); unlike the Studio endpoint it does not check `EnableHprpStudioWrite`. `GET /api/branding` is unchanged.

**Open Studio from HemoAdmin (Phase 7).** HemoAdmin tenant detail has an **เปิด Report Studio** button (shown when the Hemo-PDF preview is on and `pdfApiUrl` is set). It opens `{pdfApiUrl}/hprp-studio/?tenant={code}#token={HemoAdmin access token}`. The token rides in the URL fragment (not sent to any server or written to access logs); the Studio home stores it as `hprp.token` (same as a pasted token), stores the tenant as `hprp.tenant`, and removes the fragment with `history.replaceState`. The HemoAdmin JWT is accepted on `api/hprp/*` and `api/templates` only.

### Shared library, portable .hprp, seed export and versions (HEM-1074 Phase 4)

**Shared global library** (migration 3: append-only `hprp_library_revisions` + `hprp_library_categories`). Item kinds: `tables` (config-table presets), `headers` (header presets) and `fragments` (element groups — text blocks, footers/signatures and any group of designer elements). Categories are a DB column: built-in `header`, `table`, `text`, `footer`, `group` plus admin-added ones. Each revision row holds `content` (the preset JSON), an optional item-own `sample`, `display_name`, `category`, `status` (`active`/`archived`), `action` (`create|save|revert|archive|restore|import`) and `content_sha256`. The DB overlays the repo seeds (`assets/templates/presets/{kind}/{id}.json`): DB head > file. The first edit of a file seed copies it in as an `import` revision. **Archive** is a soft delete: hidden from editor pickers, still rendered by templates that use it; restore brings it back.

Live vs copied: `tables` (`config-table.presetId`) and `headers` (`header.preset`, alias `thaiur-header-v1` → `clinical-header-thaiur`) are **live references** — editing the library item changes every template that uses it. `fragments` are **copied inline** on insert; each copied element gets `libraryRef: {kind: "fragments", id}` only for usage tracking (saving a fragment strips these stamps). An inline `tablePreset` still wins over `presetId`.

API (`api/hprp/library`, reads = `HprpRead`, writes = `HprpStudioAdmin`, 501 without the template DB): `GET ?kind=&category=&search=&includeArchived=`, `POST` (create blank or with content), `GET|PUT {kind}/{id}`, `POST {kind}/{id}/duplicate|archive|restore`, `GET {kind}/{id}/revisions|usage|sample-data` (`?fallback=none` → 404 when the item has no own sample; otherwise the clinical-01 sample, header `X-Hprp-Sample-Source`), `GET|POST categories`, `DELETE categories/{code}`, `POST import-seeds` (copy every file preset into the DB, skipping existing ones), `GET revisions`, `GET revisions/{id}`, `POST revisions/{id}/revert`. The existing editor routes `PUT|DELETE api/hprp/presets/{tables|headers|fragments}/{id}` now write to the shared library when the DB is on (DELETE = archive); without the DB they still write files.

Studio: home tab **คลังส่วนประกอบ** (list/filter, new item and category, duplicate, item sample JSON, usage, history + revert, archive/restore, seed export, open on canvas via `editor.html?library=kind:id`). The editor's Library pane, save-from-selection and insert use the same store.

**Portable .hprp** (`GET api/hprp/packages/{id}/export?variant=&tenant=&revisionId=&embed=true`): the package carries every referenced library item under `library/index.json` + `library/{kind}/{id}.json` (and the template `sample.json`); `engineVersion` becomes 2 only when something is embedded, so old packages stay valid. Import (`POST api/hprp/packages/import`, multipart `file` + form `options`, `?dryRun=true` returns the plan only, admin): each embedded item is compared with the library (content equality ignores id/displayName/category) and gets a status `new` (added), `same` (library copy used) or `conflict`. Conflict choices: **keep-both** (default — the embedded copy is added as `{id}-imported`, then `-imported-2`…, and the template's `presetId`/`header.preset`/`libraryRef` are renamed to it), **use-library** (ignore the embedded copy) or **overwrite** (save the embedded copy as a new library revision — every template using it changes). Unresolved conflicts → 409 `{error, plan}`; the Studio import dialog shows the plan with one choice per conflict. References that are neither embedded nor in the library → 400 unless `allowMissing`. A new template id from an import starts **disabled for all tenants**.

**Validation**: `POST api/hprp/validate` and pack/import also run `HprpReferenceValidator`: referenced presets must exist (embedded, library or file), widget ids must be valid for the layout mode (dense hemosheet widgets are not allowed in designer mode), bind paths are checked against the sample (warnings), and a `layoutMode` that does not match the layout content is a warning. JSON schemas: `hprp-layout.schema.json` (adds `elements`, `widgets`, designer page keys, `$defs/designerElement|designerBox|libraryRef|absoluteWidget`), `hprp-manifest.schema.json` (`layoutMode`, `engineVersion` ≤ 2, version pattern) and the new `hprp-library.schema.json`. `HprpSchemaCoverageTests` fail when a C# JSON property is missing from the schema.

**Export as seed file** (admin): `GET api/hprp/packages/{id}/seed-export?variant=&revisionId=&includeLibrary=true` and `GET api/hprp/library/{kind}/{id}/seed-export` (or `library/revisions/{id}/seed-export`) return a zip in the repo layout — nothing is written to the repo:

| zip entry | repo path |
|---|---|
| `assets/templates/reports/{id}/manifest.json`, `layout.json`, `labels.*.json`, `sample.json` | report folder (default variant) |
| `assets/templates/reports/{id}/variants/{variant}/…` | variant folder (sample.json stays at the report root) |
| `assets/templates/presets/{kind}/{id}.json` | library seed (only DB items that differ from the repo file) |
| `assets/templates/presets/samples/{kind}/{id}.json` | item-own sample |
| `SEED-README.txt` | not copied — instructions |

Unzip at the hemo-pdf repo root, review `git diff`, then commit. Only global/file layers can be exported (a tenant override is not a repo seed). JSON is written indented with LF and a trailing newline.

**Versions**: every template save/import/revert sets `manifest.version`: no current layer → keep the incoming version (or `1.0.0`); incoming version higher than the current one → keep it (deliberate bump or newer import); otherwise patch bump of the current version. The revision change summary ends with `; version X → Y`, which the revisions API exposes as `version` and the Studio edit log shows in its version column. Exports report it in `X-Hprp-Version`; seed zips are named `seed-{id}-v{version}.zip`.

### Experimental: `layoutMode: absolute`

Spike path (QuestPDF freeform mm) — **does not replace** composition packs.

| | Composition (default) | Absolute (experimental) |
|--|--|--|
| Manifest | omit `layoutMode` or `composition` | `layoutMode: "absolute"` |
| Layout | `body` / `sections` | `widgets[]` with `xMm` `yMm` `wMm` `hMm` |
| Studio | tree + Page canvas (reorder) | Absolute canvas drag/resize in mm |
| PDF | existing composers | `AbsoluteCanvasComposer` (QuestPDF Layers) |
| Sample | clinical-* packs | `experimental-absolute-demo`, `experimental-absolute-clinical-01` |

Composition clinical packs remain the production path. Absolute is for exploring a true page designer; delete the branch / ignore the demo package if the spike is abandoned.

**Dense widgets on absolute canvas (clinical-01 first):** use `type: "dense"` + `widget: "thaiur.header" | "clinical.hct-epo-annual-table" | "clinical.hct-epo-copay"`. Optional `chrome` / `columnPlan` match composition layout nodes. Annual table row height is budgeted from the placed `hMm` box so the same widget scales across layouts. Set `dataAdapter: "clinical-01-hct-epo"` (or place any clinical-01 dense widget) so preview binds real Hct/EPO sample data.

### Designer: `layoutMode: designer` (configurable table)

WYSIWYG path on branch `feat/hprp-table-designer` — **does not replace** composition packs until merge.

| | Composition (default) | Designer |
|--|--|--|
| Manifest | omit `layoutMode` or `composition` | `layoutMode: "designer"` |
| Layout | `body` / `sections` | `elements[]` with `box` mm + `type: config-table` |
| Studio | tree + Page canvas + Preview pane | **3-column**: palette · HTML canvas · inspector (no preview pane) |
| Table | fixed C# widget (`clinical.hct-epo-annual-table`) | preset `hct-epo-annual-v1` + bindings + column overrides |
| PDF | section composers | shared `HprpTableLayoutEngine` → `ConfigurableTableComposer` |
| Sample pack | `clinical-01-hct-epo` | `clinical-01-hct-epo` / `clinical-02-epo-drug` / `clinical-05-progress-note` (+ checklist) |

**Dense on designer canvas (clinical-05):** SOAP keeps `type: "dense"` + `widget: "clinical.soap-table"` (nested S/O/A/P pixels stay in C#). Checklist uses dense `clinical.checklist-patient` / `clinical.checklist-grid` / `clinical.checklist-text-notes` plus box-text title band. Row height for SOAP is budgeted from the placed `hMm` box (~2 session rows).

**Narrative (Word-lite):** `type: "narrative"` with `paragraphs[]` (`text`, `sub`, `align`, `role: title|body|note`) and optional `bindParagraphs` (e.g. `$.bodyParagraphs`). Studio **Insert → Narrative** edits/reorders paragraphs; PDF draws via `ConfigurableNarrativeComposer`. Consent 08/09: dense `contentMode: intro|closing` + narrative body.

**Field row (checkbox / fill-in):** `type: "field-row"` with `segments[]` — `kind: "options"` (always show choices; matching `bind` value gets `[✓]`, empty bind = all unchecked for blank forms) or `kind: "text"` (value or dotted blank line). Studio **Insert → Field row**; chrome `border` / `fontSize` / spacing via place + box height. Used by clinical-10 demographics and clinical-11 admission (multi-page).

**Section frame (outer border):** `type: "group"` with `chrome.border: thin|medium` draws a printable outer rectangle around children even when each child has `border: none`. Studio shows a solid frame when print border is on (dashed blue = layout guide only). Use Inspector **ห่อ selection เป็นกรอบนอก** on contiguous outer-row blocks. Max **24** children per group.

**Preset library:** `assets/templates/presets/tables/{id}.json` — reusable table chrome + columns + row mode (`freedom` | `monthly` | `annual`). Studio API: `GET/PUT /api/hprp/presets/tables/{id}`.

**Adapter schema (field mapper):** `assets/templates/adapters/{dataAdapterId}.schema.json` — `GET /api/hprp/adapters/{dataAdapterId}/schema` drives the Studio “Map field…” picker.

**config-table element:**

```json
{
  "id": "annual",
  "type": "config-table",
  "presetId": "hct-epo-annual-v1",
  "box": { "xMm": 0, "yMm": 29, "wMm": 206, "hMm": 228 },
  "bindings": [
    { "path": "months[].monthLabel", "column": "month", "context": "group-label" },
    { "path": "months[].entries[].hb", "column": "hb", "context": "entry" }
  ],
  "columnOverrides": []
}
```

Studio canvas renders HTML via `table-layout-engine.js` (same rules as C#). **Download PDF** calls `POST /api/hprp/preview` (QuestPDF verify only — no live preview iframe in designer mode).

See also: [HPRP-TABLE-DESIGNER-BRANCH.md](./HPRP-TABLE-DESIGNER-BRANCH.md) for branch-isolated breaking changes.

### Visual Designer (MVP)

Studio is still a **composition editor** (not freeform x/y). The **Page canvas** shows A4 flow cards for `layout.body` **and** `layout.sections` (hemosheet / SOAP / dense clinical). Dense widgets are opaque cards — reorder and edit chrome/labels only; inner pixels stay in C#.

| Surface | Role |
|---------|------|
| **Palette** | Human-readable titles + widget id; groups Clinical widgets / Hemosheet sections / Body blocks |
| **Structure tree** | Page → Labels → nodes; Up/Down/Remove; Place beside (body only) |
| **Page canvas** | Visual A4 sheet; click to select; drag to reorder siblings |
| **Inspector** | Page / Labels / node chrome; dense note when a C# widget is selected |
| **Preview / Download PDF** | Same `POST /api/hprp/preview` QuestPDF bytes (fidelity 100%) |
| **Import / Export .hprp** | Client ZIP (`manifest.json` + `layout.json` + `labels.*.json`); validate via API before apply/download |

Hemosheet **Place beside stays off** — sections remain a vertical stack.

| Studio button | Writes / action |
|---------------|-----------------|
| **Save and pack** | Editor draft → `reports/{id}[/variants/{v}]/` + regenerated `packages/{id}[.variant].hprp` |
| **Pack this from disk** | `assets/templates/reports/{id}/` → that `.hprp`, then reloads the editor |
| **Pack all from disk** | every unpacked report folder → `packages/` |
| **Export .hprp** | Download validated draft ZIP (does not write server disk) |
| **Import .hprp** | Load ZIP into editor after validate; use Save and pack to persist |
| **Download PDF** | Same bytes as the Preview iframe |

#### Manual smoke checklist (Designer)

1. Open a **designer** package (e.g. `clinical-01-hct-epo`, `clinical-05-progress-note`) and a **composition** package (e.g. `clinical-03-hemodialysis-record` / `clinical-04-prescription`).
2. Confirm Page canvas lists the same nodes as the structure tree; reorder → Preview PDF updates.
3. **Download PDF** — file opens and matches the Preview iframe.
4. **Export .hprp** → **Import .hprp** the same file → draft restores; Validate OK.
5. Open **Labels** in Designer, change a string → Preview updates (no JSON mode).
6. Select a dense widget (SOAP / hemosheet section) — inspector shows the C# dense note; Place beside is absent on sections.

Pixels still live in C# (`HctEpoAnnualTableSection`, hemosheet section renderers, `ReportBlock` types). `.hprp` controls **which** widgets run, **order**, **labels**, extra form **blocks**, and catalog `ui` — not QuestPDF drawing code inside a dense widget.

### Labels vs layout (why a new key does not appear)

The **labels** tab is a dictionary of strings. Widgets and `$label` references **look up** keys they already know. Adding a new key does nothing until something in **layout** (or a C# widget) asks for that key.

| What you want | Where to edit | Notes |
|---------------|---------------|--------|
| Rename an existing header (`สปสช` → something else) | **labels** only | Widget already calls `HprpLabels.Get(..., "nhso", …)` |
| Add a new line/block on the page | **layout** `body` + optional **labels** | Use a form `type` (`text`, `key-value-table`, `field-grid`). No new C# widget. |
| Add a **column inside** `clinical.hct-epo-copay` / annual table | C# widget (+ DTO field if it is data) | Dense widgets still own their grid. Labels cannot invent columns. |

Example extra block (after pack, no compile). Duplicate JSON keys in one object are invalid — use one object per `rows[]` item:

```json
{
  "widget": "clinical.hct-epo-copay"
},
{
  "type": "key-value-table",
  "rows": [
    {
      "label": { "$label": "extraNote" },
      "content": "…"
    }
  ]
}
```

Then in labels: `"extraNote": "หมายเหตุเพิ่ม"`. Literal values belong in layout `content` (or `bind`), not only in the labels dictionary.

## manifest.json

| Field | Meaning |
|-------|---------|
| `id` | Canonical template id (`clinical-07-lab`, …) |
| `variant` | Folder key (`default` / `rama` / `thaiur`). Empty for single-package reports |
| `layoutKind` | Existing C# composer: `DefaultForm` \| `ThaiUrForm` \| `UniquePlanner` |
| `layoutProfile` | Tenant setting value (`Default` / `Rama` / `ThaiUr`) for hemosheet dropdown |
| `displayName` | Title used in metadata / report catalog |
| `engineVersion` | Must be `<=` engine current (1) |
| `dataAdapter` | Named C# fetch adapter (see below) |
| `requiresSignature` | Guard for generate |
| `language` | Default label language |
| `ui` | Optional FE menu / picker / parameter metadata (see below) |

### `ui` (FE catalog)

| Field | Meaning |
|-------|---------|
| `entryMode` | `hemosheetList` \| `patient` \| `patientMonth` \| `patientYear` \| `unitDateRound` \| `unitMonth` |
| `menuGroup` | e.g. `clinical`, `standalone` |
| `sortOrder` | Menu sort key |
| `visibleInMenu` | When false, hidden from Reports accordion |
| `role` | `hemosheetLayoutProfile` — HemoAdmin layout dropdown; `hemosheetDesignerVariant` — HemoAdmin designer-variant dropdown (shown only when the PDF engine is chosen) |
| `profileLabel` | Dropdown label (catalog still uses `displayName`) |
| `reportDataPath` | Optional Web.Api path template for convention fetch |
| `parameters[]` | How FE builds preview `parameters` (`source`: `route` / `query` / `constant` / `default`) |

JSON schema: `assets/templates/schema/hprp-manifest.schema.json`

### dataAdapter values

| Id | Used by |
|----|---------|
| `flatten-dto` | Default form reports (04, 06, 07, 10–16) |
| `hemosheet-record` | clinical-03 |
| `clinical-01-hct-epo` | clinical-01 |
| `clinical-02-epo-drug` | clinical-02 |
| `clinical-05-progress-note` | clinical-05 |
| `consent` | clinical-08 / 09 |
| `medicine-preparation-round` | (reserved) |

Forbidden keys anywhere in layout JSON: `script`, `code`, `eval`, `csharp`, `javascript`, `lambda`.

## layout.json

### Form reports (`body`)

Nodes use `type` = existing `ReportBlock`:

| `type` | Purpose |
|--------|---------|
| `text` | Title / subtitle / paragraph (`style`: `title`, `subtitle`, `body`). Optional `chrome.fontSize` overrides the token. |
| `field-grid` | Label/value **grid** (`fields[]`, integer `columns`, per-field `columnSpan`) |
| `key-value-table` | Two-column rows; `appendFlatten: true` adds scalar DTO keys |
| `data-grid` | Tabular data via `bindRows` (JSONPath to array) |
| `patient-info` | Patient header block |
| `signature` | Signature slots from request context |
| `row` | Place child `cells[]` **on the same line**. Cell `width`: `*` / `40%` / `32mm`. Nested `nodes[]` stack inside a cell. |
| `column-stack` | Vertical stack of `nodes[]` (also implied when a cell has more than one node) |

Bind with JSONPath (`$.patient.hn`) or special binds: `$title`, `$subtitle`, `$flatten`.

`when` on a node: JSONPath expression (e.g. `"$.rows.length > 0"`) or omitted (= always show).

### `page`

Optional. **Omitted fields keep the composer C# defaults** (hemosheet 2mm, form `ReportPageLayout` 2/4mm). When set, Studio/PDF use the file.

| Field | Meaning |
|-------|---------|
| `size` | `A4` (default) |
| `marginMm` | Uniform margin (mm) for all sides |
| `margin` | `{ top, right, bottom, left }` — named sides override shorthand |
| `spacingMm` | Gap between stacked body blocks. On **clinical-05**, also the gap under the repeating `thaiur.header` before the SOAP table (0 = flush). |
| `fontSize` | Default body data font for primitive blocks |

Per-node `box.marginMm` / `box.paddingMm`: number, `[v,h]`, `[t,r,b,l]`, or named sides.

### Three meanings of “column”

| Where | What it changes | Studio control |
|-------|-----------------|----------------|
| `field-grid.columns` | How many label/value **cells per grid row** | Integer stepper + `columnSpan` |
| `columnPlan` / hemosheet `columns` | **Table data** columns (HCT/EPO, dialysis headers) | Add/remove/reorder in inspector |
| `row.cells[].width` | Side-by-side **blocks** | Place beside / cell width `*` `40%` `32mm` |

Dense widgets (SOAP, consent intro/signatures, most hemosheet sections) still own inner pixels in C#. Body paragraphs for consent use designer `narrative`. Chrome / recipe knobs only.

Studio is a **constraint / flow editor** with a visual **Page canvas** (`Page → Flow → Row/Cell → Block`), not a free absolute canvas. Do not promise extra SOAP/consent columns in the UI unless the recipe already has `columnPlan`.

### File knobs vs C# rebuild

| Driven by `.hprp` / Studio (pack, no compile) | Needs a C# widget / recipe change |
|-----------------------------------------------|-----------------------------------|
| Page `margin` / `spacingMm` / `fontSize` when the file sets them | Inner pixels of SOAP, HCT/EPO tables, consent intro/signatures (C#) |
| Per-node `box`, `chrome.fontSize`, labels, bind paths | New widget ids, new `layoutKind` |
| `row` / `column-stack` around form blocks and allowed widgets | Hemosheet **section order** as a free grid; Place beside between hemosheet sections |
| `field-grid.columns`, `columnPlan` / dialysis `columns` when the recipe already lists them | Bind fields inside HCT tables outside the C# formula |

**Page margin:** omitted → composer C# default (hemosheet 2mm, forms 2/4mm). Set in the file → used. Forms that already wrote `marginMm: 10` or `8` start applying that value after pack.

**Hemosheet (`sections[]`):** Page inspector still applies. Place beside is **off** — vertical section order stays C#. Do not treat hemosheet as a free layout.

### `chrome` (table appearance)

Optional on form `body` nodes (`data-grid`, `field-grid`, `key-value-table`) and hemosheet `sections[]`. Omitted fields keep engine / tenant branding defaults.

| Field | Meaning |
|-------|---------|
| `headerFill` | `#RRGGBB` or `$branding.sectionHeaderBackground` |
| `border` | `none` / `thin` (default) / `medium` |
| `fontSize` | Data and column-header font size |
| `headerHeightMm` | Column-header bar height (SOAP / dense tables that read it) |
| `headerAlign` | `top` / `middle` (default) / `bottom` — label vertical align in the header bar |
| `headerPaddingMm` | Uniform inset inside the header cell |
| `rowHeightMm` | Min row height (`data-grid`) / body row height (SOAP) |
| `columnWidths` | Relative weights (`*` = 1). Applied only when count matches columns |
| `bandWeights` | SOAP S:O:A:P band weights (clinical-05) |
| `paragraphFrom` / `paragraphCount` | `narrative`: window over the resolved paragraphs (two boxes sharing one `$.bodyParagraphs`) |
| `flowParagraphs` | `narrative`: grow with the text and continue on the next page at paragraph boundaries (box `hMm` = minimum). Used by clinical-08/09 consent |

Examples: `clinical-07-lab` (lab DATE matrix) and `clinical-06-medication` (Med History matrix: Medication / Frequency / Physician + 5 live dates with ✓/X; empty pad rows keep Nurse / second-signer at the bottom; review note as separate `box-text` below the grid; `chrome.rowHeightMm` for compact rows). Pack after editing — runtime reads `packages/*.hprp` first.

### Hemosheet (`sections`)

Uses `sections[]` with C# widget ids. `when` tokens:

| Prefix | Example | Meaning |
|--------|---------|---------|
| `feature:` | `feature:showAvPanel` | `LayoutContext.Features` |
| `profile:` | `profile:ThaiUr` | Hemosheet layout profile |
| `data:` | `data:hasLabData` | Derived from view model |
| `not-` | `not-profile:ThaiUr` | Negation |
| `or:` | `or:a,b` | Any match |

Optional per section: `variant`, `columns`, `columnsWhen`, `fixedLinesFrom`, `chrome`.

Dense Default / Thai UR dialysis tables **read `columns` / `columnsWhen` from this file** when the count matches the C# grid (data columns + Note). Rama still uses `columns` as named mapper keys (`เวลา`, `HR`, …).

JSON schema: `assets/templates/schema/hprp-layout.schema.json`

### Dedicated reports (01, 02, 05, 08, 09)

`layout.json` declares widget ids **and optional form `type` blocks**. Dedicated composers resolve order via shared **`HprpLayoutPlan.ResolveNodes`** + **`HprpWidgetDispatch`** (handler map per report). Extra `text` / `key-value-table` / `field-grid` / `data-grid` nodes render through `HprpBinder.BindGeneric` + `ReportBlockPdfComposer` — no new widget id.

| Report | `.hprp` / data drives today |
|--------|------------------------------|
| **clinical-03** | `layout.sections` → planner (Rama) or dense form (Default/Thai UR). Dense dialysis **headers** come from `columns` / `columnsWhen` + optional `chrome` |
| **clinical-01** | Section order (`header`+`body`) + labels + extra form blocks — pixels of dense widgets stay in C# sections |
| **clinical-02** | Same; `clinical.epo-drug-table` includes meta band (not a separate widget yet) |
| **clinical-05** | `layout.header` → repeating page header; `layout.body` → SOAP + extra form blocks |
| **clinical-08/09** | `layoutMode: designer` — `clinical-header-thaiur` + dense intro/closing (`contentMode`) + Word-lite `narrative` for body paragraphs |
| **clinical-04** | ThaiUr header + doctor-prescription style body (`$.dialysisFields` / med lines) via `Clinical04PrescriptionReportDataService` |
| **clinical-06 / 10–16** | Trusted `report-data` via `ClinicalFormReportDataService` + HPRP `$.fields` / `$.rows` |
| **clinical-07** | Dedicated lab matrix endpoint (unchanged) |

Tenant override can reorder widgets that the allow-list understands (e.g. clinical-01 co-pay above annual table) and insert form blocks without rebuilding the engine.

### Widget reuse (efficiency model)

Three layers — do **not** invent a new plan class per report:

| Layer | What | Reuse |
|-------|------|--------|
| **1. Section drawers** | `ThaiUrReportHeader`, `HctEpoCoPayCriteriaSection`, … | Shared C#; one implementation |
| **2. Widget handlers** | `Dictionary<widgetId, Action<IContainer>>` in each composer | Thin VM→section glue; share drawers across reports (01+02 co-pay) |
| **3. Plan + dispatch** | `HprpLayoutPlan` + `HprpWidgetDispatch` | One loop; allow-list per report |

**Do**

- Add a widget id only when it is a reusable visual primitive (or a clear composition seam).
- Register the same section drawer under different reports’ handlers when the pixels match.
- Keep allow-lists tight so foreign widgets never draw on the wrong form.

**Avoid**

- One mega registry of all reports’ DTO types (erases type safety, hard to DI).
- Per-report `HprpClinical0xLayoutPlan` clones.
- Splitting every internal band into widgets before order actually needs to change (e.g. epo meta stays inside `clinical.epo-drug-table` until a tenant must reorder it).

**Later (max reuse):** map dense widgets → real `ReportBlock`s + `ReportBlockPdfComposer` so Default path can drop dedicated composers entirely — only after block primitives cover pixel parity.

## Widget catalog

Source of truth: `src/Hemo.Pdf.Core/Hprp/HprpWidgetIds.cs`

### ReportBlock types (form `body`)

`field-grid`, `key-value-table`, `data-grid`, `text`, `signature`, `patient-info`

### Clinical widgets (dedicated composers)

| Widget id | Report |
|-----------|--------|
| `thaiur.header` | Shared ThaiUR header chrome |
| `clinical.hct-epo-annual-table` | clinical-01 |
| `clinical.hct-epo-copay` | clinical-01 |
| `clinical.epo-drug-table` | clinical-02 |
| `clinical.soap-table` | clinical-05 |
| `clinical.consent-narrative` | clinical-08 / 09 |

### Hemosheet section widgets (clinical-03)

`hemosheet.sub-header-bar`, `hemosheet.patient`, `hemosheet.session-meta`, `hemosheet.predialysis`, `hemosheet.vascular-access`, `hemosheet.assessment-pre-re`, `hemosheet.assessment-re`, `hemosheet.assessment-post`, `hemosheet.nursing-care-plan`, `hemosheet.assessment-other`, `hemosheet.labs`, `hemosheet.dialysis-records`, `hemosheet.uf-summary`, `hemosheet.nurse-records`, `hemosheet.doctor-records`, `hemosheet.medicine-records`, `hemosheet.progress-notes`, `hemosheet.footer-checklists`, `hemosheet.pre-post-hd-notes`, `hemosheet.post-vitals`, `hemosheet.avf-assessment`, `hemosheet.consent`

### Hemosheet designer variants (clinical-03, Phase 5)

`variants/default-designer` and `variants/thaiur-designer` set `layoutMode: designer` on the Default / Thai UR C# forms. Each C# section is one `dense` element; the designer decides order, omission (`omitWhenEmpty` / `when`), repeating `header` / `footer` bands, and may insert other designer elements (box-text, narrative, …) between sections at their box height. The dialysis table still absorbs the leftover page height with the C# row budget, so the shipped layouts print the same PDF as the C# variants (parity tests: `Clinical03DesignerParityApiTests`).

| Form | Widgets (print order) |
|------|-----------------------|
| Default (`layoutKind: DefaultForm`) | `hemosheet-default.header`, `.top-band`, `.dialysis`, `.vitals`, `.fluid-summary`, `.footer` |
| Thai UR (`layoutKind: ThaiUrForm`) | `hemosheet-thaiur.header`, `.top-band`, `.nursing-plan`, `.dialysis`, `.footer` (fluid summary + bottom block) |
| RAMA (`layoutKind: UniquePlanner`, variant `rama-designer`) | `hemosheet-rama.page-header` (band `header`), `.sub-header-bar`, `.patient`, `.session-meta`, `.predialysis`, `.vascular-access`, `.assessment-pre-re`, `.assessment-post`, `.nursing-care-plan`, `.assessment-other`, `.labs`, `.dialysis-records`, `.uf-summary`, `.nurse-records`, `.doctor-records`, `.medicine-records`, `.progress-notes`, `.footer-checklists`, `.pre-post-hd-notes`, `.post-vitals`, `.avf-assessment`, `.consent`, `.page-footer` (band `footer`) |

**RAMA designer (`rama-designer`, HEM-1074 Rama variant):** the Rama print is the block planner (not a dense C# form), so each `hemosheet-rama.*` widget prints the planner section(s) of the C# `rama` variant with the same `when` rules (`RamaHemosheetDesigner.BaselineSectionsJson`, kept equal to `variants/rama/layout.json` by a test): e.g. `.vascular-access` prints the AV-fistula or perm-cath panel, `.consent` only when `feature:showConsentBlock` and the tenant profile is Rama. Sections stack with the planner block spacing; `.page-header` / `.page-footer` print the report header / footer in the repeating bands; other designer elements sit in the flow at their box height. The `.dialysis-records` element's `columnHeaders` are **column keys** of the Rama mapper (`เวลา`, `BP`, `HR`, `RR`, `BFR`, `VP`, `Substitute total`, `Substitute rate`, `TMP`, `DC`, `NSS`, `UF Rate`, `Total`, `หมายเหตุ`): they pick and order the columns; unknown keys are dropped and HDF sessions insert the two substitute keys after `VP`. The shipped layout prints the same PDF as `rama` (parity tests, ignoring the per-request report code). `designer-measure` does not model Rama sections (404); the Studio canvas shows the boxes at their layout height.

- The `.dialysis` element takes `columnHeaders` (HD list; the two HDF substitute headers are inserted after VP for HDF sessions) and `chrome.headerFill`.
- Box heights of the section widgets are informational (Studio canvas); print height comes from the C# section. `POST /api/hprp/designer-measure` returns the printed section boxes.
- These variants carry `ui.role: hemosheetDesignerVariant` (not `hemosheetLayoutProfile`), so they never appear in the layout-profile dropdown. HemoAdmin lists them via `GET /api/templates?role=hemosheetDesignerVariant` in a separate **Hemosheet PDF template** dropdown that is shown only after the tenant chose the PDF engine (`useHemoPdfPreview`). Default = baseline: production still resolves `layoutProfile` → `default` / `thaiur` / `rama` unless the tenant explicitly opts in (see below). Studio preview (`variant`) and tenant overrides still work as before.

**Tenant opt-in (`pdfLayoutVariant`, Phase 5.1):** report data carries `layoutContext.reportSettings.pdfLayoutVariant` (HemoAdmin setting, stored with the Hemosheet `ReportSetting`). `HemosheetVariantResolver` (Hemo.Pdf.Core) picks the package: the value is trimmed / lower-cased and must be an allowed designer variant (`default-designer`, `thaiur-designer`, `rama-designer`), must belong to the tenant's layout profile (`default-designer` ↔ `Default`, …) and its package must exist for the tenant/template store; otherwise it silently falls back to the baseline variant of the profile. Empty, `default`, unknown or mismatching values therefore render exactly like before. hemo-back validates on save (400 for an unknown value or a variant of another profile) and normalises on read.
- The C# variants (`default`, `thaiur`, `rama`) show a notice in the Studio canvas instead of a fake designer table.
- Report preview (`POST /api/report/preview`) uses PDF mode for every clinical-03 designer variant, including `rama-designer` (the C# `rama` variant keeps the DOM preview).

## Hybrid load

1. `FileHprpTemplateStore` scans `packages/*.hprp` **first** (mtime reload — no compile)
2. Then loads unpacked `assets/templates/reports/` only for ids/variants not already packed
3. Lookup key is `{id}#{variant}` (`variant` from tenant `LayoutProfile`: Default→`default`, Rama→`rama`, ThaiUr→`thaiur`)
4. Invalid / newer engine version → skip that file/folder (never HTTP 500)
5. After Studio pack, `Invalidate()` forces the next request to rescan

Tenant ZIP overlays under `assets/templates/tenants/` are **not** the production path. Add a new hospital layout by committing `reports/{id}/variants/{key}/`, packing to `packages/`, and deploying Hemo-PDF.

Resolve order: packed `.hprp` → unpacked folder → `HprpCatalog.TryGetDefinition` → `ClinicalReportCatalog` fallback.

## API

| Method | Path | Description |
|--------|------|-------------|
| `GET` | `/api/report-catalog?menuOnly=` | FE menu catalog (manifest `ui` + fetch/renderer capability) |
| `GET` | `/api/templates` | Unique report manifests (default variant) |
| `GET` | `/api/templates?role=hemosheetLayoutProfile` | Hemosheet layout dropdown (`variant`, `layoutKind`, `layoutProfile`, `profileLabel`) |
| `GET` | `/api/templates?role=hemosheetDesignerVariant` | Designer variants for the PDF-engine opt-in dropdown (same fields; baseline variants are not listed) |
| `GET` | `/api/templates/{id}?variant=` | Manifest for that variant |
| `POST` / `DELETE` | `/api/templates/{id}` | **410 Gone** — tenant uploads disabled |
| `GET` | `/api/hprp/catalog` | Widget / adapter / entryMode lists for Studio |
| `GET` | `/api/hprp/packages` | Cached packages (packed, overridden by folders) |
| `GET` | `/api/hprp/packages/{id}?variant=` | Full manifest + layout + labels |
| `PUT` | `/api/hprp/packages/{id}` | Validate, write the unpacked folder (source of truth), then `packages/{id}[.variant].hprp` (Studio write flag) |
| `POST` | `/api/hprp/validate` | Dry-run `HprpValidator` |
| `POST` | `/api/hprp/designer-measure` | clinical-03 designer variants: printed section boxes `{ sections: [{ id, widget, band, page, yMm, hMm }] }` (body = preview request; 404 for non-designer variants) |
| `POST` | `/api/hprp/pack-from-templates` | Pack every unpacked report into `packages/` |
| `POST` | `/api/hprp/pack-from-templates/{id}` | Pack one report (all variants) |

Requires `Authorization: Bearer` + `X-Tenant-Code` (mock dev: any bearer + header). Studio UI: `GET /` or `GET /hprp-studio/`.

Config:

- `HemoPdf:TemplatesRootPath` (default `assets/templates`)
- `HemoPdf:PackagesRootPath` (default `packages`)
- `HemoPdf:EnableHprpStudioWrite` (Development `true`; production `false`) — Save writes `TemplatesRootPath/reports/...` and the packed copy

### Adding a new report (after dynamic catalog)

1. **Web.Api:** dedicated `GET api/Patients/{id}/reports/{new-id}/report-data` (if real data is needed)
2. **Hemo-PDF:** `assets/templates/reports/{new-id}/` (manifest with `ui`, layout, labels), then pack via Studio or `POST /api/hprp/pack-from-templates/{id}` into `packages/`. New hemosheet hospital: `reports/clinical-03-hemodialysis-record/variants/{key}/` with an existing `layoutKind`
3. **Frontend:** no code change — menu appears from `GET /api/report-catalog`; HemoAdmin dropdown reads `GET /api/templates?role=hemosheetLayoutProfile`

## Runtime flow (short)

```
GeneratePdfRequest
  → FileHprpTemplateStore (packages/*.hprp, then reports/{id} overrides same id/variant)
  → ReportPipeline (metadata, signature guard from manifest)
  → Renderer factory
      Form (04,06,07,10-16): ClinicalDefaultDataProvider → HprpBinder → ReportBlock[]
      Hemosheet (03):         layoutKind from manifest → DefaultForm / ThaiUrForm / UniquePlanner
                              UniquePlanner: HemosheetLayoutPlanner → HprpHemosheetPlanInterpreter
      Dedicated (01,02,05,08): C# composer + HprpLayoutPlan / HprpLabelResolver from packed file
  → QuestPDF / ReportDocument JSON
```

## What still needs a rebuild

New block/widget type, new `layoutKind` composer, new Web.Api DTO/adapter, engine bugs, new Angular preview primitive.

## HemoAdmin layout profile

HemoAdmin loads dropdown options from `GET /api/tenants/{id}/hprp-templates?role=hemosheetLayoutProfile` (proxy to Hemo-PDF). Tenant save still writes `LayoutProfile` and syncs the dual-stack `.trdp` name. There is no upload UI.
