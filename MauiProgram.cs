using Microsoft.Extensions.Logging;
using UcieklMi.Services;
using UcieklMi.ViewModels;

namespace UcieklMi
{
    public static class MauiProgram
    {
        public static MauiApp CreateMauiApp()
        {
            var builder = MauiApp.CreateBuilder();
            builder
                .UseMauiApp<App>()
                .ConfigureFonts(fonts =>
                {
                    fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
                    fonts.AddFont("OpenSans-Semibold.ttf", "OpenSansSemibold");
                });

#if DEBUG
    		builder.Logging.AddDebug();
#endif
            builder.Services.AddSingleton<KomunikacjaSerwis>();
            builder.Services.AddSingleton<MainViewModel>();
            builder.Services.AddSingleton<MapaViewModel>();
            builder.Services.AddTransient<MainPage>();
            builder.Services.AddTransient<CoToZnaczyPage>();
            builder.Services.AddTransient<MapaPage>();
            return builder.Build();
        }
    }
}
