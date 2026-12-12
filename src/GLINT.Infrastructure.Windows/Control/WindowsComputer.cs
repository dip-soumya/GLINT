using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using GLINT.Core.Agent;
using GLINT.Core.Voice;

namespace GLINT.Infrastructure.Windows.Control;

/// <summary>
/// GLINT's hands on Windows: SendInput for mouse and keyboard (physical pixels; the app is per-monitor DPI aware),
/// UI Automation for the front window's controls, the shell and the Start menu's app list for opening things, PowerShell, HTTP and files.
/// Input into apps running as administrator is blocked by Windows and reported as a failure.
/// </summary>
public sealed partial class WindowsComputer(IScreenCapture screen) : IComputer, IDisposable
{
    internal const int MaxReadChars = 20_000;
    internal const int MaxOutputChars = 6_000;
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromMinutes(2);
    private readonly HttpClient _http = CreateHttp();
    /// <summary>Start menu apps (name → AppUserModelID), loaded in the background at startup; reloaded when a name isn't found.</summary>
    private Task<Dictionary<string, string>> _startApps = LoadStartAppsAsync();
    private long _startAppsLoadedAt = Environment.TickCount64;

    /// <summary>Spoken app names that aren't the name Windows registers them under.</summary>
    private static readonly Dictionary<string, string> Apps = new(StringComparer.OrdinalIgnoreCase)
    {
        ["word"] = "winword", ["microsoft word"] = "winword", ["excel"] = "excel", ["powerpoint"] = "powerpnt",
        ["outlook"] = "outlook", ["chrome"] = "chrome", ["google chrome"] = "chrome", ["edge"] = "msedge",
        ["microsoft edge"] = "msedge", ["firefox"] = "firefox", ["calculator"] = "calc", ["paint"] = "mspaint",
        ["file explorer"] = "explorer", ["files"] = "explorer", ["settings"] = "ms-settings:", ["terminal"] = "wt",
        ["command prompt"] = "cmd", ["task manager"] = "taskmgr", ["snipping tool"] = "snippingtool",
        ["store"] = "ms-windows-store:", ["microsoft store"] = "ms-windows-store:", ["camera"] = "microsoft.windows.camera:",
        ["clock"] = "ms-clock:", ["mail"] = "outlookmail:", ["whatsapp"] = "whatsapp:", ["spotify"] = "spotify:"
    };

    public IReadOnlyDictionary<string, string> Folders { get; } = KnownFolders();

    public Task<ScreenShot?> CaptureScreenAsync(CancellationToken ct = default) => screen.CaptureScreenAsync(ct);

    public async Task ClickAsync(int x, int y, MouseButton button, int clicks, CancellationToken ct = default)
    {
        await GlideToAsync(x, y, ct);
        var (down, up) = button switch
        {
            MouseButton.Right => (MOUSEEVENTF_RIGHTDOWN, MOUSEEVENTF_RIGHTUP),
            MouseButton.Middle => (MOUSEEVENTF_MIDDLEDOWN, MOUSEEVENTF_MIDDLEUP),
            _ => (MOUSEEVENTF_LEFTDOWN, MOUSEEVENTF_LEFTUP)
        };
        for (var i = 0; i < Math.Clamp(clicks, 1, 3); i++)
        {
            Send([Mouse(down), Mouse(up)]);
            if (i + 1 < clicks) await Task.Delay(60, ct);
        }
    }

    public async Task DragAsync(int fromX, int fromY, int toX, int toY, CancellationToken ct = default)
    {
        await GlideToAsync(fromX, fromY, ct);
        Send([Mouse(MOUSEEVENTF_LEFTDOWN)]);
        try { await GlideToAsync(toX, toY, ct, steps: 20); }
        finally { Send([Mouse(MOUSEEVENTF_LEFTUP)]); }
    }

    public async Task ScrollAsync(int x, int y, int notches, CancellationToken ct = default)
    {
        await GlideToAsync(x, y, ct);
        Send([Mouse(MOUSEEVENTF_WHEEL, notches * WHEEL_DELTA)]);
    }

    public async Task TypeAsync(string text, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        var batch = new List<INPUT>();
        foreach (var c in text.Replace("\r\n", "\n", StringComparison.Ordinal))
        {
            if (c == '\r') continue;
            if (c is '\n' or '\t')
            {
                var vk = c == '\n' ? VK_RETURN : VK_TAB;
                batch.Add(Key(vk, up: false));
                batch.Add(Key(vk, up: true));
            }
            else
            {
                batch.Add(new INPUT { type = INPUT_KEYBOARD, ki = new KEYBDINPUT { wScan = c, dwFlags = KEYEVENTF_UNICODE } });
                batch.Add(new INPUT { type = INPUT_KEYBOARD, ki = new KEYBDINPUT { wScan = c, dwFlags = KEYEVENTF_UNICODE | KEYEVENTF_KEYUP } });
            }
            // Small batches with a breather: apps (Notepad, Word, browsers) drop keys from one big burst.
            if (batch.Count < 16) continue;
            Send([.. batch]);
            batch.Clear();
            await Task.Delay(10, ct);
        }
        if (batch.Count > 0) Send([.. batch]);
    }

    public async Task PressAsync(string keys, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(keys);
        var parts = keys.ToLowerInvariant().Replace(" ", "", StringComparison.Ordinal).Split('+', StringSplitOptions.RemoveEmptyEntries);
        var vks = parts.Select(p => VirtualKey(p) ?? throw new ArgumentException($"unknown key \"{p}\"")).ToList();
        var inputs = new List<INPUT>();
        foreach (var vk in vks) inputs.Add(Key(vk, up: false));
        for (var i = vks.Count - 1; i >= 0; i--) inputs.Add(Key(vks[i], up: true));
        Send([.. inputs]);
        await Task.Delay(150, ct); // shortcuts open tabs, menus and dialogs; let them appear before the next keystroke
    }

    public IReadOnlyList<WindowInfo> Windows() => [.. ListWindows().Select(w => w.Info)];

    public Task<IReadOnlyList<UiElement>> ElementsAsync(CancellationToken ct = default)
    {
        var hwnd = GetForegroundWindow();
        GetWindowThreadProcessId(hwnd, out var pid);
        return hwnd == 0 || pid == Environment.ProcessId ? Task.FromResult<IReadOnlyList<UiElement>>([]) : UiTree.ReadAsync(hwnd, ct);
    }

    public async Task FocusAsync(string title, CancellationToken ct = default)
    {
        var hwnd = FindWindow(title);
        if (IsIconic(hwnd)) ShowWindow(hwnd, SW_RESTORE);
        // Windows only lets the app the user last gave input to change the foreground; a tap of Alt counts as that.
        Send([Key(VK_MENU, up: false), Key(VK_MENU, up: true)]);
        SetForegroundWindow(hwnd);
        await Task.Delay(250, ct);
        if (GetForegroundWindow() != hwnd) throw new ComputerActionException($"Windows didn't let \"{title}\" come to the front");
    }

    public async Task CloseAsync(string title, CancellationToken ct = default)
    {
        if (!PostMessageW(FindWindow(title), WM_CLOSE, 0, 0)) throw new ComputerActionException($"couldn't close \"{title}\"");
        await Task.Delay(300, ct);
    }

    private static nint FindWindow(string title)
    {
        var t = title.Trim().Trim('"');
        var windows = ListWindows();
        var match = windows.FirstOrDefault(w => w.Info.Title.Equals(t, StringComparison.OrdinalIgnoreCase));
        if (match.Hwnd == 0) match = windows.FirstOrDefault(w => w.Info.Title.Contains(t, StringComparison.OrdinalIgnoreCase));
        return match.Hwnd != 0 ? match.Hwnd : throw new ComputerActionException($"no open window is titled \"{t}\"");
    }

    private static unsafe List<(nint Hwnd, WindowInfo Info)> ListWindows()
    {
        var found = new List<(nint, WindowInfo)>();
        var handle = GCHandle.Alloc(found);
        try { _ = EnumWindows(&Collect, GCHandle.ToIntPtr(handle)); } // a partial list is still useful
        finally { handle.Free(); }
        return found;
    }

    /// <summary>Keeps windows a person would see: visible, titled, not hidden (cloaked), not tool windows, not GLINT's.</summary>
    [UnmanagedCallersOnly]
    private static unsafe int Collect(nint hwnd, nint state)
    {
        try
        {
            if (!IsWindowVisible(hwnd) || (GetWindowLongPtrW(hwnd, GWL_EXSTYLE) & WS_EX_TOOLWINDOW) != 0) return 1;
            if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out var cloaked, sizeof(int)) == 0 && cloaked != 0) return 1;
            var buffer = stackalloc char[256];
            var length = GetWindowTextW(hwnd, buffer, 256);
            if (length == 0) return 1;
            var title = new string(buffer, 0, length);
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == Environment.ProcessId || title == "Program Manager") return 1;
            string app;
            try { using var p = Process.GetProcessById(pid); app = p.ProcessName; }
            catch (ArgumentException) { app = "?"; }
            ((List<(nint, WindowInfo)>)GCHandle.FromIntPtr(state).Target!).Add((hwnd, new WindowInfo(IsIconic(hwnd) ? title + " (minimized)" : title, app)));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { } // never let an exception cross into native code
        return 1;
    }

    public async Task<IReadOnlyList<string>> InstalledAppsAsync(CancellationToken ct = default) =>
        [.. (await _startApps.WaitAsync(ct)).Keys.Where(AppNames.IsApp).Order(StringComparer.OrdinalIgnoreCase)];

    public Task<IReadOnlyList<FoundFile>> FindFilesAsync(FileQuery query, CancellationToken ct = default) =>
        FileIndex.FindAsync(query, Folders.Where(f => f.Key != "Home").Select(f => f.Value), ct);

    public async Task OpenAsync(string target, CancellationToken ct = default)
    {
        var t = target.Trim().Trim('"');
        if (AppLinks.Prefer(t, (await _startApps.WaitAsync(ct)).Keys) is { } inApp) t = inApp;
        var path = LooksLikePath(t) ? ResolvePath(t) : null;
        var file = Uri.TryCreate(t, UriKind.Absolute, out var uri) && !uri.IsFile ? t
            : Domain().IsMatch(t) && !Executable().IsMatch(t) ? "https://" + t
            : path is not null && Exists(path) ? path
            : path is not null ? throw new ComputerActionException($"{path} doesn't exist")
            : Folders.GetValueOrDefault(KnownFolderName(t));
        if (file is not null)
        {
            if (!TryShellOpen(file)) throw new ComputerActionException($"Windows couldn't open {file}");
            return;
        }
        // An app by name: the Start menu's list covers Store apps and installed programs alike.
        if (await FindStartAppAsync(t, ct) is { } appId)
        {
            using var p = Process.Start("explorer.exe", @"shell:AppsFolder\" + appId);
            return;
        }
        if (!TryShellOpen(Apps.GetValueOrDefault(t, t))) throw new ComputerActionException($"there's no app called \"{t}\" on this PC");
    }

    private async Task<string?> FindStartAppAsync(string name, CancellationToken ct)
    {
        var apps = await _startApps.WaitAsync(ct);
        if (AppNames.Best(apps.Keys, name) is { } hit) return apps[hit];
        if (Environment.TickCount64 - _startAppsLoadedAt < 30_000) return null;
        // Maybe installed since GLINT started.
        (_startApps, _startAppsLoadedAt) = (LoadStartAppsAsync(), Environment.TickCount64);
        apps = await _startApps.WaitAsync(ct);
        return AppNames.Best(apps.Keys, name) is { } again ? apps[again] : null;
    }

    private static async Task<Dictionary<string, string>> LoadStartAppsAsync()
    {
        var apps = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var psi = new ProcessStartInfo("powershell.exe")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8
            };
            foreach (var arg in (string[])["-NoProfile", "-NonInteractive", "-Command",
                "[Console]::OutputEncoding=[Text.Encoding]::UTF8; Get-StartApps | ForEach-Object { $_.Name + \"`t\" + $_.AppID }"])
                psi.ArgumentList.Add(arg);
            using var process = Process.Start(psi)!;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var output = await process.StandardOutput.ReadToEndAsync(timeout.Token);
            foreach (var line in output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                if (line.Split('\t') is [var name, var id] && name.Length > 0 && id.Length > 0) apps.TryAdd(name, id);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or OperationCanceledException or IOException)
        {
            // No list: opening by name falls back to the shell.
        }
        return apps;
    }

    public async Task<string> RunAsync(string command, CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = Folders["Home"]
        };
        foreach (var arg in (string[])["-NoProfile", "-NonInteractive", "-Command", "[Console]::OutputEncoding=[Text.Encoding]::UTF8; " + command])
            psi.ArgumentList.Add(arg);
        using var process = Process.Start(psi) ?? throw new ComputerActionException("PowerShell didn't start");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(CommandTimeout);
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(limit.Token);
            var errors = process.StandardError.ReadToEndAsync(limit.Token);
            await process.WaitForExitAsync(limit.Token);
            var text = $"exit code {process.ExitCode}\n{await output}{await errors}".Trim();
            return text.Length > MaxOutputChars ? text[..MaxOutputChars] + "\n…(truncated)" : text;
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            if (ct.IsCancellationRequested) throw;
            throw new ComputerActionException("the command took longer than two minutes and was stopped");
        }
    }

    public async Task<string> DownloadAsync(Uri url, string? fileName, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(url);
        string? path = null;
        try
        {
            using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode) throw new ComputerActionException($"the server answered {(int)response.StatusCode}");
            var name = fileName ?? response.Content.Headers.ContentDisposition?.FileNameStar ?? response.Content.Headers.ContentDisposition?.FileName
                ?? Path.GetFileName(url.LocalPath);
            path = UniquePath(Path.Combine(Folders["Downloads"], SafeName(name)));
            await using (var file = File.Create(path)) await response.Content.CopyToAsync(file, ct);
            return path;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            if (path is not null) try { File.Delete(path); } catch (IOException) { }
            if (ex is OperationCanceledException && ct.IsCancellationRequested) throw;
            throw new ComputerActionException(ex is OperationCanceledException ? "the download timed out" : ex.Message, ex);
        }
    }

    public async Task<string> ReadFileAsync(string path, CancellationToken ct = default)
    {
        if (!File.Exists(path)) throw new ComputerActionException($"{path} doesn't exist");
        try
        {
            if (Path.GetExtension(path).Equals(".docx", StringComparison.OrdinalIgnoreCase)) return Truncate(WordDocument.ReadText(path));
            if (new FileInfo(path).Length > 5_000_000) throw new ComputerActionException("that file is too big to read; open it instead");
            var bytes = await File.ReadAllBytesAsync(path, ct);
            if (bytes.AsSpan(0, Math.Min(bytes.Length, 8_000)).Contains((byte)0))
                throw new ComputerActionException("that isn't a text file; open it instead");
            return Truncate(Encoding.UTF8.GetString(bytes));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            throw new ComputerActionException(ex.Message, ex);
        }

        static string Truncate(string s) => s.Length <= MaxReadChars ? s : s[..MaxReadChars] + "\n…(truncated)";
    }

    public async Task<string> WriteFileAsync(string path, string content, CancellationToken ct = default)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (Path.GetExtension(path).Equals(".docx", StringComparison.OrdinalIgnoreCase)) WordDocument.Write(path, content);
            else await File.WriteAllTextAsync(path, content, new UTF8Encoding(false), ct);
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ComputerActionException(ex.Message, ex);
        }
    }

    public string ResolvePath(string path)
    {
        var p = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
        if (p == "~" || p.StartsWith("~/", StringComparison.Ordinal) || p.StartsWith("~\\", StringComparison.Ordinal))
            p = Path.Combine(Folders["Home"], p.Length > 2 ? p[2..] : "");
        if (!Path.IsPathFullyQualified(p))
        {
            // "Desktop\notes.txt" means the real Desktop (which may live in OneDrive); anything else goes in Documents.
            var parts = p.Split(['\\', '/'], 2);
            p = Folders.TryGetValue(parts[0], out var root) ? Path.Combine(root, parts.Length > 1 ? parts[1] : "") : Path.Combine(Folders["Documents"], p);
        }
        try { return Path.GetFullPath(p); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new ComputerActionException($"\"{path}\" isn't a valid path", ex);
        }
    }

    public bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    public void Dispose() => _http.Dispose();

    /// <summary>"my Downloads folder" → "Downloads".</summary>
    private static string KnownFolderName(string t)
    {
        if (t.StartsWith("my ", StringComparison.OrdinalIgnoreCase)) t = t[3..];
        return t.EndsWith(" folder", StringComparison.OrdinalIgnoreCase) ? t[..^7] : t;
    }

    private static bool LooksLikePath(string t) =>
        t.Contains('\\', StringComparison.Ordinal) || t.Contains('/', StringComparison.Ordinal) || t.StartsWith('~') || t.StartsWith('%')
        || (t.Length > 1 && t[1] == ':');

    private static bool TryShellOpen(string file)
    {
        try
        {
            // ErrorDialog is off by default, so a miss throws instead of showing Windows' "can't find" box.
            using var p = Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
            return true;
        }
        catch (Win32Exception) { return false; }
    }

    /// <summary>Moves the cursor there over ~120 ms (hover menus and tooltips react like they do for a person).</summary>
    private static async Task GlideToAsync(int x, int y, CancellationToken ct, int steps = 8)
    {
        GetCursorPos(out var from);
        for (var i = 1; i <= steps; i++)
        {
            ct.ThrowIfCancellationRequested();
            SetCursorPos(from.X + (x - from.X) * i / steps, from.Y + (y - from.Y) * i / steps);
            await Task.Delay(15, ct);
        }
        await Task.Delay(40, ct);
    }

    private static unsafe void Send(INPUT[] inputs)
    {
        fixed (INPUT* p = inputs)
        {
            if (SendInput((uint)inputs.Length, p, sizeof(INPUT)) != inputs.Length)
                throw new ComputerActionException("Windows blocked the input (the app may be running as administrator)");
        }
    }

    private static INPUT Mouse(uint flags, int data = 0) => new() { type = INPUT_MOUSE, mi = new MOUSEINPUT { dwFlags = flags, mouseData = (uint)data } };

    private static INPUT Key(ushort vk, bool up) => new()
    {
        type = INPUT_KEYBOARD,
        ki = new KEYBDINPUT { wVk = vk, dwFlags = (up ? KEYEVENTF_KEYUP : 0) | (Extended.Contains(vk) ? KEYEVENTF_EXTENDEDKEY : 0) }
    };

    private static readonly HashSet<ushort> Extended = [0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28, 0x2D, 0x2E, 0x5B, 0x5C, 0x5D];

    private static readonly Dictionary<string, ushort> Keys = new()
    {
        ["enter"] = VK_RETURN, ["return"] = VK_RETURN, ["esc"] = 0x1B, ["escape"] = 0x1B, ["tab"] = VK_TAB, ["space"] = 0x20,
        ["backspace"] = 0x08, ["delete"] = 0x2E, ["del"] = 0x2E, ["insert"] = 0x2D, ["home"] = 0x24, ["end"] = 0x23,
        ["pageup"] = 0x21, ["pgup"] = 0x21, ["pagedown"] = 0x22, ["pgdn"] = 0x22, ["up"] = 0x26, ["down"] = 0x28, ["left"] = 0x25,
        ["right"] = 0x27, ["ctrl"] = 0x11, ["control"] = 0x11, ["shift"] = 0x10, ["alt"] = 0x12, ["win"] = 0x5B, ["windows"] = 0x5B,
        ["meta"] = 0x5B, ["menu"] = 0x5D, ["apps"] = 0x5D, ["capslock"] = 0x14, ["printscreen"] = 0x2C, ["plus"] = 0xBB, ["minus"] = 0xBD,
        ["playpause"] = 0xB3, ["nexttrack"] = 0xB0, ["prevtrack"] = 0xB1, ["volumeup"] = 0xAF, ["volumedown"] = 0xAE, ["volumemute"] = 0xAD
    };

    private static ushort? VirtualKey(string name)
    {
        if (Keys.TryGetValue(name, out var vk)) return vk;
        if (name.Length > 1 && name[0] == 'f' && int.TryParse(name.AsSpan(1), out var f) && f is >= 1 and <= 24) return (ushort)(0x6F + f);
        if (name.Length != 1) return null;
        var c = name[0];
        if (char.IsAsciiLetter(c)) return char.ToUpperInvariant(c);
        if (char.IsAsciiDigit(c)) return c;
        var scan = VkKeyScanW(c);
        return scan == -1 ? null : (ushort)(scan & 0xFF);
    }

    private static string SafeName(string? name)
    {
        var n = string.Concat((name ?? "").Trim().Trim('"').Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        return n.Length == 0 ? "download" : n;
    }

    private static string UniquePath(string path)
    {
        if (!File.Exists(path)) return path;
        var (dir, stem, ext) = (Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path), Path.GetExtension(path));
        for (var i = 1; ; i++)
            if (Path.Combine(dir, $"{stem} ({i}){ext}") is var candidate && !File.Exists(candidate)) return candidate;
    }

    private static HttpClient CreateHttp()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) GLINT/1.0");
        return http;
    }

    private static Dictionary<string, string> KnownFolders()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string downloads;
        var id = new Guid("374DE290-123F-4565-9164-39C4925E467B"); // FOLDERID_Downloads (may be moved by the user)
        if (SHGetKnownFolderPath(id, 0, 0, out var p) == 0)
        {
            downloads = Marshal.PtrToStringUni(p) ?? Path.Combine(home, "Downloads");
            Marshal.FreeCoTaskMem(p);
        }
        else downloads = Path.Combine(home, "Downloads");
        return new(StringComparer.OrdinalIgnoreCase)
        {
            ["Desktop"] = Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
            ["Documents"] = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            ["Downloads"] = downloads,
            ["Pictures"] = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            ["Music"] = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
            ["Videos"] = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
            ["Home"] = home
        };
    }

    [GeneratedRegex(@"^(www\.)?[a-z0-9-]+(\.[a-z0-9-]+)*\.[a-z]{2,}(/\S*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex Domain();

    [GeneratedRegex(@"\.(exe|msc|lnk|bat|cmd|cpl)$", RegexOptions.IgnoreCase)]
    private static partial Regex Executable();

    private const uint INPUT_MOUSE = 0, INPUT_KEYBOARD = 1;
    private const uint KEYEVENTF_EXTENDEDKEY = 0x1, KEYEVENTF_KEYUP = 0x2, KEYEVENTF_UNICODE = 0x4;
    private const uint MOUSEEVENTF_LEFTDOWN = 0x2, MOUSEEVENTF_LEFTUP = 0x4, MOUSEEVENTF_RIGHTDOWN = 0x8, MOUSEEVENTF_RIGHTUP = 0x10,
        MOUSEEVENTF_MIDDLEDOWN = 0x20, MOUSEEVENTF_MIDDLEUP = 0x40, MOUSEEVENTF_WHEEL = 0x800;
    private const int WHEEL_DELTA = 120;
    private const ushort VK_RETURN = 0x0D, VK_TAB = 0x09, VK_MENU = 0x12;
    private const int GWL_EXSTYLE = -20, SW_RESTORE = 9, DWMWA_CLOAKED = 14;
    private const long WS_EX_TOOLWINDOW = 0x80;
    private const uint WM_CLOSE = 0x10;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public nint dwExtraInfo; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public nint dwExtraInfo; }

    /// <summary>INPUT is a tagged union; MOUSEINPUT (the largest member) sets its size. Offsets are for 64-bit (x64/ARM64 only).</summary>
    [StructLayout(LayoutKind.Explicit)]
    private struct INPUT
    {
        [FieldOffset(0)] public uint type;
        [FieldOffset(8)] public KEYBDINPUT ki;
        [FieldOffset(8)] public MOUSEINPUT mi;
    }

    [LibraryImport("user32.dll")] private static unsafe partial uint SendInput(uint count, INPUT* inputs, int size);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetCursorPos(int x, int y);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetCursorPos(out POINT point);
    [LibraryImport("user32.dll")] private static partial short VkKeyScanW(ushort c);
    [LibraryImport("user32.dll")] private static unsafe partial int EnumWindows(delegate* unmanaged<nint, nint, int> callback, nint state);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsWindowVisible(nint hwnd);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsIconic(nint hwnd);
    [LibraryImport("user32.dll")] private static partial long GetWindowLongPtrW(nint hwnd, int index);
    [LibraryImport("user32.dll")] private static unsafe partial int GetWindowTextW(nint hwnd, char* text, int max);
    [LibraryImport("user32.dll")] private static partial uint GetWindowThreadProcessId(nint hwnd, out int processId);
    [LibraryImport("dwmapi.dll")] private static partial int DwmGetWindowAttribute(nint hwnd, int attribute, out int value, int size);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool ShowWindow(nint hwnd, int command);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetForegroundWindow(nint hwnd);
    [LibraryImport("user32.dll")] private static partial nint GetForegroundWindow();
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool PostMessageW(nint hwnd, uint msg, nint wParam, nint lParam);
    [LibraryImport("shell32.dll")] private static partial int SHGetKnownFolderPath(in Guid id, uint flags, nint token, out nint path);
}
