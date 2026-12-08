namespace Cinema.Shared.Live;

/// <summary>Small helpers for H.264 Annex B byte streams (start-code delimited NAL units).</summary>
public static class H264
{
    public const int NalIdr = 5;
    public const int NalSps = 7;
    public const int NalPps = 8;

    /// <summary>The NAL unit types present in an Annex B access unit, as a bit set (bit n = type n).</summary>
    public static uint NalTypes(ReadOnlySpan<byte> accessUnit)
    {
        uint types = 0;
        for (var i = 0; i + 3 < accessUnit.Length; i++)
        {
            // Both 3-byte (00 00 01) and 4-byte (00 00 00 01) start codes end in 00 00 01.
            if (accessUnit[i] != 0 || accessUnit[i + 1] != 0 || accessUnit[i + 2] != 1) continue;
            types |= 1u << (accessUnit[i + 3] & 0x1F);
            i += 3;
        }
        return types;
    }

    public static bool Has(uint types, int nalType) => (types & (1u << nalType)) != 0;

    /// <summary>True when the access unit starts with an Annex B start code.</summary>
    public static bool IsAnnexB(ReadOnlySpan<byte> data) =>
        data.Length >= 4 && data[0] == 0 && data[1] == 0 && (data[2] == 1 || (data[2] == 0 && data[3] == 1));

    /// <summary>
    /// A decoder that joins mid-stream needs SPS and PPS before an IDR picture. Some hardware encoders
    /// put them only in the stream's first output (or only in the media type's sequence header), so
    /// they are prepended to IDR access units that lack them.
    /// </summary>
    public static byte[] WithParameterSets(byte[] accessUnit, ReadOnlySpan<byte> sequenceHeader)
    {
        var types = NalTypes(accessUnit);
        if (!Has(types, NalIdr) || Has(types, NalSps) || sequenceHeader.IsEmpty || !IsAnnexB(sequenceHeader)) return accessUnit;
        var header = NalTypes(sequenceHeader);
        if (!Has(header, NalSps) || !Has(header, NalPps)) return accessUnit;
        var result = new byte[sequenceHeader.Length + accessUnit.Length];
        sequenceHeader.CopyTo(result);
        accessUnit.CopyTo(result.AsSpan(sequenceHeader.Length));
        return result;
    }
}
