using System.Text.Json.Nodes;
using Hemo.Pdf.Core.Models.Hemosheet;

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
        };
    }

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
        yield return ("defaultForm.header.age", "อายุ เช่น 58 years (ว่าง = -)");
    }
}
