using Microsoft.Extensions.DependencyInjection;

namespace UcieklMi
{
    public partial class App : Application
    {
        private const string KluczMotywu = "wybrany_motyw";

        public App()
        {
            InitializeComponent();
            ZaladujZapisanyMotyw();
        }

        private void ZaladujZapisanyMotyw()
        {
            var zapisany = Preferences.Default.Get(KluczMotywu, nameof(AppTheme.Unspecified));
            UserAppTheme = zapisany switch
            {
                nameof(AppTheme.Dark) => AppTheme.Dark,
                nameof(AppTheme.Light) => AppTheme.Light,
                _ => AppTheme.Unspecified
            };
        }

        public static void PrzelaczMotyw()
        {
            if (Current is null) return;

            var czyCiemny = Current.RequestedTheme == AppTheme.Dark;
            var nowyMotyw = czyCiemny ? AppTheme.Light : AppTheme.Dark;

            Current.UserAppTheme = nowyMotyw;
            Preferences.Default.Set(KluczMotywu, nowyMotyw.ToString());
        }

        protected override Window CreateWindow(IActivationState? activationState)
        {
            return new Window(new AppShell());
        }
    }
}