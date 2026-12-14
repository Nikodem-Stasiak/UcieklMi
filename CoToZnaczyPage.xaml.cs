using UcieklMi.ViewModels;

namespace UcieklMi;

public partial class CoToZnaczyPage : ContentPage
{
    public CoToZnaczyPage(MainViewModel vm)
    {
        InitializeComponent();
        BindingContext = vm;
    }
}