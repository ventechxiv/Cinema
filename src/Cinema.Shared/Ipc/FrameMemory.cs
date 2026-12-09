using System.IO.MemoryMappedFiles;
using System.Security.Cryptography;

namespace Cinema.Shared.Ipc;

/// <summary>
/// Pictures handed over through ordinary shared memory instead of a shared GPU texture (A70): for PCs whose
/// game refuses the companion's shared texture both by name and by handle. The companion writes each BGRA
/// picture; the plugin uploads it to its own texture. Costs a copy per picture on each side, so it is only
/// used after both GPU routes have failed.
/// <para>Layout: a 64-byte header (magic, width, height, sequence) then width × height × 4 bytes of BGRA.
/// The sequence is odd while a picture is being written and even when it is complete (a seqlock): the
/// reader takes the sequence, copies, and keeps the copy only if the sequence is unchanged and even.</para>
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")] // named shared memory; Cinema runs on Windows only
public sealed unsafe class FrameMemory : IDisposable
{
    public const int HeaderSize = 64;
    private const int Magic = 0x464D4E43; // "CNMF"
    private const int MagicOffset = 0, WidthOffset = 4, HeightOffset = 8, SequenceOffset = 16;

    private readonly MemoryMappedFile file;
    private readonly MemoryMappedViewAccessor view;
    private byte* basePtr;

    public string Name { get; }
    public int Width { get; }
    public int Height { get; }
    public int PictureBytes => Width * Height * 4;

    private FrameMemory(string name, MemoryMappedFile file, MemoryMappedViewAccessor view, int width, int height)
    {
        Name = name;
        this.file = file;
        this.view = view;
        Width = width;
        Height = height;
        byte* p = null;
        view.SafeMemoryMappedViewHandle.AcquirePointer(ref p);
        basePtr = p + view.PointerOffset;
    }

    /// <summary>Companion side: a new block for pictures of this size, with a fresh random name.</summary>
    public static FrameMemory Create(int width, int height)
    {
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        // Same prefix and alphabet as texture names, so IpcValidator.IsTextureName accepts it.
        var name = "CinemaCapture_M" + Convert.ToHexString(RandomNumberGenerator.GetBytes(12));
        var size = HeaderSize + (long)width * height * 4;
        var file = MemoryMappedFile.CreateNew(name, size, MemoryMappedFileAccess.ReadWrite);
        var view = file.CreateViewAccessor(0, size, MemoryMappedFileAccess.ReadWrite);
        var memory = new FrameMemory(name, file, view, width, height);
        *(int*)(memory.basePtr + WidthOffset) = width;
        *(int*)(memory.basePtr + HeightOffset) = height;
        Volatile.Write(ref *(long*)(memory.basePtr + SequenceOffset), 0);
        Volatile.Write(ref *(int*)(memory.basePtr + MagicOffset), Magic);
        return memory;
    }

    /// <summary>Plugin side: opens a block announced by the companion; checks its header against the announcement.</summary>
    public static FrameMemory Open(string name, int width, int height)
    {
        var size = HeaderSize + (long)width * height * 4;
        var file = MemoryMappedFile.OpenExisting(name, MemoryMappedFileRights.Read);
        try
        {
            var view = file.CreateViewAccessor(0, size, MemoryMappedFileAccess.Read);
            var memory = new FrameMemory(name, file, view, width, height);
            if (Volatile.Read(ref *(int*)(memory.basePtr + MagicOffset)) != Magic
                || *(int*)(memory.basePtr + WidthOffset) != width || *(int*)(memory.basePtr + HeightOffset) != height)
            {
                memory.Dispose();
                throw new InvalidDataException("The shared picture memory does not match its announcement.");
            }
            return memory;
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    /// <summary>Even = complete picture number (0 = none yet); odd = being written.</summary>
    public long Sequence => Volatile.Read(ref *(long*)(basePtr + SequenceOffset));

    /// <summary>The picture: <see cref="Width"/> × <see cref="Height"/> BGRA, rows of Width × 4 bytes.</summary>
    public nint Pixels => (nint)(basePtr + HeaderSize);

    /// <summary>Companion side: writes one picture (at least <see cref="PictureBytes"/> long).</summary>
    public void Write(ReadOnlySpan<byte> pixels)
    {
        if (pixels.Length < PictureBytes) throw new ArgumentException("Picture too small.", nameof(pixels));
        var seq = (long*)(basePtr + SequenceOffset);
        var next = Volatile.Read(ref *seq) + 1;
        Volatile.Write(ref *seq, next);           // odd: writing
        pixels[..PictureBytes].CopyTo(new Span<byte>(basePtr + HeaderSize, PictureBytes));
        Volatile.Write(ref *seq, next + 1);       // even: complete
    }

    /// <summary>
    /// Companion side: writes one picture from rows that are <paramref name="sourcePitch"/> bytes apart (a mapped
    /// GPU staging texture), each at least Width × 4 bytes long.
    /// </summary>
    public void Write(nint source, int sourcePitch)
    {
        var rowBytes = Width * 4;
        if (source == 0 || sourcePitch < rowBytes) throw new ArgumentException("Bad source rows.", nameof(sourcePitch));
        var seq = (long*)(basePtr + SequenceOffset);
        var next = Volatile.Read(ref *seq) + 1;
        Volatile.Write(ref *seq, next);           // odd: writing
        var dst = basePtr + HeaderSize;
        var src = (byte*)source;
        for (var y = 0; y < Height; y++)
            Buffer.MemoryCopy(src + (long)y * sourcePitch, dst + (long)y * rowBytes, rowBytes, rowBytes);
        Volatile.Write(ref *seq, next + 1);       // even: complete
    }

    /// <summary>
    /// Plugin side: if a newer complete picture than <paramref name="lastSequence"/> is there, hands its pixels
    /// to <paramref name="copy"/> and returns its sequence when it was not overwritten meanwhile; otherwise
    /// returns <paramref name="lastSequence"/> (nothing new, or torn: the next call gets the next picture).
    /// </summary>
    public long TryCopy(long lastSequence, Action<nint> copy)
    {
        var before = Sequence;
        if (before == lastSequence || before == 0 || (before & 1) != 0) return lastSequence;
        copy(Pixels);
        return Sequence == before ? before : lastSequence;
    }

    public void Dispose()
    {
        if (basePtr != null)
        {
            view.SafeMemoryMappedViewHandle.ReleasePointer();
            basePtr = null;
        }
        view.Dispose();
        file.Dispose();
    }
}
