using System.Text.Json.Serialization;

namespace UcieklMi.Models;

// --- 1. Lista wszystkich pojazdów ---
public record PojazdyOdpowiedz(
    [property: JsonPropertyName("lastUpdate")] long? LastUpdate,
    [property: JsonPropertyName("vehicles")] List<PojazdDto>? Pojazdy
);

public record PojazdDto(
    [property: JsonPropertyName("id")] string? Id,
    [property: JsonPropertyName("name")] string? LiniaIKierunek,
    [property: JsonPropertyName("latitude")] double? SzerokoscRaw,
    [property: JsonPropertyName("longitude")] double? DlugoscRaw,
    [property: JsonPropertyName("heading")] int? KierunekStopnie,
    [property: JsonPropertyName("isDeleted")] bool? CzyUsuniety
)
{
    public string TypPojazdu { get; init; } = string.Empty;
    public string NumerLinii { get; init; } = string.Empty;
    public string Kierunek { get; init; } = string.Empty;
    public bool CzyTramwaj { get; init; }
    public bool CzyPlanowy { get; init; }
    public bool CzyLokalizacjaPrzystanku { get; init; }
    public string? InfoDodatkowe { get; init; }

    public double? SzerokoscGps => SzerokoscRaw / 3600000.0;
    public double? DlugoscGps => DlugoscRaw / 3600000.0;

    public bool CzyMaLokalizacje => SzerokoscGps.HasValue && DlugoscGps.HasValue;

    public string WspolrzedneTekst => !string.IsNullOrWhiteSpace(InfoDodatkowe)
        ? InfoDodatkowe
        : $"LIVE · GPS: {SzerokoscGps:F5}, {DlugoscGps:F5}";
}

// --- Lekki obiekt przekazywany do Leaflet (JSON) ---
public record MapaPojazdJsDto(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("line")] string Line,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("isTram")] bool IsTram,
    [property: JsonPropertyName("lat")] double Lat,
    [property: JsonPropertyName("lon")] double Lon,
    [property: JsonPropertyName("bearing")] int? Bearing
);

// --- 2. Wyszukiwanie przystanku (autocomplete) ---
public record PrzystanekPodpowiedz(
    [property: JsonPropertyName("id")] string? Id,
    [property: JsonPropertyName("name")] string? Name,
    [property: JsonPropertyName("type")] string? Type
);

// --- 3. Tablica odjazdów z przystanku (stopPassages) ---
public record OdjazdyOdpowiedz(
    [property: JsonPropertyName("stopName")] string? StopName,
    [property: JsonPropertyName("actual")] List<OdjazdDto>? Actual
);

public record OdjazdDto(
    [property: JsonPropertyName("patternText")] string? Linia,
    [property: JsonPropertyName("direction")] string? Kierunek,
    [property: JsonPropertyName("mixedTime")] string? CzasTekst,
    [property: JsonPropertyName("plannedTime")] string? CzasPlanowy,
    [property: JsonPropertyName("actualTime")] string? CzasRzeczywisty,
    [property: JsonPropertyName("status")] string? Status,
    [property: JsonPropertyName("actualRelativeTime")] int? SekundyDoOdjazdu
);