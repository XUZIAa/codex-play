using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CodexChannelLauncher.Core;

internal sealed record VaultAccount(Guid Id, string Alias, string Fingerprint, string? EnvironmentId,
    byte[]? Login, DateTime UpdatedUtc)
{
    public override string ToString() => Alias;
}

internal sealed partial class AccountVault
{
    internal const string Personal = "@personal";
    internal const string Store = "@store";
    private readonly LauncherPaths paths;
    private readonly ManagedProfileRegistration[] registrations;
    private readonly Dictionary<string, string> files = new(StringComparer.OrdinalIgnoreCase);
    internal Dictionary<string, string> Names { get; } = new(StringComparer.OrdinalIgnoreCase);

    internal AccountVault(LauncherPaths paths, IEnumerable<ManagedProfileRegistration> profiles)
    {
        this.paths = paths;
        registrations = profiles.ToArray();
        files.Add(Store, paths.AccountVaultFile);
        files.Add(Personal, paths.PersonalAuth);
        Names.Add(Personal, "个人空间");
        foreach (var p in registrations.Where(p => p.AuthMode == ProfileAuthMode.ChatGptAccount))
        {
            files.Add(p.ProfileId, paths.CreateProfileScope(p.ProfileDirectoryName).CompanyAuth);
            Names.Add(p.ProfileId, p.DisplayName);
        }
        if (files.Values.Distinct(StringComparer.OrdinalIgnoreCase).Count() != files.Count)
            throw new InvalidDataException("多个环境指向相同登录目录，无法切换。");
    }

    internal static byte[] Seal<T>(T value)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value);
        try { return ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    internal static T Open<T>(byte[] encrypted)
    {
        var bytes = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);
        try { return JsonSerializer.Deserialize<T>(bytes) ?? throw new InvalidDataException("账号数据为空。"); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    private readonly Dictionary<string, byte[]?> originals = [];
    private readonly Dictionary<string, VaultAccount> storedCopies = [];
    private Dictionary<string, AccountDetails> details = [];
    private string detailsRevision = "-";
    internal List<VaultAccount> Accounts { get; } = [];
    internal Dictionary<string, string> Blocked { get; } = [];

    private static (string Fingerprint, string Alias) Identify(byte[] bytes)
    {
        using var doc = JsonDocument.Parse(bytes);
        var root = doc.RootElement;
        if ((root.TryGetProperty("auth_mode", out var mode) && mode.GetString() != "chatgpt") ||
            (root.TryGetProperty("OPENAI_API_KEY", out var api) && !string.IsNullOrWhiteSpace(api.GetString())))
            throw new InvalidDataException("仅支持 ChatGPT 登录。");
        var tokens = root.GetProperty("tokens");
        var account = tokens.GetProperty("account_id").GetString();
        var jwt = tokens.GetProperty("id_token").GetString()?.Split('.');
        if (string.IsNullOrWhiteSpace(account) || jwt?.Length != 3 ||
            string.IsNullOrWhiteSpace(tokens.GetProperty("refresh_token").GetString()) ||
            string.IsNullOrWhiteSpace(tokens.GetProperty("access_token").GetString()))
            throw new InvalidDataException("登录信息不完整，请重新登录。");
        var payload = jwt[1].Replace('-', '+').Replace('_', '/');
        using var claims = JsonDocument.Parse(Convert.FromBase64String(payload.PadRight((payload.Length + 3) / 4 * 4, '=')));
        var subject = claims.RootElement.GetProperty("sub").GetString();
        if (string.IsNullOrWhiteSpace(subject)) throw new InvalidDataException("无法识别账号。");
        var key = Digest(Encoding.UTF8.GetBytes(subject + "\n" + account));
        var email = claims.RootElement.TryGetProperty("email", out var mail) ? mail.GetString() : null;
        var alias = email is { Length: > 3 and < 150 } && email.Contains('@') && !email.Any(char.IsControl)
            ? email : "ChatGPT";
        return (key, $"{alias} · {key[..6]}");
    }

    private static bool IsUnreadableLogin(Exception ex) => ex is JsonException or FormatException or
        KeyNotFoundException or InvalidOperationException or InvalidDataException or IOException or UnauthorizedAccessException;

    private static byte[]? ReadSupportedLogin(string file)
    {
        var home = Path.GetDirectoryName(file)!;
        var config = Path.Combine(home, "config.toml");
        LauncherPaths.EnsureNoReparsePoints(config);
        var settings = File.Exists(config) ? ProfileConfigDocument.Load(config) : null;
        if (!Directory.Exists(home) || (settings?.GetRawValue(null, "cli_auth_credentials_store") != null &&
            settings.GetString(null, "cli_auth_credentials_store") != "file"))
            throw new InvalidDataException("目录不可用或未采用文件型登录。");
        return Read(file);
    }

    internal static string? UsageIdentity(string home)
    {
        try
        {
            var data = ReadSupportedLogin(Path.Combine(home, "auth.json"));
            if (data == null) return null;
            try { return Identify(data).Fingerprint; }
            finally { CryptographicOperations.ZeroMemory(data); }
        }
        catch (Exception ex) when (IsUnreadableLogin(ex)) { return null; }
    }

    internal void Load(bool includeConflicts = false)
    {
        Accounts.Clear();
        originals.Clear();
        storedCopies.Clear();
        Blocked.Clear();
        ReadDetails();
        originals[Store] = Read(files[Store]);
        var saved = originals[Store] is { } data ? Open<List<VaultAccount>>(data) : [];
        foreach (var idle in saved.Where(a => a.EnvironmentId == null))
        {
            if (idle.Login == null || Identify(idle.Login).Fingerprint != idle.Fingerprint ||
                !storedCopies.TryAdd(idle.Fingerprint, idle))
                throw new InvalidDataException("账号库校验失败，已停止切换。");
        }
        foreach (var id in Names.Keys)
        {
            try
            {
                originals[id] = ReadSupportedLogin(files[id]);
                if (originals[id] is not { } login) continue;
                var (fingerprint, alias) = Identify(login);
                var prior = saved.FirstOrDefault(a => a.Fingerprint == fingerprint);
                Accounts.Add(new VaultAccount(prior?.Id ?? Guid.NewGuid(), alias, fingerprint, id, null, DateTime.UtcNow));
            }
            catch (Exception ex) when (IsUnreadableLogin(ex))
            {
                Blocked[id] = ex is InvalidDataException ? ex.Message : "无法确认 ChatGPT 登录，请先在 Codex 内检查登录。";
            }
        }
        var live = Accounts.ToLookup(a => a.Fingerprint);
        foreach (var group in live.Where(group => group.Skip(1).Any()))
        {
            const string reason = "同一账号存在多份登录，请先在 Codex 内处理重复登录，避免覆盖。";
            if (!includeConflicts) throw new InvalidOperationException(reason);
            foreach (var item in group) Blocked[item.EnvironmentId!] = reason;
        }
        Accounts.AddRange(storedCopies.Values.Where(a => !live.Contains(a.Fingerprint)));
    }

    internal bool Matches(LauncherPaths current, IEnumerable<ManagedProfileRegistration> profiles) =>
        ReferenceEquals(current, paths) && registrations.SequenceEqual(profiles);

    internal void Move(string? fingerprint, string target, Action<string> ensureStopped,
        string[]? keep = null, string? previous = null)
    {
        if (!Names.ContainsKey(target) || Blocked.ContainsKey(target))
            throw new InvalidOperationException("目标环境不支持切换。");
        var selected = fingerprint == null ? null : Accounts.SingleOrDefault(x => x.Fingerprint == fingerprint && CanAssign(x));
        if (fingerprint != null && selected == null)
            throw new InvalidOperationException("账号不可分配，请检查登录和账号状态。");
        var source = selected?.EnvironmentId;
        if (source == target) return;
        var old = Accounts.SingleOrDefault(x => x.EnvironmentId == target);
        if (old == null && selected == null) return;
        var fresh = new AccountVault(paths, registrations);
        fresh.Load(includeConflicts: true);
        if (keep != null && (old != null || previous == null || previous == fingerprint ||
            keep.Any(id => !fresh.Accounts.Any(a => a.EnvironmentId == id && a.Fingerprint == previous))))
            throw new InvalidOperationException("保留环境的登录已变化，已取消本次分配。");
        if (fresh.detailsRevision != detailsRevision)
            throw new InvalidOperationException("账号资料已变化，请刷新后重新选择。");
        if (Digest(fresh.originals[Store]) != Digest(originals[Store]))
            throw new InvalidOperationException("账号库已变化，请重新选择账号。");
        if (selected != null && !fresh.Accounts.Any(a => a.Fingerprint == fingerprint && a.EnvironmentId == source))
            throw new InvalidOperationException("账号所在环境已变化，请刷新后重新选择。");
        var changed = new Dictionary<string, byte[]?>();
        if (source != null) changed[source] = null;
        changed[target] = source == null ? selected?.Login : originals[source];
        foreach (var id in changed.Keys)
        {
            ensureStopped(id);
            if (fresh.Blocked.ContainsKey(id) || Digest(fresh.originals[id]) != Digest(originals[id]))
                throw new InvalidOperationException("环境登录有变化，请重新打开账号列表。");
        }
        var next = fresh.storedCopies.Values.Concat(fresh.Accounts)
            .Where(a => a.Fingerprint != old?.Fingerprint && a.Fingerprint != fingerprint)
            .DistinctBy(a => a.Fingerprint).ToList();
        if (old != null) next.Add(old with { EnvironmentId = null, Login = originals[target], UpdatedUtc = DateTime.UtcNow });
        if (selected != null) next.Add(selected with { EnvironmentId = target, Login = null, UpdatedUtc = DateTime.UtcNow });
        changed[Store] = Seal(next);
        var before = changed.Keys.ToDictionary(id => id, id => originals[id]);
        Commit(source, target, before, changed, ensureStopped);
    }
}
