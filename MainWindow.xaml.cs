using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CodexChannelLauncher.Core;

namespace CodexChannelLauncher;

public sealed class ProfileCardViewModel
{
    public required string IdentityKey { get; init; }

    public string? ProfileId { get; init; }

    public required bool IsPersonal { get; init; }
    public required bool IsRunning { get; init; }
    public string AccountText { get; internal set; } = "";
    public string QuotaText { get; internal set; } = "待查询";
    internal UsageSnapshot? Usage { get; set; }
    public System.Collections.IEnumerable Limits => Usage?.Windows ?? [];

    public required string Eyebrow { get; init; }

    public required string Title { get; init; }

    public required string Description { get; init; }

    public required string StatusText { get; init; }

    public required string PrimaryLabel { get; init; }

    public required string PrimaryValue { get; init; }

    public required string SecondaryLabel { get; init; }

    public required string SecondaryValue { get; init; }

    public required string TertiaryLabel { get; init; }

    public required string TertiaryValue { get; init; }

    public required string ActionText { get; init; }

    public required string IconGlyph { get; init; }

    public required Brush AccentBrush { get; init; }

    public required Brush AccentSoftBrush { get; init; }

    public required Brush CardBorderBrush { get; init; }

    public required Brush StatusBrush { get; init; }

    public required Brush StatusBackgroundBrush { get; init; }

    public required Brush StatusBorderBrush { get; init; }

    public required bool CanLaunch { get; init; }

    public required bool RequiresConfiguration { get; init; }

    public Visibility SettingsVisibility => IsPersonal ? Visibility.Collapsed : Visibility.Visible;
    public Visibility AccountVisibility { get; init; } = Visibility.Visible;
}

public partial class MainWindow : Wpf.Ui.Controls.FluentWindow
{
    private const string PersonalIdentity = "personal";

    private readonly ProfileCoordinator coordinator;
    private readonly UsageCache usageByEnvironment = new();
    private CancellationTokenSource? usageQuery;
    private readonly string? previewOutput;
    private readonly DispatcherTimer statusTimer;
    private readonly TrayIconController? trayIcon;
    private CancellationTokenSource? toastCancellation;
    private TaskCompletionSource<bool>? dialogCompletion;
    private bool isBusy;
    private bool exitRequested;
    private bool persistMode;
    private AccountVault? accountList;
    private string accountTarget = "";
    private IReadOnlyList<ChatGptProcessOwnership> switchRoots = [];
    private Dictionary<string, ChatGptProcessSnapshot> switchTargets = [];
    private List<ProfileCardViewModel> environments = [];
    private string? busyIdentity;

    public MainWindow(ProfileCoordinator coordinator, string? previewOutput = null)
    {
        this.previewOutput = string.IsNullOrWhiteSpace(previewOutput) ? null : previewOutput;
        this.coordinator = coordinator;
        InitializeComponent();
        Deactivated += (_, _) => HidePassword();
        ViewPassword.LostKeyboardFocus += (_, _) => HidePassword();

        coordinator.ProgressChanged += Coordinator_ProgressChanged;
        statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        statusTimer.Tick += async (_, _) => await RefreshStatusAsync(false);
        Loaded += MainWindow_Loaded;
        Closing += MainWindow_Closing;
        Closed += MainWindow_Closed;
        if (this.previewOutput is null)
        {
            trayIcon = new TrayIconController(
                () => Dispatcher.BeginInvoke(ShowFromTray),
                () => Dispatcher.BeginInvoke(ExitFromTray));
            Application.Current.SessionEnding += Application_SessionEnding;
        }
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        Nav.SelectedIndex = 0;
        LoadWallpaper();
        RootContent.Opacity = 1;
        try
        {
            var preferences = EnvironmentPreferences.Read(coordinator.Paths);
            InitializeAppearance(preferences);
            ParallelToggle.IsChecked = preferences.AllowParallel;
            ParallelSummaryText.Text = preferences.AllowParallel ? "不同环境可以同时运行" : "启动其他环境前提示确认";
            persistMode = previewOutput is null;
        }
        catch (Exception ex) { ShowToast(ex.Message, true); }
        await RefreshStatusAsync(false);
        statusTimer.Start();
        if (previewOutput is not null)
        {
            statusTimer.Stop();
            await Task.Delay(700);
            WindowPreviewCapture.Save(this, previewOutput);
            if (Environment.GetEnvironmentVariable("CODEX_PLAY_PREVIEW_ALL") == "1")
            {
                for (var page = 0; page < 6; page++)
                {
                    Nav.SelectedIndex = page;
                    Width = 850;
                    Height = 605;
                    await Task.Delay(350);
                    WindowPreviewCapture.Save(this, Path.ChangeExtension(previewOutput, $"page{page}.png"), 144);
                }
            }
            Close();
        }
    }

    private async void QueryUsage_Click(object sender, RoutedEventArgs e)
    {
        if (Nav.SelectedIndex == 1)
        {
            if (usageQuery != null) usageQuery.Cancel();
            else await RefreshAccountUsageAsync(null);
            return;
        }
        if (usageQuery is not null || isBusy) return;
        using var pending = new CancellationTokenSource();
        usageQuery = pending;
        UsageButton.IsEnabled = false;
        UsageCards.Children.Clear();
        UsageScroll.ScrollToTop();
        UsageOverlay.Visibility = Visibility.Visible;
        UsageStatus.Text = "正在查询个人空间和隔离环境…";
        try
        {
            await foreach (var item in coordinator.QueryUsageAsync(pending.Token))
            {
                if (pending.IsCancellationRequested) return;
                usageByEnvironment.Set(item.Id, item.Usage, item.Fingerprint);
                var lines = new[] { item.Name + "   " + item.Usage.Plan, item.Usage.Details };
                var panel = new StackPanel();
                panel.Children.Add(new TextBlock { Text = lines[0], FontSize = 16, FontWeight = FontWeights.SemiBold });
                panel.Children.Add(new TextBlock
                {
                    Text = lines[1], TextWrapping = TextWrapping.Wrap, LineHeight = 23,
                    Margin = new Thickness(0, 6, 0, 0), Foreground = (Brush)FindResource("TextSecondaryBrush")
                });
                UsageCards.Children.Add(new Border
                {
                    Background = (Brush)FindResource("Surface2Brush"), CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(18, 14, 18, 14), Margin = new Thickness(0, 0, 8, 10), Child = panel
                });
                UsageStatus.Text = $"已处理 {UsageCards.Children.Count} 个环境，正在查询…";
            }
            UsageStatus.Text = $"{DateTime.Now:HH:mm:ss}  ·  已处理 {UsageCards.Children.Count} 个环境";
        }
        catch (OperationCanceledException) when (pending.IsCancellationRequested) { }
        catch (Exception ex) { UsageStatus.Text = ex.Message; }
        finally
        {
            usageQuery = null;
            UsageButton.IsEnabled = true;
            if (Nav.SelectedIndex == 1) LoadSection();
            await RefreshStatusAsync(false);
        }
    }

    private void CloseUsage_Click(object sender, RoutedEventArgs e) => CloseUsage();

    private void CloseUsage()
    {
        usageQuery?.Cancel();
        UsageOverlay.Visibility = Visibility.Collapsed;
        UsageCards.Children.Clear();
    }

    private void InitializeAppearance(EnvironmentPreferences preferences)
    {
        applyingAppearance = true;
        StoragePath.Text = coordinator.Paths.RuntimeRoot;
        closeToTray = preferences.CloseToTray;
        TrayToggle.IsChecked = closeToTray;
        OpacitySlider.Value = preferences.WallpaperOpacity;
        BlurSlider.Value = preferences.WallpaperBlur;
        FontSelector.SelectedIndex = preferences.FontFamily == "SimSun" ? 1 : 0;
        applyingAppearance = false;
        ApplyAppearance();
        appearanceTimer.Tick += (_, _) => SaveAppearance();
    }

    private void ApplyAppearance()
    {
        Wallpaper.Opacity = OpacitySlider.Value;
        Wallpaper.Effect = BlurSlider.Value > 0 ? new System.Windows.Media.Effects.BlurEffect { Radius = BlurSlider.Value } : null;
        var font = new FontFamily(FontSelector.SelectedIndex == 1 ? "SimSun" : "Microsoft YaHei UI");
        Application.Current.Resources["TextFont"] = font;
        Application.Current.Resources["DisplayFont"] = font;
        trayIcon?.SetFont(font.Source);
    }

    private void SaveAppearance()
    {
        appearanceTimer.Stop();
        if (!persistMode) return;
        try
        {
            EnvironmentPreferences.Update(coordinator.Paths, data =>
            {
                data.FontFamily = FontSelector.SelectedIndex == 1 ? "SimSun" : "Microsoft YaHei UI";
                data.WallpaperOpacity = OpacitySlider.Value;
                data.WallpaperBlur = BlurSlider.Value;
                data.CloseToTray = closeToTray;
            });
        }
        catch (Exception ex) { ShowToast("设置未保存，请重试。" + ex.Message, true); }
    }

    private void AppearanceChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (applyingAppearance || !persistMode) return;
        Wallpaper.Opacity = OpacitySlider.Value;
        Wallpaper.Effect = new System.Windows.Media.Effects.BlurEffect { Radius = BlurSlider.Value };
        appearanceTimer.Stop();
        appearanceTimer.Start();
    }

    private void FontChanged(object sender, SelectionChangedEventArgs e)
    {
        if (applyingAppearance || !persistMode) return;
        ApplyAppearance();
        SaveAppearance();
    }

    private void TrayChanged(object sender, RoutedEventArgs e)
    {
        closeToTray = TrayToggle.IsChecked == true;
        SaveAppearance();
    }

    private void LoadNotices(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(Notices.Text)) return;
        foreach (var name in new[] { "WpfUiLicense.md", "WpfUiNotices.txt" })
        {
            using var file = Application.GetResourceStream(new Uri("Assets/" + name, UriKind.Relative)).Stream;
            using var reader = new StreamReader(file);
            Notices.Text += reader.ReadToEnd() + Environment.NewLine;
        }
    }

    private void OpenStorage(object sender, RoutedEventArgs e)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(coordinator.Paths.RuntimeRoot) { UseShellExecute = true }); }
        catch (Exception ex) { ShowToast(ex.Message, true); }
    }

    private string WallpaperPath => Path.Combine(coordinator.Paths.RuntimeRoot, "wallpaper.jpg");

    private static BitmapImage DecodeWallpaper(Stream stream)
    {
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.DecodePixelWidth = 1920;
        bitmap.StreamSource = stream;
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }

    private void LoadWallpaper()
    {
        if (File.Exists(WallpaperPath))
        {
            try
            {
                using var file = File.OpenRead(WallpaperPath);
                Wallpaper.Source = DecodeWallpaper(file);
                return;
            }
            catch (Exception ex) { ShowToast("自定义背景加载失败：" + ex.Message, true); }
        }
        using var resource = Application.GetResourceStream(new Uri("Assets/Wallpaper.jpg", UriKind.Relative)).Stream;
        Wallpaper.Source = DecodeWallpaper(resource);
    }

    private void BackgroundMenu_Click(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        button.ContextMenu.PlacementTarget = button;
        button.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        button.ContextMenu.IsOpen = true;
    }

    private void ChooseWallpaper_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "图片文件|*.jpg;*.jpeg;*.png;*.bmp" };
        if (dialog.ShowDialog(this) != true) return;
        var temp = WallpaperPath + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.Copy(dialog.FileName, temp);
            BitmapImage image;
            using (var stream = File.OpenRead(temp)) image = DecodeWallpaper(stream);
            File.Move(temp, WallpaperPath, true);
            Wallpaper.Source = image;
        }
        catch (Exception ex) { ShowToast("更换背景失败：" + ex.Message, true); }
        finally
        {
            try { File.Delete(temp); }
            catch (IOException ex) { ShowToast("临时背景清理失败：" + ex.Message, true); }
            catch (UnauthorizedAccessException ex) { ShowToast("临时背景清理失败：" + ex.Message, true); }
        }
    }

    private void ResetWallpaper_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            File.Delete(WallpaperPath);
            LoadWallpaper();
        }
        catch (Exception ex) { ShowToast("恢复背景失败：" + ex.Message, true); }
    }

    private void Window_SourceInitialized(object? sender, EventArgs e) => NativeAppearance.Apply(this);

    private void MinimizeButton_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (dialogCompletion is not null) CompleteDialog(false);
        CloseUsage();
        if (appearanceTimer.IsEnabled) SaveAppearance();
        if (exitRequested || previewOutput is not null || !closeToTray)
        {
            return;
        }

        e.Cancel = true;
        Hide();
        statusTimer.Stop();
    }

    private void MainWindow_Closed(object? sender, EventArgs e)
    {
        statusTimer.Stop();
        toastCancellation?.Cancel();
        coordinator.ProgressChanged -= Coordinator_ProgressChanged;
        if (previewOutput is null)
        {
            Application.Current.SessionEnding -= Application_SessionEnding;
        }

        trayIcon?.Dispose();
    }

    internal void ShowFromTray()
    {
        if (exitRequested)
        {
            return;
        }

        Show();
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
        statusTimer.Start();
        _ = RefreshStatusAsync(false);
    }

    private void ExitFromTray()
    {
        if (exitRequested)
        {
            return;
        }

        exitRequested = true;
        trayIcon?.Dispose();
        Close();
        Application.Current.Shutdown();
    }

    private void Application_SessionEnding(object? sender, SessionEndingCancelEventArgs e)
    {
        exitRequested = true;
        trayIcon?.Dispose();
    }

        public static readonly DependencyProperty CardWidthProperty = DependencyProperty.Register(
        nameof(CardWidth), typeof(double), typeof(MainWindow), new PropertyMetadata(375d));
    public double CardWidth { get => (double)GetValue(CardWidthProperty); set => SetValue(CardWidthProperty, value); }
    private readonly Dictionary<string, string> aliases = [];
    private (string Id, long Login, long Config)[]? accountStamps;
    private long lastDetailsStamp;
    private string? homeLoginError;
    private int pageRevision;
    private bool closeToTray = true;
    private bool applyingAppearance;
    private readonly DispatcherTimer appearanceTimer = new() { Interval = TimeSpan.FromMilliseconds(380) };

    private void ResizeCards(object sender, SizeChangedEventArgs e)
    {
        var width = Math.Max(340, e.NewSize.Width - 22);
        CardWidth = Math.Floor(width / Math.Max(1, (int)(width / 390))) - 15;
        PositionEmptyCard();
    }

    private void CardsMeasured(object sender, SizeChangedEventArgs e) => PositionEmptyCard();

    private void PositionEmptyCard()
    {
        if (EmptyPanel is null) return;
        EmptyPanel.Margin = ProfileCards.Items.Count == 0 ? new Thickness(0) :
            CardScroll.ActualWidth >= 802 ? new Thickness(CardWidth + 14, 0, 0, 0) : new Thickness(0, Math.Max(282, ProfileCards.ActualHeight), 0, 0);
    }

    private void Navigate(object sender, SelectionChangedEventArgs e)
    {
        if (Nav.SelectedIndex < 0 || Pages == null) return;
        var page = Nav.SelectedIndex;
        if (page != 3) HistoryPage.Child = null;
        if (page != 1) LeaveAccountsPage();
        for (int i = 0; i < Pages.Children.Count; i++)
            Pages.Children[i].Visibility = i == page ? Visibility.Visible : Visibility.Collapsed;
        PageTitle.Text = new[] { "工作环境", "账号管理", "规则管理", "对话历史", "外观设置", "系统设置" }[page];
        PageSubtitle.Text = new[] { "选择一个环境，继续工作", "取出后可登录新账号，再点「刷新账号」同步",
            "为隔离环境分配规则文件、目录或共享模板", "搜索本机隔离环境的对话", "自定义工作区的背景与字体", "管理启动方式与本机存储" }[page];
        NewProfileButton.Visibility = page is 0 or 2 ? Visibility.Visible : Visibility.Collapsed;
        UsageButton.Visibility = page < 2 ? Visibility.Visible : Visibility.Collapsed;
        UsageButton.Content = page == 1 ? "刷新额度" : "查询额度";
        UsageButton.ToolTip = page == 1 ? "查询当前筛选结果里已分配环境的账号" : "查询各环境额度和用量";
        RefreshButton.Visibility = page < 4 ? Visibility.Visible : Visibility.Collapsed;
        RefreshButton.ToolTip = page == 1 ? "扫描个人空间和所有 ChatGPT 环境" : "刷新状态";
        AccountRefreshLabel.Visibility = page == 1 ? Visibility.Visible : Visibility.Collapsed;
        UpdateAccountLayout();
        LoadSection();
        if (page == 0 && statusTimer.IsEnabled)
        {
            accountStamps = null;
            _ = RefreshStatusAsync(false);
        }
    }

    private Border Row(StackPanel parent, string title, string detail, FrameworkElement? action = null)
    {
        var content = new DockPanel();
        if (action != null)
        {
            DockPanel.SetDock(action, Dock.Right);
            action.VerticalAlignment = VerticalAlignment.Center;
            content.Children.Add(action);
        }
        var copy = new StackPanel { Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };
        copy.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 15,
            TextWrapping = TextWrapping.Wrap });
        copy.Children.Add(new TextBlock { Text = detail, Foreground = Brush("#536885"),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), LineHeight = 21 });
        content.Children.Add(copy);
        var row = new Border { Style = (Style)FindResource("Paper"), Child = content, Margin = new Thickness(0,0,6,12) };
        parent.Children.Add(row);
        return row;
    }

    private async void LoadSection(bool manualRefresh = false)
    {
        var revision = ++pageRevision;
        try
        {
            if (Nav.SelectedIndex == 1)
            {
                await LoadAccountTableAsync(revision, manualRefresh);
            }
            else if (Nav.SelectedIndex == 2)
            {
                RulesPage.Children.Clear();
                foreach (var card in environments.Where(c => !c.IsPersonal))
                {
                    var edit = new Button { Content = "编辑规则", Style = (Style)FindResource("SecondaryButton"),
                        Height = 36, DataContext = card };
                    edit.Click += Environment_Click;
                    Row(RulesPage, card.Title, card.TertiaryValue, edit);
                }
                if (RulesPage.Children.Count == 0) Row(RulesPage, "尚无隔离环境", "点击右上角新建环境后即可设置规则。");
                var templates = EnvironmentPreferences.Read(coordinator.Paths).RuleTemplates;
                Row(RulesPage, $"共享模板  ·  {templates.Count}", templates.Count == 0
                    ? "编辑环境规则时填写模板名称并保存，其他环境即可选用。" : string.Join("   /   ", templates.Values.Select(r => r.Name)));
            }
            else if (Nav.SelectedIndex == 3)
            {
                var first = environments.FirstOrDefault(c => !c.IsPersonal);
                if (first == null) { HistoryPage.Child = new TextBlock { Text = "暂无隔离环境的本地对话。" }; return; }
                var history = new HistoryWindow(coordinator, first.ProfileId!);
                history.OpenRequested += async id =>
                {
                    var card = environments.FirstOrDefault(c => c.ProfileId == id);
                    if (card != null) await TryLaunchAsync(card);
                };
                HistoryPage.Child = history;
            }
        }
        catch (Exception ex)
        {
            if (revision != pageRevision) return;
            if (Nav.SelectedIndex == 1) ShowAccountError(ex.Message);
            else ShowToast(ex.Message, true);
        }
    }

    private async void SwitchAccount_Click(object sender, RoutedEventArgs e)
    {
        if (isBusy || sender is not FrameworkElement { DataContext: ProfileCardViewModel card }) return;
        await SwitchAsync(card);
    }

    private async Task SwitchAsync(ProfileCardViewModel card, AccountEntry? requested = null, bool release = false,
        string[]? keep = null, string? previous = null)
    {
        if (isBusy) return;
        if (usageQuery != null) { ShowToast("请先结束额度查询。", true); return; }
        SetBusy(true, null);
        var launch = false;
        try
        {
            accountTarget = card.IsPersonal ? AccountVault.Personal : card.ProfileId!;
            var vault = await Task.Run(coordinator.ListAccounts);
            switchRoots = await Task.Run(() => ProcessInventory.ClassifyChatGptRoots(coordinator.Paths));
            if (!IsVisible || exitRequested) return;
            var current = vault.Accounts.SingleOrDefault(a => a.EnvironmentId == accountTarget);
            if (keep != null && (current != null || keep.Any(id => !vault.Accounts.Any(a =>
                a.EnvironmentId == id && a.Fingerprint == previous))))
                throw new InvalidOperationException("登录又发生了变化，已取消本次分配。");
            if (vault.Blocked.TryGetValue(accountTarget, out var reason))
            {
                if (!release && BeginConflictResolution(accountTarget, requested, vault.EnvironmentLogins())) return;
                throw new InvalidOperationException(reason);
            }
            pendingAssignment = null;
            UpdateAccountWarning();
            accountList = vault;
            if (requested != null)
            {
                var actual = vault.Accounts.Where(a => a.Fingerprint == requested.Fingerprint).ToArray();
                if (actual.Length != 1 || actual[0].EnvironmentId != requested.EnvironmentId ||
                    (release && current?.Fingerprint != requested.Fingerprint) ||
                    (!release && !vault.CanAssign(actual[0])))
                    throw new InvalidOperationException("账号所在环境或状态已变化，请刷新。");
            }
            DialogTitleText.Text = release ? "取出账号" : "切换账号";
            DialogCard.Width = 510;
            DialogIconTile.Background = Brush("#EAF2FF");
            DialogIcon.Stroke = Brush("#2259CF");
            DialogIcon.Data = Geometry.Parse("M3,8 H21 L17,4 M21,16 H3 L7,20");
            ParallelHint.Visibility = Visibility.Collapsed;
            DialogTarget.Visibility = Visibility.Collapsed;
            AccountPanel.Visibility = Visibility.Visible;
            CurrentAccount.Text = requested == null
                ? $"{card.Title}    ·    {(current == null ? "未登录" : vault.DisplayName(current))}"
                : release ? $"{requested.Name}    →    账号库" : $"{requested.Name}    →    {card.Title}";
            CurrentAccount.ToolTip = CurrentAccount.Text;
            AccountChoices.Visibility = requested == null ? Visibility.Visible : Visibility.Collapsed;
            foreach (var a in vault.Accounts.Where(x => x != current && !release && vault.CanAssign(x) &&
                (requested == null || x.Fingerprint == requested.Fingerprint)))
            {
                var location = a.EnvironmentId is null ? "账号库" : vault.Names[a.EnvironmentId];
                AccountChoices.Items.Add(new ComboBoxItem { Content = $"{vault.DisplayName(a)}   ·   {location}", Tag = a.Fingerprint });
            }
            if (requested != null && !release && AccountChoices.Items.Count == 0) throw new InvalidOperationException("账号已变化，请刷新。");
            if ((requested == null || release) && current != null)
                AccountChoices.Items.Add(new ComboBoxItem { Content = "取出到账号库，留空此环境" });
            DialogCancel.Content = "取消";
            DialogConfirm.Background = Brush("#2259CF");
            LaunchAfterSwitch.IsChecked = false;
            if (AccountChoices.Items.Count > 0) AccountChoices.SelectedIndex = 0;
            else
            {
                DialogBodyText.Text = "还没有可用账号。先启动一个环境，在官方 Codex 内完成登录，退出后再到这里切换。";
                LaunchAfterSwitch.Visibility = Visibility.Collapsed;
                DialogConfirm.Content = "暂无账号";
                DialogConfirm.IsEnabled = false;
            }
            if (!await ShowConfirmationAsync() || AccountChoices.SelectedItem is not ComboBoxItem option) return;
            var key = option.Tag as string;
            var moved = vault.Accounts.FirstOrDefault(a => a.Fingerprint == key);
            var startAfter = key != null && LaunchAfterSwitch.IsChecked == true;
            AccountPanel.Visibility = Visibility.Collapsed;
            if (switchTargets.Count > 0)
            {
                await Task.Run(() => coordinator.ValidateSwitchTargets(vault, moved?.EnvironmentId, accountTarget, switchTargets));
                foreach (var (id, process) in switchTargets)
                {
                    if (!IsVisible || exitRequested) return;
                    var name = vault.Names[id];
                    ShowToast($"正在关闭「{name}」…", false);
                    if (!await CloseConfirmedAsync(id == AccountVault.Personal ? null : id, name, process))
                    {
                        ShowToast("操作已取消，账号未变更。已退出的窗口可手动启动。", false);
                        return;
                    }
                }
            }
            if (!IsVisible || exitRequested) return;
            await Task.Run(() => coordinator.SwitchAccount(vault, key, accountTarget, keep, previous));
            launch = startAfter && IsVisible && !exitRequested;
            accountStamps = null;
            if (moved?.EnvironmentId is { } origin)
            {
                aliases.Remove(origin);
                usageByEnvironment.Invalidate(origin);
            }
            usageByEnvironment.Invalidate(accountTarget);
            aliases.Remove(accountTarget);
            if (moved != null) aliases[accountTarget] = vault.DisplayName(moved);
            var loginPath = card.IsPersonal ? coordinator.Paths.PersonalAuth : coordinator.CreateProfileScope(accountTarget).Paths.CompanyAuth;
            usageByEnvironment.Track(accountTarget, File.Exists(loginPath) ? File.GetLastWriteTimeUtc(loginPath).Ticks : 0);
            ShowToast(launch ? $"换号成功，正在启动「{card.Title}」…" :
                key == null ? "已取出到账号库，该环境可以登录新账号" :
                current != null ? "已分配，目标环境原账号已存回账号库" : "已分配到所选环境", false);
        }
        catch (Exception ex) { ShowToast(ex.Message, true); }
        finally
        {
            accountList = null;
            switchRoots = [];
            switchTargets = [];
            SwitchWarning.Visibility = Visibility.Collapsed;
            AccountChoices.Items.Clear();
            CurrentAccount.Text = "";
            CurrentAccount.ToolTip = null;
            AccountPanel.Visibility = Visibility.Collapsed;
            DialogCard.Width = 418;
            DialogConfirm.IsEnabled = true;
            SetBusy(false, null);
            if (!launch) await RefreshStatusAsync(false);
        }
        if (launch) await TryLaunchAsync(card, afterSwitch: true);
        if (Nav.SelectedIndex == 1) LoadSection();
    }

    private void AccountChoiceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (accountList is not { } vault || AccountChoices.SelectedItem is not ComboBoxItem item) return;
        var account = vault.Accounts.SingleOrDefault(a => a.Fingerprint == item.Tag as string);
        var source = account?.EnvironmentId;
        var current = vault.Accounts.SingleOrDefault(a => a.EnvironmentId == accountTarget);
        DialogConfirm.IsEnabled = true;
        try
        {
            switchTargets = ProcessInventory.SelectSwitchTargets(switchRoots, source, accountTarget);
        }
        catch (InvalidOperationException error)
        {
            switchTargets = [];
            DialogConfirm.IsEnabled = false;
            DialogConfirm.Content = "暂不可切换";
            LaunchAfterSwitch.Visibility = SwitchWarning.Visibility = Visibility.Collapsed;
            DialogBodyText.Text = error.Message;
            return;
        }
        var closing = switchTargets.Count != 0;
        var restart = switchTargets.ContainsKey(accountTarget);
        SwitchWarning.Visibility = closing ? Visibility.Visible : Visibility.Collapsed;
        SwitchWarningText.Text = closing
            ? $"将关闭 {string.Join("、", switchTargets.Keys.Select(id => $"「{vault.Names[id]}」"))} 的 Codex。正在执行的任务可能中断，请先保存工作。"
            : "";
        LaunchAfterSwitch.Visibility = account == null ? Visibility.Collapsed : Visibility.Visible;
        LaunchAfterSwitch.Content = restart ? $"切换后重启「{vault.Names[accountTarget]}」" : $"切换后启动「{vault.Names[accountTarget]}」";
        LaunchAfterSwitch.IsChecked = account != null && closing;
        UpdateSwitchButton();
        var message = source != null ? $"切换后「{vault.Names[source]}」将留空。" : "";
        if (current != null) message += $"「{vault.Names[accountTarget]}」中的 {vault.DisplayName(current)} 将加密存回账号库。";
        if (account == null) message += "取出后可在该环境登录新账号。";
        if (message.Length > 0) message += "\n";
        message += "聊天记录和规则留在原环境。请先退出共用登录的命令行会话。";
        if (accountTarget == AccountVault.Personal || source == AccountVault.Personal)
            message += "此操作会改变个人空间及共用该登录的客户端。";
        DialogBodyText.Text = message;
    }

    private void LaunchAfterSwitch_Click(object sender, RoutedEventArgs e) => UpdateSwitchButton();

    private void UpdateSwitchButton()
    {
        var closing = switchTargets.Count != 0;
        DialogConfirm.Content = LaunchAfterSwitch.Visibility != Visibility.Visible
            ? (closing ? "关闭并取出" : "确认取出")
            : LaunchAfterSwitch.IsChecked == true
                ? (switchTargets.ContainsKey(accountTarget) ? "切换并重启" : "切换并启动")
                : (closing ? "关闭并切换" : "确认切换");
    }

    private async Task<bool> CloseConfirmedAsync(string? id, string name, ChatGptProcessSnapshot target)
    {
        if (await Task.Run(() => coordinator.CloseEnvironmentAsync(id, target, false))) return true;
        if (!await ShowCloseDialogAsync(name, target.ProcessId, true)) return false;
        if (!await Task.Run(() => coordinator.CloseEnvironmentAsync(id, target, true)))
            throw new InvalidOperationException("未能确认进程退出，请刷新状态。");
        return true;
    }

    private async void CloseEnvironment_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ProfileCardViewModel card })
            await CloseEnvironmentAsync(card);
    }

    private async Task CloseEnvironmentAsync(ProfileCardViewModel card)
    {
        if (isBusy || !card.IsRunning) return;
        SetBusy(true, null);
        try
        {
            var id = card.IsPersonal ? null : card.ProfileId ??
                throw new InvalidOperationException("环境标识无效，请刷新。");
            var target = await Task.Run(() => coordinator.FindCloseTarget(id));
            if (target is null) throw new InvalidOperationException("环境已退出或无法核实进程归属。");
            if (!await ShowCloseDialogAsync(card.Title, target.ProcessId, false)) return;

            if (!await CloseConfirmedAsync(id, card.Title, target)) return;
            ShowToast($"{card.Title} 已关闭", false);
        }
        catch (Exception ex) { ShowToast(ex.Message, true); }
        finally
        {
            SetBusy(false, null);
            await RefreshStatusAsync(false);
        }
    }

    private async void ProfileLaunchButton_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ProfileCardViewModel card)
        {
            return;
        }

        if (!card.IsPersonal && card.RequiresConfiguration)
        {
            await OpenSetupWindowAsync(card.ProfileId);
            return;
        }

        await TryLaunchAsync(card);
    }

    private async Task TryLaunchAsync(ProfileCardViewModel card, bool afterSwitch = false)
    {
        if (isBusy)
        {
            return;
        }

        LaunchOutcome? outcome = null;
        SetBusy(true, card.IdentityKey);
        try
        {
            outcome = card.IsPersonal
                ? await coordinator.LaunchAsync(ChannelKind.Personal, ParallelToggle.IsChecked == true)
                : await coordinator.LaunchAsync(
                    ChannelKind.Company,
                    ParallelToggle.IsChecked == true,
                    card.ProfileId);
            if (!outcome.BlockedByOtherChannel)
            {
                ShowToast(outcome.Message, false);
            }
        }
        catch (Exception exception)
        {
            ShowToast(afterSwitch ? $"账号已切换，启动失败。{exception.Message}" : exception.Message, true);
        }
        finally
        {
            SetBusy(false, null);
        }

        if (afterSwitch || outcome is not null && !outcome.BlockedByOtherChannel)
        {
            await RefreshStatusAsync(false);
        }

        if (outcome?.BlockedByOtherChannel == true && await ShowParallelDialogAsync(card.Title))
        {
            ParallelToggle.IsChecked = true;
            if (ParallelToggle.IsChecked == true) await TryLaunchAsync(card, afterSwitch);
        }
    }

    private async void ProfileSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        if (isBusy ||
            (sender as FrameworkElement)?.DataContext is not ProfileCardViewModel { ProfileId: { } profileId })
        {
            return;
        }

        statusTimer.Stop();
        try
        {
            var scopedCoordinator = coordinator.CreateProfileScope(profileId);
            var window = new ConfigurationCenterWindow(scopedCoordinator)
            {
                Owner = this
            };
            window.ShowDialog();
            await RefreshStatusAsync(false);
            if (window.ProfileDeleted && !string.IsNullOrWhiteSpace(window.ProfileDeletionMessage))
            {
                ShowToast(window.ProfileDeletionMessage, false);
            }
        }
        catch (Exception exception)
        {
            ShowToast(exception.Message, true);
        }
        finally
        {
            statusTimer.Start();
        }
    }

    private async void NewProfileButton_Click(object sender, RoutedEventArgs e) =>
        await OpenSetupWindowAsync(null);

    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        if (Nav.SelectedIndex == 1)
        {
            if (!readingAccounts && !isBusy && usageQuery == null) LoadSection(true);
            return;
        }
        await RefreshStatusAsync(true);
        LoadSection();
    }

    private async Task RefreshStatusAsync(bool notify)
    {
        if (isBusy) return;
        if (refreshing)
        {
            if (notify) refreshRequested = true;
            return;
        }
        refreshing = true;
        try
        {
            var status = await Task.Run(coordinator.GetStatus);
            if (isBusy) return;
            if (Nav.SelectedIndex == 0 && usageQuery == null && previewOutput == null)
                await RefreshHomeLoginsAsync(status, notify);
            if (isBusy) return;
            RenderStatus(status);
            if (notify && Nav.SelectedIndex == 0 && homeLoginError == null && usageQuery == null)
            {
                ShowToast("环境与账号已刷新。", false);
            }
        }
        catch (Exception exception)
        {
            IsolationStateText.Text = "隔离状态读取失败";
            IsolationStateText.Foreground = (Brush)FindResource("WarningBrush");
            if (notify)
            {
                ShowToast(exception.Message, true);
            }
        }
        finally
        {
            refreshing = false;
            if (refreshRequested)
            {
                refreshRequested = false;
                if (Nav.SelectedIndex == 0) await RefreshStatusAsync(true);
            }
        }
    }

    private bool refreshing;
    private bool refreshRequested;

    private static long LastChange(string file) =>
        File.Exists(file) ? File.GetLastWriteTimeUtc(file).Ticks : 0;

    private async Task RefreshHomeLoginsAsync(RuntimeStatus status, bool force)
    {
        var paths = coordinator.Paths;
        var stamps = status.ManagedProfiles.Where(p => p.Registration.AuthMode == ProfileAuthMode.ChatGptAccount)
            .Select(p =>
            {
                var scope = paths.CreateProfileScope(p.Registration.ProfileDirectoryName);
                return (p.Registration.ProfileId, LastChange(scope.CompanyAuth), LastChange(scope.CompanyConfig));
            })
            .Prepend((AccountVault.Personal, LastChange(paths.PersonalAuth), LastChange(paths.PersonalConfig)))
            .ToArray();
        var detailsStamp = LastChange(paths.AccountDirectoryFile);
        if (!force && accountStamps != null && lastDetailsStamp == detailsStamp && accountStamps.SequenceEqual(stamps))
            return;
        var version = pageRevision;
        try
        {
            var logins = await Task.Run(() => coordinator.ListAccounts().EnvironmentLogins());
            if (version != pageRevision || isBusy) return;
            ApplyLoginNames(logins);
            accountStamps = stamps;
            lastDetailsStamp = detailsStamp;
            homeLoginError = null;
        }
        catch (Exception ex)
        {
            if (version != pageRevision || isBusy) return;
            if (force || homeLoginError != ex.Message) ShowToast("账号识别失败：" + ex.Message, true);
            homeLoginError = ex.Message;
            aliases.Clear();
            accountStamps = null;
        }
    }

    private void ApplyLoginNames(IReadOnlyDictionary<string, (string Fingerprint, string Name)> logins)
    {
        aliases.Clear();
        var duplicateKeys = logins.Values.GroupBy(x => x.Fingerprint)
            .Where(g => g.Skip(1).Any()).Select(g => g.Key).ToHashSet();
        foreach (var (id, login) in logins)
            aliases[id] = duplicateKeys.Contains(login.Fingerprint) ? $"{login.Name}  ·  重复登录" : login.Name;
    }

    private void RenderStatus(RuntimeStatus status)
    {
        var prefs = EnvironmentPreferences.Read(coordinator.Paths);
        var cards = new List<ProfileCardViewModel>
        {
            CreatePersonalCard(status)
        };
        cards.AddRange(status.ManagedProfiles.Select((profile, index) =>
            CreateManagedCard(profile, status.Package, index, prefs)));
        foreach (var card in cards)
        {
            var id = card.ProfileId ?? AccountVault.Personal;
            var login = card.IsPersonal ? coordinator.Paths.PersonalAuth :
                coordinator.Paths.CreateProfileScope(status.ManagedProfiles.First(p => p.Registration.ProfileId == id).Registration.ProfileDirectoryName).CompanyAuth;
            var stamp = LastChange(login);
            usageByEnvironment.Track(id, stamp);
            card.AccountText = aliases.GetValueOrDefault(id) ?? (card.AccountVisibility == Visibility.Visible
                ? stamp == 0 ? "未登录" : "暂未识别登录" : card.SecondaryValue);
            card.Usage = usageByEnvironment.Get(id);
            card.QuotaText = card.Usage is not { } usage ? "剩余额度     ·     待查询" :
                usage.Windows.Length == 0 ? usage.Summary : $"{usage.Plan}   剩余额度   ·   {usage.CheckedAt:HH:mm} 更新";
        }
        environments = cards;
        UpdateAccountRunningStates();
        FilterEnvironments();

        PackageVersionText.Text = status.Package is null
            ? "未找到 Codex"
            : $"Codex  {status.Package.PackageVersion}";
        PackageVersionText.ToolTip = status.Package?.ExecutablePath;

        var readyCount = status.ManagedProfiles.Count(profile =>
            profile.Metadata?.AuthConfigured == true && profile.Problem is null);
        var hasPackage = status.Package?.SupportsIsolatedElectronData == true;
        IsolationStateText.Text = status.Package is null ? "未检测到 Codex，请检查安装状态" :
            status.ManagedProfiles.Count == 0
            ? "个人空间可用，可添加独立的账号和规则环境"
            : hasPackage
                ? $"{readyCount}/{status.ManagedProfiles.Count} 个隔离空间已就绪"
                : "当前 App 不支持隔离启动入口";
        IsolationStateText.Foreground = hasPackage
            ? (Brush)FindResource("TextSecondaryBrush")
            : (Brush)FindResource("WarningBrush");
        IsolationStateText.ToolTip = status.Problem ?? $"运行数据：{coordinator.Paths.RuntimeRoot}";
    }

    private void SearchChanged(object sender, TextChangedEventArgs e) => FilterEnvironments();

    private void FilterEnvironments()
    {
        if (RowSummary is null) return;
        var query = SearchBox.Text.Trim();
        SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var visible = environments.Where(card =>
            $"{card.Title} {card.AccountText} {card.SecondaryValue} {card.TertiaryValue} {card.Eyebrow}"
                .Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (ProfileCards.ItemsSource is not ProfileCardViewModel[] old || !old.Select(CardKey).SequenceEqual(visible.Select(CardKey)))
            ProfileCards.ItemsSource = visible;
        static object CardKey(ProfileCardViewModel c) => (c.IdentityKey, c.Title, c.AccountText, c.SecondaryValue, c.TertiaryValue, c.StatusText, c.ActionText, c.Usage, c.AccentBrush.ToString(), c.Eyebrow);
        PositionEmptyCard();
        var empty = visible.Length == 0;
        EmptyPanel.Visibility = empty || environments.Count == 1 && query.Length == 0
            ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Text = empty ? "没有匹配的环境" : "添加第一个隔离环境";
        EmptyDetail.Text = empty ? "试试环境名称、账号备注或规则目录。" : "独立登录 ChatGPT，单独管理规则与对话。";
        EmptyAction.Content = empty ? "清空搜索" : "＋  添加环境";
        RowSummary.Text = query.Length == 0 ? $"共 {environments.Count} 个环境" : $"找到 {visible.Length} 个环境，共 {environments.Count} 个";
    }

    private async void EmptyAction_Click(object sender, RoutedEventArgs e)
    {
        if (SearchBox.Text.Trim().Length > 0) SearchBox.Clear();
        else await OpenSetupWindowAsync(null);
    }

    private ProfileCardViewModel CreatePersonalCard(RuntimeStatus status)
    {
        var running = status.PersonalRunning;
        return new ProfileCardViewModel
        {
            IdentityKey = PersonalIdentity,
            IsPersonal = true,
            IsRunning = running,
            Eyebrow = "默认 · ChatGPT",
            Title = "个人空间",
            Description = "默认 Codex 工作区，切换账号会影响共用登录的客户端。",
            StatusText = running ? "运行中" : "未运行",
            PrimaryLabel = "AUTHENTICATION",
            PrimaryValue = "ChatGPT Account",
            SecondaryLabel = "CODEX HOME",
            SecondaryValue = "默认账号",
            TertiaryLabel = "ROLE",
            TertiaryValue = "个人全局规则",
            ActionText = running ? "切换到窗口" : "启动 Codex",
            IconGlyph = "P",
            AccentBrush = Brush("#2259CF"),
            AccentSoftBrush = Brush("#EAF2FF"),
            CardBorderBrush = Brush("#DBE3EE"),
            StatusBrush = Brush(running ? "#067357" : "#60718B"),
            StatusBackgroundBrush = Brush(running ? "#E6F7F0" : "#F5F7FA"),
            StatusBorderBrush = Brush(running ? "#B9E7D7" : "#DBE3EE"),
            CanLaunch = true,
            RequiresConfiguration = false
        };
    }

    private ProfileCardViewModel CreateManagedCard(
        ManagedProfileRuntimeStatus profile,
        CodexPackageInfo? package,
        int index, EnvironmentPreferences prefs)
    {
        var registration = profile.Registration;
        var metadata = profile.Metadata;
        var running = profile.Running;
        var authLabel = registration.AuthMode switch
        {
            ProfileAuthMode.ChatGptAccount => "ChatGPT Account",
            ProfileAuthMode.OpenAiApiKey => "OpenAI API Key",
            _ => "Responses Provider"
        };
        var color = registration.AccentColor;
        var options = prefs.For(registration.ProfileId);
        var chat = registration.AuthMode == ProfileAuthMode.ChatGptAccount;
        var requiresConfiguration = profile.Problem is not null || metadata?.AuthConfigured != true;
        var available = !requiresConfiguration && package?.SupportsIsolatedElectronData == true;
        return new ProfileCardViewModel
        {
            IdentityKey = registration.ProfileId,
            AccountVisibility = chat ? Visibility.Visible : Visibility.Collapsed,
            ProfileId = registration.ProfileId,
            IsPersonal = false,
            IsRunning = running,
            Eyebrow = chat ? "隔离 · ChatGPT" : $"隔离 · {authLabel}",
            Title = registration.DisplayName,
            Description = "账号、配置、任务、插件与界面数据均存放在独立目录。",
            StatusText = running
                ? $"运行中 · {profile.RootProcessId}"
                : profile.Problem is not null
                    ? "需要修复"
                    : "未运行",
            PrimaryLabel = "AUTHENTICATION",
            PrimaryValue = authLabel,
            SecondaryLabel = chat ? "账号备注" : "PROVIDER / MODEL",
            SecondaryValue = options.AccountLabel.Length == 0 ? "—" : options.AccountLabel,
            TertiaryLabel = chat ? "全局规则" : "ENDPOINT",
            TertiaryValue = options.RuleMode switch
            {
                RuleMode.Template => prefs.RuleTemplates.GetValueOrDefault(options.RuleSource)?.Name ?? "模板缺失",
                RuleMode.Directory or RuleMode.File => options.RuleSource,
                RuleMode.Inline => "自定义文本",
                RuleMode.None => "未设置",
                _ => "手动管理"
            },
            ActionText = busyIdentity == registration.ProfileId
                ? "正在检查并启动…"
                : running ? "切换到窗口" : requiresConfiguration
                    ? "修复空间配置"
                    : package is null
                        ? "未找到 Codex"
                        : package.SupportsIsolatedElectronData
                            ? "启动 Codex"
                            : "不支持隔离",
            IconGlyph = (index + 1).ToString(),
            AccentBrush = Brush(color),
            AccentSoftBrush = Brush(WithAlpha(color, "28")),
            CardBorderBrush = Brush(WithAlpha(color, "66")),
            StatusBrush = Brush(running ? "#067357" : profile.Problem is not null ? "#B12B3B" : "#60718B"),
            StatusBackgroundBrush = Brush(running ? "#E6F7F0" : "#F5F7FA"),
            StatusBorderBrush = Brush(running ? "#B9E7D7" : "#DBE3EE"),
            CanLaunch = available,
            RequiresConfiguration = requiresConfiguration
        };
    }

    private void SetBusy(bool busy, string? identity)
    {
        isBusy = busy;
        busyIdentity = identity;
        ProfileCards.IsEnabled = !busy;
        AccountsPage.IsEnabled = !busy;
        UsageButton.IsEnabled = !busy && usageQuery == null;
        EmptyAction.IsEnabled = !busy;
        RefreshButton.IsEnabled = !busy;
        NewProfileButton.IsEnabled = !busy;
    }

    private void Coordinator_ProgressChanged(object? sender, LaunchProgress progress)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (isBusy)
            {
                IsolationStateText.Text = progress.Message;
            }
        });
    }

    private Task<bool> ShowParallelDialogAsync(string targetName)
    {
        DialogTarget.Visibility = Visibility.Collapsed;
        ParallelHint.Visibility = Visibility.Visible;
        DialogIconTile.Background = Brush("#EAF2FF");
        DialogIcon.Stroke = Brush("#2259CF");
        DialogIcon.Data = Geometry.Parse("M4,5 H13 V14 H4 Z M11,17 V19 H20 V10 H16");
        DialogCancel.Content = "保持单开";
        DialogConfirm.Content = "并行启动";
        DialogConfirm.Background = Brush("#2259CF");
        DialogTitleText.Text = $"启动 {targetName} 需要并行模式";
        DialogBodyText.Text = "已有其他 Codex 实例正在运行。并行模式不会关闭或复用现有窗口；各隔离空间仍使用独立账号与数据目录。";
        return ShowConfirmationAsync();
    }

    private Task<bool> ShowCloseDialogAsync(string name, int pid, bool force)
    {
        if (!IsVisible || exitRequested) return Task.FromResult(false);
        ParallelHint.Visibility = Visibility.Collapsed;
        DialogTarget.Visibility = Visibility.Visible;
        DialogName.Text = name;
        DialogName.ToolTip = name;
        DialogPid.Text = $"PID {pid}";
        DialogIconTile.Background = Brush(force ? "#FEE8E8" : "#FFF2E2");
        DialogIcon.Stroke = Brush(force ? "#BC303A" : "#B45309");
        DialogIcon.Data = Geometry.Parse("M12,3 V11 M7,6 A8.5,8.5 0 1 0 17,6");
        DialogTitleText.Text = force ? "强制退出此环境？" : "关闭此环境？";
        DialogBodyText.Text = force ? "此环境仍在运行。强制退出会中断任务，未保存的内容可能丢失。"
            : "正在执行的任务可能中断，请先保存工作。其他环境将继续运行。";
        DialogCancel.Content = "取消";
        DialogConfirm.Content = force ? "强制退出" : "关闭环境";
        DialogConfirm.Background = Brush(force ? "#BC303A" : "#2259CF");
        return ShowConfirmationAsync();
    }

    private Task<bool> ShowConfirmationAsync()
    {
        dialogCompletion?.TrySetResult(false);
        dialogCompletion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        WorkspaceContent.IsEnabled = false;
        DialogOverlay.Visibility = Visibility.Visible;
        DialogCancel.Focus();
        DialogOverlay.Opacity = 0;
        DialogOverlay.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
        return dialogCompletion.Task;
    }

    private void DialogOverlay_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Escape) return;
        e.Handled = true;
        CompleteDialog(false);
    }

    private void DialogCancelButton_Click(object sender, RoutedEventArgs e) => CompleteDialog(false);

    private void DialogConfirmButton_Click(object sender, RoutedEventArgs e) => CompleteDialog(true);

    private void CompleteDialog(bool result)
    {
        DialogOverlay.Visibility = Visibility.Collapsed;
        WorkspaceContent.IsEnabled = true;
        dialogCompletion?.TrySetResult(result);
        dialogCompletion = null;
    }

    private void ParallelToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (ParallelSummaryText is null)
        {
            return;
        }

        var allow = ParallelToggle.IsChecked == true;
        if (persistMode)
        {
            try { EnvironmentPreferences.Update(coordinator.Paths, prefs => prefs.AllowParallel = allow); }
            catch (Exception ex)
            {
                persistMode = false;
                ParallelToggle.IsChecked = !allow;
                persistMode = true;
                ShowToast(ex.Message, true);
                return;
            }
        }
        ParallelSummaryText.Text = allow
            ? "多开 · 允许多个独立空间同时运行"
            : "单开 · 保留正在运行的实例";
        ParallelSummaryText.Foreground = Brush(ParallelToggle.IsChecked == true ? "#2259CF" : "#60718B");
    }

    private void Environment_Click(object sender, RoutedEventArgs e)
    {
        if (isBusy || sender is not FrameworkElement { DataContext: ProfileCardViewModel { ProfileId: { } id } card }) return;
        try
        {
            var editor = new EnvironmentWindow(coordinator.CreateProfileScope(id), id, card.Title);
            editor.Finished += async target =>
            {
                Drawer.Visibility = Visibility.Collapsed;
                DrawerContent.Child = null;
                WorkspaceContent.IsEnabled = true;
                statusTimer.Start();
                await RefreshStatusAsync(false);
                LoadSection();
                if (target != null) await TryLaunchAsync(card);
            };
            statusTimer.Stop();
            WorkspaceContent.IsEnabled = false;
            DrawerContent.Child = editor;
            Drawer.Visibility = Visibility.Visible;
        }
        catch (Exception ex) { ShowToast(ex.Message, true); }
    }

    private async Task<bool> OpenSetupWindowAsync(string? profileId)
    {
        if (isBusy)
        {
            return false;
        }

        statusTimer.Stop();
        try
        {
            var window = new WorkProfileSetupWindow(coordinator, profileId)
            {
                Owner = this
            };
            window.ShowDialog();
            await RefreshStatusAsync(false);
            if (Nav.SelectedIndex == 2) LoadSection();
            return window.Completed;
        }
        finally
        {
            statusTimer.Start();
        }
    }

    private async void ShowToast(string message, bool error)
    {
        toastCancellation?.Cancel();
        toastCancellation?.Dispose();
        toastCancellation = new CancellationTokenSource();
        var token = toastCancellation.Token;
        ToastText.Text = message;
        ToastDot.Fill = Brush(error ? "#B12B3B" : "#067357");
        ToastHost.BorderBrush = Brush(error ? "#F4C2C7" : "#B7C7DE");
        ToastHost.Visibility = Visibility.Visible;
        ToastHost.Opacity = 0;
        ToastHost.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));

        try
        {
            await Task.Delay(error ? 6200 : 3400, token);
            var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(220));
            fade.Completed += (_, _) => ToastHost.Visibility = Visibility.Collapsed;
            ToastHost.BeginAnimation(OpacityProperty, fade);
        }
        catch (OperationCanceledException)
        {
            // Replaced by a newer message.
        }
    }

    private static SolidColorBrush Brush(string color) =>
        new((Color)ColorConverter.ConvertFromString(color));

    private static string WithAlpha(string color, string alpha) =>
        color.Length == 7 ? $"#{alpha}{color[1..]}" : color;

}
