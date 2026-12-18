using System.Text.Json.Serialization;

namespace Pal.Core.Cutscene;

/// <summary>
/// Single authoritative 320x200 (64,000-byte) 8-bit indexed cutscene canvas + backup buffer
/// (gpScreen / gpScreenBak equivalent for RNG differential frames, FBP blits/blends/scrolls,
/// and 0x003B-0x003D RNG dialogue backup/restore). Pure .NET, zero Godot dependency.
/// </summary>
public sealed class IndexedCanvas64K
{
    public const int Width = 320;
    public const int Height = 200;
    public const int ByteLength = Width * Height;

    private readonly byte[] pixels = new byte[ByteLength];
    private readonly byte[] backup = new byte[ByteLength];

    [JsonIgnore]
    public ReadOnlySpan<byte> Pixels => pixels;
    [JsonIgnore]
    public ReadOnlySpan<byte> BackupPixels => backup;
    public bool HasBackup { get; private set; }
    public int Revision { get; private set; }

    public IndexedCanvas64K() { }

    public IndexedCanvas64K(IndexedCanvas64K source)
    {
        ArgumentNullException.ThrowIfNull(source);
        Array.Copy(source.pixels, pixels, ByteLength);
        Array.Copy(source.backup, backup, ByteLength);
        HasBackup = source.HasBackup;
        Revision = source.Revision;
    }

    public IndexedCanvas64K Clone() => new(this);

    /// <summary>Returns an isolated host presentation's pixels and backup to this existing
    /// canvas owner before its synchronous script continuation resumes.</summary>
    public void CopyFrom(IndexedCanvas64K source)
    {
        ArgumentNullException.ThrowIfNull(source);
        Array.Copy(source.pixels, pixels, ByteLength);
        Array.Copy(source.backup, backup, ByteLength);
        HasBackup = source.HasBackup;
        Revision = source.Revision;
    }

    /// <summary>Clears the 64 KB canvas to a single palette index (0 = black for WIN95 0x0076).</summary>
    public void Clear(byte colorIndex = 0)
    {
        Array.Fill(pixels, colorIndex);
        Revision++;
    }

    /// <summary>Copies a raw 320x200 8-bit indexed FBP bitmap linearly onto the canvas.</summary>
    public void BlitFbp(ReadOnlySpan<byte> fbpIndices)
    {
        if (fbpIndices.Length != ByteLength)
            throw new ArgumentException($"FBP bitmap must be exactly {ByteLength} bytes.", nameof(fbpIndices));
        fbpIndices.CopyTo(pixels);
        Revision++;
    }

    /// <summary>PAL_FadeToRed reserves 0x4F for subsequent text. Leave gpScreenBak intact.</summary>
    public void RemapWhiteForRedFade()
    {
        pixels.AsSpan().Replace((byte)0x4F, (byte)0x4E);
        Revision++;
    }

    /// <summary>Backs up the current canvas into the backup buffer (VIDEO_BackupScreen).</summary>
    public void Backup()
    {
        Array.Copy(pixels, backup, ByteLength);
        HasBackup = true;
    }

    /// <summary>Restores the canvas from the backup buffer (VIDEO_RestoreScreen).</summary>
    public bool Restore()
    {
        if (!HasBackup) return false;
        Array.Copy(backup, pixels, ByteLength);
        Revision++;
        return true;
    }

    /// <summary>Applies one YJ2-decompressed RNG differential bytecode frame onto the canvas.</summary>
    public void ApplyRngFrame(ReadOnlySpan<byte> frameBytecode)
    {
        RngBytecodeDecoder.ApplyFrame(frameBytecode, pixels);
        Revision++;
    }

    /// <summary>
    /// Executes one interleaved step of PAL_ShowFBP (ending.c:96-124): 16 passes (0..15) x 6 phases
    /// ({0, 3, 1, 5, 2, 4}), stepping each pixel's low 4 bits toward targetFbp while adopting target's high 4 bits,
    /// storing into backup and restoring to the live canvas.
    /// </summary>
    public void BlendFbpInterleavedStep(ReadOnlySpan<byte> targetFbp, int passIndex, int phaseIndex)
    {
        if (targetFbp.Length != ByteLength)
            throw new ArgumentException($"Target FBP bitmap must be exactly {ByteLength} bytes.", nameof(targetFbp));
        if (passIndex is < 0 or > 15)
            throw new ArgumentOutOfRangeException(nameof(passIndex), "passIndex must be in 0..15.");
        if (phaseIndex is < 0 or > 5)
            throw new ArgumentOutOfRangeException(nameof(phaseIndex), "phaseIndex must be in 0..5.");

        for (int k = phaseIndex; k < ByteLength; k += 6)
        {
            byte a = targetFbp[k];
            byte b = backup[k];
            if (passIndex > 0)
            {
                if ((a & 0x0F) > (b & 0x0F))
                    b++;
                else if ((a & 0x0F) < (b & 0x0F))
                    b--;
            }
            backup[k] = (byte)((a & 0xF0) | (b & 0x0F));
        }

        Array.Copy(backup, pixels, ByteLength);
        HasBackup = true;
        Revision++;
    }

    /// <summary>
    /// Executes one line step of PAL_ScrollFBP (ending.c:213-254) combining backup and targetFbp.
    /// </summary>
    public void ScrollFbpStep(ReadOnlySpan<byte> targetFbp, int lineOffset, bool scrollDown) =>
        ScrollFbpStep(backup, targetFbp, lineOffset, scrollDown);

    /// <summary>Join two independent images without replacing the script's screen backup.</summary>
    public void ScrollFbpStep(ReadOnlySpan<byte> sourceFbp, ReadOnlySpan<byte> targetFbp, int lineOffset, bool scrollDown)
    {
        if (sourceFbp.Length != ByteLength)
            throw new ArgumentException($"Source FBP bitmap must be exactly {ByteLength} bytes.", nameof(sourceFbp));
        if (targetFbp.Length != ByteLength)
            throw new ArgumentException($"Target FBP bitmap must be exactly {ByteLength} bytes.", nameof(targetFbp));

        int clamped = Math.Clamp(lineOffset, 0, Height);
        int remainRows = Height - clamped;
        if (scrollDown)
        {
            if (remainRows > 0)
                sourceFbp[..(remainRows * Width)].CopyTo(pixels.AsSpan(clamped * Width, remainRows * Width));
            if (clamped > 0)
                targetFbp.Slice((Height - clamped) * Width, clamped * Width).CopyTo(pixels.AsSpan(0, clamped * Width));
        }
        else
        {
            if (remainRows > 0)
                sourceFbp[(clamped * Width)..].CopyTo(pixels.AsSpan(0, remainRows * Width));
            if (clamped > 0)
                targetFbp.Slice(0, clamped * Width).CopyTo(pixels.AsSpan((Height - clamped) * Width, clamped * Width));
        }

        Revision++;
    }
}
