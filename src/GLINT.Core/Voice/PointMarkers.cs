using System.Globalization;
using System.Text.RegularExpressions;
using GLINT.Core.Agent;

namespace GLINT.Core.Voice;

/// <summary>
/// Pointers the model puts in a reply to show where something is on the attached screenshot:
/// <c>[[point:Y,X:label]]</c> with Y and X from 0 to 1000 (top-left origin), the convention Gemini is trained on.
/// </summary>
public static partial class PointMarkers
{
    /// <summary>Complete markers in <paramref name="text"/>, in order, mapped onto <paramref name="shot"/>'s screen area.</summary>
    public static IReadOnlyList<ScreenPoint> Parse(string text, ScreenShot shot)
    {
        ArgumentNullException.ThrowIfNull(shot);
        var points = new List<ScreenPoint>();
        foreach (Match m in Marker().Matches(text))
        {
            var (x, y) = shot.Map(int.Parse(m.Groups[1].ValueSpan, CultureInfo.InvariantCulture), int.Parse(m.Groups[2].ValueSpan, CultureInfo.InvariantCulture));
            var label = m.Groups[3].Success ? m.Groups[3].Value.Trim() : "";
            points.Add(new ScreenPoint(points.Count + 1, x, y, label.Length > 60 ? label[..60] : label));
        }
        return points;
    }

    /// <summary>The reply without point and task markers (and the space before each), for showing or speaking.</summary>
    public static string Strip(string text) => TaskMarker.Strip(MarkerWithSpace().Replace(text, ""));

    private const string Pattern = @"\[\[\s*point\s*:\s*(\d{1,4})\s*,\s*(\d{1,4})\s*(?::\s*([^\]]*))?\]\]";

    [GeneratedRegex(Pattern, RegexOptions.IgnoreCase)]
    private static partial Regex Marker();

    [GeneratedRegex(@"[ \t]*" + Pattern, RegexOptions.IgnoreCase)]
    private static partial Regex MarkerWithSpace();
}
