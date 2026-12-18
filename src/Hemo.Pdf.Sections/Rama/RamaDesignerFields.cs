using System.Globalization;
using System.Text.Json.Nodes;
using Hemo.Pdf.Core.Models.Hemosheet;
using Hemo.Pdf.Core.Models.Preview;
using Hemo.Pdf.Sections.Hemosheet;
using Hemo.Pdf.Sections.Preview.Hemosheet;
using Hemo.Pdf.Sections.ThaiUr;

namespace Hemo.Pdf.Sections.Rama;

/// <summary>
/// Computed bind tree (<c>rama.*</c>) for the native element-based <c>rama-designer</c> layout of
/// <c>clinical-03-hemodialysis-record</c>. Reuses <see cref="HemosheetPreviewMappers"/> so every label,
/// conditional visibility flag (<c>rama.show.*</c>), and formatted cell matches the C# <c>rama</c> baseline.
/// </summary>
public static class RamaDesignerFields
{
    public const string RootKey = "rama";

    public static JsonObject Build(HemosheetReportViewModel vm)
    {
        var features = vm.LayoutContext.Features;
        var showHdf = IsEnabled(features, "showHdfColumns") || HemosheetDialysisColumns.ShowHdf(vm);
        var showAvPanel = IsEnabled(features, "showAvPanel");
        var showCathPanel = IsEnabled(features, "showCathPanel") && !showAvPanel;
        var showFlushNss = IsEnabled(features, "showFlushNss")
            || vm.Dehydration.FlushNss is not null
            || vm.Dehydration.FlushNssTotal is not null;

        var subHeader = HemosheetPreviewMappers.MapSubHeaderBar(vm);
        var preRe = HemosheetPreviewMappers.MapPreReAssessmentMatrix(vm);
        var postBody = HemosheetPreviewMappers.MapAssessment("Post Assessment", HemosheetPreviewMappers.SelectPostBodyItems(vm.Assessments.Post));
        var carePlan = HemosheetPreviewMappers.MapNursingCarePlan(vm);
        var otherBody = HemosheetPreviewMappers.MapAssessment("Other Assessment", HemosheetPreviewMappers.SelectOtherBodyItems(vm.Assessments.Other));
        var labs = HemosheetPreviewMappers.MapLabs(vm);
        var footerChecklists = HemosheetPreviewMappers.MapFooterChecklists(vm);
        var prePostNotes = HemosheetPreviewMappers.MapPrePostHdNotes(vm);
        var postVitals = HemosheetPreviewMappers.MapPostVitals(vm);
        var avf = HemosheetPreviewMappers.MapAvfAssessment(vm);
        var consent = HemosheetPreviewMappers.MapConsent(vm);
        var showConsent = IsEnabled(features, "showConsentBlock") && vm.LayoutContext.LayoutProfile == HemosheetLayoutProfile.Rama;
        var showProgressNotes = IsEnabled(features, "showProgressNote") || vm.ProgressNotes.Count > 0;

        var fixedLines = vm.LayoutContext.ReportSettings.FixedLines;
        var allergies = vm.Patient.Allergies.Count > 0 ? string.Join(", ", vm.Patient.Allergies) : "—";
        var doctor = OrDash(vm.Patient.DoctorName ?? vm.DoctorName);
        var rx = vm.DialysisPrescription;
        var d = vm.Dehydration;

        return new JsonObject
        {
            ["show"] = new JsonObject
            {
                ["subHeader"] = subHeader is not null,
                ["avPanel"] = showAvPanel,
                ["cathPanel"] = showCathPanel,
                ["preVitals"] = vm.PreVital is not null,
                ["assessmentPreRe"] = preRe is not null,
                ["assessmentPost"] = postBody is not null,
                ["nursingCarePlan"] = carePlan is not null,
                ["assessmentOther"] = otherBody is not null,
                ["labs"] = labs is not null,
                ["progressNotes"] = showProgressNotes,
                ["footerChecklists"] = footerChecklists is not null,
                ["prePostNotes"] = prePostNotes is not null,
                ["postVitals"] = postVitals is not null,
                ["avfAssessment"] = avf is not null,
                ["consent"] = showConsent && consent is not null,
                ["flushNss"] = showFlushNss,
                ["rxNote"] = !string.IsNullOrWhiteSpace(rx.Note),
            },
            ["header"] = new JsonObject
            {
                ["title"] = "Hemodialysis Record",
                ["patientName"] = OrDash(vm.Patient.Name),
                ["hn"] = OrDash(vm.Patient.Hn),
                ["age"] = vm.Patient.Age?.ToString(CultureInfo.InvariantCulture) ?? "—",
                ["sex"] = OrDash(vm.Patient.Sex),
                ["coverage"] = OrDash(vm.Patient.Coverage),
                ["allergies"] = allergies,
                ["doctor"] = OrDash(vm.Patient.DoctorName),
                ["unit"] = OrDash(vm.Unit.FullName),
                ["clinicInfo"] = OrDash(vm.Unit.FullName),
            },
            ["subHeader"] = new JsonObject
            {
                ["diagnosis"] = OrDash(vm.Patient.Diagnosis),
                ["drugAllergy"] = allergies,
            },
            ["patient"] = new JsonObject
            {
                ["name"] = OrDash(vm.Patient.Name),
                ["hn"] = OrDash(vm.Patient.Hn),
                ["identityNumber"] = OrDash(vm.Patient.IdentityNumber),
                ["birthDate"] = FormatDate(vm.Patient.BirthDate),
                ["age"] = vm.Patient.Age?.ToString(CultureInfo.InvariantCulture) ?? "—",
                ["sex"] = OrDash(vm.Patient.Sex),
                ["doctor"] = doctor,
                ["allergies"] = allergies,
                ["coverage"] = OrDash(vm.Patient.Coverage),
                ["diagnosis"] = OrDash(vm.Patient.Diagnosis),
                ["underlying"] = OrDash(vm.Patient.Underlying),
                ["unit"] = OrDash(vm.Unit.FullName),
                ["hdPerWeek"] = OrDash(vm.Patient.HdPerWeek),
            },
            ["session"] = new JsonObject
            {
                ["ward"] = OrDash(vm.Ward),
                ["bed"] = OrDash(vm.Bed),
                ["treatmentNo"] = vm.TreatmentNo?.ToString(CultureInfo.InvariantCulture) ?? "—",
                ["startTime"] = FormatDateTime(vm.CycleStartTime),
                ["endTime"] = FormatDateTime(vm.CycleEndTime),
                ["completedTime"] = FormatDateTime(vm.CompletedTime),
                ["ktv"] = FormatFloat(vm.Ktv),
                ["urr"] = FormatFloat(vm.Urr),
                ["prr"] = FormatFloat(vm.Prr),
                ["recirc"] = FormatFloat(vm.Recir),
                ["creatorName"] = OrDash(vm.CreatorName),
            },
            ["dehydration"] = new JsonObject
            {
                ["preWeight"] = FormatFloat(d.PreWeight),
                ["postWeight"] = FormatFloat(d.PostWeight),
                ["lastPostWeight"] = FormatFloat(d.LastPostWeight),
                ["foodIntake"] = FormatFloat(d.FoodIntakeWeight),
                ["extraFluid"] = FormatFloat(d.ExtraFluid),
                ["bloodTransfusion"] = FormatFloat(d.BloodTransfusion),
                ["ufNet"] = FormatFloat(d.UfNet),
                ["totalUf"] = FormatFloat(d.TotalUf),
                ["ufEstimate"] = FormatFloat(d.UfEstimate),
                ["ufGoal"] = FormatFloat(d.UfGoal),
                ["flushNss"] = FormatFloat(d.FlushNss),
                ["flushNssTotal"] = FormatFloat(d.FlushNssTotal),
            },
            ["preVitals"] = new JsonObject
            {
                ["bp"] = FormatBp(vm.PreVital?.Bps, vm.PreVital?.Bpd),
                ["pr"] = vm.PreVital?.Hr?.ToString(CultureInfo.InvariantCulture) ?? "—",
                ["rr"] = vm.PreVital?.Rr?.ToString(CultureInfo.InvariantCulture) ?? "—",
                ["bt"] = FormatFloat(vm.PreVital?.Temp),
                ["sat"] = FormatPercent(vm.PreVital?.SpO2),
            },
            ["prescription"] = new JsonObject
            {
                ["mode"] = OrDash(rx.Mode),
                ["route"] = OrDash(rx.BloodAccessRoute),
                ["dryWeight"] = FormatFloat(rx.DryWeight),
                ["durationHours"] = FormatFloat(rx.DurationHours),
                ["durationMinutes"] = FormatFloat(rx.DurationMinutes),
                ["hdfType"] = OrDash(rx.HdfType),
                ["anticoagulant"] = OrDash(rx.Anticoagulant),
                ["initial"] = FormatAc(rx.InitialAmount, rx.InitialAmountMl),
                ["maintain"] = FormatAc(rx.MaintainAmount, rx.MaintainAmountMl),
                ["acSession"] = FormatAc(rx.AcPerSession, rx.AcPerSessionMl),
                ["dialyzer"] = OrDash(rx.Dialyzer),
                ["surfaceArea"] = FormatFloat(rx.DialyzerSurfaceArea),
                ["bloodFlow"] = FormatFloat(rx.BloodFlow),
                ["dialysateK"] = FormatFloat(rx.DialysateK),
                ["dialysateCa"] = FormatFloat(rx.DialysateCa),
                ["dialysateNa"] = FormatFloat(rx.DialysateNa),
                ["dialysateHco3"] = FormatFloat(rx.DialysateHco3),
                ["dialysateTemp"] = FormatFloat(rx.DialysateTemperature),
                ["dialysateFlow"] = FormatFloat(rx.DialysateFlowRate),
                ["note"] = OrDash(rx.Note),
            },
            ["vascular"] = new JsonObject
            {
                ["site"] = OrDash(vm.AvShunt.ShuntSite),
                ["route"] = OrDash(rx.BloodAccessRoute),
                ["aNeedle"] = FormatFloat(vm.AvShunt.ANeedleSize),
                ["vNeedle"] = FormatFloat(vm.AvShunt.VNeedleSize),
                ["catheterLength"] = FormatFloat(vm.AvShunt.CatheterLength),
                ["catheterType"] = FormatCatheterType(vm.AvShunt.CatheterType),
            },
            ["assessments"] = new JsonObject
            {
                ["preRe"] = ChecklistRows(preRe),
                ["post"] = ChecklistRows(postBody),
                ["carePlan"] = DataGridRows(carePlan, ["diagnosis", "intervention", "outcome"]),
                ["other"] = ChecklistRows(otherBody),
            },
            ["labs"] = new JsonObject
            {
                ["rows"] = KeyValueRows(labs),
            },
            ["dialysis"] = BuildDialysis(vm, showHdf, fixedLines.Dialysis),
            ["ufSummary"] = new JsonObject
            {
                ["nss"] = FormatMl(d.FlushNssTotal),
                ["extraFluid"] = FormatMl(d.ExtraFluid),
                ["totalUf"] = FormatMl(d.TotalUf ?? d.UfNet),
            },
            ["nurseRecords"] = TextRecordRows(vm.NurseRecords.Select(r => (r.Timestamp, r.Content)).ToList(), fixedLines.Nurse > 0 ? fixedLines.Nurse : 4),
            ["doctorRecords"] = TextRecordRows(vm.DoctorRecords.Select(r => (r.Timestamp, r.Content)).ToList(), fixedLines.Doctor > 0 ? fixedLines.Doctor : 2),
            ["medicineRecords"] = MedicineRows(vm, fixedLines.Medicine > 0 ? fixedLines.Medicine : 4),
            ["progressNotes"] = ProgressNoteRows(vm, fixedLines.ProgressNote > 0 ? fixedLines.ProgressNote : 3),
            ["footerChecklists"] = FooterChecklistRows(footerChecklists),
            ["prePostNotes"] = new JsonObject
            {
                ["pre"] = OrDash(prePostNotes?.PreHdContent),
                ["preSigner"] = OrDash(prePostNotes?.PreHdSigner),
                ["post"] = OrDash(prePostNotes?.PostHdContent),
                ["postSigner"] = OrDash(prePostNotes?.PostHdSigner),
            },
            ["postVitals"] = new JsonObject
            {
                ["bp"] = FormatBp(vm.PostVital?.Bps, vm.PostVital?.Bpd),
                ["pr"] = vm.PostVital?.Hr?.ToString(CultureInfo.InvariantCulture) ?? "—",
                ["rr"] = vm.PostVital?.Rr?.ToString(CultureInfo.InvariantCulture) ?? "—",
                ["bt"] = FormatFloat(vm.PostVital?.Temp),
                ["sat"] = FormatPercent(vm.PostVital?.SpO2),
            },
            ["avf"] = new JsonObject
            {
                ["rows"] = ChecklistRows(avf),
            },
            ["consent"] = new JsonObject
            {
                ["text"] = consent?.Content ?? "ผู้ป่วยให้ความยินยอมในการรักษา",
            },
            ["footer"] = new JsonObject
            {
                ["doctorName"] = !string.IsNullOrWhiteSpace(vm.DoctorName) ? $"( {vm.DoctorName} )" : "( ........................................ )",
                ["doctorRole"] = "Doctor",
                ["systemNote"] = "เอกสารนี้จัดทำโดยระบบ HemodialysisPro",
            },
        };
    }

    private static JsonObject BuildDialysis(HemosheetReportViewModel vm, bool showHdf, int fixedLineCount)
    {
        var minRows = fixedLineCount > 0 ? fixedLineCount : 10;
        var count = Math.Max(vm.DialysisRecords.Count, minRows);
        var rows = new JsonArray();
        var hd = new JsonArray();
        var hdf = new JsonArray();

        for (var i = 0; i < count; i++)
        {
            var rec = i < vm.DialysisRecords.Count ? vm.DialysisRecords[i] : null;
            var named = rec is null ? EmptyDialysisRow() : NamedDialysisRow(rec);
            rows.Add(named);

            var hdObj = new JsonObject
            {
                ["c0"] = named["time"]?.DeepClone(),
                ["c1"] = named["bp"]?.DeepClone(),
                ["c2"] = named["hr"]?.DeepClone(),
                ["c3"] = named["rr"]?.DeepClone(),
                ["c4"] = named["bfr"]?.DeepClone(),
                ["c5"] = named["vp"]?.DeepClone(),
                ["c6"] = named["tmp"]?.DeepClone(),
                ["c7"] = named["dc"]?.DeepClone(),
                ["c8"] = named["nss"]?.DeepClone(),
                ["c9"] = named["ufr"]?.DeepClone(),
                ["c10"] = named["totalUf"]?.DeepClone(),
                ["c11"] = named["note"]?.DeepClone(),
            };
            foreach (var kv in named)
                hdObj[kv.Key] = kv.Value?.DeepClone();
            hd.Add(hdObj);

            var hdfObj = new JsonObject
            {
                ["c0"] = named["time"]?.DeepClone(),
                ["c1"] = named["bp"]?.DeepClone(),
                ["c2"] = named["hr"]?.DeepClone(),
                ["c3"] = named["rr"]?.DeepClone(),
                ["c4"] = named["bfr"]?.DeepClone(),
                ["c5"] = named["vp"]?.DeepClone(),
                ["c6"] = named["subTotal"]?.DeepClone(),
                ["c7"] = named["subRate"]?.DeepClone(),
                ["c8"] = named["tmp"]?.DeepClone(),
                ["c9"] = named["dc"]?.DeepClone(),
                ["c10"] = named["nss"]?.DeepClone(),
                ["c11"] = named["ufr"]?.DeepClone(),
                ["c12"] = named["totalUf"]?.DeepClone(),
                ["c13"] = named["note"]?.DeepClone(),
            };
            foreach (var kv in named)
                hdfObj[kv.Key] = kv.Value?.DeepClone();
            hdf.Add(hdfObj);
        }

        return new JsonObject
        {
            ["showHd"] = !showHdf,
            ["showHdf"] = showHdf,
            ["rows"] = rows,
            ["hdRows"] = hd,
            ["hdfRows"] = hdf,
        };
    }

    private static JsonObject NamedDialysisRow(HemosheetDialysisRecordViewModel rec)
    {
        var hdVals = HemosheetDialysisColumns.CellValues(rec, false);
        var hdfVals = HemosheetDialysisColumns.CellValues(rec, true);
        return new JsonObject
        {
            ["time"] = OrBlankDash(hdVals[0]),
            ["bp"] = OrBlankDash(hdVals[1]),
            ["map"] = OrBlankDash(hdVals[2]),
            ["pulse"] = OrBlankDash(hdVals[3]),
            ["hr"] = OrBlankDash(hdVals[3]),
            ["ebfr"] = OrBlankDash(hdVals[4]),
            ["bfr"] = OrBlankDash(hdVals[4]),
            ["ap"] = OrBlankDash(hdVals[5]),
            ["vp"] = OrBlankDash(hdVals[6]),
            ["subTotal"] = OrBlankDash(hdfVals[7]),
            ["subRate"] = OrBlankDash(hdfVals[8]),
            ["tmp"] = OrBlankDash(hdVals[7]),
            ["cond"] = OrBlankDash(hdVals[8]),
            ["dc"] = OrBlankDash(hdVals[8]),
            ["ufr"] = OrBlankDash(hdVals[9]),
            ["ufRate"] = OrBlankDash(hdVals[9]),
            ["totalUf"] = OrBlankDash(hdVals[10]),
            ["ufTotal"] = OrBlankDash(hdVals[10]),
            ["rr"] = rec.Rr is null ? "—" : ThaiUrData.Num(rec.Rr),
            ["nss"] = rec.Nss is null ? "—" : ThaiUrData.Num(rec.Nss),
            ["note"] = string.IsNullOrWhiteSpace(rec.Note) ? "—" : rec.Note,
            ["timestamp"] = rec.Timestamp?.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture) ?? "",
        };
    }

    private static JsonObject EmptyDialysisRow() => new()
    {
        ["time"] = "—",
        ["bp"] = "—",
        ["map"] = "—",
        ["pulse"] = "—",
        ["hr"] = "—",
        ["ebfr"] = "—",
        ["bfr"] = "—",
        ["ap"] = "—",
        ["vp"] = "—",
        ["subTotal"] = "—",
        ["subRate"] = "—",
        ["tmp"] = "—",
        ["cond"] = "—",
        ["dc"] = "—",
        ["ufr"] = "—",
        ["ufRate"] = "—",
        ["totalUf"] = "—",
        ["ufTotal"] = "—",
        ["rr"] = "—",
        ["nss"] = "—",
        ["note"] = "—",
        ["timestamp"] = "",
    };

    private static JsonArray ChecklistRows(ChecklistTableReportBlock? block)
    {
        var arr = new JsonArray();
        if (block is null) return arr;
        foreach (var row in block.Rows)
        {
            arr.Add(new JsonObject
            {
                ["topic"] = row.Count > 0 ? CellText(row[0]) : "—",
                ["col1"] = row.Count > 1 ? CellText(row[1]) : "—",
                ["col2"] = row.Count > 2 ? CellText(row[2]) : "—",
            });
        }
        return arr;
    }

    private static JsonArray DataGridRows(DataGridReportBlock? block, string[] keys)
    {
        var arr = new JsonArray();
        if (block is null) return arr;
        foreach (var row in block.Rows)
        {
            var o = new JsonObject();
            for (var i = 0; i < keys.Length; i++)
                o[keys[i]] = i < row.Count ? row[i] : "—";
            arr.Add(o);
        }
        return arr;
    }

    private static JsonArray KeyValueRows(KeyValueTableReportBlock? block)
    {
        var arr = new JsonArray();
        if (block is null) return arr;
        foreach (var kv in block.Rows)
        {
            arr.Add(new JsonObject
            {
                ["name"] = kv.Label,
                ["value"] = kv.Value,
            });
        }
        return arr;
    }

    private static JsonArray TextRecordRows(IReadOnlyList<(DateTime? Timestamp, string? Content)> records, int minRows)
    {
        var arr = new JsonArray();
        var count = Math.Max(records.Count, Math.Max(1, minRows));
        for (var i = 0; i < count; i++)
        {
            var r = i < records.Count ? records[i] : (null, null);
            arr.Add(new JsonObject
            {
                ["time"] = r.Item1.HasValue ? FormatDateTime(r.Item1) : "—",
                ["content"] = OrDash(r.Item2),
            });
        }
        return arr;
    }

    private static JsonArray MedicineRows(HemosheetReportViewModel vm, int minRows)
    {
        var arr = new JsonArray();
        var count = Math.Max(vm.MedicineRecords.Count, Math.Max(1, minRows));
        for (var i = 0; i < count; i++)
        {
            var r = i < vm.MedicineRecords.Count ? vm.MedicineRecords[i] : null;
            arr.Add(new JsonObject
            {
                ["time"] = r is null ? "—" : FormatDateTime(r.Timestamp),
                ["name"] = OrDash(r?.MedicineName),
                ["route"] = OrDash(r?.Route),
                ["quantity"] = r is null ? "—" : FormatFloat(r.Quantity),
            });
        }
        return arr;
    }

    private static JsonArray ProgressNoteRows(HemosheetReportViewModel vm, int minRows)
    {
        var arr = new JsonArray();
        var count = Math.Max(vm.ProgressNotes.Count, Math.Max(1, minRows));
        for (var i = 0; i < count; i++)
        {
            var r = i < vm.ProgressNotes.Count ? vm.ProgressNotes[i] : null;
            arr.Add(new JsonObject
            {
                ["focus"] = OrDash(r?.Focus),
                ["a"] = OrDash(r?.A),
                ["i"] = OrDash(r?.I),
                ["e"] = OrDash(r?.E),
            });
        }
        return arr;
    }

    private static JsonArray FooterChecklistRows(ChecklistClusterReportBlock? cluster)
    {
        var arr = new JsonArray();
        if (cluster is null) return arr;
        foreach (var tbl in cluster.Tables)
        {
            var summary = string.Join(", ", tbl.Rows
                .Where(r => r.Count > 0)
                .Select(r =>
                {
                    var t0 = CellText(r[0]);
                    var t1 = r.Count > 1 ? CellText(r[1]) : "";
                    return !string.IsNullOrWhiteSpace(t1) && t1 != "—" ? $"{t0} ({t1})" : t0;
                }));
            arr.Add(new JsonObject
            {
                ["group"] = tbl.Title ?? "—",
                ["items"] = string.IsNullOrWhiteSpace(summary) ? "—" : summary,
            });
        }
        return arr;
    }

    public static IEnumerable<(string Path, string Description)> Descriptions()
    {
        yield return ("rama.show.subHeader", "แสดงแถบ Diagnosis / Drug Allergy");
        yield return ("rama.show.avPanel", "แสดงตาราง Vascular Access (AV Fistula)");
        yield return ("rama.show.cathPanel", "แสดงตาราง Vascular Access (Perm Cath)");
        yield return ("rama.show.labs", "แสดงตาราง Lab เมื่อมีผลตรวจ");
        yield return ("rama.show.consent", "แสดงข้อความความยินยอม (RAMA)");
        yield return ("rama.dialysis.showHd", "true เมื่อเป็น HD (ไม่มีคอลัมน์ Substitute)");
        yield return ("rama.dialysis.showHdf", "true เมื่อเป็น HDF (มีคอลัมน์ Substitute total / rate)");
        yield return ("rama.dialysis.hdRows", "แถวบันทึกระหว่างฟอก RAMA HD (รองรับทั้ง named fields และ c0..c11)");
        yield return ("rama.dialysis.hdfRows", "แถวบันทึกระหว่างฟอก RAMA HDF (รองรับทั้ง named fields และ c0..c13)");
        yield return ("rama.nurseRecords", "ตารางบันทึกพยาบาล (time, content)");
        yield return ("rama.doctorRecords", "ตารางบันทึกแพทย์ (time, content)");
        yield return ("rama.medicineRecords", "ตารางยาระหว่างฟอก (time, name, route, quantity)");
        yield return ("rama.progressNotes", "ตาราง Progress Note (focus, a, i, e)");
    }

    private static string CellText(ChecklistCellValue cell) => cell switch
    {
        ChecklistTextCell t => string.IsNullOrWhiteSpace(t.Text) ? "—" : t.Text,
        ChecklistCheckboxCell c => c.Checked
            ? (string.IsNullOrWhiteSpace(c.Label) ? "✓" : $"✓ {c.Label}")
            : (string.IsNullOrWhiteSpace(c.Label) ? "☐" : $"☐ {c.Label}"),
        _ => "—",
    };

    private static bool IsEnabled(IReadOnlyDictionary<string, bool> features, string key) =>
        features.TryGetValue(key, out var v) && v;

    private static string OrDash(string? s) => string.IsNullOrWhiteSpace(s) ? "—" : s.Trim();

    private static string OrBlankDash(string? s) => string.IsNullOrWhiteSpace(s) || s == "-" ? "—" : s.Trim();

    private static string FormatFloat(float? v) => v.HasValue ? v.Value.ToString("0.##", CultureInfo.InvariantCulture) : "—";

    private static string FormatDate(DateTime? d) => d.HasValue ? d.Value.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) : "—";

    private static string FormatDateTime(DateTime? d) => d.HasValue ? d.Value.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture) : "—";

    private static string FormatBp(int? bps, int? bpd) => bps.HasValue || bpd.HasValue ? $"{bps}/{bpd}" : "—";

    private static string FormatPercent(float? v) => v.HasValue ? $"{v.Value:0.#}%" : "—";

    private static string FormatMl(float? v) => v.HasValue ? $"{v.Value:0.#} ml" : "0 ml";

    private static string FormatAc(float? amount, float? amountMl) =>
        amountMl.HasValue ? $"{FormatFloat(amountMl)} ml" : FormatFloat(amount);

    private static string FormatCatheterType(int? t) => t switch
    {
        null => "—",
        0 => "Temporary",
        1 => "Permanent",
        _ => t.Value.ToString(CultureInfo.InvariantCulture),
    };
}
