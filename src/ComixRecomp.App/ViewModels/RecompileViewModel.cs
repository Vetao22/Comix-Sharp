using System.Collections.ObjectModel;
using ComixRecomp.App.Mvvm;
using ComixRecomp.Recompiler;

namespace ComixRecomp.App.ViewModels;

public sealed class RecompileViewModel : ViewModelBase
{
    private readonly byte[] _rom;
    private readonly Action _onSuccess;
    private readonly Action _onAbortToOnboarding;
    private readonly bool _forceFullRecompile;
    private CancellationTokenSource? _cts;

    private string _stage = "Preparing...";
    private string _detail = "Waiting to start static recompilation.";
    private double _progress;
    private string? _errorMessage;
    private bool _isRunning;

    public RecompileViewModel(byte[] rom, Action onSuccess, Action onAbortToOnboarding, bool forceFullRecompile = false)
    {
        _rom = rom;
        _onSuccess = onSuccess;
        _onAbortToOnboarding = onAbortToOnboarding;
        _forceFullRecompile = forceFullRecompile;
        CancelCommand = new RelayCommand(Cancel, () => IsRunning);
        RetryCommand = new AsyncRelayCommand(StartAsync, () => !IsRunning);
        ChangeRomCommand = new RelayCommand(() => { Cancel(); _onAbortToOnboarding(); });
    }

    public ObservableCollection<string> LogLines { get; } = new();
    public RelayCommand CancelCommand { get; }
    public AsyncRelayCommand RetryCommand { get; }
    public RelayCommand ChangeRomCommand { get; }

    public string Stage { get => _stage; set => SetField(ref _stage, value); }
    public string Detail { get => _detail; set => SetField(ref _detail, value); }
    public double Progress { get => _progress; set { if (SetField(ref _progress, value)) OnPropertyChanged(nameof(PercentText)); } }
    public string PercentText => $"{(int)Math.Round(Progress * 100)}%";
    public string? ErrorMessage { get => _errorMessage; set { if (SetField(ref _errorMessage, value)) OnPropertyChanged(nameof(HasError)); } }
    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    public bool IsRunning
    {
        get => _isRunning;
        private set
        {
            if (SetField(ref _isRunning, value))
            {
                CancelCommand.RaiseCanExecuteChanged();
                RetryCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public async Task StartAsync()
    {
        if (IsRunning) return;
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        ErrorMessage = null;
        LogLines.Clear();
        Progress = 0;
        IsRunning = true;

        string lastStage = "";
        var progress = new Progress<RecompProgress>(p =>
        {
            Stage = p.Stage;
            Detail = p.Detail;
            Progress = p.Fraction;
            if (p.Stage != lastStage)
            {
                lastStage = p.Stage;
                LogLines.Add($"[{DateTime.Now:HH:mm:ss}] {p.Stage}: {p.Detail}");
            }
        });

        try
        {
            var svc = new RecompilerService();
            var result = await svc.RecompileAsync(_rom, progress, _cts.Token, _forceFullRecompile);
            if (result.Success)
            {
                LogLines.Add($"[{DateTime.Now:HH:mm:ss}] Ready! {result.Functions:N0} functions, {result.Blocks:N0} blocks in {result.Elapsed.TotalSeconds:F2}s.");
                await Task.Delay(350);
                _onSuccess();
            }
            else
            {
                ErrorMessage = result.Message;
                LogLines.Add($"[ERROR] {result.Message}");
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            LogLines.Add($"[ERROR] {ex.Message}");
        }
        finally
        {
            IsRunning = false;
        }
    }

    private void Cancel() => _cts?.Cancel();
}
