using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using ComixRecomp.App.Mvvm;
using ComixRecomp.Core.Rom;
using ComixRecomp.Core.SaveStates;
using ComixRecomp.Runtime;

namespace ComixRecomp.App.ViewModels;

public sealed class SaveSlotItem : ObservableObject, IDisposable
{
    public int Slot { get; }
    public string Title => $"Slot {Slot}";
    public bool Exists { get; }
    public string TimestampText { get; }
    public string Label { get; }
    public Bitmap? Thumbnail { get; }
    public bool HasThumbnail => Thumbnail != null;

    public RelayCommand LoadCommand { get; }
    public RelayCommand RequestDeleteCommand { get; }
    public RelayCommand ConfirmDeleteCommand { get; }
    public RelayCommand CancelDeleteCommand { get; }

    private bool _confirmingDelete;
    public bool ConfirmingDelete
    {
        get => _confirmingDelete;
        set => SetField(ref _confirmingDelete, value);
    }

    public SaveSlotItem(SaveStateInfo info, bool canLaunch, Action<int> onLoad, Action<int> onDelete)
    {
        Slot = info.Slot;
        Exists = info.Exists;
        Label = string.IsNullOrWhiteSpace(info.Label) ? (Exists ? $"Frame {info.FrameCount}" : "Empty Slot") : info.Label;
        TimestampText = Exists ? $"{info.Timestamp:yyyy-MM-dd HH:mm} • Frame {info.FrameCount:N0}" : "Press F5 in-game to save";

        if (Exists && File.Exists(info.ScreenshotPath))
        {
            try
            {
                byte[] bytes = File.ReadAllBytes(info.ScreenshotPath);
                Thumbnail = new Bitmap(new MemoryStream(bytes));
            }
            catch { Thumbnail = null; }
        }

        LoadCommand = new RelayCommand(() => onLoad(Slot), () => Exists && canLaunch);
        RequestDeleteCommand = new RelayCommand(() => ConfirmingDelete = true, () => Exists);
        ConfirmDeleteCommand = new RelayCommand(() => onDelete(Slot), () => Exists);
        CancelDeleteCommand = new RelayCommand(() => ConfirmingDelete = false);
    }

    public void Dispose() => Thumbnail?.Dispose();
}

public sealed class SaveStatesViewModel : ViewModelBase
{
    private readonly Func<GameLaunchOptions, Task> _launch;

    public ObservableCollection<SaveSlotItem> Slots { get; } = new();
    public RelayCommand RefreshCommand { get; }

    public SaveStatesViewModel(Func<GameLaunchOptions, Task> launch)
    {
        _launch = launch;
        RefreshCommand = new RelayCommand(Refresh);
    }

    public override void OnNavigatedTo() => Refresh();

    public void Refresh()
    {
        foreach (var old in Slots) old.Dispose();
        Slots.Clear();

        bool canLaunch = RomStore.HasValidRom();
        foreach (var info in SaveStateManager.List())
        {
            Slots.Add(new SaveSlotItem(
                info,
                canLaunch,
                slot => _ = _launch(new GameLaunchOptions { LoadSlot = slot }),
                slot => { SaveStateManager.Delete(slot); Refresh(); }));
        }
    }
}
