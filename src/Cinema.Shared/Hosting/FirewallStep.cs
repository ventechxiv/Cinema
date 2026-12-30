using System.Text.RegularExpressions;

namespace Cinema.Shared.Hosting;

/// <summary>
/// The "Allow through the Windows firewall" step (A133): the commands Windows runs after its permission prompt, and
/// what to tell the player when they fail. Every text starts with <see cref="Prefix"/>, so Settings can show it under the button.
/// </summary>
public static partial class FirewallStep
{
    public const string Group = "Cinema host";
    public const int RuleCount = 3;
    public const string Prefix = "Firewall: ";
    public const string Checking = Prefix + "waiting for Windows. Click Yes if it asks, then give it a few seconds…";
    public const string TimedOut = Prefix + "Windows did not finish within a minute. Try the button again.";
    public const string SaidNo = Prefix + "Windows did not get permission (No was clicked, or its question was closed). Try again and click Yes.";

    // Exit codes of the script. Windows' own error numbers are passed through, so these sit far above them.
    public const int UnknownError = 900001;
    public const int CommandMissing = 900002;
    public const int RulesMissing = 900003;

    public static bool IsFirewallText(string? detail) => detail?.StartsWith(Prefix, StringComparison.Ordinal) == true;

    /// <summary>
    /// Replaces the group's rules with the three current ones and exits with 0, a Windows error number, or a code above.
    /// Plain text without double quotes: it is passed as is, so Windows' prompt ("Show more details") shows what will run.
    /// </summary>
    public static string Script(string caddyExe, string liveKitExe)
    {
        static string Rule(string name, string exe, string protocol, int port) =>
            $"New-NetFirewallRule -Group '{Group}' -DisplayName '{Group}: {name}' -Direction Inbound "
            + $"-Program '{Quote(exe)}' -Protocol {protocol} -LocalPort {port} -Action Allow -Profile Any | Out-Null; ";
        return "$ErrorActionPreference = 'Stop'; try { "
            + $"Get-NetFirewallRule -Group '{Group}' -ErrorAction SilentlyContinue | Remove-NetFirewallRule; "
            + Rule("secure connections (Caddy)", caddyExe, "TCP", HostPlan.TlsPort)
            + Rule("media TCP (LiveKit)", liveKitExe, "TCP", HostPlan.MediaTcpPort)
            + Rule("media UDP (LiveKit)", liveKitExe, "UDP", HostPlan.MediaUdpPort)
            + $"if (@(Get-NetFirewallRule -Group '{Group}' -ErrorAction SilentlyContinue).Count -ne {RuleCount}) {{ exit {RulesMissing} }}; exit 0 "
            + "} catch [System.Management.Automation.CommandNotFoundException] { "
            + $"exit {CommandMissing} "
            + "} catch { "
            + "if ($_.FullyQualifiedErrorId -match 'Windows System Error (\\d+)') { exit [int]$Matches[1] }; "
            + $"exit {UnknownError} }}";
    }

    /// <summary>PowerShell also ends a single-quoted text at the curly quotes, so those are doubled as well.</summary>
    private static string Quote(string path) => SingleQuotes().Replace(path, "$0$0");

    [GeneratedRegex("['\u2018\u2019\u201A\u201B]")]
    private static partial Regex SingleQuotes();

    /// <summary>What to tell the player. <paramref name="serviceRunning"/> is null when it could not be checked.</summary>
    public static string Describe(int? exitCode, bool? serviceRunning)
    {
        if (serviceRunning == false || exitCode is 1753 or 1722 or 1062)
            return Prefix + "the Windows Defender Firewall service is turned off on this PC, so Windows could not add the rules. "
                + "Another security program or a \"debloat\" tool may have turned it off." + Code(exitCode);
        return Prefix + exitCode switch
        {
            5 => "Windows refused to change the firewall. A security program, or whoever manages this PC, may not allow it.",
            CommandMissing => "this copy of Windows is missing the firewall commands KittyCast uses.",
            0 or RulesMissing => "Windows took the rules, but they are not there now. A security program may have removed them.",
            null or UnknownError => "Windows could not add the rules, and did not say why.",
            _ => "Windows could not add the rules. A security program may have stopped it.",
        } + Code(exitCode);
    }

    /// <summary>Windows would not start PowerShell at all.</summary>
    public static string CouldNotStart(int error) =>
        Prefix + "Windows would not run the firewall commands. A security program may have blocked them." + Code(error);

    private static string Code(int? code) => code is null or 0 ? "" : $" (code {code})";

    /// <summary>Reads "sc query": the state line has 4 for running. Words are translated by Windows, numbers are not.</summary>
    public static bool? ServiceRunning(string scOutput)
    {
        var state = ServiceState().Match(scOutput);
        return state.Success ? state.Groups[1].Value == "4" : null;
    }

    [GeneratedRegex(@":\s+([1-7])\s+[A-Z_]+\s*\r?$", RegexOptions.Multiline)]
    private static partial Regex ServiceState();
}
