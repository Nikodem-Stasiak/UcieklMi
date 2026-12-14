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
            builder.Services.AddTransient<MainPage>();
            builder.Services.AddSingleton<MainViewModel>();
            builder.Services.AddTransient<CoToZnaczyPage>();
            return builder.Build();
        }
    }
}
