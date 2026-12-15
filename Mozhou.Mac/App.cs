using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Platform.Storage;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;

namespace Mozhou.Mac;

internal sealed class App : Application
{
    [STAThread]
    public static int Main(string[] args) =>
        AppBuilder.Configure<App>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);

    public override void Initialize()
    {
        Name = "墨舟";
        Styles.Add(new FluentTheme());
        Styles.Add(new Style(s=>s.OfType<Button>()) {
            Setters = { new Setter(Button.BackgroundProperty,Brush.Parse("#10807A70")),
                new Setter(Button.BorderBrushProperty,Brush.Parse("#22807A70")),
                new Setter(Button.CornerRadiusProperty,new CornerRadius(6)) }
        });
        Styles.Add(new Style(s=>s.OfType<ListBoxItem>()) {
            Setters = { new Setter(ListBoxItem.CornerRadiusProperty,new CornerRadius(7)) }
        });
        Resources["SystemAccentColor"]=Color.Parse("#39796C");
        Resources["ListViewItemBackgroundSelected"]=Brush.Parse("#293D8878");
        Resources["ListViewItemBackgroundSelectedPointerOver"]=Brush.Parse("#403D8878");
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            if (desktop.Args is ["--verify-bundle"])
            {
                desktop.ShutdownMode=ShutdownMode.OnExplicitShutdown;
                MainWindow.CheckBundle(desktop);
                base.OnFrameworkInitializationCompleted();
                return;
            }
            var main = new MainWindow();
            desktop.MainWindow = main;
            var input = desktop.Args?.FirstOrDefault(s => s.EndsWith(".mozhou", StringComparison.OrdinalIgnoreCase));
            if (TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime lifetime)
                lifetime.Activated += (_, e) =>
                {
                    if (e is not FileActivatedEventArgs activation) return;
                    var path = activation.Files.OfType<IStorageFile>().FirstOrDefault()?.TryGetLocalPath();
                    if (path == null) return;
                    if (!main.IsVisible) input = path;
                    else Dispatcher.UIThread.Post(() => main.ActivateFile(path));
                };
            main.Opened += (_, _) => { if (input != null) main.ActivateFile(input); };
        }
        base.OnFrameworkInitializationCompleted();
    }
}
