using System.Globalization;
using System.Text.Json.Nodes;
using Hemo.Pdf.Core.Models.Hemosheet;
using Hemo.Pdf.Sections.Hemosheet;
using Hemo.Pdf.Sections.ThaiUr;

namespace Hemo.Pdf.Sections.Default;

/// <summary>
/// HEM-1074 (G): exposes the Default form's derived values to designer binds as a <c>defaultForm</c>
/// object on the report data (like <c>thaiur.*</c>), so the element-based <c>default-designer</c> prints
/// cleanly with Studio-editable native elements. Pure data enrichment: the C# form reads the typed view model.
/// </summary>
public static class DefaultDesignerFields
{
    public const string RootKey = "defaultForm";

    public static JsonObject Build(HemosheetReportViewModel vm)
    {
        var p = vm.Patient;
        var thaiur = ThaiUrDesignerFields.Build(vm);
        var header = new JsonObject
        {
            ["logo"] = vm.LogoBase64 ?? "",
            ["title"] = DefaultReportHeader.UnitTitle(vm),
            ["recordTitle"] = string.IsNullOrWhiteSpace(vm.Unit.FullName) ? "Hemodialysis : Record" : vm.Unit.FullName!,
            ["name"] = DefaultReportHeader.Dash(p.Name),
            ["idNo"] = DefaultReportHeader.Dash(p.IdentityNumber),
            ["hn"] = DefaultReportHeader.Dash(p.Hn),
            ["physician"] = DefaultReportHeader.Dash(p.DoctorName ?? vm.DoctorName),
            ["birthDate"] = DefaultReportHeader.Dash(DefaultReportHeader.FormatBirth(p.BirthDate)),
            ["treatmentNo"] = DefaultReportHeader.Dash(DefaultReportHeader.Num(vm.TreatmentNo)),
            ["allergies"] = DefaultReportHeader.Dash(DefaultReportHeader.Allergies(vm)),
            ["sex"] = DefaultReportHeader.Dash(p.Sex),
            ["date"] = DefaultReportHeader.Dash(DefaultReportHeader.FormatSessionDate(vm.CycleStartTime)),
            ["coverage"] = DefaultReportHeader.Dash(p.Coverage),
            ["age"] = DefaultReportHeader.Dash(DefaultReportHeader.AgeYears(p.Age)),
        };

        var postAssessment = (JsonObject)thaiur["postAssessment"]!.DeepClone();
        postAssessment["complicationTrdp"] = TrdpChecks(vm, TrdpComplicationItems, "complication");
        postAssessment["technicalTrdp"] = TrdpChecks(vm, TrdpTechnicalItems, "technical");
        postAssessment["nursingTrdp"] = TrdpChecks(vm, TrdpNursingItems, "nursing");
        postAssessment["healthTrdp"] = TrdpChecks(vm, TrdpHealthItems, "health");

        var footer = (JsonObject)thaiur["footer"]!.DeepClone();
        var doctorNotes = string.Join("\n", vm.DoctorRecords
            .Select(r => r.Content?.Trim())
            .Where(s => !string.IsNullOrEmpty(s)));
        footer["physicianNote"] = doctorNotes;
        footer["hemodialysisNurses"] = string.IsNullOrWhiteSpace(vm.NursesInShift) ? "-" : vm.NursesInShift!;
        if (footer["medicines"] is JsonArray meds)
        {
            for (var i = 0; i < meds.Count; i++)
            {
                if (meds[i] is not JsonObject mo)
                    continue;
                var existing = mo["sign"]?.GetValue<string>();
                if (!string.IsNullOrWhiteSpace(existing))
                    continue;
                mo["sign"] = i < vm.MedicineRecords.Count ? MedicineSign(vm.MedicineRecords[i]) : "";
            }
        }

        return new JsonObject
        {
            // Always empty: bind for layout spacers (a thaiur-style box-text with no text prints nothing).
            ["blank"] = "",
            ["header"] = header,
            ["dialysis"] = new JsonObject
            {
                ["showHdf"] = HemosheetDialysisColumns.ShowHdf(vm),
                ["showHd"] = !HemosheetDialysisColumns.ShowHdf(vm),
                // Positional cells c0..cN (backward-compatible) + named fields (time, bp, map, pulse/hr, ebfr/bfr, ap, vp, subTotal, subRate, tmp, cond/dc, ufr/ufRate, totalUf/ufTotal, rr, nss, note, timestamp).
                ["rows"] = DialysisNamedRows(vm),
                ["hdRows"] = DialysisRows(vm, showHdf: false),
                ["hdfRows"] = DialysisRows(vm, showHdf: true),
            },
            ["fluid"] = Fluid(vm),
            ["topBand"] = TopBand(vm),
            ["postAssessment"] = postAssessment,
            ["footer"] = footer,
            ["vitals"] = new JsonObject
            {
                // Printed after the bold "Pre HD  " / "Post HD  " label (field-row segment labelSpaces 2).
                ["pre"] = VitalsLine(vm.PreVital),
                ["post"] = VitalsLine(vm.PostVital),
            },
        };
    }

    /// <summary>CICM / Hemosheet.trdp Topic list shared by the C# top band and the designer binds.</summary>
    public static readonly (string Label, string[] Keys)[] TopicRows =
    [
        ("Pain", ["pain"]),
        ("Chest discomfort", ["chest", "chestpain", "chest discomfort"]),
        ("Dyspnea", ["dyspnea", "dys"]),
        ("Fever", ["fever"]),
        ("Headache", ["head", "headache"]),
        ("Nausea/Vomit", ["vomit", "nausea", "vomitting"]),
        ("Sleep disturbance", ["sleep"]),
        ("Bleeding", ["pbleed", "bleeding", "prolong"]),
        ("Itching", ["itch", "itching"]),
        ("Engorged neck vein", ["neck", "engorged", "neckvein"]),
        ("Pale", ["pale"]),
        ("Edema", ["edema"]),
        ("Poor oral intake", ["ano", "anorexia", "oral", "intake"]),
        ("Psychosocial problem", ["anxiety", "psycho", "psychosocial"]),
        ("Other", ["other"]),
    ];

    private static readonly (string Key, string Label, string[] MatchKeys)[] TrdpComplicationItems =
    [
        ("no-complication", "No complication", ["No complication", "complication:no"]),
        ("hypo-tension", "Hypo-tension", ["Hypo-tension", "Hypotension", "complication:hypo"]),
        ("muscle-cramp", "Muscle cramp", ["Muscle cramp", "complication:muscle"]),
        ("headache", "Headache", ["Headache", "complication:head"]),
        ("nausea-vomit", "Nausea/Vomit", ["Nausea/Vomit", "Nausea / Vomitting", "complication:vomit"]),
        ("fever", "Fever", ["Fever", "complication:fever"]),
        ("hypertension", "Hypertension", ["Hypertension", "complication:hyper"]),
        ("chest-pain", "Chest pain", ["Chest pain", "complication:chest"]),
        ("arrhythmia", "Arrhythmia", ["Arrhythmia", "complication:arr"]),
        ("vascular-access-problem", "Vascular access problem", ["Vascular access problem", "Access problem", "complication:vascular"]),
        ("other", "Other", ["complication:other"]),
    ];

    private static readonly (string Key, string Label, string[] MatchKeys)[] TrdpTechnicalItems =
    [
        ("no-complication", "No complication", ["No complication", "technical:no"]),
        ("clotted-dialyzer", "Clotted dialyzer", ["Clotted dialyzer", "technical:dialyzer"]),
        ("clotted-blood-line", "Clotted blood line", ["Clotted blood line", "technical:bloodline"]),
        ("machine-problem", "Machine problem", ["Machine problem", "technical:machine"]),
        ("blood-leak", "Blood leak", ["Blood leak", "technical:bloodleak"]),
    ];

    private static readonly (string Key, string Label, string[] MatchKeys)[] TrdpNursingItems =
    [
        ("psychological-support", "Psychological support", ["Psychological support", "Phycho support", "nursing:psycho"]),
        ("trendelenburg-position", "Trendelenburg position", ["Trendelenburg position", "Trenderlenburg position", "nursing:tren"]),
        ("monitor-vital-signs", "Monitor vital signs", ["Monitor vital signs", "Monitor V/S", "nursing:vital"]),
        ("pause-ultrafiltration", "Pause ultrafiltration", ["Pause ultrafiltration", "Pause UF", "nursing:uf"]),
        ("decrease-dialysate-temperature", "Decrease dialysate temperature", ["Decrease dialysate temperature", "Decrease Dialysate T.", "nursing:temp"]),
        ("oxygen-therapy", "Oxygen therapy", ["Oxygen therapy", "nursing:oxygen"]),
        ("hot-compression", "Hot compression", ["Hot compression", "Hot compress", "nursing:hot"]),
        ("strength-exercise", "Strength exercise", ["Strength exercise", "nursing:exercise"]),
        ("cold-compression", "Cold compression", ["Cold compression", "Cold compress", "nursing:cold"]),
        ("aspirate-precaution", "Aspirate precaution", ["Aspirate precaution", "Aware aspirate", "nursing:aspirate"]),
        ("monitor-ekg", "Monitor EKG", ["Monitor EKG", "nursing:ekg"]),
        ("decrease-bfr", "Decrease BFR", ["Decrease BFR", "nursing:bfr"]),
        ("monitor-access-flow", "Monitor access flow", ["Monitor access flow", "nursing:flow"]),
        ("change-dialyzer", "Change dialyzer", ["Change dialyzer", "nursing:dialyzer"]),
        ("change-blood-line", "Change blood line", ["Change blood line", "nursing:bloodline"]),
        ("notified-physician", "Notified physician", ["Notified physician", "Notified doctor", "nursing:notify"]),
        ("other", "Other", ["nursing:other"]),
    ];

    private static readonly (string Key, string Label, string[] MatchKeys)[] TrdpHealthItems =
    [
        ("nutrition", "Nutrition", ["Nutrition", "health:nutrition"]),
        ("vascular-access", "Vascular access", ["Vascular access", "Vascular Access", "health:vascular"]),
        ("exercise", "Exercise", ["Exercise", "health:exercise"]),
        ("personal-hygiene", "Personal hygiene", ["Personal hygiene", "Personal hygine", "health:hygiene"]),
        ("medication", "Medication", ["Medication", "health:medication"]),
        ("fluid-control", "Fluid control", ["Fluid control", "health:fluid"]),
        ("kt-preparation", "KT preparation", ["KT preparation", "KT", "health:kt"]),
    ];

    private static JsonArray TrdpChecks(
        HemosheetReportViewModel vm,
        (string Key, string Label, string[] MatchKeys)[] items,
        string groupName)
    {
        var list = new JsonArray();
        foreach (var (key, label, matchKeys) in items)
        {
            var on = matchKeys.Any(k => ThaiUrData.Checked(vm, k));
            if (!on && key == "other")
            {
                on = vm.Assessments.Post.Any(a =>
                    !string.IsNullOrWhiteSpace(a.Name)
                    && a.Name.Contains(groupName, StringComparison.OrdinalIgnoreCase)
                    && a.SelectedOptions.Any(o => string.Equals(o?.Trim(), "Other", StringComparison.OrdinalIgnoreCase)));
            }

            list.Add(new JsonObject
            {
                ["name"] = key,
                ["label"] = label,
                ["yesNo"] = on ? "Yes" : "No",
            });
        }

        return list;
    }

    /// <summary>Y / N / empty for a Y-N checkbox pair (option values "Y" and "N").</summary>
    private static string Yn(bool? yes) => yes switch { true => "Y", false => "N", _ => "" };

    public static string Liters(float? liters) =>
        liters is null ? "-" : $"{ThaiUrData.Num(liters)} L";

    private static string SignatureByKey(HemosheetReportViewModel vm, string key)
    {
        foreach (var pair in vm.SignatureNames)
        {
            if (string.Equals(pair.Key, key, StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(pair.Value))
                return pair.Value.Trim();
        }

        return "";
    }

    private static string FormatVascularAccess(HemosheetReportViewModel vm)
    {
        var route = vm.DialysisPrescription.BloodAccessRoute?.Trim();
        var site = vm.AvShunt.ShuntSite?.Trim();
        if (!string.IsNullOrWhiteSpace(route) && !string.IsNullOrWhiteSpace(site))
            return route.Contains(site, StringComparison.OrdinalIgnoreCase) ? route : $"{route} {site}";
        if (!string.IsNullOrWhiteSpace(site)) return site;
        if (!string.IsNullOrWhiteSpace(route)) return route;
        return "-";
    }

    /// <summary>Top band (Topic / Assessment / Volume Assessment | Prescription / Anticoagulant / Vascular Access / Dialysate / Time Dialysis).</summary>
    private static JsonObject TopBand(HemosheetReportViewModel vm)
    {
        var d = vm.Dehydration;
        var pr = vm.DialysisPrescription;
        var topics = new JsonObject();
        for (var i = 0; i < TopicRows.Length; i++)
            topics[$"t{i}"] = Yn(ThaiUrData.PreState(vm, TopicRows[i].Keys));
        var bruitCont = ThaiUrData.PreState(vm, "bruit", "vas:av:bruit", "bruit:continue") == true;
        var bruitSys = ThaiUrData.PreState(vm, "bruit:systolic", "systolic") == true;
        var hd = string.Equals(pr.Mode, "HD", StringComparison.OrdinalIgnoreCase);
        var online = string.Equals(pr.Mode, "HDF", StringComparison.OrdinalIgnoreCase)
            || string.Equals(pr.Mode, "OHDF", StringComparison.OrdinalIgnoreCase);
        var tempMode = string.Equals(pr.Mode, "Temp", StringComparison.OrdinalIgnoreCase);

        var loadingValue = pr.InitialAmountMl is not null
            ? $"{ThaiUrData.Num(pr.InitialAmountMl)} ml"
            : pr.InitialAmount is not null
                ? $"{ThaiUrData.Num(pr.InitialAmount)} unit"
                : "-";
        var maintenanceValue = pr.MaintainAmountMl is not null
            ? $"{ThaiUrData.Num(pr.MaintainAmountMl)} ml"
            : pr.MaintainAmount is not null
                ? $"{ThaiUrData.Num(pr.MaintainAmount)} unit"
                : "-";

        var kCaText = pr.DialysateK is not null || pr.DialysateCa is not null
            ? $"{(pr.DialysateK is not null ? pr.DialysateK.Value.ToString("0.0", CultureInfo.InvariantCulture) : "-")}/{(pr.DialysateCa is not null ? pr.DialysateCa.Value.ToString("0.0", CultureInfo.InvariantCulture) : "-")} mEq/L"
            : "-";

        return new JsonObject
        {
            ["topics"] = topics,
            ["preBw"] = ThaiUrData.Kg(d.PreWeight),
            ["lastBw"] = ThaiUrData.Kg(d.LastPostWeight),
            ["dryWeight"] = ThaiUrData.Kg(pr.DryWeight),
            ["weightGain"] = ThaiUrData.WeightGain(vm),
            ["ufNet"] = Liters(d.UfNet ?? d.TotalUf),
            ["meal"] = ThaiUrData.Kg(d.FoodIntakeWeight),
            ["ufGoal"] = Liters(d.UfGoal ?? d.UfEstimate ?? d.UfNet),
            ["postBw"] = ThaiUrData.Kg(d.PostWeight),
            ["weightLoss"] = ThaiUrData.WeightLoss(vm),
            ["inflammation"] = Yn(ThaiUrData.PreState(vm, "inf", "inflame", "inflamation", "vas:inflammation")),
            ["thrill"] = Yn(ThaiUrData.PreState(vm, "thrill", "vas:av:thrill")),
            ["bruit"] = bruitCont && bruitSys ? "both" : bruitCont ? "Cont." : bruitSys ? "Sys." : "",
            ["highRisk"] = ThaiUrData.Checked(vm, "High risk of fall") ? "Yes" : "",
            ["machine"] = vm.Bed ?? "",
            ["dialyzer"] = pr.Dialyzer ?? "",
            ["surfaceArea"] = pr.DialyzerSurfaceArea is not null ? $"{ThaiUrData.Num(pr.DialyzerSurfaceArea)} m²" : "-",
            ["useNo"] = "-",
            ["lastTcv"] = "-",
            ["grade"] = "-",
            ["reason"] = ThaiUrData.OtherText(vm, "reason") ?? "-",
            ["mode"] = hd ? "HD" : online ? "Online" : tempMode ? "Temp" : "",
            ["substituteVolume"] = "-",
            ["na"] = ThaiUrData.Num(pr.DialysateNa),
            ["k"] = ThaiUrData.Num(pr.DialysateK),
            ["ca"] = ThaiUrData.Num(pr.DialysateCa),
            ["hco3"] = ThaiUrData.Num(pr.DialysateHco3),
            ["flow"] = ThaiUrData.Num(pr.DialysateFlowRate),
            ["temp"] = ThaiUrData.Num(pr.DialysateTemperature),
            ["naText"] = pr.DialysateNa is not null ? $"{ThaiUrData.Num(pr.DialysateNa)} mEq/L" : "-",
            ["kCaText"] = kCaText,
            ["hco3Text"] = pr.DialysateHco3 is not null ? $"{ThaiUrData.Num(pr.DialysateHco3)} mEq/L" : "-",
            ["flowText"] = pr.DialysateFlowRate is not null ? $"{ThaiUrData.Num(pr.DialysateFlowRate)} ml/min" : "-",
            ["tempText"] = pr.DialysateTemperature is not null ? $"{ThaiUrData.Num(pr.DialysateTemperature)} ℃" : "-",
            ["noHeparin"] = vm.IsAcNotUsed ? "Yes" : "",
            ["anticoagulant"] = vm.IsAcNotUsed ? "No Heparin" : (string.IsNullOrWhiteSpace(pr.Anticoagulant) ? "Heparin" : pr.Anticoagulant!),
            ["loading"] = $"Loading: {ThaiUrData.Ml(pr.InitialAmountMl)}",
            ["maintenance"] = $"Maintenance: {ThaiUrData.Ml(pr.MaintainAmountMl)}",
            ["loadingText"] = $"Loading: {loadingValue}",
            ["maintenanceText"] = $"Maintenance: {maintenanceValue}",
            ["rnSig1"] = vm.CreatorName ?? "",
            ["rnSig2"] = SignatureByKey(vm, "proof"),
            ["vascularAccess"] = FormatVascularAccess(vm),
            ["needleA"] = vm.AvShunt.ANeedleSize is not null ? ThaiUrData.Num(vm.AvShunt.ANeedleSize) : "-",
            ["needleV"] = vm.AvShunt.VNeedleSize is not null ? ThaiUrData.Num(vm.AvShunt.VNeedleSize) : "-",
            ["fillVolA"] = "-",
            ["timeStart"] = ThaiUrData.Time(vm.CycleStartTime),
            ["duration"] = pr.DurationHours is not null ? $"{ThaiUrData.Num(pr.DurationHours)} Hours" : "-",
            ["durationTrdp"] = pr.DurationHours is not null ? $"{ThaiUrData.Num(pr.DurationHours)} hour(s)" : "-",
            ["timeOff"] = ThaiUrData.Time(vm.CycleEndTime),
        };
    }

    private static JsonObject DialysisNamedFields(HemosheetDialysisRecordViewModel rec, string[] hdVals, string[] hdfVals) => new()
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
        ["timestamp"] = rec.Timestamp?.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture),
    };

    private static JsonArray DialysisNamedRows(HemosheetReportViewModel vm)
    {
        var rows = new JsonArray();
        foreach (var rec in vm.DialysisRecords)
        {
            var hdVals = HemosheetDialysisColumns.CellValues(rec, false);
            var hdfVals = HemosheetDialysisColumns.CellValues(rec, true);
            rows.Add(DialysisNamedFields(rec, hdVals, hdfVals));
        }

        return rows;
    }

    private static JsonArray DialysisRows(HemosheetReportViewModel vm, bool showHdf)
    {
        var rows = new JsonArray();
        foreach (var rec in vm.DialysisRecords)
        {
            var hdVals = HemosheetDialysisColumns.CellValues(rec, false);
            var hdfVals = HemosheetDialysisColumns.CellValues(rec, true);
            var vals = showHdf ? hdfVals : hdVals;
            var o = new JsonObject();
            for (var i = 0; i < vals.Length; i++)
                o[$"c{i}"] = vals[i];
            o[$"c{vals.Length}"] = rec.Note ?? "";
            foreach (var kv in DialysisNamedFields(rec, hdVals, hdfVals))
                o[kv.Key] = kv.Value?.DeepClone();
            rows.Add(o);
        }

        return rows;
    }

    /// <summary>
    /// Fluid summary boxes ("label\nvalue", stacked by box-text items) from the same
    /// <see cref="HemosheetDialysisColumns.FluidBoxes"/> the C# row prints.
    /// </summary>
    private static JsonObject Fluid(HemosheetReportViewModel vm)
    {
        var keys = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["NSS"] = "boxNss",
            ["50% Glucose"] = "boxGlucose",
            ["Extra-fluid"] = "boxExtra",
            ["Total Sub."] = "boxSub",
            ["Total fluid replacment"] = "boxReplacement",
            ["Total UF"] = "boxTotalUf",
            ["Net fluid balance"] = "boxNet",
        };
        var o = new JsonObject();
        foreach (var (_, label, value) in HemosheetDialysisColumns.FluidBoxes(vm, HemosheetDialysisColumns.ShowHdf(vm)))
        {
            o[keys.TryGetValue(label, out var k) ? k : label] = label + "\n" + value;
            if (label == "Extra-fluid")
                o["boxBloodExtra"] = "Blood and Extra-fluid\n" + value;
            else if (label == "Total fluid replacment")
                o["boxReplacementTrdp"] = "Total fluid replacement\n" + value;
        }

        return o;
    }

    /// <summary>Pre/Post HD vitals text of the Default form (shared with the C# section).</summary>
    public static string VitalsLine(HemosheetVitalSignViewModel? v) =>
        $"BP {Hemo.Pdf.Sections.ThaiUr.ThaiUrData.Bp(v?.Bps, v?.Bpd)}  " +
        $"PR {DashNum(v?.Hr)}  RR {DashNum(v?.Rr)}  " +
        $"BT {DashNum(v?.Temp)}°C";

    private static string DashNum(float? v) =>
        v is null ? "-" : Hemo.Pdf.Sections.ThaiUr.ThaiUrData.Num(v);

    /// <summary>Thai descriptions for the bind picker (full path → text).</summary>
    public static IEnumerable<(string Key, string Text)> Descriptions()
    {
        yield return ("defaultForm.blank", "ค่าว่างเสมอ (ใช้กับช่องเว้นระยะในเลย์เอาต์)");
        yield return ("defaultForm.header.logo", "โลโก้หน่วยไตเทียม (base64) ใช้กับ box-text format image:WxH");
        yield return ("defaultForm.header.title", "ชื่อหน่วยไตเทียม (ว่าง = Hemodialysis Record) ตามหัวฟอร์ม Default");
        yield return ("defaultForm.header.recordTitle", "ชื่อหน่วยไตเทียม (ว่าง = Hemodialysis : Record) ตาม Hemosheet.trdp");
        yield return ("defaultForm.header.name", "ชื่อผู้ป่วย (ว่าง = -)");
        yield return ("defaultForm.header.idNo", "เลขบัตรประชาชน (ว่าง = -)");
        yield return ("defaultForm.header.hn", "HN (ว่าง = -)");
        yield return ("defaultForm.header.physician", "แพทย์ผู้ดูแล (ว่าง = -)");
        yield return ("defaultForm.header.birthDate", "วันเกิด รูปแบบ dd MMM yyyy (ว่าง = -)");
        yield return ("defaultForm.header.treatmentNo", "ครั้งที่ฟอก Treatment No. (ว่าง = -)");
        yield return ("defaultForm.header.allergies", "แพ้ยา (ไม่มี = No Allergy)");
        yield return ("defaultForm.header.sex", "เพศ (ว่าง = -)");
        yield return ("defaultForm.header.date", "วันเวลาเริ่มฟอก รูปแบบ ddd, dd MMM yyyy HH:mm (ว่าง = -)");
        yield return ("defaultForm.header.coverage", "สิทธิการรักษา (ว่าง = -)");
        yield return ("defaultForm.dialysis.showHd", "true เมื่อเป็น HD (ไม่มีคอลัมน์ Substitute)");
        yield return ("defaultForm.dialysis.showHdf", "true เมื่อเป็น HDF (มีคอลัมน์ Substitute total/rate)");
        yield return ("defaultForm.dialysis.hdRows", "แถวบันทึกระหว่างฟอก HD: c0..c10 และฟิลด์ชื่อ (time, pulse, bp, ebfr, vp, ap, tmp, ufr, totalUf, nss, note)");
        yield return ("defaultForm.dialysis.hdfRows", "แถวบันทึกระหว่างฟอก HDF: c0..c12 และฟิลด์ชื่อ (รวม subTotal, subRate)");
        yield return ("defaultForm.fluid.boxNss", "ช่องสรุปน้ำ NSS (หัวข้อ + ค่า)");
        yield return ("defaultForm.fluid.boxGlucose", "ช่องสรุปน้ำ 50% Glucose");
        yield return ("defaultForm.fluid.boxExtra", "ช่องสรุปน้ำ Extra-fluid");
        yield return ("defaultForm.fluid.boxBloodExtra", "ช่องสรุปน้ำ Blood and Extra-fluid (ตาม Hemosheet.trdp)");
        yield return ("defaultForm.fluid.boxSub", "ช่องสรุปน้ำ Total Sub. (เฉพาะ HDF)");
        yield return ("defaultForm.fluid.boxReplacement", "ช่องสรุปน้ำ Total fluid replacement");
        yield return ("defaultForm.fluid.boxReplacementTrdp", "ช่องสรุปน้ำ Total fluid replacement (สะกดถูกต้อง)");
        yield return ("defaultForm.fluid.boxTotalUf", "ช่องสรุปน้ำ Total UF");
        yield return ("defaultForm.fluid.boxNet", "ช่องสรุปน้ำ Net fluid balance");
        yield return ("defaultForm.vitals.pre", "สัญญาณชีพก่อนฟอก BP / PR / RR / BT (ข้อความเดียวกับฟอร์ม Default)");
        yield return ("defaultForm.vitals.post", "สัญญาณชีพหลังฟอก BP / PR / RR / BT (ข้อความเดียวกับฟอร์ม Default)");
        yield return ("defaultForm.header.age", "อายุ เช่น 58 years (ว่าง = -)");
        yield return ("defaultForm.postAssessment.complication", "ภาวะแทรกซ้อนระหว่างฟอก ([name=...].yesNo = Yes / No)");
        yield return ("defaultForm.postAssessment.complicationTrdp", "ภาวะแทรกซ้อนระหว่างฟอกตาม Hemosheet.trdp ([name=...].yesNo)");
        yield return ("defaultForm.postAssessment.technical", "ปัญหาทางเทคนิค ([name=...].yesNo)");
        yield return ("defaultForm.postAssessment.technicalTrdp", "ปัญหาทางเทคนิคตาม Hemosheet.trdp ([name=...].yesNo)");
        yield return ("defaultForm.postAssessment.nursing", "การพยาบาลเมื่อมีภาวะแทรกซ้อน ([name=...].yesNo)");
        yield return ("defaultForm.postAssessment.nursingTrdp", "Nursing Intervention ตาม Hemosheet.trdp ([name=...].yesNo)");
        yield return ("defaultForm.postAssessment.health", "การให้ความรู้สุขภาพ Health education ([name=...].yesNo)");
        yield return ("defaultForm.postAssessment.healthTrdp", "Health Education ตาม Hemosheet.trdp ([name=...].yesNo)");
        yield return ("defaultForm.footer.nephrologist", "แพทย์โรคไต Nephrologist (ว่าง = -)");
        yield return ("defaultForm.footer.physicianNote", "บันทึกแพทย์ Physician's Note (รวมจาก DoctorRecords)");
        yield return ("defaultForm.footer.hemodialysisNurses", "รายชื่อพยาบาลในเวร Hemodialysis Nurses");
        yield return ("defaultForm.footer.medicines", "ยาระหว่างฟอก: name / time / sign (เติมแถวว่างตามจำนวนบรรทัดที่ตั้งค่า)");
        yield return ("defaultForm.footer.hct", "ข้อความ Hct: x");
        yield return ("defaultForm.footer.hb", "ข้อความ Hb: x");
        yield return ("defaultForm.footer.notes", "บันทึกพยาบาล 2–4 ช่อง: text (Pre HD … Post HD) / signer");
        yield return ("defaultForm.footer.note3", "true เมื่อมีบันทึกพยาบาลช่องที่ 3");
        yield return ("defaultForm.footer.note4", "true เมื่อมีบันทึกพยาบาลช่องที่ 4");
        yield return ("defaultForm.footer.postBp", "BP หลังฟอก");
        yield return ("defaultForm.footer.postPr", "PR หลังฟอก");
        yield return ("defaultForm.footer.postRr", "RR หลังฟอก");
        yield return ("defaultForm.footer.postBt", "BT หลังฟอก (°C)");
        yield return ("defaultForm.footer.postSat", "SpO2 หลังฟอก (%)");
        yield return ("defaultForm.footer.thrill", "AVF/AVG หลังฟอก Thrill: Yes / No");
        yield return ("defaultForm.footer.bruit", "AVF/AVG หลังฟอก Bruit: Yes / No");
        yield return ("defaultForm.footer.hematoma", "AVF/AVG หลังฟอก Hematoma: Yes / No");
        yield return ("defaultForm.footer.stopBleeding", "AVF/AVG หลังฟอก Stop Bleeding > 20 min: Yes / No");
        yield return ("defaultForm.footer.dialysisNurse", "พยาบาลไตเทียมในเวร (ว่าง = -)");
        yield return ("defaultForm.footer.dialysisNa", "ผู้ช่วยพยาบาลในเวร (ว่าง = -)");
        yield return ("defaultForm.topBand.topics.t0", "Topic ก่อนฟอก (t0..t14 ตามลำดับ Pain … Other): Y / N / ว่าง");
        yield return ("defaultForm.topBand.preBw", "น้ำหนักก่อนฟอก Pre HD BW (เช่น 60 Kg)");
        yield return ("defaultForm.topBand.lastBw", "น้ำหนักหลังฟอกครั้งก่อน Last BW");
        yield return ("defaultForm.topBand.dryWeight", "น้ำหนักแห้ง Dry Weight");
        yield return ("defaultForm.topBand.weightGain", "น้ำหนักที่เพิ่มขึ้น Weight gain");
        yield return ("defaultForm.topBand.ufNet", "UF Net (ลิตร)");
        yield return ("defaultForm.topBand.meal", "อาหาร/น้ำดื่มระหว่างฟอก Meal/drink");
        yield return ("defaultForm.topBand.ufGoal", "เป้าหมาย UF Goal (ลิตร)");
        yield return ("defaultForm.topBand.postBw", "น้ำหนักหลังฟอก Post HD BW");
        yield return ("defaultForm.topBand.weightLoss", "น้ำหนักที่ลดลง Weight loss");
        yield return ("defaultForm.topBand.inflammation", "Inflammation ของเส้นฟอก: Y / N / ว่าง");
        yield return ("defaultForm.topBand.thrill", "Thrill: Y / N / ว่าง");
        yield return ("defaultForm.topBand.bruit", "Bruit: Cont. / Sys. / both / ว่าง");
        yield return ("defaultForm.topBand.highRisk", "เสี่ยงพลัดตกหกล้ม High risk of fall: Yes / ว่าง");
        yield return ("defaultForm.topBand.machine", "เครื่องฟอก (เตียง)");
        yield return ("defaultForm.topBand.dialyzer", "ตัวกรอง Dialyzer");
        yield return ("defaultForm.topBand.surfaceArea", "พื้นที่ผิวตัวกรอง (m²)");
        yield return ("defaultForm.topBand.useNo", "จำนวนครั้งที่ใช้ตัวกรอง Use No");
        yield return ("defaultForm.topBand.lastTcv", "ค่า Last TCV");
        yield return ("defaultForm.topBand.grade", "เกรดตัวกรอง Grade");
        yield return ("defaultForm.topBand.reason", "สาเหตุการทิ้งตัวกรอง (ว่าง = -)");
        yield return ("defaultForm.topBand.mode", "โหมดฟอก: HD / Online (HDF, OHDF) / Temp / ว่าง");
        yield return ("defaultForm.topBand.substituteVolume", "Substitute volume (L)");
        yield return ("defaultForm.topBand.na", "Dialysate Na (mEq/L)");
        yield return ("defaultForm.topBand.k", "Dialysate K+ (mEq/L)");
        yield return ("defaultForm.topBand.ca", "Dialysate Ca2+ (mEq/L)");
        yield return ("defaultForm.topBand.hco3", "Dialysate HCO3 (mEq/L)");
        yield return ("defaultForm.topBand.flow", "Dialysis Flow (ml/min)");
        yield return ("defaultForm.topBand.temp", "Dialysis Temp (℃)");
        yield return ("defaultForm.topBand.naText", "Dialysate Na พร้อมหน่วย (mEq/L)");
        yield return ("defaultForm.topBand.kCaText", "Dialysate K/Ca² พร้อมหน่วย (mEq/L)");
        yield return ("defaultForm.topBand.hco3Text", "Dialysate HCO₃ พร้อมหน่วย (mEq/L)");
        yield return ("defaultForm.topBand.flowText", "Dialysate Flow Rate พร้อมหน่วย (ml/min)");
        yield return ("defaultForm.topBand.tempText", "Dialysate Temperature พร้อมหน่วย (℃)");
        yield return ("defaultForm.topBand.noHeparin", "ไม่ใช้เฮพาริน No Heparin: Yes / ว่าง");
        yield return ("defaultForm.topBand.anticoagulant", "ชื่อยาต้านการแข็งตัวของเลือด (Heparin / No Heparin)");
        yield return ("defaultForm.topBand.loading", "ข้อความ Loading: x ml");
        yield return ("defaultForm.topBand.maintenance", "ข้อความ Maintenance: x ml");
        yield return ("defaultForm.topBand.loadingText", "ข้อความ Loading: x ml หรือ unit");
        yield return ("defaultForm.topBand.maintenanceText", "ข้อความ Maintenance: x ml หรือ unit");
        yield return ("defaultForm.topBand.rnSig1", "ลายเซ็นพยาบาล 1 (CreatorName)");
        yield return ("defaultForm.topBand.rnSig2", "ลายเซ็นพยาบาล 2 (proof)");
        yield return ("defaultForm.topBand.vascularAccess", "ชื่อ Vascular Access");
        yield return ("defaultForm.topBand.needleA", "ขนาดเข็ม Size A");
        yield return ("defaultForm.topBand.needleV", "ขนาดเข็ม V");
        yield return ("defaultForm.topBand.fillVolA", "Fill vol. A");
        yield return ("defaultForm.topBand.timeStart", "เวลาเริ่มฟอก HH:mm");
        yield return ("defaultForm.topBand.duration", "ระยะเวลาฟอก (Hours)");
        yield return ("defaultForm.topBand.durationTrdp", "ระยะเวลาฟอก (hour(s))");
        yield return ("defaultForm.topBand.timeOff", "เวลาสิ้นสุดฟอก HH:mm");
    }

    /// <summary>RN's Signature 1 / 2: ผู้ให้ยา (administrator, else creator) and ผู้เตรียม/ยืนยัน.</summary>
    private static string MedicineSign(HemosheetMedicineRecordViewModel m)
    {
        var first = FirstNonEmpty(m.AdministratorName, m.CreatorName);
        var second = FirstNonEmpty(m.VerifiedByName);
        if (first is null && second is null)
            return "";
        if (second is null)
            return first!;
        if (first is null)
            return second;
        return first + " / " + second;
    }

    private static string? FirstNonEmpty(params string?[] values)
    {
        foreach (var value in values)
        {
            if (!string.IsNullOrWhiteSpace(value))
                return value.Trim();
        }
        return null;
    }
}
