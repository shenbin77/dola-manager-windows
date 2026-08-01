using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace DaFangYue;

public partial class WorkerCenterWindow : Window
{
	private readonly MainWindow _mainWindow;
	private readonly DispatcherTimer _refreshTimer;

	public WorkerCenterWindow(MainWindow mainWindow)
	{
		InitializeComponent();
		_mainWindow = mainWindow;
		_refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
		_refreshTimer.Tick += (_, _) => RefreshSnapshot();
		Loaded += (_, _) =>
		{
			RefreshSnapshot();
			_refreshTimer.Start();
		};
		Closed += (_, _) => _refreshTimer.Stop();
	}

	private void RefreshSnapshot()
	{
		var scheduler = _mainWindow.GetTaskScheduler();
		if (scheduler == null) return;
		var snapshot = scheduler.GetWorkerRuntimeSnapshot(
			_mainWindow.IsLoginOperationActive,
			_mainWindow.LoginOperationQueueLength);

		VideoCapacityTextBlock.Text = $"{snapshot.RunningCount} / {snapshot.EffectiveCapacity}";
		PendingCountTextBlock.Text = snapshot.PendingCount.ToString();
		LeaseCountTextBlock.Text = $"{snapshot.EligibleAccountCount} / {snapshot.LeasedAccountCount}";
		LoginSummaryTextBlock.Text = snapshot.LoginLane.Active ? "维护中" : "空闲";
		TaskTotalsTextBlock.Text = snapshot.AwaitingReconciliationCount > 0
			? $"完成 {snapshot.CompletedCount} · 失败 {snapshot.FailedCount} · 待对账 {snapshot.AwaitingReconciliationCount}"
			: $"完成 {snapshot.CompletedCount} · 失败 {snapshot.FailedCount}";
		RuntimeModeTextBlock.Text = snapshot.EffectiveCapacity < snapshot.ConfiguredCapacity
			? $"保护模式 · 设置 {snapshot.ConfiguredCapacity} · 生效 {snapshot.EffectiveCapacity}"
			: $"正常模式 · 设置 {snapshot.ConfiguredCapacity} · 生效 {snapshot.EffectiveCapacity}";
		UpdatedAtTextBlock.Text = $"更新 {DateTime.Now:HH:mm:ss}";
		RenderConcurrencyButtons(snapshot.ConfiguredCapacity);

		RiskBanner.Visibility = Visibility.Collapsed;
		RiskTextBlock.Text = "";

		RenderWorkerRows(snapshot);
		RenderLoginLane(snapshot.LoginLane);
	}

	private void RenderConcurrencyButtons(int configuredCapacity)
	{
		foreach (var button in ConcurrencyButtonsPanel.Children.OfType<Button>())
		{
			var selected = button.Tag is string value
				&& int.TryParse(value, out var concurrency)
				&& concurrency == configuredCapacity;
			SetConcurrencyButtonState(button, selected);
		}
	}

	private static void SetConcurrencyButtonState(Button button, bool selected)
	{
		button.Background = Brush(selected ? "#7C3AED" : "#FFFFFF");
		button.Foreground = Brush(selected ? "#FFFFFF" : "#374151");
		button.BorderBrush = Brush(selected ? "#7C3AED" : "#D1D5DB");
		button.BorderThickness = new Thickness(1);
	}

	private void RenderWorkerRows(WorkerRuntimeSnapshot snapshot)
	{
		WorkerRowsPanel.Children.Clear();
		var accounts = _mainWindow.GetAccountsList();
		foreach (var slot in snapshot.VideoSlots)
		{
			if (slot.State == "disabled") continue;
			var (label, color, background, border) = slot.State switch
			{
				"running" => ("运行中", "#047857", "#ECFDF5", "#A7F3D0"),
				_ => ("空闲", "#4B5563", "#F9FAFB", "#D1D5DB")
			};
			var row = new Border
			{
				Background = Brush(background),
				BorderBrush = Brush(border),
				BorderThickness = new Thickness(1),
				CornerRadius = new CornerRadius(6),
				Padding = new Thickness(14, 11, 14, 11),
				Margin = new Thickness(0, 0, 0, 8),
				MinHeight = 70
			};
			var grid = new Grid();
			grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
			grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
			grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });

			var title = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
			title.Children.Add(new TextBlock { Text = $"视频槽 {slot.Slot}", FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Brush("#111827") });
			title.Children.Add(new TextBlock { Text = label, FontSize = 11, Foreground = Brush(color), Margin = new Thickness(0, 4, 0, 0) });
			grid.Children.Add(title);

			var task = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
			if (slot.State == "running")
			{
				var episodeShot = string.Join(" · ", new[] { slot.Episode, string.IsNullOrWhiteSpace(slot.ShotId) ? "" : $"镜头 {slot.ShotId}" }.Where(value => !string.IsNullOrWhiteSpace(value)));
				task.Children.Add(new TextBlock { Text = string.IsNullOrWhiteSpace(episodeShot) ? slot.TaskId : episodeShot, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Brush("#111827"), TextTrimming = TextTrimming.CharacterEllipsis });
				task.Children.Add(new TextBlock { Text = $"任务 {slot.TaskId} · Attempt {slot.Attempt}", FontSize = 10, Foreground = Brush("#6B7280"), Margin = new Thickness(0, 4, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });
			}
			else
			{
				task.Children.Add(new TextBlock { Text = "等待调度器分配视频任务", FontSize = 11, Foreground = Brush("#6B7280"), TextTrimming = TextTrimming.CharacterEllipsis });
			}
			Grid.SetColumn(task, 1);
			grid.Children.Add(task);

			var accountName = accounts.FirstOrDefault(account => account.Id == slot.AccountId)?.Name ?? slot.AccountId;
			var account = new TextBlock
			{
				Text = slot.State == "running" ? (string.IsNullOrWhiteSpace(accountName) ? "账号分配中" : accountName) : "--",
				FontSize = 11,
				Foreground = Brush("#4B5563"),
				VerticalAlignment = VerticalAlignment.Center,
				HorizontalAlignment = HorizontalAlignment.Right,
				TextTrimming = TextTrimming.CharacterEllipsis,
				MaxWidth = 180
			};
			Grid.SetColumn(account, 2);
			grid.Children.Add(account);
			row.Child = grid;
			WorkerRowsPanel.Children.Add(row);
		}
	}

	private void RenderLoginLane(LoginWorkerLaneSnapshot lane)
	{
		if (lane.Active)
		{
			LoginLaneBadge.Background = Brush("#FFFBEB");
			LoginLaneBadge.BorderBrush = Brush("#FCD34D");
			LoginLaneBadgeTextBlock.Foreground = Brush("#92400E");
			LoginLaneBadgeTextBlock.Text = "维护中";
			LoginLaneDetailTextBlock.Text = lane.QueueLength > 0
				? $"正在登录一个新 Profile，另有 {lane.QueueLength} 个等待；视频并发继续运行"
				: "正在登录一个新 Profile；视频并发继续运行";
			return;
		}

		LoginLaneBadge.Background = Brush("#ECFDF5");
		LoginLaneBadge.BorderBrush = Brush("#A7F3D0");
		LoginLaneBadgeTextBlock.Foreground = Brush("#047857");
		LoginLaneBadgeTextBlock.Text = "空闲";
		LoginLaneDetailTextBlock.Text = lane.QueueLength > 0
			? $"有 {lane.QueueLength} 个登录请求等待进入维护槽"
			: "空闲，可接收新 Profile 登录";
	}

	private static Brush Brush(string color)
	{
		var brush = (Brush)new BrushConverter().ConvertFromString(color)!;
		brush.Freeze();
		return brush;
	}

	private void RefreshButton_Click(object sender, RoutedEventArgs e) => RefreshSnapshot();
	private void ConcurrencyButton_Click(object sender, RoutedEventArgs e)
	{
		if (sender is not Button { Tag: string value } || !int.TryParse(value, out var requested)) return;
		_mainWindow.GetTaskScheduler()?.SetRequestedConcurrency(requested);
		RefreshSnapshot();
	}

	private void ApplyQualifiedConcurrencyButton_Click(object sender, RoutedEventArgs e)
	{
		var scheduler = _mainWindow.GetTaskScheduler();
		if (scheduler == null) return;
		var snapshot = scheduler.GetWorkerRuntimeSnapshot(
			_mainWindow.IsLoginOperationActive,
			_mainWindow.LoginOperationQueueLength);
		var evidence = $"WorkerCenter manual qualification {DateTime.Now:yyyy-MM-dd HH:mm:ss}; eligible={snapshot.EligibleAccountCount}; running={snapshot.RunningCount}; awaiting={snapshot.AwaitingReconciliationCount}";
		scheduler.QualifyConcurrency(snapshot.ConfiguredCapacity, evidence);
		RefreshSnapshot();
	}

	private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
