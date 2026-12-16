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
        dense("hd-top-band", "hemosheet-default.top-band", 67.5),
        *dialysis(),
        vitals(),
        *fluid(),
        dense("hd-footer", "hemosheet-default.footer", 78.2),
    ],
}
def place(elems, x0, y0, direction="column"):
    x, y = x0, y0
    for e in elems:
        e["box"]["xMm"], e["box"]["yMm"] = round(x, 4), round(y, 4)
        if e.get("children"):
            place(e["children"], x, y, e.get("direction", "column"))
        if direction == "row": x += e["box"]["wMm"]
        else: y += e["box"]["hMm"]

place(layout["elements"], 0, 0)
with open(OUT, "w") as f:
    json.dump(layout, f, ensure_ascii=False, indent=2)
    f.write("\n")
print("elements", len(layout["elements"]))
