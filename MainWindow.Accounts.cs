using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CodexChannelLauncher.Core;

namespace CodexChannelLauncher;

public partial class MainWindow
{
    private AccountDirectory? directory;
    private List<AccountRow> accountRows = [];
    private bool readingAccounts;
    private AccountEntry? editingAccount;
    private (string Target, string Previous, string[] Keep, AccountEntry? Requested)? pendingAssignment;
    private IReadOnlyDictionary<string, (string Fingerprint, string Name)> liveLogins =
        new Dictionary<string, (string, string)>();

    private void WorkspaceContent_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) UpdateAccountLayout();
    }

    private void UpdateAccountLayout()
    {
        var compact = Nav.SelectedIndex == 1 && WorkspaceContent.ActualWidth < 1070;
        if ((Nav.Tag as string == "Compact") == compact) return;
        Nav.Tag = compact ? "Compact" : null;
        SidebarColumn.Width = new GridLength(compact ? 78 : 198);
        Sidebar.Padding = compact ? new Thickness(7, 20, 7, 16) : new Thickness(14, 20, 14, 16);
        SidebarBrand.Margin = compact ? new Thickness(14, 0, 0, 24) : new Thickness(8, 0, 0, 32);
        SidebarTitle.Visibility = SidebarFooter.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        PageBody.Margin = compact ? new Thickness(12, 16, 12, 16) : new Thickness(28, 20, 24, 20);
        foreach (ListBoxItem item in Nav.Items)
        {
            var stack = (StackPanel)item.Content;
            stack.Orientation = compact ? Orientation.Vertical : Orientation.Horizontal;
            stack.HorizontalAlignment = compact ? HorizontalAlignment.Center : HorizontalAlignment.Left;
            var label = (TextBlock)stack.Children[1];
            label.Margin = compact ? new Thickness(0, 3, 0, 0) : new Thickness(13, 0, 0, 0);
            if (compact) label.FontSize = 12;
            else label.ClearValue(FontSizeProperty);
        }
        AccountGrid.Columns[1].Width = compact ? 64 : 76;
        AccountGrid.Columns[3].Width = compact ? 90 : 100;
        AccountGrid.Columns[6].Width = compact ? 134 : 146;
    }

    private sealed record EnvironmentOption(string Id, string Label, string Description);

    private sealed class AccountRow(AccountEntry entry) : INotifyPropertyChanged
    {
        internal AccountEntry Entry { get; } = entry;
        public event PropertyChangedEventHandler? PropertyChanged;
        public string Name => Entry.Account.Length == 0 ? DetectedName : Entry.Account;
        public string DetectedName => Entry.DetectedName.EndsWith($" · {Entry.Fingerprint[..6]}", StringComparison.Ordinal)
            ? Entry.DetectedName[..^9] : Entry.DetectedName;
        public string IdentityHint => Entry.Account.Length == 0 ? Entry.DetectedName : $"{Entry.Account}\n识别账号  {Entry.DetectedName}";
        public string PasswordLabel => Entry.HasPassword ? "••••••" : "未设置";
        public string Note => Entry.Note.Length == 0 ? "—" : Entry.Note;
        public int StatusIndex => (int)Entry.Status;
        public string StatusForeground => Entry.Status switch
        {
            AccountStatus.Normal => "#057452", AccountStatus.Banned => "#BD3546",
            AccountStatus.Expired => "#A15908", _ => "#55657B"
        };
        public string StatusBackground => Entry.Status switch
        {
            AccountStatus.Normal => "#E2F6EF", AccountStatus.Banned => "#FFEBEF",
            AccountStatus.Expired => "#FFF3DE", _ => "#EDF1F6"
        };
        public string Location => Entry.Unavailable != null ? HasConflict ? "重复登录" : "需要重新登录" :
            Entry.EnvironmentId == null ? "账号库 · 待选择" : $"已分配  ·  {Entry.Fingerprint[..6]}";
        public string LocationBrush => Entry.Unavailable != null ? "#A15908" : Entry.EnvironmentId == null ? "#60718B" : "#2259CF";
        public required EnvironmentOption Selected { get; init; }
        public required IReadOnlyList<EnvironmentOption> Options { get; init; }
        public bool HasConflict => Selected.Id == "@duplicate";
        public bool CanChoose => (HasConflict || Entry.CanAssign) && Options.Count > 1;
        public string PickHint => HasConflict ? "选择要退出重复登录的环境，其他环境保持不变" : Entry.Unavailable ??
            (Entry.Status != AccountStatus.Normal ? "请先将账号恢复为正常" :
            !CanChoose ? "暂无其他可分配环境" : Selected.Description);
        public string Quota { get; private set; } = "";
        public string QuotaHint { get; private set; } = "";
        public string QuotaDetail { get; private set; } = "";
        public bool HasEnvironment => Entry.CanRelease;
        public bool IsRunning { get; private set; }
        public string ActionHint => IsRunning ? $"停止「{Selected.Label}」的 Codex，保留账号登录" : $"启动「{Selected.Label}」的 Codex";

        internal void SetRunning(bool running)
        {
            if (IsRunning == running) return;
            IsRunning = running;
            PropertyChanged?.Invoke(this, new(nameof(IsRunning)));
            PropertyChanged?.Invoke(this, new(nameof(ActionHint)));
        }

        internal void ShowUsage(UsageSnapshot? usage, string? message = null)
        {
            Quota = message ?? (usage == null ? (HasEnvironment ? "待查询" : "—") :
                usage.Windows.Length == 0 ? "未获取" :
                string.Join("  ", usage.Windows.Select(w => $"{w.Remaining:0.#}%")));
            QuotaHint = message != null ? "" : usage == null ? (HasEnvironment ? "点击刷新" :
                HasConflict ? "解除重复后可查" : Entry.Unavailable != null ? "登录后可查" : "分配后可查") :
                !HasEnvironment ? $"上次 {usage.CheckedAt:HH:mm}" : usage.Windows.Length == 0 ? "悬停查看详情" :
                string.Join(" / ", usage.Windows.Select(w => w.Label.Replace(" ", "")));
            QuotaDetail = message ?? (usage == null ? Entry.Unavailable ?? (HasEnvironment ? "查询当前账号额度" : "请先将账号分配到环境并完成登录") :
                $"{usage.Plan}  {usage.CheckedAt:MM-dd HH:mm} 更新\n{usage.Details}");
            PropertyChanged?.Invoke(this, new(nameof(Quota)));
            PropertyChanged?.Invoke(this, new(nameof(QuotaHint)));
            PropertyChanged?.Invoke(this, new(nameof(QuotaDetail)));
        }
    }

    private void UpdateAccountRunningStates()
    {
        if (accountRows.Count == 0) return;
        var running = environments.Where(card => card.IsRunning)
            .Select(card => card.ProfileId ?? AccountVault.Personal).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var row in accountRows)
            row.SetRunning(row.Entry.EnvironmentId is { } id && running.Contains(id));
    }

    private async void AccountEnvironment_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: AccountRow { HasEnvironment: true } row } ||
            !CanEdit(row) || row.Entry.EnvironmentId is not { } id) return;
        var stop = row.IsRunning;
        SetBusy(true, null);
        try
        {
            var vault = await Task.Run(coordinator.ListAccounts);
            if (!IsVisible || exitRequested || !accountRows.Contains(row)) return;
            if (vault.Blocked.ContainsKey(id) || !vault.Accounts.Any(a =>
                a.EnvironmentId == id && a.Fingerprint == row.Entry.Fingerprint))
            {
                ShowToast("账号绑定已变化，请刷新账号后重试。", true);
                return;
            }
        }
        catch (Exception ex) { ShowToast(ex.Message, true); return; }
        finally { SetBusy(false, null); }

        var card = environments.FirstOrDefault(c => (c.ProfileId ?? AccountVault.Personal) == id);
        if (card == null || card.AccountVisibility != Visibility.Visible || card.IsRunning != stop)
        {
            ShowToast("环境状态已变化，请刷新后重试。", true);
            return;
        }
        if (stop) await CloseEnvironmentAsync(card);
        else if (card.RequiresConfiguration) await OpenSetupWindowAsync(card.ProfileId);
        else await TryLaunchAsync(card);
    }

    private async void AccountUsage_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: AccountRow row })
            await RefreshAccountUsageAsync(row);
    }

    private void LeaveAccountsPage()
    {
        if (AccountsPage.Visibility == Visibility.Visible) usageQuery?.Cancel();
        readingAccounts = false;
        directory = null;
        accountRows.Clear();
        AccountGrid.ItemsSource = null;
        RefreshButton.IsEnabled = !isBusy;
        UsageButton.IsEnabled = !isBusy && usageQuery == null;
    }

    private void ShowAccountError(string message)
    {
        AccountGrid.ItemsSource = null;
        directory = null;
        accountRows.Clear();
        AccountWarning.Visibility = Visibility.Collapsed;
        AccountEmptyTitle.Text = "无法刷新账号";
        AccountEmptyDetail.Text = message;
        AccountEmpty.Visibility = Visibility.Visible;
        AccountCount.Text = "";
        AccountMessage.Text = "请检查登录状态，再点击「刷新账号」";
        UsageButton.IsEnabled = false;
    }

    private async Task LoadAccountTableAsync(int revision, bool manual)
    {
        readingAccounts = true;
        ConflictActions.IsEnabled = AccountGrid.IsEnabled = AccountFilters.IsEnabled = RefreshButton.IsEnabled = UsageButton.IsEnabled = false;
        AccountMessage.Text = "正在同步个人空间和所有 ChatGPT 环境…";
        if (directory == null)
        {
            AccountEmptyTitle.Text = "正在读取账号";
            AccountEmptyDetail.Text = "";
            AccountEmpty.Visibility = Visibility.Visible;
            AccountCount.Text = "";
            AccountWarning.Visibility = Visibility.Collapsed;
        }
        var previous = directory?.Entries.Select(x => x.Fingerprint).ToHashSet();
        var selectedKey = (AccountGrid.SelectedItem as AccountRow)?.Entry.Fingerprint;
        try
        {
            await RefreshStatusAsync(false);
            if (revision != pageRevision) return;
            var (data, logins) = await Task.Run(coordinator.RefreshAccountView);
            if (revision != pageRevision) return;
            directory = data;
            liveLogins = logins;
            ApplyLoginNames(logins);
            foreach (var card in environments)
                if (card.AccountVisibility == Visibility.Visible)
                {
                    var id = card.ProfileId ?? AccountVault.Personal;
                    card.AccountText = aliases.GetValueOrDefault(id) ??
                        (data.Blocked.ContainsKey(id) ? "暂未识别登录" : "未登录");
                }
            ProfileCards.Items.Refresh();
            var options = data.Environments.Where(p => !data.Blocked.ContainsKey(p.Key) || logins.ContainsKey(p.Key))
                .Select(p => new EnvironmentOption(p.Key, p.Value + (data.Blocked.ContainsKey(p.Key) ? " · 重复登录" : ""),
                    logins.TryGetValue(p.Key, out var occupant) ? $"{p.Value}  ·  {occupant.Name}" : $"{p.Value}  ·  空闲")).ToList();
            var idle = new EnvironmentOption("", "选择环境", "选择个人空间或隔离环境");
            var resolve = new EnvironmentOption("@duplicate", "处理重复", "选择需要退出登录的环境");
            var idleOptions = options.Prepend(idle).ToList();
            var assignedOptions = options.Prepend(new EnvironmentOption("", "取出到账号库", "存回账号库，清空当前环境")).ToList();
            var byId = options.ToDictionary(x => x.Id);
            var duplicates = options.Where(o => data.Blocked.ContainsKey(o.Id)).ToLookup(o => logins[o.Id].Fingerprint);
            accountRows = data.Entries.Select(entry =>
            {
                var conflict = duplicates.Contains(entry.Fingerprint);
                var selected = conflict ? resolve : byId.GetValueOrDefault(entry.EnvironmentId ?? "") ?? idle;
                var choices = conflict ? duplicates[entry.Fingerprint].Prepend(resolve).ToList() :
                    entry.EnvironmentId == null ? idleOptions : assignedOptions;
                var row = new AccountRow(entry) { Options = choices, Selected = selected };
                row.ShowUsage(usageByEnvironment.ForAccount(entry.Fingerprint));
                return row;
            }).ToList();
            UpdateAccountRunningStates();
            if (pendingAssignment is { } pending &&
                (!data.Environments.ContainsKey(pending.Target) ||
                pending.Keep.Any(id => !logins.TryGetValue(id, out var other) || other.Fingerprint != pending.Previous) ||
                (logins.TryGetValue(pending.Target, out var current) && current.Fingerprint != pending.Previous)))
            {
                pendingAssignment = null;
                ShowToast("环境或登录已变化，本次分配已取消，未覆盖任何登录。", true);
            }
            UpdateAccountWarning();
            FilterAccountRows();
            var added = previous == null ? 0 : data.Entries.Count(a => !previous.Contains(a.Fingerprint));
            var visible = AccountGrid.Items.OfType<AccountRow>();
            var focus = manual && previous != null
                ? visible.FirstOrDefault(row => !previous.Contains(row.Entry.Fingerprint)) : null;
            focus ??= visible.FirstOrDefault(row => row.Entry.Fingerprint == selectedKey);
            if (focus != null)
            {
                AccountGrid.SelectedItem = focus;
                AccountGrid.ScrollIntoView(focus);
            }
            AccountMessage.Text = manual ? $"{DateTime.Now:HH:mm:ss} 已刷新   ·   新增 {added} 个账号" :
                "取出后登录保存在本机，规则和对话留在各自环境";
            if (manual && added != 0 && (AccountFilter.SelectedIndex > 1 || !string.IsNullOrWhiteSpace(AccountSearch.Text)))
                AccountMessage.Text += "   ·   可清除筛选查看";
        }
        finally
        {
            if (revision == pageRevision)
            {
                readingAccounts = false;
                ConflictActions.IsEnabled = AccountGrid.IsEnabled = AccountFilters.IsEnabled = RefreshButton.IsEnabled = true;
                UsageButton.IsEnabled = directory != null && usageQuery == null;
            }
        }
        if (manual && revision == pageRevision && pendingAssignment != null)
            await ContinuePendingAssignmentAsync();
    }

    private void AccountFilter_Changed(object sender, SelectionChangedEventArgs e) => FilterAccountRows();
    private void AccountSearch_Changed(object sender, TextChangedEventArgs e) => FilterAccountRows();

    private void FilterAccountRows()
    {
        if (AccountSearchHint == null) return;
        var search = AccountSearch.Text.Trim();
        AccountSearchHint.Visibility = AccountSearch.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (directory == null) return;
        var filter = AccountFilter.SelectedIndex;
        var visible = accountRows.Where(row =>
            (filter == 1 || row.StatusIndex == (filter > 1 ? filter - 1 : 0)) &&
            (search.Length == 0 || $"{row.IdentityHint} {row.Note} {row.Selected.Label} {row.Location} {row.Entry.Unavailable}"
                .Contains(search, StringComparison.OrdinalIgnoreCase))).ToList();
        AccountGrid.ItemsSource = visible;
        AccountCount.Text = $"显示 {visible.Count} / {accountRows.Count}   ·   在库待选 {visible.Count(x => x.Entry.EnvironmentId == null && x.Entry.CanAssign)}";
        AccountEmpty.Visibility = visible.Count != 0 ? Visibility.Collapsed : Visibility.Visible;
        AccountEmptyTitle.Text = accountRows.Count == 0 ? "还没有账号" : "没有符合条件的账号";
        AccountEmptyDetail.Text = accountRows.Count == 0 ?
            "在个人空间或隔离环境中登录 ChatGPT，然后点击「刷新账号」。" : "清空搜索内容，或将右上角的状态切换为「全部状态」。";
    }

    private void RowPicker_Wheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not ComboBox { IsDropDownOpen: false } picker ||
            VisualTreeHelper.GetParent(picker) is not UIElement parent) return;
        e.Handled = true;
        parent.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
            { RoutedEvent = MouseWheelEvent, Source = parent });
    }

    private void RowPicker_KeyDown(object sender, KeyEventArgs e)
    {
        if (sender is ComboBox { IsDropDownOpen: false } picker && e.Key is Key.Down or Key.Up or Key.Home or Key.End or Key.Space)
        {
            picker.IsDropDownOpen = true;
            e.Handled = true;
        }
    }

    private async void EnvironmentChoice_Closed(object sender, EventArgs e)
    {
        if (sender is not ComboBox { DataContext: AccountRow row, SelectedItem: EnvironmentOption target } picker ||
            target == row.Selected) return;
        picker.GetBindingExpression(ComboBox.SelectedItemProperty)?.UpdateTarget();
        if (!row.CanChoose || target.Id == "@duplicate") return;
        if (target.Id != "") await AssignAccountAsync(row, target.Id, false);
        else if (row.Entry.EnvironmentId != null) await AssignAccountAsync(row, row.Entry.EnvironmentId, true);
    }

    private async void ReleaseAccount_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: AccountRow row } && row.Entry.EnvironmentId != null)
            await AssignAccountAsync(row, row.Entry.EnvironmentId, true);
    }

    private async Task AssignAccountAsync(AccountRow row, string id, bool release)
    {
        if (directory == null || readingAccounts || isBusy || usageQuery != null || !accountRows.Contains(row)) return;
        var target = environments.FirstOrDefault(x => (x.ProfileId ?? AccountVault.Personal) == id);
        if (target == null) { ShowToast("环境有变化，请先刷新账号。", true); return; }
        await SwitchAsync(target, row.Entry, release);
    }

    private bool BeginConflictResolution(string target, AccountEntry? requested,
        IReadOnlyDictionary<string, (string Fingerprint, string Name)> logins)
    {
        if (!logins.TryGetValue(target, out var current)) return false;
        var keep = logins.Where(p => p.Key != target && p.Value.Fingerprint == current.Fingerprint)
            .Select(p => p.Key).ToArray();
        if (keep.Length == 0) return false;
        pendingAssignment = (target, current.Fingerprint, keep, requested is { CanAssign: true } ? requested : null);
        if (Nav.SelectedIndex != 1) Nav.SelectedIndex = 1;
        else UpdateAccountWarning();
        return true;
    }

    private void UpdateAccountWarning()
    {
        if (directory is not { } data) return;
        var conflicts = data.Blocked.Keys.Where(liveLogins.ContainsKey).ToArray();
        var messages = data.Blocked.Where(pair => !liveLogins.ContainsKey(pair.Key))
            .Select(pair => $"{data.Environments[pair.Key]} · {pair.Value}").ToList();
        if (conflicts.Length != 0)
            messages.Insert(0, $"重复登录涉及「{string.Join("、", conflicts.Select(id => data.Environments[id]))}」。请选择要换号的环境，其他环境保留登录。");
        ConflictActions.Visibility = Visibility.Collapsed;
        if (pendingAssignment is { } pending && data.Environments.TryGetValue(pending.Target, out var title))
        {
            var other = string.Join("、", pending.Keep.Select(id => data.Environments.GetValueOrDefault(id, "原环境")));
            var next = pending.Requested == null ? "完成后点「刷新继续」" : $"点「刷新继续」后确认分配 {pending.Requested.Name}";
            var instruction = liveLogins.ContainsKey(pending.Target)
                ? $"只在「{title}」的 Codex 内退出登录，保留「{other}」的登录。"
                : $"「{title}」已退出登录，保留「{other}」的登录。";
            if (data.Blocked.TryGetValue(pending.Target, out var reason) && !liveLogins.ContainsKey(pending.Target))
                instruction = $"「{title}」{reason}";
            messages.Clear();
            messages.Add($"{instruction}\n{next}。");
            ConflictActions.Visibility = Visibility.Visible;
            OpenConflictTarget.Content = TargetRunning(pending.Target) ? "进入环境" : "打开环境";
            OpenConflictTarget.ToolTip = $"打开或切换到「{title}」";
        }
        AccountWarning.Visibility = messages.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        AccountWarningText.Text = string.Join("\n", messages);
        AccountWarningText.ToolTip = AccountWarningText.Text;
        bool TargetRunning(string id) => environments.Any(c => (c.ProfileId ?? AccountVault.Personal) == id && c.IsRunning);
    }

    private void CancelAssignment_Click(object sender, RoutedEventArgs e)
    {
        pendingAssignment = null;
        UpdateAccountWarning();
    }

    private async void OpenConflictTarget_Click(object sender, RoutedEventArgs e)
    {
        if (isBusy || readingAccounts || usageQuery != null || pendingAssignment is not { } pending) return;
        var target = environments.FirstOrDefault(c => (c.ProfileId ?? AccountVault.Personal) == pending.Target);
        if (target == null) { ShowToast("环境已变化，请刷新账号。", true); return; }
        await TryLaunchAsync(target);
    }

    private async Task ContinuePendingAssignmentAsync()
    {
        if (directory is not { } data || pendingAssignment is not { } pending || isBusy || usageQuery != null) return;
        var target = environments.FirstOrDefault(c => (c.ProfileId ?? AccountVault.Personal) == pending.Target);
        if (target == null)
        {
            pendingAssignment = null;
            UpdateAccountWarning();
            ShowToast("保留环境的登录或环境列表已变化，已取消本次操作。", true);
            return;
        }
        if (liveLogins.ContainsKey(pending.Target))
        {
            ShowToast($"「{target.Title}」仍在登录，请在该环境的 Codex 内退出登录。", true);
            return;
        }
        if (data.Blocked.TryGetValue(pending.Target, out var blocked))
        {
            ShowToast(blocked, true);
            return;
        }
        if (pending.Requested == null)
        {
            pendingAssignment = null;
            UpdateAccountWarning();
            ShowToast($"「{target.Title}」已退出登录，可以重新选择账号。", false);
            return;
        }
        var selected = data.Entries.SingleOrDefault(a => a.Fingerprint == pending.Requested.Fingerprint);
        pendingAssignment = null;
        UpdateAccountWarning();
        if (selected is not { CanAssign: true } || selected.EnvironmentId != pending.Requested.EnvironmentId)
        {
            ShowToast("待分配账号的状态或位置已变化，请重新选择。", true);
            return;
        }
        await SwitchAsync(target, selected, keep: pending.Keep, previous: pending.Previous);
    }

    private async void StatusChoice_Closed(object sender, EventArgs e)
    {
        if (sender is not ComboBox { DataContext: AccountRow row } picker ||
            picker.SelectedIndex < 0 || picker.SelectedIndex == row.StatusIndex) return;
        var status = (AccountStatus)picker.SelectedIndex;
        picker.GetBindingExpression(ComboBox.SelectedIndexProperty)?.UpdateTarget();
        if (!CanEdit(row) || directory == null) return;
        SetBusy(true, null);
        try
        {
            var account = row.Entry;
            var revision = directory.Revision;
            await Task.Run(() => coordinator.EditAccount(account.Fingerprint, revision, account.Account, account.Note, status, null));
            NotifyAccountSaved(status);
        }
        catch (Exception ex) { ShowToast(ex.Message, true); }
        finally
        {
            SetBusy(false, null);
            if (Nav.SelectedIndex == 1) LoadSection();
        }
    }

    private bool CanEdit(AccountRow row) => directory != null && !readingAccounts && !isBusy && usageQuery == null &&
        accountRows.Contains(row) && Nav.SelectedIndex == 1;

    private void NotifyAccountSaved(AccountStatus status)
    {
        var hidden = AccountFilter.SelectedIndex != 1 &&
            (int)status != Math.Max(0, AccountFilter.SelectedIndex - 1);
        ShowToast(hidden ? "已保存，切到「全部状态」可查看该账号" : "账号资料已保存", false);
    }

    private async void EditAccount_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: AccountRow row } source || !CanEdit(row) || directory == null) return;
        var account = row.Entry;
        var revision = directory.Revision;
        SetBusy(true, null);
        var refresh = false;
        try
        {
            editingAccount = account;
            DialogTitleText.Text = "编辑账号";
            DialogCard.Width = 496;
            DialogIconTile.Background = Brush("#EAF2FF");
            DialogIcon.Stroke = Brush("#2259CF");
            DialogIcon.Data = Geometry.Parse("M5,16 L16,5 L20,9 L9,20 H5 Z M14,7 L18,11");
            DialogTarget.Visibility = ParallelHint.Visibility = Visibility.Collapsed;
            AccountEditor.Visibility = Visibility.Visible;
            DetectedAccount.Text = $"识别账号  {account.DetectedName}";
            DetectedAccount.ToolTip = account.DetectedName;
            EditAccountName.Text = row.Name;
            EditAccountStatus.SelectedIndex = row.StatusIndex;
            EditNote.Text = account.Note;
            EditPassword.Clear();
            ClearPassword.Visibility = account.HasPassword ? Visibility.Visible : Visibility.Collapsed;
            ClearPassword.IsChecked = false;
            UpdatePasswordHint();
            DialogBodyText.Text = "资料仅在本机加密保存，不会修改 ChatGPT 登录信息。";
            DialogCancel.Content = "取消";
            DialogConfirm.Content = "保存";
            DialogConfirm.Background = Brush("#2259CF");
            var dialog = ShowConfirmationAsync();
            if (source.Tag as string == "password") EditPassword.Focus();
            else if (source.Tag as string == "note") EditNote.Focus();
            else EditAccountName.Focus();
            if (!await dialog) return;
            HidePassword();
            var name = EditAccountName.Text.Trim() == row.DetectedName ? "" : EditAccountName.Text;
            var note = EditNote.Text;
            var status = (AccountStatus)EditAccountStatus.SelectedIndex;
            var password = ClearPassword.IsChecked == true ? "" : EditPassword.Password is { Length: > 0 } value ? value : null;
            refresh = true;
            await Task.Run(() => coordinator.EditAccount(account.Fingerprint, revision, name, note, status, password));
            NotifyAccountSaved(status);
        }
        catch (Exception ex) { ShowToast(ex.Message, true); }
        finally
        {
            HidePassword();
            editingAccount = null;
            EditPassword.Clear();
            EditAccountName.Clear();
            EditNote.Clear();
            DetectedAccount.ToolTip = null;
            DetectedAccount.Text = "";
            AccountEditor.Visibility = Visibility.Collapsed;
            DialogCard.Width = 418;
            SetBusy(false, null);
            if (refresh && Nav.SelectedIndex == 1) LoadSection();
        }
    }

    private void EditAccountName_Changed(object sender, TextChangedEventArgs e)
    {
        if (NameHint != null) NameHint.Visibility = EditAccountName.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ClearPassword_Changed(object sender, RoutedEventArgs e)
    {
        if (EditPassword == null) return;
        HidePassword();
        EditPassword.IsEnabled = ClearPassword.IsChecked != true;
        if (!EditPassword.IsEnabled) EditPassword.Clear();
        UpdatePasswordHint();
    }

    private void EditPassword_Changed(object sender, RoutedEventArgs e) => UpdatePasswordHint();

    private void UpdatePasswordHint()
    {
        if (PasswordHint == null) return;
        using var password = EditPassword.SecurePassword;
        var clear = ClearPassword.IsChecked == true;
        PasswordHint.Text = clear ? "保存后将清除本机密码" :
            editingAccount?.HasPassword == true ? "已保存，留空不修改" : "选填，仅在本机加密保存";
        PasswordHint.Visibility = password.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
        ViewPassword.IsEnabled = !clear && (password.Length > 0 || editingAccount?.HasPassword == true);
    }

    private void DisplayPassword()
    {
        if (editingAccount == null || directory == null || ClearPassword.IsChecked == true) return;
        try
        {
            var typed = EditPassword.Password;
            PasswordText.Text = typed.Length > 0 ? typed : coordinator.ReadSavedPassword(editingAccount.Fingerprint, directory.Revision);
            VisiblePassword.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            HidePassword();
            DialogBodyText.Text = "无法查看密码：" + ex.Message;
        }
    }

    private void HidePassword()
    {
        VisiblePassword.Visibility = Visibility.Collapsed;
        PasswordText.Text = "";
        if (ViewPassword.IsMouseCaptured) ViewPassword.ReleaseMouseCapture();
    }

    private void ViewPassword_Down(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (ViewPassword.CaptureMouse()) DisplayPassword();
    }

    private void ViewPassword_Up(object sender, MouseButtonEventArgs e) => HidePassword();
    private void ViewPassword_Leave(object sender, MouseEventArgs e) => HidePassword();
    private void ViewPassword_LostCapture(object sender, MouseEventArgs e) => HidePassword();

    private void ViewPassword_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Space) return;
        e.Handled = true;
        if (!e.IsRepeat) DisplayPassword();
    }

    private void ViewPassword_KeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space) HidePassword();
    }

    private async Task RefreshAccountUsageAsync(AccountRow? row)
    {
        if (isBusy || readingAccounts || usageQuery != null || directory == null) return;
        var targets = (row == null ? AccountGrid.Items.OfType<AccountRow>() : [row])
            .Where(r => r.HasEnvironment).ToDictionary(r => r.Entry.EnvironmentId!);
        if (targets.Count == 0)
        {
            ShowToast("当前列表没有可查询的已登录账号。", true);
            return;
        }
        using var pending = new CancellationTokenSource();
        usageQuery = pending;
        var selection = targets.ToDictionary(pair => pair.Key, pair => pair.Value.Entry.Fingerprint);
        var done = 0;
        var succeeded = 0;
        UsageButton.Content = "取消查询";
        RefreshButton.IsEnabled = false;
        ConflictActions.IsEnabled = AccountGrid.IsEnabled = false;
        AccountFilters.IsEnabled = false;
        AccountMessage.Text = $"正在刷新额度  0 / {targets.Count}";
        foreach (var target in targets.Values) target.ShowUsage(null, "查询中…");
        try
        {
            await foreach (var item in coordinator.QueryUsageAsync(pending.Token, selection))
            {
                pending.Token.ThrowIfCancellationRequested();
                var target = targets[item.Id];
                if (item.Fingerprint == target.Entry.Fingerprint)
                {
                    usageByEnvironment.Set(item.Id, item.Usage, item.Fingerprint);
                    if (item.Usage.Windows.Length != 0) succeeded++;
                }
                else usageByEnvironment.Invalidate(item.Id);
                target.ShowUsage(item.Usage);
                targets.Remove(item.Id);
                AccountMessage.Text = $"正在刷新额度  {++done} / {selection.Count}";
            }
            AccountMessage.Text = $"已更新 {succeeded} / {selection.Count} 个账号   ·   {DateTime.Now:HH:mm:ss}" +
                (targets.Count != 0 ? "   ·   环境有变化，请刷新账号" : succeeded < done ? "   ·   悬停查看详情" : "");
        }
        catch (OperationCanceledException) when (pending.IsCancellationRequested)
        {
            AccountMessage.Text = $"查询已取消   ·   已更新 {succeeded} 个账号";
        }
        catch (Exception ex) { ShowToast(ex.Message, true); AccountMessage.Text = "查询失败，请重试"; }
        finally
        {
            foreach (var target in targets.Values) target.ShowUsage(usageByEnvironment.ForAccount(target.Entry.Fingerprint));
            usageQuery = null;
            UsageButton.IsEnabled = !isBusy;
            UsageButton.Content = Nav.SelectedIndex == 1 ? "刷新额度" : "查询额度";
            RefreshButton.IsEnabled = !isBusy;
            ConflictActions.IsEnabled = AccountGrid.IsEnabled = true;
            AccountFilters.IsEnabled = true;
            await RefreshStatusAsync(false);
        }
    }
}
