using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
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
    private const string ZipNazwaT = "GTFS_KRK_T.zip";
    private const string ZipNazwaA = "GTFS_KRK_A.zip";

    private readonly HttpClient _http;
    private readonly SemaphoreSlim _slownikLock = new(1, 1);
    private readonly ConcurrentDictionary<string, (List<GtfsEntity> Entities, DateTimeOffset Czas)> _ostatniFeed = new();

    private bool _slownikZaladowany;
    private readonly Dictionary<string, (string Nazwa, double? Lat, double? Lon)> _przystanki = new();
    private readonly Dictionary<string, string> _linie = new();
    private readonly Dictionary<string, (string RouteId, string Kierunek)> _kursy = new();

    public KomunikacjaSerwis()
    {
        var handler = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        };

        _http = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(25)
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("UcieklMiApp/1.0");
        _http.DefaultRequestHeaders.CacheControl = new CacheControlHeaderValue { NoCache = true };
    }

    // --- 1. WSZYSTKIE POJAZDY LIVE (gdy pole przystanku jest puste) ---
    public async Task<WynikPobierania> PobierzWszystkieAsync(CancellationToken ct = default)
    {
        await ZaladujSlownikiAsync(ct);

        var tramTask = PobierzPozycjeZPlikuAsync(VehiclePositionsT, "Tramwaj (LIVE)", czyTramwaj: true, ct);
        var busTask = PobierzPozycjeZPlikuAsync(VehiclePositionsA, "Autobus (LIVE)", czyTramwaj: false, ct);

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

    // --- 2. ODJAZDY Z KONKRETNEGO PRZYSTANKU (OPCJONALNIE OD DANEJ GODZINY) ---
    public async Task<WynikPobierania> PobierzOdjazdyZPrzystankuAsync(string zapytanie, TimeSpan? odGodziny = null)
    {
        var czyste = zapytanie.Trim();
        await ZaladujSlownikiAsync();

        var pasujaceId = _przystanki
            .Where(kv => kv.Value.Nazwa.Contains(czyste, StringComparison.OrdinalIgnoreCase))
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

        var nazwaPrzystanku = pasujaceId.Count > 0 ? _przystanki[pasujaceId.First()].Nazwa : czyste;
        var dopisekGodziny = odGodziny.HasValue ? $" od {odGodziny.Value:hh\\:mm}" : "";

        // Wyznacz minimalny czas Unix dla filtrowania LIVE
        var teraz = DateTimeOffset.Now;
        long minUnix = teraz.ToUnixTimeSeconds() - 30;
        if (odGodziny.HasValue)
        {
            var wybrany = new DateTimeOffset(teraz.Year, teraz.Month, teraz.Day,
                odGodziny.Value.Hours, odGodziny.Value.Minutes, 0, teraz.Offset);
            minUnix = wybrany.ToUnixTimeSeconds();
        }

        var tramTask = PobierzOdjazdyZPlikuAsync(TripUpdatesT, pasujaceId, minUnix, "Tramwaj (LIVE)");
        var busTask = PobierzOdjazdyZPlikuAsync(TripUpdatesA, pasujaceId, minUnix, "Autobus (LIVE)");

        await Task.WhenAll(tramTask, busTask);

        var (tramOdjazdy, bladTram) = tramTask.Result;
        var (busOdjazdy, bladBus) = busTask.Result;

        var wszystkieLive = new List<(long CzasUnix, PojazdDto Dto)>();
        wszystkieLive.AddRange(tramOdjazdy);
        wszystkieLive.AddRange(busOdjazdy);

        // Jeśli nie filtrujemy godziny LUB mamy wyniki LIVE dla wybranej godziny
        if (wszystkieLive.Count > 0 && (!odGodziny.HasValue || odGodziny.Value <= teraz.TimeOfDay.Add(TimeSpan.FromMinutes(45))))
        {
            var posortowane = wszystkieLive
                .OrderBy(x => x.CzasUnix)
                .Take(35)
                .Select(x => x.Dto)
                .ToList();

            return new WynikPobierania(posortowane, false, null, $"Odjazdy{dopisekGodziny}: {nazwaPrzystanku}");
        }

        // Dla późniejszych godzin LUB gdy LIVE chwilowo nie działa – czytaj pełny rozkład z stop_times.txt w cache ZIP
        bool bladLive = bladTram != null || bladBus != null;
        if (_slownikZaladowany && (odGodziny.HasValue || bladLive))
        {
            var godzinaStart = odGodziny ?? teraz.TimeOfDay;
            var planoweGtfs = await Task.Run(() =>
            {
                var lista = new List<(int Sekundy, PojazdDto Dto)>();
                lista.AddRange(PobierzPlanoweZZipa(ZipNazwaT, pasujaceId, godzinaStart, "Tramwaj (ROZKŁAD)"));
                lista.AddRange(PobierzPlanoweZZipa(ZipNazwaA, pasujaceId, godzinaStart, "Autobus (ROZKŁAD)"));
                return lista.OrderBy(x => x.Sekundy).Take(40).Select(x => x.Dto).ToList();
            });

            if (planoweGtfs.Count > 0)
            {
                var komunikat = odGodziny.HasValue
                    ? "Wyświetlono planowy rozkład GTFS (dane LIVE obejmują tylko najbliższe kursy)."
                    : "Brak widoku LIVE – wyświetlono aktualny rozkład planowy GTFS.";

                return new WynikPobierania(
                    planoweGtfs,
                    true,
                    komunikat,
                    $"Rozkład{dopisekGodziny}: {nazwaPrzystanku}"
                );
            }
        }

        if (!bladLive)
        {
            return new WynikPobierania(
                [],
                false,
                $"Brak odjazdów z przystanku „{nazwaPrzystanku}”{dopisekGodziny}.",
                $"Odjazdy{dopisekGodziny}: {nazwaPrzystanku}"
            );
        }

        var powod = bladTram ?? bladBus ?? "Serwer nie odpowiada";
        return new WynikPobierania(
            PobierzRozkladPlanowy(czyste, odGodziny),
            true,
            $"Brak widoku LIVE – pokazano rozkład zapasowy. (Powód: {powod})",
            $"Planowe{dopisekGodziny}: {czyste}"
        );
    }

    // --- 3. PRZYSTANKI DO MAPY (POGRUPOWANE PO NAZWIE) ---
    public async Task<List<MapaPrzystanekJsDto>> PobierzPrzystankiDoMapyAsync(CancellationToken ct = default)
    {
        await ZaladujSlownikiAsync(ct);

        if (_przystanki.Count == 0)
            return [];

        return _przystanki.Values
            .Where(p => p.Lat.HasValue && p.Lon.HasValue && !string.IsNullOrWhiteSpace(p.Nazwa))
            .GroupBy(p => p.Nazwa, StringComparer.OrdinalIgnoreCase)
            .Select(g => new MapaPrzystanekJsDto(
                Name: g.First().Nazwa,
                Lat: g.Average(x => x.Lat!.Value),
                Lon: g.Average(x => x.Lon!.Value)
            ))
            .ToList();
    }

    // --- 4. ODJAZDY LIVE DLA KLIKNIĘTEGO PRZYSTANKU NA MAPIE ---
    public async Task<List<PrzystanekOdjazdJsDto>> PobierzOdjazdyDlaPrzystankuMapyAsync(
        string nazwaPrzystanku, CancellationToken ct = default)
    {
        await ZaladujSlownikiAsync(ct);

        var stopIds = _przystanki
            .Where(kv => kv.Value.Nazwa.Equals(nazwaPrzystanku, StringComparison.OrdinalIgnoreCase))
            .Select(kv => kv.Key)
            .ToHashSet();

        if (stopIds.Count == 0)
            return [];

        var terazUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var minUnix = terazUnix - 30;

        var tramTask = PobierzOdjazdyMapyZFeedAsync(TripUpdatesT, stopIds, minUnix, terazUnix, "Tramwaj", czyTramwaj: true, ct);
        var busTask = PobierzOdjazdyMapyZFeedAsync(TripUpdatesA, stopIds, minUnix, terazUnix, "Autobus", czyTramwaj: false, ct);

        await Task.WhenAll(tramTask, busTask);

        var wszystkie = new List<(long CzasUnix, PrzystanekOdjazdJsDto Dto)>();
        wszystkie.AddRange(tramTask.Result);
        wszystkie.AddRange(busTask.Result);

        var widziane = new HashSet<string>();
        var wynik = new List<PrzystanekOdjazdJsDto>();

        foreach (var item in wszystkie.OrderBy(x => x.CzasUnix))
        {
            var d = item.Dto;
            var klucz = $"{d.Line}|{d.Direction}|{d.Time}";
            if (!widziane.Add(klucz)) continue;

            wynik.Add(d);
            if (wynik.Count >= 18) break;
        }

        return wynik;
    }

    private async Task<List<(long CzasUnix, PrzystanekOdjazdJsDto Dto)>> PobierzOdjazdyMapyZFeedAsync(
        string url, HashSet<string> stopIds, long minUnix, long terazUnix, string typ, bool czyTramwaj, CancellationToken ct)
    {
        List<GtfsEntity>? entities;
        if (_ostatniFeed.TryGetValue(url, out var cache)
            && DateTimeOffset.UtcNow - cache.Czas <= TimeSpan.FromSeconds(10))
        {
            entities = cache.Entities;
        }
        else
        {
            var (pobrane, blad) = await PobierzFeedAsync(url, ct);
            if (blad != null || pobrane is null)
                return [];
            entities = pobrane;
        }

        var wynik = new List<(long, PrzystanekOdjazdJsDto)>();

        foreach (var entity in entities)
        {
            var tu = entity.TripUpdate;
            if (tu is null || tu.StopTimes.Count == 0) continue;

            foreach (var st in tu.StopTimes)
            {
                if (string.IsNullOrWhiteSpace(st.StopId) || !stopIds.Contains(st.StopId))
                    continue;

                long czasUnix = st.DepartureTime > 0 ? st.DepartureTime : st.ArrivalTime;
                if (czasUnix < minUnix) continue;

                var zaMinut = (int)Math.Max(0, Math.Round((czasUnix - terazUnix) / 60.0));
                var godzina = DateTimeOffset.FromUnixTimeSeconds(czasUnix).ToLocalTime().ToString("HH:mm");
                var (_, kierunek, numerKrotki) = PobierzNazweLiniiIKierunku(tu.RouteId, tu.TripId, null);

                wynik.Add((czasUnix, new PrzystanekOdjazdJsDto(
                    Line: numerKrotki,
                    Direction: kierunek,
                    Type: typ,
                    IsTram: czyTramwaj,
                    Minutes: zaMinut,
                    Time: godzina,
                    TripId: tu.TripId,
                    VehicleId: tu.VehicleId
                )));
            }
        }

        return wynik;
    }

    // --- PARSOWANIE GTFS-RT (PROTOBUF) ---
    private async Task<(List<PojazdDto> Lista, string? Blad)> PobierzPozycjeZPlikuAsync(
        string url, string typ, bool czyTramwaj, CancellationToken ct = default)
    {
        var (entities, blad) = await PobierzFeedAsync(url, ct);
        if (blad != null || entities is null)
            return ([], blad ?? "Pusta odpowiedź");

        var wynik = new List<PojazdDto>();

        foreach (var entity in entities)
        {
            var v = entity.Vehicle;
            if (v is null || !v.Lat.HasValue || !v.Lon.HasValue) continue;

            var (linia, kierunek, numerKrotki) = PobierzNazweLiniiIKierunku(v.RouteId, v.TripId, v.Label);
            var nazwa = string.IsNullOrWhiteSpace(kierunek) ? linia : $"{linia} → {kierunek}";

            wynik.Add(new PojazdDto(
                Id: entity.Id ?? v.VehicleId ?? Guid.NewGuid().ToString(),
                LiniaIKierunek: nazwa,
                SzerokoscRaw: v.Lat.Value * 3600000.0,
                DlugoscRaw: v.Lon.Value * 3600000.0,
                KierunekStopnie: v.Bearing.HasValue ? (int)Math.Round(v.Bearing.Value) : null,
                CzyUsuniety: false
            )
            {
                TypPojazdu = typ,
                NumerLinii = numerKrotki,
                Kierunek = kierunek,
                TripId = v.TripId,
                VehicleId = v.VehicleId,
                CzyTramwaj = czyTramwaj,
                CzyPlanowy = false,
                InfoDodatkowe = $"LIVE · GPS: {v.Lat.Value:F5}, {v.Lon.Value:F5}"
            });
        }

        return (wynik, null);
    }

    private async Task<(List<(long CzasUnix, PojazdDto Dto)> Lista, string? Blad)> PobierzOdjazdyZPlikuAsync(
        string url, HashSet<string> stopIds, long minUnix, string typ)
    {
        var (entities, blad) = await PobierzFeedAsync(url);
        if (blad != null || entities is null)
            return ([], blad ?? "Pusta odpowiedź");

        var terazUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var wynik = new List<(long, PojazdDto)>();

        foreach (var entity in entities)
        {
            var tu = entity.TripUpdate;
            if (tu is null || tu.StopTimes.Count == 0) continue;

            foreach (var st in tu.StopTimes)
            {
                if (string.IsNullOrWhiteSpace(st.StopId) || !stopIds.Contains(st.StopId))
                    continue;

                long czasUnix = st.DepartureTime > 0 ? st.DepartureTime : st.ArrivalTime;
                if (czasUnix < minUnix) continue;

                var zaMinut = (int)Math.Max(0, Math.Round((czasUnix - terazUnix) / 60.0));
                var godzina = DateTimeOffset.FromUnixTimeSeconds(czasUnix).ToLocalTime().ToString("HH:mm");
                var czasTekst = zaMinut == 0 ? "Teraz" : $"za {zaMinut} min";

                var (linia, kierunek, numerKrotki) = PobierzNazweLiniiIKierunku(tu.RouteId, tu.TripId, null);
                var nazwa = string.IsNullOrWhiteSpace(kierunek) ? linia : $"{linia} → {kierunek}";

                double? latRaw = null, lonRaw = null;
                if (_przystanki.TryGetValue(st.StopId, out var przystanekInfo) && przystanekInfo.Lat.HasValue)
                {
                    latRaw = przystanekInfo.Lat.Value * 3600000.0;
                    lonRaw = przystanekInfo.Lon!.Value * 3600000.0;
                }

                wynik.Add((czasUnix, new PojazdDto(
                    Id: $"{entity.Id}-{st.StopId}-{czasUnix}",
                    LiniaIKierunek: nazwa,
                    SzerokoscRaw: latRaw,
                    DlugoscRaw: lonRaw,
                    KierunekStopnie: null,
                    CzyUsuniety: false
                )
                {
                    TypPojazdu = typ,
                    NumerLinii = numerKrotki,
                    Kierunek = kierunek,
                    CzyTramwaj = typ.Contains("Tramwaj", StringComparison.OrdinalIgnoreCase),
                    CzyPlanowy = false,
                    CzyLokalizacjaPrzystanku = true,
                    InfoDodatkowe = $"Odjazd: {czasTekst} ({godzina})"
                }));
            }
        }

        return (wynik, null);
    }

    // --- ODCZYT ROZKŁADU STATYCZNEGO Z STOP_TIMES.TXT (DLA WYBRANEJ GODZINY) ---
    private List<(int Sekundy, PojazdDto Dto)> PobierzPlanoweZZipa(
        string nazwaPlikuZip, HashSet<string> stopIds, TimeSpan odGodziny, string typ)
    {
        var sciezka = Path.Combine(FileSystem.CacheDirectory, nazwaPlikuZip);
        if (!File.Exists(sciezka)) return [];

        var wynik = new List<(int, PojazdDto)>();
        var widziane = new HashSet<string>();
        int minSekund = (int)odGodziny.TotalSeconds;

        using var zip = ZipFile.OpenRead(sciezka);
        WczytajCsv(zip, "stop_times.txt", (kol, pola) =>
        {
            var stopId = PobierzPole(kol, pola, "stop_id");
            if (!stopIds.Contains(stopId)) return;

            var depStr = PobierzPole(kol, pola, "departure_time");
            var sekundy = ParsujCzasGtfs(depStr);
            if (sekundy < minSekund) return;

            var tripId = PobierzPole(kol, pola, "trip_id");
            var (linia, kierunek, numerKrotki) = PobierzNazweLiniiIKierunku(null, tripId, null);
            var godzina = FormatujCzasGtfs(sekundy);

            // Usuń duplikaty (różne dni tygodnia o tej samej godzinie)
            var klucz = $"{linia}|{kierunek}|{godzina}";
            if (!widziane.Add(klucz)) return;

            var nazwa = string.IsNullOrWhiteSpace(kierunek) ? linia : $"{linia} → {kierunek}";

            double? latRaw = null, lonRaw = null;
            if (_przystanki.TryGetValue(stopId, out var info) && info.Lat.HasValue)
            {
                latRaw = info.Lat.Value * 3600000.0;
                lonRaw = info.Lon!.Value * 3600000.0;
            }

            wynik.Add((sekundy, new PojazdDto(
                Id: $"gtfs-{tripId}-{stopId}",
                LiniaIKierunek: nazwa,
                SzerokoscRaw: latRaw,
                DlugoscRaw: lonRaw,
                KierunekStopnie: null,
                CzyUsuniety: false
            )
            {
                TypPojazdu = typ,
                NumerLinii = numerKrotki,
                Kierunek = kierunek,
                CzyTramwaj = typ.Contains("Tramwaj", StringComparison.OrdinalIgnoreCase),
                CzyPlanowy = true,
                CzyLokalizacjaPrzystanku = true,
                InfoDodatkowe = $"Planowy odjazd: {godzina}"
            }));
        });

        return wynik;
    }

    private static int ParsujCzasGtfs(string? czas)
    {
        if (string.IsNullOrWhiteSpace(czas)) return -1;
        var czesci = czas.Split(':');
        if (czesci.Length < 2) return -1;
        if (!int.TryParse(czesci[0], out var h) || !int.TryParse(czesci[1], out var m)) return -1;
        int s = czesci.Length >= 3 && int.TryParse(czesci[2], out var sec) ? sec : 0;
        return h * 3600 + m * 60 + s;
    }

    private static string FormatujCzasGtfs(int sekundy)
    {
        var h = (sekundy / 3600) % 24;
        var m = (sekundy % 3600) / 60;
        return $"{h:D2}:{m:D2}";
    }

    // --- BEZPIECZNE POBIERANIE PROTOBUF (RETRY + CACHE + WŁASNY PARSER GTFS-RT 2.0) ---
    private async Task<(List<GtfsEntity>? Entities, string? Blad)> PobierzFeedAsync(string url, CancellationToken ct = default)
    {
        string? ostatniBlad = null;

        for (int proba = 0; proba < 3; proba++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var response = await _http.GetAsync(url, ct);
                if (!response.IsSuccessStatusCode)
                    throw new HttpRequestException($"Kod HTTP {(int)response.StatusCode}");

                var dane = await response.Content.ReadAsByteArrayAsync(ct);
                if (dane.Length == 0)
                    throw new InvalidDataException("Pusty plik");

                // Ochrona przed stroną błędu HTML (np. 502/503)
                if (dane[0] == (byte)'<')
                    throw new InvalidDataException("Serwer zwrócił HTML zamiast danych binarnych");

                // Automatyczne rozpakowanie, gdyby serwer wysłał GZip bez nagłówka Content-Encoding
                if (dane.Length >= 2 && dane[0] == 0x1F && dane[1] == 0x8B)
                {
                    using var compressed = new MemoryStream(dane);
                    using var gzip = new GZipStream(compressed, CompressionMode.Decompress);
                    using var decompressed = new MemoryStream();
                    await gzip.CopyToAsync(decompressed, ct);
                    dane = decompressed.ToArray();
                }

                var entities = GtfsRtParser.ParseFeed(dane);
                _ostatniFeed[url] = (entities, DateTimeOffset.UtcNow);
                return (entities, null);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (InvalidDataException) when (proba < 2)
            {
                await Task.Delay(700 * (proba + 1), ct);
            }
            catch (InvalidDataException)
            {
                ostatniBlad = "serwer ZTP aktualizuje plik – spróbuj ponownie za chwilę";
            }
            catch (TaskCanceledException)
            {
                ostatniBlad = "serwer ZTP nie odpowiedział w wyznaczonym czasie";
                break;
            }
            catch (HttpRequestException ex) when (proba < 2)
            {
                ostatniBlad = $"błąd połączenia ({ex.Message})";
                await Task.Delay(700 * (proba + 1), ct);
            }
            catch (HttpRequestException ex)
            {
                ostatniBlad = $"błąd połączenia ({ex.Message})";
            }
            catch (Exception)
            {
                ostatniBlad = "chwilowy problem z odczytem danych ZTP";
            }
        }

        // Jeśli mamy świeżą kopię z ostatnich 5 minut, użyj jej zamiast pokazywać błąd
        if (_ostatniFeed.TryGetValue(url, out var zapisany)
            && DateTimeOffset.UtcNow - zapisany.Czas <= TimeSpan.FromMinutes(5))
        {
            return (zapisany.Entities, null);
        }

        return (null, ostatniBlad ?? "nie udało się pobrać danych");
    }

    // --- ŁADOWANIE I CACHE PLIKÓW ZIP ---
    private async Task ZaladujSlownikiAsync(CancellationToken ct = default)
    {
        if (_slownikZaladowany) return;

        await _slownikLock.WaitAsync(ct);
        try
        {
            if (_slownikZaladowany) return;

            await WczytajZipAsync(ZipNazwaT, ct);
            await WczytajZipAsync(ZipNazwaA, ct);

            if (_przystanki.Count > 0 || _linie.Count > 0)
                _slownikZaladowany = true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Fallback obsłuży brak słowników
        }
        finally
        {
            _slownikLock.Release();
        }
    }

    private async Task WczytajZipAsync(string nazwaPlikuZip, CancellationToken ct = default)
    {
        var sciezka = Path.Combine(FileSystem.CacheDirectory, nazwaPlikuZip);

        if (!File.Exists(sciezka) || File.GetLastWriteTimeUtc(sciezka) < DateTime.UtcNow.AddHours(-12))
        {
            using var response = await _http.GetAsync(BaseUrl + nazwaPlikuZip, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode) return;

            await using var fs = File.Create(sciezka);
            await response.Content.CopyToAsync(fs, ct);
        }

        try
        {
            using var zip = ZipFile.OpenRead(sciezka);

            WczytajCsv(zip, "stops.txt", (kol, pola) =>
            {
                var id = PobierzPole(kol, pola, "stop_id");
                var nazwa = PobierzPole(kol, pola, "stop_name");
                var latOk = double.TryParse(PobierzPole(kol, pola, "stop_lat"), CultureInfo.InvariantCulture, out var lat);
                var lonOk = double.TryParse(PobierzPole(kol, pola, "stop_lon"), CultureInfo.InvariantCulture, out var lon);

                if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(nazwa))
                    _przystanki[id] = (nazwa, latOk ? lat : null, lonOk ? lon : null);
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
        catch (InvalidDataException)
        {
            // Jeśli zapisany ZIP jest uszkodzony, usuń go, żeby kolejna próba pobrała go na nowo
            try { File.Delete(sciezka); } catch { }
        }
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

    private (string Linia, string Kierunek, string NumerKrotki) PobierzNazweLiniiIKierunku(string? routeId, string? tripId, string? fallbackLabel)
    {
        string kierunek = string.Empty;
        string? efektywneRouteId = routeId;

        if (!string.IsNullOrEmpty(tripId) && _kursy.TryGetValue(tripId, out var info))
        {
            if (string.IsNullOrEmpty(efektywneRouteId))
                efektywneRouteId = info.RouteId;
            kierunek = info.Kierunek;
        }

        if (!string.IsNullOrEmpty(efektywneRouteId) && _linie.TryGetValue(efektywneRouteId, out var numer))
            return ($"Linia {numer}", kierunek, numer);

        if (!string.IsNullOrWhiteSpace(fallbackLabel))
            return ($"Pojazd {fallbackLabel}", kierunek, fallbackLabel.Trim());

        return ("Kurs MPK", kierunek, "MPK");
    }

    // --- ZAPASOWY ROZKŁAD PLANOWY ---
    public List<PojazdDto> PobierzRozkladPlanowy(string? przystanek = null, TimeSpan? odGodziny = null)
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

        var baza = odGodziny.HasValue
            ? DateTime.Today.Add(odGodziny.Value)
            : DateTime.Now;

        var minutyDnia = baza.Hour * 60 + baza.Minute;
        var wynik = new List<(int ZaIle, PojazdDto Dto)>();

        int id = 1;
        foreach (var l in rozklad)
        {
            var reszta = (minutyDnia - l.Przesuniecie) % l.CoIle;
            if (reszta < 0) reszta += l.CoIle;

            var zaIle = reszta == 0 ? 0 : l.CoIle - reszta;
            var godzinaOdjazdu = baza.AddMinutes(zaIle).ToString("HH:mm");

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
                InfoDodatkowe = odGodziny.HasValue
                    ? $"Planowy odjazd: {godzinaOdjazdu} (co {l.CoIle} min)"
                    : $"Za ok. {zaIle} min (planowy odjazd: {godzinaOdjazdu}, co {l.CoIle} min)"
            }));
        }

        return wynik.OrderBy(x => x.ZaIle).Select(x => x.Dto).ToList();
    }

    // --- LEKKI, BEZPIECZNY WĄTKOWO PARSER GTFS-RT 2.0 (BEZ BŁĘDÓW STAREGO PROTOBUF-NET) ---
    private sealed class GtfsEntity
    {
        public string? Id;
        public GtfsVehicle? Vehicle;
        public GtfsTripUpdate? TripUpdate;
    }

    private sealed class GtfsVehicle
    {
        public string? TripId;
        public string? RouteId;
        public string? VehicleId;
        public string? Label;
        public float? Lat;
        public float? Lon;
        public float? Bearing;
    }

    private sealed class GtfsTripUpdate
    {
        public string? TripId;
        public string? RouteId;
        public string? VehicleId;
        public List<GtfsStopTime> StopTimes { get; } = [];
    }

    private sealed class GtfsStopTime
    {
        public string? StopId;
        public long ArrivalTime;
        public long DepartureTime;
    }

    private static class GtfsRtParser
    {
        public static List<GtfsEntity> ParseFeed(ReadOnlySpan<byte> data)
        {
            var list = new List<GtfsEntity>();
            int pos = 0;
            bool hasHeader = false;

            while (pos < data.Length)
            {
                // ZTP Kraków potrafi zostawiać zerowe bajty (padding) na końcu nadpisanego pliku .pb
                if (data[pos] == 0)
                    break;

                try
                {
                    var (field, wire) = ReadTag(data, ref pos);
                    if (field == 1 && wire == 2) // header
                    {
                        Skip(data, ref pos, wire);
                        hasHeader = true;
                    }
                    else if (field == 2 && wire == 2) // entity
                    {
                        var entityBytes = ReadBytes(data, ref pos);
                        try
                        {
                            list.Add(ParseEntity(entityBytes));
                        }
                        catch (InvalidDataException)
                        {
                            // Pomiń pojedynczy uszkodzony rekord i czytaj kolejne
                        }
                    }
                    else
                    {
                        Skip(data, ref pos, wire);
                    }
                }
                catch (InvalidDataException)
                {
                    // Jeśli plik ma już poprawny nagłówek lub wczytane pojazdy, przerwij na uszkodzonym ogonie
                    if (hasHeader || list.Count > 0)
                        break;
                    throw;
                }
            }
            return list;
        }

        private static GtfsEntity ParseEntity(ReadOnlySpan<byte> data)
        {
            var e = new GtfsEntity();
            int pos = 0;
            while (pos < data.Length)
            {
                var (field, wire) = ReadTag(data, ref pos);
                if (field == 1 && wire == 2) e.Id = ReadString(data, ref pos);
                else if (field == 3 && wire == 2) e.TripUpdate = ParseTripUpdate(ReadBytes(data, ref pos));
                else if (field == 4 && wire == 2) e.Vehicle = ParseVehicle(ReadBytes(data, ref pos));
                else Skip(data, ref pos, wire);
            }
            return e;
        }

        private static GtfsVehicle ParseVehicle(ReadOnlySpan<byte> data)
        {
            var v = new GtfsVehicle();
            int pos = 0;
            while (pos < data.Length)
            {
                var (field, wire) = ReadTag(data, ref pos);
                if (field == 1 && wire == 2) ParseTrip(ReadBytes(data, ref pos), out v.TripId, out v.RouteId);
                else if (field == 2 && wire == 2) ParsePosition(ReadBytes(data, ref pos), v);
                else if (field == 8 && wire == 2) ParseVehicleDescriptor(ReadBytes(data, ref pos), out v.VehicleId, out v.Label);
                else Skip(data, ref pos, wire);
            }
            return v;
        }

        private static void ParsePosition(ReadOnlySpan<byte> data, GtfsVehicle v)
        {
            int pos = 0;
            while (pos < data.Length)
            {
                var (field, wire) = ReadTag(data, ref pos);
                if (field == 1 && wire == 5) v.Lat = ReadFloat(data, ref pos);
                else if (field == 2 && wire == 5) v.Lon = ReadFloat(data, ref pos);
                else if (field == 3 && wire == 5) v.Bearing = ReadFloat(data, ref pos);
                else Skip(data, ref pos, wire);
            }
        }

        private static GtfsTripUpdate ParseTripUpdate(ReadOnlySpan<byte> data)
        {
            var tu = new GtfsTripUpdate();
            int pos = 0;
            while (pos < data.Length)
            {
                var (field, wire) = ReadTag(data, ref pos);
                if (field == 1 && wire == 2) ParseTrip(ReadBytes(data, ref pos), out tu.TripId, out tu.RouteId);
                else if (field == 2 && wire == 2) tu.StopTimes.Add(ParseStopTime(ReadBytes(data, ref pos)));
                else if (field == 3 && wire == 2) ParseVehicleDescriptor(ReadBytes(data, ref pos), out tu.VehicleId, out _);
                else Skip(data, ref pos, wire);
            }
            return tu;
        }

        private static GtfsStopTime ParseStopTime(ReadOnlySpan<byte> data)
        {
            var st = new GtfsStopTime();
            int pos = 0;
            while (pos < data.Length)
            {
                var (field, wire) = ReadTag(data, ref pos);
                if (field == 2 && wire == 2) st.ArrivalTime = ParseStopTimeEvent(ReadBytes(data, ref pos));
                else if (field == 3 && wire == 2) st.DepartureTime = ParseStopTimeEvent(ReadBytes(data, ref pos));
                else if (field == 4 && wire == 2) st.StopId = ReadString(data, ref pos);
                else Skip(data, ref pos, wire);
            }
            return st;
        }

        private static long ParseStopTimeEvent(ReadOnlySpan<byte> data)
        {
            long time = 0;
            int pos = 0;
            while (pos < data.Length)
            {
                var (field, wire) = ReadTag(data, ref pos);
                if (field == 2 && wire == 0) time = (long)ReadVarint(data, ref pos);
                else Skip(data, ref pos, wire);
            }
            return time;
        }

        private static void ParseTrip(ReadOnlySpan<byte> data, out string? tripId, out string? routeId)
        {
            tripId = null;
            routeId = null;
            int pos = 0;
            while (pos < data.Length)
            {
                var (field, wire) = ReadTag(data, ref pos);
                if (field == 1 && wire == 2) tripId = ReadString(data, ref pos);
                else if (field == 5 && wire == 2) routeId = ReadString(data, ref pos);
                else Skip(data, ref pos, wire);
            }
        }

        private static void ParseVehicleDescriptor(ReadOnlySpan<byte> data, out string? id, out string? label)
        {
            id = null;
            label = null;
            int pos = 0;
            while (pos < data.Length)
            {
                var (field, wire) = ReadTag(data, ref pos);
                if (field == 1 && wire == 2) id = ReadString(data, ref pos);
                else if (field == 2 && wire == 2) label = ReadString(data, ref pos);
                else Skip(data, ref pos, wire);
            }
        }

        private static (int Field, int Wire) ReadTag(ReadOnlySpan<byte> data, ref int pos)
        {
            ulong tag = ReadVarint(data, ref pos);
            int field = (int)(tag >> 3);
            int wire = (int)(tag & 0x7);
            if (field == 0) throw new InvalidDataException("Invalid protobuf field 0");
            return (field, wire);
        }

        private static ulong ReadVarint(ReadOnlySpan<byte> data, ref int pos)
        {
            ulong result = 0;
            int shift = 0;
            while (pos < data.Length && shift < 64)
            {
                byte b = data[pos++];
                result |= (ulong)(b & 0x7F) << shift;
                if ((b & 0x80) == 0) return result;
                shift += 7;
            }
            throw new InvalidDataException("Truncated varint");
        }

        private static ReadOnlySpan<byte> ReadBytes(ReadOnlySpan<byte> data, ref int pos)
        {
            int len = (int)ReadVarint(data, ref pos);
            if (len < 0 || pos + len > data.Length)
                throw new InvalidDataException("Truncated length-delimited field");
            var slice = data.Slice(pos, len);
            pos += len;
            return slice;
        }

        private static string ReadString(ReadOnlySpan<byte> data, ref int pos) =>
            Encoding.UTF8.GetString(ReadBytes(data, ref pos));

        private static float ReadFloat(ReadOnlySpan<byte> data, ref int pos)
        {
            if (pos + 4 > data.Length) throw new InvalidDataException("Truncated float");
            float val = BinaryPrimitives.ReadSingleLittleEndian(data.Slice(pos, 4));
            pos += 4;
            return val;
        }

        private static void Skip(ReadOnlySpan<byte> data, ref int pos, int wire)
        {
            switch (wire)
            {
                case 0: ReadVarint(data, ref pos); break;
                case 1:
                    if (pos + 8 > data.Length) throw new InvalidDataException("Truncated 64-bit");
                    pos += 8;
                    break;
                case 2: ReadBytes(data, ref pos); break;
                case 5:
                    if (pos + 4 > data.Length) throw new InvalidDataException("Truncated 32-bit");
                    pos += 4;
                    break;
                default:
                    throw new InvalidDataException($"Unsupported wire type {wire}");
            }
        }
    }
}