using CommunityToolkit.Mvvm.ComponentModel;

namespace EGPOS.Desktop.Presentation.ViewModels;

/// <summary>
/// Shared base for WPF feature ViewModels. Feature-specific state and commands
/// should live in their own ViewModel rather than page code-behind.
/// </summary>
public abstract class ViewModelBase : ObservableObject
{
}
