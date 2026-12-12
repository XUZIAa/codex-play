using System.Text;
using System.Windows;
using System.Windows.Controls;
using CodexChannelLauncher.Core;
using Microsoft.Win32;

namespace CodexChannelLauncher;

public partial class EnvironmentWindow : Window
{
    private readonly ProfileCoordinator coordinator;
    private readonly string id;
    private readonly EnvironmentPreferences prefs;
    private readonly EnvironmentOptions original;
    private bool working;
    public string? LaunchId { get; private set; }
    private RuleMode Selected => (RuleMode)Mode.SelectedIndex;

    public EnvironmentWindow(ProfileCoordinator scoped, string profileId, string title)
    {
        coordinator = scoped;
        id = profileId;
        prefs = EnvironmentPreferences.Read(scoped.Paths);
        original = prefs.For(id);
        InitializeComponent();
        Heading.Text = title + "  /  环境与规则";
        LabelBox.Text = original.AccountLabel;
        Templates.ItemsSource = prefs.RuleTemplates.ToArray();
        Mode.SelectedIndex = (int)original.RuleMode;
        if (Selected == RuleMode.Template) Templates.SelectedValue = original.RuleSource;
        else Source.Text = original.RuleSource;
        Closing += (_, args) => args.Cancel = working;
        Loaded += async (_, _) => await RenderAsync();
    }

    private void ModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SourcePanel == null) return;
        Source.Clear();
        Output.Clear();
        TemplateName.Clear();
        SourcePanel.Visibility = Selected is RuleMode.Directory or RuleMode.File or RuleMode.Inline
            ? Visibility.Visible : Visibility.Collapsed;
        Browse.Visibility = Selected == RuleMode.Inline ? Visibility.Collapsed : Visibility.Visible;
        TemplatePanel.Visibility = Selected == RuleMode.Template ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Choose(object sender, RoutedEventArgs e)
    {
        if (Selected == RuleMode.Directory)
        {
            var dialog = new OpenFolderDialog { Title = "选择规则库目录" };
            if (dialog.ShowDialog(this) == true) Source.Text = dialog.FolderName;
        }
        else
        {
            var dialog = new OpenFileDialog { Filter = "Markdown|*.md" };
            if (dialog.ShowDialog(this) == true) Source.Text = dialog.FileName;
        }
    }

    private EnvironmentOptions Options() => new(LabelBox.Text.Trim(), Selected,
        Selected == RuleMode.Template ? Templates.SelectedValue as string ?? "" :
        Selected == RuleMode.Inline ? Source.Text : Source.Text.Trim());

    private async void PreviewRules(object sender, RoutedEventArgs e) => await RenderAsync();
    private async void Save(object sender, RoutedEventArgs e) => await RenderAsync(true);

    private async Task RenderAsync(bool save = false)
    {
        if (working) return;
        working = true;
        IsEnabled = false;
        var options = Options();
        var name = TemplateName.Text.Trim();
        Status.Text = "正在读取规则…";
        Output.Clear();
        try
        {
            var content = await Task.Run(() => EnvironmentRuleService.Preview(prefs, options,
                coordinator.Paths.CompanyCodexHome));
            Output.Text = content.Length == 0 ? "未指定新的规则内容" : content;
            var bytes = Encoding.UTF8.GetByteCount(content);
            Status.Text = $"{bytes:N0} 字节 · 退出该空间后保存，下次启动重新加载";
            if (bytes > 32768)
            {
                Status.Text = $"{bytes:N0} 字节 · 超过 32 KiB，Codex 可能截断规则";
                if (save && MessageBox.Show(this, Status.Text + "。仍然保存完整文件？", "规则长度",
                    MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            }
            if (!save) return;
            var key = Guid.NewGuid().ToString("N");
            var target = name.Length == 0 ? options : options with { RuleMode = RuleMode.Template, RuleSource = key };
            await Task.Run(() => coordinator.SaveEnvironment(id, target, current =>
            {
                if (current.For(id) != original) throw new InvalidOperationException("环境已变化，请重新打开。");
                if (name.Length == 0) return;
                if (current.RuleTemplates.Values.Any(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException("已存在同名模板，请换一个名称。");
                current.RuleTemplates.Add(key, new(name, options.RuleMode, options.RuleSource));
            }));
            working = false;
            DialogResult = true;
        }
        catch (Exception ex) { Status.Text = ex.Message; }
        finally { working = false; IsEnabled = true; }
    }

    private void RemoveTemplate(object sender, RoutedEventArgs e)
    {
        if (Templates.SelectedValue is not string key) return;
        if (MessageBox.Show(this, "确定删除所选模板？", "规则模板", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        try
        {
            EnvironmentPreferences.Update(coordinator.Paths, data =>
            {
                if (data.Environments.Values.Any(o => o.RuleMode == RuleMode.Template && o.RuleSource == key))
                    throw new InvalidOperationException("仍有环境引用此模板。");
                data.RuleTemplates.Remove(key);
            });
            prefs.RuleTemplates.Remove(key);
            Templates.ItemsSource = prefs.RuleTemplates.ToArray();
            Output.Clear();
            Status.Text = "模板已删除";
        }
        catch (Exception ex) { Status.Text = ex.Message; }
    }

    private void Login(object sender, RoutedEventArgs e)
    {
        LaunchId = id;
        Close();
    }

    private void History(object sender, RoutedEventArgs e)
    {
        try
        {
            var window = new HistoryWindow(coordinator, id) { Owner = this };
            if (window.ShowDialog() != true) return;
            LaunchId = window.SelectedId;
            Close();
        }
        catch (Exception ex) { Status.Text = ex.Message; }
    }
}
