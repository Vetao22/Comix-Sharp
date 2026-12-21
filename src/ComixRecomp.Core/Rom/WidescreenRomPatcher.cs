namespace ComixRecomp.Core.Rom;

/// <summary>
/// Applies safe, in-memory 68000 patches to a copy of the Comix Zone (USA) ROM
/// so horizontal sprite culling expands from [0..320] to [-40..360] for 400x224 widescreen playback.
/// Never mutates the caller's ROM buffer or on-disk file, keeping original SHA-1 cache keys intact.
/// </summary>
public static class WidescreenRomPatcher
{
    // Right-edge immediate patches (320 -> 360)
    private const int HFlipRightCullOffset = 0x1CD2E8;   // CMPI.W #-320, D0 (0C40 FEC0 -> 0C40 FE98)
    private const int NormalRightCullOffset = 0x1CD302;  // CMPI.W #+320, D0 (0C40 0140 -> 0C40 0168)
    private const int SecondaryRightCullOffset = 0x1CFFA0; // CMPI.W #448, D4 (0C44 01C0 -> 0C44 01E8)

    // Left-edge code-cave patches (0 -> -40) in unused 0xFF tail (0x1FD150..0x1FFFFF)
    private const int HFlipLeftCullOffset = 0x1CD2D6;    // 1029 0002 4880 9044 (followed by 6CD4 BGE.S)
    private const int NormalLeftCullOffset = 0x1CD2F0;   // 1029 0003 4880 D044 (followed by 6FBA BLE.S)
    private const int HFlipLeftCaveAddr = 0x1FFF00;
    private const int NormalLeftCaveAddr = 0x1FFF10;

    private static readonly byte[] HFlipLeftCave =
    {
        0x10, 0x29, 0x00, 0x02, // MOVE.B 2(A1), D0
        0x48, 0x80,             // EXT.W D0
        0x90, 0x44,             // SUB.W D4, D0
        0x0C, 0x40, 0x00, 0x28, // CMPI.W #+40, D0
        0x4E, 0x75,             // RTS (preserves CCR for BGE.S)
    };

    private static readonly byte[] NormalLeftCave =
    {
        0x10, 0x29, 0x00, 0x03, // MOVE.B 3(A1), D0
        0x48, 0x80,             // EXT.W D0
        0xD0, 0x44,             // ADD.W D4, D0
        0x0C, 0x40, 0xFF, 0xD8, // CMPI.W #-40, D0
        0x4E, 0x75,             // RTS (preserves CCR for BLE.S)
    };

    private static readonly byte[] JsrHFlipLeftCave =
    {
        0x4E, 0xB9, 0x00, 0x1F, 0xFF, 0x00, // JSR $001FFF00
        0x4E, 0x71,                         // NOP
    };

    private static readonly byte[] JsrNormalLeftCave =
    {
        0x4E, 0xB9, 0x00, 0x1F, 0xFF, 0x10, // JSR $001FFF10
        0x4E, 0x71,                         // NOP
    };

    public static byte[] CreatePatchedCopy(byte[] rom)
    {
        byte[] copy = (byte[])rom.Clone();
        ApplyInPlace(copy);
        return copy;
    }

    public static bool TryVerifyPatched(byte[] rom)
    {
        if (rom.Length < NormalLeftCaveAddr + 16) return false;
        return MatchesBytes(rom, HFlipRightCullOffset, 0x0C, 0x40, 0xFE, 0x98)
            && MatchesBytes(rom, NormalRightCullOffset, 0x0C, 0x40, 0x01, 0x68)
            && MatchesBytes(rom, SecondaryRightCullOffset, 0x0C, 0x44, 0x01, 0xE8)
            && MatchesSpan(rom, HFlipLeftCullOffset, JsrHFlipLeftCave)
            && MatchesBytes(rom, HFlipLeftCullOffset + 8, 0x6C, 0xD4)
            && MatchesSpan(rom, NormalLeftCullOffset, JsrNormalLeftCave)
            && MatchesBytes(rom, NormalLeftCullOffset + 8, 0x6F, 0xBA)
            && MatchesSpan(rom, HFlipLeftCaveAddr, HFlipLeftCave)
            && MatchesSpan(rom, NormalLeftCaveAddr, NormalLeftCave);
    }

    private static void ApplyInPlace(byte[] rom)
    {
        if (rom.Length < NormalLeftCaveAddr + 16) return;

        // Verify all exact Comix Zone (USA) right-edge signatures
        if (!MatchesBytes(rom, HFlipRightCullOffset, 0x0C, 0x40, 0xFE, 0xC0)
            || !MatchesBytes(rom, NormalRightCullOffset, 0x0C, 0x40, 0x01, 0x40)
            || !MatchesBytes(rom, SecondaryRightCullOffset, 0x0C, 0x44, 0x01, 0xC0))
        {
            return;
        }

        // Verify both left-edge signatures and unused 0xFF code-cave region
        if (!MatchesBytes(rom, HFlipLeftCullOffset, 0x10, 0x29, 0x00, 0x02, 0x48, 0x80, 0x90, 0x44, 0x6C, 0xD4)
            || !MatchesBytes(rom, NormalLeftCullOffset, 0x10, 0x29, 0x00, 0x03, 0x48, 0x80, 0xD0, 0x44, 0x6F, 0xBA)
            || !IsAllByte(rom, HFlipLeftCaveAddr, 0x20, 0xFF))
        {
            return;
        }

        // Right-edge patches (320 -> 360)
        rom[HFlipRightCullOffset + 2] = 0xFE;
        rom[HFlipRightCullOffset + 3] = 0x98;

        rom[NormalRightCullOffset + 2] = 0x01;
        rom[NormalRightCullOffset + 3] = 0x68;

        rom[SecondaryRightCullOffset + 2] = 0x01;
        rom[SecondaryRightCullOffset + 3] = 0xE8;

        // Left-edge code caves (0 -> -40)
        HFlipLeftCave.CopyTo(rom, HFlipLeftCaveAddr);
        NormalLeftCave.CopyTo(rom, NormalLeftCaveAddr);
        JsrHFlipLeftCave.CopyTo(rom, HFlipLeftCullOffset);
        JsrNormalLeftCave.CopyTo(rom, NormalLeftCullOffset);
    }

    private static bool MatchesBytes(byte[] buf, int offset, params byte[] expected)
        => MatchesSpan(buf, offset, expected);

    private static bool MatchesSpan(byte[] buf, int offset, ReadOnlySpan<byte> expected)
    {
        if (offset < 0 || offset + expected.Length > buf.Length) return false;
        return buf.AsSpan(offset, expected.Length).SequenceEqual(expected);
    }

    private static bool IsAllByte(byte[] buf, int offset, int length, byte value)
    {
        for (int i = 0; i < length; i++)
            if (buf[offset + i] != value) return false;
        return true;
    }
}
