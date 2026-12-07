using Avalonia.Controls;

namespace Navifox.App.Views;

public partial class OptionsWindow : Window
{
    public OptionsWindow()
    {
        InitializeComponent();
        Opened += (_, _) =>
        {
            if (DataContext is ViewModels.OptionsViewModel { FocusAssistant: true })
                Avalonia.Threading.Dispatcher.UIThread.Post(() => AssistantSection.BringIntoView(), Avalonia.Threading.DispatcherPriority.Loaded);
        };
    }
}
