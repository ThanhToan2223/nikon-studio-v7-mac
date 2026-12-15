using System;
using System.Threading.Tasks;
using AIPhotoManagerPro.Services;
using Avalonia;

namespace AIPhotoManagerPro
{
    internal sealed class Program
    {
        public static string[] LaunchArgs { get; private set; } = Array.Empty<string>();

        [STAThread]
        public static void Main(string[] args)
        {
            LaunchArgs = args ?? Array.Empty<string>();

            // Wire SkiaSharp watermark renderer & Avalonia bitmap factory before anything runs
            AvaloniaImageHelper.RegisterCrossPlatformRenderers();

            // Headless background host mode for persistent Client Selection Links
            if (LaunchArgs.Length >= 2 && string.Equals(LaunchArgs[0], "--serve-link", StringComparison.OrdinalIgnoreCase))
            {
                ClientLinkHostRunner.RunHeadlessAsync(LaunchArgs[1]).GetAwaiter().GetResult();
                return;
            }

            BuildAvaloniaApp().StartWithClassicDesktopLifetime(LaunchArgs);
        }

        public static AppBuilder BuildAvaloniaApp()
            => AppBuilder.Configure<App>()
                .UsePlatformDetect()
                .WithInterFont()
                .LogToTrace();
    }
}
