using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace GLINT.App;

/// <summary>Pure functions used from x:Bind expressions — avoids a converter class per mapping.</summary>
public static class Ui
{
    public static Visibility Visible(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
    public static Visibility Collapsed(bool value) => value ? Visibility.Collapsed : Visibility.Visible;
    public static Visibility VisibleIfAny(int count) => Visible(count > 0);
    /// <summary>"00:00" … "23:00", indexed by hour.</summary>
    public static IReadOnlyList<string> Hours { get; } = [.. Enumerable.Range(0, 24).Select(h => $"{h:00}:00")];
    public static bool HasText(string? value) => !string.IsNullOrEmpty(value);
    public static Visibility VisibleIfText(string? value) => Visible(HasText(value));
    public static string Or(string? value, string fallback) => string.IsNullOrEmpty(value) ? fallback : value;
    /// <summary>Memory kinds get their own icon and colour: people blue, events amber, facts mint, lessons violet.</summary>
    public static string KindGlyph(GLINT.Core.Memory.MemoryKind kind) => kind switch
    {
        GLINT.Core.Memory.MemoryKind.Person => "",
        GLINT.Core.Memory.MemoryKind.Event => "",
        GLINT.Core.Memory.MemoryKind.Lesson => "",
        _ => ""
    };
    public static Brush KindBrush(GLINT.Core.Memory.MemoryKind kind) => kind switch
    {
        GLINT.Core.Memory.MemoryKind.Person => Resource("GlintAccentBrightBrush"),
        GLINT.Core.Memory.MemoryKind.Event => Resource("GlintAmberBrush"),
        GLINT.Core.Memory.MemoryKind.Lesson => new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xC2, 0xA8, 0xFF)),
        _ => Resource("GlintMintBrush")
    };
    public static Brush KindTint(GLINT.Core.Memory.MemoryKind kind) => kind switch
    {
        GLINT.Core.Memory.MemoryKind.Person => Resource("GlintAccentTintBrush"),
        GLINT.Core.Memory.MemoryKind.Event => Resource("GlintAmberTintBrush"),
        GLINT.Core.Memory.MemoryKind.Lesson => Resource("GlintVioletTintBrush"),
        _ => Resource("GlintMintTintBrush")
    };
    private static Brush Resource(string key) => (Brush)Application.Current.Resources[key];

    public static string StatusGlyph(bool isError) => isError ? "" : "";
    public static Brush StatusBrush(bool isError) => (Brush)Application.Current.Resources[isError ? "GlintRoseBrush" : "GlintMintBrush"];
    public static bool IsWaitingForFirstToken(bool streaming, string text) => streaming && text.Length == 0;
    public static Visibility VisibleWhenWaiting(bool streaming, string text) => Visible(IsWaitingForFirstToken(streaming, text));
    public static Visibility ShowReplyFooter(bool isUser, bool streaming) => Visible(!isUser && !streaming);
    public static HorizontalAlignment Align(bool isUser) => isUser ? HorizontalAlignment.Right : HorizontalAlignment.Left;
    public static Brush BubbleBrush(bool isUser) =>
        (Brush)Application.Current.Resources[isUser ? "GlintUserBubbleBrush" : "GlintAssistantBubbleBrush"];
    public static InfoBarSeverity Severity(bool isError) => isError ? InfoBarSeverity.Error : InfoBarSeverity.Success;
    /// <summary>"now", "5m", "3h", "Mon", "12 Nov": how long ago, as short as a sidebar needs.</summary>
    public static string Ago(DateTimeOffset when)
    {
        var age = DateTimeOffset.Now - when;
        return age.TotalMinutes < 1 ? "now"
            : age.TotalHours < 1 ? $"{(int)age.TotalMinutes}m"
            : age.TotalDays < 1 ? $"{(int)age.TotalHours}h"
            : age.TotalDays < 7 ? when.LocalDateTime.ToString("ddd", System.Globalization.CultureInfo.InvariantCulture)
            : when.LocalDateTime.ToString("d MMM", System.Globalization.CultureInfo.InvariantCulture);
    }

    public static string KeyPlaceholder(bool hasStoredKey) =>
        hasStoredKey ? "A key is saved — paste a new one to replace it" : "Paste your Gemini API key";
}
