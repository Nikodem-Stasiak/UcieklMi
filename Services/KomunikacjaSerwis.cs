using System.IO.Compression;
using System.Text;
using ProtoBuf;
using TransitRealtime;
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
    private const string BaseUrl = "https://gtfs.ztp.krakow.pl/";

    private const string VehiclePositionsT = BaseUrl + "VehiclePositions_T.pb";
    private const string VehiclePositionsA = BaseUrl + "VehiclePositions_A.pb";
    private const string TripUpdatesT = BaseUrl + "TripUpdates_T.pb";
    private const string TripUpdatesA = BaseUrl + "TripUpdates_A.pb";
    private const string GtfsZipT = BaseUrl + "GTFS_KRK_T.zip";
    private const string GtfsZipA = BaseUrl + "GTFS_KRK_A.zip";

    private readonly HttpClient _http;
    private readonly SemaphoreSlim _slownikLock = new(1, 1);

    private bool _slownikZaladowany;
    private readonly Dictionary<string, string> _przystanki = new(); // stop_id -> stop_name
    private readonly Dictionary<string, string> _linie = new();      // route_id -> route_short_name
    private readonly Dictionary<string, (string RouteId, string Kierunek)> _kursy = new(); // trip_id -> (route_id, headsign)

    public KomunikacjaSerwis()
    {
        _http = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(25)
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("UcieklMiApp/1.0");
    }

    // --- 1. WSZYSTKIE POJAZDY LIVE (gdy pole przystanku jest puste) ---
    public async Task<WynikPobierania> PobierzWszystkieAsync()
    {
        await ZaladujSlownikiAsync();

        var tramTask = PobierzPozycjeZPlikuAsync(VehiclePositionsT, "Tramwaj (LIVE)");
        var busTask = PobierzPozycjeZPlikuAsync(VehiclePositionsA, "Autobus (LIVE)");

        await Task.WhenAll(tramTask, busTask);

        var (tramwaje, bladTram) = tramTask.Result;
        var (autobusy, bladBus) = busTask.Result;

        var wszystkie = new List<PojazdDto>(tramwaje.Count + autobusy.Count);
        wszystkie.AddRange(tramwaje);
        wszystkie.AddRange(autobusy);

        if (wszystkie.Count > 0)
        {
            string? ostrzezenie = null;
            if (bladTram != null) ostrzezenie = $"Brak tramwajów LIVE ({bladTram}).";
            else if (bladBus != null) ostrzezenie = $"Brak autobusów LIVE ({bladBus}).";

            return new WynikPobierania(wszystkie, false, ostrzezenie, $"Aktywne pojazdy w Krakowie ({wszystkie.Count})");
        }

        var powod = bladTram ?? bladBus ?? "Brak aktywnych pojazdów";
        return new WynikPobierania(
            PobierzRozkladPlanowy(),
            true,
            $"Brak widoku LIVE – pokazano rozkład planowy. (Powód: {powod})",
            "Rozkład planowy (Kraków)"
        );
    }

    // --- 2. ODJAZDY Z KONKRETNEGO PRZYSTANKU ---
    public async Task<WynikPobierania> PobierzOdjazdyZPrzystankuAsync(string zapytanie)
    {
        var czyste = zapytanie.Trim();
        await ZaladujSlownikiAsync();

        var pasujaceId = _przystanki
            .Where(kv => kv.Value.Contains(czyste, StringComparison.OrdinalIgnoreCase))
            .Select(kv => kv.Key)
            .ToHashSet();

        if (_slownikZaladowany && pasujaceId.Count == 0)
        {
            return new WynikPobierania(
                [],
                false,
                $"Nie znaleziono przystanku o nazwie „{czyste}”.",
                $"Brak wyników: {czyste}"
            );
        }

        var tramTask = PobierzOdjazdyZPlikuAsync(TripUpdatesT, pasujaceId, "Tramwaj (LIVE)");
        var busTask = PobierzOdjazdyZPlikuAsync(TripUpdatesA, pasujaceId, "Autobus (LIVE)");

        await Task.WhenAll(tramTask, busTask);

        var (tramOdjazdy, bladTram) = tramTask.Result;
        var (busOdjazdy, bladBus) = busTask.Result;

        var wszystkie = new List<(long CzasUnix, PojazdDto Dto)>();
        wszystkie.AddRange(tramOdjazdy);
        wszystkie.AddRange(busOdjazdy);

        var nazwaPrzystanku = pasujaceId.Count > 0 ? _przystanki[pasujaceId.First()] : czyste;

        if (wszystkie.Count > 0)
        {
            var posortowane = wszystkie
                .OrderBy(x => x.CzasUnix)
                .Take(30)
                .Select(x => x.Dto)
                .ToList();

            return new WynikPobierania(posortowane, false, null, $"Odjazdy: {nazwaPrzystanku}");
        }

        if (bladTram == null && bladBus == null)
        {
            return new WynikPobierania(
                [],
                false,
                $"Brak najbliższych odjazdów LIVE z przystanku „{nazwaPrzystanku}”.",
                $"Odjazdy: {nazwaPrzystanku}"
            );
        }

        var powod = bladTram ?? bladBus ?? "Serwer nie odpowiada";
        return new WynikPobierania(
            PobierzRozkladPlanowy(czyste),
            true,
            $"Brak widoku LIVE – pokazano rozkład planowy. (Powód: {powod})",
            $"Planowe odjazdy: {czyste}"
        );
    }

    // --- PARSOWANIE GTFS-RT (PROTOBUF) ---
    private async Task<(List<PojazdDto> Lista, string? Blad)> PobierzPozycjeZPlikuAsync(string url, string typ)
    {
        var (feed, blad) = await PobierzFeedAsync(url);
        if (blad != null || feed?.Entities is null)
            return ([], blad ?? "Pusta odpowiedź");

        var wynik = new List<PojazdDto>();

        foreach (var entity in feed.Entities)
        {
            var v = entity.Vehicle;
            if (v?.Position is null) continue;

            var (linia, kierunek) = PobierzNazweLiniiIKierunku(v.Trip?.RouteId, v.Trip?.TripId, v.Vehicle?.Label);
            var nazwa = string.IsNullOrWhiteSpace(kierunek) ? linia : $"{linia} → {kierunek}";

            wynik.Add(new PojazdDto(
                Id: entity.Id ?? v.Vehicle?.Id ?? Guid.NewGuid().ToString(),
                LiniaIKierunek: nazwa,
                SzerokoscRaw: v.Position.Latitude * 3600000.0,
                DlugoscRaw: v.Position.Longitude * 3600000.0,
                KierunekStopnie: (int)v.Position.Bearing,
                CzyUsuniety: false
            )
            {
                TypPojazdu = typ,
                CzyPlanowy = false,
                InfoDodatkowe = $"LIVE · GPS: {v.Position.Latitude:F5}, {v.Position.Longitude:F5}"
            });
        }

        return (wynik, null);
    }

    private async Task<(List<(long CzasUnix, PojazdDto Dto)> Lista, string? Blad)> PobierzOdjazdyZPlikuAsync(
        string url, HashSet<string> stopIds, string typ)
    {
        var (feed, blad) = await PobierzFeedAsync(url);
        if (blad != null || feed?.Entities is null)
            return ([], blad ?? "Pusta odpowiedź");

        var terazUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var wynik = new List<(long, PojazdDto)>();

        foreach (var entity in feed.Entities)
        {
            var tu = entity.TripUpdate;
            if (tu?.StopTimeUpdates is null) continue;

            foreach (var st in tu.StopTimeUpdates)
            {
                if (string.IsNullOrWhiteSpace(st.StopId) || !stopIds.Contains(st.StopId))
                    continue;

                long czasUnix = st.Departure?.Time > 0 ? st.Departure.Time : (st.Arrival?.Time ?? 0);
                if (czasUnix <= terazUnix - 30) continue; // pomiń te, które już odjechały

                var zaMinut = (int)Math.Max(0, Math.Round((czasUnix - terazUnix) / 60.0));
                var godzina = DateTimeOffset.FromUnixTimeSeconds(czasUnix).ToLocalTime().ToString("HH:mm");
                var czasTekst = zaMinut == 0 ? "Teraz" : $"za {zaMinut} min";

                var (linia, kierunek) = PobierzNazweLiniiIKierunku(tu.Trip?.RouteId, tu.Trip?.TripId, null);
                var nazwa = string.IsNullOrWhiteSpace(kierunek) ? linia : $"{linia} → {kierunek}";

                wynik.Add((czasUnix, new PojazdDto(
                    Id: $"{entity.Id}-{st.StopId}-{czasUnix}",
                    LiniaIKierunek: nazwa,
                    SzerokoscRaw: null,
                    DlugoscRaw: null,
                    KierunekStopnie: null,
                    CzyUsuniety: false
                )
                {
                    TypPojazdu = typ,
                    CzyPlanowy = false,
                    InfoDodatkowe = $"Odjazd: {czasTekst} ({godzina})"
                }));
            }
        }

        return (wynik, null);
    }

    private async Task<(FeedMessage? Feed, string? Blad)> PobierzFeedAsync(string url)
    {
        try
        {
            await using var stream = await _http.GetStreamAsync(url);
            var feed = Serializer.Deserialize<FeedMessage>(stream);
            return (feed, null);
        }
        catch (TaskCanceledException)
        {
            return (null, "Timeout – serwer ZTP nie odpowiedział");
        }
        catch (HttpRequestException ex)
        {
            return (null, $"Błąd HTTP: {ex.Message}");
        }
        catch (Exception ex)
        {
            return (null, $"Błąd odczytu: {ex.Message}");
        }
    }

    // --- ŁADOWANIE NAZW PRZYSTANKÓW I LINII Z ZIP (RAZ NA URUCHOMIENIE) ---
    private async Task ZaladujSlownikiAsync()
    {
        if (_slownikZaladowany) return;

        await _slownikLock.WaitAsync();
        try
        {
            if (_slownikZaladowany) return;

            await WczytajZipAsync(GtfsZipT);
            await WczytajZipAsync(GtfsZipA);

            if (_przystanki.Count > 0 || _linie.Count > 0)
                _slownikZaladowany = true;
        }
        catch
        {
            // Jeśli nie uda się pobrać ZIP, aplikacja i tak pokaże surowe ID lub tryb planowy
        }
        finally
        {
            _slownikLock.Release();
        }
    }

    private async Task WczytajZipAsync(string url)
    {
        using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        if (!response.IsSuccessStatusCode) return;

        await using var stream = await response.Content.ReadAsStreamAsync();
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);

        WczytajCsv(zip, "stops.txt", (kol, pola) =>
        {
            var id = PobierzPole(kol, pola, "stop_id");
            var nazwa = PobierzPole(kol, pola, "stop_name");
            if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(nazwa))
                _przystanki[id] = nazwa;
        });

        WczytajCsv(zip, "routes.txt", (kol, pola) =>
        {
            var id = PobierzPole(kol, pola, "route_id");
            var numer = PobierzPole(kol, pola, "route_short_name");
            if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(numer))
                _linie[id] = numer;
        });

        WczytajCsv(zip, "trips.txt", (kol, pola) =>
        {
            var tripId = PobierzPole(kol, pola, "trip_id");
            var routeId = PobierzPole(kol, pola, "route_id");
            var kierunek = PobierzPole(kol, pola, "trip_headsign");
            if (!string.IsNullOrEmpty(tripId))
                _kursy[tripId] = (routeId, kierunek);
        });
    }

    private static void WczytajCsv(ZipArchive zip, string nazwaPliku, Action<Dictionary<string, int>, string[]> obsluzWiersz)
    {
        var entry = zip.GetEntry(nazwaPliku);
        if (entry is null) return;

        using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
        var naglowek = reader.ReadLine();
        if (string.IsNullOrWhiteSpace(naglowek)) return;

        var nazwyKolumn = PodzielCsv(naglowek);
        var mapaKolumn = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < nazwyKolumn.Length; i++)
            mapaKolumn[nazwyKolumn[i].Trim('\uFEFF', '"', ' ')] = i;

        while (reader.ReadLine() is { } linia)
        {
            if (string.IsNullOrWhiteSpace(linia)) continue;
            obsluzWiersz(mapaKolumn, PodzielCsv(linia));
        }
    }

    private static string PobierzPole(Dictionary<string, int> mapa, string[] pola, string nazwa) =>
        mapa.TryGetValue(nazwa, out var idx) && idx < pola.Length ? pola[idx].Trim() : string.Empty;

    private static string[] PodzielCsv(string linia)
    {
        var wynik = new List<string>();
        var sb = new StringBuilder();
        bool wCudzyslowie = false;

        foreach (char c in linia)
        {
            if (c == '"') { wCudzyslowie = !wCudzyslowie; continue; }
            if (c == ',' && !wCudzyslowie) { wynik.Add(sb.ToString()); sb.Clear(); continue; }
            sb.Append(c);
        }
        wynik.Add(sb.ToString());
        return wynik.ToArray();
    }

    private (string Linia, string Kierunek) PobierzNazweLiniiIKierunku(string? routeId, string? tripId, string? fallbackLabel)
    {
        string kierunek = string.Empty;
        string? efektywneRouteId = routeId;

        if (!string.IsNullOrEmpty(tripId) && _kursy.TryGetValue(tripId, out var info))
        {
            if (string.IsNullOrEmpty(efektywneRouteId))
                efektywneRouteId = info.RouteId;
            kierunek = info.Kierunek;
        }

        string linia = !string.IsNullOrEmpty(efektywneRouteId) && _linie.TryGetValue(efektywneRouteId, out var numer)
            ? $"Linia {numer}"
            : (!string.IsNullOrWhiteSpace(fallbackLabel) ? $"Pojazd {fallbackLabel}" : "Kurs MPK");

        return (linia, kierunek);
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
                LiniaIKierunek: $"Linia {l.Linia} → {l.Kierunek}",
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