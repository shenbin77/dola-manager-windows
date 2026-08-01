using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace DaFangYue;

/// <summary>
/// 悬浮小窗 - 最小化时显示
/// </summary>
public partial class MiniWindow : Window
{
    private MainWindow? _mainWindow;
    private DispatcherTimer? _updateTimer;

    public MiniWindow()
    {
        InitializeComponent();
        Loaded += MiniWindow_Loaded;
        Closing += MiniWindow_Closing;
    }

    private void MiniWindow_Loaded(object sender, RoutedEventArgs e)
    {
        // 定位到右下角
        PositionToBottomRight();

        // 启动定时更新
        _updateTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _updateTimer.Tick += UpdateTimer_Tick;
        _updateTimer.Start();

        UpdateDisplay();
    }

    private void MiniWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        _updateTimer?.Stop();
    }

    /// <summary>
    /// 设置主窗口引用
    /// </summary>
    public void SetMainWindow(MainWindow mainWindow)
    {
        _mainWindow = mainWindow;
        UpdateDisplay();
    }

    /// <summary>
    /// 定位到屏幕右下角
    /// </summary>
    private void PositionToBottomRight()
    {
        var screen = SystemParameters.WorkArea;
        Left = screen.Right - Width - 20;
        Top = screen.Bottom - Height - 20;
    }

    /// <summary>
    /// 定时更新显示
    /// </summary>
    private void UpdateTimer_Tick(object? sender, EventArgs e)
    {
        UpdateDisplay();
    }

    /// <summary>
    /// 更新显示内容
    /// </summary>
    public void UpdateDisplay()
    {
        if (_mainWindow == null) return;

        try
        {
            // DispatcherTimer.Tick 已在 UI 线程触发，无需额外 Invoke
            var accounts = _mainWindow.GetAccountsList();
            var currentId = _mainWindow.GetCurrentAccountId();
            var mediaItems = _mainWindow.GetMediaItems();

            // 更新账号信息
            if (accounts.Count > 0)
            {
                var current = accounts.Find(a => a.Id == currentId) ?? accounts[0];
                AccountText.Text = current.Name.Length > 8 
                    ? current.Name[..8] + "..." 
                    : current.Name;

                // 状态指示器
                StatusIndicator.Fill = current.LoginState == AccountLoginState.LoggedIn
                    ? Brushes.Green
                    : Brushes.Gray;

                // 额度信息
                var quota = current.Type == AccountType.Doubao
                    ? current.DoubaoRemainingQuota
                    : current.DolaRemainingQuota;
                QuotaText.Text = quota == -1 ? "未检测" : $"{quota}";
                QuotaText.Foreground = quota == 0 ? Brushes.Red : Brushes.Green;
            }
            else
            {
                AccountText.Text = "无账号";
                StatusIndicator.Fill = Brushes.Gray;
                QuotaText.Text = "--";
            }

            // 任务信息
            var scheduler = _mainWindow.GetTaskScheduler();
            if (scheduler != null)
            {
                var pending = scheduler.GetPendingCount();
                var running = scheduler.GetRunningCount();
                TaskText.Text = $"{running}进行中/{pending}待处理";
            }
        }
        catch (Exception ex)
        {
            App.LogException("MiniWindow.Update", ex);
        }
    }

    /// <summary>
    /// 拖动窗口
    /// </summary>
    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            // 双击还原
            RestoreMainWindow();
        }
        else
        {
            DragMove();
        }
    }

    /// <summary>
    /// 关闭按钮
    /// </summary>
    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Hide();
    }

    /// <summary>
    /// 还原主窗口
    /// </summary>
    private void RestoreButton_Click(object sender, RoutedEventArgs e)
    {
        RestoreMainWindow();
    }

    /// <summary>
    /// 隐藏小窗
    /// </summary>
    private void HideButton_Click(object sender, RoutedEventArgs e)
    {
        Hide();
    }

    /// <summary>
    /// 还原主窗口
    /// </summary>
    private void RestoreMainWindow()
    {
        if (_mainWindow != null)
        {
            _mainWindow.ShowMainWindow();
            Hide();
        }
    }
}
