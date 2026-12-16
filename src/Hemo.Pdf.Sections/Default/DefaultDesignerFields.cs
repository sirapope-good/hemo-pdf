using System.Text.Json.Nodes;
using Hemo.Pdf.Core.Models.Hemosheet;
using Hemo.Pdf.Sections.Hemosheet;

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
                // Positional cells c0..cN (HemosheetDialysisColumns.CellValues) + the note as the last column.
                ["hdRows"] = DialysisRows(vm, showHdf: false),
                ["hdfRows"] = DialysisRows(vm, showHdf: true),
            },
            ["fluid"] = Fluid(vm),
            ["vitals"] = new JsonObject
            {
                // Printed after the bold "Pre HD  " / "Post HD  " label (field-row segment labelSpaces 2).
                ["pre"] = VitalsLine(vm.PreVital),
                ["post"] = VitalsLine(vm.PostVital),
            },
        };
    }

    private static JsonArray DialysisRows(HemosheetReportViewModel vm, bool showHdf)
    {
        var rows = new JsonArray();
        foreach (var rec in vm.DialysisRecords)
        {
            var vals = HemosheetDialysisColumns.CellValues(rec, showHdf);
            var o = new JsonObject();
            for (var i = 0; i < vals.Length; i++)
                o[$"c{i}"] = vals[i];
            o[$"c{vals.Length}"] = rec.Note ?? "";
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
    }
}
