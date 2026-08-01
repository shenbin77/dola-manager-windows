using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using Microsoft.Win32;
using Microsoft.VisualBasic.FileIO;
using Forms = System.Windows.Forms;

namespace DaFangYue;

public sealed class MaterialLibraryWindow : Window
{
	private readonly MainWindow _owner;
	private readonly MaterialLibraryScanner _scanner = new();
	private readonly ObservableCollection<MaterialLibraryItem> _visibleItems = new();
	private List<MaterialLibraryItem> _allItems = new();
	private List<MaterialLibraryItem> _filteredItems = new();
	private readonly HashSet<string> _selectedKeys = new(StringComparer.OrdinalIgnoreCase);
	private string _activeMaterialPage = "video";
	private readonly ListBox _cards = new();
	private readonly TextBox _searchBox = new();
	private readonly ComboBox _novelFilter = new();
	private readonly ComboBox _episodeFilter = new();
	private readonly ComboBox _statusFilter = new();
	private readonly TextBlock _summaryText = new();
	private readonly TextBlock _detailText = new();
	private readonly Button _videoPageButton;
	private readonly Button _imagePageButton;
	private readonly Button _downloadButton;
	private readonly Button _deleteButton;
	private int _thumbnailWarmupVersion;
	private bool _updatingFilters;

	public MaterialLibraryWindow(MainWindow owner)
	{
		_owner = owner;
		Owner = owner;
		Title = "素材库";
		Width = 1180;
		Height = 760;
		MinWidth = 980;
		MinHeight = 620;
		WindowStartupLocation = WindowStartupLocation.CenterOwner;
		Background = Brushes.White;
		Closed += (_, _) => _thumbnailWarmupVersion++;

		_downloadButton = CreateActionButton("下载", () => _ = DownloadSelectedAsync());
		_deleteButton = CreateActionButton("删除文件", DeleteSelected, danger: true);
		_videoPageButton = CreatePageButton("视频素材", () => SwitchMaterialPage("video"));
		_imagePageButton = CreatePageButton("图片素材", () => SwitchMaterialPage("image"));

		Content = BuildLayout();
		LoadItems();
	}

	private UIElement BuildLayout()
	{
		var root = new Grid();
		root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
		root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
		root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
		root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

		var toolbar = new DockPanel { LastChildFill = true, Margin = new Thickness(14, 12, 14, 10) };
		var title = new StackPanel { Orientation = Orientation.Vertical, Margin = new Thickness(0, 0, 12, 0) };
		title.Children.Add(new TextBlock
		{
			Text = "素材库",
			FontSize = 20,
			FontWeight = FontWeights.SemiBold,
			Foreground = BrushFrom("#111827")
		});
		title.Children.Add(new TextBlock
		{
			Text = "按小说、集数、镜头、尝试次数追踪并发生成结果",
			FontSize = 12,
			Foreground = BrushFrom("#6B7280"),
			Margin = new Thickness(0, 3, 0, 0)
		});
		DockPanel.SetDock(title, Dock.Left);
		toolbar.Children.Add(title);

		var controls = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
		_searchBox.Width = 220;
		_searchBox.Height = 32;
		_searchBox.Margin = new Thickness(0, 0, 8, 0);
		_searchBox.VerticalContentAlignment = VerticalAlignment.Center;
		_searchBox.Padding = new Thickness(10, 0, 10, 0);
		_searchBox.ToolTip = "搜索小说、集数、镜头、文件名、账号";
		_searchBox.TextChanged += (_, _) => ApplyFilters(resetPage: true);
		controls.Children.Add(CreateInlineLabel("搜索"));
		controls.Children.Add(_searchBox);

		ConfigureFilter(_novelFilter, 145);
		ConfigureFilter(_episodeFilter, 110);
		ConfigureFilter(_statusFilter, 120);
		controls.Children.Add(CreateInlineLabel("小说"));
		controls.Children.Add(_novelFilter);
		controls.Children.Add(CreateInlineLabel("集数"));
		controls.Children.Add(_episodeFilter);
		controls.Children.Add(CreateInlineLabel("状态"));
		controls.Children.Add(_statusFilter);
		controls.Children.Add(CreateActionButton("刷新", LoadItems));
		controls.Children.Add(CreateActionButton("打开输出目录", OpenOutputDirectory));
		toolbar.Children.Add(controls);
		Grid.SetRow(toolbar, 0);
		root.Children.Add(toolbar);

		var pageTabs = new StackPanel
		{
			Orientation = Orientation.Horizontal,
			Margin = new Thickness(14, 0, 14, 10)
		};
		pageTabs.Children.Add(_videoPageButton);
		pageTabs.Children.Add(_imagePageButton);
		Grid.SetRow(pageTabs, 1);
		root.Children.Add(pageTabs);

		_cards.BorderThickness = new Thickness(0);
		_cards.Background = BrushFrom("#F8FAFC");
		_cards.Margin = new Thickness(14, 0, 14, 0);
		_cards.Padding = new Thickness(10);
		_cards.SelectionMode = SelectionMode.Multiple;
		_cards.ItemsSource = _visibleItems;
		_cards.SelectionChanged += (_, _) => UpdateSelectionState();
		_cards.PreviewMouseLeftButtonUp += Cards_PreviewMouseLeftButtonUp;
		_cards.MouseDoubleClick += Cards_MouseDoubleClick;
		_cards.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
		_cards.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Auto);
		_cards.ItemsPanel = BuildCardsPanel();
		_cards.ItemContainerStyle = BuildCardContainerStyle();
		_cards.ItemTemplate = BuildCardTemplate();
		Grid.SetRow(_cards, 2);
		root.Children.Add(_cards);

		var footer = new Grid { Margin = new Thickness(14, 10, 14, 14) };
		footer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
		footer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
		footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
		footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

		_summaryText.FontSize = 12;
		_summaryText.Foreground = BrushFrom("#4B5563");
		Grid.SetRow(_summaryText, 0);
		Grid.SetColumn(_summaryText, 0);
		footer.Children.Add(_summaryText);

		var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, MaxWidth = 760 };
		_downloadButton.Margin = new Thickness(6, 0, 0, 6);
		_deleteButton.Margin = new Thickness(6, 0, 0, 6);
		actions.Children.Add(_downloadButton);
		actions.Children.Add(_deleteButton);
		Grid.SetRow(actions, 0);
		Grid.SetColumn(actions, 1);
		footer.Children.Add(actions);

		_detailText.FontSize = 12;
		_detailText.Foreground = BrushFrom("#6B7280");
		_detailText.TextWrapping = TextWrapping.NoWrap;
		_detailText.TextTrimming = TextTrimming.CharacterEllipsis;
		_detailText.MaxHeight = 20;
		_detailText.Margin = new Thickness(0, 8, 0, 0);
		Grid.SetRow(_detailText, 1);
		Grid.SetColumnSpan(_detailText, 2);
		footer.Children.Add(_detailText);

		Grid.SetRow(footer, 3);
		root.Children.Add(footer);
		return root;
	}

	private static ItemsPanelTemplate BuildCardsPanel()
	{
		var panel = new FrameworkElementFactory(typeof(WrapPanel));
		panel.SetValue(WrapPanel.ItemWidthProperty, 332.0);
		return new ItemsPanelTemplate(panel);
	}

	private static Style BuildCardContainerStyle()
	{
		return new Style(typeof(ListBoxItem))
		{
			Setters =
			{
				new Setter(Control.PaddingProperty, new Thickness(0)),
				new Setter(Control.MarginProperty, new Thickness(6)),
				new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch),
				new Setter(Control.VerticalContentAlignmentProperty, VerticalAlignment.Stretch)
			}
		};
	}

	private static DataTemplate BuildCardTemplate()
	{
		const string xaml = """
<DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
  <Border Name="CardBorder" Width="320" MinHeight="174" Padding="12" Background="White" BorderBrush="#E5E7EB" BorderThickness="1" CornerRadius="8">
    <Grid>
      <Grid.RowDefinitions>
        <RowDefinition Height="Auto"/>
        <RowDefinition Height="*"/>
        <RowDefinition Height="Auto"/>
      </Grid.RowDefinitions>
      <Grid.ColumnDefinitions>
        <ColumnDefinition Width="84"/>
        <ColumnDefinition Width="*"/>
      </Grid.ColumnDefinitions>

      <CheckBox Grid.Row="0" Grid.Column="0" HorizontalAlignment="Left" VerticalAlignment="Top"
                Panel.ZIndex="2"
                IsChecked="{Binding RelativeSource={RelativeSource AncestorType=ListBoxItem}, Path=IsSelected, Mode=TwoWay}"
                Margin="-5,-5,0,0"/>

      <Border Name="PlaceholderBorder" Grid.Row="0" Grid.RowSpan="3" Grid.Column="0" Width="74" Height="118" Margin="0,0,10,0" Background="#111827" CornerRadius="7" Cursor="Hand" ToolTip="点击放大预览">
        <TextBlock Text="{Binding Type}" Foreground="White" FontWeight="SemiBold" HorizontalAlignment="Center" VerticalAlignment="Center"/>
      </Border>

      <Border Name="ThumbBorder" Grid.Row="0" Grid.RowSpan="3" Grid.Column="0" Width="74" Height="118" Margin="0,0,10,0" Background="#111827" CornerRadius="7" ClipToBounds="True" Visibility="Collapsed" Cursor="Hand" ToolTip="点击放大预览">
        <Image Source="{Binding ThumbnailPath}" Stretch="UniformToFill"/>
      </Border>

      <TextBlock Grid.Row="0" Grid.Column="1" Text="{Binding DisplayTitle}" FontSize="15" FontWeight="SemiBold" Foreground="#111827" TextTrimming="CharacterEllipsis"/>

      <StackPanel Grid.Row="1" Grid.Column="1" Margin="0,8,0,8">
        <TextBlock Text="{Binding EpisodeLine}" FontSize="12" FontWeight="SemiBold" Foreground="#374151" TextTrimming="CharacterEllipsis"/>
        <TextBlock Text="{Binding ShotLine}" FontSize="12" FontWeight="SemiBold" Foreground="#374151" TextTrimming="CharacterEllipsis"/>
        <TextBlock Text="{Binding AttemptLine}" FontSize="12" Foreground="#6B7280" TextTrimming="CharacterEllipsis"/>
        <TextBlock Text="{Binding AccountLine}" FontSize="12" Foreground="#6B7280" TextTrimming="CharacterEllipsis"/>
        <TextBlock Text="{Binding ProductionTimeLine}" FontSize="12" Foreground="#6B7280" TextTrimming="CharacterEllipsis"/>
        <TextBlock Text="{Binding ReferenceStateText}" FontSize="12" Foreground="#6B7280" TextTrimming="CharacterEllipsis"/>
        <TextBlock Text="{Binding DuplicateStateText}" FontSize="12" Foreground="#B45309" TextTrimming="CharacterEllipsis"/>
      </StackPanel>

      <StackPanel Grid.Row="2" Grid.Column="1">
        <TextBlock Text="{Binding FileStateText}" FontSize="12" FontWeight="SemiBold" Foreground="#2563EB" TextTrimming="CharacterEllipsis"/>
        <TextBlock Text="{Binding FileName}" FontSize="11" Foreground="#6B7280" TextTrimming="CharacterEllipsis"/>
      </StackPanel>
    </Grid>
  </Border>
  <DataTemplate.Triggers>
    <DataTrigger Binding="{Binding RelativeSource={RelativeSource AncestorType=ListBoxItem}, Path=IsSelected}" Value="True">
      <Setter TargetName="CardBorder" Property="BorderBrush" Value="#2563EB"/>
      <Setter TargetName="CardBorder" Property="BorderThickness" Value="2"/>
      <Setter TargetName="CardBorder" Property="Background" Value="#EFF6FF"/>
    </DataTrigger>
    <DataTrigger Binding="{Binding HasThumbnail}" Value="True">
      <Setter TargetName="ThumbBorder" Property="Visibility" Value="Visible"/>
    </DataTrigger>
  </DataTemplate.Triggers>
</DataTemplate>
""";
		return (DataTemplate)XamlReader.Parse(xaml);
	}

	private void LoadItems()
	{
		try
		{
			_allItems = _scanner.Scan(_owner).ToList();
			_selectedKeys.Clear();
			RefreshFilterOptions();
			ApplyFilters();
			StartThumbnailWarmup();
		}
		catch (Exception ex)
		{
			App.LogException("MaterialLibrary.Load", ex);
			MessageBox.Show(this, "读取素材库失败：" + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
		}
	}

	private void RefreshFilterOptions()
	{
		_updatingFilters = true;
		var selectedNovel = _novelFilter.SelectedItem as string;
		var selectedEpisode = _episodeFilter.SelectedItem as string;
		var selectedStatus = _statusFilter.SelectedItem as string;

		if (!GetStatusOptions().Contains(selectedStatus))
			selectedStatus = "全部状态";

		var pageItems = ItemsForCurrentMaterialPage(_allItems).ToList();
		SetComboItems(_statusFilter, GetStatusOptions(), selectedStatus);
		selectedStatus = _statusFilter.SelectedItem as string ?? "全部状态";

		var statusItems = pageItems.Where(item => MatchesStatus(item, selectedStatus)).ToList();
		SetComboItems(_novelFilter, new[] { "全部小说" }.Concat(statusItems.Select(i => i.NovelName).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct().OrderBy(s => s)), selectedNovel);
		selectedNovel = _novelFilter.SelectedItem as string ?? "全部小说";

		var novelItems = statusItems
			.Where(item => selectedNovel == "全部小说" || string.Equals(item.NovelName, selectedNovel, StringComparison.OrdinalIgnoreCase))
			.ToList();
		SetComboItems(_episodeFilter, new[] { "全部集数" }.Concat(novelItems.Select(i => i.Episode).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct().OrderBy(s => s)), selectedEpisode);
		UpdateMaterialPageButtons();
		_updatingFilters = false;
	}

	private void ApplyFilters(bool resetPage = false)
	{
		RememberCurrentPageSelection();
		if (resetPage)
		{
			_selectedKeys.Clear();
		}
		var keyword = (_searchBox.Text ?? "").Trim().ToLowerInvariant();
		var novel = _novelFilter.SelectedItem as string ?? "全部小说";
		var episode = _episodeFilter.SelectedItem as string ?? "全部集数";
		var status = _statusFilter.SelectedItem as string ?? "全部状态";

		_filteredItems = _allItems.Where(item =>
		{
			if (novel != "全部小说" && !string.Equals(item.NovelName, novel, StringComparison.OrdinalIgnoreCase)) return false;
			if (episode != "全部集数" && !string.Equals(item.Episode, episode, StringComparison.OrdinalIgnoreCase)) return false;
			if (!MatchesMaterialPage(item)) return false;
			if (!MatchesStatus(item, status)) return false;
			if (string.IsNullOrWhiteSpace(keyword)) return true;

			var searchable = string.Join(" ", item.NovelName, item.Episode, item.ShotId, item.AttemptIdentity,
				item.AccountDisplay, item.ReferenceStateText, item.FileName, item.FilePath, item.LastError).ToLowerInvariant();
			return searchable.Contains(keyword);
		}).ToList();

		_visibleItems.Clear();
		foreach (var item in _filteredItems) _visibleItems.Add(item);
		_cards.SelectedItems.Clear();
		foreach (var item in _visibleItems.Where(item => _selectedKeys.Contains(item.Key)))
			_cards.SelectedItems.Add(item);
		_summaryText.Text = BuildSummary(_filteredItems);
		UpdateSelectionState();
	}

	private static string BuildSummary(IReadOnlyCollection<MaterialLibraryItem> items)
	{
		var need = items.Count(i => i.NeedsRegeneration);
		var missing = items.Count(i => !i.FileExists);
		var missingRefs = items.Count(i => i.MissingReferenceImageCount > 0);
		var normal = items.Count(IsMaterialFileNormal);
		var images = items.Count(i => i.Type == "image");
		var duplicates = items.Sum(i => i.DuplicateCount);
		return $"共 {items.Count} 条，文件正常 {normal}，图片素材 {images}，需要重生 {need}，文件缺失 {missing}，缺参考图 {missingRefs}，已折叠重复 {duplicates}";
	}

	private void StartThumbnailWarmup()
	{
		var version = ++_thumbnailWarmupVersion;
		var items = _allItems
			.Where(item => item.Type == "video" && item.FileExists && string.IsNullOrWhiteSpace(item.ThumbnailPath))
			.ToList();
		if (items.Count == 0) return;

		_ = Task.Run(() =>
		{
			try
			{
				foreach (var item in items)
				{
					var thumbnail = MaterialThumbnailService.EnsureThumbnail(item.FilePath);
					if (string.IsNullOrWhiteSpace(thumbnail)) continue;
					if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
					Dispatcher.Invoke(() =>
					{
						if (version != _thumbnailWarmupVersion) return;
						item.ThumbnailPath = thumbnail;
					});
				}
			}
			catch (Exception ex)
			{
				App.LogException("MaterialLibrary.ThumbnailWarmup", ex);
			}
		});
	}

	private void UpdateSelectionState()
	{
		RememberCurrentPageSelection();
		var items = SelectedItems;
		var hasItem = items.Count > 0;
		_downloadButton.IsEnabled = hasItem;
		_deleteButton.IsEnabled = hasItem;
		if (!hasItem)
		{
			_detailText.Text = "";
			_detailText.ToolTip = null;
			return;
		}

		var selectedTotal = _selectedKeys.Count;
		var detail = items.Count == 1 && selectedTotal == 1
			? BuildDetailText(items[0])
			: $"本页已选 {items.Count} 条，总已选 {selectedTotal} 条，文件缺失 {SelectedAllPages.Count(i => !i.FileExists)}";
		_detailText.Text = detail;
		_detailText.ToolTip = detail;
	}

	private MaterialLibraryItem? SelectedItem => _cards.SelectedItem as MaterialLibraryItem;
	private List<MaterialLibraryItem> SelectedItems => _cards.SelectedItems.OfType<MaterialLibraryItem>().ToList();
	private List<MaterialLibraryItem> SelectedAllPages => _allItems.Where(item => _selectedKeys.Contains(item.Key)).ToList();

	private void RememberCurrentPageSelection()
	{
		foreach (var item in _visibleItems)
			_selectedKeys.Remove(item.Key);
		foreach (var item in _cards.SelectedItems.OfType<MaterialLibraryItem>())
		{
			if (!string.IsNullOrWhiteSpace(item.Key))
				_selectedKeys.Add(item.Key);
		}
	}

	private static string BuildDetailText(MaterialLibraryItem item)
	{
		var parts = new List<string>();
		if (!string.IsNullOrWhiteSpace(item.AttemptIdentity)) parts.Add("任务：" + item.AttemptIdentity);
		if (!string.IsNullOrWhiteSpace(item.FilePath)) parts.Add("路径：" + item.FilePath);
		if (item.MissingReferenceImages.Count > 0) parts.Add("缺参考图：" + string.Join(" | ", item.MissingReferenceImages));
		if (!string.IsNullOrWhiteSpace(item.LastError)) parts.Add("错误：" + Compact(item.LastError, 220));
		return string.Join("    ", parts);
	}

	private static string Compact(string text, int maxLength)
	{
		var compact = string.Join(" ", text.Split(new[] { '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries))
			.Trim();
		return compact.Length <= maxLength ? compact : compact[..maxLength] + "...";
	}

	private void Cards_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
	{
		if (FindAncestor<CheckBox>(e.OriginalSource as DependencyObject) != null) return;
		var previewTarget = FindNamedAncestor(e.OriginalSource as DependencyObject, "ThumbBorder")
			?? FindNamedAncestor(e.OriginalSource as DependencyObject, "PlaceholderBorder");
		if (previewTarget?.DataContext is not MaterialLibraryItem item) return;
		ShowPreview(item);
		e.Handled = true;
	}

	private void Cards_MouseDoubleClick(object sender, MouseButtonEventArgs e)
	{
		if (FindAncestor<CheckBox>(e.OriginalSource as DependencyObject) != null) return;
		var container = FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
		if (container?.DataContext is not MaterialLibraryItem item) return;
		ShowPreview(item);
		e.Handled = true;
	}

	private void ShowPreview(MaterialLibraryItem item)
	{
		if (item == null || !item.FileExists)
		{
			_detailText.Text = "所选素材没有可打开的本地文件。";
			_detailText.ToolTip = _detailText.Text;
			return;
		}
		var preview = new MaterialPreviewWindow(item) { Owner = this };
		preview.Show();
	}

	private async Task DownloadSelectedAsync()
	{
		var selected = SelectedAllPages;
		if (selected.Count == 0) return;

		var downloadable = selected.Where(CanDownloadMaterial).ToList();
		if (downloadable.Count == 0)
		{
			MessageBox.Show(this, "所选素材没有可下载的本地文件或在线链接。", "下载素材", MessageBoxButton.OK, MessageBoxImage.Information);
			return;
		}

		_downloadButton.IsEnabled = false;
		try
		{
			if (downloadable.Count == 1)
			{
				await DownloadSingleAsync(downloadable[0]);
				return;
			}

			await DownloadManyAsync(downloadable);
		}
		catch (Exception ex)
		{
			App.LogException("MaterialLibrary.Download", ex);
			MessageBox.Show(this, "下载失败：" + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
		}
		finally
		{
			UpdateSelectionState();
		}
	}

	private async Task DownloadSingleAsync(MaterialLibraryItem item)
	{
		var dialog = new SaveFileDialog
		{
			Title = "下载素材",
			FileName = BuildDownloadFileName(item),
			DefaultExt = Path.GetExtension(BuildDownloadFileName(item)),
			Filter = BuildDownloadFilter(item)
		};
		if (dialog.ShowDialog(this) != true) return;

		await SaveMaterialToPathAsync(item, dialog.FileName);
		_detailText.Text = "已下载：" + dialog.FileName;
		_detailText.ToolTip = _detailText.Text;
		MessageBox.Show(this, "下载完成。\n文件保存至：" + dialog.FileName, "下载素材", MessageBoxButton.OK, MessageBoxImage.Information);
	}

	private async Task DownloadManyAsync(IReadOnlyCollection<MaterialLibraryItem> items)
	{
		using var dialog = new Forms.FolderBrowserDialog
		{
			Description = "选择素材下载目录",
			UseDescriptionForTitle = true
		};
		if (dialog.ShowDialog() != Forms.DialogResult.OK || string.IsNullOrWhiteSpace(dialog.SelectedPath)) return;

		var completed = 0;
		foreach (var item in items)
		{
			var outputPath = BuildUniquePath(dialog.SelectedPath, BuildDownloadFileName(item));
			await SaveMaterialToPathAsync(item, outputPath);
			completed++;
		}

		_detailText.Text = $"已下载 {completed} 个素材到：" + dialog.SelectedPath;
		_detailText.ToolTip = _detailText.Text;
		MessageBox.Show(this, $"下载完成：{completed} 个素材\n目录：{dialog.SelectedPath}", "下载素材", MessageBoxButton.OK, MessageBoxImage.Information);
	}

	private async Task SaveMaterialToPathAsync(MaterialLibraryItem item, string outputPath)
	{
		Directory.CreateDirectory(Path.GetDirectoryName(outputPath) ?? ".");
		if (item.FileExists && !string.IsNullOrWhiteSpace(item.FilePath))
		{
			File.Copy(item.FilePath, outputPath, overwrite: true);
			return;
		}

		if (!IsHttpUrl(item.MediaUrl))
			throw new InvalidOperationException("素材没有本地文件，也没有可直接下载的在线链接。");

		if (item.Type == "video")
		{
			var result = await DownloadHelper.DownloadVideoToFileAsync(item.MediaUrl, outputPath, _owner.IsWatermarkRemovalEnabled());
			if (!result.Success) throw new InvalidOperationException(result.ErrorMessage ?? "视频下载失败");
		}
		else
		{
			await DownloadHelper.DownloadToFileAsync(item.MediaUrl, outputPath);
		}
	}

	private static bool CanDownloadMaterial(MaterialLibraryItem item) =>
		(item.FileExists && !string.IsNullOrWhiteSpace(item.FilePath)) || IsHttpUrl(item.MediaUrl);

	private static bool IsHttpUrl(string? value) =>
		Uri.TryCreate(value, UriKind.Absolute, out var uri)
		&& (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

	private static string BuildDownloadFileName(MaterialLibraryItem item)
	{
		var name = item.FileName;
		if (string.IsNullOrWhiteSpace(name)) name = item.OutputFileName;
		if (string.IsNullOrWhiteSpace(name))
		{
			var ext = item.Type == "image" ? ".png" : ".mp4";
			var stem = string.Join("_", new[] { item.NovelName, item.Episode, item.ShotId }.Where(s => !string.IsNullOrWhiteSpace(s)));
			name = (string.IsNullOrWhiteSpace(stem) ? "material" : stem) + ext;
		}
		foreach (var invalid in Path.GetInvalidFileNameChars())
			name = name.Replace(invalid, '_');
		return name;
	}

	private static string BuildDownloadFilter(MaterialLibraryItem item)
	{
		return item.Type == "image"
			? "图片文件|*.png;*.jpg;*.jpeg;*.webp;*.bmp|所有文件|*.*"
			: "视频文件|*.mp4;*.mov;*.webm|所有文件|*.*";
	}

	private static string BuildUniquePath(string directory, string fileName)
	{
		var path = Path.Combine(directory, fileName);
		if (!File.Exists(path)) return path;

		var stem = Path.GetFileNameWithoutExtension(fileName);
		var ext = Path.GetExtension(fileName);
		for (var i = 2; ; i++)
		{
			path = Path.Combine(directory, $"{stem}_{i}{ext}");
			if (!File.Exists(path)) return path;
		}
	}

	private static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
	{
		while (current != null)
		{
			if (current is T match) return match;
			current = VisualTreeHelper.GetParent(current);
		}
		return null;
	}

	private static FrameworkElement? FindNamedAncestor(DependencyObject? current, string name)
	{
		while (current != null)
		{
			if (current is FrameworkElement element && element.Name == name) return element;
			current = VisualTreeHelper.GetParent(current);
		}
		return null;
	}

	private void DeleteSelected()
	{
		var selected = SelectedAllPages;
		var readonlyItems = selected.Where(IsFactoryReadonlyAsset).ToList();
		var items = selected.Where(item => item.CanOpen && !IsFactoryReadonlyAsset(item)).ToList();
		if (selected.Count == 0) return;
		if (items.Count == 0)
		{
			if (readonlyItems.Count > 0)
			{
				MessageBox.Show(this, "所选素材来自工厂只读素材库，管理器不会删除角色/场景资产文件。请在工厂侧处理这些源素材。", "只读素材", MessageBoxButton.OK, MessageBoxImage.Information);
				return;
			}
			var hideOnly = MessageBox.Show(this, "所选素材没有可删除的本地文件。要把这些缺失记录从素材库移出吗？\n这不会删除任务回执，也不会影响工厂 proof。", "移出素材记录", MessageBoxButton.YesNo, MessageBoxImage.Question);
			if (hideOnly == MessageBoxResult.Yes)
				HideItems(selected, "已移出 {0} 条缺失记录");
			return;
		}
		var preview = string.Join("\n", items.Select(item => item.FilePath).Take(6));
		var suffix = items.Count > 6 ? $"\n...还有 {items.Count - 6} 个文件" : "";
		var readonlyNote = readonlyItems.Count > 0 ? $"\n\n另有 {readonlyItems.Count} 条工厂只读素材不会删除。" : "";
		var result = MessageBox.Show(this, $"确定删除 {items.Count} 个文件吗？文件会进入回收站，所选记录会从素材库移出。\n{preview}{suffix}{readonlyNote}\n\n不会删除任务回执，也不会影响工厂 proof。", "删除素材", MessageBoxButton.YesNo, MessageBoxImage.Warning);
		if (result != MessageBoxResult.Yes) return;
		try
		{
			foreach (var item in items)
				FileSystem.DeleteFile(item.FilePath, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
			_scanner.HideMany(items);
			LoadItems();
			_summaryText.Text = $"已删除 {items.Count} 个文件并移出 {items.Count} 条素材记录";
		}
		catch (Exception ex)
		{
			App.LogException("MaterialLibrary.Delete", ex);
			MessageBox.Show(this, "删除失败：" + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
		}
	}

	private static bool IsFactoryReadonlyAsset(MaterialLibraryItem item) =>
		item.Source.Contains("工厂素材只读", StringComparison.OrdinalIgnoreCase);

	private void HideItems(IReadOnlyCollection<MaterialLibraryItem> items, string messageFormat)
	{
		try
		{
			_scanner.HideMany(items);
			LoadItems();
			_summaryText.Text = string.Format(messageFormat, items.Count);
		}
		catch (Exception ex)
		{
			App.LogException("MaterialLibrary.Hide", ex);
			MessageBox.Show(this, "隐藏失败：" + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
		}
	}

	private void OpenOutputDirectory()
	{
		var directory = _owner.GetTaskScheduler().OutputDirectory;
		Directory.CreateDirectory(directory);
		StartShell(directory);
	}

	private static void StartShell(string path)
	{
		try
		{
			Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
		}
		catch (Exception ex)
		{
			App.LogException("MaterialLibrary.Open", ex);
		}
	}

	private static void ConfigureFilter(ComboBox comboBox, double width)
	{
		comboBox.Width = width;
		comboBox.Height = 32;
		comboBox.Margin = new Thickness(0, 0, 8, 0);
		comboBox.VerticalContentAlignment = VerticalAlignment.Center;
	}

	private static TextBlock CreateInlineLabel(string text) => new()
	{
		Text = text,
		FontSize = 12,
		Foreground = BrushFrom("#6B7280"),
		VerticalAlignment = VerticalAlignment.Center,
		Margin = new Thickness(0, 0, 4, 0)
	};

	private void SetComboItems(ComboBox comboBox, IEnumerable<string> items, string? selected)
	{
		comboBox.SelectionChanged -= Filter_SelectionChanged;
		comboBox.Items.Clear();
		foreach (var item in items) comboBox.Items.Add(item);
		comboBox.SelectedItem = !string.IsNullOrWhiteSpace(selected) && comboBox.Items.Contains(selected)
			? selected
			: comboBox.Items[0];
		comboBox.SelectionChanged += Filter_SelectionChanged;
	}

	private void Filter_SelectionChanged(object sender, SelectionChangedEventArgs e)
	{
		if (_updatingFilters) return;
		var status = _statusFilter.SelectedItem as string ?? "";
		if (status is "角色素材" or "场景素材" or "参考图素材")
			_activeMaterialPage = "image";
		RefreshFilterOptions();
		UpdateMaterialPageButtons();
		ApplyFilters(resetPage: true);
	}

	private void SwitchMaterialPage(string page)
	{
		if (string.Equals(_activeMaterialPage, page, StringComparison.OrdinalIgnoreCase)) return;
		_activeMaterialPage = page;
		RefreshFilterOptions();
		_selectedKeys.Clear();
		ApplyFilters();
	}

	private void UpdateMaterialPageButtons()
	{
		var videoCount = _allItems.Count(item => item.Type == "video");
		var imageCount = _allItems.Count(item => item.Type == "image");
		_videoPageButton.Content = $"视频素材 ({videoCount})";
		_imagePageButton.Content = $"图片素材 ({imageCount})";
		ApplyPageButtonStyle(_videoPageButton, _activeMaterialPage == "video");
		ApplyPageButtonStyle(_imagePageButton, _activeMaterialPage == "image");
	}

	private static bool IsMaterialFileNormal(MaterialLibraryItem item) =>
		item.FileExists && (item.Type == "image" || item.LooksLikeMp4);

	private IEnumerable<MaterialLibraryItem> ItemsForCurrentMaterialPage(IEnumerable<MaterialLibraryItem> items) =>
		items.Where(MatchesMaterialPage);

	private bool MatchesMaterialPage(MaterialLibraryItem item) =>
		_activeMaterialPage switch
		{
			"video" => string.Equals(item.Type, "video", StringComparison.OrdinalIgnoreCase),
			"image" => string.Equals(item.Type, "image", StringComparison.OrdinalIgnoreCase),
			_ => false
		};

	private IReadOnlyList<string> GetStatusOptions()
	{
		return _activeMaterialPage == "image"
			? new[] { "全部状态", "文件缺失", "角色素材", "场景素材", "参考图素材" }
			: new[] { "全部状态", "需要重生", "成功", "失败", "文件缺失", "文件异常" };
	}

	private static bool MatchesStatus(MaterialLibraryItem item, string status) =>
		status switch
		{
			"需要重生" => item.NeedsRegeneration,
			"成功" => item.Success,
			"失败" => !item.Success,
			"文件缺失" => !item.FileExists,
			"文件异常" => item.Type == "video" && item.FileExists && !item.LooksLikeMp4,
			"角色素材" => string.Equals(item.AssetKind, "角色素材", StringComparison.OrdinalIgnoreCase),
			"场景素材" => string.Equals(item.AssetKind, "场景素材", StringComparison.OrdinalIgnoreCase),
			"参考图素材" => string.Equals(item.AssetKind, "参考图素材", StringComparison.OrdinalIgnoreCase),
			_ => true
		};

	private static Button CreateActionButton(string text, Action onClick, bool danger = false)
	{
		var button = new Button
		{
			Content = text,
			Height = 32,
			MinWidth = 72,
			Padding = new Thickness(12, 0, 12, 0),
			Background = danger ? BrushFrom("#FEF2F2") : BrushFrom("#F3F4F6"),
			Foreground = danger ? BrushFrom("#B91C1C") : BrushFrom("#374151"),
			BorderBrush = danger ? BrushFrom("#FECACA") : BrushFrom("#D1D5DB"),
			BorderThickness = new Thickness(1),
			Cursor = Cursors.Hand
		};
		button.Click += (_, _) => onClick();
		return button;
	}

	private static Button CreatePageButton(string text, Action onClick)
	{
		var button = new Button
		{
			Content = text,
			Height = 34,
			MinWidth = 130,
			Padding = new Thickness(16, 0, 16, 0),
			Margin = new Thickness(0, 0, 8, 0),
			BorderThickness = new Thickness(1),
			FontWeight = FontWeights.SemiBold,
			Cursor = Cursors.Hand
		};
		button.Click += (_, _) => onClick();
		return button;
	}

	private static void ApplyPageButtonStyle(Button button, bool active)
	{
		button.Background = BrushFrom(active ? "#2563EB" : "#F3F4F6");
		button.Foreground = BrushFrom(active ? "#FFFFFF" : "#374151");
		button.BorderBrush = BrushFrom(active ? "#2563EB" : "#D1D5DB");
	}

	private static Brush BrushFrom(string color) =>
		(System.Windows.Media.Brush)new BrushConverter().ConvertFromString(color)!;
}
