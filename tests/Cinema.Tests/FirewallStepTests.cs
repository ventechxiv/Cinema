using System.Diagnostics;
using Cinema.Shared.Hosting;
using Xunit;

namespace Cinema.Tests;

/// <summary>A133. The script runs in real Windows PowerShell, with stand-ins for the firewall commands: no rule is ever read or changed.</summary>
public class FirewallStepTests
{
    private const string FakeGet = "function Get-NetFirewallRule { [CmdletBinding()] param($Group) 1..$script:n | Where-Object { $_ -le $script:n -and $_ -gt 0 } }; ";
    private const string FakeRemove = "function Remove-NetFirewallRule { param([Parameter(ValueFromPipeline)]$r) process { $script:n = 0 } }; ";
    private const string NewStart = "function New-NetFirewallRule { [CmdletBinding()] param($Group,$DisplayName,$Direction,$Program,$Protocol,$LocalPort,$Action,$Profile) ";

    private static int Run(string stubs, string caddy = @"C:\a b\caddy.exe")
    {
        var script = "$script:n = 3; " + stubs + FirewallStep.Script(caddy, @"C:\a b\livekit-server.exe");
        Assert.DoesNotContain("\"", script);
        using var p = Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -NonInteractive -Command \"{script}\"")
        {
            UseShellExecute = false, CreateNoWindow = true,
        })!;
        Assert.True(p.WaitForExit(60000));
        return p.ExitCode;
    }

    private static string FailsWith(string id) => FakeGet + FakeRemove + NewStart
        + $"$PSCmdlet.WriteError([System.Management.Automation.ErrorRecord]::new([Exception]::new('x'), '{id}', 'NotSpecified', $null)) }}; ";

    [Fact]
    public void ThreeRulesMeansSuccess() => Assert.Equal(0, Run(FakeGet + FakeRemove + NewStart + "$script:n++ }; "));

    [Theory]
    [InlineData(@"C:\O'Brien\caddy.exe")]
    [InlineData("C:\\O\u2019Brien\\caddy.exe")]
    public void QuotesInThePathSurvive(string path)
    {
        var codes = string.Join(",", path.Select(c => (int)c));
        var stub = FakeGet + FakeRemove + NewStart
            + $"if ($LocalPort -eq 443 -and $Program -cne (-join [char[]]@({codes}))) {{ exit 77 }}; $script:n++ }}; ";
        Assert.Equal(0, Run(stub, path));
    }

    [Theory]
    [InlineData("Windows System Error 1753", 1753)]
    [InlineData("Windows System Error 5", 5)]
    [InlineData("Something else", FirewallStep.UnknownError)]
    public void WindowsErrorNumberComesBack(string id, int expected) => Assert.Equal(expected, Run(FailsWith(id)));

    [Fact]
    public void RulesThatVanishAreNoticed() => Assert.Equal(FirewallStep.RulesMissing, Run(FakeGet + FakeRemove + NewStart + "}; "));

    [Fact]
    public void MissingCommandIsNoticed() =>
        Assert.Equal(FirewallStep.CommandMissing, Run(FakeGet + FakeRemove + NewStart + "Not-ACommandAnywhere }; "));

    [Theory]
    [InlineData(1753, null, "turned off")]
    [InlineData(1, false, "turned off")]
    [InlineData(5, true, "refused")]
    [InlineData(1, true, "security program")]
    [InlineData(0, true, "not there now")]
    [InlineData(null, null, "did not say why")]
    public void EveryFailureHasAMessage(int? code, bool? running, string part)
    {
        var text = FirewallStep.Describe(code, running);
        Assert.Contains(part, text);
        Assert.True(FirewallStep.IsFirewallText(text));
        Assert.True(text.Length < 500);
    }

    [Theory]
    [InlineData("        TYPE               : 30  WIN32  \r\n        STATE              : 4  RUNNING \r\n                (STOPPABLE)\r\n        WIN32_EXIT_CODE    : 0  (0x0)\r\n", true)]
    [InlineData("        TYP                : 30  WIN32  \r\n        STATUS             : 1  STOPPED \r\n        WIN32_EXIT_CODE    : 0  (0x0)\r\n", false)]
    [InlineData("[SC] EnumQueryServicesStatus:OpenService FAILED 1060:\r\n", null)]
    public void ReadsTheServiceState(string output, bool? expected) => Assert.Equal(expected, FirewallStep.ServiceRunning(output));

    [Fact]
    public void OnlyFirewallTextsAreShownUnderTheButton() => Assert.False(FirewallStep.IsFirewallText("Hosting is set up."));
}
