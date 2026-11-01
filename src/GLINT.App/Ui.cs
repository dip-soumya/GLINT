using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace GLINT.App;

/// <summary>Pure functions used from x:Bind expressions — avoids a converter class per mapping.</summary>
public static class Ui
{
    public static Visibility Visible(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
    public static Visibility Collapsed(bool value) => value ? Visibility.Collapsed : Visibility.Visible;
    public static bool HasText(string? value) => !string.IsNullOrEmpty(value);
    public static bool IsWaitingForFirstToken(bool streaming, string text) => streaming && text.Length == 0;
    public static Visibility VisibleWhenWaiting(bool streaming, string text) => Visible(IsWaitingForFirstToken(streaming, text));
    public static Visibility ShowReplyFooter(bool isUser, bool streaming) => Visible(!isUser && !streaming);
    public static HorizontalAlignment Align(bool isUser) => isUser ? HorizontalAlignment.Right : HorizontalAlignment.Left;
    public static Brush BubbleBrush(bool isUser) =>
        (Brush)Application.Current.Resources[isUser ? "GlintUserBubbleBrush" : "GlintAssistantBubbleBrush"];
    public static InfoBarSeverity Severity(bool isError) => isError ? InfoBarSeverity.Error : InfoBarSeverity.Success;
    public static string KeyPlaceholder(bool hasStoredKey) =>
        hasStoredKey ? "A key is saved — paste a new one to replace it" : "Paste your Gemini API key";
}
