using ComixRecomp.Core.Rom;

namespace ComixRecomp.App.ViewModels;

public sealed class OnboardingViewModel : ViewModelBase
{
    private readonly Action<byte[]> _onRomImported;
    private string? _errorMessage;
    private string _statusText = "Drag and drop the Comix Zone (USA) ROM here or click to browse.";
    private bool _isDragOver;

    public OnboardingViewModel(Action<byte[]> onRomImported, string? initialNotice = null)
    {
        _onRomImported = onRomImported;
        if (!string.IsNullOrWhiteSpace(initialNotice))
            ErrorMessage = initialNotice;
    }

    public string? ErrorMessage
    {
        get => _errorMessage;
        set { if (SetField(ref _errorMessage, value)) OnPropertyChanged(nameof(HasError)); }
    }

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    public string StatusText
    {
        get => _statusText;
        set => SetField(ref _statusText, value);
    }

    public bool IsDragOver
    {
        get => _isDragOver;
        set => SetField(ref _isDragOver, value);
    }

    public void TryImportPath(string path)
    {
        ErrorMessage = null;
        StatusText = "Validating ROM...";
        var res = RomStore.Import(path);
        if (!res.IsOk)
        {
            ErrorMessage = res.Message + (string.IsNullOrEmpty(res.Sha1) ? "" : $"\nDetected SHA-1: {res.Sha1}");
            StatusText = "Drag and drop the Comix Zone (USA) ROM here or click to browse.";
            return;
        }

        byte[] rom = RomStore.Load();
        StatusText = $"ROM verified: {res.Title}";
        _onRomImported(rom);
    }
}
