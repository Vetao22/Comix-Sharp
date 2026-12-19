using ComixRecomp.App.Mvvm;
using ComixRecomp.App.Services;
using ComixRecomp.Core;
using ComixRecomp.Core.Rom;
using ComixRecomp.Recompiler;
using ComixRecomp.Runtime;

namespace ComixRecomp.App.ViewModels;

public enum NavTab { Home, SaveStates, Settings, About }

public sealed class ShellViewModel : ViewModelBase
{
    private readonly GameLauncherService _launcher = new();
    private ViewModelBase _currentRoot = null!;
    private ViewModelBase _currentPage = null!;
    private NavTab _activeTab = NavTab.Home;
    private bool _isShellVisible;
    private string? _toastMessage;

    public event Action? RequestMinimize;
    public event Action? RequestRestore;

    public ShellViewModel()
    {
        HomeVm = new HomeViewModel(LaunchGameAsync, () => SelectTab(NavTab.Settings), () => SelectTab(NavTab.SaveStates), ProcessPendingTextures);
        SaveStatesVm = new SaveStatesViewModel(LaunchGameAsync);
        SettingsVm = new SettingsViewModel(ForceRecompile, ChangeRom, ShowToast);
        AboutVm = new AboutViewModel();

        NavHomeCommand = new RelayCommand(() => SelectTab(NavTab.Home));
        NavSaveStatesCommand = new RelayCommand(() => SelectTab(NavTab.SaveStates));
        NavSettingsCommand = new RelayCommand(() => SelectTab(NavTab.Settings));
        NavAboutCommand = new RelayCommand(() => SelectTab(NavTab.About));

        InitializeStartup();
    }

    public HomeViewModel HomeVm { get; }
    public SaveStatesViewModel SaveStatesVm { get; }
    public SettingsViewModel SettingsVm { get; }
    public AboutViewModel AboutVm { get; }

    public RelayCommand NavHomeCommand { get; }
    public RelayCommand NavSaveStatesCommand { get; }
    public RelayCommand NavSettingsCommand { get; }
    public RelayCommand NavAboutCommand { get; }

    public ViewModelBase CurrentRoot { get => _currentRoot; private set => SetField(ref _currentRoot, value); }
    public ViewModelBase CurrentPage { get => _currentPage; private set => SetField(ref _currentPage, value); }
    public bool IsShellVisible { get => _isShellVisible; private set => SetField(ref _isShellVisible, value); }
    public NavTab ActiveTab
    {
        get => _activeTab;
        private set
        {
            if (SetField(ref _activeTab, value))
            {
                OnPropertyChanged(nameof(IsHomeActive));
                OnPropertyChanged(nameof(IsSavesActive));
                OnPropertyChanged(nameof(IsSettingsActive));
                OnPropertyChanged(nameof(IsAboutActive));
            }
        }
    }

    public bool IsHomeActive => ActiveTab == NavTab.Home;
    public bool IsSavesActive => ActiveTab == NavTab.SaveStates;
    public bool IsSettingsActive => ActiveTab == NavTab.Settings;
    public bool IsAboutActive => ActiveTab == NavTab.About;

    public string? ToastMessage
    {
        get => _toastMessage;
        private set { if (SetField(ref _toastMessage, value)) OnPropertyChanged(nameof(HasToast)); }
    }
    public bool HasToast => !string.IsNullOrEmpty(ToastMessage);

    public void InitializeStartup()
    {
        AppPaths.EnsureAll();
        var check = RomStore.CheckInternal();
        if (!check.IsOk)
        {
            string? notice = File.Exists(AppPaths.RomPath)
                ? $"Internal ROM failed verification: {check.Message}"
                : null;
            ShowOnboarding(notice);
            return;
        }

        byte[] rom = RomStore.Load();
        if (!RecompilerService.IsUpToDate(rom))
        {
            ShowRecompile(rom);
            return;
        }

        ShowMainShell();
    }

    private void ShowOnboarding(string? notice = null)
    {
        IsShellVisible = false;
        CurrentRoot = new OnboardingViewModel(rom =>
        {
            if (!RecompilerService.IsUpToDate(rom)) ShowRecompile(rom);
            else ShowMainShell();
        }, notice);
    }

    private void ShowRecompile(byte[] rom, bool forceFullRecompile = false)
    {
        IsShellVisible = false;
        var vm = new RecompileViewModel(rom, ShowMainShell, () => ShowOnboarding(), forceFullRecompile);
        CurrentRoot = vm;
        _ = vm.StartAsync();
    }

    private void ShowMainShell()
    {
        IsShellVisible = true;
        CurrentRoot = this;
        SelectTab(NavTab.Home);
    }

    public void SelectTab(NavTab tab)
    {
        ActiveTab = tab;
        ViewModelBase next = tab switch
        {
            NavTab.SaveStates => SaveStatesVm,
            NavTab.Settings => SettingsVm,
            NavTab.About => AboutVm,
            _ => HomeVm,
        };
        CurrentPage = next;
        next.OnNavigatedTo();
    }

    private void ForceRecompile()
    {
        if (!RomStore.HasValidRom())
        {
            ShowOnboarding("Internal ROM not found. Please provide your ROM again.");
            return;
        }
        ShowRecompile(RomStore.Load(), forceFullRecompile: true);
    }

    private void ProcessPendingTextures()
    {
        if (!RomStore.HasValidRom())
        {
            ShowOnboarding("Internal ROM not found. Please provide your ROM again.");
            return;
        }
        ShowRecompile(RomStore.Load(), forceFullRecompile: false);
    }

    private void ChangeRom() => ShowOnboarding("Select a new Comix Zone (USA) ROM file.");

    private async Task LaunchGameAsync(GameLaunchOptions opts)
    {
        if (!RomStore.HasValidRom())
        {
            ShowOnboarding("The ROM was not found in the internal folder. Please provide it again.");
            return;
        }

        byte[] rom = RomStore.Load();
        if (!RecompilerService.IsUpToDate(rom))
        {
            ShowRecompile(rom, forceFullRecompile: false);
            return;
        }

        try
        {
            RequestMinimize?.Invoke();
            int code = await _launcher.LaunchAsync(opts);
            RequestRestore?.Invoke();
            HomeVm.Refresh();
            SaveStatesVm.Refresh();
            if (code != 0)
                ShowToast($"Game exited with code {code}.");
        }
        catch (Exception ex)
        {
            RequestRestore?.Invoke();
            ShowToast($"Failed to launch game: {ex.Message}");
        }
    }

    public void ShowToast(string message)
    {
        ToastMessage = message;
        var scheduler = SynchronizationContext.Current != null
            ? TaskScheduler.FromCurrentSynchronizationContext()
            : TaskScheduler.Default;
        _ = Task.Delay(3500).ContinueWith(_ =>
        {
            if (ToastMessage == message) ToastMessage = null;
        }, scheduler);
    }
}
