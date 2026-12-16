using System.Diagnostics;
using System.Text.Json;
using Hemo.Pdf.Core.Hprp;
using Hemo.Pdf.Core.Hprp.Table;
using Hemo.Pdf.Layouts.Header;

namespace Hemo.Pdf.Core.Tests;

/// <summary>
/// HEM-1074: HPRP Studio designer must not rewrite the draft while rendering (Save draft used to store
/// computed flow boxes, breaking the clinical-03 default-designer header after publish).
/// Runs the Node regression tests/js/hprp-studio-draft-roundtrip.test.js against the real Studio scripts.
/// </summary>
public class HprpStudioDraftRoundTripTests
{
    [Fact]
    public void Designer_Render_DoesNotChangeDraft_AndSingleEditOnlyChangesThatElement()
    {
        var repo = FindRepoRoot();
        var script = Path.Combine(repo, "tests", "js", "hprp-studio-draft-roundtrip.test.js");
        Assert.True(File.Exists(script), script);

        var psi = new ProcessStartInfo("node", "\"" + script + "\"")
        {
            WorkingDirectory = repo,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        using var p = Process.Start(psi);
        Assert.NotNull(p);
        var stdout = p!.StandardOutput.ReadToEnd();
        var stderr = p.StandardError.ReadToEnd();
        Assert.True(p.WaitForExit(120_000), "node test timed out");
        Assert.True(p.ExitCode == 0, stdout + "\n" + stderr);
        Assert.Contains("5/5 passed", stdout);
    }

    /// <summary>
    /// Bug 2: box-text prints the bind value when it is non-empty and falls back to text otherwise.
    /// hd-title binds defaultForm.header.title (never empty), so the Studio text edit clears the bind.
    /// </summary>
    [Fact]
    public void BoxText_NonEmptyBindWinsOverText_AndTextPrintsOnceBindIsCleared()
    {
        using var doc = JsonDocument.Parse("{\"defaultForm\":{\"header\":{\"title\":\"Hemodialysis Record\"}}}");
        var bound = new HprpDesignerElement { Id = "hd-title", Type = "box-text", Bind = "defaultForm.header.title", Text = "Hemodialysis Record - QA Clinic" };
        Assert.Equal("Hemodialysis Record", ConfigurableBoxTextComposer.ResolveText(bound, doc.RootElement));

        var unbound = new HprpDesignerElement { Id = "hd-title", Type = "box-text", Text = "Hemodialysis Record - QA Clinic" };
        Assert.Equal("Hemodialysis Record - QA Clinic", ConfigurableBoxTextComposer.ResolveText(unbound, doc.RootElement));
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Hemo.Pdf.sln")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }
}

