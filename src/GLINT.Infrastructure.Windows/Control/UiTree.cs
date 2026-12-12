using System.Runtime.InteropServices;
using GLINT.Core.Agent;
using Interop.UIAutomationClient;

namespace GLINT.Infrastructure.Windows.Control;

/// <summary>
/// Reads a window's visible controls through UI Automation in one cross-process call (everything needed is cached),
/// so the agent can click "Send" by id instead of estimating pixels. Apps that expose nothing just yield an empty list.
/// </summary>
internal static class UiTree
{
    internal const int MaxElements = 150;
    private const int MaxName = 80;
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan ChromiumWarmUp = TimeSpan.FromMilliseconds(500);

    // Created on a thread-pool (MTA) thread; UI Automation must not be called from a UI thread.
    private static readonly Lazy<CUIAutomation8> Automation = new(() => new CUIAutomation8());

    private static readonly Dictionary<int, string> Roles = new()
    {
        [UIA_ControlTypeIds.UIA_ButtonControlTypeId] = "button",
        [UIA_ControlTypeIds.UIA_SplitButtonControlTypeId] = "button",
        [UIA_ControlTypeIds.UIA_CheckBoxControlTypeId] = "checkbox",
        [UIA_ControlTypeIds.UIA_RadioButtonControlTypeId] = "radio",
        [UIA_ControlTypeIds.UIA_ComboBoxControlTypeId] = "dropdown",
        [UIA_ControlTypeIds.UIA_EditControlTypeId] = "field",
        [UIA_ControlTypeIds.UIA_DocumentControlTypeId] = "document",
        [UIA_ControlTypeIds.UIA_HyperlinkControlTypeId] = "link",
        [UIA_ControlTypeIds.UIA_ListItemControlTypeId] = "item",
        [UIA_ControlTypeIds.UIA_TreeItemControlTypeId] = "item",
        [UIA_ControlTypeIds.UIA_DataItemControlTypeId] = "item",
        [UIA_ControlTypeIds.UIA_MenuItemControlTypeId] = "menu item",
        [UIA_ControlTypeIds.UIA_TabItemControlTypeId] = "tab",
        [UIA_ControlTypeIds.UIA_SliderControlTypeId] = "slider"
    };

    /// <summary>Controls a person could use, in the app's own order; unnamed ones only when they take text.</summary>
    public static async Task<IReadOnlyList<UiElement>> ReadAsync(nint hwnd, CancellationToken ct)
    {
        try
        {
            var found = await Task.Run(() => Read(hwnd), ct).WaitAsync(Limit, ct);
            if (found.Count > 0) return found;
            // Apps built on Chromium (Spotify, WhatsApp, Discord, VS Code) switch accessibility on only once they're asked,
            // so the first read finds nothing (seen live in Spotify: 0, then 108 controls).
            await Task.Delay(ChromiumWarmUp, ct);
            return await Task.Run(() => Read(hwnd), ct).WaitAsync(Limit, ct);
        }
        catch (TimeoutException) { return []; } // huge or hung trees: the agent falls back to pixels
    }

    private static List<UiElement> Read(nint hwnd)
    {
        var found = new List<UiElement>();
        try
        {
            var uia = Automation.Value;
            var cache = uia.CreateCacheRequest();
            foreach (var p in (int[])[UIA_PropertyIds.UIA_NamePropertyId, UIA_PropertyIds.UIA_ControlTypePropertyId,
                UIA_PropertyIds.UIA_BoundingRectanglePropertyId, UIA_PropertyIds.UIA_HasKeyboardFocusPropertyId])
                cache.AddProperty(p);
            cache.AutomationElementMode = AutomationElementMode.AutomationElementMode_None;
            var condition = uia.CreateAndConditionFromArray([
                uia.CreatePropertyCondition(UIA_PropertyIds.UIA_IsOffscreenPropertyId, false),
                uia.CreatePropertyCondition(UIA_PropertyIds.UIA_IsEnabledPropertyId, true),
                uia.CreateOrConditionFromArray([.. Roles.Keys.Select(t => uia.CreatePropertyCondition(UIA_PropertyIds.UIA_ControlTypePropertyId, t))])]);
            var all = uia.ElementFromHandle(hwnd).FindAllBuildCache(TreeScope.TreeScope_Descendants, condition, cache);
            // Keyed without the role: web apps often expose one thing twice (an "item" and a "button" named alike, same spot),
            // which only makes the list longer for the model to read every step.
            var seen = new HashSet<(string, int, int)>();
            for (var i = 0; all is not null && i < all.Length && found.Count < MaxElements; i++)
            {
                var e = all.GetElement(i);
                var r = e.CachedBoundingRectangle;
                if (r.right - r.left < 4 || r.bottom - r.top < 4) continue;
                var role = Roles[e.CachedControlType];
                var name = string.Join(' ', (e.CachedName ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                if (name.Length == 0 && role is not ("field" or "document" or "dropdown")) continue;
                if (name.Length > MaxName) name = name[..MaxName] + "…";
                if (name.Length == 0 || seen.Add((name, r.left, r.top)))
                    found.Add(new UiElement(role, name, r.left, r.top, r.right - r.left, r.bottom - r.top, e.CachedHasKeyboardFocus != 0,
                        Context(found, role, name, r.top)));
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or KeyNotFoundException)
        {
            // The window went away mid-read or its provider misbehaved: whatever was read is still right.
        }
        return found;
    }

    /// <summary>
    /// What a button with a bare name belongs to: the one or two names just before it, close above or beside it (seen live:
    /// Spotify's top result is a lone "Play", and the agent played someone's playlist thinking it was the best match).
    /// </summary>
    private static string? Context(List<UiElement> before, string role, string name, int top)
    {
        if (role is not ("button" or "checkbox" or "menu item") || name.Length > 14) return null;
        var near = before.AsEnumerable().Reverse().TakeWhile(e => Math.Abs(e.Top - top) <= NearDistance)
            .Where(e => e.Role is "link" or "item" && e.Name.Length > 1).Take(2).Select(e => $"\"{e.Name}\"").Reverse().ToList();
        return near.Count == 0 ? null : string.Join(", ", near);
    }

    private const int NearDistance = 150;
}
