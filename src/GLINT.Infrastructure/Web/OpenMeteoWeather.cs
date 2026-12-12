using System.Globalization;
using System.Text;
using System.Text.Json;
using GLINT.Core.Web;
using Microsoft.Extensions.Logging;

namespace GLINT.Infrastructure.Web;

/// <summary>
/// Live weather from Open-Meteo: free, no account or key, for non-commercial use. A web search tends to find "Kolkata in
/// December" pages; this gives the reading right now and the next three days. Places are never logged.
/// </summary>
public sealed partial class OpenMeteoWeather(HttpClient http, ILogger<OpenMeteoWeather> logger) : IWeather
{
    private readonly Dictionary<string, Place?> _places = new(StringComparer.OrdinalIgnoreCase);

    internal sealed record Place(string Name, double Latitude, double Longitude);

    public async Task<string> ReportAsync(string place, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(place);
        try
        {
            if (await FindAsync(place.Trim(), ct) is not { } where)
                return $"(There's no place called \"{place}\" in the weather service. Ask the user which city they mean.)";
            var url = string.Create(CultureInfo.InvariantCulture, $"https://api.open-meteo.com/v1/forecast?latitude={where.Latitude}&longitude={where.Longitude}")
                + "&current=temperature_2m,apparent_temperature,relative_humidity_2m,weather_code,wind_speed_10m,precipitation" +
                "&daily=weather_code,temperature_2m_max,temperature_2m_min,precipitation_probability_max&timezone=auto&forecast_days=3";
            using var forecast = JsonDocument.Parse(await http.GetStringAsync(new Uri(url), ct));
            return Describe(where, forecast.RootElement);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException
                                   && !ct.IsCancellationRequested)
        {
            LogFailed(logger, ex);
            return "(The weather service couldn't be reached just now. Say so briefly.)";
        }
    }

    /// <summary>"Kolkata, India" → Kolkata in India (the words after the comma pick among same-named places).</summary>
    private async Task<Place?> FindAsync(string place, CancellationToken ct)
    {
        lock (_places) if (_places.TryGetValue(place, out var known)) return known;
        var parts = place.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        using var doc = JsonDocument.Parse(await http.GetStringAsync(new Uri(
            "https://geocoding-api.open-meteo.com/v1/search?count=5&language=en&format=json&name=" + Uri.EscapeDataString(parts[0])), ct));
        var found = Pick(doc.RootElement, parts.Skip(1).ToArray());
        lock (_places) _places[place] = found;
        return found;
    }

    internal static Place? Pick(JsonElement geocoding, string[] hints)
    {
        if (!geocoding.TryGetProperty("results", out var results) || results.GetArrayLength() == 0) return null;
        var candidates = results.EnumerateArray().ToList();
        var best = candidates.FirstOrDefault(r => hints.Length > 0 && hints.All(h =>
            Text(r, "country").Contains(h, StringComparison.OrdinalIgnoreCase) || Text(r, "admin1").Contains(h, StringComparison.OrdinalIgnoreCase)));
        var r = best.ValueKind == JsonValueKind.Undefined ? candidates[0] : best;
        var name = string.Join(", ", new[] { Text(r, "name"), Text(r, "admin1"), Text(r, "country") }.Where(s => s.Length > 0).Distinct());
        return new Place(name, r.GetProperty("latitude").GetDouble(), r.GetProperty("longitude").GetDouble());

        static string Text(JsonElement e, string key) => e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
    }

    internal static string Describe(Place where, JsonElement forecast)
    {
        var now = forecast.GetProperty("current");
        var at = DateTime.Parse(now.GetProperty("time").GetString()!, CultureInfo.InvariantCulture);
        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"(Live weather for {where.Name} from Open-Meteo, local time there {at:ddd d MMM HH:mm}:\n");
        var rain = now.GetProperty("precipitation").GetDouble();
        sb.Append(CultureInfo.InvariantCulture,
            $"Now: {Num(now, "temperature_2m")}°C (feels like {Num(now, "apparent_temperature")}°C), {Sky(now.GetProperty("weather_code").GetInt32())}, " +
            $"humidity {Num(now, "relative_humidity_2m")}%, wind {Num(now, "wind_speed_10m")} km/h, {(rain > 0 ? $"{rain:0.#} mm of rain in the last 15 minutes" : "no rain right now")}.\n");
        var daily = forecast.GetProperty("daily");
        var days = daily.GetProperty("time").EnumerateArray().Select(d => DateTime.Parse(d.GetString()!, CultureInfo.InvariantCulture)).ToList();
        for (var i = 0; i < days.Count; i++)
        {
            var label = i switch { 0 => $"Today ({days[i]:ddd})", 1 => $"Tomorrow ({days[i]:ddd})", _ => days[i].ToString("dddd", CultureInfo.InvariantCulture) };
            var chance = daily.GetProperty("precipitation_probability_max")[i];
            sb.Append(CultureInfo.InvariantCulture,
                $"{label}: {Num(daily.GetProperty("temperature_2m_min")[i])}–{Num(daily.GetProperty("temperature_2m_max")[i])}°C, " +
                $"{Sky(daily.GetProperty("weather_code")[i].GetInt32())}{(chance.ValueKind == JsonValueKind.Number ? $", {chance.GetInt32()}% chance of rain" : "")}.\n");
        }
        sb.Append("Answer what they asked from this in your usual style (now, later today, tomorrow…), with the practical bit if there is one ")
          .Append("(an umbrella, a jacket). Don't write [[weather:]] again.)");
        return sb.ToString();

        static string Num(JsonElement e, string key = "") =>
            Math.Round((key.Length == 0 ? e : e.GetProperty(key)).GetDouble(), MidpointRounding.AwayFromZero).ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>WMO weather codes in words.</summary>
    internal static string Sky(int code) => code switch
    {
        0 => "clear sky",
        1 => "mostly clear",
        2 => "partly cloudy",
        3 => "overcast",
        45 or 48 => "foggy",
        51 or 53 or 55 => "drizzle",
        56 or 57 => "freezing drizzle",
        61 => "light rain",
        63 => "rain",
        65 => "heavy rain",
        66 or 67 => "freezing rain",
        71 or 73 or 75 or 77 => "snow",
        80 or 81 => "rain showers",
        82 => "violent rain showers",
        85 or 86 => "snow showers",
        95 => "thunderstorms",
        96 or 99 => "thunderstorms with hail",
        _ => "mixed weather"
    };

    [LoggerMessage(Level = LogLevel.Warning, Message = "Weather lookup failed")]
    private static partial void LogFailed(ILogger logger, Exception ex);
}
