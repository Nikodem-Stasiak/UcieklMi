using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UcieklMi.Models;
using UcieklMi.Services;

namespace UcieklMi.ViewModels;

public enum TypFiltraMapy
{
    Wszystkie,
    Tramwaje,
    Autobusy
}

public record CelMapy(
    string? Id,
    double Lat,
    double Lon,
    string Nazwa,
    bool CzyPrzystanek
);

public partial class MapaViewModel : ObservableObject
{
    private const int InterwalSekundy = 10;

    private readonly KomunikacjaSerwis _serwis;
    private readonly SemaphoreSlim _odswiezLock = new(1, 1);

    private List<PojazdDto> _wszystkiePojazdy = [];
    private CancellationTokenSource? _pollingCts;
    private DateTime? _ostatniaAktualizacja;
    private bool _przystankiZaladowane;

    public event Action<string>? DaneNaMapeGotowe;
    public event Action<string>? PrzystankiNaMapeGotowe;
    public event Action<CelMapy>? CelDoWskazaniaGotowy;
    public event Action? WidokZresetowany;

    public CelMapy? OczekujacyCel { get; private set; }
    public string OstatniJsonPojazdow { get; private set; } = "[]";
    public string OstatniJsonPrzystankow { get; private set; } = "[]";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OdswiezTerazCommand))]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(KolorWszystkie))]
    [NotifyPropertyChangedFor(nameof(KolorTekstuWszystkie))]
    [NotifyPropertyChangedFor(nameof(KolorTramwaje))]
    [NotifyPropertyChangedFor(nameof(KolorTekstuTramwaje))]
    [NotifyPropertyChangedFor(nameof(KolorAutobusy))]
    [NotifyPropertyChangedFor(nameof(KolorTekstuAutobusy))]
    private TypFiltraMapy _filtrTypu = TypFiltraMapy.Wszystkie;

    [ObservableProperty]
    private string _filtrLinii = string.Empty;

    [ObservableProperty]
    private bool _czyAutoOdswiezanie = true;

    [ObservableProperty]
    private string _komunikatStatusu = "Ładowanie pojazdów LIVE…";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CzyJestBlad))]
    private string _komunikatBledu = string.Empty;

    public bool CzyJestBlad => !string.IsNullOrWhiteSpace(KomunikatBledu);

    private static readonly Color KolorAktywnyTlo = Color.FromArgb("#0284C7");
    private static readonly Color KolorAktywnyAutobusTlo = Color.FromArgb("#059669");
    private static readonly Color KolorNieaktywnyTloJasny = Color.FromArgb("#E0F2FE");
    private static readonly Color KolorNieaktywnyTekstJasny = Color.FromArgb("#0369A1");
    private static readonly Color KolorNieaktywnyTloCiemny = Color.FromArgb("#1E293B");
    private static readonly Color KolorNieaktywnyTekstCiemny = Color.FromArgb("#7DD3FC");

    private static bool CzyCiemnyMotyw => Application.Current?.RequestedTheme == AppTheme.Dark;
    private static Color KolorNieaktywnyTlo => CzyCiemnyMotyw ? KolorNieaktywnyTloCiemny : KolorNieaktywnyTloJasny;
    private static Color KolorNieaktywnyTekst => CzyCiemnyMotyw ? KolorNieaktywnyTekstCiemny : KolorNieaktywnyTekstJasny;

    public Color KolorWszystkie => FiltrTypu == TypFiltraMapy.Wszystkie ? KolorAktywnyTlo : KolorNieaktywnyTlo;
    public Color KolorTekstuWszystkie => FiltrTypu == TypFiltraMapy.Wszystkie ? Colors.White : KolorNieaktywnyTekst;

    public Color KolorTramwaje => FiltrTypu == TypFiltraMapy.Tramwaje ? KolorAktywnyTlo : KolorNieaktywnyTlo;
    public Color KolorTekstuTramwaje => FiltrTypu == TypFiltraMapy.Tramwaje ? Colors.White : KolorNieaktywnyTekst;

    public Color KolorAutobusy => FiltrTypu == TypFiltraMapy.Autobusy ? KolorAktywnyAutobusTlo : KolorNieaktywnyTlo;
    public Color KolorTekstuAutobusy => FiltrTypu == TypFiltraMapy.Autobusy ? Colors.White : KolorNieaktywnyTekst;

    public MapaViewModel(KomunikacjaSerwis serwis)
    {
        _serwis = serwis;

        if (Application.Current is not null)
        {
            Application.Current.RequestedThemeChanged += (_, _) => OdswiezKoloryFiltrow();
        }
    }

    private void OdswiezKoloryFiltrow()
    {
        OnPropertyChanged(nameof(KolorWszystkie));
        OnPropertyChanged(nameof(KolorTekstuWszystkie));
        OnPropertyChanged(nameof(KolorTramwaje));
        OnPropertyChanged(nameof(KolorTekstuTramwaje));
        OnPropertyChanged(nameof(KolorAutobusy));
        OnPropertyChanged(nameof(KolorTekstuAutobusy));
    }

    partial void OnFiltrTypuChanged(TypFiltraMapy value) => ZastosujFiltryNatychmiast();

    partial void OnFiltrLiniiChanged(string value) => ZastosujFiltryNatychmiast();

    [RelayCommand]
    private void UstawFiltrWszystkie() => FiltrTypu = TypFiltraMapy.Wszystkie;

    [RelayCommand]
    private void UstawFiltrTramwaje() => FiltrTypu = TypFiltraMapy.Tramwaje;

    [RelayCommand]
    private void UstawFiltrAutobusy() => FiltrTypu = TypFiltraMapy.Autobusy;

    [RelayCommand]
    private void WyczyscFiltrLinii() => FiltrLinii = string.Empty;

    [RelayCommand]
    private void WycentrujKrakow()
    {
        OczekujacyCel = null;
        WidokZresetowany?.Invoke();
    }

    private bool MoznaOdswiezyc() => !IsBusy;

    [RelayCommand(CanExecute = nameof(MoznaOdswiezyc))]
    private async Task OdswiezTerazAsync()
    {
        await PobierzIZaktualizujAsync(_pollingCts?.Token ?? CancellationToken.None);
    }

    public void UstawCelDoWskazania(PojazdDto pojazd)
    {
        if (!pojazd.SzerokoscGps.HasValue || !pojazd.DlugoscGps.HasValue)
            return;

        // Jeśli aktywny filtr ukryłby kliknięty pojazd, zresetuj kolidujące filtry
        if (!pojazd.CzyLokalizacjaPrzystanku)
        {
            if ((FiltrTypu == TypFiltraMapy.Tramwaje && !pojazd.CzyTramwaj) ||
                (FiltrTypu == TypFiltraMapy.Autobusy && pojazd.CzyTramwaj))
            {
                FiltrTypu = TypFiltraMapy.Wszystkie;
            }

            if (!string.IsNullOrWhiteSpace(FiltrLinii) && !PasujeDoFiltraLinii(pojazd, FiltrLinii))
            {
                FiltrLinii = string.Empty;
            }
        }

        var cel = new CelMapy(
            Id: pojazd.Id,
            Lat: pojazd.SzerokoscGps.Value,
            Lon: pojazd.DlugoscGps.Value,
            Nazwa: pojazd.LiniaIKierunek ?? "Pojazd",
            CzyPrzystanek: pojazd.CzyLokalizacjaPrzystanku
        );

        OczekujacyCel = cel;
        CelDoWskazaniaGotowy?.Invoke(cel);
    }

    public CelMapy? PobierzOczekujacyCel()
    {
        var cel = OczekujacyCel;
        OczekujacyCel = null;
        return cel;
    }

    public void RozpocznijOdswiezanie()
    {
        ZatrzymajOdswiezanie();

        _pollingCts = new CancellationTokenSource();
        var ct = _pollingCts.Token;
        _ = PetlaOdswiezaniaAsync(ct);
    }

    public void ZatrzymajOdswiezanie()
    {
        if (_pollingCts is null) return;
        try
        {
            _pollingCts.Cancel();
            _pollingCts.Dispose();
        }
        catch
        {
            // Ignoruj przy zamykaniu
        }
        finally
        {
            _pollingCts = null;
        }
    }

    private async Task PetlaOdswiezaniaAsync(CancellationToken ct)
    {
        await PobierzIZaktualizujAsync(ct);

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(InterwalSekundy));
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                if (CzyAutoOdswiezanie)
                {
                    await PobierzIZaktualizujAsync(ct);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normalne zatrzymanie po opuszczeniu zakładki
        }
    }

    private async Task PobierzIZaktualizujAsync(CancellationToken ct)
    {
        if (!await _odswiezLock.WaitAsync(0, ct))
            return;

        try
        {
            if (Connectivity.Current.NetworkAccess != NetworkAccess.Internet)
            {
                KomunikatBledu = "Brak internetu – wyświetlono ostatnie znane pozycje.";
                return;
            }

            IsBusy = true;
            var wynik = await _serwis.PobierzWszystkieAsync(ct);

            if (ct.IsCancellationRequested)
                return;

            if (wynik.CzyTrybPlanowy)
            {
                KomunikatBledu = wynik.KomunikatBledu ?? "Brak danych LIVE – zachowano ostatnie znane pozycje.";
                if (_wszystkiePojazdy.Count == 0)
                    KomunikatStatusu = "Brak aktywnych pojazdów LIVE";
                return;
            }

            _wszystkiePojazdy = wynik.Pojazdy
                .Where(p => p.CzyMaLokalizacje && !p.CzyPlanowy)
                .ToList();

            _ostatniaAktualizacja = DateTime.Now;
            KomunikatBledu = wynik.KomunikatBledu ?? string.Empty;

            if (!_przystankiZaladowane)
            {
                var przystanki = await _serwis.PobierzPrzystankiDoMapyAsync(ct);
                if (przystanki.Count > 0)
                {
                    _przystankiZaladowane = true;
                    OstatniJsonPrzystankow = JsonSerializer.Serialize(przystanki);
                    PrzystankiNaMapeGotowe?.Invoke(OstatniJsonPrzystankow);
                }
            }

            ZastosujFiltryNatychmiast();
        }
        catch (OperationCanceledException)
        {
            // Przerwane przy wyjściu z zakładki
        }
        catch (Exception ex)
        {
            KomunikatBledu = $"Błąd odświeżania mapy: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
            _odswiezLock.Release();
        }
    }

    public async Task<string> PobierzOdjazdyDlaPrzystankuJsonAsync(string nazwaPrzystanku)
    {
        try
        {
            var odjazdy = await _serwis.PobierzOdjazdyDlaPrzystankuMapyAsync(
                nazwaPrzystanku, _pollingCts?.Token ?? CancellationToken.None);
            return JsonSerializer.Serialize(odjazdy);
        }
        catch
        {
            return "[]";
        }
    }

    public bool WskazPojazdZPrzystanku(string? tripId, string? vehicleId, string? line, double? stopLat, double? stopLon)
    {
        PojazdDto? znaleziony = null;

        if (!string.IsNullOrWhiteSpace(tripId))
            znaleziony = _wszystkiePojazdy.FirstOrDefault(p => string.Equals(p.TripId, tripId, StringComparison.Ordinal));

        if (znaleziony is null && !string.IsNullOrWhiteSpace(vehicleId))
            znaleziony = _wszystkiePojazdy.FirstOrDefault(p => string.Equals(p.VehicleId, vehicleId, StringComparison.Ordinal));

        if (znaleziony is null && !string.IsNullOrWhiteSpace(line))
        {
            var kandydaci = _wszystkiePojazdy
                .Where(p => string.Equals(p.NumerLinii, line, StringComparison.OrdinalIgnoreCase) && p.CzyMaLokalizacje)
                .ToList();

            if (kandydaci.Count > 0)
            {
                znaleziony = (stopLat.HasValue && stopLon.HasValue)
                    ? kandydaci.OrderBy(p =>
                        Math.Pow(p.SzerokoscGps!.Value - stopLat.Value, 2) +
                        Math.Pow(p.DlugoscGps!.Value - stopLon.Value, 2)).First()
                    : kandydaci.First();
            }
        }

        if (znaleziony is null || !znaleziony.CzyMaLokalizacje)
            return false;

        UstawCelDoWskazania(znaleziony);
        return true;
    }

    private void ZastosujFiltryNatychmiast()
    {
        IEnumerable<PojazdDto> zapytanie = _wszystkiePojazdy;

        if (FiltrTypu == TypFiltraMapy.Tramwaje)
            zapytanie = zapytanie.Where(p => p.CzyTramwaj);
        else if (FiltrTypu == TypFiltraMapy.Autobusy)
            zapytanie = zapytanie.Where(p => !p.CzyTramwaj);

        if (!string.IsNullOrWhiteSpace(FiltrLinii))
            zapytanie = zapytanie.Where(p => PasujeDoFiltraLinii(p, FiltrLinii));

        var przefiltrowane = zapytanie
            .Select(p => new MapaPojazdJsDto(
                Id: p.Id ?? Guid.NewGuid().ToString(),
                Line: string.IsNullOrWhiteSpace(p.NumerLinii) ? "?" : p.NumerLinii,
                Name: p.LiniaIKierunek ?? "Pojazd",
                Type: p.TypPojazdu,
                IsTram: p.CzyTramwaj,
                Lat: p.SzerokoscGps!.Value,
                Lon: p.DlugoscGps!.Value,
                Bearing: p.KierunekStopnie,
                TripId: p.TripId,
                VehicleId: p.VehicleId
            ))
            .ToList();

        var czasTekst = _ostatniaAktualizacja.HasValue
            ? $" · Aktualizacja: {_ostatniaAktualizacja.Value:HH:mm:ss}"
            : string.Empty;

        KomunikatStatusu = $"Widoczne: {przefiltrowane.Count} / {_wszystkiePojazdy.Count}{czasTekst}";

        OstatniJsonPojazdow = JsonSerializer.Serialize(przefiltrowane);
        DaneNaMapeGotowe?.Invoke(OstatniJsonPojazdow);
    }

    private static bool PasujeDoFiltraLinii(PojazdDto pojazd, string filtr)
    {
        var tokeny = filtr.Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokeny.Length == 0) return true;

        foreach (var token in tokeny)
        {
            if (!string.IsNullOrWhiteSpace(pojazd.NumerLinii) &&
                pojazd.NumerLinii.StartsWith(token, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (string.IsNullOrWhiteSpace(pojazd.NumerLinii) &&
                !string.IsNullOrWhiteSpace(pojazd.LiniaIKierunek) &&
                pojazd.LiniaIKierunek.Contains(token, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}

