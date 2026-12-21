using Microsoft.Extensions.DependencyInjection;

namespace UcieklMi
{
    public partial class App : Application
    {
        public App()
        {
            InitializeComponent();
            UserAppTheme = AppTheme.Light;
        }

        public static void PrzelaczMotyw()
        {
            if (Current is null) return;

            var czyCiemny = Current.RequestedTheme == AppTheme.Dark;
            Current.UserAppTheme = czyCiemny ? AppTheme.Light : AppTheme.Dark;
        }

        protected override Window CreateWindow(IActivationState? activationState)
        {
            return new Window(new AppShell());
        }
    }
}