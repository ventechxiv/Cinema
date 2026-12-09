using System.Diagnostics;

namespace Cinema.Plugin.Rendering;

/// <summary>
/// What the game's graphics are running through, for the log when a shared texture can't be opened
/// (A69): graphics add-ons such as ReShade, GShade, Special K or DXVK replace or wrap d3d11.dll/dxgi.dll,
/// and some of them do not support textures shared by name. Lists only module names, file versions and
/// whether they load from the Windows folder; never full paths, which can contain the user's name.
/// </summary>
internal static class GraphicsDiagnostics
{
    private static readonly string[] Interesting =
    [
        "d3d11", "dxgi", "d3d11on12", "reshade", "gshade", "specialk", "dxvk", "d3d9", "dinput8", "nvapi64",
    ];

    public static string Describe()
    {
        try
        {
            var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            var parts = new List<string>();
            using var process = Process.GetCurrentProcess();
            foreach (ProcessModule module in process.Modules)
            {
                var name = module.ModuleName ?? "";
                var lower = name.ToLowerInvariant();
                if (!Interesting.Any(lower.Contains)) continue;
                var path = module.FileName ?? "";
                var where = path.StartsWith(windows, StringComparison.OrdinalIgnoreCase) ? "Windows" : "NOT from Windows (add-on or replacement)";
                var version = module.FileVersionInfo.FileVersion ?? "?";
                var product = module.FileVersionInfo.ProductName;
                parts.Add($"{name} {version}{(string.IsNullOrWhiteSpace(product) ? "" : $" ({product.Trim()})")}, {where}");
            }
            return parts.Count == 0 ? "no graphics modules found" : string.Join("; ", parts);
        }
        catch (Exception ex)
        {
            return "graphics modules unavailable: " + ex.Message;
        }
    }
}
