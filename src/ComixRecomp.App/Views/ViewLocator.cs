using Avalonia.Controls;
using Avalonia.Controls.Templates;
using ComixRecomp.App.ViewModels;

namespace ComixRecomp.App.Views;

public sealed class ViewLocator : IDataTemplate
{
    public Control? Build(object? param)
    {
        return param switch
        {
            OnboardingViewModel => new OnboardingView(),
            RecompileViewModel => new RecompileView(),
            HomeViewModel => new HomeView(),
            SaveStatesViewModel => new SaveStatesView(),
            SettingsViewModel => new SettingsView(),
            AboutViewModel => new AboutView(),
            _ => new TextBlock { Text = param?.GetType().Name ?? "View not found" },
        };
    }

    public bool Match(object? data) => data is ViewModelBase;
}
