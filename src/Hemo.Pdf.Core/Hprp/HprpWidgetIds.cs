using Hemo.Pdf.Core.Models.Hemosheet;

namespace Hemo.Pdf.Core.Hprp;

/// <summary>
/// Named engine widgets. New visual primitives still require a C# rebuild;
/// <c>.hprp</c> files may only reference ids in this catalog.
/// </summary>
public static class HprpWidgetIds
{
    public const string ThaiUrHeader = "thaiur.header";
    public const string ClinicalHctEpoAnnualTable = "clinical.hct-epo-annual-table";
    public const string ClinicalHctEpoCopay = "clinical.hct-epo-copay";
    public const string ClinicalEpoDrugTable = "clinical.epo-drug-table";
    public const string ClinicalSoapTable = "clinical.soap-table";
    public const string ClinicalPrescriptionColumns = "clinical.prescription-columns";
    public const string ClinicalChecklistPatient = "clinical.checklist-patient";
    public const string ClinicalChecklistGrid = "clinical.checklist-grid";
    public const string ClinicalChecklistTextNotes = "clinical.checklist-text-notes";
    public const string ClinicalConsentNarrative = "clinical.consent-narrative";

    public const string HemosheetSubHeaderBar = "hemosheet.sub-header-bar";
    public const string HemosheetPatient = "hemosheet.patient";
    public const string HemosheetSessionMeta = "hemosheet.session-meta";
    public const string HemosheetPredialysis = "hemosheet.predialysis";
    public const string HemosheetVascularAccess = "hemosheet.vascular-access";
    public const string HemosheetAssessmentPreRe = "hemosheet.assessment-pre-re";
    public const string HemosheetAssessmentRe = "hemosheet.assessment-re";
    public const string HemosheetAssessmentPost = "hemosheet.assessment-post";
    public const string HemosheetNursingCarePlan = "hemosheet.nursing-care-plan";
    public const string HemosheetAssessmentOther = "hemosheet.assessment-other";
    public const string HemosheetLabs = "hemosheet.labs";
    public const string HemosheetDialysisRecords = "hemosheet.dialysis-records";
    public const string HemosheetUfSummary = "hemosheet.uf-summary";
    public const string HemosheetNurseRecords = "hemosheet.nurse-records";
    public const string HemosheetDoctorRecords = "hemosheet.doctor-records";
    public const string HemosheetMedicineRecords = "hemosheet.medicine-records";
    public const string HemosheetProgressNotes = "hemosheet.progress-notes";
    public const string HemosheetFooterChecklists = "hemosheet.footer-checklists";
    public const string HemosheetPrePostHdNotes = "hemosheet.pre-post-hd-notes";
    public const string HemosheetPostVitals = "hemosheet.post-vitals";
    public const string HemosheetAvfAssessment = "hemosheet.avf-assessment";
    public const string HemosheetConsent = "hemosheet.consent";

    // Phase 5 (option A): clinical-03 Default form sections wrapped as designer dense widgets
    // (variant default-designer). Same C# pixels as DefaultHemosheetForm, placed by the designer.
    public const string HemosheetDefaultHeader = "hemosheet-default.header";
    public const string HemosheetDefaultTopBand = "hemosheet-default.top-band";
    public const string HemosheetDefaultDialysis = "hemosheet-default.dialysis";
    public const string HemosheetDefaultVitals = "hemosheet-default.vitals";
    public const string HemosheetDefaultFluidSummary = "hemosheet-default.fluid-summary";
    public const string HemosheetDefaultFooter = "hemosheet-default.footer";

    /// <summary>clinical-03 Default form sections in print order (default-designer variant).</summary>
    public static readonly IReadOnlyList<string> HemosheetDefaultFormWidgets =
    [
        HemosheetDefaultHeader,
        HemosheetDefaultTopBand,
        HemosheetDefaultDialysis,
        HemosheetDefaultVitals,
        HemosheetDefaultFluidSummary,
        HemosheetDefaultFooter,
    ];

    // Phase 5: clinical-03 ThaiUr form sections (variant thaiur-designer).
    public const string HemosheetThaiUrHeader = "hemosheet-thaiur.header";
    public const string HemosheetThaiUrTopBand = "hemosheet-thaiur.top-band";
    public const string HemosheetThaiUrNursingPlan = "hemosheet-thaiur.nursing-plan";
    public const string HemosheetThaiUrDialysis = "hemosheet-thaiur.dialysis";
    public const string HemosheetThaiUrFooter = "hemosheet-thaiur.footer";

    /// <summary>clinical-03 ThaiUr form sections in print order (thaiur-designer variant).</summary>
    public static readonly IReadOnlyList<string> HemosheetThaiUrFormWidgets =
    [
        HemosheetThaiUrHeader,
        HemosheetThaiUrTopBand,
        HemosheetThaiUrNursingPlan,
        HemosheetThaiUrDialysis,
        HemosheetThaiUrFooter,
    ];

    // HEM-1074 Rama variant: clinical-03 Rama block-planner sections as designer dense widgets
    // (variant rama-designer). Each widget prints the same planner section(s) as the C# `rama`
    // variant (same `when` rules); page-header / page-footer are the report header / footer.
    public const string HemosheetRamaPrefix = "hemosheet-rama.";
    public const string HemosheetRamaPageHeader = "hemosheet-rama.page-header";
    public const string HemosheetRamaSubHeaderBar = "hemosheet-rama.sub-header-bar";
    public const string HemosheetRamaPatient = "hemosheet-rama.patient";
    public const string HemosheetRamaSessionMeta = "hemosheet-rama.session-meta";
    public const string HemosheetRamaPredialysis = "hemosheet-rama.predialysis";
    public const string HemosheetRamaVascularAccess = "hemosheet-rama.vascular-access";
    public const string HemosheetRamaAssessmentPreRe = "hemosheet-rama.assessment-pre-re";
    public const string HemosheetRamaAssessmentPost = "hemosheet-rama.assessment-post";
    public const string HemosheetRamaNursingCarePlan = "hemosheet-rama.nursing-care-plan";
    public const string HemosheetRamaAssessmentOther = "hemosheet-rama.assessment-other";
    public const string HemosheetRamaLabs = "hemosheet-rama.labs";
    public const string HemosheetRamaDialysis = "hemosheet-rama.dialysis-records";
    public const string HemosheetRamaUfSummary = "hemosheet-rama.uf-summary";
    public const string HemosheetRamaNurseRecords = "hemosheet-rama.nurse-records";
    public const string HemosheetRamaDoctorRecords = "hemosheet-rama.doctor-records";
    public const string HemosheetRamaMedicineRecords = "hemosheet-rama.medicine-records";
    public const string HemosheetRamaProgressNotes = "hemosheet-rama.progress-notes";
    public const string HemosheetRamaFooterChecklists = "hemosheet-rama.footer-checklists";
    public const string HemosheetRamaPrePostHdNotes = "hemosheet-rama.pre-post-hd-notes";
    public const string HemosheetRamaPostVitals = "hemosheet-rama.post-vitals";
    public const string HemosheetRamaAvfAssessment = "hemosheet-rama.avf-assessment";
    public const string HemosheetRamaConsent = "hemosheet-rama.consent";
    public const string HemosheetRamaPageFooter = "hemosheet-rama.page-footer";

    /// <summary>clinical-03 Rama sections in print order (rama-designer variant).</summary>
    public static readonly IReadOnlyList<string> HemosheetRamaFormWidgets =
    [
        HemosheetRamaPageHeader,
        HemosheetRamaSubHeaderBar,
        HemosheetRamaPatient,
        HemosheetRamaSessionMeta,
        HemosheetRamaPredialysis,
        HemosheetRamaVascularAccess,
        HemosheetRamaAssessmentPreRe,
        HemosheetRamaAssessmentPost,
        HemosheetRamaNursingCarePlan,
        HemosheetRamaAssessmentOther,
        HemosheetRamaLabs,
        HemosheetRamaDialysis,
        HemosheetRamaUfSummary,
        HemosheetRamaNurseRecords,
        HemosheetRamaDoctorRecords,
        HemosheetRamaMedicineRecords,
        HemosheetRamaProgressNotes,
        HemosheetRamaFooterChecklists,
        HemosheetRamaPrePostHdNotes,
        HemosheetRamaPostVitals,
        HemosheetRamaAvfAssessment,
        HemosheetRamaConsent,
        HemosheetRamaPageFooter,
    ];

    public static bool IsHemosheetFormWidget(string? id) =>
        !string.IsNullOrWhiteSpace(id)
        && id.Trim().StartsWith("hemosheet-", StringComparison.OrdinalIgnoreCase)
        && All.Contains(id.Trim());

    public static readonly IReadOnlySet<string> BlockTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "field-grid",
        "key-value-table",
        "data-grid",
        "text",
        "signature",
        "patient-info",
        "row",
        "column-stack",
    };

    public static bool IsBlockType(string? type) =>
        !string.IsNullOrWhiteSpace(type) && BlockTypes.Contains(type.Trim());

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ThaiUrHeader,
        ClinicalHctEpoAnnualTable,
        ClinicalHctEpoCopay,
        ClinicalEpoDrugTable,
        ClinicalSoapTable,
        ClinicalPrescriptionColumns,
        ClinicalChecklistPatient,
        ClinicalChecklistGrid,
        ClinicalChecklistTextNotes,
        ClinicalConsentNarrative,
        HemosheetSubHeaderBar,
        HemosheetPatient,
        HemosheetSessionMeta,
        HemosheetPredialysis,
        HemosheetVascularAccess,
        HemosheetAssessmentPreRe,
        HemosheetAssessmentRe,
        HemosheetAssessmentPost,
        HemosheetNursingCarePlan,
        HemosheetAssessmentOther,
        HemosheetLabs,
        HemosheetDialysisRecords,
        HemosheetUfSummary,
        HemosheetNurseRecords,
        HemosheetDoctorRecords,
        HemosheetMedicineRecords,
        HemosheetProgressNotes,
        HemosheetFooterChecklists,
        HemosheetPrePostHdNotes,
        HemosheetPostVitals,
        HemosheetAvfAssessment,
        HemosheetConsent,
        HemosheetDefaultHeader,
        HemosheetDefaultTopBand,
        HemosheetDefaultDialysis,
        HemosheetDefaultVitals,
        HemosheetDefaultFluidSummary,
        HemosheetDefaultFooter,
        HemosheetThaiUrHeader,
        HemosheetThaiUrTopBand,
        HemosheetThaiUrNursingPlan,
        HemosheetThaiUrDialysis,
        HemosheetThaiUrFooter,
        HemosheetRamaPageHeader,
        HemosheetRamaSubHeaderBar,
        HemosheetRamaPatient,
        HemosheetRamaSessionMeta,
        HemosheetRamaPredialysis,
        HemosheetRamaVascularAccess,
        HemosheetRamaAssessmentPreRe,
        HemosheetRamaAssessmentPost,
        HemosheetRamaNursingCarePlan,
        HemosheetRamaAssessmentOther,
        HemosheetRamaLabs,
        HemosheetRamaDialysis,
        HemosheetRamaUfSummary,
        HemosheetRamaNurseRecords,
        HemosheetRamaDoctorRecords,
        HemosheetRamaMedicineRecords,
        HemosheetRamaProgressNotes,
        HemosheetRamaFooterChecklists,
        HemosheetRamaPrePostHdNotes,
        HemosheetRamaPostVitals,
        HemosheetRamaAvfAssessment,
        HemosheetRamaConsent,
        HemosheetRamaPageFooter,
    };

    public static bool TryMapHemosheetSection(string widgetId, out HemosheetSectionId sectionId)
    {
        sectionId = widgetId.ToLowerInvariant() switch
        {
            HemosheetSubHeaderBar => HemosheetSectionId.SubHeaderBar,
            HemosheetPatient => HemosheetSectionId.Patient,
            HemosheetSessionMeta => HemosheetSectionId.SessionMeta,
            HemosheetPredialysis => HemosheetSectionId.Predialysis,
            HemosheetVascularAccess => HemosheetSectionId.VascularAccess,
            HemosheetAssessmentPreRe => HemosheetSectionId.AssessmentPreRe,
            HemosheetAssessmentRe => HemosheetSectionId.AssessmentRe,
            HemosheetAssessmentPost => HemosheetSectionId.AssessmentPost,
            HemosheetNursingCarePlan => HemosheetSectionId.NursingCarePlan,
            HemosheetAssessmentOther => HemosheetSectionId.AssessmentOther,
            HemosheetLabs => HemosheetSectionId.Labs,
            HemosheetDialysisRecords => HemosheetSectionId.DialysisRecords,
            HemosheetUfSummary => HemosheetSectionId.UfSummary,
            HemosheetNurseRecords => HemosheetSectionId.NurseRecords,
            HemosheetDoctorRecords => HemosheetSectionId.DoctorRecords,
            HemosheetMedicineRecords => HemosheetSectionId.MedicineRecords,
            HemosheetProgressNotes => HemosheetSectionId.ProgressNotes,
            HemosheetFooterChecklists => HemosheetSectionId.FooterChecklists,
            HemosheetPrePostHdNotes => HemosheetSectionId.PrePostHdNotes,
            HemosheetPostVitals => HemosheetSectionId.PostVitals,
            HemosheetAvfAssessment => HemosheetSectionId.AvfAssessment,
            HemosheetConsent => HemosheetSectionId.Consent,
            _ => (HemosheetSectionId)(-1),
        };

        return (int)sectionId >= 0;
    }
}
