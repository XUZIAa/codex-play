using System.Text.Json;
using System.Text.Json.Serialization;

namespace CodexChannelLauncher.Core;

public enum RuleMode { Unmanaged, None, Inline, File, Directory, Template }
public enum HistoryScope { Environment, Global }

public sealed record RuleTemplate(string Name, RuleMode Mode, string Source);
public sealed record EnvironmentOptions(
    string AccountLabel = "",
    RuleMode RuleMode = RuleMode.Unmanaged,
    string RuleSource = "",
    string? LastAppliedHash = null);

public sealed class EnvironmentPreferences
{
    public int SchemaVersion { get; init; } = 1;
    public HistoryScope HistoryScope { get; set; }
    public bool AllowParallel { get; set; }
    public double WallpaperOpacity { get; set; } = 0.14;
    public double WallpaperBlur { get; set; } = 5;
    public string FontFamily { get; set; } = "Microsoft YaHei UI";
    public bool CloseToTray { get; set; } = true;
    public Dictionary<string, EnvironmentOptions> Environments { get; init; } = [];
    public Dictionary<string, RuleTemplate> RuleTemplates { get; init; } = [];

    public EnvironmentOptions For(string id) => Environments.GetValueOrDefault(id) ?? new();

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    public static EnvironmentPreferences Read(LauncherPaths paths)
    {
        LauncherPaths.EnsureNoReparsePoints(paths.PreferencesFile);
        if (!File.Exists(paths.PreferencesFile)) return new();
        var data = JsonSerializer.Deserialize<EnvironmentPreferences>(
            File.ReadAllText(paths.PreferencesFile), Json);
        if (data is not { SchemaVersion: 1, Environments: not null, RuleTemplates: not null })
            throw new InvalidDataException("环境设置版本无效或内容不完整。");
        return data;
    }

    internal void Commit(LauncherPaths paths, IReadOnlyList<AtomicFileChange>? changes = null)
    {
        var staged = Path.Combine(paths.OperationStagingRoot, Guid.NewGuid().ToString("N"));
        LauncherPaths.EnsureNoReparsePoints(staged);
        try
        {
            File.WriteAllText(staged, JsonSerializer.Serialize(this, Json));
            AtomicFileTransaction.Commit(paths, [.. changes ?? [], new(paths.PreferencesFile, staged)]);
        }
        finally { File.Delete(staged); }
    }

    public static void Update(LauncherPaths paths, Action<EnvironmentPreferences> change)
    {
        using var gate = LauncherOperationGate.Acquire(paths, TimeSpan.Zero);
        var data = Read(paths);
        change(data);
        data.Commit(paths);
    }
}
