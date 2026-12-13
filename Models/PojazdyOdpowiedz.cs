using System.Text.Json.Serialization;

namespace UcieklMi.Models;

public record PojazdyOdpowiedz(
    [property: JsonPropertyName("lastUpdate")] long LastUpdate,
    [property: JsonPropertyName("vehicles")] List<PojazdDto> Pojazdy
);

public record PojazdDto(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("name")] string? LiniaIKierunek,
    [property: JsonPropertyName("latitude")] double? SzerokoscRaw,
    [property: JsonPropertyName("longitude")] double? DlugoscRaw,
    [property: JsonPropertyName("heading")] int? KierunekStopnie,
    [property: JsonPropertyName("isDeleted")] bool? CzyUsuniety
)
{
    public string TypPojazdu { get; init; } = string.Empty;

    public double? SzerokoscGps => SzerokoscRaw / 3600000.0;
    public double? DlugoscGps => DlugoscRaw / 3600000.0;

    public string WspolrzedneTekst =>
        $"GPS: {SzerokoscGps:F5}, {DlugoscGps:F5}";
}