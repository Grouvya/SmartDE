using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;

namespace GrouvyaDesktop.Services
{
    public class WeatherDayForecast
    {
        public string DateLabel { get; set; } = "";
        public string Condition { get; set; } = "";
        public double MaxTempC { get; set; }
        public double MinTempC { get; set; }
    }

    public class WeatherSnapshot
    {
        public string Location { get; set; } = "Local";
        public double TempC { get; set; }
        public string Condition { get; set; } = "Clear";
        public string IconGlyph { get; set; } = "☀";
        public List<WeatherDayForecast> Forecast { get; set; } = new();
        public bool IsLoaded { get; set; }
    }

    public static class WeatherService
    {
        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(5) };
        public static WeatherSnapshot Current { get; private set; } = new();
        public static event Action? Changed;
        public static void NotifyChanged() => Changed?.Invoke();

        public static double ConvertTemp(double tempC)
            => ConfigService.Current.WeatherUseFahrenheit ? (tempC * 9.0 / 5.0) + 32.0 : tempC;

        public static string UnitSuffix => ConfigService.Current.WeatherUseFahrenheit ? "°F" : "°C";

        public static async Task<WeatherSnapshot> RefreshAsync()
        {
            try
            {
                double lat = 51.5074;
                double lon = -0.1278;
                string city = "Local";

                string customCity = ConfigService.Current.WeatherCity?.Trim() ?? "";
                bool geocoded = false;
                if (!string.IsNullOrEmpty(customCity))
                {
                    try
                    {
                        string gUrl = $"https://geocoding-api.open-meteo.com/v1/search?name={Uri.EscapeDataString(customCity)}&count=1";
                        string gJson = await Http.GetStringAsync(gUrl);
                        using var gDoc = JsonDocument.Parse(gJson);
                        if (gDoc.RootElement.TryGetProperty("results", out var res) && res.GetArrayLength() > 0)
                        {
                            var first = res[0];
                            lat = first.GetProperty("latitude").GetDouble();
                            lon = first.GetProperty("longitude").GetDouble();
                            city = first.TryGetProperty("name", out var n) ? (n.GetString() ?? customCity) : customCity;
                            geocoded = true;
                        }
                    }
                    catch
                    {
                        // A transient lookup failure must not swap the chosen city for the IP location.
                        return Current;
                    }
                    if (!geocoded) return Current;
                }

                if (!geocoded)
                {
                    bool located = false;
                    try
                    {
                        string geoJson = await Http.GetStringAsync("https://ipwho.is/");
                        using var geoDoc = JsonDocument.Parse(geoJson);
                        if (geoDoc.RootElement.TryGetProperty("latitude", out var latEl) &&
                            geoDoc.RootElement.TryGetProperty("longitude", out var lonEl))
                        {
                            lat = latEl.GetDouble();
                            lon = lonEl.GetDouble();
                            located = true;
                        }
                        if (geoDoc.RootElement.TryGetProperty("city", out var cityEl))
                        {
                            city = cityEl.GetString() ?? "Local";
                        }
                    }
                    catch { }
                    // Default coordinates are London; do not present that forecast as the local weather.
                    if (!located) return Current;
                }

                string url = $"https://api.open-meteo.com/v1/forecast?latitude={lat.ToString(System.Globalization.CultureInfo.InvariantCulture)}&longitude={lon.ToString(System.Globalization.CultureInfo.InvariantCulture)}&current=temperature_2m,weather_code&daily=weather_code,temperature_2m_max,temperature_2m_min&timezone=auto&forecast_days=5";
                string json = await Http.GetStringAsync(url);
                using var doc = JsonDocument.Parse(json);

                var snap = new WeatherSnapshot { Location = city };
                if (!doc.RootElement.TryGetProperty("current", out var cur) ||
                    !cur.TryGetProperty("temperature_2m", out var tempEl) || tempEl.ValueKind != JsonValueKind.Number ||
                    !cur.TryGetProperty("weather_code", out var codeEl) || codeEl.ValueKind != JsonValueKind.Number)
                    return Current;
                snap.TempC = tempEl.GetDouble();
                (snap.Condition, snap.IconGlyph) = MapWmoCode(codeEl.GetInt32());
                snap.IsLoaded = true;

                if (doc.RootElement.TryGetProperty("daily", out var daily) &&
                    daily.TryGetProperty("time", out var times) &&
                    daily.TryGetProperty("weather_code", out var codes) &&
                    daily.TryGetProperty("temperature_2m_max", out var maxT) &&
                    daily.TryGetProperty("temperature_2m_min", out var minT))
                {
                    int days = Math.Min(times.GetArrayLength(), Math.Min(codes.GetArrayLength(), Math.Min(maxT.GetArrayLength(), minT.GetArrayLength())));
                    for (int i = 0; i < days; i++)
                    {
                        if (codes[i].ValueKind != JsonValueKind.Number ||
                            maxT[i].ValueKind != JsonValueKind.Number ||
                            minT[i].ValueKind != JsonValueKind.Number)
                            continue;
                        string dtStr = times[i].GetString() ?? "";
                        string lbl = DateTime.TryParse(dtStr, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var dt)
                            ? dt.ToString("ddd, MMM d")
                            : dtStr;
                        var (cond, glyph) = MapWmoCode(codes[i].GetInt32());
                        snap.Forecast.Add(new WeatherDayForecast
                        {
                            DateLabel = lbl,
                            Condition = $"{glyph} {cond}",
                            MaxTempC = maxT[i].GetDouble(),
                            MinTempC = minT[i].GetDouble()
                        });
                    }
                }

                if (!string.Equals(customCity, ConfigService.Current.WeatherCity?.Trim() ?? "", StringComparison.Ordinal))
                    return Current; // A newer city was chosen while this request ran.
                Current = snap;
                _currentCity = customCity;
                NotifyChanged();
                return snap;
            }
            catch
            {
                return Current;
            }
        }

        private static string _currentCity = "";

        private static (string Cond, string Glyph) MapWmoCode(int code) => code switch
        {
            0 => ("Clear", "☀"),
            1 or 2 => ("Partly Cloudy", "⛅"),
            3 => ("Overcast", "☁"),
            45 or 48 => ("Fog", "🌫"),
            51 or 53 or 55 or 56 or 57 or 61 or 63 or 65 or 66 or 67 => ("Rain", "🌧"),
            71 or 73 or 75 or 77 or 85 or 86 => ("Snow", "❄"),
            80 or 81 or 82 => ("Showers", "🌦"),
            95 or 96 or 99 => ("Thunderstorm", "⛈"),
            _ => ("Cloudy", "☁")
        };
    }
}
