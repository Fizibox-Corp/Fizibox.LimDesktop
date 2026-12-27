using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Lim.Desktop.App.ViewModels;
using Wpf.Ui.Controls;

namespace Lim.Desktop.App.Views;

public partial class MainWindow : FluentWindow
{
    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        viewModel.ChatScrollRequested += () =>
            Dispatcher.BeginInvoke(() => ChatScrollViewer.ScrollToEnd());
    }

    private void Composer_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter && DataContext is MainViewModel vm && vm.SendMessageCommand.CanExecute(null))
        {
            vm.SendMessageCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void QuickMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.ContextMenu is System.Windows.Controls.ContextMenu menu)
        {
            menu.PlacementTarget = fe;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            menu.IsOpen = true;
        }
    }

    private void MenuQuickAssist_Click(object sender, RoutedEventArgs e) =>
        (DataContext as MainViewModel)?.OpenQuickAssistCommand.Execute(null);

    private void MenuCaptureRegion_Click(object sender, RoutedEventArgs e) =>
        (DataContext as MainViewModel)?.CaptureRegionCommand.Execute(null);

    private void MenuRecordRegion_Click(object sender, RoutedEventArgs e) =>
        (DataContext as MainViewModel)?.RecordRegionCommand.Execute(null);

    private void MenuSubtitleOverlay_Click(object sender, RoutedEventArgs e) =>
        (DataContext as MainViewModel)?.ToggleSubtitleOverlayCommand.Execute(null);

    private void MenuTasksWindow_Click(object sender, RoutedEventArgs e) =>
        (DataContext as MainViewModel)?.OpenTasksWindowCommand.Execute(null);

    private void MenuMediaWindow_Click(object sender, RoutedEventArgs e) =>
        (DataContext as MainViewModel)?.OpenMediaWindowCommand.Execute(null);

    private void MenuToggleMascot_Click(object sender, RoutedEventArgs e) =>
        (DataContext as MainViewModel)?.ToggleMascotCommand.Execute(null);

    private void TtsApiKeyPasswordBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
        {
            vm.TtsApiKeyInput = TtsApiKeyPasswordBox.Password;
        }
    }

    private void SaveTtsApiKey_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
        {
            vm.TtsApiKeyInput = TtsApiKeyPasswordBox.Password;
            vm.SaveTtsApiKeyCommandActionCommand.Execute(null);
            TtsApiKeyPasswordBox.Password = string.Empty;
        }
    }
}
