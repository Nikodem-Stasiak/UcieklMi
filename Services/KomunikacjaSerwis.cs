using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using UcieklMi.Models;

namespace UcieklMi.Services;

public record WynikPobierania(
    List<PojazdDto> Pojazdy,
    bool CzyTrybPlanowy,
    string? KomunikatBledu = null,
    string? Naglowek = null
);

public class KomunikacjaSerwis
{
    private const string DomenaTramwaje = "www.ttss.krakow.pl";
    private const string DomenaAutobusy = "ttss.mpk.krakow.pl";

    private const string SciezkaPojazdy =
        "/internetservice/geoserviceDispatcher/services/vehicleinfo/vehicles?positionType=corrected";

    private const string SciezkaAutocomplete =
        "/internetservice/services/lookup/autocomplete/json?query=";

    private const string SciezkaOdjazdy =
        "/internetservice/services/passageInfo/stopPassages/stop?mode=departure&language=pl&stop=";

    private readonly HttpClient _http;

    public KomunikacjaSerwis()
    {
        var handler = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            ServerCertificateCustomValidationCallback = (_, _, _, _) => true
        };

        _http = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(10)
        };

        _http.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
    }

    // --- POBIERANIE WSZYSTKICH POJAZDÓW (gdy pole przystanku jest puste) ---
    public async Task<WynikPobierania> PobierzWszystkieAsync()
    {
        var tramTask = PobierzPojazdyZSystemuAsync(DomenaTramwaje, "Tramwaj (LIVE)");
        var busTask = PobierzPojazdyZSystemuAsync(DomenaAutobusy, "Autobus (LIVE)");

        await Task.WhenAll(tramTask, busTask);

        var (tramwaje, bladTram) = tramTask.Result;
        var (autobusy, bladBus) = busTask.Result;

        var wszystkie = new List<PojazdDto>(tramwaje.Count + autobusy.Count);
        wszystkie.AddRange(tramwaje);
        wszystkie.AddRange(autobusy);

        if (wszystkie.Count > 0)
        {
            string? ostrzezenie = null;
            if (bladTram != null) ostrzezenie = $"Brak danych LIVE dla tramwajów ({bladTram}).";
            else if (bladBus != null) ostrzezenie = $"Brak danych LIVE dla autobusów ({bladBus}).";

            return new WynikPobierania(wszystkie, false, ostrzezenie, $"Aktywne pojazdy w Krakowie ({wszystkie.Count})");
        }

        var powod = bladTram ?? bladBus ?? "Brak aktywnych pojazdów w API";
        return new WynikPobierania(
            PobierzRozkladPlanowy(),
            true,
            $"Brak widoku LIVE – pokazano rozkład planowy. (Powód: {powod})",
            "Rozkład planowy (Kraków)"
        );
    }

    // --- POBIERANIE ODJAZDÓW Z KONKRETNEGO PRZYSTANKU ---
    public async Task<WynikPobierania> PobierzOdjazdyZPrzystankuAsync(string zapytanie)
    {
        var czyste = zapytanie.Trim();
        var tramTask = PobierzOdjazdyZSystemuAsync(DomenaTramwaje, czyste, "Tramwaj");
        var busTask = PobierzOdjazdyZSystemuAsync(DomenaAutobusy, czyste, "Autobus");

        await Task.WhenAll(tramTask, busTask);

        var (tramOdjazdy, nazwaTram, bladTram) = tramTask.Result;
        var (busOdjazdy, nazwaBus, bladBus) = busTask.Result;

        var wszystkie = new List<(int Sekundy, PojazdDto Dto)>();
        wszystkie.AddRange(tramOdjazdy);
        wszystkie.AddRange(busOdjazdy);

        var nazwaPrzystanku = nazwaTram ?? nazwaBus ?? czyste;

        if (wszystkie.Count > 0)
        {
            var posortowane = wszystkie.OrderBy(x => x.Sekundy).Select(x => x.Dto).ToList();
            return new WynikPobierania(posortowane, false, null, $"Odjazdy: {nazwaPrzystanku}");
        }

        // Jeśli API odpowiedziało, ale nie znalazło takiego przystanku
        if (bladTram == null && bladBus == null)
        {
            return new WynikPobierania(
                [],
                false,
                $"Nie znaleziono odjazdów ani przystanku o nazwie „{czyste}”.",
                $"Brak wyników: {czyste}"
            );
        }

        // Awaria API -> tryb planowy dla wpisanego przystanku
        var powod = bladTram ?? bladBus ?? "Serwer nie odpowiada";
        return new WynikPobierania(
            PobierzRozkladPlanowy(czyste),
            true,
            $"Brak widoku LIVE – pokazano orientacyjny rozkład planowy. (Powód: {powod})",
            $"Planowe odjazdy: {czyste}"
        );
    }

    private async Task<(List<PojazdDto> Lista, string? Blad)> PobierzPojazdyZSystemuAsync(string domena, string typ)
    {
        var (odpowiedz, blad) = await PobierzJsonZFallbackiemAsync<PojazdyOdpowiedz>(domena, SciezkaPojazdy);
        if (blad != null || odpowiedz?.Pojazdy is null)
            return ([], blad ?? "Pusta odpowiedź z serwera");

        var lista = odpowiedz.Pojazdy
            .Where(p => p.CzyUsuniety != true
                     && !string.IsNullOrWhiteSpace(p.LiniaIKierunek)
                     && p.SzerokoscRaw.HasValue
                     && p.DlugoscRaw.HasValue)
            .Select(p => p with { TypPojazdu = typ })
            .ToList();

        return (lista, null);
    }

    private async Task<(List<(int Sekundy, PojazdDto Dto)> Odjazdy, string? Nazwa, string? Blad)>
        PobierzOdjazdyZSystemuAsync(string domena, string zapytanie, string typ)
    {
        var (podpowiedzi, bladSzukania) = await PobierzJsonZFallbackiemAsync<List<PrzystanekPodpowiedz>>(
            domena, SciezkaAutocomplete + Uri.EscapeDataString(zapytanie));

        if (bladSzukania != null)
            return ([], null, bladSzukania);

        var przystanek = podpowiedzi?.FirstOrDefault(p =>
            string.Equals(p.Type, "stop", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(p.Id));

        if (przystanek is null)
            return ([], null, null);

        var (tablica, bladTablicy) = await PobierzJsonZFallbackiemAsync<OdjazdyOdpowiedz>(
            domena, SciezkaOdjazdy + Uri.EscapeDataString(przystanek.Id!));

        if (bladTablicy != null)
            return ([], null, bladTablicy);

        var nazwa = tablica?.StopName ?? Regex.Replace(przystanek.Name ?? zapytanie, "<.*?>", string.Empty);
        var wynik = new List<(int, PojazdDto)>();

        if (tablica?.Actual != null)
        {
            int i = 0;
            foreach (var o in tablica.Actual)
            {
                var czyLive = string.Equals(o.Status, "PREDICTED", StringComparison.OrdinalIgnoreCase)
                           || string.Equals(o.Status, "STOPPING", StringComparison.OrdinalIgnoreCase);

                var czas = !string.IsNullOrWhiteSpace(o.CzasTekst) ? o.CzasTekst : (o.CzasPlanowy ?? "--:--");
                var planowo = !string.IsNullOrWhiteSpace(o.CzasPlanowy) ? $" (planowo: {o.CzasPlanowy})" : "";
                var sekundy = o.SekundyDoOdjazdu ?? (9999 + i++);

                wynik.Add((sekundy, new PojazdDto(
                    Id: $"{typ}-{przystanek.Id}-{o.Linia}-{i++}",
                    LiniaIKierunek: $"{o.Linia} → {o.Kierunek}",
                    SzerokoscRaw: null,
                    DlugoscRaw: null,
                    KierunekStopnie: null,
                    CzyUsuniety: false
                )
                {
                    TypPojazdu = czyLive ? $"{typ} (LIVE)" : $"{typ} (PLANOWY)",
                    CzyPlanowy = !czyLive,
                    InfoDodatkowe = $"Odjazd: {czas}{planowo}"
                }));
            }
        }

        return (wynik, nazwa, null);
    }

    // Próbuje najpierw HTTPS, a gdy się nie uda – HTTP
    private async Task<(T? Dane, string? Blad)> PobierzJsonZFallbackiemAsync<T>(string domena, string sciezka)
    {
        var protokoly = new[] { "https://", "http://" };
        string? ostatniBlad = null;

        foreach (var protokol in protokoly)
        {
            try
            {
                var dane = await _http.GetFromJsonAsync<T>(protokol + domena + sciezka);
                return (dane, null);
            }
            catch (TaskCanceledException)
            {
                ostatniBlad = "Timeout – serwer nie odpowiedział";
            }
            catch (HttpRequestException ex)
            {
                ostatniBlad = $"Błąd HTTP ({ex.Message})";
            }
            catch (Exception ex)
            {
                ostatniBlad = $"Błąd danych ({ex.Message})";
            }
        }

        return (default, ostatniBlad);
    }

    // --- ZAPASOWY ROZKŁAD PLANOWY ---
    public List<PojazdDto> PobierzRozkladPlanowy(string? przystanek = null)
    {
        var nazwa = string.IsNullOrWhiteSpace(przystanek) ? "Kraków" : przystanek.Trim();

        var rozklad = new (string Linia, string Kierunek, string Typ, int CoIle, int Przesuniecie)[]
        {
            ("52", "Czerwone Maki P+R", "Tramwaj (PLANOWY)", 10, 2),
            ("52", "Os. Piastów", "Tramwaj (PLANOWY)", 10, 7),
            ("18", "Górka Narodowa", "Tramwaj (PLANOWY)", 12, 4),
            ("8", "Bronowice Małe", "Tramwaj (PLANOWY)", 15, 5),
            ("13", "Nowy Bieżanów P+R", "Tramwaj (PLANOWY)", 15, 11),
            ("130", "Azory", "Autobus (PLANOWY)", 12, 3),
            ("179", "Os. Kurdwanów", "Autobus (PLANOWY)", 15, 8),
            ("502", "Plac Centralny", "Autobus (PLANOWY)", 20, 14)
        };

        var teraz = DateTime.Now;
        var minutyDnia = teraz.Hour * 60 + teraz.Minute;
        var wynik = new List<(int ZaIle, PojazdDto Dto)>();

        int id = 1;
        foreach (var l in rozklad)
        {
            var reszta = (minutyDnia - l.Przesuniecie) % l.CoIle;
            if (reszta < 0) reszta += l.CoIle;

            var zaIle = reszta == 0 ? l.CoIle : l.CoIle - reszta;
            var godzinaOdjazdu = teraz.AddMinutes(zaIle).ToString("HH:mm");

            wynik.Add((zaIle, new PojazdDto(
                Id: $"plan-{id++}",
                LiniaIKierunek: $"{l.Linia} → {l.Kierunek}",
                SzerokoscRaw: null,
                DlugoscRaw: null,
                KierunekStopnie: null,
                CzyUsuniety: false
            )
            {
                TypPojazdu = $"{l.Typ} · {nazwa}",
                CzyPlanowy = true,
                InfoDodatkowe = $"Za ok. {zaIle} min (planowy odjazd: {godzinaOdjazdu}, co {l.CoIle} min)"
            }));
        }

        return wynik.OrderBy(x => x.ZaIle).Select(x => x.Dto).ToList();
    }
}