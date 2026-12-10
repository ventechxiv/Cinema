using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using Cinema.Shared.Live;

namespace Cinema.Shared.Screens;

/// <summary>A screen code read back: the place it belongs to and its screens (with fresh ids).</summary>
public sealed record ScreenCodeInfo(GameLocation Location, IReadOnlyList<ScreenPlacement> Screens);

/// <summary>
/// A89: one place's screen layout as a short text code, so friends can get the same screens in the same
/// spot (an FC house, an apartment, a zone). Only positions, angles, sizes, names and shown/hidden are
/// in it; nothing about the picture, the player or the server. Compact binary, base64url:
/// version, the place (territory, world, ward, plot, room), then per screen: name, position (float32),
/// yaw/pitch/roll (hundredths of a degree), width (millimetres), shown flag.
/// A two-screen code is about 115 characters, so it fits in game chat.
/// </summary>
public static class ScreenCode
{
    public const string Prefix = "cinema-screens:";
    private const byte Version = 1;
    private const int MaxBytes = 2048;
    /// <summary>Game chat takes 500 characters including the channel command; longer codes go by Discord.</summary>
    public const int MaxChatLength = 450;

    public static bool FitsInChat(string code) => code.Length <= MaxChatLength;

    public static string Create(GameLocation location, IReadOnlyList<ScreenPlacement> screens)
    {
        if (!location.IsValid) throw new ArgumentException("Not in a place where screens can be shared.", nameof(location));
        if (screens.Count is 0 or > ScreenLimits.MaxScreensPerLocation) throw new ArgumentException("There are no screens to share.", nameof(screens));
        using var ms = new MemoryStream();
        ms.WriteByte(Version);
        ms.WriteByte(location.IsHousing ? (byte)1 : (byte)0);
        WriteU16(ms, checked((ushort)location.Territory));
        WriteU16(ms, checked((ushort)location.World));
        foreach (var v in new[] { location.Division, location.Ward, location.Plot, location.Room }) WriteI16(ms, checked((short)v));
        ms.WriteByte((byte)screens.Count);
        foreach (var raw in screens)
        {
            var s = ScreenMath.Sanitize(raw);
            var name = Encoding.UTF8.GetBytes(s.Name);
            ms.WriteByte((byte)name.Length); // ≤ 40 characters, so ≤ 160 bytes
            ms.Write(name);
            WriteF32(ms, s.Position.X);
            WriteF32(ms, s.Position.Y);
            WriteF32(ms, s.Position.Z);
            foreach (var a in new[] { s.Yaw, s.Pitch, s.Roll }) WriteI16(ms, (short)Math.Clamp(MathF.Round(a * 100), short.MinValue, short.MaxValue));
            WriteU16(ms, (ushort)Math.Clamp(MathF.Round(s.Width * 1000), 0, ushort.MaxValue));
            ms.WriteByte(s.Visible ? (byte)1 : (byte)0);
        }
        return Prefix + DevToken.Base64Url(ms.ToArray());
    }

    /// <summary>Finds a screen code inside a chat message or pasted text, or null.</summary>
    public static string? Find(string? text)
    {
        if (text is null) return null;
        var at = text.IndexOf(Prefix, StringComparison.Ordinal);
        if (at < 0) return null;
        var end = at + Prefix.Length;
        while (end < text.Length && end - at < 3000 && (char.IsAsciiLetterOrDigit(text[end]) || text[end] is '-' or '_')) end++;
        return text[at..end];
    }

    public static bool TryParse(string? text, out ScreenCodeInfo? info, out string? problem)
    {
        info = null;
        var code = Find(text);
        if (code is null) { problem = "That is not a KittyCast screen code."; return false; }
        byte[] data;
        try { data = InviteCode.FromBase64Url(code[Prefix.Length..]); }
        catch (FormatException) { problem = "The screen code is damaged (copy all of it)."; return false; }
        if (data.Length is < 16 or > MaxBytes) { problem = "The screen code is damaged (copy all of it)."; return false; }
        if (data[0] != Version) { problem = "This screen code is from a different KittyCast version."; return false; }

        try
        {
            var r = new Reader(data, 1);
            var housing = r.Byte() switch { 0 => false, 1 => true, _ => throw new FormatException() };
            var location = new GameLocation(r.U16(), r.U16(), housing, r.I16(), r.I16(), r.I16(), r.I16());
            if (!location.IsValid) throw new FormatException();
            var count = r.Byte();
            if (count is 0 or > ScreenLimits.MaxScreensPerLocation) throw new FormatException();
            var screens = new List<ScreenPlacement>(count);
            for (var i = 0; i < count; i++)
            {
                var name = CleanName(Encoding.UTF8.GetString(r.Bytes(r.Byte())));
                var pos = new Vector3(r.F32(), r.F32(), r.F32());
                if (!float.IsFinite(pos.X) || !float.IsFinite(pos.Y) || !float.IsFinite(pos.Z)
                    || pos.Length() > ScreenLimits.MaxCoordinate * 2) throw new FormatException();
                float yaw = r.I16() / 100f, pitch = r.I16() / 100f, roll = r.I16() / 100f;
                var width = r.U16() / 1000f;
                var visible = r.Byte() != 0;
                screens.Add(ScreenMath.Sanitize(new ScreenPlacement(Guid.NewGuid(), name, pos, yaw, pitch, roll, width, visible)));
            }
            if (!r.AtEnd) throw new FormatException();
            info = new ScreenCodeInfo(location, screens);
            problem = null;
            return true;
        }
        catch (Exception e) when (e is FormatException or ArgumentOutOfRangeException or IndexOutOfRangeException)
        {
            problem = "The screen code is damaged (copy all of it).";
            return false;
        }
    }

    /// <summary>Names come from someone else: no control characters, the usual length limit.</summary>
    private static string CleanName(string s)
    {
        var clean = new string(s.Where(c => !char.IsControl(c)).ToArray()).Trim();
        return clean.Length > ScreenLimits.MaxNameLength ? clean[..ScreenLimits.MaxNameLength] : clean;
    }

    private static void WriteU16(Stream s, ushort v) { Span<byte> b = stackalloc byte[2]; BinaryPrimitives.WriteUInt16LittleEndian(b, v); s.Write(b); }
    private static void WriteI16(Stream s, short v) { Span<byte> b = stackalloc byte[2]; BinaryPrimitives.WriteInt16LittleEndian(b, v); s.Write(b); }
    private static void WriteF32(Stream s, float v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteSingleLittleEndian(b, v); s.Write(b); }

    private sealed class Reader(byte[] data, int at)
    {
        public bool AtEnd => at == data.Length;
        public byte[] Bytes(int n) { var b = data.AsSpan(Take(n), n).ToArray(); return b; }
        public byte Byte() => data[Take(1)];
        public ushort U16() => BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(Take(2), 2));
        public short I16() => BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(Take(2), 2));
        public float F32() => BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(Take(4), 4));
        private int Take(int n)
        {
            if (n < 0 || at + n > data.Length) throw new FormatException();
            var start = at;
            at += n;
            return start;
        }
    }
}
