using Avalonia.Controls;
using Avalonia.Input;
using ComixRecomp.App.ViewModels;

namespace ComixRecomp.App.Views;

public partial class SettingsView : UserControl
{
    public SettingsView()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnKeyDownCapture, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    private void OnKeyDownCapture(object? sender, KeyEventArgs e)
    {
        if (DataContext is SettingsViewModel vm && vm.IsListeningForKey)
        {
            vm.TryCaptureKey(e.Key.ToString());
            e.Handled = true;
        }
    }
}
