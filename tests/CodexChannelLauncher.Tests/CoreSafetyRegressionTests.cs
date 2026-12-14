using System.Text.Json;
using CodexChannelLauncher.Core;
using Xunit;

namespace CodexChannelLauncher.Tests;

public sealed class CoreSafetyRegressionTests
{
    private static byte[] TestLogin(string name, string refresh = "local-test")
    {
        var claims = JsonSerializer.SerializeToUtf8Bytes(new { sub = name, email = name + "@example.invalid", exp = 1 });
        return JsonSerializer.SerializeToUtf8Bytes(new
        {
            auth_mode = "chatgpt",
            tokens = new { account_id = "workspace", id_token = "test." + Convert.ToBase64String(claims) + ".test",
                access_token = "expired-test-access", refresh_token = refresh }
        });
    }

    private static ManagedProfileRegistration TestProfile(string id) =>
        new(1, id, id, id, ProfileAuthMode.ChatGptAccount, "#123456", default, default);

    [Fact]
    public void ThreeAccountsMoveAndReturnWithoutMovingRulesOrHistory()
    {
        using var fixture = new DirectoryFixture();
        var paths = fixture.CreatePaths();
        paths.EnsureRuntimeDirectories();
        Directory.CreateDirectory(paths.PersonalCodexHome);
        var b = paths.CreateProfileScope("beta");
        var c = paths.CreateProfileScope("gamma");
        b.EnsureWorkProfileDirectories();
        c.EnsureWorkProfileDirectories();
        File.WriteAllBytes(paths.PersonalAuth, TestLogin("first"));
        File.WriteAllBytes(b.CompanyAuth, TestLogin("second"));
        File.WriteAllBytes(c.CompanyAuth, TestLogin("third"));
        var rules = Path.Combine(b.CompanyCodexHome, "AGENTS.md");
        var history = Path.Combine(b.CompanyCodexHome, "session_index.jsonl");
        File.WriteAllText(rules, "beta rules");
        File.WriteAllText(history, "beta history");
        AccountVault Load()
        {
            var result = new AccountVault(paths, [TestProfile("beta"), TestProfile("gamma")]);
            result.Load();
            Assert.Equal(3, result.Accounts.Count);
            return result;
        }
        var vault = Load();
        var first = vault.Accounts.Single(x => x.EnvironmentId == AccountVault.Personal).Fingerprint;
        var second = vault.Accounts.Single(x => x.EnvironmentId == "beta").Fingerprint;
        vault.Move(first, "beta", _ => { });
        Assert.False(File.Exists(paths.PersonalAuth));
        Assert.Equal(TestLogin("first"), File.ReadAllBytes(b.CompanyAuth));
        Assert.Equal(TestLogin("second"), Load().Accounts.Single(x => x.EnvironmentId == null).Login);
        Assert.DoesNotContain("local-test", System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(paths.AccountVaultFile)));
        File.WriteAllBytes(b.CompanyAuth, TestLogin("first", "rotated"));
        Load().Move(first, AccountVault.Personal, _ => { });
        Assert.Equal(TestLogin("first", "rotated"), File.ReadAllBytes(paths.PersonalAuth));
        Assert.False(File.Exists(b.CompanyAuth));
        Load().Move(second, "beta", _ => { });
        Load().Move(null, "gamma", _ => { });
        Assert.False(File.Exists(c.CompanyAuth));
        Load().Move(Load().Accounts.Single(x => x.EnvironmentId == null).Fingerprint, "gamma", _ => { });
        Assert.Equal(TestLogin("third"), File.ReadAllBytes(c.CompanyAuth));
        Assert.Equal(TestLogin("second"), File.ReadAllBytes(b.CompanyAuth));
        Assert.Equal("beta rules", File.ReadAllText(rules));
        Assert.Equal("beta history", File.ReadAllText(history));
        Assert.False(File.Exists(paths.AccountJournalFile));
    }

    [Fact]
    public void SwitchRejectsChangedLoginBusyEnvironmentAndUnsupportedStorage()
    {
        using var fixture = new DirectoryFixture();
        var paths = fixture.CreatePaths();
        paths.EnsureRuntimeDirectories();
        Directory.CreateDirectory(paths.PersonalCodexHome);
        var vault = new AccountVault(paths, []);
        File.WriteAllBytes(paths.PersonalAuth, TestLogin("one"));
        vault.Load();
        Assert.Throws<InvalidOperationException>(() => vault.Move(null, AccountVault.Personal,
            _ => throw new InvalidOperationException("busy")));
        File.WriteAllBytes(paths.PersonalAuth, TestLogin("one", "new"));
        Assert.Throws<InvalidOperationException>(() => vault.Move(null, AccountVault.Personal, _ => { }));
        Assert.Equal(TestLogin("one", "new"), File.ReadAllBytes(paths.PersonalAuth));
        File.WriteAllBytes(paths.PersonalAuth, TestLogin("one", ""));
        vault.Load();
        Assert.True(vault.Blocked.ContainsKey(AccountVault.Personal));
        File.WriteAllBytes(paths.PersonalAuth, TestLogin("one"));
        File.WriteAllText(paths.PersonalConfig, "cli_auth_credentials_store = \"keyring\"");
        vault.Load();
        Assert.Empty(vault.Accounts);
        Assert.Throws<InvalidOperationException>(() => vault.Move(null, AccountVault.Personal, _ => { }));
        Assert.False(File.Exists(paths.AccountVaultFile));
    }

    [Fact]
    public void StaleVaultAndDuplicateLoginsNeverMoveFiles()
    {
        using var fixture = new DirectoryFixture();
        var paths = fixture.CreatePaths();
        paths.EnsureRuntimeDirectories();
        Directory.CreateDirectory(paths.PersonalCodexHome);
        var b = paths.CreateProfileScope("beta");
        b.EnsureWorkProfileDirectories();
        var stale = new AccountVault(paths, [TestProfile("beta")]);
        var fresh = new AccountVault(paths, [TestProfile("beta")]);
        File.WriteAllBytes(paths.PersonalAuth, TestLogin("one"));
        File.WriteAllBytes(b.CompanyAuth, TestLogin("one"));
        Assert.Throws<InvalidOperationException>(() => stale.Load());
        File.WriteAllBytes(b.CompanyAuth, TestLogin("two"));
        stale.Load();
        fresh.Load();
        fresh.Move(null, "beta", _ => { });
        Assert.Throws<InvalidOperationException>(() => stale.Move(null, AccountVault.Personal, _ => { }));
        Assert.Equal(TestLogin("one"), File.ReadAllBytes(paths.PersonalAuth));
        Assert.False(File.Exists(paths.AccountJournalFile));
        fresh.Load();
        Assert.Equal(TestLogin("two"), fresh.Accounts.Single(x => x.EnvironmentId == null).Login);
        using var gate = LauncherOperationGate.Acquire(paths);
        Assert.Throws<TimeoutException>(() => LauncherOperationGate.Acquire(paths, TimeSpan.Zero));
    }

    [Fact]
    public void InterruptedMoveRollsBackAndRecoveryRefusesExternalChanges()
    {
        using var fixture = new DirectoryFixture();
        var paths = fixture.CreatePaths();
        paths.EnsureRuntimeDirectories();
        Directory.CreateDirectory(paths.PersonalCodexHome);
        var b = paths.CreateProfileScope("beta");
        b.EnsureWorkProfileDirectories();
        var vault = new AccountVault(paths, [TestProfile("beta")]);
        var login = TestLogin("one");
        File.WriteAllBytes(paths.PersonalAuth, login);
        vault.Load();
        var key = Assert.Single(vault.Accounts).Fingerprint;
        var calls = 0;
        Assert.Throws<IOException>(() => vault.Move(key, "beta", _ =>
        {
            if (++calls == 4) throw new IOException("interrupted");
        }));
        Assert.Equal(login, File.ReadAllBytes(paths.PersonalAuth));
        Assert.False(File.Exists(b.CompanyAuth));
        Assert.False(File.Exists(paths.AccountJournalFile));
        var journal = new AccountSwitchJournal(Guid.NewGuid(), AccountVault.Personal, "beta", "prepared",
            new() { [AccountVault.Personal] = login, ["beta"] = null },
            new() { [AccountVault.Personal] = "-", ["beta"] = AccountVault.Digest(login) });
        File.WriteAllBytes(paths.AccountJournalFile, AccountVault.Seal(journal));
        File.WriteAllBytes(paths.PersonalAuth, TestLogin("other"));
        Assert.Throws<InvalidOperationException>(() => vault.Recover(_ => { }));
        Assert.True(File.Exists(paths.AccountJournalFile));
        Assert.Equal(TestLogin("other"), File.ReadAllBytes(paths.PersonalAuth));
        File.Delete(paths.PersonalAuth);
        vault.Recover(_ => { });
        Assert.Equal(login, File.ReadAllBytes(paths.PersonalAuth));
        Assert.False(File.Exists(paths.AccountJournalFile));
    }

    [Fact]
    public void RuleDirectoryRefreshesNestedMarkdownAndProtectsManualChanges()
    {
        using var fixture = new DirectoryFixture();
        var paths = fixture.CreatePaths();
        paths.EnsureWorkProfileDirectories();
        var library = Path.Combine(fixture.Root, "规则");
        Directory.CreateDirectory(Path.Combine(library, "子目录"));
        File.WriteAllText(Path.Combine(library, "a.md"), "first");
        var nested = Path.Combine(library, "子目录", "b.MD");
        File.WriteAllText(nested, "second");
        File.WriteAllText(Path.Combine(library, "notes.txt"), "ignored");
        var prefs = new EnvironmentPreferences();
        prefs.RuleTemplates["shared"] = new("shared", RuleMode.Directory, library);
        var settings = new EnvironmentOptions("demo", RuleMode.Template, "shared");
        EnvironmentRuleService.Apply(paths, "work", prefs, settings, true);
        var output = Path.Combine(paths.CompanyCodexHome, "AGENTS.override.md");
        var content = File.ReadAllText(output);
        Assert.Contains("first", content);
        Assert.Contains("second", content);
        Assert.DoesNotContain("ignored", content);
        File.WriteAllText(nested, "updated");
        prefs = EnvironmentPreferences.Read(paths);
        EnvironmentRuleService.Apply(paths, "work", prefs, prefs.For("work"));
        Assert.Contains("updated", File.ReadAllText(output));
        File.WriteAllText(output, "manual");
        Assert.Throws<InvalidOperationException>(() =>
            EnvironmentRuleService.Apply(paths, "work", prefs, prefs.For("work")));
        Assert.Equal("manual", File.ReadAllText(output));
    }

    [Fact]
    public void TurningOffRulesOnlyRemovesTheGeneratedOverride()
    {
        using var fixture = new DirectoryFixture();
        var paths = fixture.CreatePaths();
        paths.EnsureWorkProfileDirectories();
        var prefs = new EnvironmentPreferences();
        var original = Path.Combine(paths.CompanyCodexHome, "AGENTS.md");
        File.WriteAllText(original, "keep");
        EnvironmentRuleService.Apply(paths, "work", prefs, new("", RuleMode.Inline, "test"), true);
        EnvironmentRuleService.Apply(paths, "work", prefs, new("", RuleMode.None), true);
        Assert.False(File.Exists(Path.Combine(paths.CompanyCodexHome, "AGENTS.override.md")));
        Assert.Equal("keep", File.ReadAllText(original));
    }

    [Fact]
    public void HistoryKeepsIdenticalThreadIdsInDifferentEnvironmentsSeparate()
    {
        using var fixture = new DirectoryFixture();
        var paths = fixture.CreatePaths();
        var id = Guid.NewGuid().ToString();
        var profiles = new List<ManagedProfileRegistration>();
        foreach (var name in new[] { "work", "work-2" })
        {
            var scope = paths.CreateProfileScope(name);
            scope.EnsureWorkProfileDirectories();
            profiles.Add(new(1, name, name, name, ProfileAuthMode.ChatGptAccount, "#123456", default, default));
            var row = JsonSerializer.Serialize(new { id, thread_name = name });
            File.WriteAllLines(Path.Combine(scope.CompanyCodexHome, "session_index.jsonl"), [row, row]);
            var sessions = Directory.CreateDirectory(Path.Combine(scope.CompanyCodexHome, "sessions"));
            File.WriteAllText(Path.Combine(sessions.FullName, $"rollout-test-{id}.jsonl"),
                JsonSerializer.Serialize(new { type = "event_msg", payload = new { type = "user_message", message = name } }));
        }
        var all = HistoryCatalog.Load(paths, profiles, []);
        Assert.Equal(2, all.Count);
        var one = Assert.Single(HistoryCatalog.Load(paths, [profiles[0]], []));
        Assert.Equal("你\nwork", HistoryCatalog.ReadMessages(one));
    }

    [Fact]
    public void RuntimeCacheValidationRejectsSameLengthTamperingAndExtraFiles()
    {
        using var fixture = new DirectoryFixture();
        var source = Path.Combine(fixture.Root, "source");
        var cache = Path.Combine(fixture.Root, "cache");
        Directory.CreateDirectory(Path.Combine(source, "resources"));
        Directory.CreateDirectory(Path.Combine(cache, "resources"));
        File.WriteAllText(Path.Combine(source, "ChatGPT.exe"), "entry");
        File.WriteAllText(Path.Combine(cache, "ChatGPT.exe"), "entry");
        File.WriteAllText(Path.Combine(source, "resources", "app.asar"), "trusted");
        File.WriteAllText(Path.Combine(cache, "resources", "app.asar"), "altered");

        Assert.False(CodexRuntimeCache.ContainsCompleteSourceTree(
            source,
            cache,
            allowManagedTrayIconOverrides: true,
            out _,
            out _));

        File.WriteAllText(Path.Combine(cache, "resources", "app.asar"), "trusted");
        File.WriteAllText(Path.Combine(cache, "resources", "unexpected.dll"), "extra");
        Assert.False(CodexRuntimeCache.ContainsCompleteSourceTree(
            source,
            cache,
            allowManagedTrayIconOverrides: true,
            out _,
            out _));

        File.Delete(Path.Combine(cache, "resources", "unexpected.dll"));
        Assert.True(CodexRuntimeCache.ContainsCompleteSourceTree(
            source,
            cache,
            allowManagedTrayIconOverrides: true,
            out var count,
            out var bytes));
        Assert.Equal(2, count);
        Assert.Equal(12, bytes);
    }

    [Fact]
    public void MultilineMcpArgumentsAreParsedAndReplacedAsOneAssignment()
    {
        using var fixture = new DirectoryFixture();
        var config = Path.Combine(fixture.Root, "config.toml");
        File.WriteAllText(config, """
            [mcp_servers.demo]
            command = "node"
            args = [
              "old-one",
              "old-two", # retained comment
            ]
            enabled = true
            """);

        var document = ProfileConfigDocument.Load(config);
        Assert.Equal(["old-one", "old-two"], Assert.Single(document.GetMcpServers()).Arguments);

        document.UpsertMcpServer("demo", "STDIO", "node", ["new"], true);
        document.SaveAtomic(config);

        var saved = File.ReadAllText(config);
        Assert.DoesNotContain("old-one", saved, StringComparison.Ordinal);
        Assert.DoesNotContain("old-two", saved, StringComparison.Ordinal);
        Assert.Equal(
            ["new"],
            Assert.Single(ProfileConfigDocument.Load(config).GetMcpServers()).Arguments);
    }

    [Theory]
    [InlineData("env", "\"OPENAI_API_KEY\" = \"secret\"")]
    [InlineData("http_headers", "\"Authorization\" = \"Bearer secret\"")]
    public void QuotedKeysInSensitiveMcpTablesBlockImport(string table, string assignment)
    {
        using var fixture = new DirectoryFixture();
        var config = Path.Combine(fixture.Root, "config.toml");
        File.WriteAllText(config, $"""
            [mcp_servers.demo]
            command = "node"

            [mcp_servers.demo.{table}]
            {assignment}
            """);

        var info = Assert.Single(ProfileConfigDocument.Load(config).GetMcpServers());
        Assert.True(info.ContainsSensitiveValues);
    }

    [Fact]
    public void QuotedSectionNamesAreUpdatedWithoutCreatingDuplicates()
    {
        using var fixture = new DirectoryFixture();
        var config = Path.Combine(fixture.Root, "config.toml");
        File.WriteAllText(config, """
            [plugins."foo.bar"]
            enabled = false
            """);

        var document = ProfileConfigDocument.Load(config);
        document.SetPluginEnabled("foo.bar", true);
        document.SaveAtomic(config);

        var saved = File.ReadAllText(config);
        Assert.Equal(1, saved.Split("[plugins.", StringSplitOptions.None).Length - 1);
        Assert.True(ProfileConfigDocument.Load(config).IsPluginEnabled("foo.bar"));
    }

    [Fact]
    public void RestoreAutomaticallyRollsBackEarlierResourcesWhenConfigCommitFails()
    {
        using var fixture = new DirectoryFixture();
        var paths = fixture.CreatePaths();
        paths.EnsureWorkProfileDirectories();
        var snapshots = new ProfileSnapshotService(paths);
        var skillFile = Path.Combine(paths.CompanySkills, "demo", "SKILL.md");
        var memoryFile = Path.Combine(paths.CompanyMemories, "note.md");
        Directory.CreateDirectory(Path.GetDirectoryName(skillFile)!);
        Directory.CreateDirectory(Path.GetDirectoryName(memoryFile)!);
        File.WriteAllText(paths.CompanyConfig, "model = \"snapshot\"");
        File.WriteAllText(skillFile, "snapshot-skill");
        File.WriteAllText(memoryFile, "snapshot-memory");
        var snapshot = snapshots.CreateSnapshot("rollback-source");

        File.WriteAllText(skillFile, "before-restore-skill");
        File.WriteAllText(memoryFile, "before-restore-memory");
        File.Delete(paths.CompanyConfig);
        Directory.CreateDirectory(paths.CompanyConfig);

        var exception = Assert.ThrowsAny<Exception>(() => snapshots.Restore(snapshot.ArchivePath));
        Assert.True(exception is IOException or UnauthorizedAccessException);

        Assert.Equal("before-restore-skill", File.ReadAllText(skillFile));
        Assert.Equal("before-restore-memory", File.ReadAllText(memoryFile));
    }

    [Fact]
    public void SharedOperationGateRejectsASecondConcurrentOwner()
    {
        using var fixture = new DirectoryFixture();
        var paths = fixture.CreatePaths();
        paths.EnsureRuntimeDirectories();
        using var first = LauncherOperationGate.Acquire(paths);

        Assert.Throws<TimeoutException>(() =>
            LauncherOperationGate.Acquire(paths, TimeSpan.FromMilliseconds(120)));
    }

    [Fact]
    public void RuntimeCacheManifestRecoversProfileIdentityWithoutLauncherState()
    {
        using var fixture = new DirectoryFixture();
        var paths = fixture.CreatePaths();
        var profileId = Guid.NewGuid().ToString("N");
        var cacheRoot = Path.Combine(paths.RuntimeCacheRoot, "versions", "test-cache");
        var executable = Path.Combine(cacheRoot, "app", "ChatGPT.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(executable)!);
        File.WriteAllText(executable, "test");
        File.WriteAllText(
            Path.Combine(cacheRoot, "cache-manifest.json"),
            JsonSerializer.Serialize(new { ProfileId = profileId }));

        Assert.Equal(
            profileId,
            ProcessInventory.TryReadRuntimeCacheProfileId(paths, executable));

        File.Delete(Path.Combine(cacheRoot, "cache-manifest.json"));
        Assert.Null(ProcessInventory.TryReadRuntimeCacheProfileId(paths, executable));
    }

    [Fact]
    public void PathValidationRejectsAnIntermediateDirectoryReparsePoint()
    {
        using var fixture = new DirectoryFixture();
        var outside = Path.Combine(fixture.Root, "outside");
        var owner = Path.Combine(fixture.Root, "owner");
        var link = Path.Combine(owner, "redirected");
        Directory.CreateDirectory(Path.Combine(outside, "child"));
        Directory.CreateDirectory(owner);
        try
        {
            Directory.CreateSymbolicLink(link, outside);
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or IOException)
        {
            // Some Windows policies disable unprivileged symbolic-link creation.
            return;
        }

        Assert.Throws<InvalidDataException>(() =>
            LauncherPaths.EnsureNoReparsePoints(Path.Combine(link, "child")));
    }

    private sealed class DirectoryFixture : IDisposable
    {
        public DirectoryFixture()
        {
            Root = Path.Combine(
                Path.GetTempPath(),
                "CodexChannelLauncher.CoreSafety.Tests",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
        }

        public string Root { get; }

        public LauncherPaths CreatePaths()
        {
            var user = Path.Combine(Root, "user");
            var local = Path.Combine(Root, "local");
            var roaming = Path.Combine(Root, "roaming");
            return new LauncherPaths(new LauncherPathOverrides(
                user,
                local,
                roaming,
                Path.Combine(user, ".codex"),
                Path.Combine(roaming, "Codex", "web", "Codex"),
                Path.Combine(local, "launcher-runtime")));
        }

        public void Dispose()
        {
            if (Directory.Exists(Root))
            {
                Directory.Delete(Root, true);
            }
        }
    }
}
