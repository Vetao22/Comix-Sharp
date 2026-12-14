using System.Globalization;
using ComixRecomp.Core.Config;
using ComixRecomp.Core.Cpu;

namespace ComixRecomp.Core.Cheats;

/// <summary>
/// Applies ROM-verified Comix Zone (USA) RAM cheats and optional custom Pro Action Replay codes.
/// </summary>
public sealed class CheatEngine
{
    private const int RamInvincibility = 0xBEE7;      // Built-in jukebox invincibility flag (0xFF = ON)
    private const int RamStageSelect = 0xBEE8;        // Built-in jukebox stage select flag (0xFF = ON)
    private const int RamHealthHi = 0xBF04;           // Sketch HP (16-bit big-endian word, 0x04FF = 100%)
    private const int RamHealthLo = 0xBF05;
    private const int RamContinues = 0xBFD1;          // Continues counter
    private const ushort FullHealthValue = 0x04FF;

    private readonly record struct ParCode(int RamOffset, ushort Value, bool IsWord);

    private CheatSettings _settings = new();
    private bool _appliedInvincibility;
    private bool _appliedStageSelect;
    private string _cachedParSource = "";
    private List<ParCode> _parsedParCodes = new();

    public CheatSettings Settings
    {
        get => _settings;
        set => _settings = value ?? new CheatSettings();
    }

    public bool NeedsCleanup => _appliedInvincibility || _appliedStageSelect;

    public void Apply(M68k cpu)
    {
        var cfg = _settings;
        if (!cfg.Enabled && !NeedsCleanup)
            return;

        byte[] ram = cpu.Ram;
        bool invinc = cfg.Enabled && (cfg.Invincibility || cfg.InfiniteHealth);

        // Unified Invincibility (0xFFBEE7) + Infinite Health (0xFFBF04..0xFFBF05)
        if (invinc)
        {
            ram[RamInvincibility] = 0xFF;
            _appliedInvincibility = true;

            ushort currentHp = (ushort)((ram[RamHealthHi] << 8) | ram[RamHealthLo]);
            if (currentHp > 0 && currentHp < FullHealthValue)
            {
                ram[RamHealthHi] = (byte)(FullHealthValue >> 8);
                ram[RamHealthLo] = (byte)(FullHealthValue & 0xFF);
            }
        }
        else if (_appliedInvincibility)
        {
            ram[RamInvincibility] = 0x00;
            _appliedInvincibility = false;
        }

        // Stage Select flag (0xFFBEE8)
        if (cfg.Enabled && cfg.StageSelect)
        {
            ram[RamStageSelect] = 0xFF;
            _appliedStageSelect = true;
        }
        else if (_appliedStageSelect)
        {
            ram[RamStageSelect] = 0x00;
            _appliedStageSelect = false;
        }

        if (!cfg.Enabled)
            return;

        // Unlimited Continues (0xFFBFD1)
        if (cfg.UnlimitedContinues && ram[RamContinues] < 9)
        {
            ram[RamContinues] = 9;
        }

        // Custom Pro Action Replay codes (FFxxxx:yyyy or FFxxxx:yy)
        if (!string.IsNullOrWhiteSpace(cfg.CustomParCodes))
        {
            var codes = GetParsedCodes(cfg.CustomParCodes);
            for (int i = 0; i < codes.Count; i++)
            {
                var c = codes[i];
                if (c.IsWord)
                {
                    ram[c.RamOffset & 0xFFFF] = (byte)(c.Value >> 8);
                    ram[(c.RamOffset + 1) & 0xFFFF] = (byte)(c.Value & 0xFF);
                }
                else
                {
                    ram[c.RamOffset & 0xFFFF] = (byte)(c.Value & 0xFF);
                }
            }
        }
    }

    private List<ParCode> GetParsedCodes(string raw)
    {
        if (string.Equals(raw, _cachedParSource, StringComparison.Ordinal))
            return _parsedParCodes;

        _cachedParSource = raw;
        _parsedParCodes = ParseParCodes(raw);
        return _parsedParCodes;
    }

    private static List<ParCode> ParseParCodes(string raw)
    {
        var list = new List<ParCode>();
        var tokens = raw.Split(new[] { ';', ',', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (string token in tokens)
        {
            int colon = token.IndexOf(':');
            if (colon <= 0 || colon >= token.Length - 1) continue;

            string addrPart = token[..colon].Trim();
            string valPart = token[(colon + 1)..].Trim();

            if (!uint.TryParse(addrPart, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint addr)) continue;
            if (addr < 0xFF0000 || addr > 0xFFFFFF) continue;
            if (!ushort.TryParse(valPart, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ushort val)) continue;

            bool isWord = valPart.Length > 2;
            list.Add(new ParCode((int)(addr & 0xFFFF), val, isWord));
        }
        return list;
    }
}
