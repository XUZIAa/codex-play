using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace CodexChannelLauncher.Core;

internal enum AccountStatus { Normal, Banned, Expired, Disabled }

internal sealed record AccountDetails(string DetectedName, string Account = "", byte[]? ProtectedPassword = null,
    string Note = "", AccountStatus Status = AccountStatus.Normal)
{
    [JsonIgnore]
    internal string Name => string.IsNullOrEmpty(Account) ? DetectedName : Account;

    internal static byte[] ProtectPassword(string password)
    {
        var bytes = Encoding.UTF8.GetBytes(password);
        try { return ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    internal string ReadPassword()
    {
        if (ProtectedPassword is null) return "";
        var bytes = ProtectedData.Unprotect(ProtectedPassword, null, DataProtectionScope.CurrentUser);
        try { return Encoding.UTF8.GetString(bytes); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public override string ToString() => Name;
}

internal sealed record AccountEntry(string Fingerprint, string DetectedName, string Account,
    bool HasPassword, string Note, AccountStatus Status, string? EnvironmentId, string? Unavailable)
{
    public string Name => Account.Length == 0 ? DetectedName : Account;
    public bool CanAssign => Status == AccountStatus.Normal && Unavailable == null;
    public bool CanRelease => EnvironmentId != null && Unavailable == null;
    public override string ToString() => Name;
}

internal sealed record AccountDirectory(IReadOnlyList<AccountEntry> Entries,
    IReadOnlyDictionary<string, string> Environments, IReadOnlyDictionary<string, string> Blocked,
    string Revision);

internal sealed partial class AccountVault
{
    private void ReadDetails()
    {
        var encoded = Read(paths.AccountDirectoryFile);
        detailsRevision = Digest(encoded);
        details = encoded == null ? [] : Open<Dictionary<string, AccountDetails>>(encoded);
        if (details.Any(pair => pair.Key.Length != 64 || !pair.Key.All(char.IsAsciiHexDigit) ||
            pair.Value == null || string.IsNullOrWhiteSpace(pair.Value.DetectedName) ||
            pair.Value.Account == null || pair.Value.Note == null || !Enum.IsDefined(pair.Value.Status)))
            throw new InvalidDataException("账号资料校验失败，未覆盖原文件。");
    }

    private void WriteDetails()
    {
        var encoded = Seal(details);
        Replace(paths.AccountDirectoryFile, encoded, detailsRevision);
        detailsRevision = Digest(encoded);
    }

    private AccountDetails CheckDetails(string fingerprint, string revision)
    {
        ReadDetails();
        if (revision != detailsRevision || !details.TryGetValue(fingerprint, out var entry))
            throw new InvalidOperationException("账号资料已变化，请刷新后再编辑。");
        return entry;
    }

    internal string ReadSavedPassword(string fingerprint, string revision) =>
        CheckDetails(fingerprint, revision).ReadPassword();

    internal void EditDetails(string fingerprint, string revision, string account, string note,
        AccountStatus status, string? password)
    {
        var current = CheckDetails(fingerprint, revision);
        if (!Enum.IsDefined(status) || account.Length > 200 || account.Any(char.IsControl) ||
            note.Length > 1000 || password?.Length > 1024)
            throw new ArgumentException("请检查账号、备注、密码长度和状态。");
        var updated = current with
        {
            Account = account.Trim(),
            Note = note.Trim(),
            Status = status,
            ProtectedPassword = password switch
            {
                null => current.ProtectedPassword,
                "" => null,
                _ => AccountDetails.ProtectPassword(password)
            }
        };
        if (updated == current) return;
        details[fingerprint] = updated;
        WriteDetails();
    }

    internal string DisplayName(VaultAccount account) =>
        details.GetValueOrDefault(account.Fingerprint)?.Name ?? account.Alias;

    internal Dictionary<string, (string Fingerprint, string Name)> EnvironmentLogins() =>
        Accounts.Where(a => a.EnvironmentId != null)
            .ToDictionary(a => a.EnvironmentId!, a => (a.Fingerprint, DisplayName(a)), StringComparer.OrdinalIgnoreCase);

    internal bool CanAssign(VaultAccount account) =>
        (account.EnvironmentId == null || !Blocked.ContainsKey(account.EnvironmentId)) &&
        (details.GetValueOrDefault(account.Fingerprint)?.Status ?? AccountStatus.Normal) == AccountStatus.Normal;

    internal AccountDirectory Synchronize()
    {
        var changed = false;
        var logins = Accounts.ToLookup(a => a.Fingerprint);
        foreach (var group in logins)
        {
            var name = group.First().Alias;
            if (!details.TryGetValue(group.Key, out var current))
                details.Add(group.Key, new AccountDetails(name));
            else if (current.DetectedName != name)
                details[group.Key] = current with { DetectedName = name };
            else continue;
            changed = true;
        }
        if (changed) WriteDetails();

        var entries = new List<AccountEntry>(details.Count);
        foreach (var (key, value) in details)
        {
            var matches = logins[key];
            var recognized = matches.FirstOrDefault();
            var issue = recognized == null ? "未找到有效登录，请在 Codex 内重新登录后刷新。" :
                matches.Skip(1).Any() ? "重复登录：" + string.Join("、", matches.Select(a => Names[a.EnvironmentId!])) : null;
            entries.Add(new(key, value.DetectedName, value.Account, value.ProtectedPassword != null, value.Note,
                value.Status, issue == null ? recognized?.EnvironmentId : null, issue));
        }
        return new(entries, Names, Blocked, detailsRevision);
    }
}
