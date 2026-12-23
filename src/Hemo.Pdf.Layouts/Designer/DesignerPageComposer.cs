using Hemo.Pdf.Core.Context;
using System.Text.Json;
using Hemo.Pdf.Core.Hprp;
using Hemo.Pdf.Core.Hprp.Header;
using Hemo.Pdf.Core.Hprp.Table;
using Hemo.Pdf.Core.Models;
using Hemo.Pdf.Core.Models.Clinical;
using Hemo.Pdf.Core.Models.Hemosheet;
using Hemo.Pdf.Layouts.Absolute;
using Hemo.Pdf.Layouts.Header;
using Hemo.Pdf.Layouts.Table;
using Hemo.Pdf.Sections.ThaiUr;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Hemo.Pdf.Layouts.Designer;

/// <summary>Composes designer-mode packages: mm-placed elements + config-table engine (multi-page).</summary>
public static class DesignerPageComposer
{
    public static object Compose(DesignerCanvasViewModel vm, PdfReportContext context)
    {
        var landscape = vm.Landscape;
        var slices = vm.Pages.Count > 0
            ? vm.Pages
            : new[]
            {
                new HprpDesignerPageSlice { PageIndex = 0, Elements = vm.Elements },
            };

        return (Action<IDocumentContainer>)(container =>
        {
            foreach (var slice in slices)
            {
                container.Page(page =>
                {
                    if (landscape)
                        page.Size(PageSizes.A4.Landscape());
                    else
                        page.Size(PageSizes.A4);

                    page.Margin(0);
                    page.DefaultTextStyle(t => t.FontFamily(Hemo.Pdf.Core.Constants.PdfStyleDefaults.Fonts.PrimaryFamily));
                    page.Content().Element(c => c.Layers(layers =>
                    {
                        layers.PrimaryLayer().Element(e =>
                        {
                            if (string.Equals(vm.PageBorder, "thin", StringComparison.OrdinalIgnoreCase))
                                e.Background(Colors.White).Border(0.5f).BorderColor(Colors.Grey.Darken2);
                            else
                                e.Background(Colors.White);
                        });

                        // Boxes are page-absolute (0,0 = sheet top-left); supers sit outside the margin guide.
                        foreach (var element in slice.Elements)
                        {
                            var box = element.Box;
                            layers.Layer()
                                .Width(Math.Max(1f, box.WMm), Unit.Millimetre)
                                .Height(Math.Max(1f, box.HMm), Unit.Millimetre)
                                .TranslateX(Math.Max(0, box.XMm), Unit.Millimetre)
                                .TranslateY(Math.Max(0, box.YMm), Unit.Millimetre)
                                .Element(inner => DrawElement(inner, element, vm, context));
                        }

                        DrawContentBandFrame(layers, vm);
                    }));
                });
            }
        });
    }

    private static void DrawContentBandFrame(LayersDescriptor layers, DesignerCanvasViewModel vm)
    {
        if (!string.Equals(vm.ContentBorder, "thin", StringComparison.OrdinalIgnoreCase))
            return;
        if (vm.ContentWidthMm < 1f || vm.ContentFlowHeightMm < 1f)
            return;

        layers.Layer()
            .Width(vm.ContentWidthMm, Unit.Millimetre)
            .Height(vm.ContentFlowHeightMm, Unit.Millimetre)
            .TranslateX(Math.Max(0, vm.Page.Left), Unit.Millimetre)
            .TranslateY(Math.Max(0, vm.GuideTopMm + vm.HeaderHeightMm), Unit.Millimetre)
            .Border(0.5f)
            .BorderColor(Colors.Black);
    }

    /// <summary>
    /// Phase 5: draw one designer element into a caller-sized container (hemosheet designer variant
    /// stacks C# section widgets and lets other designer elements sit between them).
    /// </summary>
    public static void ComposeFlowElement(
        IContainer container,
        HprpDesignerElement element,
        DesignerCanvasViewModel vm,
        PdfReportContext context,
        int? freedomRowsOverride = null) =>
        DrawElement(container, element, vm, context, freedomRowsOverride);

    private static void DrawElement(
        IContainer container,
        HprpDesignerElement element,
        DesignerCanvasViewModel vm,
        PdfReportContext context,
        int? freedomRowsOverride = null)
    {
        // Phase 4.5: name the element in failures (save-guard dry-render + print problem details).
        try
        {
            DrawElementCore(container, element, vm, context, freedomRowsOverride);
        }
        catch (Exception ex) when (ex is not HprpElementRenderException and not OperationCanceledException)
        {
            throw new HprpElementRenderException(element.Id, element.Type, ex);
        }
    }

    private static void DrawElementCore(
        IContainer container,
        HprpDesignerElement element,
        DesignerCanvasViewModel vm,
        PdfReportContext context,
        int? freedomRowsOverride = null)
    {
        var type = element.Type?.Trim().ToLowerInvariant() ?? "";
        if (type != HprpDesignerElementTypes.Header)
            DesignerBindWarnings.Report(element, vm.Data);

        switch (type)
        {
            case HprpDesignerElementTypes.Header:
                DrawHeader(container, element, vm);
                break;

            case HprpDesignerElementTypes.ConfigTable:
                DrawConfigTable(container, element, vm, freedomRowsOverride);
                break;

            case HprpDesignerElementTypes.DataGrid:
                DrawDataGrid(container, element, vm, context);
                break;

            case HprpDesignerElementTypes.BoxText:
                ConfigurableBoxTextComposer.Compose(container, element, vm.Data);
                break;

            case HprpDesignerElementTypes.FieldRow:
                ConfigurableFieldRowComposer.Compose(container, element, vm.Data);
                break;

            case HprpDesignerElementTypes.Narrative:
                ConfigurableNarrativeComposer.Compose(container, element, vm.Data);
                break;

            case HprpDesignerElementTypes.PageOf:
                ConfigurablePageOfComposer.Compose(container, element);
                break;

            case HprpDesignerElementTypes.Dense:
                DrawDense(container, element, vm);
                break;

            case HprpDesignerElementTypes.Group:
                DrawGroupFrame(container, element);
                break;
        }
    }

    /// <summary>
    /// Outer section frame only — children are already expanded as sibling paintables by flow.
    /// Must fill the layer box; an empty bordered container collapses and looks like stray edge ticks.
    /// Optional <c>chrome.splitAtMm</c> draws one full-height vertical divider (Date/Time column).
    /// </summary>
    private static void DrawGroupFrame(IContainer container, HprpDesignerElement element)
    {
        var bw = string.IsNullOrWhiteSpace(element.Chrome?.Border)
            ? 0f
            : HprpChrome.ResolveBorderWidth(element.Chrome);
        var hasSides = HprpChrome.HasSideBorderOverrides(element.Chrome);
        var sides = hasSides
            ? HprpChrome.ResolveSideBorderWidths(element.Chrome, bw, 0.5f)
            : (Top: bw, Right: bw, Bottom: bw, Left: bw);
        var anyBorder = sides.Top > 0 || sides.Right > 0 || sides.Bottom > 0 || sides.Left > 0;
        var splitMm = HprpChrome.ResolveSplitAtMm(element.Chrome);
        if (!anyBorder && splitMm <= 0)
            return;

        container.Layers(layers =>
        {
            layers.PrimaryLayer().Element(c =>
            {
                if (anyBorder)
                {
                    IContainer bordered = hasSides
                        ? c.BorderTop(sides.Top).BorderRight(sides.Right).BorderBottom(sides.Bottom).BorderLeft(sides.Left)
                        : c.Border(bw);
                    bordered
                        .BorderColor(Colors.Black)
                        .ExtendHorizontal()
                        .ExtendVertical();
                    return;
                }

                c.ExtendHorizontal().ExtendVertical();
            });

            if (splitMm <= 0)
                return;

            var line = bw > 0 ? bw : 0.5f;
            layers.Layer()
                .TranslateX(splitMm, Unit.Millimetre)
                .Width(1f, Unit.Millimetre)
                .ExtendVertical()
                .BorderLeft(line)
                .BorderColor(Colors.Black);
        });
    }

    private static void DrawDataGrid(
        IContainer container,
        HprpDesignerElement element,
        DesignerCanvasViewModel vm,
        PdfReportContext context)
    {
        var grid = HprpBinder.BindDesignerDataGrid(element, vm.Data, vm.Labels);
        if (grid is null || grid.Columns.Count == 0)
        {
            DesignerBindWarnings.ReportMissingGrid(element);
            container.Border(0.5f).Padding(2)
                .Text("Missing data-grid bind")
                .FontSize(8);
            return;
        }

        DesignerBindWarnings.ReportColumnWidths(element, grid.Columns.Count);
        DesignerDataGridComposer.Compose(container, grid, element.Chrome, context, element.Id, element.Box.HMm, element.Box.WMm);
    }

    private static void DrawHeader(
        IContainer container,
        HprpDesignerElement element,
        DesignerCanvasViewModel vm)
    {
        var preset = ResolveHeaderPreset(element, vm);
        DesignerBindWarnings.Report(element, vm.Data, preset);
        if (preset is not null)
        {
            var model = HprpHeaderLayoutEngine.Build(
                preset,
                vm.Data,
                ResolveReportTitle(vm),
                element.BottomMode);
            ConfigurableHeaderComposer.Compose(container, model, element.Box.WMm, element.Chrome?.FontSize, element.Id);
            return;
        }

        var header = vm.ReadHeader() ?? new HemosheetReportViewModel();
        ThaiUrReportHeader.Compose(container, header, ResolveReportTitle(vm));
    }

    private static string ResolveReportTitle(DesignerCanvasViewModel vm)
    {
        if (vm.BoundModel is Clinical05ProgressNoteReportViewModel soap
            && !string.IsNullOrWhiteSpace(soap.Title))
        {
            return soap.Title;
        }

        if (vm.BoundModel is Clinical05ProgressNoteChecklistReportViewModel checklist
            && !string.IsNullOrWhiteSpace(checklist.Title))
        {
            return checklist.Title;
        }

        if (vm.BoundModel is ConsentReportViewModel consent
            && !string.IsNullOrWhiteSpace(consent.Title))
        {
            return consent.Title;
        }

        if (vm.BoundModel is Clinical04PrescriptionReportViewModel prescription
            && !string.IsNullOrWhiteSpace(prescription.Title))
        {
            return prescription.Title;
        }

        var fromHct = vm.ReadHctEpo()?.Title;
        if (!string.IsNullOrWhiteSpace(fromHct))
            return fromHct!;

        if (vm.Data is System.Text.Json.JsonElement json
            && json.ValueKind == System.Text.Json.JsonValueKind.Object
            && json.TryGetProperty("title", out var titleEl)
            && titleEl.ValueKind == System.Text.Json.JsonValueKind.String)
        {
            var title = titleEl.GetString();
            if (!string.IsNullOrWhiteSpace(title))
                return title!;
        }

        return vm.Title;
    }

    private static HprpHeaderPreset? ResolveHeaderPreset(
        HprpDesignerElement element,
        DesignerCanvasViewModel vm)
    {
        if (element.HeaderPreset is not null
            && (!string.IsNullOrWhiteSpace(element.HeaderPreset.Id)
                || element.HeaderPreset.Columns.Count > 0))
        {
            return element.HeaderPreset;
        }

        if (!string.IsNullOrWhiteSpace(element.Preset)
            && vm.HeaderPresets.TryGetValue(element.Preset, out var loaded))
        {
            return loaded;
        }

        return element.HeaderPreset;
    }

    private static void DrawConfigTable(
        IContainer container,
        HprpDesignerElement element,
        DesignerCanvasViewModel vm,
        int? freedomRowsOverride = null)
    {
        var preset = ResolveTablePreset(element, vm);
        if (preset is null)
        {
            container.Border(0.5f).Padding(2)
                .Text("Missing table preset")
                .FontSize(8);
            return;
        }

        var resolved = HprpTablePresetResolver.Resolve(preset, element);
        if (freedomRowsOverride is > 0
            && resolved.RowMode.Trim().Equals(HprpTableRowModes.Freedom, StringComparison.OrdinalIgnoreCase)
            && resolved.StaticRows is not { Count: > 0 })
        {
            // qe11 Phase 2: the hemosheet engine budgets the rows of an element-based dialysis table.
            resolved = new ResolvedTablePreset
            {
                Id = resolved.Id,
                RowMode = resolved.RowMode,
                GroupCount = resolved.GroupCount,
                SlotsPerGroup = resolved.SlotsPerGroup,
                FreedomRowCount = freedomRowsOverride.Value,
                DateColumns = resolved.DateColumns,
                Columns = resolved.Columns,
                StaticRows = resolved.StaticRows,
                Chrome = resolved.Chrome,
            };
        }

        if (freedomRowsOverride is null
            && RowsFromBindCount(element, vm.Data) is { } dataRows
            && resolved.RowMode.Trim().Equals(HprpTableRowModes.Freedom, StringComparison.OrdinalIgnoreCase)
            && resolved.StaticRows is not { Count: > 0 })
        {
            // qe11 Phase 2: chrome.rowsFromBind — one row per item of the bound array.
            resolved = new ResolvedTablePreset
            {
                Id = resolved.Id,
                RowMode = resolved.RowMode,
                GroupCount = resolved.GroupCount,
                SlotsPerGroup = resolved.SlotsPerGroup,
                FreedomRowCount = dataRows,
                DateColumns = resolved.DateColumns,
                Columns = resolved.Columns,
                StaticRows = resolved.StaticRows,
                Chrome = resolved.Chrome,
            };
        }

        var layout = HprpTableLayoutEngine.Build(
            resolved,
            element.Bindings,
            vm.Labels,
            vm.Data,
            element.Box.HMm,
            element.Chrome?.RowFrom ?? 0);

        ConfigurableTableComposer.Compose(container, layout, vm.BoundModel, element.Id, element.Box.WMm);
    }

    private static void DrawDense(
        IContainer container,
        HprpDesignerElement element,
        DesignerCanvasViewModel vm)
    {
        var absolute = new HprpAbsoluteWidget
        {
            Id = element.Id,
            Type = HprpAbsoluteWidget.TypeDense,
            Widget = element.Widget,
            WMm = element.Box.WMm,
            HMm = element.Box.HMm,
            Chrome = element.Chrome,
        };

        var canvas = new AbsoluteCanvasViewModel
        {
            Title = ResolveReportTitle(vm),
            Page = vm.Page,
            BoundModel = vm.BoundModel ?? vm.ReadHctEpo(),
            Labels = vm.Labels,
        };

        if (!AbsoluteDenseWidgetHost.TryCompose(container, absolute, canvas))
        {
            container.Text($"Unknown dense widget: {element.Widget}").FontSize(8);
        }
    }

    /// <summary>qe11 Phase 2: row count from <c>chrome.rowsFromBind</c> (array length, min 1); null when not set.</summary>
    internal static int? RowsFromBindCount(HprpDesignerElement element, JsonElement? data)
    {
        var path = element.Chrome?.RowsFromBind?.Trim();
        if (string.IsNullOrEmpty(path) || data is null)
            return null;
        var arr = Hemo.Pdf.Core.Hprp.HprpJsonPath.Select(data, path);
        return arr is { ValueKind: JsonValueKind.Array } a ? Math.Max(1, a.GetArrayLength()) : null;
    }

    private static HprpTablePreset? ResolveTablePreset(
        HprpDesignerElement element,
        DesignerCanvasViewModel vm)
    {
        if (element.TablePreset is not null
            && (!string.IsNullOrWhiteSpace(element.TablePreset.Id)
                || element.TablePreset.Columns is { Count: > 0 }))
        {
            return element.TablePreset;
        }

        if (!string.IsNullOrWhiteSpace(element.PresetId)
            && vm.Presets.TryGetValue(element.PresetId, out var loaded))
        {
            return loaded;
        }

        return element.TablePreset;
    }
}
