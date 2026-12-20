using System.Text;

namespace Cinema.Shared.Settings;

/// <summary>
/// A98: a setting kept encrypted on disk (Windows DPAPI in the plugin) and in plain text only in memory.
/// The protect/unprotect functions are passed in so this logic is testable without DPAPI.
/// </summary>
public sealed class SecretText
{
    private readonly Func<byte[], byte[]> protect;
    private readonly Func<byte[], byte[]> unprotect;
    private string stored = "";

    public SecretText(Func<byte[], byte[]> protect, Func<byte[], byte[]> unprotect)
    {
        this.protect = protect;
        this.unprotect = unprotect;
    }

    /// <summary>The value in memory. Never written to disk.</summary>
    public string Plain { get; set; } = "";

    /// <summary>True when a stored value could not be decrypted (another Windows user or PC, or no working DPAPI).</summary>
    public bool Unreadable { get; private set; }

    /// <summary>
    /// A107: true when encrypting failed (no working DPAPI, e.g. a broken Wine setup). The value is then kept in
    /// memory only and never written, not even in plain text.
    /// </summary>
    public bool CannotStore { get; private set; }

    /// <summary>What goes on disk: base64 of the encrypted value, "" for none.</summary>
    public string Stored
    {
        get
        {
            if (Plain.Length == 0) return Unreadable ? stored : ""; // keep what we could not read until replaced
            try
            {
                var result = Convert.ToBase64String(protect(Encoding.UTF8.GetBytes(Plain)));
                CannotStore = false;
                return result;
            }
            catch (Exception)
            {
                // A107: never throw while the settings are being saved, and never fall back to plain text.
                CannotStore = true;
                return "";
            }
        }
    }

    /// <summary>
    /// Loads from disk. <paramref name="legacyPlain"/> is a plain-text value from an older config: it wins and
    /// must be migrated (the result is true: save the config so only the encrypted form remains).
    /// </summary>
    public bool Load(string? legacyPlain, string? storedValue)
    {
        stored = storedValue ?? "";
        Unreadable = false;
        if (!string.IsNullOrEmpty(legacyPlain))
        {
            Plain = legacyPlain;
            stored = "";
            return true;
        }
        Plain = "";
        if (stored.Length == 0) return false;
        try
        {
            Plain = Encoding.UTF8.GetString(unprotect(Convert.FromBase64String(stored)));
        }
        catch (Exception)
        {
            // A98/A107: another user or PC, a damaged value, or DPAPI missing or failing (Wine): "not set on this PC".
            Unreadable = true;
        }
        return false;
    }

    /// <summary>Clears the value, including one that could not be read.</summary>
    public void Clear()
    {
        Plain = "";
        stored = "";
        Unreadable = false;
    }
}
