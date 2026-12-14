using System.Security.Cryptography;
using System.Text;

namespace ComixRecomp.Core.Rom;

public enum RomValidationStatus
{
    Ok,
    NotFound,
    WrongSize,
    NotComixZone,
    UnsupportedRevision,
    BadChecksum,
    IoError,
}

public sealed record RomValidationResult(
    RomValidationStatus Status,
    string Message,
    string? Sha1 = null,
    string Title = "",
    string Serial = "",
    string Region = "")
{
    public bool IsOk => Status == RomValidationStatus.Ok;
}

/// <summary>Validates that a file is the supported Comix Zone (USA) cartridge dump.</summary>
public static class RomValidator
{
    public const int RomSize = 0x200000;
    public const string SupportedSha1 = "E8747EEFDF61172BE9DA8787BA5BE447EC73180F";
    public const string SupportedName = "Comix Zone (USA)";

    /// <summary>Normalises common dump formats (512-byte copier header, SMD interleave) to a plain big-endian image.</summary>
    public static byte[] Normalize(byte[] data)
    {
        if (data.Length == RomSize + 512)
        {
            var body = data.AsSpan(512).ToArray();
            // SMD interleaved files have 16 KB blocks with odd bytes first.
            if (!LooksLikeHeader(body) && LooksLikeHeader(Deinterleave(body)))
                return Deinterleave(body);
            return body;
        }
        if (data.Length == RomSize && !LooksLikeHeader(data) && LooksLikeHeader(Deinterleave(data)))
            return Deinterleave(data);
        return data;
    }

    private static bool LooksLikeHeader(byte[] d) =>
        d.Length >= 0x200 && (Encoding.ASCII.GetString(d, 0x100, 4) == "SEGA" || Encoding.ASCII.GetString(d, 0x101, 4) == "SEGA");

    private static byte[] Deinterleave(byte[] src)
    {
        var dst = new byte[src.Length];
        for (int block = 0; block < src.Length / 0x4000; block++)
        {
            int b = block * 0x4000;
            for (int i = 0; i < 0x2000; i++)
            {
                dst[b + i * 2 + 1] = src[b + i];
                dst[b + i * 2] = src[b + 0x2000 + i];
            }
        }
        return dst;
    }

    public static RomValidationResult ValidateFile(string path)
    {
        if (!File.Exists(path)) return new(RomValidationStatus.NotFound, "ROM file not found.");
        try { return Validate(File.ReadAllBytes(path)); }
        catch (Exception ex) { return new(RomValidationStatus.IoError, $"Error reading ROM: {ex.Message}"); }
    }

    public static RomValidationResult Validate(byte[] raw)
    {
        var data = Normalize(raw);
        if (data.Length != RomSize)
            return new(RomValidationStatus.WrongSize, $"Invalid size ({data.Length:N0} bytes). Expected 2,097,152 bytes.");

        string title = Encoding.ASCII.GetString(data, 0x150, 48).Trim();
        string serial = Encoding.ASCII.GetString(data, 0x180, 14).Trim();
        string region = Encoding.ASCII.GetString(data, 0x1F0, 16).Trim();
        string sha1 = Convert.ToHexString(SHA1.HashData(data));

        if (!title.StartsWith("COMIX ZONE", StringComparison.OrdinalIgnoreCase))
            return new(RomValidationStatus.NotComixZone, $"This ROM is not Comix Zone (title: \"{title}\").", sha1, title, serial, region);

        ushort hdr = (ushort)(data[0x18E] << 8 | data[0x18F]);
        ushort sum = 0;
        for (int i = 0x200; i < data.Length; i += 2) sum += (ushort)(data[i] << 8 | data[i + 1]);
        if (sum != hdr)
            return new(RomValidationStatus.BadChecksum, "Internal checksum mismatch — corrupted or modified ROM dump.", sha1, title, serial, region);

        if (!string.Equals(sha1, SupportedSha1, StringComparison.OrdinalIgnoreCase))
            return new(RomValidationStatus.UnsupportedRevision,
                $"Unsupported revision (serial {serial}, region {region}). Please use \"{SupportedName}\".", sha1, title, serial, region);

        return new(RomValidationStatus.Ok, $"{SupportedName} verified.", sha1, title, serial, region);
    }
}
