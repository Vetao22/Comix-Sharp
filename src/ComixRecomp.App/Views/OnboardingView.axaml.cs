using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using ComixRecomp.App.ViewModels;

namespace ComixRecomp.App.Views;

public partial class OnboardingView : UserControl
{
    public OnboardingView()
    {
        InitializeComponent();
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        if (e.Data.Contains(DataFormats.Files))
        {
            e.DragEffects = DragDropEffects.Copy;
            if (DataContext is OnboardingViewModel vm) vm.IsDragOver = true;
        }
        else
        {
            e.DragEffects = DragDropEffects.None;
        }
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        if (DataContext is not OnboardingViewModel vm) return;
        vm.IsDragOver = false;
        var file = e.Data.GetFiles()?.FirstOrDefault();
        if (file?.Path.LocalPath is string path)
            vm.TryImportPath(path);
    }

    private async void OnSelectRomClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not OnboardingViewModel vm) return;
        var top = TopLevel.GetTopLevel(this);
        if (top == null) return;

        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Select Comix Zone (USA) ROM",
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("Mega Drive / Genesis ROMs") { Patterns = new[] { "*.md", "*.bin", "*.gen", "*.smd" } },
                FilePickerFileTypes.All,
            },
        });

        var local = files.FirstOrDefault()?.Path.LocalPath;
        if (!string.IsNullOrEmpty(local))
            vm.TryImportPath(local);
    }
}
