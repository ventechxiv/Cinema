using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Cinema.Shared.Ipc;

/// <summary>Length-prefixed (uint32 little-endian) UTF-8 JSON frames.</summary>
public static class IpcFraming
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        MaxDepth = 16,
    };

    public static byte[] Encode(IpcMessage message)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(message, JsonOptions);
        if (body.Length > IpcConstants.MaxMessageBytes)
            throw new InvalidOperationException($"IPC message too large ({body.Length} bytes).");
        var frame = new byte[4 + body.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(frame, (uint)body.Length);
        body.CopyTo(frame, 4);
        return frame;
    }

    public static async Task WriteAsync(Stream stream, IpcMessage message, CancellationToken ct)
    {
        var frame = Encode(message);
        await stream.WriteAsync(frame, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Reads one message. Returns null on clean end of stream.</summary>
    /// <exception cref="InvalidDataException">The peer sent a malformed or oversized frame.</exception>
    public static async Task<IpcMessage?> ReadAsync(Stream stream, CancellationToken ct)
    {
        var header = new byte[4];
        if (!await ReadExactAsync(stream, header, ct).ConfigureAwait(false))
            return null;
        var length = BinaryPrimitives.ReadUInt32LittleEndian(header);
        if (length == 0 || length > IpcConstants.MaxMessageBytes)
            throw new InvalidDataException($"Invalid IPC frame length {length}.");
        var body = new byte[length];
        if (!await ReadExactAsync(stream, body, ct).ConfigureAwait(false))
            throw new InvalidDataException("IPC stream ended inside a frame.");
        return Decode(body);
    }

    public static IpcMessage Decode(ReadOnlySpan<byte> body)
    {
        IpcMessage? message;
        try
        {
            message = JsonSerializer.Deserialize<IpcMessage>(body, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Malformed IPC message.", ex);
        }
        catch (NotSupportedException ex)
        {
            throw new InvalidDataException("Unknown IPC message type.", ex);
        }
        if (message is null)
            throw new InvalidDataException("Empty IPC message.");
        var error = IpcValidator.Validate(message);
        if (error is not null)
            throw new InvalidDataException($"Invalid IPC message: {error}");
        return message;
    }

    private static async Task<bool> ReadExactAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        var read = 0;
        while (read < buffer.Length)
        {
            var n = await stream.ReadAsync(buffer.AsMemory(read), ct).ConfigureAwait(false);
            if (n == 0)
            {
                if (read == 0) return false;
                throw new InvalidDataException("IPC stream ended inside a frame.");
            }
            read += n;
        }
        return true;
    }
}
