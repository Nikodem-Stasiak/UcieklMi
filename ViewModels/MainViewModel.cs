using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UcieklMi.Models;
using UcieklMi.Services;

namespace UcieklMi.ViewModels;

public partial class MainViewModel : ObservableObject
{
    private readonly KomunikacjaSerwis _serwis;

    public ObservableCollection<PojazdDto> Pojazdy { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OdswiezCommand))]
    private bool _isBusy;

    [ObservableProperty]
    private string _szukanyPrzystanek = string.Empty;

    [ObservableProperty]
    private string _naglowekListy = "Pojazdy w Krakowie";

    [ObservableProperty]
    private string _komunikatBledu = string.Empty;

    [ObservableProperty]
    private int _liczbaPojazdow;

    [ObservableProperty]
    private string _statusRuchu = "Brak danych";

    [ObservableProperty]
    private string _radaDlaMieszkanca = "Odśwież dane na głównej zakładce, aby zobaczyć aktualną ocenę ruchu.";

    [ObservableProperty]
    private Color _kolorStatusu = Color.FromArgb("#0284C7");

    public MainViewModel(KomunikacjaSerwis serwis)
    {
        _serwis = serwis;
    }

    private bool MoznaPobrac() => !IsBusy;

    [RelayCommand(CanExecute = nameof(MoznaPobrac))]
    private async Task OdswiezAsync()
    {
        KomunikatBledu = string.Empty;
        var czySzukaPrzystanku = !string.IsNullOrWhiteSpace(SzukanyPrzystanek);

        if (Connectivity.Current.NetworkAccess != NetworkAccess.Internet)
        {
            KomunikatBledu = "Brak internetu – wyświetlono zapasowy rozkład planowy.";
            NaglowekListy = czySzukaPrzystanku
                ? $"Planowe odjazdy: {SzukanyPrzystanek.Trim()}"
                : "Rozkład planowy (Kraków)";
            WczytajListe(_serwis.PobierzRozkladPlanowy(SzukanyPrzystanek), czyPlanowy: true);
            return;
        }

        IsBusy = true;
        try
        {
            var wynik = czySzukaPrzystanku
                ? await _serwis.PobierzOdjazdyZPrzystankuAsync(SzukanyPrzystanek)
                : await _serwis.PobierzWszystkieAsync();

            KomunikatBledu = wynik.KomunikatBledu ?? string.Empty;
            NaglowekListy = wynik.Naglowek ?? "Pojazdy w Krakowie";
            WczytajListe(wynik.Pojazdy, wynik.CzyTrybPlanowy);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task WyczyscPrzystanekAsync()
    {
        SzukanyPrzystanek = string.Empty;
        await OdswiezAsync();
    }

    private void WczytajListe(List<PojazdDto> lista, bool czyPlanowy)
    {
        Pojazdy.Clear();
        foreach (var pojazd in lista)
            Pojazdy.Add(pojazd);

        if (czyPlanowy)
        {
            LiczbaPojazdow = 0;
            StatusRuchu = "Tryb planowy (brak danych LIVE)";
            RadaDlaMieszkanca = "Serwer GPS nie odpowiada lub brak internetu. Aplikacja pokazuje orientacyjne czasy odjazdów z rozkładu – miej na uwadze możliwe opóźnienia.";
            KolorStatusu = Color.FromArgb("#0284C7");
        }
        else if (string.IsNullOrWhiteSpace(SzukanyPrzystanek))
        {
            AktualizujOceneRuchu(lista.Count);
        }
        else
        {
            LiczbaPojazdow = lista.Count;
            StatusRuchu = $"Najbliższe odjazdy: {lista.Count}";
            RadaDlaMieszkanca = lista.Count > 0
                ? $"Z przystanku {SzukanyPrzystanek.Trim()} odjeżdża wkrótce {lista.Count} kursów. Sprawdź czas LIVE na liście."
                : $"Brak zaplanowanych kursów LIVE dla przystanku {SzukanyPrzystanek.Trim()}.";
            KolorStatusu = Color.FromArgb("#0284C7");
        }
    }

    private void AktualizujOceneRuchu(int liczba)
    {
        LiczbaPojazdow = liczba;

        if (liczba < 100)
        {
            StatusRuchu = "Niski ruch (poniżej 100 pojazdów)";
            RadaDlaMieszkanca = "Na mieście kursuje mało pojazdów (pora nocna, weekend lub utrudnienia). Wyjdź na przystanek z zapasem czasu.";
            KolorStatusu = Colors.Red;
        }
        else if (liczba < 300)
        {
            StatusRuchu = "Standardowy ruch (100–299 pojazdów)";
            RadaDlaMieszkanca = "Komunikacja kursuje w normalnym trybie. Sprawdź pozycję swojej linii przed wyjściem.";
            KolorStatusu = Colors.Orange;
        }
        else
        {
            StatusRuchu = "Wysoka częstotliwość (300+ pojazdów)";
            RadaDlaMieszkanca = "Szczyt komunikacyjny — na ulicach jest dużo tramwajów i autobusów, więc szybko złapiesz kolejny kurs.";
            KolorStatusu = Color.FromArgb("#059669");
        }
    }
}