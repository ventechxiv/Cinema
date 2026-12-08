namespace Cinema.Shared.Ipc;

public static class IpcConstants
{
    public const int ProtocolVersion = 3;

    /// <summary>Largest accepted frame. Control messages are tiny; this bounds a hostile peer.</summary>
    public const int MaxMessageBytes = 1 << 20;

    public const int MaxStringLength = 512;
    public const int MaxSources = 512;
    public const int TokenBytes = 32;
}
