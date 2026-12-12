using System.Security.Cryptography;
using System.Text;

namespace CodexChannelLauncher.Core;

public static class EnvironmentRuleService
{
    private static readonly Encoding Strict = new UTF8Encoding(false, true);

    private static IEnumerable<string> Markdown(string root)
    {
        LauncherPaths.EnsureNoReparsePoints(root);
        foreach (var entry in Directory.EnumerateFileSystemEntries(root))
        {
            var name = Path.GetFileName(entry);
            if (name.Equals(".git", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("_ignored-docs", StringComparison.OrdinalIgnoreCase)) continue;
            LauncherPaths.EnsureNoReparsePoints(entry);
            if (Directory.Exists(entry))
            {
                foreach (var nested in Markdown(entry)) yield return nested;
            }
            else if (entry.EndsWith(".md", StringComparison.OrdinalIgnoreCase)) yield return entry;
        }
    }

    public static string Preview(EnvironmentPreferences prefs, EnvironmentOptions options, string home)
    {
        var mode = options.RuleMode;
        var source = options.RuleSource;
        if (mode == RuleMode.Template)
        {
            if (!prefs.RuleTemplates.TryGetValue(source, out var template))
                throw new InvalidDataException("规则模板已移除，请重新选择。");
            mode = template.Mode;
            source = template.Source;
        }
        if (mode is RuleMode.None or RuleMode.Unmanaged) return "";
        if (mode == RuleMode.Inline)
            return !string.IsNullOrWhiteSpace(source) ? source : throw new InvalidDataException("请填写规则。");
        if (!Path.IsPathFullyQualified(source)) throw new InvalidDataException("请选择完整路径。");
        source = Path.GetFullPath(source);
        LauncherPaths.EnsureNoReparsePoints(source);
        if (mode == RuleMode.File && source.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
        {
            if (string.Equals(source, Path.Combine(home, "AGENTS.override.md"), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("规则来源不能是输出文件。");
            return File.ReadAllText(source, Strict);
        }
        if (mode != RuleMode.Directory || LauncherPaths.IsUnder(home, source))
            throw new InvalidDataException("请选 Markdown 文件或不包含目标环境的目录。");
        var result = new StringBuilder();
        foreach (var file in Markdown(source).Order(StringComparer.OrdinalIgnoreCase))
        {
            result.Append("# ").AppendLine(Path.GetRelativePath(source, file)).AppendLine()
                .AppendLine(File.ReadAllText(file, Strict)).AppendLine();
        }
        return result.Length > 0 ? result.ToString() : throw new InvalidDataException("目录中没有 Markdown 文件。");
    }

    internal static void Apply(LauncherPaths paths, string id, EnvironmentPreferences prefs,
        EnvironmentOptions options, bool saving = false)
    {
        var old = prefs.For(id);
        if (options.RuleMode == RuleMode.Unmanaged && !saving) return;
        var target = Path.Combine(paths.CompanyCodexHome, "AGENTS.override.md");
        LauncherPaths.EnsureNoReparsePoints(target);
        var current = File.Exists(target) ? ProfileSnapshotService.ComputeSha256(target) : null;
        var content = Preview(prefs, options, paths.CompanyCodexHome);
        var unmanaged = options.RuleMode == RuleMode.Unmanaged;
        if (old.LastAppliedHash != null && current == null && !unmanaged && saving)
            old = old with { LastAppliedHash = null };
        if (!unmanaged && old.LastAppliedHash != current &&
            (old.LastAppliedHash != null || options.RuleMode != RuleMode.None))
            throw new InvalidOperationException("AGENTS.override.md 已存在或被手工修改。请保留手工管理，或先备份并移走冲突文件。");
        if (options.RuleMode is not (RuleMode.None or RuleMode.Unmanaged) && string.IsNullOrWhiteSpace(content))
            throw new InvalidDataException("规则内容为空。");
        var hash = content.Length == 0 ? null : Convert.ToHexString(SHA256.HashData(Strict.GetBytes(content)));
        var next = options with { LastAppliedHash = hash };
        if (!saving && old == next) return;
        prefs.Environments[id] = next;
        if (unmanaged || current == hash || hash == null && old.LastAppliedHash == null)
        {
            prefs.Commit(paths);
            return;
        }
        var stage = Path.Combine(paths.OperationStagingRoot, Guid.NewGuid().ToString("N"));
        LauncherPaths.EnsureNoReparsePoints(stage);
        try
        {
            if (hash != null) File.WriteAllText(stage, content, Strict);
            prefs.Commit(paths, [new(target, hash == null ? null : stage)]);
        }
        finally { File.Delete(stage); }
    }
}
