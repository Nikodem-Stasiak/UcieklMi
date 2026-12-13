using System.Net.Http.Json;
using UcieklMi.Models;

namespace UcieklMi.Services;

public class KomunikacjaSerwis
{
    private const string TramwajeUrl =
        "https://www.ttss.krakow.pl/internetservice/geoserviceDispatcher/services/vehicleinfo/vehicles?positionType=corrected";

    private const string AutobusyUrl =
        "https://ttss.mpk.krakow.pl/internetservice/geoserviceDispatcher/services/vehicleinfo/vehicles?positionType=corrected";

    private readonly HttpClient _http = new()
    {
        Timeout = TimeSpan.FromSeconds(10)
    };

    public async Task<List<PojazdDto>> PobierzWszystkieAsync()
    {
        var tramwajeTask = PobierzZAdresuAsync(TramwajeUrl, "Tramwaj");
        var autobusyTask = PobierzZAdresuAsync(AutobusyUrl, "Autobus");

        await Task.WhenAll(tramwajeTask, autobusyTask);

        return [.. tramwajeTask.Result, .. autobusyTask.Result];
    }

    private async Task<List<PojazdDto>> PobierzZAdresuAsync(string url, string typ)
    {
        var odpowiedz = await _http.GetFromJsonAsync<PojazdyOdpowiedz>(url);

        if (odpowiedz?.Pojazdy is null)
            return [];

        return odpowiedz.Pojazdy
            .Where(p => p.CzyUsuniety != true
                     && !string.IsNullOrWhiteSpace(p.LiniaIKierunek)
                     && p.SzerokoscRaw.HasValue
                     && p.DlugoscRaw.HasValue)
            .Select(p => p with { TypPojazdu = typ })
            .ToList();
    }
}