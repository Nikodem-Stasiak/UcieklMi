# UcieklMi

Aplikacja .NET MAUI (Windows) pokazująca na żywo pozycje tramwajów i autobusów w Krakowie oraz najbliższe odjazdy z przystanków na podstawie danych **GTFS-RT ZTP Kraków**. W razie braku połączenia lub awarii API automatycznie przełącza się na rozkład planowy (GTFS z lokalnego cache lub zapasowy).

## Funkcje

* **Pojazdy (lista LIVE i odjazdy)**:
  * Pobieranie aktualnych pozycji GPS tramwajów i autobusów z `VehiclePositions_T.pb` i `VehiclePositions_A.pb`.
  * Wyszukiwanie przystanku po nazwie oraz filtrowanie odjazdów od wybranej godziny (`TripUpdates` LIVE lub statyczny `stop_times.txt` z cache ZIP).
  * Kliknięcie pozycji na liście przenosi na zakładkę **Mapa** i centruje widok na wybranym pojeździe lub przystanku.
* **Mapa LIVE (OpenStreetMap + Leaflet)**:
  * Interaktywna mapa oparta o lokalne zasoby **Leaflet.js 1.9.4** (bez zewnętrznego CDN) i kafelki OpenStreetMap.
  * Auto-odświeżanie pozycji co **10 sekund** (z możliwością wyłączenia i ręcznego odświeżenia) oraz płynna aktualizacja markerów i rotacji kierunku jazdy (`Bearing`) przez CSS bez przebudowywania ikon.
  * Natychmiastowe filtrowanie w pamięci: **Wszystkie / Tramwaje / Autobusy** oraz filtr po numerze linii (obsługuje też wiele linii naraz, np. `52, 130`).
  * **Klikalne przystanki**: pojawiają się po przybliżeniu mapy (zoom `≥ 15`) dla widocznego obszaru; popup pokazuje kursujące linie i najbliższe odjazdy LIVE. Kliknięcie kursu przeskakuje bezpośrednio do danego pojazdu na mapie.
* **Co to znaczy**:
  * Ocena natężenia ruchu w mieście na podstawie liczby aktywnych pojazdów wraz z podpowiedzią dla pasażera.
* **Motyw jasny i ciemny**:
  * Automatyczne dopasowanie do motywu systemu oraz przycisk przełączania `🌙 Ciemny / ☀️ Jasny` w pasku `Shell` z zapamiętywaniem wyboru w `Preferences`.
  * Dedykowany ciemny styl mapy (kafelki OSM, kontrolki, popupy i przystanki).
* **Niezawodność i tryb offline**:
  * Własny parser **GTFS-RT 2.0 (Protobuf)** odporny na padding i uszkodzone końcówki plików ZTP.
  * Ponawianie żądań, obsługa błędów HTTP/sieci, 5-minutowy cache ostatnich feedów LIVE oraz 12-godzinny cache statycznych paczek `GTFS_KRK_T.zip` / `GTFS_KRK_A.zip`.

## Zakładki aplikacji

`Pojazdy` → `Mapa` → `Co to znaczy`

## Technologie

* C# / **.NET 10 (.NET MAUI)** – cel: Windows (`net10.0-windows10.0.19041.0`)
* **CommunityToolkit.Mvvm**
* **OpenStreetMap + Leaflet.js** (lokalnie w `Resources/Raw/`) w kontrolce `WebView`
* **API GTFS / GTFS-RT ZTP Kraków** (Protobuf + ZIP/CSV)

## Autorzy

* Nikodem Stasiak (`[NS]`)
* Mateusz Sosiński (`[MS]`)
* Mateusz Ratyński (`[MR]`)
