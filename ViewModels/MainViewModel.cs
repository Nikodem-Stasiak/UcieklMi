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

    public MainViewModel(KomunikacjaSerwis serwis)
    {
        _serwis = serwis;
    }

    private bool MoznaPobrac() => !IsBusy;

    [RelayCommand(CanExecute = nameof(MoznaPobrac))]
    private async Task OdswiezAsync()
    {
        IsBusy = true;

        var lista = await _serwis.PobierzWszystkieAsync();

        Pojazdy.Clear();
        foreach (var pojazd in lista)
            Pojazdy.Add(pojazd);

        IsBusy = false;
    }
}