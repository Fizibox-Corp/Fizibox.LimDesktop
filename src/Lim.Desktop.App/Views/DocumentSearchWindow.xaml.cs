using System.ComponentModel;
using System.Windows;
using Lim.Desktop.App.ViewModels;
using Wpf.Ui.Controls;

namespace Lim.Desktop.App.Views;

public partial class DocumentSearchWindow : FluentWindow
{
    public bool AllowClose { get; set; }

    public DocumentSearchWindow(MainViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        Loaded += (_, _) => SearchInputBox.Focus();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                SearchInputBox.Focus();
            }
        };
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
