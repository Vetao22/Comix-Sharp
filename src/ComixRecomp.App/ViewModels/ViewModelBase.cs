using ComixRecomp.App.Mvvm;

namespace ComixRecomp.App.ViewModels;

public abstract class ViewModelBase : ObservableObject
{
    public virtual void OnNavigatedTo() { }
}
