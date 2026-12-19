using System.Text.Json;
using ComixRecomp.App.Mvvm;
using ComixRecomp.Core;
using ComixRecomp.Core.Config;
using ComixRecomp.Core.Rom;
using ComixRecomp.Core.SaveStates;
using ComixRecomp.Runtime;

namespace ComixRecomp.App.ViewModels;

public sealed class HomeViewModel : ViewModelBase
{
    private readonly Func<GameLaunchOptions, Task> _launch;
    private readonly Action _goSettings;
    private readonly Action _goSaveStates;
    private readonly Action _processTextures;

    private string _romStatus = "ROM verified";
    private string _buildInfo = "Cached native build";
    private string _statsSummary = "";
    private string _enhancementsSummary = "";
    private SaveStateInfo? _latestSave;
    private bool _canPlay;
    private bool _isTexturePackPending;

    public HomeViewModel(Func<GameLaunchOptions, Task> launch, Action goSettings, Action goSaveStates, Action processTextures)
    {
        _launch = launch;
        _goSettings = goSettings;
        _goSaveStates = goSaveStates;
        _processTextures = processTextures;

        PlayCommand = new AsyncRelayCommand(() => _launch(new GameLaunchOptions()), () => CanPlay);
        ContinueCommand = new AsyncRelayCommand(
            () => _launch(new GameLaunchOptions { LoadSlot = _latestSave?.Slot ?? -1 }),
            () => CanContinue);
        OpenSettingsCommand = new RelayCommand(_goSettings);
        OpenSavesCommand = new RelayCommand(_goSaveStates);
        ProcessTexturesCommand = new RelayCommand(_processTextures, () => IsTexturePackPending);
    }

    public AsyncRelayCommand PlayCommand { get; }
    public AsyncRelayCommand ContinueCommand { get; }
    public RelayCommand OpenSettingsCommand { get; }
    public RelayCommand OpenSavesCommand { get; }
    public RelayCommand ProcessTexturesCommand { get; }

    public string RomStatus { get => _romStatus; private set => SetField(ref _romStatus, value); }
    public string BuildInfo { get => _buildInfo; private set => SetField(ref _buildInfo, value); }
    public string StatsSummary { get => _statsSummary; private set => SetField(ref _statsSummary, value); }
    public string EnhancementsSummary { get => _enhancementsSummary; private set => SetField(ref _enhancementsSummary, value); }
    public bool HasLatestSave => _latestSave != null;
    public bool CanPlay { get => _canPlay; private set => SetField(ref _canPlay, value); }
    public bool CanContinue => CanPlay && HasLatestSave;
    public bool IsTexturePackPending { get => _isTexturePackPending; private set => SetField(ref _isTexturePackPending, value); }
    public string ContinueLabel => _latestSave != null ? $"CONTINUE (Slot {_latestSave.Slot})" : "CONTINUE";

    public override void OnNavigatedTo() => Refresh();

    public void Refresh()
    {
        var rom = RomStore.CheckInternal();
        RomStatus = rom.IsOk ? $"{rom.Title} • {rom.Serial}" : "ROM not found";

        _latestSave = SaveStateManager.List()
            .Where(s => s.Exists)
            .OrderByDescending(s => s.Timestamp)
            .FirstOrDefault();

        var cfg = GameSettings.Load();
        CanPlay = rom.IsOk;
        IsTexturePackPending = false;

        OnPropertyChanged(nameof(HasLatestSave));
        OnPropertyChanged(nameof(CanContinue));
        OnPropertyChanged(nameof(ContinueLabel));
        PlayCommand.RaiseCanExecuteChanged();
        ContinueCommand.RaiseCanExecuteChanged();
        ProcessTexturesCommand.RaiseCanExecuteChanged();

        int baseW = cfg.Graphics.Aspect switch
        {
            AspectMode.Widescreen16x9 => 400,
            AspectMode.Widescreen16x10 => 360,
            AspectMode.Ultrawide21x9 => 523,
            AspectMode.SuperUltrawide32x9 => 796,
            _ => 320,
        };
        string res = $"{baseW * cfg.Graphics.RenderScale}x{224 * cfg.Graphics.RenderScale}";
        string targetFps = cfg.Graphics.FrameRateCap > 0 ? $"{cfg.Graphics.FrameRateCap} FPS" : "Unlimited FPS";
        string fps = cfg.Graphics.HighFrameRate ? $"{targetFps} (Interpolated)" : targetFps;
        string aud = cfg.Audio.Profile == AudioProfile.Remastered ? "Remastered Audio" : "Original Audio";
        string cheats = cfg.Cheats.Enabled ? " • Cheats ON" : "";
        EnhancementsSummary = $"{res} ({cfg.Graphics.Aspect}) • {cfg.Graphics.Filter} + {cfg.Graphics.AntiAliasing} • {fps} • {aud}{cheats}";

        if (File.Exists(AppPaths.RecompManifestPath))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(AppPaths.RecompManifestPath));
                var root = doc.RootElement;
                int funcs = root.TryGetProperty("functions", out var fp) ? fp.GetInt32() : 0;
                int blocks = root.TryGetProperty("blocks", out var bp) ? bp.GetInt32() : 0;
                int insns = root.TryGetProperty("instructions", out var ip) ? ip.GetInt32() : 0;
                long ms = root.TryGetProperty("elapsedMs", out var mp) ? mp.GetInt64() : 0;
                BuildInfo = $"Compiled ({ms / 1000.0:F1}s)";
                StatsSummary = $"{funcs:N0} functions • {blocks:N0} blocks • {insns:N0} 68k instructions";
            }
            catch
            {
                BuildInfo = "Cache ready";
                StatsSummary = "";
            }
        }
    }
}
