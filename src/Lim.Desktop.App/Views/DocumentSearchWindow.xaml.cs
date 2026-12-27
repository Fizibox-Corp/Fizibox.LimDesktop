using System.ComponentModel;
using System.Windows;
using Lim.Desktop.App.ViewModels;
using Wpf.Ui.Controls;

namespace Lim.Desktop.App.Views;

public partial class DocumentSearchWindow : FluentWindow
{
    public DocumentSearchWindow(MainViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        Loaded += (_, _) => SearchInputBox.Focus();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // Keep the window reusable so reopening from Mascot is instant
        if (!System.Windows.Application.Current.ShutdownMode.Equals(ShutdownMode.OnExplicitShutdown))
        {
            e.Cancel = true;
            Hide();
            return;
        }
        base.OnClosing(e);
    }
}
