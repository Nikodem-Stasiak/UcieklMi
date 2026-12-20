using System.Net.Http.Json;
using UcieklMi.Models;

namespace UcieklMi.Services;

public record WynikPobierania(
    List<PojazdDto> Pojazdy,
    bool CzyTrybPlanowy,
    string? KomunikatBledu = null
);

public class KomunikacjaSerwis
{
    private const string TramwajeUrl =
        "http://www.ttss.krakow.pl/internetservice/geoserviceDispatcher/services/vehicleinfo/vehicles?positionType=corrected";

    private const string AutobusyUrl =
        "http://ttss.mpk.krakow.pl/internetservice/geoserviceDispatcher/services/vehicleinfo/vehicles?positionType=corrected";

    private readonly HttpClient _http;

    public KomunikacjaSerwis()
    {
        _http = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(10)
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("UcieklMiApp/1.0");
    }

    public async Task<WynikPobierania> PobierzWszystkieAsync()
    {
        var (tramwaje, bladTram) = await PobierzZAdresuBezpiecznieAsync(TramwajeUrl, "Tramwaj (LIVE)");
        var (autobusy, bladBus) = await PobierzZAdresuBezpiecznieAsync(AutobusyUrl, "Autobus (LIVE)");

        var wszystkie = new List<PojazdDto>(tramwaje.Count + autobusy.Count);
        wszystkie.AddRange(tramwaje);
        wszystkie.AddRange(autobusy);

        // Jeśli działa przynajmniej jedno API i zwróciło pojazdy
        if (wszystkie.Count > 0)
        {
            string? ostrzezenie = null;
            if (bladTram != null) ostrzezenie = $"Brak danych LIVE dla tramwajów ({bladTram}).";
            else if (bladBus != null) ostrzezenie = $"Brak danych LIVE dla autobusów ({bladBus}).";

            return new WynikPobierania(wszystkie, CzyTrybPlanowy: false, KomunikatBledu: ostrzezenie);
        }

        // Oba API nie działają lub brak aktywnych pojazdów -> tryb planowy
        var powod = bladTram ?? bladBus ?? "Brak aktywnych pojazdów w API";
        var planowe = PobierzRozkladPlanowy();
        return new WynikPobierania(
            planowe,
            CzyTrybPlanowy: true,
            KomunikatBledu: $"Brak widoku LIVE – pokazano rozkład planowy. (Powód: {powod})"
        );
    }

    private async Task<(List<PojazdDto> Lista, string? Blad)> PobierzZAdresuBezpiecznieAsync(string url, string typ)
    {
        try
        {
            var odpowiedz = await _http.GetFromJsonAsync<PojazdyOdpowiedz>(url);

            if (odpowiedz?.Pojazdy is null)
                return ([], "Pusta odpowiedź z serwera");

            var lista = odpowiedz.Pojazdy
                .Where(p => p.CzyUsuniety != true
                         && !string.IsNullOrWhiteSpace(p.LiniaIKierunek)
                         && p.SzerokoscRaw.HasValue
                         && p.DlugoscRaw.HasValue)
                .Select(p => p with { TypPojazdu = typ })
                .ToList();

            return (lista, null);
        }
        catch (TaskCanceledException)
        {
            return ([], "Timeout – serwer nie odpowiedział w 10 s");
        }
        catch (HttpRequestException ex)
        {
            return ([], $"Błąd HTTP: {ex.Message}");
        }
        catch (Exception ex)
        {
            return ([], $"Błąd danych: {ex.Message}");
        }
    }

    public List<PojazdDto> PobierzRozkladPlanowy()
    {
        // (linia i kierunek, typ, co ile minut kursuje, minuta startowa)
        var rozklad = new (string Nazwa, string Typ, int CoIle, int Przesuniecie)[]
        {
            ("52 Czerwone Maki P+R", "Tramwaj (PLANOWY)", 10, 2),
            ("52 Os. Piastów", "Tramwaj (PLANOWY)", 10, 7),
            ("18 Górka Narodowa", "Tramwaj (PLANOWY)", 12, 4),
            ("8 Bronowice Małe", "Tramwaj (PLANOWY)", 15, 5),
            ("13 Nowy Bieżanów P+R", "Tramwaj (PLANOWY)", 15, 11),
            ("130 Azory", "Autobus (PLANOWY)", 12, 3),
            ("179 Os. Kurdwanów", "Autobus (PLANOWY)", 15, 8),
            ("502 Plac Centralny", "Autobus (PLANOWY)", 20, 14)
        };

        var teraz = DateTime.Now;
        var minutyDnia = teraz.Hour * 60 + teraz.Minute;
        var wynik = new List<PojazdDto>();

        int id = 1;
        foreach (var linia in rozklad)
        {
            var reszta = (minutyDnia - linia.Przesuniecie) % linia.CoIle;
            if (reszta < 0) reszta += linia.CoIle;

            var zaIle = reszta == 0 ? linia.CoIle : linia.CoIle - reszta;
            var godzinaOdjazdu = teraz.AddMinutes(zaIle).ToString("HH:mm");

            wynik.Add(new PojazdDto(
                Id: $"plan-{id++}",
                LiniaIKierunek: linia.Nazwa,
                SzerokoscRaw: null,
                DlugoscRaw: null,
                KierunekStopnie: null,
                CzyUsuniety: false
            )
            {
                TypPojazdu = linia.Typ,
                CzyPlanowy = true,
                InfoPlanowe = $"Za ok. {zaIle} min (planowy odjazd: {godzinaOdjazdu}, co {linia.CoIle} min)"
            });
        }

        // Sortowanie od najbliższego przyjazdu
        return wynik.OrderBy(p => p.InfoPlanowe?.Length).ThenBy(p => p.InfoPlanowe).ToList();
    }
}