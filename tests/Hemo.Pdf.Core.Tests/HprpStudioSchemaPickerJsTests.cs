using System.Diagnostics;

namespace Hemo.Pdf.Core.Tests;

/// <summary>HEM-1074 Phase 2: runs tests/js/hprp-studio-schema-picker.test.js (Studio smart bind picker).</summary>
public class HprpStudioSchemaPickerJsTests
{
    [Fact]
    public void SchemaPicker_NodeSuite_Passes()
    {
        var script = SchemaTestKit.RepoPath("tests", "js", "hprp-studio-schema-picker.test.js");
        Assert.True(File.Exists(script), script);
        var psi = new ProcessStartInfo("node", "\"" + script + "\"")
        {
            WorkingDirectory = SchemaTestKit.RepoPath(),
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
}
