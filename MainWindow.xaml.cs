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

public partial class MainWindow : Window
{
    private const string PersonalIdentity = "personal";

    private readonly ProfileCoordinator coordinator;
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
    private List<ProfileCardViewModel> environments = [];
    private string? busyIdentity;

    public MainWindow(ProfileCoordinator coordinator, string? previewOutput = null)
    {
        this.coordinator = coordinator;
        this.previewOutput = string.IsNullOrWhiteSpace(previewOutput) ? null : previewOutput;
        InitializeComponent();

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
        LoadWallpaper();
        RootContent.BeginAnimation(
            OpacityProperty,
            new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(420))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });

        try
        {
            ParallelToggle.IsChecked = EnvironmentPreferences.Read(coordinator.Paths).AllowParallel;
            persistMode = previewOutput is null;
        }
        catch (Exception ex) { ShowToast(ex.Message, true); }
        await RefreshStatusAsync(false);
        if (previewOutput is null)
        {
            try
            {
                if ((await Task.Run(coordinator.GetProfiles)).Count == 0)
                {
                    await OpenSetupWindowAsync(null);
                }
            }
            catch (Exception exception)
            {
                ShowToast(exception.Message, true);
            }
        }

        statusTimer.Start();
        if (previewOutput is not null)
        {
            statusTimer.Stop();
            await Task.Delay(700);
            WindowPreviewCapture.Save(this, previewOutput);
            Close();
        }
    }

    private async void QueryUsage_Click(object sender, RoutedEventArgs e)
    {
        if (usageQuery is not null) return;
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
                var lines = item.Split(Environment.NewLine, 2);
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
        }
    }

    private void CloseUsage_Click(object sender, RoutedEventArgs e) => CloseUsage();

    private void CloseUsage()
    {
        usageQuery?.Cancel();
        UsageOverlay.Visibility = Visibility.Collapsed;
        UsageCards.Children.Clear();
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
        if (exitRequested || previewOutput is not null)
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

    private async void SwitchAccount_Click(object sender, RoutedEventArgs e)
    {
        if (isBusy || sender is not FrameworkElement { DataContext: ProfileCardViewModel card }) return;
        if (usageQuery != null) { ShowToast("请先结束额度查询。", true); return; }
        SetBusy(true, null);
        var launch = false;
        try
        {
            accountTarget = card.IsPersonal ? AccountVault.Personal : card.ProfileId!;
            var vault = await Task.Run(coordinator.ListAccounts);
            if (!IsVisible || exitRequested) return;
            if (vault.Blocked.TryGetValue(accountTarget, out var reason)) throw new InvalidOperationException(reason);
            accountList = vault;
            var current = vault.Accounts.SingleOrDefault(a => a.EnvironmentId == accountTarget);
            DialogTitleText.Text = "切换账号";
            DialogCard.Width = 510;
            DialogIconTile.Background = Brush("#EAF2FF");
            DialogIcon.Stroke = Brush("#2259CF");
            DialogIcon.Data = Geometry.Parse("M3,8 H21 L17,4 M21,16 H3 L7,20");
            ParallelHint.Visibility = Visibility.Collapsed;
            DialogTarget.Visibility = Visibility.Collapsed;
            AccountPanel.Visibility = Visibility.Visible;
            CurrentAccount.Text = $"{card.Title}    ·    {current?.Alias ?? "未登录"}";
            CurrentAccount.ToolTip = CurrentAccount.Text;
            foreach (var a in vault.Accounts.Where(x => x != current))
            {
                var location = a.EnvironmentId is null ? "账号库" : vault.Names[a.EnvironmentId];
                AccountChoices.Items.Add(new ComboBoxItem { Content = $"{a.Alias}   ·   {location}", Tag = a.Fingerprint });
            }
            if (current != null) AccountChoices.Items.Add(new ComboBoxItem { Content = "存回账号库，留空此环境" });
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
            await Task.Run(() => coordinator.SwitchAccount(vault, key, accountTarget));
            launch = key != null && LaunchAfterSwitch.IsChecked == true && IsVisible;
            ShowToast(key == null ? "账号已加密存回本机" : "已切换登录文件，实际登录状态以 Codex 为准", false);
        }
        catch (Exception ex) { ShowToast(ex.Message, true); }
        finally
        {
            accountList = null;
            AccountChoices.Items.Clear();
            CurrentAccount.Text = "";
            CurrentAccount.ToolTip = null;
            AccountPanel.Visibility = Visibility.Collapsed;
            DialogCard.Width = 418;
            DialogConfirm.IsEnabled = true;
            SetBusy(false, null);
            await RefreshStatusAsync(false);
        }
        if (launch) await TryLaunchAsync(card);
    }

    private void AccountChoiceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (accountList is not { } vault || AccountChoices.SelectedItem is not ComboBoxItem item) return;
        var account = vault.Accounts.SingleOrDefault(a => a.Fingerprint == item.Tag as string);
        var source = account?.EnvironmentId;
        var current = vault.Accounts.SingleOrDefault(a => a.EnvironmentId == accountTarget);
        DialogConfirm.Content = account == null ? "存回账号库" : "确认切换";
        LaunchAfterSwitch.Visibility = account == null ? Visibility.Collapsed : Visibility.Visible;
        var message = source != null ? $"切换后「{vault.Names[source]}」将留空。" : "";
        if (current != null) message += "当前账号将加密存回本机账号库。";
        message += "聊天记录和规则保留在各自环境。请先关闭相关 Codex 和命令行会话。";
        if (accountTarget == AccountVault.Personal || source == AccountVault.Personal)
            message += "此操作会改变个人空间及共用该登录的客户端。";
        DialogBodyText.Text = message;
    }

    private async void CloseEnvironment_Click(object sender, RoutedEventArgs e)
    {
        if (isBusy || (sender as FrameworkElement)?.DataContext is not ProfileCardViewModel { IsRunning: true } card)
            return;
        SetBusy(true, null);
        try
        {
            var id = card.IsPersonal ? null : card.ProfileId ??
                throw new InvalidOperationException("环境标识无效，请刷新。");
            var target = await Task.Run(() => coordinator.FindCloseTarget(id));
            if (target is null) throw new InvalidOperationException("环境已退出或无法核实进程归属。");
            if (!await ShowCloseDialogAsync(card.Title, target.ProcessId, false)) return;

            if (!await Task.Run(() => coordinator.CloseEnvironmentAsync(id, target, false)))
            {
                if (!await ShowCloseDialogAsync(card.Title, target.ProcessId, true)) return;
                if (!await Task.Run(() => coordinator.CloseEnvironmentAsync(id, target, true)))
                    throw new InvalidOperationException("未能确认进程退出，请刷新状态。");
            }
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

    private async Task TryLaunchAsync(ProfileCardViewModel card)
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
            ShowToast(exception.Message, true);
        }
        finally
        {
            SetBusy(false, null);
        }

        if (outcome is not null && !outcome.BlockedByOtherChannel)
        {
            await RefreshStatusAsync(false);
        }

        if (outcome?.BlockedByOtherChannel == true && await ShowParallelDialogAsync(card.Title))
        {
            ParallelToggle.IsChecked = true;
            if (ParallelToggle.IsChecked == true) await TryLaunchAsync(card);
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

    private async void RefreshButton_Click(object sender, RoutedEventArgs e) =>
        await RefreshStatusAsync(true);

    private async Task RefreshStatusAsync(bool notify)
    {
        if (isBusy)
        {
            return;
        }

        try
        {
            var status = await Task.Run(coordinator.GetStatus);
            RenderStatus(status);
            if (notify)
            {
                ShowToast("运行状态与隔离边界已刷新。", false);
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
        environments = cards;
        FilterEnvironments();

        PackageVersionText.Text = status.Package is null
            ? "未找到 Codex"
            : $"Codex  {status.Package.PackageVersion}  ·  x64";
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
            $"{card.Title} {card.SecondaryValue} {card.TertiaryValue} {card.Eyebrow}"
                .Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        ProfileCards.ItemsSource = visible;
        var empty = visible.Length == 0;
        EmptyPanel.Visibility = empty || environments.Count == 1 && query.Length == 0
            ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Text = empty ? "没有匹配的环境" : "添加第一个隔离环境";
        EmptyDetail.Text = empty ? "试试环境名称、账号备注或规则目录。" : "每个环境可以单独登录 ChatGPT，使用自己的规则库和配置。";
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
            Description = "主账号与默认 Codex Home；多开器不会改写这里的认证或配置。",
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

    private async void Environment_Click(object sender, RoutedEventArgs e)
    {
        if (isBusy || sender is not FrameworkElement { DataContext: ProfileCardViewModel { ProfileId: { } id } card }) return;
        statusTimer.Stop();
        try
        {
            var window = new EnvironmentWindow(coordinator.CreateProfileScope(id), id, card.Title) { Owner = this };
            window.ShowDialog();
            await RefreshStatusAsync(false);
            if (window.LaunchId is { } target)
            {
                var selected = environments.FirstOrDefault(x => x.ProfileId == target);
                if (selected != null) await TryLaunchAsync(selected);
                else ShowToast("来源环境已移除。", true);
            }
        }
        catch (Exception ex) { ShowToast(ex.Message, true); }
        finally { statusTimer.Start(); }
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
