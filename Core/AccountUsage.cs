using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace CodexChannelLauncher.Core;

internal sealed class UsageCache
{
    private readonly Dictionary<string, UsageSnapshot> values = [];
    private readonly Dictionary<string, UsageSnapshot> byAccount = [];
    private readonly Dictionary<string, long> stamps = [];
    internal void Set(string id, UsageSnapshot snapshot, string? fingerprint = null)
    {
        values[id] = snapshot;
        if (fingerprint != null && snapshot.Windows.Length > 0) byAccount[fingerprint] = snapshot;
    }
    internal UsageSnapshot? Get(string id) => values.GetValueOrDefault(id);
    internal UsageSnapshot? ForAccount(string fingerprint) => byAccount.GetValueOrDefault(fingerprint);
    internal void Invalidate(string id) => values.Remove(id);
    internal void Clear() { values.Clear(); byAccount.Clear(); }
    internal bool Track(string id, long stamp)
    {
        var changed = stamps.TryGetValue(id, out var last) && last != stamp;
        if (changed) values.Remove(id);
        stamps[id] = stamp;
        return changed;
    }
}

internal sealed record QuotaWindow(string Label, double Remaining, string Reset);
internal sealed record UsageSnapshot(string Plan, QuotaWindow[] Windows, string Details)
{
    public DateTime CheckedAt { get; } = DateTime.Now;
    public string Summary => Windows.Length == 0 ? Details.Split('\n')[0].Trim() :
        string.Join("   ", Windows.Select(w => $"{w.Label}剩余 {w.Remaining:0.#}%"));
}

internal static class AccountUsage
{
    internal static async Task<(UsageSnapshot Usage, string? Fingerprint)> ReadVerifiedAsync(
        string home, string? expected, Func<Task<UsageSnapshot>> read)
    {
        var identity = AccountVault.UsageIdentity(home);
        if (expected == null || identity == expected)
        {
            var usage = await read();
            if (AccountVault.UsageIdentity(home) == identity) return (usage, identity);
        }
        return (new("", [], "登录已变化，请刷新账号"), null);
    }

    internal static async Task<UsageSnapshot> ReadAsync(string cli, string home, string[] scrub,
        CancellationToken cancellation)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        var start = new ProcessStartInfo(cli)
        {
            WorkingDirectory = Path.GetDirectoryName(cli)!,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            CreateNoWindow = true
        };
        foreach (var key in scrub) start.Environment.Remove(key);
        start.Environment["CODEX_HOME"] = home;
        start.Environment["CODEX_SQLITE_HOME"] = home;
        start.ArgumentList.Add("app-server");
        using var process = Process.Start(start) ?? throw new IOException("无法启动 Codex 服务");
        try
        {
            process.BeginErrorReadLine();
            var input = process.StandardInput;
            input.AutoFlush = true;
            await input.WriteLineAsync("""{"id":1,"method":"initialize","params":{"clientInfo":{"name":"codex_play","title":"Codex Play","version":"1.5.0"}}}""");
            using var init = await ReceiveAsync(process.StandardOutput, 1, token);
            if (!init.RootElement.TryGetProperty("result", out _))
                throw new InvalidDataException("Codex 初始化失败");
            await input.WriteLineAsync("""{"method":"initialized"}""");
            await input.WriteLineAsync("""{"id":2,"method":"account/rateLimits/read"}""");
            using var rates = await ReceiveAsync(process.StandardOutput, 2, token);
            var quota = ParseLimits(rates.RootElement);
            await input.WriteLineAsync("""{"id":3,"method":"account/usage/read"}""");
            try
            {
                using var usage = await ReceiveAsync(process.StandardOutput, 3, token);
                return quota with { Details = quota.Details + Environment.NewLine + FormatUsage(usage.RootElement) };
            }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
            {
                return quota with { Details = quota.Details + Environment.NewLine + "用量查询超时" };
            }
        }
        finally
        {
            if (!process.HasExited)
            {
                process.StandardInput.Close();
                using var grace = new CancellationTokenSource(1500);
                try { await process.WaitForExitAsync(grace.Token); }
                catch (OperationCanceledException) { if (!process.HasExited) process.Kill(true); }
            }
        }
    }

    private static async Task<JsonDocument> ReceiveAsync(StreamReader reader, int id, CancellationToken token)
    {
        while (await reader.ReadLineAsync(token) is { } line)
        {
            var message = JsonDocument.Parse(line);
            if (message.RootElement.TryGetProperty("id", out var key) &&
                key.ValueKind == JsonValueKind.Number && key.TryGetInt32(out var value) && value == id &&
                !message.RootElement.TryGetProperty("method", out _)) return message;
            message.Dispose();
        }
        throw new IOException("官方 Codex 服务已退出");
    }

    private static JsonElement Field(JsonElement obj, string key) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var value) ? value : default;

    private static string Error(JsonElement message)
    {
        var code = Field(Field(message, "error"), "code").ToString();
        return code switch
        {
            "-32601" => "当前 Codex 版本不支持此查询",
            "" => "暂无数据",
            _ => $"查询失败（{code}），请检查登录状态或网络"
        };
    }

    internal static UsageSnapshot ParseLimits(JsonElement message)
    {
        var result = Field(message, "result");
        var limits = Field(Field(result, "rateLimitsByLimitId"), "codex");
        if (limits.ValueKind != JsonValueKind.Object) limits = Field(result, "rateLimits");
        var windows = new List<QuotaWindow>();
        foreach (var key in new[] { "primary", "secondary" })
        {
            var window = Field(limits, key);
            var percent = Field(window, "usedPercent");
            if (percent.ValueKind != JsonValueKind.Number) continue;
            var duration = Field(window, "windowDurationMins");
            var label = key == "primary" ? "主额度" : "次额度";
            if (duration.ValueKind == JsonValueKind.Number && duration.TryGetInt32(out var minutes) && minutes > 0)
                label = minutes % 1440 == 0 ? $"{minutes / 1440} 天" :
                    minutes % 60 == 0 ? $"{minutes / 60} 小时" : $"{minutes} 分钟";
            var reset = Field(window, "resetsAt");
            var time = reset.ValueKind == JsonValueKind.Number && reset.TryGetInt64(out var seconds)
                ? $"（{DateTimeOffset.FromUnixTimeSeconds(seconds).LocalDateTime:MM-dd HH:mm} 重置）" : "";
            windows.Add(new(label, Math.Clamp(100 - percent.GetDouble(), 0, 100), time));
        }
        var details = windows.Count == 0 ? "额度 · " + Error(message) :
            string.Join("    ", windows.Select(w => $"{w.Label}剩余 {w.Remaining:0.#}%{w.Reset}"));
        return new(Field(limits, "planType").ToString(), windows.ToArray(), details);
    }

    internal static string FormatUsage(JsonElement message)
    {
        var result = Field(message, "result");
        var total = Field(Field(result, "summary"), "lifetimeTokens");
        var days = Field(result, "dailyUsageBuckets");
        var parts = new List<string>();
        if (total.ValueKind == JsonValueKind.Number) parts.Add($"累计 {total.GetInt64():N0} tokens");
        if (days.ValueKind == JsonValueKind.Array)
        {
            var recent = days.EnumerateArray().Where(d => Field(d, "tokens").ValueKind == JsonValueKind.Number &&
                Field(d, "startDate").ValueKind == JsonValueKind.String)
                .OrderByDescending(d => Field(d, "startDate").GetString(), StringComparer.Ordinal).Take(7)
                .Select(d => $"{Field(d, "startDate")}   {Field(d, "tokens").GetInt64():N0}");
            var rows = recent.ToArray();
            if (rows.Length > 0)
            {
                parts.Add("最近的每日用量（tokens）");
                parts.AddRange(rows);
            }
        }
        if (parts.Count == 1 && total.ValueKind == JsonValueKind.Number)
            parts.Add("暂无每日明细");
        return parts.Count == 0 ? "用量 · " + Error(message) : string.Join(Environment.NewLine, parts);
    }
}
