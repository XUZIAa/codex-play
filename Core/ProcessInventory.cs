using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace CodexChannelLauncher.Core;

public static class ProcessInventory
{
    private const uint SnapshotProcesses = 0x00000002;
    private static readonly IntPtr InvalidHandleValue = new(-1);

    public static IReadOnlyList<ChatGptProcessSnapshot> GetChatGptRoots()
    {
        var parents = ReadParentProcessMap();
        var all = new List<ChatGptProcessSnapshot>();

        foreach (var process in GetDesktopProcesses())
        {
            try
            {
                var path = process.MainModule?.FileName ?? string.Empty;
                if (!IsDesktopExecutable(path))
                {
                    continue;
                }

                var parent = parents.GetValueOrDefault(process.Id);
                all.Add(new ChatGptProcessSnapshot(
                    process.Id,
                    parent,
                    process.StartTime.ToUniversalTime(),
                    path));
            }
            catch
            {
                // Ignore protected/transient children; root detection remains conservative.
            }
            finally
            {
                process.Dispose();
            }
        }

        var chatGptIds = all.Select(item => item.ProcessId).ToHashSet();
        return all
            .Where(item => !chatGptIds.Contains(item.ParentProcessId))
            .OrderBy(item => item.StartedAtUtc)
            .ToArray();
    }

    public static bool IsAlive(ProcessMarker? marker)
    {
        if (marker is null)
        {
            return false;
        }

        try
        {
            using var process = Process.GetProcessById(marker.ProcessId);
            var path = process.MainModule?.FileName ?? string.Empty;
            if (process.HasExited || !IsDesktopExecutable(path) ||
                !path.Equals(marker.ExecutablePath, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var delta = (process.StartTime.ToUniversalTime() - marker.StartedAtUtc).Duration();
            return delta < TimeSpan.FromSeconds(2);
        }
        catch
        {
            return false;
        }
    }

    public static IReadOnlyList<ChatGptProcessOwnership> ClassifyChatGptRoots(
        LauncherPaths paths,
        IReadOnlyList<ChatGptProcessSnapshot>? roots = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        roots ??= GetChatGptRoots();
        return roots.Select(process =>
        {
            var isRuntimeCache = LauncherPaths.IsUnder(
                process.ExecutablePath,
                paths.RuntimeCacheRoot);
            return new ChatGptProcessOwnership(
                process,
                isRuntimeCache,
                isRuntimeCache ? TryReadRuntimeCacheProfileId(paths, process.ExecutablePath) : null);
        }).ToArray();
    }

    public static bool IsProfileMutationBlocked(
        LauncherPaths paths,
        string profileId,
        ProcessMarker? stateMarker = null,
        IReadOnlySet<string>? registeredProfileIds = null)
    {
        var ownership = ClassifyChatGptRoots(paths);
        if (stateMarker is not null &&
            ownership.Any(item => item.Process.ProcessId == stateMarker.ProcessId &&
                                  IsSameProcess(item.Process, stateMarker)))
        {
            return true;
        }

        return ownership.Any(item =>
            item.IsRuntimeCache &&
            (string.IsNullOrWhiteSpace(item.ProfileId) ||
             item.ProfileId.Equals(profileId, StringComparison.OrdinalIgnoreCase) ||
             registeredProfileIds is not null &&
             !registeredProfileIds.Contains(item.ProfileId)));
    }

    public static bool IsPersonalRunning(LauncherPaths paths) =>
        ClassifyChatGptRoots(paths).Any(item => !item.IsRuntimeCache);

    private static IEnumerable<Process> GetDesktopProcesses()
    {
        foreach (var process in Process.GetProcessesByName("ChatGPT"))
        {
            yield return process;
        }

        foreach (var process in Process.GetProcessesByName("Codex"))
        {
            yield return process;
        }
    }

    private static bool IsDesktopExecutable(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var file = Path.GetFileName(path);
        var app = Path.GetDirectoryName(path);
        if (app is null || !string.Equals(Path.GetFileName(app), "app", StringComparison.OrdinalIgnoreCase) ||
            !(file.Equals("ChatGPT.exe", StringComparison.OrdinalIgnoreCase) ||
              file.Equals("Codex.exe", StringComparison.OrdinalIgnoreCase))) return false;
        var root = Directory.GetParent(app);
        return root is not null &&
            (root.Name.StartsWith("OpenAI.Codex_", StringComparison.OrdinalIgnoreCase) &&
             root.Name.EndsWith("_x64__2p2nqsd0c76g0", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(root.Parent?.Name, "versions", StringComparison.OrdinalIgnoreCase) &&
             string.Equals(root.Parent?.Parent?.Name, "runtime-cache", StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsSameProcess(ChatGptProcessSnapshot process, ProcessMarker marker) =>
        process.ProcessId == marker.ProcessId &&
        (process.StartedAtUtc - marker.StartedAtUtc).Duration() < TimeSpan.FromSeconds(2);

    internal static string? TryReadRuntimeCacheProfileId(
        LauncherPaths paths,
        string executablePath)
    {
        try
        {
            var executable = Path.GetFullPath(executablePath);
            var appDirectory = Path.GetDirectoryName(executable);
            var cacheDirectory = appDirectory is null ? null : Path.GetDirectoryName(appDirectory);
            var versionsRoot = Path.Combine(paths.RuntimeCacheRoot, "versions");
            if (appDirectory is null ||
                cacheDirectory is null ||
                !Path.GetFileName(appDirectory).Equals("app", StringComparison.OrdinalIgnoreCase) ||
                !LauncherPaths.IsUnder(cacheDirectory, versionsRoot))
            {
                return null;
            }

            LauncherPaths.EnsureNoReparsePoints(cacheDirectory);
            var manifestPath = Path.Combine(cacheDirectory, "cache-manifest.json");
            LauncherPaths.EnsureNoReparsePoints(manifestPath);
            if (!File.Exists(manifestPath))
            {
                return null;
            }

            using var document = JsonDocument.Parse(File.ReadAllText(manifestPath));
            if (!document.RootElement.TryGetProperty("ProfileId", out var profileProperty) ||
                profileProperty.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            var profileId = profileProperty.GetString();
            return IsSafeProfileId(profileId) ? profileId : null;
        }
        catch
        {
            return null;
        }
    }

    private static bool IsSafeProfileId(string? profileId) =>
        !string.IsNullOrWhiteSpace(profileId) &&
        profileId.Length <= 64 &&
        profileId.All(character =>
            char.IsAsciiLetterOrDigit(character) || character is '-' or '_');

    internal static Dictionary<string, ChatGptProcessSnapshot> SelectSwitchTargets(
        IReadOnlyList<ChatGptProcessOwnership> roots, string? source, string target)
    {
        var result = new Dictionary<string, ChatGptProcessSnapshot>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots)
        {
            var id = root.IsRuntimeCache ? root.ProfileId : AccountVault.Personal;
            if (id == null) continue;
            var key = id.Equals(target, StringComparison.OrdinalIgnoreCase) ? target :
                id.Equals(source, StringComparison.OrdinalIgnoreCase) ? source : null;
            if (key != null && !result.TryAdd(key, root.Process))
                throw new InvalidOperationException("同一环境有多个 Codex 进程，请手动关闭后重试。");
        }
        return result;
    }

    internal static ChatGptProcessSnapshot? FindCloseTarget(LauncherPaths paths, string? profileId, string? installLocation)
    {
        var matches = ClassifyChatGptRoots(paths).Where(item => profileId is null
            ? !item.IsRuntimeCache && installLocation is not null &&
              string.Equals(Path.GetDirectoryName(item.Process.ExecutablePath),
                  Path.Combine(installLocation, "app"), StringComparison.OrdinalIgnoreCase)
            : item.IsRuntimeCache && string.Equals(item.ProfileId, profileId, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (matches.Length > 1)
            throw new InvalidOperationException("检测到多个匹配进程，无法安全关闭。");
        return matches.SingleOrDefault()?.Process;
    }

    internal static async Task<bool> CloseDesktopAsync(ChatGptProcessSnapshot target, bool force)
    {
        using var current = Process.GetCurrentProcess();
        using var process = Process.GetProcessById(target.ProcessId);
        _ = process.SafeHandle;
        if (process.HasExited) return true;
        if (process.SessionId != current.SessionId ||
            process.StartTime.ToUniversalTime() != target.StartedAtUtc ||
            !string.Equals(process.MainModule?.FileName, target.ExecutablePath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("进程身份已变化，已取消关闭。");

        if (force) process.Kill();
        else if (!process.CloseMainWindow()) return process.HasExited;

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested) { return process.HasExited; }
        return true;
    }

    public static bool TryFocus(ProcessMarker? marker)
    {
        if (!IsAlive(marker))
        {
            return false;
        }

        try
        {
            using var process = Process.GetProcessById(marker!.ProcessId);
            process.Refresh();
            var handle = process.MainWindowHandle;
            if (handle == IntPtr.Zero)
            {
                return false;
            }

            ShowWindow(handle, 9);
            return SetForegroundWindow(handle);
        }
        catch
        {
            return false;
        }
    }

    private static Dictionary<int, int> ReadParentProcessMap()
    {
        var result = new Dictionary<int, int>();
        var snapshot = CreateToolhelp32Snapshot(SnapshotProcesses, 0);
        if (snapshot == InvalidHandleValue)
        {
            return result;
        }

        try
        {
            var entry = new ProcessEntry32 { Size = (uint)Marshal.SizeOf<ProcessEntry32>() };
            if (!Process32First(snapshot, ref entry))
            {
                return result;
            }

            do
            {
                result[(int)entry.ProcessId] = (int)entry.ParentProcessId;
                entry.Size = (uint)Marshal.SizeOf<ProcessEntry32>();
            }
            while (Process32Next(snapshot, ref entry));
        }
        finally
        {
            CloseHandle(snapshot);
        }

        return result;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry32
    {
        public uint Size;
        public uint Usage;
        public uint ProcessId;
        public IntPtr DefaultHeapId;
        public uint ModuleId;
        public uint Threads;
        public uint ParentProcessId;
        public int PriorityClassBase;
        public uint Flags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string ExecutableFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32First(IntPtr snapshot, ref ProcessEntry32 entry);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32Next(IntPtr snapshot, ref ProcessEntry32 entry);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr window, int command);
}
