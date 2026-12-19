using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text.Json;
using Avalonia.Media.Imaging;
using ComixRecomp.App.Mvvm;
using ComixRecomp.App.Services;
using ComixRecomp.Core;
using ComixRecomp.Core.Config;
using ComixRecomp.Core.Rom;
using ComixRecomp.Core.TexturePack;
using ComixRecomp.Core.Video;
using ComixRecomp.Recompiler;

namespace ComixRecomp.App.ViewModels;

public sealed record FpsCapOption(int Value, string Label)
{
    public override string ToString() => Label;
}

public sealed class KeyBindItem : ObservableObject
{
    private string _keyName;
    private bool _isListening;

    public string ButtonName { get; }
    public string DisplayName { get; }

    public string KeyName
    {
        get => _keyName;
        set => SetField(ref _keyName, value);
    }

    public bool IsListening
    {
        get => _isListening;
        set => SetField(ref _isListening, value);
    }

    public RelayCommand ListenCommand { get; }

    public KeyBindItem(string buttonName, string displayName, string keyName, Action<KeyBindItem> onListen)
    {
        ButtonName = buttonName;
        DisplayName = displayName;
        _keyName = keyName;
        ListenCommand = new RelayCommand(() => onListen(this));
    }
}

public sealed class SettingsViewModel : ViewModelBase
{
    private GameSettings _settings;
    private readonly Action _onForceRecompile;
    private readonly Action _onChangeRom;
    private readonly Action<string> _notify;
    private readonly ShaderPreviewRenderer _previewRenderer = new();
    private WriteableBitmap? _shaderPreviewImage;
    private KeyBindItem? _listeningItem;
    private CancellationTokenSource? _saveDebounce;

    public SettingsViewModel(Action onForceRecompile, Action onChangeRom, Action<string> notify)
    {
        _onForceRecompile = onForceRecompile;
        _onChangeRom = onChangeRom;
        _notify = notify;
        _settings = GameSettings.Load();

        ResetDefaultsCommand = new RelayCommand(ResetDefaults);
        ForceRecompileCommand = new RelayCommand(_onForceRecompile);
        ChangeRomCommand = new RelayCommand(_onChangeRom);
        OpenTexturePackFolderCommand = new RelayCommand(OpenTexturePackFolder);
        ExportTexturePackCommand = new AsyncRelayCommand(ExportTexturePackAsync);

        RebuildKeyBindings();
        RefreshShaderPreview();
    }

    public IReadOnlyList<UpscaleFilter> FilterOptions { get; } = Enum.GetValues<UpscaleFilter>();
    public IReadOnlyList<AntiAliasing> AaOptions { get; } = Enum.GetValues<AntiAliasing>();
    public IReadOnlyList<AspectMode> AspectOptions { get; } = Enum.GetValues<AspectMode>();
    public IReadOnlyList<AudioProfile> AudioProfileOptions { get; } = Enum.GetValues<AudioProfile>();

    public IReadOnlyList<FpsCapOption> FpsCapOptions { get; } = new FpsCapOption[]
    {
        new(0, "Unlimited (Free)"),
        new(30, "30 FPS"),
        new(60, "60 FPS"),
        new(75, "75 FPS"),
        new(90, "90 FPS"),
        new(120, "120 FPS"),
        new(144, "144 FPS"),
        new(165, "165 FPS"),
        new(240, "240 FPS"),
    };

    public ObservableCollection<KeyBindItem> KeyBindings { get; } = new();

    public RelayCommand ResetDefaultsCommand { get; }
    public RelayCommand ForceRecompileCommand { get; }
    public RelayCommand ChangeRomCommand { get; }
    public RelayCommand OpenTexturePackFolderCommand { get; }
    public AsyncRelayCommand ExportTexturePackCommand { get; }

    // ---- Graphics -------------------------------------------------------------------------------
    public int RenderScale
    {
        get => _settings.Graphics.RenderScale;
        set { _settings.Graphics.RenderScale = Math.Clamp(value, 1, 8); OnPropertyChanged(); OnPropertyChanged(nameof(ResolutionLabel)); ScheduleSave(); }
    }
    public string ResolutionLabel
    {
        get
        {
            int baseW = Aspect switch
            {
                AspectMode.Widescreen16x9 => 400,
                AspectMode.Widescreen16x10 => 360,
                AspectMode.Ultrawide21x9 => 523,
                AspectMode.SuperUltrawide32x9 => 796,
                _ => Vdp.ScreenWidth,
            };
            return $"{baseW * RenderScale} × {Vdp.ScreenHeight * RenderScale} px ({RenderScale}x)";
        }
    }

    public UpscaleFilter Filter { get => _settings.Graphics.Filter; set { _settings.Graphics.Filter = value; OnPropertyChanged(); ScheduleSave(); } }
    public AntiAliasing AntiAliasing { get => _settings.Graphics.AntiAliasing; set { _settings.Graphics.AntiAliasing = value; OnPropertyChanged(); ScheduleSave(); } }
    public AspectMode Aspect
    {
        get => _settings.Graphics.Aspect;
        set { _settings.Graphics.Aspect = value; OnPropertyChanged(); OnPropertyChanged(nameof(ResolutionLabel)); ScheduleSave(); }
    }
    public bool HighFrameRate { get => _settings.Graphics.HighFrameRate; set { _settings.Graphics.HighFrameRate = value; OnPropertyChanged(); ScheduleSave(); } }
    public int FrameRateCap
    {
        get => _settings.Graphics.FrameRateCap;
        set
        {
            _settings.Graphics.FrameRateCap = Math.Max(0, value);
            if (_settings.Graphics.FrameRateCap == 0 || _settings.Graphics.FrameRateCap > 60)
            {
                _settings.Graphics.VSync = false;
                OnPropertyChanged(nameof(VSync));
            }
            OnPropertyChanged();
            OnPropertyChanged(nameof(FrameRateCapLabel));
            OnPropertyChanged(nameof(SelectedFpsCapOption));
            ScheduleSave();
        }
    }
    public FpsCapOption SelectedFpsCapOption
    {
        get => FpsCapOptions.FirstOrDefault(o => o.Value == _settings.Graphics.FrameRateCap) ?? FpsCapOptions[0];
        set
        {
            if (value == null) return;
            FrameRateCap = value.Value;
        }
    }
    public string FrameRateCapLabel => FrameRateCap == 0 ? "Unlimited (Free)" : $"{FrameRateCap} FPS";
    public bool VSync { get => _settings.Graphics.VSync; set { _settings.Graphics.VSync = value; OnPropertyChanged(); ScheduleSave(); } }
    public bool Fullscreen { get => _settings.Graphics.Fullscreen; set { _settings.Graphics.Fullscreen = value; OnPropertyChanged(); ScheduleSave(); } }
    public bool RemasterGraphics { get => _settings.Graphics.RemasterGraphics; set { _settings.Graphics.RemasterGraphics = value; OnPropertyChanged(); RefreshShaderPreview(); ScheduleSave(); } }
    public double Saturation { get => _settings.Graphics.Saturation; set { _settings.Graphics.Saturation = (float)value; OnPropertyChanged(); OnPropertyChanged(nameof(SaturationLabel)); RefreshShaderPreview(); ScheduleSave(); } }
    public double InkStrength { get => _settings.Graphics.InkStrength; set { _settings.Graphics.InkStrength = (float)value; OnPropertyChanged(); OnPropertyChanged(nameof(InkStrengthLabel)); RefreshShaderPreview(); ScheduleSave(); } }
    public double ScanlineIntensity { get => _settings.Graphics.ScanlineIntensity; set { _settings.Graphics.ScanlineIntensity = (float)value; OnPropertyChanged(); OnPropertyChanged(nameof(ScanlineLabel)); RefreshShaderPreview(); ScheduleSave(); } }
    public bool UseTexturePacks { get => _settings.Graphics.UseTexturePacks; set { _settings.Graphics.UseTexturePacks = value; OnPropertyChanged(); ScheduleSave(); } }

    public bool VectorInkOutline { get => _settings.Graphics.VectorInkOutline; set { _settings.Graphics.VectorInkOutline = value; OnPropertyChanged(); RefreshShaderPreview(); ScheduleSave(); } }
    public bool SelectiveBloom { get => _settings.Graphics.SelectiveBloom; set { _settings.Graphics.SelectiveBloom = value; OnPropertyChanged(); RefreshShaderPreview(); ScheduleSave(); } }
    public bool HdParticles { get => _settings.Graphics.HdParticles; set { _settings.Graphics.HdParticles = value; OnPropertyChanged(); ScheduleSave(); } }
    public bool DeDithering { get => _settings.Graphics.DeDithering; set { _settings.Graphics.DeDithering = value; OnPropertyChanged(); RefreshShaderPreview(); ScheduleSave(); } }

    public string TexturePackSummary
    {
        get
        {
            if (!File.Exists(AppPaths.TexturePackManifestPath))
                return "Texture Pack folder is ready at data/texturepack. Export / Refresh or press F3 in-game to extract 32-bit RGBA assets.";
            try
            {
                var manifest = JsonSerializer.Deserialize<TexturePackManifest>(File.ReadAllText(AppPaths.TexturePackManifestPath));
                int total = manifest?.Entries.Count ?? 0;
                int edited = manifest?.Entries.Values.Count(e => string.Equals(e.Status, TextureStatus.Edited, StringComparison.OrdinalIgnoreCase)) ?? 0;
                return $"Texture Pack Ready: {total:N0} unique RGBA assets ({edited:N0} edited) in data/texturepack. F2 hot-reloads in-game.";
            }
            catch
            {
                return "Texture Pack folder ready at data/texturepack (press F2 in-game to reload).";
            }
        }
    }

    public WriteableBitmap? ShaderPreviewImage { get => _shaderPreviewImage; private set => SetField(ref _shaderPreviewImage, value); }
    public string InkStrengthLabel => $"{(int)Math.Round(InkStrength * 100)}%";
    public string SaturationLabel => $"{Saturation:F2}x";
    public string ScanlineLabel => $"{(int)Math.Round(ScanlineIntensity * 100)}%";
    public string PreviewCaption => RemasterGraphics
        ? $"Remaster ON • {(DeDithering ? "De-Dither" : "Raw")} • Ink {InkStrengthLabel} • Sat {SaturationLabel}"
        : $"Remaster OFF (Original colors) • Scanlines {ScanlineLabel}";

    // ---- Audio ----------------------------------------------------------------------------------
    public double MasterVolume { get => _settings.Audio.MasterVolume; set { _settings.Audio.MasterVolume = (float)value; OnPropertyChanged(); ScheduleSave(); } }
    public AudioProfile AudioProfile { get => _settings.Audio.Profile; set { _settings.Audio.Profile = value; OnPropertyChanged(); ScheduleSave(); } }
    public double StereoWidth { get => _settings.Audio.StereoWidth; set { _settings.Audio.StereoWidth = (float)value; OnPropertyChanged(); ScheduleSave(); } }
    public double Reverb { get => _settings.Audio.Reverb; set { _settings.Audio.Reverb = (float)value; OnPropertyChanged(); ScheduleSave(); } }
    public double BassBoost { get => _settings.Audio.BassBoost; set { _settings.Audio.BassBoost = (float)value; OnPropertyChanged(); ScheduleSave(); } }
    public int LatencyMs { get => _settings.Audio.LatencyMs; set { _settings.Audio.LatencyMs = Math.Clamp(value, 20, 200); OnPropertyChanged(); ScheduleSave(); } }

    // ---- Input ----------------------------------------------------------------------------------
    public double GamepadDeadzone
    {
        get => _settings.Input.GamepadDeadzone;
        set
        {
            _settings.Input.GamepadDeadzone = Math.Clamp((float)value, 0.05f, 0.70f);
            OnPropertyChanged();
            OnPropertyChanged(nameof(GamepadDeadzoneLabel));
            ScheduleSave();
        }
    }
    public string GamepadDeadzoneLabel => $"{(int)Math.Round(GamepadDeadzone * 100)}%";
    public bool EnableGenericJoysticks { get => _settings.Input.EnableGenericJoysticks; set { _settings.Input.EnableGenericJoysticks = value; OnPropertyChanged(); ScheduleSave(); } }
    public bool IsListeningForKey => _listeningItem != null;

    // ---- Cheats ---------------------------------------------------------------------------------
    public bool CheatsEnabled { get => _settings.Cheats.Enabled; set { _settings.Cheats.Enabled = value; OnPropertyChanged(); ScheduleSave(); } }
    public bool CheatInvincibility
    {
        get => _settings.Cheats.Invincibility || _settings.Cheats.InfiniteHealth;
        set
        {
            _settings.Cheats.Invincibility = value;
            _settings.Cheats.InfiniteHealth = value;
            OnPropertyChanged();
            ScheduleSave();
        }
    }
    public bool CheatStageSelect { get => _settings.Cheats.StageSelect; set { _settings.Cheats.StageSelect = value; OnPropertyChanged(); ScheduleSave(); } }
    public bool CheatUnlimitedContinues { get => _settings.Cheats.UnlimitedContinues; set { _settings.Cheats.UnlimitedContinues = value; OnPropertyChanged(); ScheduleSave(); } }
    public string CustomParCodes { get => _settings.Cheats.CustomParCodes; set { _settings.Cheats.CustomParCodes = value ?? ""; OnPropertyChanged(); ScheduleSave(); } }

    public static string NormalizeKeyName(string keyName) => keyName switch
    {
        "Return" => "Enter",
        "Back" => "Backspace",
        "LeftShift" => "ShiftLeft",
        "RightShift" => "ShiftRight",
        "LeftCtrl" => "ControlLeft",
        "RightCtrl" => "ControlRight",
        "LeftAlt" => "AltLeft",
        "RightAlt" => "AltRight",
        "D0" => "Number0",
        "D1" => "Number1",
        "D2" => "Number2",
        "D3" => "Number3",
        "D4" => "Number4",
        "D5" => "Number5",
        "D6" => "Number6",
        "D7" => "Number7",
        "D8" => "Number8",
        "D9" => "Number9",
        "NumPad0" => "Keypad0",
        "NumPad1" => "Keypad1",
        "NumPad2" => "Keypad2",
        "NumPad3" => "Keypad3",
        "NumPad4" => "Keypad4",
        "NumPad5" => "Keypad5",
        "NumPad6" => "Keypad6",
        "NumPad7" => "Keypad7",
        "NumPad8" => "Keypad8",
        "NumPad9" => "Keypad9",
        _ => keyName,
    };

    public bool TryCaptureKey(string keyName)
    {
        if (_listeningItem == null) return false;

        if (string.Equals(keyName, "Escape", StringComparison.OrdinalIgnoreCase))
        {
            _listeningItem.IsListening = false;
            _listeningItem = null;
            OnPropertyChanged(nameof(IsListeningForKey));
            return true;
        }

        string normalized = NormalizeKeyName(keyName);
        var cleared = new List<string>();

        foreach (var item in KeyBindings)
        {
            if (ReferenceEquals(item, _listeningItem)) continue;
            if (_settings.Input.Keyboard.TryGetValue(item.ButtonName, out string? existing) &&
                !string.IsNullOrWhiteSpace(existing) &&
                string.Equals(NormalizeKeyName(existing), normalized, StringComparison.OrdinalIgnoreCase))
            {
                _settings.Input.Keyboard[item.ButtonName] = "";
                item.KeyName = "Unbound";
                cleared.Add(item.DisplayName);
            }
        }

        _listeningItem.KeyName = normalized;
        _listeningItem.IsListening = false;
        _settings.Input.Keyboard[_listeningItem.ButtonName] = normalized;
        string targetDisplay = _listeningItem.DisplayName;
        _listeningItem = null;
        OnPropertyChanged(nameof(IsListeningForKey));

        _saveDebounce?.Cancel();
        _settings.Save();

        if (cleared.Count > 0)
            _notify($"{targetDisplay} set to {normalized} (unbound from {string.Join(", ", cleared)}).");
        return true;
    }

    private void BeginListen(KeyBindItem item)
    {
        if (_listeningItem != null) _listeningItem.IsListening = false;
        _listeningItem = item;
        item.IsListening = true;
        OnPropertyChanged(nameof(IsListeningForKey));
    }

    private void RebuildKeyBindings()
    {
        KeyBindings.Clear();
        (string Key, string Label)[] defs =
        {
            ("Up", "Up"), ("Down", "Down"), ("Left", "Left"), ("Right", "Right"),
            ("A", "A Button (Action / Item)"), ("B", "B Button (Punch / Attack)"), ("C", "C Button (Jump)"),
            ("X", "X Button"), ("Y", "Y Button"), ("Z", "Z Button"),
            ("Start", "Start / Pause"), ("Mode", "Mode"),
        };
        foreach (var (k, lbl) in defs)
        {
            string val = _settings.Input.Keyboard.GetValueOrDefault(k, "");
            string displayVal = string.IsNullOrWhiteSpace(val) ? "Unbound" : NormalizeKeyName(val);
            KeyBindings.Add(new KeyBindItem(k, lbl, displayVal, BeginListen));
        }
    }

    private void ResetDefaults()
    {
        _settings = new GameSettings();
        _settings.Save();
        RebuildKeyBindings();
        RefreshShaderPreview();
        OnPropertyChanged(string.Empty);
        _notify("Settings restored to defaults.");
    }

    private void RefreshShaderPreview()
    {
        ShaderPreviewImage = _previewRenderer.Render(
            RemasterGraphics,
            (float)InkStrength,
            (float)Saturation,
            (float)ScanlineIntensity,
            VectorInkOutline,
            SelectiveBloom,
            DeDithering);
        OnPropertyChanged(nameof(PreviewCaption));
        OnPropertyChanged(nameof(TexturePackSummary));
    }

    private void OpenTexturePackFolder()
    {
        try
        {
            TexturePackDumper.EnsureHierarchy(AppPaths.TexturePackDir);
            Process.Start(new ProcessStartInfo(AppPaths.TexturePackDir) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _notify($"Could not open folder: {ex.Message}");
        }
    }

    private async Task ExportTexturePackAsync()
    {
        if (!RomStore.HasValidRom())
        {
            _notify("Internal ROM not found. Provide your ROM first.");
            return;
        }
        try
        {
            int count = await new RecompilerService().RefreshTexturePackAsync(RomStore.Load());
            OnPropertyChanged(nameof(TexturePackSummary));
            _notify($"Texture Pack refreshed: {count:N0} unique RGBA assets in data/texturepack.");
        }
        catch (Exception ex)
        {
            _notify($"Texture Pack refresh failed: {ex.Message}");
        }
    }

    private void ScheduleSave()
    {
        _saveDebounce?.Cancel();
        var cts = new CancellationTokenSource();
        _saveDebounce = cts;
        _ = Task.Delay(250, cts.Token).ContinueWith(t =>
        {
            if (!t.IsCanceled) _settings.Save();
        }, TaskScheduler.Default);
    }
}
