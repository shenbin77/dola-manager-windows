using System.Collections.Generic;
using System.Windows;

namespace DaFangYue;

public partial class DebugWindow : Window
{
    private readonly MainWindow _mainWindow;

    public DebugWindow(MainWindow mainWindow)
    {
        InitializeComponent();
        _mainWindow = mainWindow;
        RefreshData();
    }

    private void RefreshData()
    {
        var accounts = _mainWindow.GetAccountsList();
        DebugDataGrid.ItemsSource = accounts;
    }

    private void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        RefreshData();
    }
}
