using System.Text.Json;
using System.Text.Json.Nodes;
using Hemo.Pdf.Core.Formatting;
using Hemo.Pdf.Core.Models.Hemosheet;
using Hemo.Pdf.Sections.Hemosheet;

namespace Hemo.Pdf.Sections.ThaiUr;

/// <summary>
/// qe11 Phase 1: exposes the ThaiUR C# form's derived values (ThaiUrData) to designer binds as a
/// <c>thaiur</c> object on the report data, so element-based blocks can print exactly what the
/// dense C# sections print (e.g. <c>thaiur.weights.weightGain</c>, <c>thaiur.symptoms[name=dyspnea].yesNo</c>).
/// Pure data enrichment: the C# forms read the typed view model and are not affected.
/// </summary>
public static class ThaiUrDesignerFields
{
    public const string RootKey = "thaiur";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(allowIntegerValues: true) },
    };

    private static readonly (string Key, string Label, string[] Keys)[] SymptomRows =
    [
        ("pale", "Pale", ["pale"]),
        ("edema", "Edema", ["edema"]),
        ("dyspnea", "Dyspnea", ["dyspnea", "dys"]),
        ("fever", "Fever", ["fever"]),
        ("crep", "Crepitatic", ["crep", "crepitatic", "crepitation"]),
        ("headache", "Headache", ["head", "headache"]),
        ("vomit", "Nausea/Vomitting", ["vomit", "nausea", "vomitting"]),
        ("anorexia", "Anorexia", ["ano", "anorexia", "oral"]),
        ("itching", "Itching", ["itch", "itching"]),
        ("neck", "Engorged neck vein", ["neck", "engorged", "neckvein"]),
        ("anxiety", "Anxiety", ["anxiety", "psycho"]),
        ("sleep", "Sleep disturbance", ["sleep"]),
        ("constipation", "Constipation", ["cons", "constipation"]),
        ("pbleed", "Prolong bleeding", ["pbleed", "bleeding", "prolong"]),
    ];

    private static readonly (string Key, string Label, string[] Pre, string[] Post)[] VascularRows =
    [
        ("thrill", "Thrill", ["thrill", "vas:av:thrill"], ["thrill", "vas:av:thrill", "post:thrill"]),
        ("bruit", "Bruit", ["bruit", "vas:av:bruit"], ["bruit", "vas:av:bruit", "post:bruit"]),
        ("edema", "Edema", ["edema", "vas:edema"], ["edema", "vas:edema"]),
        ("inflammation", "Inflamation", ["inf", "inflame", "inflamation", "vas:inflammation"], ["inf", "inflame", "inflamation", "vas:inflammation"]),
        ("hematoma", "Hematoma", ["hematoma", "hema", "vas:hematoma"], ["hematoma", "hema", "vas:hematoma"]),
        ("stopBleeding", "Stop bleeding", ["sb", "stop bleeding", "stopbleeding", "vas:sb"], ["sb", "stop bleeding", "stopbleeding", "vas:sb"]),
    ];

    private static readonly string[] ComplicationItems =
    [
        "Hypotension", "Hypertension", "Muscle cramp", "Headache", "Nausea / Vomitting", "Fever",
        "Chest pain", "Arrhythmia", "Access problem", "Hypoglycemia", "Dizziness", "No complication",
    ];

    private static readonly string[] TechnicalItems =
    [
        "Blood leak", "Clotted dialyzer", "Clotted blood line", "Machine problem", "No complication",
    ];

    private static readonly string[] NursingItems =
    [
        "Phycho support", "Trenderlenburg position", "Monitor V/S", "Pause UF", "Hypertonic solution",
        "Oxygen therapy", "Decrease Dialysate T.", "Hot compress", "Strength exercise", "Cold compress",
        "Aware aspirate", "Monitor EKG", "Decrease BFR", "Monitor access flow", "Change dialyzer",
        "Change blood line", "Notified doctor", "Post HD nursing care",
    ];

    private static readonly string[] HealthItems =
    [
        "Nutrition", "Vascular Access", "Exercise", "Personal hygine", "Medication", "Fluid control", "KT",
    ];

    /// <summary>Returns <paramref name="data"/> with a <c>thaiur</c> object added (replaced if present).</summary>
    public static JsonElement Enrich(JsonElement data, HemosheetReportViewModel? vm = null)
    {
        if (data.ValueKind != JsonValueKind.Object)
            return data;

        try
        {
            vm ??= JsonSerializer.Deserialize<HemosheetReportViewModel>(data.GetRawText(), JsonOptions)
                   ?? new HemosheetReportViewModel();
            var root = JsonNode.Parse(data.GetRawText()) as JsonObject;
            if (root is null)
                return data;
            root[RootKey] = Build(vm);
            // HEM-1074 (G): Default (CICM) form values for the element-based default-designer.
            root[Hemo.Pdf.Sections.Default.DefaultDesignerFields.RootKey] = Hemo.Pdf.Sections.Default.DefaultDesignerFields.Build(vm);
        root[Hemo.Pdf.Sections.Rama.RamaDesignerFields.RootKey] = Hemo.Pdf.Sections.Rama.RamaDesignerFields.Build(vm);
            return JsonSerializer.SerializeToElement(root);
        }
        catch (JsonException)
        {
            return data;
        }
    }

    /// <summary>Thai descriptions for the bind picker (full path → text); see field lists below.</summary>
    public static IReadOnlyDictionary<string, string> Descriptions => _descriptions.Value;

    private static readonly Lazy<IReadOnlyDictionary<string, string>> _descriptions = new(BuildDescriptions);

    public static JsonObject Build(HemosheetReportViewModel vm)
    {
        var d = vm.Dehydration;
        var pr = vm.DialysisPrescription;
        var pre = vm.PreVital;
        var post = vm.PostVital;

        var weights = new JsonObject
        {
            ["preWeight"] = ThaiUrData.Kg(d.PreWeight),
            ["lastPostWeight"] = ThaiUrData.Kg(d.LastPostWeight),
            ["dryWeight"] = ThaiUrData.Kg(pr.DryWeight),
            ["mealDrink"] = ThaiUrData.Kg(d.FoodIntakeWeight),
            ["weightGain"] = ThaiUrData.WeightGain(vm),
            ["targetUf"] = ThaiUrData.Ml(ThaiUrData.TotalUfMl(vm)),
            ["postWeight"] = ThaiUrData.Kg(d.PostWeight),
            ["weightLoss"] = ThaiUrData.WeightLoss(vm),
            ["idwg"] = ThaiUrData.Idwg(vm),
        };

        var fluidTotalUf = HemosheetDialysisColumns.RecordedTotalUfMl(vm) ?? ThaiUrData.TotalUfMl(vm);
        float? net = fluidTotalUf is null
            ? null
            : fluidTotalUf - (ThaiUrData.NssMl(vm) ?? 0f) - (ThaiUrData.ExtraFluidMl(vm) ?? 0f);
        var fluid = new JsonObject
        {
            ["nss"] = ThaiUrData.Ml(ThaiUrData.NssMl(vm)),
            ["extraFluid"] = ThaiUrData.Ml(ThaiUrData.ExtraFluidMl(vm)),
            ["totalUf"] = ThaiUrData.Ml(fluidTotalUf),
            ["netFluidBalance"] = ThaiUrData.Ml(net),
            // qe11 Phase 2: HDF fluid summary "Total Sub." (legacy Max(SAV) in L).
            ["totalSub"] = HemosheetDialysisColumns.TotalSubstituteText(vm),
        };
        // qe11 Phase 2: "label\nvalue" boxes for the fluid summary row under the dialysis table
        // (box-text items stack newline-separated bind values).
        fluid["boxNss"] = "NSS\n" + ThaiUrData.Ml(ThaiUrData.NssMl(vm));
        fluid["boxGlucose"] = "50% Glucose\n-";
        fluid["boxExtra"] = "Extra-fluid\n" + ThaiUrData.Ml(ThaiUrData.ExtraFluidMl(vm));
        fluid["boxSub"] = "Total Sub.\n" + HemosheetDialysisColumns.TotalSubstituteText(vm);
        fluid["boxReplacement"] = "Total fluid replacment\n-";
        fluid["boxTotalUf"] = "Total UF\n" + ThaiUrData.Ml(fluidTotalUf);
        fluid["boxNet"] = "Net fluid balance\n" + ThaiUrData.Ml(net);

        var symptoms = new JsonArray();
        foreach (var (key, label, keys) in SymptomRows)
        {
            var row = YesNoRow(key, label, ThaiUrData.PreState(vm, keys));
            symptoms.Add(row);
        }

        var vascular = new JsonArray();
        foreach (var (key, label, preKeys, postKeys) in VascularRows)
        {
            var row = YesNoRow(key, label, ThaiUrData.PreState(vm, preKeys));
            var postState = ThaiUrData.PostState(vm, postKeys);
            row["postState"] = StateText(postState);
            row["postYesNo"] = YesNo(postState);
            vascular.Add(row);
        }

        var mode = pr.Mode ?? "";
        var prescription = new JsonObject
        {
            // qe11 Phase 2: deliberate "nothing selected" bind for unchecked option cells.
            ["__none"] = "",
            ["machine"] = vm.Bed,
            ["dialyzer"] = pr.Dialyzer,
            ["surfaceArea"] = pr.DialyzerSurfaceArea is not null ? $"{ThaiUrData.Num(pr.DialyzerSurfaceArea)} m\u00B2" : "-",
            ["isHd"] = string.Equals(mode, "HD", StringComparison.OrdinalIgnoreCase),
            ["isHdf"] = string.Equals(mode, "HDF", StringComparison.OrdinalIgnoreCase) || string.Equals(mode, "OHDF", StringComparison.OrdinalIgnoreCase),
            ["na"] = ThaiUrData.Num(pr.DialysateNa),
            ["k"] = ThaiUrData.Num(pr.DialysateK),
            ["ca"] = ThaiUrData.Num(pr.DialysateCa),
            ["hco3"] = ThaiUrData.Num(pr.DialysateHco3),
            ["dialysateFlow"] = ThaiUrData.Num(pr.DialysateFlowRate),
            ["dialysateTemp"] = ThaiUrData.Num(pr.DialysateTemperature),
            ["discardReason"] = ThaiUrData.OtherText(vm, "reason") ?? "-",
            ["loading"] = ThaiUrData.Ml(pr.InitialAmountMl),
            ["maintenance"] = ThaiUrData.Ml(pr.MaintainAmountMl),
            ["noHeparin"] = vm.IsAcNotUsed,
            ["duration"] = pr.DurationHours is not null ? $"{ThaiUrData.Num(pr.DurationHours)} Hours" : "-",
            ["timeStart"] = ThaiUrData.Time(vm.CycleStartTime),
            ["timeOff"] = ThaiUrData.Time(vm.CycleEndTime),
        };

        var access = new JsonObject
        {
            ["site"] = vm.AvShunt.ShuntSite ?? pr.BloodAccessRoute,
            ["needleA"] = ThaiUrData.Num(vm.AvShunt.ANeedleSize),
            ["needleV"] = ThaiUrData.Num(vm.AvShunt.VNeedleSize),
        };

        var urine = ThaiUrData.PreOrOtherState(vm, "urine");
        var pain = ThaiUrData.PreOrOtherState(vm, "pain");
        var nursingPlan = new JsonArray();
        foreach (var (diagnosis, intervention, outcome) in ThaiUrData.NursingPlanRows(vm))
        {
            nursingPlan.Add(new JsonObject
            {
                ["diagnosis"] = Seg(diagnosis),
                ["intervention"] = Seg(intervention),
                ["outcome"] = Seg(outcome),
            });
        }

        var medicines = new JsonArray();
        foreach (var m in vm.MedicineRecords)
        {
            medicines.Add(new JsonObject
            {
                ["name"] = $"{m.MedicineName} {ThaiUrData.Num(m.Quantity)} {m.Route}".Trim(),
                ["time"] = ThaiUrData.Time(m.Timestamp),
            });
        }

        return new JsonObject
        {
            ["vitals"] = new JsonObject
            {
                ["preBp"] = ThaiUrData.Bp(pre?.Bps, pre?.Bpd),
                ["preMap"] = ThaiUrData.Map(pre?.Bps, pre?.Bpd) ?? "-",
                ["prePr"] = ThaiUrData.Num(pre?.Hr),
                ["preRr"] = ThaiUrData.Num(pre?.Rr),
                ["preBt"] = ThaiUrData.Num(pre?.Temp),
                ["preSat"] = ThaiUrData.Num(pre?.SpO2),
                ["postBp"] = ThaiUrData.Bp(post?.Bps, post?.Bpd),
                ["postPr"] = ThaiUrData.Num(post?.Hr),
                ["postRr"] = ThaiUrData.Num(post?.Rr),
                ["postBt"] = $"{ThaiUrData.Num(post?.Temp)} \u00B0C",
                ["postSat"] = $"{ThaiUrData.Num(post?.SpO2)} %",
                ["urine"] = YesNoRow("urine", "Urine", urine, ThaiUrData.PreOrOtherText(vm, "urine")),
                ["pain"] = YesNoRow("pain", "Pain score", pain, ThaiUrData.PreOrOtherText(vm, "pain")),
            },
            // qe11 Phase 2: deliberate blanks in element layouts (empty text is rejected by validation).
            ["__blank"] = "",
            ["symptoms"] = symptoms,
            ["weights"] = weights,
            ["vascular"] = vascular,
            ["access"] = access,
            ["prescription"] = prescription,
            ["fluid"] = fluid,
            ["postAssessment"] = new JsonObject
            {
                ["complication"] = Checks(vm, ComplicationItems),
                ["technical"] = Checks(vm, TechnicalItems),
                ["nursing"] = Checks(vm, NursingItems),
                ["health"] = Checks(vm, HealthItems),
            },
            ["dialysis"] = BuildDialysis(vm),
            ["nursingPlan"] = nursingPlan,
            ["medicines"] = medicines,
            ["footer"] = BuildFooter(vm),
            // Not Thai-segmented: the C# form prints ThaiUrData.Allergies as one run, and the segment
            // break characters showed up as extra glyphs in the page text (parity).
            ["allergies"] = ThaiUrData.Allergies(vm),
            ["date"] = ThaiUrData.Date(vm.CycleStartTime),
        };
    }

    /// <summary>
    /// qe11 Phase 2: footer band values for element layouts — post vitals, AVF/AVG post checks,
    /// signatures, labs, medicines (padded to the printed line count) and nurse-note slots.
    /// Mirrors ThaiUrHemosheetFooter.
    /// </summary>
    private static JsonObject BuildFooter(HemosheetReportViewModel vm)
    {
        var p = vm.PostVital;
        string Post(params string[] keys)
        {
            var st = ThaiUrData.PostState(vm, keys);
            return st == true ? "Yes" : "No";
        }

        var doctor = vm.DoctorName ?? vm.Patient.DoctorName;
        var meds = new JsonArray();
        var lines = Math.Max(vm.LayoutContext.ReportSettings.FixedLines.Medicine, vm.MedicineRecords.Count);
        if (lines <= 0) lines = 2;
        for (var i = 0; i < lines; i++)
        {
            var m = i < vm.MedicineRecords.Count ? vm.MedicineRecords[i] : null;
            meds.Add(new JsonObject
            {
                ["name"] = m is null ? "" : $"{m.MedicineName} {ThaiUrData.Num(m.Quantity)} {m.Route}".Trim(),
                ["time"] = ThaiUrData.Time(m?.Timestamp),
            });
        }

        var notes = new JsonArray();
        var records = vm.NurseRecords;
        var slots = Math.Clamp(Math.Max(2, records.Count), 2, 4);
        for (var i = 0; i < slots; i++)
        {
            var label = i == 0 ? "Pre HD" : i == slots - 1 ? "Post HD" : "";
            string? content = i < records.Count ? records[i].Content : null;
            if (i == slots - 1 && records.Count < 2)
                content ??= vm.DoctorRecords.FirstOrDefault()?.Content;
            var body = string.IsNullOrWhiteSpace(content) ? "" : content.Trim();
            if (!string.IsNullOrEmpty(label) && body.StartsWith(label, StringComparison.OrdinalIgnoreCase))
                body = body[label.Length..].TrimStart(' ', '-', ':');
            var display = string.IsNullOrEmpty(body)
                ? (string.IsNullOrEmpty(label) ? "-" : label)
                : string.IsNullOrEmpty(label) ? body : $"{label} {body}";
            var author = i < records.Count ? records[i].CreatorName : null;
            var sigKey = i == 0 ? "pre_hd" : i == slots - 1 ? "post_hd" : null;
            string? slotSig = null;
            if (sigKey is not null)
            {
                foreach (var pair in vm.SignatureNames)
                    if (string.Equals(pair.Key, sigKey, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(pair.Value))
                        slotSig = pair.Value.Trim();
            }

            var signer = !string.IsNullOrWhiteSpace(author) ? author : slotSig ?? "";
            notes.Add(new JsonObject { ["text"] = display, ["signer"] = signer ?? "" });
        }

        static string OrDash(string? v) => string.IsNullOrWhiteSpace(v) ? "-" : v!;

        return new JsonObject
        {
            ["postBp"] = ThaiUrData.Bp(p?.Bps, p?.Bpd),
            ["postPr"] = ThaiUrData.Num(p?.Hr),
            ["postRr"] = ThaiUrData.Num(p?.Rr),
            ["postBt"] = $"{ThaiUrData.Num(p?.Temp)} \u00B0C",
            ["postSat"] = $"{ThaiUrData.Num(p?.SpO2)} %",
            ["thrill"] = Post("thrill", "vas:av:thrill", "post:thrill"),
            ["bruit"] = Post("bruit", "vas:av:bruit", "post:bruit"),
            ["hematoma"] = Post("hematoma", "hema", "vas:hematoma"),
            ["stopBleeding"] = Post("sb", "stop bleeding", "stopbleeding", "vas:sb"),
            ["nephrologist"] = OrDash(doctor),
            ["dialysisNurse"] = OrDash(vm.NursesInShiftNonPn),
            ["dialysisNa"] = OrDash(vm.NursesInShift),
            ["hct"] = $"Hct: {vm.Labs.Hct ?? "-"}",
            ["hb"] = $"Hb: {vm.Labs.Hb ?? "-"}",
            ["medicines"] = meds,
            ["notes"] = notes,
            ["noteCount"] = slots,
            // qe11 Phase 2: element layouts carry note rows 3 / 4 with omitWhenEmpty on these flags.
            ["note3"] = slots >= 3,
            ["note4"] = slots >= 4,
        };
    }

    /// <summary>
    /// qe11 Phase 2: dialysis monitoring rows formatted like the C# table (HH:mm, BP "sys/dia", UFR /
    /// Total UF in ml, "-" blank), with HD and HDF (Substitute columns) projections.
    /// </summary>
    private static JsonObject BuildDialysis(HemosheetReportViewModel vm)
    {
        var showHdf = Hemo.Pdf.Sections.Hemosheet.HemosheetDialysisColumns.ShowHdf(vm);
        var rows = new JsonArray();
        var hd = new JsonArray();
        var hdf = new JsonArray();
        foreach (var rec in vm.DialysisRecords)
        {
            var hdVals = Hemo.Pdf.Sections.Hemosheet.HemosheetDialysisColumns.CellValues(rec, false);
            var hdfVals = Hemo.Pdf.Sections.Hemosheet.HemosheetDialysisColumns.CellValues(rec, true);
            var named = NamedFields(rec, hdVals, hdfVals);
            rows.Add(named);
            hd.Add(ObjOf(hdVals, rec, named));
            hdf.Add(ObjOf(hdfVals, rec, named));
        }

        return new JsonObject
        {
            ["showHdf"] = showHdf,
            ["showHd"] = !showHdf,
            ["rows"] = rows,
            ["hdRows"] = hd,
            ["hdfRows"] = hdf,
        };

        static JsonObject NamedFields(HemosheetDialysisRecordViewModel rec, string[] hdVals, string[] hdfVals) => new()
        {
            ["time"] = hdVals[0],
            ["bp"] = hdVals[1],
            ["map"] = hdVals[2],
            ["pulse"] = hdVals[3],
            ["hr"] = hdVals[3],
            ["ebfr"] = hdVals[4],
            ["bfr"] = hdVals[4],
            ["ap"] = hdVals[5],
            ["vp"] = hdVals[6],
            ["subTotal"] = hdfVals[7],
            ["subRate"] = hdfVals[8],
            ["tmp"] = hdVals[7],
            ["cond"] = hdVals[8],
            ["dc"] = hdVals[8],
            ["ufr"] = hdVals[9],
            ["ufRate"] = hdVals[9],
            ["totalUf"] = hdVals[10],
            ["ufTotal"] = hdVals[10],
            ["rr"] = rec.Rr is null ? "" : ThaiUrData.Num(rec.Rr),
            ["nss"] = rec.Nss is null ? "" : ThaiUrData.Num(rec.Nss),
            ["note"] = rec.Note ?? "",
            ["timestamp"] = rec.Timestamp?.ToString("yyyy-MM-dd'T'HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture),
        };

        static JsonObject ObjOf(string[] vals, HemosheetDialysisRecordViewModel rec, JsonObject named)
        {
            var o = new JsonObject();
            for (var i = 0; i < vals.Length; i++)
                o[$"c{i}"] = vals[i];
            o[$"c{vals.Length}"] = rec.Note ?? "";
            foreach (var kv in named)
                o[kv.Key] = kv.Value?.DeepClone();
            return o;
        }
    }

    private static JsonObject YesNoRow(string key, string label, bool? state, string? text = null)
    {
        var row = new JsonObject
        {
            ["name"] = key,
            ["label"] = label,
            ["state"] = StateText(state),
            ["yesNo"] = YesNo(state),
            ["yes"] = state == true,
            ["no"] = state == false,
        };
        if (text is not null || key is "urine" or "pain")
            row["text"] = text ?? "";
        return row;
    }

    private static JsonArray Checks(HemosheetReportViewModel vm, string[] labels)
    {
        var list = new JsonArray();
        foreach (var label in labels)
        {
            var on = ThaiUrData.Checked(vm, label);
            list.Add(new JsonObject
            {
                ["name"] = Key(label),
                ["label"] = label,
                ["checked"] = on,
                ["yesNo"] = on ? "Yes" : "No",
            });
        }

        return list;
    }

    private static string Key(string label) =>
        new string(label.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();

    private static string StateText(bool? state) => state switch { true => "yes", false => "no", null => "" };

    private static string YesNo(bool? state) => state switch { true => "Yes", false => "No", null => "" };

    private static string Seg(string? text)
    {
        if (string.IsNullOrEmpty(text) || !ThaiLineBreaks.IsAvailable)
            return text ?? "";
        return ThaiLineBreaks.Segment(text);
    }

    private static IReadOnlyDictionary<string, string> BuildDescriptions()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["thaiur"] = "ค่าที่คำนวณสำหรับฟอร์ม Thai UR (เหมือนส่วน C# ของฟอร์ม)",
            ["thaiur.vitals"] = "สัญญาณชีพก่อน/หลังฟอก (รูปแบบเดียวกับฟอร์ม Thai UR)",
            ["thaiur.vitals.preBp"] = "ความดันก่อนฟอก BP (sys/dia)",
            ["thaiur.vitals.preMap"] = "MAP ก่อนฟอก",
            ["thaiur.vitals.prePr"] = "ชีพจรก่อนฟอก (PR)",
            ["thaiur.vitals.preRr"] = "อัตราหายใจก่อนฟอก (RR)",
            ["thaiur.vitals.preBt"] = "อุณหภูมิก่อนฟอก (BT)",
            ["thaiur.vitals.preSat"] = "ค่าออกซิเจนปลายนิ้วก่อนฟอก (Sat)",
            ["thaiur.vitals.postBp"] = "ความดันหลังฟอก BP (sys/dia)",
            ["thaiur.vitals.postPr"] = "ชีพจรหลังฟอก (PR)",
            ["thaiur.vitals.postRr"] = "อัตราหายใจหลังฟอก (RR)",
            ["thaiur.vitals.postBt"] = "อุณหภูมิหลังฟอก (BT) พร้อมหน่วย",
            ["thaiur.vitals.postSat"] = "ค่าออกซิเจนปลายนิ้วหลังฟอก (Sat) พร้อมหน่วย",
            ["thaiur.vitals.urine"] = "ปัสสาวะ (Urine) ก่อนฟอก",
            ["thaiur.vitals.pain"] = "คะแนนความปวด (Pain score) ก่อนฟอก",
            ["thaiur.symptoms"] = "อาการก่อนฟอก 14 รายการ — เลือกด้วย [name=...] เช่น thaiur.symptoms[name=dyspnea].yesNo",
            ["thaiur.weights"] = "น้ำหนักและสารน้ำ (รูปแบบเดียวกับฟอร์ม Thai UR)",
            ["thaiur.weights.preWeight"] = "น้ำหนักก่อนฟอก (Pre BW)",
            ["thaiur.weights.lastPostWeight"] = "น้ำหนักหลังฟอกครั้งก่อน (Last BW)",
            ["thaiur.weights.dryWeight"] = "น้ำหนักแห้ง (Dry weight)",
            ["thaiur.weights.mealDrink"] = "อาหาร/น้ำระหว่างฟอก (Meal/Drink)",
            ["thaiur.weights.weightGain"] = "น้ำหนักที่เพิ่มขึ้นเทียบน้ำหนักแห้ง (Weight gain (DW))",
            ["thaiur.weights.targetUf"] = "ปริมาณน้ำที่ตั้งเป้าดึงออก (Target UF)",
            ["thaiur.weights.postWeight"] = "น้ำหนักหลังฟอก (Post BW)",
            ["thaiur.weights.weightLoss"] = "น้ำหนักที่ลดลง (Weight loss)",
            ["thaiur.weights.idwg"] = "น้ำหนักที่เพิ่มขึ้นระหว่างการฟอก (IDWG)",
            ["thaiur.vascular"] = "เส้นเลือดสำหรับฟอก — สภาพก่อน/หลังฟอก (Thrill, Bruit, Edema, Inflamation ...)",
            ["thaiur.access"] = "ตำแหน่งเส้นเลือดและขนาดเข็ม",
            ["thaiur.access.site"] = "ตำแหน่งเส้นเลือด (Shunt site)",
            ["thaiur.access.needleA"] = "ขนาดเข็ม A",
            ["thaiur.access.needleV"] = "ขนาดเข็ม V",
            ["thaiur.prescription"] = "คำสั่งการฟอก / ยาต้านการแข็งตัว / เวลาฟอก (รูปแบบเดียวกับฟอร์ม)",
            ["thaiur.prescription.machine"] = "เครื่องฟอก (เตียง)",
            ["thaiur.prescription.dialyzer"] = "ตัวกรอง (Dialyzer)",
            ["thaiur.prescription.surfaceArea"] = "พื้นที่ผิวตัวกรอง (Surface area)",
            ["thaiur.prescription.isHd"] = "โหมด HD",
            ["thaiur.prescription.isHdf"] = "โหมด HDF / Online",
            ["thaiur.prescription.na"] = "โซเดียมในน้ำยาฟอก (Na)",
            ["thaiur.prescription.k"] = "โพแทสเซียมในน้ำยาฟอก (K+)",
            ["thaiur.prescription.ca"] = "แคลเซียมในน้ำยาฟอก (Ca2+)",
            ["thaiur.prescription.hco3"] = "ไบคาร์บอเนตในน้ำยาฟอก (HCO3)",
            ["thaiur.prescription.dialysateFlow"] = "อัตราการไหลของน้ำยาฟอก",
            ["thaiur.prescription.dialysateTemp"] = "อุณหภูมิน้ำยาฟอก",
            ["thaiur.prescription.discardReason"] = "สาเหตุการทิ้งตัวกรอง",
            ["thaiur.prescription.loading"] = "ยาต้านการแข็งตัว ขนาดเริ่มต้น (Loading)",
            ["thaiur.prescription.maintenance"] = "ยาต้านการแข็งตัว ขนาดต่อเนื่อง (Maintenance)",
            ["thaiur.prescription.noHeparin"] = "ไม่ใช้เฮปาริน (No Heparin)",
            ["thaiur.prescription.duration"] = "ระยะเวลาฟอก (Duration)",
            ["thaiur.prescription.timeStart"] = "เวลาเริ่มฟอก (Time start)",
            ["thaiur.prescription.timeOff"] = "เวลาสิ้นสุดฟอก (Time off)",
            ["thaiur.fluid"] = "สรุปสารน้ำใต้ตารางฟอก",
            ["thaiur.fluid.nss"] = "NSS",
            ["thaiur.fluid.extraFluid"] = "สารน้ำเพิ่มเติม (Extra-fluid)",
            ["thaiur.fluid.totalUf"] = "ปริมาณน้ำที่ดึงออกทั้งหมด (Total UF)",
            ["thaiur.fluid.netFluidBalance"] = "สมดุลสารน้ำสุทธิ (Net fluid balance)",
            ["thaiur.postAssessment"] = "การประเมินหลังฟอก (ช่องติ๊กท้ายฟอร์ม)",
            ["thaiur.postAssessment.complication"] = "ภาวะแทรกซ้อนระหว่างฟอก",
            ["thaiur.postAssessment.technical"] = "ปัญหาทางเทคนิค",
            ["thaiur.postAssessment.nursing"] = "การพยาบาลเมื่อมีภาวะแทรกซ้อน",
            ["thaiur.postAssessment.health"] = "การให้ความรู้สุขภาพ (Health education)",
            ["thaiur.nursingPlan"] = "แผนการพยาบาล (Nursing Diagnosis / Intervention / Outcomes) แยกบรรทัดตามฟอร์ม",
            ["thaiur.nursingPlan.diagnosis"] = "ข้อวินิจฉัยการพยาบาล (Focus)",
            ["thaiur.nursingPlan.intervention"] = "กิจกรรมการพยาบาล (I)",
            ["thaiur.nursingPlan.outcome"] = "ผลลัพธ์ (E)",
            ["thaiur.medicines"] = "รายการยาที่ให้ระหว่างฟอก (ชื่อ ขนาด ทางให้) พร้อมเวลา",
            ["thaiur.medicines.name"] = "ชื่อยา ขนาด ทางให้",
            ["thaiur.medicines.time"] = "เวลาที่ให้ยา",
            ["thaiur.allergies"] = "ประวัติแพ้ยา (ไม่มี = \"ไม่มีแพ้ยา\")",
            ["thaiur.date"] = "วันที่ฟอก (dd/MM/yyyy)",
            ["state"] = "สถานะ: yes / no / ว่าง (ไม่มีข้อมูล)",
            ["yesNo"] = "สถานะสำหรับช่องติ๊ก: Yes / No / ว่าง",
            ["yes"] = "ติ๊ก Yes",
            ["no"] = "ติ๊ก No",
        };
        foreach (var (key, text) in Hemo.Pdf.Sections.Default.DefaultDesignerFields.Descriptions())
            map[key] = text;
        foreach (var (key, text) in Hemo.Pdf.Sections.Rama.RamaDesignerFields.Descriptions())
            map[key] = text;
        return map;
    }
}
