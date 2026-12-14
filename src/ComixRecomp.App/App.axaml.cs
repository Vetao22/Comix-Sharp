using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using ComixRecomp.App.ViewModels;
using ComixRecomp.App.Views;

namespace ComixRecomp.App;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var vm = new ShellViewModel();
            var win = new MainWindow { DataContext = vm, WindowState = WindowState.Maximized };
            vm.RequestMinimize += () => win.WindowState = WindowState.Minimized;
            vm.RequestRestore += () =>
            {
                win.WindowState = WindowState.Maximized;
                win.Activate();
            };
            desktop.MainWindow = win;
        }
        base.OnFrameworkInitializationCompleted();
    }
}
