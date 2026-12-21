namespace Cinema.Shared.Ipc;

public static class IpcConstants
{
    public const int ProtocolVersion = 5; // 4: surfaces carry the shared handle (A69); 5: audio stats and Radio audio options (A108, A109)

    /// <summary>Largest accepted frame. Control messages are tiny; this bounds a hostile peer.</summary>
    public const int MaxMessageBytes = 1 << 20;

    public const int MaxStringLength = 512;
    public const int MaxSources = 512;
    public const int TokenBytes = 32;
}
