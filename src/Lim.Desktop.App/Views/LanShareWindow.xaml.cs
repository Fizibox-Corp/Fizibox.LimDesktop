using System.ComponentModel;
using System.Windows;
using Lim.Desktop.App.ViewModels;
using Wpf.Ui.Controls;

namespace Lim.Desktop.App.Views;

public partial class LanShareWindow : FluentWindow
{
    public bool AllowClose { get; set; }

    public LanShareWindow(MainViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
    }

    private void Window_Drop(object sender, System.Windows.DragEventArgs e)
    {
        if (e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop) &&
            e.Data.GetData(System.Windows.DataFormats.FileDrop) is string[] files &&
            DataContext is MainViewModel vm)
        {
            vm.AddLanFilesToSend(files);
        }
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
