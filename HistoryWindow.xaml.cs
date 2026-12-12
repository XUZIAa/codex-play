using System.Windows;
using System.Windows.Controls;
using CodexChannelLauncher.Core;

namespace CodexChannelLauncher;

public partial class HistoryWindow : Window
{
    private readonly ProfileCoordinator coordinator;
    private readonly ManagedProfileRegistration[] profiles;
    private IReadOnlyList<HistoryItem> items = [];
    public string? SelectedId { get; private set; }

    public HistoryWindow(ProfileCoordinator coordinator, string id)
    {
        this.coordinator = coordinator;
        profiles = coordinator.GetProfiles().ToArray();
        InitializeComponent();
        Scope.Items.Add("全局 · 所有隔离环境");
        foreach (var p in profiles) Scope.Items.Add(p.DisplayName + " · " + p.ProfileDirectoryName);
        var index = Array.FindIndex(profiles, p => p.ProfileId == id);
        if (index < 0) throw new InvalidOperationException("环境已移除。");
        Scope.SelectedIndex = EnvironmentPreferences.Read(coordinator.Paths).HistoryScope == HistoryScope.Global
            ? 0 : index + 1;
    }

    private async void ScopeChanged(object sender, SelectionChangedEventArgs e)
    {
        var index = Scope.SelectedIndex;
        if (index < 0) return;
        Scope.IsEnabled = false;
        items = [];
        Threads.ItemsSource = null;
        Messages.Clear();
        Status.Text = "读取本地索引…";
        try
        {
            var scope = index == 0 ? HistoryScope.Global : HistoryScope.Environment;
            if (IsLoaded) EnvironmentPreferences.Update(coordinator.Paths, data => data.HistoryScope = scope);
            var warnings = new List<string>();
            items = await Task.Run(() => HistoryCatalog.Load(coordinator.Paths,
                index == 0 ? profiles : [profiles[index - 1]], warnings));
            Status.Text = $"{items.Count} 条记录  " + string.Join(" · ", warnings);
            Filter();
        }
        catch (Exception ex) { Status.Text = ex.Message; }
        finally { Scope.IsEnabled = true; }
    }

    private void SearchChanged(object sender, TextChangedEventArgs e) => Filter();
    private void Filter() => Threads.ItemsSource = items.Where(x =>
        (x.ToString() + x.Id).Contains(Search.Text.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();

    private async void ThreadChanged(object sender, SelectionChangedEventArgs e)
    {
        Messages.Clear();
        if (Threads.SelectedItem is not HistoryItem item) return;
        string content;
        try { content = await Task.Run(() => HistoryCatalog.ReadMessages(item)); }
        catch (Exception ex) { content = ex.Message; }
        if (ReferenceEquals(Threads.SelectedItem, item)) Messages.Text = content;
    }

    private void OpenSource(object sender, RoutedEventArgs e)
    {
        if (Threads.SelectedItem is not HistoryItem item) return;
        SelectedId = item.ProfileId;
        DialogResult = true;
    }
}
