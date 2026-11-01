using System.Diagnostics;
using GLINT.Presentation.Markdown;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI.Text;

namespace GLINT.App.Components;

/// <summary>
/// Renders chat Markdown natively. Incremental: a block's UI element is reused while its source text is
/// unchanged, so during streaming only the growing tail block is rebuilt. Updates are coalesced to ≤ 25 fps.
/// </summary>
public sealed partial class MarkdownView : UserControl
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(MarkdownView), new PropertyMetadata("", (d, _) => ((MarkdownView)d).ScheduleRender()));

    private static readonly TimeSpan Throttle = TimeSpan.FromMilliseconds(40);
    private static readonly FontFamily Mono = new("Cascadia Code, Cascadia Mono, Consolas");
    private static readonly double[] HeadingSizes = [0, 22, 19, 17, 15, 14, 14];

    private readonly StackPanel _panel = new() { Spacing = 8 };
    private readonly List<string> _sources = [];
    private readonly Stopwatch _sinceRender = Stopwatch.StartNew();
    private DispatcherQueueTimer? _timer;

    public MarkdownView() => Content = _panel;

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    private void ScheduleRender()
    {
        if (_sinceRender.Elapsed >= Throttle) { Render(); return; }
        if (_timer is null)
        {
            _timer = DispatcherQueue.CreateTimer();
            _timer.IsRepeating = false;
            _timer.Interval = Throttle;
            _timer.Tick += (_, _) => Render();
        }
        if (!_timer.IsRunning) _timer.Start();
    }

    private void Render()
    {
        _sinceRender.Restart();
        var blocks = MarkdownParser.Parse(Text);
        for (var i = 0; i < blocks.Count; i++)
        {
            if (i < _sources.Count && _sources[i] == blocks[i].Source) continue;
            var element = Build(blocks[i]);
            if (i < _sources.Count) { _panel.Children[i] = element; _sources[i] = blocks[i].Source; }
            else { _panel.Children.Add(element); _sources.Add(blocks[i].Source); }
        }
        while (_panel.Children.Count > blocks.Count)
        {
            _panel.Children.RemoveAt(_panel.Children.Count - 1);
            _sources.RemoveAt(_sources.Count - 1);
        }
    }

    private static FrameworkElement Build(MdBlock b) => b.Kind switch
    {
        MdBlockKind.Heading => Rich(b.Inlines, HeadingSizes[Math.Clamp(b.Level, 1, 6)], FontWeights.SemiBold, new Thickness(0, 6, 0, 0)),
        MdBlockKind.BulletItem => ListItem(b.Indent == 0 ? "•" : "◦", b),
        MdBlockKind.NumberedItem => ListItem($"{b.Number}.", b),
        MdBlockKind.Quote => new Border
        {
            BorderThickness = new Thickness(3, 0, 0, 0),
            BorderBrush = Brush("GlintAccentBrush"),
            Padding = new Thickness(12, 2, 0, 2),
            Child = Rich(b.Inlines, foreground: Brush("GlintMutedTextBrush"))
        },
        MdBlockKind.CodeBlock => CodeBlock(b.Code ?? "", b.Language ?? "code"),
        MdBlockKind.Table => CodeBlock(b.Code ?? "", null),
        MdBlockKind.Rule => new Rectangle { Height = 1, Fill = Brush("GlintStrokeBrush"), Margin = new Thickness(0, 6, 0, 6) },
        _ => Rich(b.Inlines)
    };

    private static RichTextBlock Rich(IReadOnlyList<MdInline> inlines, double size = 14, FontWeight? weight = null,
        Thickness margin = default, Brush? foreground = null)
    {
        var p = new Paragraph();
        foreach (var inline in inlines)
        {
            var lines = inline.Text.Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                if (i > 0) p.Inlines.Add(new LineBreak());
                if (lines[i].Length == 0) continue;
                var run = new Run { Text = lines[i] };
                if (inline.Style.HasFlag(MdStyle.Bold)) run.FontWeight = FontWeights.SemiBold;
                if (inline.Style.HasFlag(MdStyle.Italic)) run.FontStyle = FontStyle.Italic;
                if (inline.Style.HasFlag(MdStyle.Strike)) run.TextDecorations = TextDecorations.Strikethrough;
                if (inline.Style.HasFlag(MdStyle.Code)) { run.FontFamily = Mono; run.Foreground = Brush("GlintAccentBrightBrush"); }
                if (inline.Link is { } uri)
                {
                    var link = new Hyperlink { NavigateUri = uri };
                    link.Inlines.Add(run);
                    p.Inlines.Add(link);
                }
                else p.Inlines.Add(run);
            }
        }
        var rtb = new RichTextBlock
        {
            IsTextSelectionEnabled = true, TextWrapping = TextWrapping.Wrap, FontSize = size, LineHeight = size * 1.55,
            FontWeight = weight ?? FontWeights.Normal, Margin = margin
        };
        if (foreground is not null) rtb.Foreground = foreground;
        rtb.Blocks.Add(p);
        return rtb;
    }

    private static Grid ListItem(string marker, MdBlock b)
    {
        var grid = new Grid { Margin = new Thickness(b.Indent * 18, 0, 0, 0), ColumnSpacing = 6 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(b.Kind == MdBlockKind.NumberedItem ? 24 : 14) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(new TextBlock { Text = marker, FontSize = 14, LineHeight = 21.7, Foreground = Brush("GlintAccentBrightBrush") });
        var text = Rich(b.Inlines);
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        return grid;
    }

    private static Border CodeBlock(string code, string? language)
    {
        var body = new ScrollViewer
        {
            HorizontalScrollMode = ScrollMode.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = new TextBlock { Text = code, FontFamily = Mono, FontSize = 13, IsTextSelectionEnabled = true, Padding = new Thickness(14, 10, 14, 12) }
        };
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        if (language is not null)
        {
            var header = new Grid { Padding = new Thickness(14, 4, 4, 0) };
            header.Children.Add(new TextBlock { Text = language, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Foreground = Brush("GlintMutedTextBrush") });
            var copy = CopyButton(() => code);
            copy.HorizontalAlignment = HorizontalAlignment.Right;
            header.Children.Add(copy);
            grid.Children.Add(header);
        }
        Grid.SetRow(body, 1);
        grid.Children.Add(body);
        return new Border
        {
            Background = Brush("GlintCodeBackgroundBrush"), BorderBrush = Brush("GlintStrokeBrush"),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Child = grid
        };
    }

    internal static Button CopyButton(Func<string> text)
    {
        var icon = new FontIcon { Glyph = "", FontSize = 12 };
        var button = new Button
        {
            Content = icon, Padding = new Thickness(8, 5, 8, 5), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0)
        };
        ToolTipService.SetToolTip(button, "Copy");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, "Copy");
        button.Click += (_, _) =>
        {
            ClipboardHelper.CopyText(text());
            icon.Glyph = ""; // checkmark confirms the copy
        };
        return button;
    }

    private static Brush Brush(string key) => (Brush)Application.Current.Resources[key];
}
