using System.Text.Json;
using CodexChannelLauncher.Core;
using Xunit;

namespace CodexChannelLauncher.Tests;

public sealed class CoreSafetyRegressionTests
{
    [Fact]
    public void LegacyPreferencesKeepRulesAndAcceptAppearanceOptions()
    {
        using var fixture = new DirectoryFixture();
        var paths = fixture.CreatePaths();
        paths.EnsureRuntimeDirectories();
        File.WriteAllText(paths.PreferencesFile, """{"SchemaVersion":1,"AllowParallel":true,"Environments":{"work":{"AccountLabel":"dev"}}}""");
        var prefs = EnvironmentPreferences.Read(paths);
        Assert.True(prefs.CloseToTray);
        Assert.Equal("Microsoft YaHei UI", prefs.FontFamily);
        EnvironmentPreferences.Update(paths, options =>
        {
            options.CloseToTray = false;
            options.FontFamily = "SimSun";
            options.WallpaperOpacity = .35;
            options.WallpaperBlur = 7;
        });
        prefs = EnvironmentPreferences.Read(paths);
        Assert.True(prefs.AllowParallel);
        Assert.Equal("dev", prefs.For("work").AccountLabel);
        Assert.False(prefs.CloseToTray);
        Assert.Equal("SimSun", prefs.FontFamily);
        Assert.Equal(.35, prefs.WallpaperOpacity);
        Assert.Equal(7, prefs.WallpaperBlur);
    }

    [Fact]
    public void UnknownLimitsDoNotShowInventedPercentages()
    {
        using var empty = JsonDocument.Parse("""{"result":{"rateLimits":{"primary":null}}}""");
        Assert.Empty(AccountUsage.ParseLimits(empty.RootElement).Windows);
        using var response = JsonDocument.Parse("""{"result":{"rateLimits":{"planType":"plus","primary":{"usedPercent":18,"windowDurationMins":300},"secondary":{"usedPercent":100,"windowDurationMins":10080}}}}""");
        var usage = AccountUsage.ParseLimits(response.RootElement);
        Assert.Equal("plus", usage.Plan);
        Assert.Equal(82, usage.Windows[0].Remaining);
        Assert.Equal(0, usage.Windows[1].Remaining);
    }

    [Fact]
    public void SwitchingLoginInvalidatesEnvironmentQuota()
    {
        var cache = new UsageCache();
        cache.Track("a", 7);
        cache.Set("a", new UsageSnapshot("plus", [], "first"));
        cache.Set("b", new UsageSnapshot("team", [], "second"));
        Assert.False(cache.Track("a", 7));
        Assert.True(cache.Track("a", 9));
        Assert.Null(cache.Get("a"));
        Assert.NotNull(cache.Get("b"));
        cache.Clear();
        Assert.Null(cache.Get("b"));
    }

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
    public void AccountDirectorySurvivesReleaseNewSignInRefreshAndReassignment()
    {
        using var fixture = new DirectoryFixture();
        var paths = fixture.CreatePaths();
        paths.EnsureRuntimeDirectories();
        Directory.CreateDirectory(paths.PersonalCodexHome);
        var other = paths.CreateProfileScope("work");
        other.EnsureWorkProfileDirectories();
        File.WriteAllBytes(paths.PersonalAuth, TestLogin("one"));
        File.WriteAllBytes(other.CompanyAuth, TestLogin("two"));
        AccountVault Load()
        {
            var vault = new AccountVault(paths, [TestProfile("work")]);
            vault.Load();
            return vault;
        }

        var first = Load();
        first.Move(null, "work", _ => { });
        var legacy = File.ReadAllBytes(paths.AccountVaultFile);
        var initial = Load().Synchronize();
        Assert.Equal(2, initial.Entries.Count);
        Assert.All(initial.Entries, entry => Assert.Equal(AccountStatus.Normal, entry.Status));
        Assert.Equal(legacy, File.ReadAllBytes(paths.AccountVaultFile));
        var saved = initial.Entries.Single(e => e.EnvironmentId == null);
        Load().EditDetails(saved.Fingerprint, initial.Revision, "测试账号", "保留备注", AccountStatus.Normal, "unit-test-only");
        File.WriteAllBytes(other.CompanyAuth, TestLogin("three"));
        var refreshed = Load().Synchronize();
        Assert.Equal(3, refreshed.Entries.Count);
        var added = refreshed.Entries.Single(e => e.EnvironmentId == "work");
        Assert.StartsWith("three@", added.Name);
        Assert.Equal(AccountStatus.Normal, added.Status);
        Assert.Equal(refreshed.Revision, Load().Synchronize().Revision);
        Assert.Equal(legacy, File.ReadAllBytes(paths.AccountVaultFile));

        Load().Move(saved.Fingerprint, "work", _ => { });
        var assigned = Load().Synchronize();
        var account = assigned.Entries.Single(e => e.EnvironmentId == "work");
        Assert.Equal(saved.Fingerprint, account.Fingerprint);
        Assert.Equal("测试账号", account.Name);
        Assert.Equal("保留备注", account.Note);
        Assert.True(account.HasPassword);
        Assert.Equal(added.Fingerprint, assigned.Entries.Single(e => e.EnvironmentId == null).Fingerprint);
        Assert.Equal("unit-test-only", Load().ReadSavedPassword(saved.Fingerprint, assigned.Revision));
        Assert.Equal(TestLogin("two"), File.ReadAllBytes(other.CompanyAuth));
        Assert.Equal(TestLogin("one"), File.ReadAllBytes(paths.PersonalAuth));
    }

    [Fact]
    public void AccountEditsAreEncryptedAndNeverRewriteTheSignIn()
    {
        using var fixture = new DirectoryFixture();
        var paths = fixture.CreatePaths();
        var coordinator = new ProfileCoordinator(paths);
        Directory.CreateDirectory(paths.PersonalCodexHome);
        var original = TestLogin("alpha");
        File.WriteAllBytes(paths.PersonalAuth, original);
        var directory = coordinator.RefreshAccounts();
        var key = Assert.Single(directory.Entries).Fingerprint;
        coordinator.EditAccount(key, directory.Revision, "local-name", "private-note", AccountStatus.Expired, " 演示-test-value ");
        var reopened = new ProfileCoordinator(fixture.CreatePaths());
        var current = reopened.RefreshAccounts();
        var entry = Assert.Single(current.Entries);
        Assert.Equal("local-name", entry.Name);
        Assert.Equal("private-note", entry.Note);
        Assert.Equal(AccountStatus.Expired, entry.Status);
        Assert.True(entry.CanRelease);
        Assert.False(entry.CanAssign);
        Assert.True(entry.HasPassword);
        Assert.Equal(" 演示-test-value ", reopened.ReadSavedPassword(key, current.Revision));
        var encrypted = File.ReadAllBytes(paths.AccountDirectoryFile);
        Assert.DoesNotContain("private-note", System.Text.Encoding.UTF8.GetString(encrypted));
        var inside = AccountVault.Open<Dictionary<string, AccountDetails>>(encrypted);
        Assert.DoesNotContain("test-value", System.Text.Encoding.UTF8.GetString(inside[key].ProtectedPassword!));
        Assert.DoesNotContain("test-value", JsonSerializer.Serialize(entry));
        Assert.Throws<InvalidOperationException>(() =>
            coordinator.EditAccount(key, directory.Revision, "stale", "", AccountStatus.Normal, ""));
        Assert.Equal(encrypted, File.ReadAllBytes(paths.AccountDirectoryFile));
        reopened.EditAccount(key, current.Revision, "", "keep", AccountStatus.Normal, null);
        var restored = reopened.RefreshAccounts();
        Assert.Equal(" 演示-test-value ", reopened.ReadSavedPassword(key, restored.Revision));
        Assert.StartsWith("alpha@", Assert.Single(restored.Entries).Name);
        reopened.EditAccount(key, restored.Revision, "", "keep", AccountStatus.Normal, "");
        var cleared = reopened.RefreshAccounts();
        Assert.False(Assert.Single(cleared.Entries).HasPassword);
        Assert.Empty(reopened.ReadSavedPassword(key, cleared.Revision));
        Assert.Equal(original, File.ReadAllBytes(paths.PersonalAuth));
        Assert.False(File.Exists(paths.AccountVaultFile));
        Assert.False(File.Exists(paths.AccountJournalFile));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void RestrictedAccountsCanBeReleasedButNotAssignedUntilRestored(int state)
    {
        using var fixture = new DirectoryFixture();
        var paths = fixture.CreatePaths();
        paths.EnsureRuntimeDirectories();
        Directory.CreateDirectory(paths.PersonalCodexHome);
        File.WriteAllBytes(paths.PersonalAuth, TestLogin("first"));
        var other = paths.CreateProfileScope("work");
        other.EnsureWorkProfileDirectories();
        File.WriteAllBytes(other.CompanyAuth, TestLogin("second"));
        var vault = new AccountVault(paths, [TestProfile("work")]);
        vault.Load();
        var initial = vault.Synchronize();
        var key = initial.Entries.Single(a => a.EnvironmentId == AccountVault.Personal).Fingerprint;
        var stale = new AccountVault(paths, [TestProfile("work")]);
        stale.Load();
        vault.EditDetails(key, initial.Revision, "same", "note", (AccountStatus)state, null);
        Assert.Throws<InvalidOperationException>(() => stale.Move(key, "work", _ => { }));
        vault.Load();
        Assert.Throws<InvalidOperationException>(() => vault.Move(key, "work", _ => { }));
        vault.Move(null, AccountVault.Personal, _ => { });
        vault.Load();
        Assert.Throws<InvalidOperationException>(() => vault.Move(key, "work", _ => { }));
        Assert.Equal(TestLogin("second"), File.ReadAllBytes(other.CompanyAuth));
        var parked = vault.Synchronize();
        Assert.Equal((AccountStatus)state, parked.Entries.Single(x => x.Fingerprint == key).Status);
        vault.EditDetails(key, parked.Revision, "same", "note", AccountStatus.Normal, null);
        vault.Load();
        vault.Move(key, "work", _ => { });
        Assert.Equal(TestLogin("first"), File.ReadAllBytes(other.CompanyAuth));
    }

    [Fact]
    public void ExternalReplacementRetainsNotesAndDoesNotInventAnIdleSignIn()
    {
        using var fixture = new DirectoryFixture();
        var paths = fixture.CreatePaths();
        var coordinator = new ProfileCoordinator(paths);
        Directory.CreateDirectory(paths.PersonalCodexHome);
        File.WriteAllBytes(paths.PersonalAuth, TestLogin("first"));
        var initial = coordinator.RefreshAccounts();
        var key = Assert.Single(initial.Entries).Fingerprint;
        coordinator.EditAccount(key, initial.Revision, "local", "original", AccountStatus.Normal, null);
        File.WriteAllBytes(paths.PersonalAuth, TestLogin("second"));
        var updated = coordinator.RefreshAccounts();
        Assert.Equal(2, updated.Entries.Count);
        var old = updated.Entries.Single(e => e.Fingerprint == key);
        Assert.Equal("original", old.Note);
        Assert.False(old.CanAssign);
        Assert.False(old.CanRelease);
        Assert.NotNull(old.Unavailable);
        Assert.Single(coordinator.ListAccounts().Accounts);
        File.WriteAllBytes(paths.PersonalAuth, TestLogin("first", "updated-test-login"));
        var signedIn = coordinator.RefreshAccounts();
        var first = signedIn.Entries.Single(e => e.Fingerprint == key);
        Assert.Equal("local", first.Name);
        Assert.True(first.CanRelease);
        Assert.True(first.CanAssign);
    }

    [Fact]
    public void DuplicateAndReauthenticatedLoginsHaveOneRowAndNoSilentLoginWrites()
    {
        using var fixture = new DirectoryFixture();
        var paths = fixture.CreatePaths();
        paths.EnsureRuntimeDirectories();
        Directory.CreateDirectory(paths.PersonalCodexHome);
        var other = paths.CreateProfileScope("work");
        other.EnsureWorkProfileDirectories();
        File.WriteAllBytes(paths.PersonalAuth, TestLogin("first"));
        var vault = new AccountVault(paths, [TestProfile("work")]);
        vault.Load();
        vault.Move(null, AccountVault.Personal, _ => { });
        var parked = File.ReadAllBytes(paths.AccountVaultFile);
        File.WriteAllBytes(other.CompanyAuth, TestLogin("first", "rotated"));
        vault.Load(includeConflicts: true);
        Assert.Equal("work", Assert.Single(vault.Synchronize().Entries).EnvironmentId);
        Assert.Equal(parked, File.ReadAllBytes(paths.AccountVaultFile));
        File.WriteAllBytes(paths.PersonalAuth, TestLogin("first", "another"));
        vault.Load(includeConflicts: true);
        var duplicate = vault.Synchronize();
        Assert.Equal(2, duplicate.Blocked.Count);
        Assert.False(Assert.Single(duplicate.Entries).CanAssign);
        Assert.Throws<InvalidOperationException>(() => vault.Move(null, "work", _ => { }));
        Assert.Equal(parked, File.ReadAllBytes(paths.AccountVaultFile));
        Assert.Equal(TestLogin("first", "rotated"), File.ReadAllBytes(other.CompanyAuth));
        Assert.Equal(TestLogin("first", "another"), File.ReadAllBytes(paths.PersonalAuth));
    }

    [Fact]
    public void DuplicateLoginsStayVisibleOnHomeAndResolveWithoutTouchingTheOtherEnvironment()
    {
        using var fixture = new DirectoryFixture();
        var paths = fixture.CreatePaths();
        var coordinator = new ProfileCoordinator(paths);
        Directory.CreateDirectory(paths.PersonalCodexHome);
        var work = coordinator.ConfigureWorkProfile(new ProfileSetupRequest(ProfileSetupMode.Create,
            "工作空间", AuthMode: ProfileAuthMode.ChatGptAccount));
        var workspace = coordinator.CreateProfileScope(work.ProfileId).Paths;
        var original = TestLogin("one");
        File.WriteAllBytes(paths.PersonalAuth, original);
        File.WriteAllBytes(workspace.CompanyAuth, TestLogin("two"));
        var initial = coordinator.RefreshAccountView();
        var next = initial.Logins[work.ProfileId].Fingerprint;
        var keep = initial.Logins[AccountVault.Personal].Fingerprint;
        coordinator.EditAccount(keep, initial.Directory.Revision, "个人账号", "备注", AccountStatus.Normal, null);
        coordinator.ListAccounts().Move(null, work.ProfileId, _ => { });
        File.WriteAllBytes(workspace.CompanyAuth, TestLogin("one", "separate-session"));
        var conflict = coordinator.RefreshAccountView();
        Assert.Equal(2, conflict.Logins.Count);
        Assert.Equal(2, conflict.Directory.Entries.Count);
        Assert.Equal(2, conflict.Directory.Blocked.Count);
        Assert.All(conflict.Logins.Values, login =>
        {
            Assert.Equal(keep, login.Fingerprint);
            Assert.Equal("个人账号", login.Name);
        });
        Assert.Throws<InvalidOperationException>(() => coordinator.ListAccounts().Move(next, work.ProfileId, _ => { }));
        File.Delete(workspace.CompanyAuth);
        var ready = coordinator.RefreshAccountView();
        Assert.Empty(ready.Directory.Blocked);
        Assert.True(ready.Directory.Entries.Single(e => e.Fingerprint == next).CanAssign);
        coordinator.ListAccounts().Move(next, work.ProfileId, _ => { }, [AccountVault.Personal], keep);
        var assigned = coordinator.RefreshAccountView();
        Assert.Equal(next, assigned.Logins[work.ProfileId].Fingerprint);
        Assert.Equal(keep, assigned.Logins[AccountVault.Personal].Fingerprint);
        Assert.Equal(original, File.ReadAllBytes(paths.PersonalAuth));
        Assert.Equal(TestLogin("two"), File.ReadAllBytes(workspace.CompanyAuth));
    }

    [Fact]
    public void GuidedAssignmentRejectsExternalLoginChangesWhileConfirming()
    {
        using var fixture = new DirectoryFixture();
        var paths = fixture.CreatePaths();
        paths.EnsureRuntimeDirectories();
        Directory.CreateDirectory(paths.PersonalCodexHome);
        var work = paths.CreateProfileScope("work");
        work.EnsureWorkProfileDirectories();
        File.WriteAllBytes(paths.PersonalAuth, TestLogin("initial"));
        File.WriteAllBytes(work.CompanyAuth, TestLogin("replacement"));
        var vault = new AccountVault(paths, [TestProfile("work")]);
        vault.Load();
        var previous = vault.EnvironmentLogins()[AccountVault.Personal].Fingerprint;
        var next = vault.EnvironmentLogins()["work"].Fingerprint;
        vault.Move(null, "work", _ => { });
        vault.Load();
        var saved = File.ReadAllBytes(paths.AccountVaultFile);
        File.WriteAllBytes(paths.PersonalAuth, TestLogin("changed-elsewhere"));
        Assert.Throws<InvalidOperationException>(() =>
            vault.Move(next, "work", _ => { }, [AccountVault.Personal], previous));
        Assert.False(File.Exists(work.CompanyAuth));
        Assert.Equal(saved, File.ReadAllBytes(paths.AccountVaultFile));
        File.WriteAllBytes(paths.PersonalAuth, TestLogin("initial"));
        File.WriteAllBytes(work.CompanyAuth, TestLogin("unexpected"));
        Assert.Throws<InvalidOperationException>(() =>
            vault.Move(next, "work", _ => { }, [AccountVault.Personal], previous));
        Assert.Equal(TestLogin("unexpected"), File.ReadAllBytes(work.CompanyAuth));
        Assert.Equal(saved, File.ReadAllBytes(paths.AccountVaultFile));
        Assert.False(File.Exists(paths.AccountJournalFile));
    }

    [Fact]
    public void UsageBelongsToTheAccountAcrossLoginChanges()
    {
        using var fixture = new DirectoryFixture();
        var paths = fixture.CreatePaths();
        Directory.CreateDirectory(paths.PersonalCodexHome);
        File.WriteAllBytes(paths.PersonalAuth, TestLogin("first"));
        var id = AccountVault.UsageIdentity(paths.PersonalCodexHome)!;
        Assert.NotNull(id);
        var cache = new UsageCache();
        var quota = new UsageSnapshot("plus", [new("5 小时", 75, "")], "details");
        cache.Track("work", 1);
        cache.Set("work", quota, id);
        File.WriteAllBytes(paths.PersonalAuth, TestLogin("first", "rotated"));
        Assert.Equal(id, AccountVault.UsageIdentity(paths.PersonalCodexHome));
        File.WriteAllBytes(paths.PersonalAuth, TestLogin("second"));
        var next = AccountVault.UsageIdentity(paths.PersonalCodexHome)!;
        Assert.NotEqual(id, next);
        cache.Track("work", 2);
        Assert.Null(cache.Get("work"));
        Assert.Null(cache.ForAccount(next));
        Assert.Same(quota, cache.ForAccount(id));
        File.WriteAllText(paths.PersonalConfig, "cli_auth_credentials_store = \"keyring\"");
        Assert.Null(AccountVault.UsageIdentity(paths.PersonalCodexHome));
    }

    [Fact]
    public async Task QuotaRejectsChangedAccountsBeforeAndDuringTheRequest()
    {
        using var fixture = new DirectoryFixture();
        var paths = fixture.CreatePaths();
        var home = paths.PersonalCodexHome;
        Directory.CreateDirectory(home);
        File.WriteAllBytes(paths.PersonalAuth, TestLogin("before"));
        var expected = AccountVault.UsageIdentity(home)!;
        var result = new UsageSnapshot("plus", [new("5 小时", 88, "")], "test");
        var stable = await AccountUsage.ReadVerifiedAsync(home, expected, () =>
        {
            File.WriteAllBytes(paths.PersonalAuth, TestLogin("before", "rotated"));
            return Task.FromResult(result);
        });
        Assert.Equal(expected, stable.Fingerprint);
        Assert.Same(result, stable.Usage);
        var changed = await AccountUsage.ReadVerifiedAsync(home, expected, () =>
        {
            File.WriteAllBytes(paths.PersonalAuth, TestLogin("after"));
            return Task.FromResult(result);
        });
        Assert.Null(changed.Fingerprint);
        Assert.Empty(changed.Usage.Windows);
        var stale = await AccountUsage.ReadVerifiedAsync(home, expected,
            () => throw new InvalidOperationException("不应发起请求"));
        Assert.Null(stale.Fingerprint);
        Assert.Empty(stale.Usage.Windows);
        await Assert.ThrowsAsync<OperationCanceledException>(() => AccountUsage.ReadVerifiedAsync(home,
            AccountVault.UsageIdentity(home), () => throw new OperationCanceledException()));
    }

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
    public void SwitchOnlyClosesTheSelectedSourceAndTarget()
    {
        var personal = new ChatGptProcessSnapshot(1, 0, DateTime.UnixEpoch, "personal");
        var work = personal with { ProcessId = 2, ExecutablePath = "work" };
        ChatGptProcessOwnership[] roots =
        [
            new(personal, false, null),
            new(work, true, "work"),
            new(work with { ProcessId = 3 }, true, "other"),
            new(work with { ProcessId = 4 }, true, null)
        ];
        var both = ProcessInventory.SelectSwitchTargets(roots, AccountVault.Personal, "work");
        Assert.Equal(2, both.Count);
        Assert.Equal(personal, both[AccountVault.Personal]);
        Assert.Equal(work, both["work"]);
        Assert.Equal(work, Assert.Single(ProcessInventory.SelectSwitchTargets(roots, null, "work")).Value);
        Assert.Equal(personal, Assert.Single(ProcessInventory.SelectSwitchTargets(roots, null, AccountVault.Personal)).Value);
        Assert.Equal(work, Assert.Single(ProcessInventory.SelectSwitchTargets(roots, "work", "stopped")).Value);
        Assert.Empty(ProcessInventory.SelectSwitchTargets(roots, null, "stopped"));
        Assert.Throws<InvalidOperationException>(() => ProcessInventory.SelectSwitchTargets(
            [.. roots, new(work with { ProcessId = 5 }, true, "WORK")], null, "work"));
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
