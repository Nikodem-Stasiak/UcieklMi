namespace UcieklMi
{
    public partial class AppShell : Shell
    {
        public AppShell()
        {
            InitializeComponent();
            AktualizujTekstMotywu();

            if (Application.Current is not null)
            {
                Application.Current.RequestedThemeChanged += (_, _) => AktualizujTekstMotywu();
            }
        }

        private void PrzelaczMotyw_Clicked(object? sender, EventArgs e)
        {
            App.PrzelaczMotyw();
            AktualizujTekstMotywu();
        }

        private void AktualizujTekstMotywu()
        {
            var czyCiemny = Application.Current?.RequestedTheme == AppTheme.Dark;
            MotywToolbarItem.Text = czyCiemny ? "☀️ Jasny" : "🌙 Ciemny";
        }
    }
}
