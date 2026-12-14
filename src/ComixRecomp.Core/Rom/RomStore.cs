namespace ComixRecomp.Core.Rom;

/// <summary>Keeps the user's ROM inside the internal data folder next to the executable.</summary>
public static class RomStore
{
    /// <summary>True when a valid ROM is present in the internal folder.</summary>
    public static bool HasValidRom() => File.Exists(AppPaths.RomPath) && RomValidator.ValidateFile(AppPaths.RomPath).IsOk;

    public static RomValidationResult CheckInternal() => RomValidator.ValidateFile(AppPaths.RomPath);

    /// <summary>Validates the given file and copies a normalised image into the internal folder.</summary>
    public static RomValidationResult Import(string sourcePath)
    {
        RomValidationResult result;
        byte[] raw;
        try { raw = File.ReadAllBytes(sourcePath); }
        catch (Exception ex) { return new(RomValidationStatus.IoError, $"Unable to read file: {ex.Message}"); }

        result = RomValidator.Validate(raw);
        if (!result.IsOk) return result;

        try
        {
            AppPaths.EnsureAll();
            File.WriteAllBytes(AppPaths.RomPath, RomValidator.Normalize(raw));
        }
        catch (Exception ex) { return new(RomValidationStatus.IoError, $"Unable to copy ROM: {ex.Message}"); }
        return result;
    }

    public static byte[] Load()
    {
        var res = CheckInternal();
        if (!res.IsOk) throw new InvalidOperationException(res.Message);
        return RomValidator.Normalize(File.ReadAllBytes(AppPaths.RomPath));
    }
}
