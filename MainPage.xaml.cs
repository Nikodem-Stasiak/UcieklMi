using UcieklMi.ViewModels;

namespace UcieklMi;

public partial class MainPage : ContentPage
{
    private readonly MainViewModel _vm;

    public MainPage(MainViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        BindingContext = _vm;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();

        if (_vm.Pojazdy.Count == 0 && _vm.OdswiezCommand.CanExecute(null))
        {
            _vm.OdswiezCommand.Execute(null);
        }
    }
}