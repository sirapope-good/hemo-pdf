#!/usr/bin/env python3
"""HEM-1074 (G): generates clinical-03 default-designer layout.json (element-based Default/CICM form).
Widths in mm from the C# DefaultHemosheetForm (content width = QuestPDF A4 595.4pt - 2 x 2 mm margin)."""
import json, sys
OUT = sys.argv[1]
import os
THAIUR = os.path.join(os.path.dirname(OUT), "..", "thaiur-designer", "layout.json")
CW = 205.9                             # content width mm the engine lays the rows out in (C# page content)
PT = 25.4 / 72                         # 1 pt in mm

def box(w, h): return {"xMm": 0, "yMm": 0, "wMm": round(w, 4), "hMm": round(h, 4)}

def seg_text(label=None, bind=None, w=None, flex=None, bold=None, pad=None, empty=None, **kw):
    s = {"kind": "text", "blankLine": False}
    if label is not None: s["label"] = label
    if bind is not None: s["bind"] = bind
    if w is not None: s["widthMm"] = round(w, 4)
    if flex is not None: s["flex"] = flex
    if bold is not None: s["bold"] = bold
    if pad is not None: s["padLeftPt"] = pad
    if empty is not None: s["emptyText"] = empty
    s.update(kw)
    return s

def field_row(id, w, h, segments, border="none", **chrome):
    c = {"border": border, "style": "thaiur", "fontSize": 7.5}
    c.update(chrome)
    return {"id": id, "type": "field-row", "band": "content", "place": "below", "box": box(w, h),
            "chrome": c, "segments": segments}

def spacer(id, w, h):
    return {"id": id, "type": "box-text", "band": "content", "place": "below", "box": box(w, h), "bind": "defaultForm.blank",
            "chrome": {"border": "none", "headerFill": "#FFFFFF", "style": "thaiur"}}

# ───────── header: logo | unit title | patient card (DefaultReportHeader) ─────────
def header():
    title_h = 33.0
    logo_w = 42.0
    rest = CW - logo_w
    title_w = rest * 1.2 / 3.4
    meta_w = rest * 2.2 / 3.4
    meta_rows = [
        ("Name", "defaultForm.header.name", "ID No", "defaultForm.header.idNo"),
        ("HN", "defaultForm.header.hn", "Physician", "defaultForm.header.physician"),
        ("Birth Date", "defaultForm.header.birthDate", "Treatment No.", "defaultForm.header.treatmentNo"),
        ("Allergies", "defaultForm.header.allergies", "Sex", "defaultForm.header.sex"),
        ("Date", "defaultForm.header.date", "Coverage", "defaultForm.header.coverage"),
        ("Age", "defaultForm.header.age", None, None),
    ]
    keys = ["name", "hn", "birth", "allergies", "date", "age"]
    kids = []
    for (l1, b1, l2, b2), k in zip(meta_rows, keys):
        segs = [seg_text(label=l1, w=22, bold=True), seg_text(bind=b1, flex=1)]
        if l2:
            segs += [seg_text(label=l2, w=24, bold=True), seg_text(bind=b2, flex=1)]
        kids.append(field_row("hd-meta-" + k, meta_w - 3 * PT, 5.2, segs, grow=True))
    return {
        "id": "hd-header", "type": "group", "direction": "row", "band": "content", "place": "below",
        "box": box(CW, title_h), "chrome": {"border": "none"},
        "children": [
            {"id": "hd-logo", "type": "box-text", "band": "content", "place": "below", "manualWidth": True,
             "box": box(logo_w, title_h), "bind": "defaultForm.header.logo", "format": "image:36x28", "align": "center",
             "chrome": {"border": "thin", "headerFill": "#FFFFFF", "style": "thaiur"}},
            {"id": "hd-title", "type": "box-text", "band": "content", "place": "below", "manualWidth": True,
             "box": box(title_w, title_h), "bind": "defaultForm.header.title", "text": "Hemodialysis Record", "align": "center",
             "chrome": {"border": "thin", "headerFill": "#FFFFFF", "fontSize": 11}},
            {"id": "hd-meta", "type": "group", "direction": "column", "band": "content", "place": "below", "manualWidth": True,
             "box": box(meta_w, title_h), "chrome": {"border": "thin", "grow": True, "padLeftPt": 1.5, "padRightPt": 1.5, "padTopPt": 1}, "children": kids},
        ],
    }

# ───────── top band: Topic | Assessment | Volume Assessment || Prescription / Anticoagulant / Time Dialysis ─────────
RH = 4.2                                # HemosheetDefaultStyle.RowHeightMm
BAR = 4.5                               # HeaderBarHeightMm
def bar(id, w, text):
    return {"id": id, "type": "box-text", "band": "content", "place": "below", "manualWidth": True, "box": box(w, BAR),
            "text": text, "align": "center",
            "chrome": {"border": "thin", "headerFill": "$branding.sectionHeaderBackground", "style": "thaiur", "fontSize": 7.5}}

def group(id, direction, w, h, children, border="none", **chrome):
    c = {"border": border}
    c.update(chrome)
    return {"id": id, "type": "group", "direction": direction, "band": "content", "place": "below", "manualWidth": True,
            "box": box(w, h), "chrome": c, "children": children}

def opt(value, label=None, match=None):
    o = {"value": value}
    if label is not None: o["label"] = label
    if match is not None: o["match"] = match
    return o

def seg_opts(options, bind=None, w=None, flex=None, pad=0, **kw):
    s = {"kind": "options", "options": options, "padLeftPt": pad}
    if bind is not None: s["bind"] = bind
    if w is not None: s["widthMm"] = round(w, 4)
    if flex is not None: s["flex"] = flex
    s.update(kw)
    return s

TB = "defaultForm.topBand."
def label_value(id, w, label, key, label_mm, h=RH):
    """DefaultHemosheetForm.LabelValue: [labelMm Label] [Value, '-' when empty]."""
    return field_row(id, w, h, [seg_text(label=label, w=label_mm, pad=1), seg_text(bind=TB + key, flex=1, pad=1, empty="-")])

def top_band():
    left_w, right_w = 115.0, CW - 115.0
    topic_w = (left_w - 28) * 1.55 / 2.9
    assess_w = 28.0
    vol_w = (left_w - 28) * 1.35 / 2.9
    body_h = 63.0                       # max(15 topic rows, volume column 60.1)
    topics = ["Pain", "Chest discomfort", "Dyspnea", "Fever", "Headache", "Nausea/Vomit", "Sleep disturbance", "Bleeding",
              "Itching", "Engorged neck vein", "Pale", "Edema", "Poor oral intake", "Psychosocial problem", "Other"]
    topic_rows = [field_row("tb-topic-%d" % i, topic_w, RH, [seg_text(label=t, flex=1, pad=1)]) for i, t in enumerate(topics)]
    # AssessmentYnOnly: [2pt] Y [2pt] box7 [3pt] N [2pt] box7
    yn_rows = [field_row("tb-assess-%d" % i, assess_w, RH,
                         [seg_opts([opt("Y"), opt("N")], bind=TB + "topics.t%d" % i, flex=1, pad=2, checkboxGapPt=2, optionGapPt=3)])
               for i in range(len(topics))]
    def yes_no(id, label, key):
        # DefaultText.YesNo(label, yes, 16, 10, 10): label | YnCell(10mm: [2pt] Y [3pt] box7) x2
        return field_row(id, vol_w, RH, [
            seg_text(label=label, w=16, pad=1),
            seg_opts([opt("Y")], bind=TB + key, w=10, pad=2, checkboxGapPt=3),
            seg_opts([opt("N")], bind=TB + key, flex=1, pad=2, checkboxGapPt=3)])
    vol = [
        label_value("tb-vol-pre-bw", vol_w, "Pre HD BW", "preBw", 20),
        label_value("tb-vol-last-bw", vol_w, "Last BW", "lastBw", 20),
        label_value("tb-vol-dry", vol_w, "Dry Weight", "dryWeight", 20),
        label_value("tb-vol-gain", vol_w, "Weight gain", "weightGain", 20),
        label_value("tb-vol-uf-net", vol_w, "UF Net", "ufNet", 20),
        label_value("tb-vol-meal", vol_w, "Meal/drink", "meal", 20),
        label_value("tb-vol-uf-goal", vol_w, "UF Goal", "ufGoal", 20),
        bar("tb-vol-outcome-bar", vol_w, "Outcome"),
        label_value("tb-vol-post-bw", vol_w, "Post HD BW", "postBw", 20),
        label_value("tb-vol-loss", vol_w, "Weight loss", "weightLoss", 20),
        yes_no("tb-vol-inflammation", "Inflammation", "inflammation"),
        yes_no("tb-vol-thrill", "Thrill", "thrill"),
        # BruitRow: [12mm Bruit] box6.5 [1pt] Cont. [2pt] box6.5 [1pt] Sys.
        field_row("tb-vol-bruit", vol_w, RH, [
            seg_text(label="Bruit", w=12, pad=1),
            seg_opts([opt("Cont.", match=["both"]), opt("Sys.", match=["both"])], bind=TB + "bruit", flex=1,
                     checkboxFirst=True, checkboxSizePt=6.5, checkboxGapPt=1, optionGapPt=2)]),
        # CheckLine: box6.5 [2pt] label
        field_row("tb-vol-high-risk", vol_w, RH, [
            seg_opts([opt("Yes", label="High risk of fall")], bind=TB + "highRisk", flex=1,
                     checkboxFirst=True, checkboxSizePt=6.5, checkboxGapPt=2)]),
    ]
    # Max three group levels: the band is two top-level blocks side by side (left row | right column, place beside).
    # C# draw order: the three header bars, then the Topic / Assessment / Volume columns.
    left = group("hd-top-band", "column", left_w, BAR + body_h, [
        group("tb-left-head", "row", left_w, BAR, [
            bar("tb-topic-bar", topic_w, "Topic"), bar("tb-assess-bar", assess_w, "Assessment"),
            bar("tb-vol-bar", vol_w, "Volume Assessment")]),
        group("tb-left-body", "row", left_w, body_h, [
            group("tb-topics", "column", topic_w, body_h, topic_rows),
            group("tb-assess", "column", assess_w, body_h, yn_rows, border="thin"),
            group("tb-volume", "column", vol_w, body_h, vol, border="thin")]),
    ], border="thin")

    m_w, r_w = 51.0, right_w - 51.0
    def pass_row(id, label):
        return field_row(id, m_w, RH, [seg_text(label=label, w=20, pad=1),
            seg_opts([opt("Pass"), opt("Not Pass")], flex=1, checkboxFirst=True, checkboxSizePt=8, checkboxGapPt=1.5, optionGapPt=3)])
    machine = [
        label_value("tb-rx-machine", m_w, "Machine", "machine", 17),
        label_value("tb-rx-dialyzer", m_w, "Dialyzer", "dialyzer", 17),
        label_value("tb-rx-surface", m_w, "Surface area", "surfaceArea", 17),
        field_row("tb-rx-use-no", m_w, RH, [seg_text(label="Use No.", w=17, pad=1), seg_text(label="New", flex=1, pad=1)]),
        field_row("tb-rx-last-tcv", m_w, RH, [seg_text(label="Last TCV", w=17, pad=1), seg_text(label="-", flex=1, pad=1)]),
        field_row("tb-rx-grade", m_w, RH, [seg_text(label="Grade", w=17, pad=1), seg_text(label="-", flex=1, pad=1)]),
        pass_row("tb-rx-test-leak", "Test Leak"),
        field_row("tb-rx-disinfectant", m_w, RH, [seg_text(label="Disinfectant", w=20, pad=1),
            seg_opts([opt("Peracitic acid")], flex=1, checkboxFirst=True, checkboxSizePt=8, checkboxGapPt=1.5)]),
        pass_row("tb-rx-disinfectant-test", "Disinfectant test"),
        # one clamped line: Thai label + reason
        field_row("tb-rx-reason", m_w, RH, [seg_text(label="\u0e2a\u0e32\u0e40\u0e2b\u0e15\u0e38\u0e01\u0e32\u0e23\u0e17\u0e34\u0e49\u0e07\u0e15\u0e31\u0e27\u0e01\u0e23\u0e2d\u0e07",
                                                bind=TB + "reason", flex=1, pad=1, empty="-")]),
    ]
    def yes_no_row(id, label):
        # YesNoRow: PaddingLeft(1) [18mm Label] box8 [2.5] Yes [6] box8 [2.5] No
        return field_row(id, r_w, RH, [seg_text(label=label, w=18, pad=2),
            seg_opts([opt("Yes"), opt("No")], flex=1, pad=1, checkboxFirst=True, checkboxSizePt=8, checkboxGapPt=2.5, optionGapPt=6)])
    def value_unit(id, label, key, unit):
        return field_row(id, r_w, RH, [seg_text(label=label, w=20, pad=1), seg_text(bind=TB + key, flex=1, pad=1, empty="-"),
                                       seg_text(label=unit, w=12, pad=0, fontSize=5.5)])
    modes = [
        field_row("tb-rx-mode", r_w, RH, [seg_opts([opt("HD"), opt("Online")], bind=TB + "mode", flex=1, checkboxFirst=True,
                                                   checkboxSizePt=8, checkboxGapPt=1.5, optionGapPt=0, optionLabelWidthMm=12)]),
        yes_no_row("tb-rx-na-profile", "Na. Profile"),
        yes_no_row("tb-rx-uf-profile", "UF. Profile"),
        yes_no_row("tb-rx-isolate", "Isolate"),
        value_unit("tb-rx-na", "Na", "na", "mEq/L"),
        value_unit("tb-rx-k", "K+", "k", "mEq/L"),
        value_unit("tb-rx-ca", "Ca2+", "ca", "mEq/L"),
        value_unit("tb-rx-hco3", "HCO3", "hco3", "mEq/L"),
        value_unit("tb-rx-flow", "Dialysis Flow", "flow", "ml/min"),
        value_unit("tb-rx-temp", "Dialysis Temp", "temp", "\u2103"),
    ]
    TRH = 4.8                           # TimeDialysisRowHeightMm
    ac_h = BAR + 3 * TRH + 1.0 + (BAR + 63.0 - (BAR + 42.0 + BAR + 3 * TRH + 1.0))   # AnticoagulantFillMm = 21.0
    ac = [
        bar("tb-ac-bar", m_w, "Anticoagulant"),
        field_row("tb-ac-no-heparin", m_w, RH, [seg_opts([opt("Yes", label="No Heparin")], bind=TB + "noHeparin", flex=1,
                                                         checkboxFirst=True, checkboxSizePt=8, checkboxGapPt=1.5)]),
        field_row("tb-ac-loading", m_w, RH, [seg_text(bind=TB + "loading", flex=1, pad=1, empty="-")]),
        field_row("tb-ac-maintenance", m_w, RH, [seg_text(bind=TB + "maintenance", flex=1, pad=1, empty="-")]),
    ]
    td = [
        bar("tb-td-bar", r_w, "Time Dialysis"),
        label_value("tb-td-start", r_w, "Time start", "timeStart", 14, TRH),
        label_value("tb-td-duration", r_w, "Duration", "duration", 14, TRH),
        label_value("tb-td-off", r_w, "Time off", "timeOff", 14, TRH),
    ]
    right = group("hd-top-band-rx", "column", right_w, BAR + 63.0, [
        bar("tb-rx-bar", right_w, "Hemodialysis Prescription"),
        group("tb-rx-body", "row", right_w, 42.0, [
            group("tb-rx-machine-col", "column", m_w, 42.0, machine),
            group("tb-rx-mode-col", "column", r_w, 42.0, modes, border="thin")]),
        group("tb-ac-row", "row", right_w, round(ac_h, 4), [
            group("tb-ac-col", "column", m_w, round(ac_h, 4), ac),
            group("tb-td-col", "column", r_w, round(ac_h, 4), td, border="thin")]),
    ], border="thin")
    right["place"] = "beside"
    return [left, right]

# ───────── vitals: Pre HD | Post HD (PrePostVitalsRow) ─────────
def vitals():
    segs = [
        seg_text(label="Pre HD", bind="defaultForm.vitals.pre", flex=1, bold=True, pad=2, padRightPt=2, labelSpaces=2),
        seg_text(label="Post HD", bind="defaultForm.vitals.post", flex=1, bold=True, pad=2, padRightPt=2, labelSpaces=2, dividerBefore=True),
    ]
    return field_row("hd-vitals", CW, 6.5, segs, border="thin")

# ───────── fluid summary: the shared FluidBoxes (thaiur.fluid.* = HemosheetDialysisColumns.FluidBoxes) ─────────
def fluid():
    import copy
    src = json.load(open(THAIUR))
    out = []
    for w in src["elements"]:
        if w["id"] in ("el-fluid-hd-wrap", "el-fluid-hdf-wrap"):
            # The row group itself (MinHeight row, C# table cells grow with wrapped values), omitted by HD/HDF.
            e = copy.deepcopy(w["children"][0])
            e["omitWhenEmpty"] = w["omitWhenEmpty"].replace("thaiur.dialysis.", "defaultForm.dialysis.")
            e["chrome"] = dict(e.get("chrome") or {}, grow=True)
            for k in e["children"]:
                k["chrome"] = dict(k["chrome"], grow=True)
                for it in k.get("items") or []:
                    it["bind"] = it["bind"].replace("thaiur.fluid.", "defaultForm.fluid.")
            def ren(x):
                x["id"] = x["id"].replace("el-fluid", "hd-fluid")
                for k in x.get("children") or []:
                    ren(k)
            ren(e)
            out.append(e)
    assert len(out) == 2
    return out

# ───────── dialysis: config-table per mode (positional c0..cN, HD 12 / HDF 14 columns) ─────────
DEFAULT_ROW_MM = 4.2                    # HemosheetDefaultStyle.RowHeightMm
def dialysis():
    import copy
    src = json.load(open(THAIUR))
    out = []
    for e in src["elements"]:
        if e["id"] not in ("el-dialysis-hd", "el-dialysis-hdf"):
            continue
        e = copy.deepcopy(e)
        hdf = e["id"].endswith("hdf")
        e["id"] = "hd-dialysis-hdf" if hdf else "hd-dialysis-hd"
        e["tablePreset"]["id"] = e["id"] + "-inline"
        cols = e["tablePreset"]["columns"]
        cols[0]["title"] = "Time"
        cols[-1]["title"] = "Note"
        e["bindRows"] = e["bindRows"].replace("thaiur.dialysis.", "defaultForm.dialysis.")
        for b in e["bindings"]:
            b["path"] = b["path"].replace("thaiur.dialysis.", "defaultForm.dialysis.")
        e["omitWhenEmpty"] = e["omitWhenEmpty"].replace("thaiur.dialysis.", "defaultForm.dialysis.")
        e["chrome"]["rowHeightMm"] = DEFAULT_ROW_MM
        # C# Default clamps the Note to one line ("…") without a notice (HemosheetDefaultStyle.DialysisNoteMaxLines).
        e["chrome"]["ellipsisByDesign"] = True
        # HemosheetDialysisColumns.HeaderHeightMm(showHdf, Rh)
        e["chrome"]["headerHeightMm"] = round(DEFAULT_ROW_MM + (6.2 if hdf else 3.2), 4)
        e["box"]["hMm"] = round(e["chrome"]["headerHeightMm"] + 8 * DEFAULT_ROW_MM, 4)
        out.append(e)
    assert len(out) == 2
    return out

def dense(id, widget, h, **extra):
    e = {"id": id, "type": "dense", "band": "content", "widget": widget, "place": "below", "box": box(206, h)}
    e.update(extra)
    return e

layout = {
    "page": {"size": "A4", "orientation": "portrait", "marginMm": 2, "spacingMode": "custom", "spacingMm": 0,
             "spacingBelowMm": 0, "spacingBesideMm": 0, "border": "none"},
    "elements": [
        header(),
        *top_band(),
        *dialysis(),
        vitals(),
        *fluid(),
        dense("hd-footer", "hemosheet-default.footer", 78.2),
    ],
}
def place(elems, x0, y0, direction="column"):
    x, y = x0, y0
    prev = None
    for e in elems:
        if e.get("place") == "beside" and prev is not None:
            x, y = prev["box"]["xMm"] + prev["box"]["wMm"], prev["box"]["yMm"]
        e["box"]["xMm"], e["box"]["yMm"] = round(x, 4), round(y, 4)
        if e.get("children"):
            place(e["children"], x, y, e.get("direction", "column"))
        if direction == "row": x += e["box"]["wMm"]
        else:
            if e.get("place") == "beside": x = x0
            y = e["box"]["yMm"] + e["box"]["hMm"] if e.get("place") == "beside" else y + e["box"]["hMm"]
        prev = e

place(layout["elements"], 0, 0)
with open(OUT, "w") as f:
    json.dump(layout, f, ensure_ascii=False, indent=2)
    f.write("\n")
print("elements", len(layout["elements"]))
