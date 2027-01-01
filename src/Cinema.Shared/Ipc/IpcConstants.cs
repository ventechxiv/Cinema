namespace Cinema.Shared.Ipc;

public static class IpcConstants
{
    public const int ProtocolVersion = 8; // 4: surfaces carry the shared handle (A69); 5: audio-only sessions and live modes (A108–A110); 6: RED choice for audio only (A121); 7: media player (A129); 8: removing and banning guests (A167)

    /// <summary>Largest accepted frame. Control messages are tiny; this bounds a hostile peer.</summary>
    public const int MaxMessageBytes = 1 << 20;

    public const int MaxStringLength = 512;
    public const int MaxSources = 512;
    public const int TokenBytes = 32;
}
