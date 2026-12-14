namespace CodexChannelLauncher.Core;

internal sealed record AccountSwitchJournal(Guid OperationId, string? Source, string? Target, string Phase,
    Dictionary<string, byte[]?> Before, Dictionary<string, string> Expected);

internal sealed partial class AccountVault
{
    internal static string Digest(byte[]? data) => data is null ? "-" :
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data));

    private static byte[]? Read(string file)
    {
        LauncherPaths.EnsureNoReparsePoints(file);
        try { return File.ReadAllBytes(file); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private static void Replace(string file, byte[]? data, string expected)
    {
        LauncherPaths.EnsureNoReparsePoints(file);
        var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            if (data != null)
            {
                using var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                stream.Write(data);
                stream.Flush(true);
            }
            if (Digest(Read(file)) != expected)
                throw new InvalidOperationException("登录文件在切换期间发生变化，已停止写入。");
            if (data == null) File.Delete(file);
            else File.Move(temp, file, expected != "-");
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    internal void Recover(Action<string> ensureStopped)
    {
        var encoded = Read(paths.AccountJournalFile);
        if (encoded == null) return;
        var journal = Open<AccountSwitchJournal>(encoded);
        var current = new Dictionary<string, string>();
        foreach (var (id, original) in journal.Before)
        {
            if (!files.ContainsKey(id)) throw new InvalidOperationException("待恢复的环境已发生变化。");
            if (id != Store) ensureStopped(id);
            current[id] = Digest(Read(files[id]));
            if (current[id] != journal.Expected[id] && current[id] != Digest(original))
                throw new InvalidOperationException("检测到外部登录变更，保留恢复记录，未覆盖新登录。");
        }
        if (current.Any(x => x.Value != journal.Expected[x.Key]))
            foreach (var (id, original) in journal.Before.Reverse())
                if (current[id] != Digest(original)) Replace(files[id], original, current[id]);
        File.Delete(paths.AccountJournalFile);
    }

    internal void Commit(string? source, string? target, Dictionary<string, byte[]?> before,
        Dictionary<string, byte[]?> after, Action<string> ensureStopped)
    {
        foreach (var (id, bytes) in before)
            if (Digest(Read(files[id])) != Digest(bytes))
                throw new InvalidOperationException("登录状态已更新，请重新选择账号。");
        var journal = new AccountSwitchJournal(Guid.NewGuid(), source, target, "prepared", before,
            after.ToDictionary(x => x.Key, x => Digest(x.Value)));
        Replace(paths.AccountJournalFile, Seal(journal), "-");
        try
        {
            foreach (var (id, bytes) in after)
            {
                if (id != Store) ensureStopped(id);
                Replace(files[id], bytes, Digest(before[id]));
            }
            foreach (var (id, expected) in journal.Expected)
                if (Digest(Read(files[id])) != expected) throw new IOException("账号切换写入校验失败。");
            File.Delete(paths.AccountJournalFile);
        }
        catch
        {
            Recover(ensureStopped);
            throw;
        }
    }
}
