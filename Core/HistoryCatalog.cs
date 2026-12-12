using System.Text.Json;

namespace CodexChannelLauncher.Core;

public sealed record HistoryItem(string ProfileId, string EnvironmentName, string Id,
    string Title, string Updated, string Home)
{
    public override string ToString() => $"{EnvironmentName}  ·  {Title}  ·  {Updated}";
}

public static class HistoryCatalog
{
    public static IReadOnlyList<HistoryItem> Load(LauncherPaths paths,
        IEnumerable<ManagedProfileRegistration> profiles, List<string> warnings)
    {
        var result = new Dictionary<(string, string), HistoryItem>();
        foreach (var p in profiles)
        {
            var home = paths.CreateProfileScope(p.ProfileDirectoryName).CompanyCodexHome;
            var index = Path.Combine(home, "session_index.jsonl");
            try
            {
                LauncherPaths.EnsureNoReparsePoints(index);
                if (!File.Exists(index))
                {
                    warnings.Add(p.DisplayName + " 无本地索引");
                    continue;
                }
                var skipped = 0;
                foreach (var line in File.ReadLines(index))
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(line);
                        var root = doc.RootElement;
                        var id = Field(root, "id");
                        if (!Guid.TryParseExact(id, "D", out _)) { skipped++; continue; }
                        var title = Field(root, "thread_name");
                        result[(p.ProfileId, id)] = new(p.ProfileId, p.DisplayName, id,
                            title.Length == 0 ? id : title, Field(root, "updated_at"), home);
                    }
                    catch (JsonException) { skipped++; }
                }
                if (skipped > 0) warnings.Add($"{p.DisplayName} 跳过 {skipped} 条无法识别的索引");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                warnings.Add(p.DisplayName + " " + ex.Message);
            }
        }
        return result.Values.OrderByDescending(x => x.Updated, StringComparer.Ordinal).ToArray();
    }

    private static string Field(JsonElement obj, string key) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var field) &&
        field.ValueKind == JsonValueKind.String ? field.GetString()! : "";

    public static string ReadMessages(HistoryItem item)
    {
        var directory = Path.Combine(item.Home, "sessions");
        LauncherPaths.EnsureNoReparsePoints(directory);
        if (!Directory.Exists(directory)) return "该环境没有本地会话目录。";
        var file = Directory.EnumerateFiles(directory, $"rollout-*-{item.Id}.jsonl",
            new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false,
                AttributesToSkip = FileAttributes.ReparsePoint }).FirstOrDefault();
        if (file == null) return "未找到对应的本地记录。";
        var messages = new List<string>();
        foreach (var line in File.ReadLines(file))
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (Field(root, "type") != "event_msg" || !root.TryGetProperty("payload", out var payload)) continue;
            var role = Field(payload, "type");
            if (role is "user_message" or "agent_message")
                messages.Add((role == "user_message" ? "你" : "Codex") + "\n" + Field(payload, "message"));
        }
        return messages.Count == 0 ? "没有可显示的本地消息。" : string.Join("\n\n", messages);
    }
}
