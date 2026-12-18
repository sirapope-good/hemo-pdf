using System.Text.Json.Nodes;
using Hemo.Pdf.Core.Models.Hemosheet;
using Hemo.Pdf.Sections.Hemosheet;
using Hemo.Pdf.Sections.ThaiUr;

namespace Hemo.Pdf.Sections.Default;

/// <summary>
/// HEM-1074 (G): exposes the Default (CICM) C# form's derived values to designer binds as a <c>defaultForm</c>
/// object on the report data (like <c>thaiur.*</c>), so the element-based <c>default-designer</c> prints exactly
/// what the dense C# sections print. Pure data enrichment: the C# form reads the typed view model.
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
            // Footer band: the Default and ThaiUR C# footers print the same values (check lists, post vitals,
            // AVF/AVG, signatures, labs, medicines, nurse-note slots) — reuse that projection.
            ["postAssessment"] = thaiur["postAssessment"]!.DeepClone(),
            ["footer"] = thaiur["footer"]!.DeepClone(),
            ["vitals"] = new JsonObject
            {
                // Printed after the bold "Pre HD  " / "Post HD  " label (field-row segment labelSpaces 2).
                ["pre"] = VitalsLine(vm.PreVital),
                ["post"] = VitalsLine(vm.PostVital),
            },
        };
    }

    /// <summary>CICM Topic list (hemosheet-default-cicm.pdf) shared by the C# top band and the designer binds.</summary>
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

    /// <summary>Y / N / empty for a Y-N checkbox pair (option values "Y" and "N").</summary>
    private static string Yn(bool? yes) => yes switch { true => "Y", false => "N", _ => "" };

    public static string Liters(float? liters) =>
        liters is null ? "-" : $"{ThaiUrData.Num(liters)} L";

    /// <summary>Top band (Topic / Assessment / Volume Assessment | Prescription / Anticoagulant / Time Dialysis).</summary>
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
            ["reason"] = ThaiUrData.OtherText(vm, "reason") ?? "-",
            ["mode"] = hd ? "HD" : online ? "Online" : "",
            ["na"] = ThaiUrData.Num(pr.DialysateNa),
            ["k"] = ThaiUrData.Num(pr.DialysateK),
            ["ca"] = ThaiUrData.Num(pr.DialysateCa),
            ["hco3"] = ThaiUrData.Num(pr.DialysateHco3),
            ["flow"] = ThaiUrData.Num(pr.DialysateFlowRate),
            ["temp"] = ThaiUrData.Num(pr.DialysateTemperature),
            ["noHeparin"] = vm.IsAcNotUsed ? "Yes" : "",
            ["loading"] = $"Loading: {ThaiUrData.Ml(pr.InitialAmountMl)}",
            ["maintenance"] = $"Maintenance: {ThaiUrData.Ml(pr.MaintainAmountMl)}",
            ["timeStart"] = ThaiUrData.Time(vm.CycleStartTime),
            ["duration"] = pr.DurationHours is not null ? $"{ThaiUrData.Num(pr.DurationHours)} Hours" : "-",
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
        ["timestamp"] = rec.Timestamp?.ToString("yyyy-MM-dd'T'HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture),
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
            o[keys.TryGetValue(label, out var k) ? k : label] = label + "\n" + value;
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
        yield return ("defaultForm.dialysis.hdRows", "แถวบันทึกระหว่างฟอก HD: c0..c10 ตามคอลัมน์ฟอร์ม Default, c11 = หมายเหตุ");
        yield return ("defaultForm.dialysis.hdfRows", "แถวบันทึกระหว่างฟอก HDF: c0..c12 (รวม Substitute total/rate), c13 = หมายเหตุ");
        yield return ("defaultForm.fluid.boxNss", "ช่องสรุปน้ำ NSS (หัวข้อ + ค่า)");
        yield return ("defaultForm.fluid.boxGlucose", "ช่องสรุปน้ำ 50% Glucose");
        yield return ("defaultForm.fluid.boxExtra", "ช่องสรุปน้ำ Extra-fluid");
        yield return ("defaultForm.fluid.boxSub", "ช่องสรุปน้ำ Total Sub. (เฉพาะ HDF)");
        yield return ("defaultForm.fluid.boxReplacement", "ช่องสรุปน้ำ Total fluid replacement");
        yield return ("defaultForm.fluid.boxTotalUf", "ช่องสรุปน้ำ Total UF");
        yield return ("defaultForm.fluid.boxNet", "ช่องสรุปน้ำ Net fluid balance");
        yield return ("defaultForm.vitals.pre", "สัญญาณชีพก่อนฟอก BP / PR / RR / BT (ข้อความเดียวกับฟอร์ม Default)");
        yield return ("defaultForm.vitals.post", "สัญญาณชีพหลังฟอก BP / PR / RR / BT (ข้อความเดียวกับฟอร์ม Default)");
        yield return ("defaultForm.header.age", "อายุ เช่น 58 years (ว่าง = -)");
        yield return ("defaultForm.postAssessment.complication", "ภาวะแทรกซ้อนระหว่างฟอก ([name=...].yesNo = Yes / No)");
        yield return ("defaultForm.postAssessment.technical", "ปัญหาทางเทคนิค ([name=...].yesNo)");
        yield return ("defaultForm.postAssessment.nursing", "การพยาบาลเมื่อมีภาวะแทรกซ้อน ([name=...].yesNo)");
        yield return ("defaultForm.postAssessment.health", "การให้ความรู้สุขภาพ Health education ([name=...].yesNo)");
        yield return ("defaultForm.footer.nephrologist", "แพทย์โรคไต Nephrologist (ว่าง = -)");
        yield return ("defaultForm.footer.medicines", "ยาระหว่างฟอก: name / time (เติมแถวว่างตามจำนวนบรรทัดที่ตั้งค่า)");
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
        yield return ("defaultForm.topBand.reason", "สาเหตุการทิ้งตัวกรอง (ว่าง = -)");
        yield return ("defaultForm.topBand.mode", "โหมดฟอก: HD / Online (HDF, OHDF) / ว่าง");
        yield return ("defaultForm.topBand.na", "Dialysate Na (mEq/L)");
        yield return ("defaultForm.topBand.k", "Dialysate K+ (mEq/L)");
        yield return ("defaultForm.topBand.ca", "Dialysate Ca2+ (mEq/L)");
        yield return ("defaultForm.topBand.hco3", "Dialysate HCO3 (mEq/L)");
        yield return ("defaultForm.topBand.flow", "Dialysis Flow (ml/min)");
        yield return ("defaultForm.topBand.temp", "Dialysis Temp (℃)");
        yield return ("defaultForm.topBand.noHeparin", "ไม่ใช้เฮพาริน No Heparin: Yes / ว่าง");
        yield return ("defaultForm.topBand.loading", "ข้อความ Loading: x ml");
        yield return ("defaultForm.topBand.maintenance", "ข้อความ Maintenance: x ml");
        yield return ("defaultForm.topBand.timeStart", "เวลาเริ่มฟอก HH:mm");
        yield return ("defaultForm.topBand.duration", "ระยะเวลาฟอก (Hours)");
        yield return ("defaultForm.topBand.timeOff", "เวลาสิ้นสุดฟอก HH:mm");
    }
}
