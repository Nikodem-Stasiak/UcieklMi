using System.Globalization;
using System.Text.Json;
using UcieklMi.ViewModels;

namespace UcieklMi;

public partial class MapaPage : ContentPage
{
    private readonly MapaViewModel _vm;
    private bool _czyZainicjalizowanoHtml;
    private bool _czyMapaZaladowana;
    private bool _czyWidoczna;

    public MapaPage(MapaViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        BindingContext = _vm;

        _vm.DaneNaMapeGotowe += OnDaneNaMapeGotowe;
        _vm.CelDoWskazaniaGotowy += OnCelDoWskazaniaGotowy;
        _vm.WidokZresetowany += OnWidokZresetowany;

        if (Application.Current is not null)
        {
            Application.Current.RequestedThemeChanged += OnThemeChanged;
        }
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        _czyWidoczna = true;

        if (!_czyZainicjalizowanoHtml)
        {
            _czyZainicjalizowanoHtml = true;
            await ZaladujLokalnaMapeAsync();
        }
        else if (_czyMapaZaladowana)
        {
            await WyslijOczekujacyCelAsync();
        }

        _vm.RozpocznijOdswiezanie();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _czyWidoczna = false;
        _vm.ZatrzymajOdswiezanie();
    }

    private async Task ZaladujLokalnaMapeAsync()
    {
        try
        {
            var html = await WczytajZasobTekstowyAsync("mapa_live.html");
            var css = await WczytajZasobTekstowyAsync("leaflet.css");
            var js = await WczytajZasobTekstowyAsync("leaflet.js");

            html = html
                .Replace("/*__LEAFLET_CSS__*/", css)
                .Replace("/*__LEAFLET_JS__*/", js);

            MapaWebView.Source = new HtmlWebViewSource { Html = html };
        }
        catch (Exception ex)
        {
            _vm.KomunikatBledu = $"Nie udało się załadować zasobów mapy: {ex.Message}";
        }
    }

    private static async Task<string> WczytajZasobTekstowyAsync(string nazwaPliku)
    {
        await using var stream = await FileSystem.OpenAppPackageFileAsync(nazwaPliku);
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync();
    }

    private async void MapaWebView_Navigated(object? sender, WebNavigatedEventArgs e)
    {
        if (e.Result != WebNavigationResult.Success)
            return;

        _czyMapaZaladowana = true;

        await ZastosujMotywMapyAsync();

        if (!string.IsNullOrWhiteSpace(_vm.OstatniJsonPojazdow) && _vm.OstatniJsonPojazdow != "[]")
        {
            await WywolajJsBezpiecznieAsync($"window.updateVehicles({_vm.OstatniJsonPojazdow});");
        }

        await WyslijOczekujacyCelAsync();
    }

    private void OnDaneNaMapeGotowe(string json)
    {
        if (!_czyMapaZaladowana || !_czyWidoczna)
            return;

        MainThread.BeginInvokeOnMainThread(async () =>
        {
            await WywolajJsBezpiecznieAsync($"window.updateVehicles({json});");
        });
    }

    private void OnCelDoWskazaniaGotowy(CelMapy cel)
    {
        if (!_czyMapaZaladowana || !_czyWidoczna)
            return;

        MainThread.BeginInvokeOnMainThread(async () =>
        {
            _vm.PobierzOczekujacyCel();
            await WskazCelNaMapieAsync(cel);
        });
    }

    private void OnWidokZresetowany()
    {
        if (!_czyMapaZaladowana)
            return;

        MainThread.BeginInvokeOnMainThread(async () =>
        {
            await WywolajJsBezpiecznieAsync("window.resetView();");
        });
    }

    private void OnThemeChanged(object? sender, AppThemeChangedEventArgs e)
    {
        if (!_czyMapaZaladowana)
            return;

        MainThread.BeginInvokeOnMainThread(async () =>
        {
            await ZastosujMotywMapyAsync();
        });
    }

    private Task ZastosujMotywMapyAsync()
    {
        var czyCiemny = Application.Current?.RequestedTheme == AppTheme.Dark;
        return WywolajJsBezpiecznieAsync($"window.setTheme({(czyCiemny ? "true" : "false")});");
    }

    private async Task WyslijOczekujacyCelAsync()
    {
        var cel = _vm.PobierzOczekujacyCel();
        if (cel is not null)
        {
            await WskazCelNaMapieAsync(cel);
        }
    }

    private Task WskazCelNaMapieAsync(CelMapy cel)
    {
        var idJs = JsonSerializer.Serialize(cel.Id ?? string.Empty);
        var nazwaJs = JsonSerializer.Serialize(cel.Nazwa);
        var latJs = cel.Lat.ToString("F6", CultureInfo.InvariantCulture);
        var lonJs = cel.Lon.ToString("F6", CultureInfo.InvariantCulture);
        var isStopJs = cel.CzyPrzystanek ? "true" : "false";

        return WywolajJsBezpiecznieAsync(
            $"window.focusTarget({idJs}, {latJs}, {lonJs}, {nazwaJs}, {isStopJs});"
        );
    }

    private async Task WywolajJsBezpiecznieAsync(string skrypt)
    {
        try
        {
            await MapaWebView.EvaluateJavaScriptAsync(skrypt);
        }
        catch
        {
            // Ignoruj przejściowe błędy, jeśli WebView jest w trakcie nawigacji lub zamykania
        }
    }
}