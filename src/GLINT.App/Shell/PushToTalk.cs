using System.Runtime.InteropServices;
using GLINT.Core.Settings;
using GLINT.Core.Voice;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;

namespace GLINT.App.Shell;

/// <summary>
/// Global voice keys (configurable): the talk key, and the selected-text key, which first copies whatever is
/// highlighted so you can ask about it. Hold one while speaking, or tap once to start and again to stop.
/// Pressing either while GLINT is talking interrupts it; during a task on the PC it stops the task. RegisterHotKey reports only the press, so release is polled.
/// </summary>
internal sealed partial class PushToTalk : IDisposable
{
    private const int TalkId = 0x6C17, SelectionId = 0x6C18;
    private const long TapMs = 350;
    private const long MaxListenMs = 90_000;

    private readonly nint _hwnd;
    private readonly VoiceAssistant _voice;
    private readonly ILogger<PushToTalk> _logger;
    private readonly DispatcherQueueTimer _poll;
    private readonly Dictionary<int, Hotkey> _bound = [];
    private GCHandle _hook;
    private uint _heldKey;
    private long _pressedAt;
    private bool _holding, _tapMode;

    public PushToTalk(nint hwnd, VoiceAssistant voice, DispatcherQueue dispatcher, ILogger<PushToTalk> logger)
    {
        (_hwnd, _voice, _logger) = (hwnd, voice, logger);
        _poll = dispatcher.CreateTimer();
        _poll.Interval = TimeSpan.FromMilliseconds(30);
        _poll.Tick += (_, _) => Poll();
        _hook = NativeMethods.HookMessages(hwnd, TalkId, OnMessage);
    }

    /// <summary>Raised on every press that starts listening (e.g. to clear old pointers).</summary>
    public event EventHandler? Pressed;

    /// <summary>(Re)registers the keys. Returns the ones another app already owns.</summary>
    public IReadOnlyList<Hotkey> Bind(Hotkey talk, Hotkey selection)
    {
        var taken = new List<Hotkey>();
        foreach (var (id, key) in (ReadOnlySpan<(int, Hotkey)>)[(TalkId, talk), (SelectionId, selection)])
        {
            if (_bound.TryGetValue(id, out var current) && current == key) continue;
            if (_bound.Remove(id)) NativeMethods.UnregisterHotKey(_hwnd, id);
            if (NativeMethods.RegisterHotKey(_hwnd, id, (uint)key.Modifiers | NativeMethods.MOD_NOREPEAT, key.VirtualKey)) _bound[id] = key;
            else
            {
                LogHotkeyTaken(_logger, key.ToString());
                taken.Add(key);
            }
        }
        return taken;
    }

    private bool OnMessage(uint msg, nint wParam, nint lParam)
    {
        if (msg != NativeMethods.WM_HOTKEY || !_bound.TryGetValue((int)wParam, out var key)) return false;
        if (_voice.IsListening) { if (_tapMode) Finish(); } // tap-to-talk: the second tap sends
        else Begin(key, (int)wParam == SelectionId ? new ListenRequest(Selection: SelectionGrabber.CopySelectionAsync()) : null);
        return true;
    }

    private void Begin(Hotkey key, ListenRequest? request)
    {
        Pressed?.Invoke(this, EventArgs.Empty);
        _voice.BeginListening(request);
        if (!_voice.IsListening) return;
        (_heldKey, _pressedAt, _holding, _tapMode) = (key.VirtualKey, Environment.TickCount64, true, false);
        _poll.Start();
    }

    private void Poll()
    {
        if (!_voice.IsListening) { _poll.Stop(); return; }
        var held = Environment.TickCount64 - _pressedAt;
        if (held > MaxListenMs) { Finish(); return; }
        if (!_holding || NativeMethods.IsKeyDown(_heldKey)) return;
        _holding = false;
        if (held < TapMs) _tapMode = true; // a quick tap keeps listening until the next tap
        else Finish();
    }

    private void Finish()
    {
        _poll.Stop();
        _tapMode = false;
        _ = _voice.EndListeningAsync();
    }

    public void Dispose()
    {
        _poll.Stop();
        foreach (var id in _bound.Keys) NativeMethods.UnregisterHotKey(_hwnd, id);
        _bound.Clear();
        NativeMethods.UnhookMessages(_hwnd, TalkId);
        if (_hook.IsAllocated) _hook.Free();
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Hotkey {Gesture} is already used by another app")]
    private static partial void LogHotkeyTaken(ILogger logger, string gesture);
}
