using System.ComponentModel;
using Lim.Desktop.App.ViewModels;
using Wpf.Ui.Controls;

namespace Lim.Desktop.App.Views;

public partial class TasksCalendarWindow : FluentWindow
{
    public bool AllowClose { get; set; }

    public TasksCalendarWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!AllowClose)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        base.OnClosing(e);
    }
}
