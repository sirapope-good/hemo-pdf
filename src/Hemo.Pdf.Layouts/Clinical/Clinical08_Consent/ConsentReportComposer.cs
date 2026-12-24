using System.Text.Json;
using Hemo.Pdf.Core.Abstractions;
using Hemo.Pdf.Core.Context;
using Hemo.Pdf.Core.Hprp;
using Hemo.Pdf.Core.Models;
using Hemo.Pdf.Core.Models.Clinical;
using Hemo.Pdf.Layouts.Designer;
using Hemo.Pdf.Layouts.Hprp;
using Hemo.Pdf.Rendering;
using Hemo.Pdf.Sections;
using Hemo.Pdf.Sections.Helpers;
using Hemo.Pdf.Sections.ThaiUr;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;

namespace Hemo.Pdf.Layouts.Clinical.Clinical08_Consent;

/// <summary>
/// Consent under the shared ThaiUr header + narrative content frame
/// (<see cref="NarrativeLayout"/>). Designer packs use
/// <see cref="DesignerPageComposer"/> (header + dense intro/closing + Word-lite
/// <c>narrative</c> for body paragraphs). Intro / signatures stay C#.
/// </summary>
public sealed class ConsentReportComposer : ILayoutComposer
{
    private const string Ellipsis = "...";
    private const float LineHeight = NarrativeLayout.LineHeight;
    private readonly IHprpTemplateStore? _templates;
    private readonly IHprpTablePresetCatalog? _presets;
    private readonly IHprpHeaderPresetCatalog? _headerPresets;

    public ConsentReportComposer(IHprpTemplateStore? templates = null)
        : this(templates, null, null)
    {
    }

    public ConsentReportComposer(
        IHprpTemplateStore? templates,
        IHprpTablePresetCatalog? presets,
        IHprpHeaderPresetCatalog? headerPresets)
    {
        _templates = templates;
        _presets = presets;
        _headerPresets = headerPresets;
    }

    public object Compose(object dataModel, PdfReportContext context)
    {
        var vm = (ConsentReportViewModel)dataModel;
        var package = HprpLayoutPlan.TryGetPackage(_templates, context);

        if (package is not null && HprpLayoutModes.IsDesigner(package.Manifest))
        {
            JsonElement? data = context.Data is JsonElement je ? je : null;
            var designerVm = DesignerCanvasViewModel.FromPackage(
                package,
                data,
                HprpLabelResolver.Resolve(_templates, context, vm.Language),
                _presets?.LoadAll(),
                _headerPresets?.LoadAll(),
                boundModel: vm);
            return DesignerPageComposer.Compose(designerVm, context);
        }

        var page = HprpPageLayout.FromPackage(
            package,
            HprpPageFallback.Uniform(HemosheetThaiUrStyle.PageMarginMm));
        var overlay = HprpLabelResolver.Resolve(_templates, context, vm.Language);
        var labels = ConsentReportLabels.For(vm.Language, overlay);
        var headerWidget = HprpLayoutPlan.ResolveHeaderWidget(
            package,
            HprpWidgetIds.ThaiUrHeader,
            HprpClinicalWidgetSets.ConsentHeaderAllowed);
        var bodyNodes = HprpLayoutPlan.ResolveNodes(
            package,
            HprpClinicalWidgetSets.ConsentBodyDefault,
            HprpClinicalWidgetSets.ConsentBodyAllowed,
            includeHeader: false);

        return HprpQuestPages.Create(
            page,
            header: null,
            content: c => ComposeContent(c, vm, labels, overlay, headerWidget, bodyNodes, context),
            footer: null);
    }

    /// <summary>
    /// Dense designer / absolute host entry — framed consent chrome (no page header).
    /// <paramref name="contentMode"/>: <c>full</c> (default), <c>intro</c>, or <c>closing</c>.
    /// Body paragraphs belong on a designer <c>narrative</c> element when mode is not full.
    /// </summary>
    public static void ComposeDenseNarrative(
        IContainer container,
        ConsentReportViewModel vm,
        string? contentMode = null)
    {
        var labels = ConsentReportLabels.For(vm.Language);
        var isTreatment = !string.Equals(vm.Type, "PDPA", StringComparison.OrdinalIgnoreCase);
        var isEn = string.Equals(vm.Language, "en", StringComparison.OrdinalIgnoreCase);
        var bodyFont = isEn ? 10.5f : 11f;
        var mode = (contentMode ?? "full").Trim().ToLowerInvariant();
        // Designer intro/closing sit inside page.contentBorder — do not draw a second box.
        if (mode is "intro" or "closing")
        {
            container.Padding(NarrativeLayout.FramePaddingMm, Unit.Millimetre)
                .Element(c => ComposeFramedBody(c, vm, labels, isTreatment, bodyFont, mode));
            return;
        }

        NarrativeLayout.Frame(container, c => ComposeFramedBody(c, vm, labels, isTreatment, bodyFont, mode));
    }

    private static void ComposeContent(
        IContainer container,
        ConsentReportViewModel vm,
        ConsentReportLabels labels,
        IReadOnlyDictionary<string, string> overlay,
        string headerWidget,
        IReadOnlyList<HprpLayoutNode> bodyNodes,
        PdfReportContext context)
    {
        var isEn = string.Equals(vm.Language, "en", StringComparison.OrdinalIgnoreCase);
        var isTreatment = !string.Equals(vm.Type, "PDPA", StringComparison.OrdinalIgnoreCase);
        var bodyFont = isEn ? 10.5f : 11f;

        Action<IContainer> header = string.Equals(
            headerWidget,
            HprpWidgetIds.ThaiUrHeader,
            StringComparison.OrdinalIgnoreCase)
            ? c => ThaiUrReportHeader.Compose(c, vm.Header, labels.HeaderTitle(isTreatment))
            : _ => { };

        var bodyHandlers = new Dictionary<string, Action<IContainer>>(StringComparer.OrdinalIgnoreCase)
        {
            [HprpWidgetIds.ClinicalConsentNarrative] = c =>
                ComposeFramedBody(c, vm, labels, isTreatment, bodyFont),
        };

        NarrativeLayout.Compose(
            container,
            header,
            body =>
            {
                body.Column(col =>
                {
                    col.Spacing(0);
                    HprpWidgetDispatch.ComposeColumn(
                        col,
                        bodyNodes,
                        bodyHandlers,
                        node => HprpGenericBlockComposer.TryCreateDrawer(
                            node,
                            context.Data,
                            overlay,
                            context));
                });
            });
    }

    private static void ComposeFramedBody(
        IContainer container,
        ConsentReportViewModel vm,
        ConsentReportLabels labels,
        bool isTreatment,
        float bodyFont,
        string mode = "full")
    {
        var includeIntro = mode is "full" or "intro";
        var includeBody = mode is "full";
        var includeClosing = mode is "full" or "closing";

        container.Column(col =>
        {
            col.Spacing(0);

            if (includeIntro)
            {
                if (isTreatment)
                {
                    col.Item().Element(c => ComposeTreatmentIntro(c, vm, labels, bodyFont));
                }
                else
                {
                    col.Item().Element(c => ComposeDocumentTitle(c, vm.Title));
                    col.Item().PaddingTop(8).Element(c => ComposePdpaIntro(c, vm, labels, bodyFont));
                }
            }

            if (includeBody)
                col.Item().PaddingTop(10).Element(c => ComposeBody(c, vm, bodyFont));

            if (includeClosing)
            {
                col.Item().PaddingTop(includeIntro || includeBody ? 16 : 0).ShowEntire().Element(c =>
                    ComposeClosing(c, vm, labels, isTreatment));
            }
        });
    }

    /// <summary>Full document name, centered at the top of the content frame (smaller than the header title, bold).</summary>
    private static void ComposeDocumentTitle(IContainer container, string title)
    {
        var lines = (title ?? string.Empty)
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim())
            .Where(line => line.Length > 0)
            .ToArray();
        if (lines.Length == 0)
        {
            return;
        }

        container.Column(col =>
        {
            col.Spacing(1);
            foreach (var line in lines)
            {
                col.Item().AlignCenter().Text(line).FontSize(13f).Bold().LineHeight(1.25f);
            }
        });
    }

    private static void ComposeClosing(
        IContainer container,
        ConsentReportViewModel vm,
        ConsentReportLabels labels,
        bool isTreatment)
    {
        container.Column(col =>
        {
            col.Spacing(0);
            col.Item().Element(c => ComposeSignatures(c, vm, labels, isTreatment));

            if (!isTreatment || vm.ExpiryMonths <= 0)
                return;

            col.Item().PaddingTop(12).Column(note =>
            {
                note.Spacing(2);
                note.Item().Text(labels.ValidityNote(vm.ExpiryMonths)).FontSize(9.5f);
                note.Item().Text(
                    vm.SkeletonExample
                        ? labels.SkeletonValidityRangeLine()
                        : labels.ValidityRangeLine(vm.SignedDate, vm.ExpiryDate))
                    .FontSize(9.5f);
            });
        });
    }

    /// <summary>Paper #08 blocks A–D: signer line, roles, patient-of-rep, reasons.</summary>
    private static void ComposeTreatmentIntro(
        IContainer container,
        ConsentReportViewModel vm,
        ConsentReportLabels labels,
        float bodyFont)
    {
        var skeleton = vm.SkeletonExample;
        var signerName = skeleton
            ? null
            : (string.IsNullOrWhiteSpace(vm.SignedByName) ? vm.PatientName : vm.SignedByName);
        var signerAge = skeleton || vm.IsRepresentative
            ? null
            : vm.PatientAge?.ToString();
        var gender = skeleton ? null : vm.PatientGender;
        var signerTitleGender = vm.IsRepresentative || skeleton ? null : gender;
        var asPatient = !skeleton && !vm.IsRepresentative;
        var asRep = !skeleton && vm.IsRepresentative;

        container.Column(col =>
        {
            // A) ข้าพเจ้า นาย / นาง / นางสาว … อายุ … ปี
            col.Item().Text(t =>
            {
                t.DefaultTextStyle(x => x.FontSize(bodyFont).LineHeight(LineHeight));
                t.Span(labels.IAm + " ");
                ComposeAdultTitles(t, labels, signerTitleGender);
                t.Span(" ");
                t.Span(Blank(signerName, Ellipsis)).SemiBold();
                t.Span($" {labels.AgePrefix} {Blank(signerAge, Ellipsis)} {labels.AgeUnit}");
            });

            // B) เป็นผู้ป่วย / ผู้มีอำนาจ…เกี่ยวข้องเป็น … ของผู้ป่วยชื่อ
            col.Item().PaddingTop(8).Row(row =>
            {
                row.AutoItem().Element(c => ComposeChoice(c, labels.AsPatient, asPatient, bodyFont));
            });

            col.Item().PaddingTop(6).Row(row =>
            {
                row.AutoItem().Element(c =>
                    ComposeChoice(c, labels.AsRepresentative, asRep, bodyFont));
                row.ConstantItem(6);
                row.RelativeItem().AlignMiddle().Text(t =>
                {
                    t.DefaultTextStyle(x => x.FontSize(bodyFont).LineHeight(LineHeight));
                    t.Span(Blank(skeleton ? null : vm.Relationship, "........................"));
                    t.Span($" {labels.OfPatientNamed}");
                });
            });

            // C) patient name line
            col.Item().PaddingTop(6).Text(t =>
            {
                t.DefaultTextStyle(x => x.FontSize(bodyFont).LineHeight(LineHeight));
                ComposeChildAndAdultTitles(t, labels, asRep ? gender : null);
                t.Span(" ");
                if (asRep)
                {
                    t.Span(Blank(vm.PatientName, Ellipsis)).SemiBold();
                    t.Span($" {labels.AgePrefix} {Blank(vm.PatientAge?.ToString(), Ellipsis)} {labels.AgeUnit}");
                }
                else
                {
                    t.Span($"{Ellipsis} {labels.AgePrefix} {Ellipsis} {labels.AgeUnit}");
                }
            });

            // D) reasons for representation
            col.Item().PaddingTop(8).Text(labels.RepresentativeReasonIntro).FontSize(bodyFont).LineHeight(LineHeight);

            var reasonMinor = asRep && vm.ReasonMinor;
            var reasonUnconscious = asRep && vm.ReasonUnconscious;
            var reasonOther = asRep && vm.ReasonOther;
            col.Item().PaddingTop(4).PaddingLeft(12)
                .Element(c => ComposeChoice(c, labels.ReasonMinor, reasonMinor, bodyFont));
            col.Item().PaddingTop(4).PaddingLeft(12)
                .Element(c => ComposeChoice(c, labels.ReasonUnconscious, reasonUnconscious, bodyFont));
            col.Item().PaddingTop(4).PaddingLeft(12).Row(row =>
            {
                row.AutoItem().Element(c => ComposeChoice(c, labels.ReasonOther, reasonOther, bodyFont));
                row.ConstantItem(6);
                row.RelativeItem().AlignMiddle()
                    .Text(Blank(skeleton || !reasonOther ? null : vm.RepresentativeReasonOther, "................................................"))
                    .FontSize(bodyFont);
            });
        });
    }

    private static void ComposePdpaIntro(
        IContainer container,
        ConsentReportViewModel vm,
        ConsentReportLabels labels,
        float bodyFont)
    {
        var skeleton = vm.SkeletonExample;
        var age = skeleton ? Ellipsis : (vm.PatientAge?.ToString() ?? Ellipsis);
        var name = skeleton
            ? Ellipsis
            : (string.IsNullOrWhiteSpace(vm.SignedByName) ? vm.PatientName : vm.SignedByName);
        var asPatient = !skeleton && !vm.IsRepresentative;
        var asRep = !skeleton && vm.IsRepresentative;

        container.Column(col =>
        {
            col.Item().Text(t =>
            {
                t.DefaultTextStyle(x => x.FontSize(bodyFont).LineHeight(LineHeight));
                t.Span(labels.IAm + " ");
                t.Span(Blank(name, Ellipsis)).SemiBold();
                t.Span($" {age} {labels.AgeUnit}");
            });

            col.Item().PaddingTop(8).Row(row =>
            {
                row.AutoItem().Element(c => ComposeChoice(c, labels.AsPatient, asPatient, bodyFont));
                row.ConstantItem(14);
                row.AutoItem().Element(c => ComposeChoice(c, labels.AsRepresentative, asRep, bodyFont));
                if (asRep && !string.IsNullOrWhiteSpace(vm.PatientName))
                {
                    row.ConstantItem(8);
                    row.RelativeItem().AlignMiddle()
                        .Text($"({labels.PatientPrefix} {vm.PatientName})")
                        .FontSize(bodyFont);
                }
            });
        });
    }

    private static void ComposeAdultTitles(TextDescriptor t, ConsentReportLabels labels, string? gender)
    {
        var male = IsMale(gender);
        var female = IsFemale(gender);
        SpanTitle(t, labels.TitleMr, male);
        t.Span(" / ");
        SpanTitle(t, labels.TitleMrs, false);
        t.Span(" / ");
        SpanTitle(t, labels.TitleMiss, female);
    }

    private static void ComposeChildAndAdultTitles(TextDescriptor t, ConsentReportLabels labels, string? gender)
    {
        var male = IsMale(gender);
        var female = IsFemale(gender);
        SpanTitle(t, labels.TitleMaster, male);
        t.Span(" / ");
        SpanTitle(t, labels.TitleMissChild, female);
        t.Span(" / ");
        SpanTitle(t, labels.TitleMr, male);
        t.Span(" / ");
        SpanTitle(t, labels.TitleMrs, false);
        t.Span(" / ");
        SpanTitle(t, labels.TitleMiss, female);
    }

    private static void SpanTitle(TextDescriptor t, string title, bool selected)
    {
        if (selected)
        {
            t.Span(title).SemiBold().Underline();
        }
        else
        {
            t.Span(title);
        }
    }

    private static bool IsMale(string? gender) =>
        !string.IsNullOrWhiteSpace(gender)
        && gender.Trim().StartsWith("M", StringComparison.OrdinalIgnoreCase);

    private static bool IsFemale(string? gender) =>
        !string.IsNullOrWhiteSpace(gender)
        && gender.Trim().StartsWith("F", StringComparison.OrdinalIgnoreCase);

    private static void ComposeBody(IContainer container, ConsentReportViewModel vm, float bodyFont)
    {
        container.Column(col =>
        {
            col.Spacing(NarrativeLayout.ParagraphSpacing);
            foreach (var paragraph in vm.BodyParagraphs)
            {
                col.Item().Element(c =>
                {
                    var box = paragraph.Sub ? c.PaddingLeft(16) : c;
                    if (string.Equals(paragraph.Align, "center", StringComparison.OrdinalIgnoreCase))
                        box = box.AlignCenter();
                    else if (string.Equals(paragraph.Align, "right", StringComparison.OrdinalIgnoreCase))
                        box = box.AlignRight();
                    box.DefaultTextStyle(x => x.FontSize(bodyFont).LineHeight(LineHeight)).Text(paragraph.Text);
                });
            }
        });
    }

    private static void ComposeChoice(IContainer container, string label, bool checkedState, float fontSize)
    {
        container.Text(t =>
        {
            t.DefaultTextStyle(x => x.FontSize(fontSize).LineHeight(LineHeight));
            // Vector tick: Sarabun has no U+2713, "(✓)" printed as a tofu square on Linux.
            PdfTickMark.InlineMark(t, checkedState, '(', ')', fontSize);
            t.Span(" " + label);
        });
    }

    private static void ComposeSignatures(
        IContainer container,
        ConsentReportViewModel vm,
        ConsentReportLabels labels,
        bool isTreatment)
    {
        var skeleton = vm.SkeletonExample;
        var signerName = skeleton
            ? null
            : (string.IsNullOrWhiteSpace(vm.SignedByName) ? vm.PatientName : vm.SignedByName);
        var originalPatient = !skeleton && vm.IsRepresentative ? vm.PatientName : null;
        var patientSig = skeleton ? null : vm.PatientSignatureBase64;
        var doctorName = skeleton ? null : vm.DoctorName;
        var doctorSig = skeleton ? null : vm.DoctorSignatureBase64;
        var nurseName = skeleton ? null : vm.NurseName;
        var nurseSig = skeleton ? null : vm.NurseSignatureBase64;
        var witnessName = skeleton ? null : vm.WitnessName;
        var witnessSig = skeleton ? null : vm.WitnessSignatureBase64;
        var signDate = skeleton ? new ConsentDateParts() : vm.SignedDate;

        if (!isTreatment)
        {
            container.AlignCenter().Width(200).Element(c =>
                ComposeSignBlock(c, labels, signerName, originalPatient, patientSig, labels.RoleSigner, signDate, skeleton));
            return;
        }

        container.Column(col =>
        {
            col.Spacing(10);
            col.Item().Row(row =>
            {
                row.RelativeItem().Element(c =>
                    ComposeSignBlock(c, labels, signerName, originalPatient, patientSig, labels.RoleSigner, signDate, skeleton));
                row.ConstantItem(20);
                row.RelativeItem().Element(c =>
                    ComposeSignBlock(c, labels, doctorName, null, doctorSig, labels.RoleDoctor, signDate, skeleton));
            });
            col.Item().Row(row =>
            {
                row.RelativeItem().Element(c =>
                    ComposeSignBlock(c, labels, witnessName, null, witnessSig, labels.RoleWitness, signDate, skeleton));
                row.ConstantItem(20);
                row.RelativeItem().Element(c =>
                    ComposeSignBlock(c, labels, nurseName, null, nurseSig, labels.RoleNurse, signDate, skeleton));
            });
        });
    }

    private static void ComposeSignBlock(
        IContainer container,
        ConsentReportLabels labels,
        string? name,
        string? originalPatientName,
        string? signatureBase64,
        string role,
        ConsentDateParts signedDate,
        bool skeleton)
    {
        container.Column(col =>
        {
            if (!skeleton)
            {
                var bytes = PdfImageHelpers.LoadLogoFromDataUrl(signatureBase64);
                if (bytes is { Length: > 0 })
                {
                    col.Item().Height(18).AlignCenter().AlignMiddle()
                        .MaxHeight(18).Image(bytes).FitHeight();
                }
            }

            col.Item().AlignCenter().Text(t =>
            {
                t.DefaultTextStyle(x => x.FontSize(8.5f).LineHeight(1.2f));
                t.Span(labels.SignPrefix);
                t.Span(string.IsNullOrWhiteSpace(name) ? " .............................................." : " " + name);
            });
            col.Item().AlignCenter().Text(
                    string.IsNullOrWhiteSpace(name)
                        ? "(....................................................)"
                        : $"({name})")
                .FontSize(8.5f);
            if (!string.IsNullOrWhiteSpace(originalPatientName))
            {
                col.Item().AlignCenter()
                    .Text($"({labels.PatientPrefix} {originalPatientName})")
                    .FontSize(8);
            }

            col.Item().AlignCenter().Text($"({role})").FontSize(8);
            col.Item().AlignCenter().Text(
                skeleton ? labels.SkeletonSignDateLine() : labels.SignDateLine(signedDate)).FontSize(8);
        });
    }

    private static string Blank(string? value, string placeholder = "......") =>
        string.IsNullOrWhiteSpace(value) ? placeholder : value!;
}
