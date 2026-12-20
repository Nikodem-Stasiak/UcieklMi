using Microsoft.Maui.Platform;
using System.Globalization;
using UcieklMi.Models;

namespace UcieklMi;

public partial class MapaPage : ContentPage
{
    private readonly double _lat;
    private readonly double _lon;

    public MapaPage(PojazdDto pojazd)
    {
        InitializeComponent();

        _lat = pojazd.SzerokoscGps ?? 50.0614;
        _lon = pojazd.DlugoscGps ?? 19.9366;

        NazwaLabel.Text = pojazd.LiniaIKierunek ?? "Pojazd";
        OpisLabel.Text = $"{pojazd.TypPojazdu} · {pojazd.WspolrzedneTekst}";

        // OpenStreetMap z pinezką (kropka jako separator dziesiętny dzięki InvariantCulture)
        string Fmt(double v) => v.ToString("F6", CultureInfo.InvariantCulture);

        var minLon = Fmt(_lon - 0.008);
        var minLat = Fmt(_lat - 0.005);
        var maxLon = Fmt(_lon + 0.008);
        var maxLat = Fmt(_lat + 0.005);
        var latStr = Fmt(_lat);
        var lonStr = Fmt(_lon);

        MapaWebView.Source =
            $"https://www.openstreetmap.org/export/embed.html?bbox={minLon},{minLat},{maxLon},{maxLat}&layer=mapnik&marker={latStr},{lonStr}";
    }

    private async void OtworzWGoogleMaps_Clicked(object? sender, EventArgs e)
    {
        var latStr = _lat.ToString(CultureInfo.InvariantCulture);
        var lonStr = _lon.ToString(CultureInfo.InvariantCulture);
        await Launcher.Default.OpenAsync($"https://www.google.com/maps/search/?api=1&query={latStr},{lonStr}");
    }
}