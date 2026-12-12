using System.Net.Http;
using System.Text.Json;

namespace Steve;

internal sealed record CityWeather(double Temperature, string Condition, double? Low, double? High);

internal static class WeatherService
{
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(10)
    };

    public static async Task<City[]> SearchAsync(string name, CancellationToken cancellation)
    {
        var url = $"https://geocoding-api.open-meteo.com/v1/search?name={Uri.EscapeDataString(name)}&count=10&language=pt";
        using var json = JsonDocument.Parse(await Client.GetStringAsync(url, cancellation));
        if (!json.RootElement.TryGetProperty("results", out var results))
            return [];

        return results.EnumerateArray().Select(item => new City(
            ReadString(item, "name"), ReadString(item, "admin1"), ReadString(item, "country"),
            item.GetProperty("latitude").GetDouble(), item.GetProperty("longitude").GetDouble(),
            ReadString(item, "timezone"))).ToArray();
    }

    public static async Task<CityWeather> ForecastAsync(City city, CancellationToken cancellation)
    {
        var url = FormattableString.Invariant($"https://api.open-meteo.com/v1/forecast?latitude={city.Latitude}&longitude={city.Longitude}&current=temperature_2m,weather_code&daily=temperature_2m_min,temperature_2m_max&forecast_days=1&timezone=auto");
        using var json = JsonDocument.Parse(await Client.GetStringAsync(url, cancellation));
        var current = json.RootElement.GetProperty("current");
        var daily = json.RootElement.GetProperty("daily");
        return new CityWeather(current.GetProperty("temperature_2m").GetDouble(),
            Condition(current.GetProperty("weather_code").GetInt32()),
            DailyValue(daily, "temperature_2m_min"), DailyValue(daily, "temperature_2m_max"));
    }

    public static DateTimeOffset LocalTime(City? city)
    {
        var now = DateTimeOffset.Now;
        if (string.IsNullOrEmpty(city?.TimeZone))
            return now;

        return TimeZoneInfo.TryFindSystemTimeZoneById(city.TimeZone, out var zone) ? TimeZoneInfo.ConvertTime(now, zone) : now;
    }

    private static string ReadString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) ? value.GetString() ?? "" : "";

    private static double? DailyValue(JsonElement daily, string name) =>
        daily.TryGetProperty(name, out var items) && items.ValueKind == JsonValueKind.Array && items.GetArrayLength() > 0
        && items[0].ValueKind == JsonValueKind.Number ? items[0].GetDouble() : null;

    private static string Condition(int code) => code switch
    {
        0 => "Céu limpo",
        1 or 2 => "Parcialmente nublado",
        3 => "Nublado",
        45 or 48 => "Nevoeiro",
        >= 51 and <= 57 => "Garoa",
        >= 61 and <= 67 or >= 80 and <= 82 => "Chuva",
        >= 71 and <= 77 or 85 or 86 => "Neve",
        >= 95 and <= 99 => "Trovoada",
        _ => "Condição indisponível"
    };
}
