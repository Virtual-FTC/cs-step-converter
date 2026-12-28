using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace RobotImporter.UI;

public sealed class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new MainWindow(Arguments.Parse(desktop.Args ?? Array.Empty<string>()));
        base.OnFrameworkInitializationCompleted();
    }
}

/// <summary>
/// RobotImporterUI [robot.step, robot.urdf or game folder] [--picture file.png]
/// With --picture it saves a picture of its window and closes. The build uses that to check that the program works.
/// </summary>
public sealed record Arguments(string? Open, string? Picture)
{
    public static Arguments Parse(string[] args)
    {
        string? open = null, picture = null;
        for (int i = 0; i < args.Length; i++)
            if (args[i] == "--picture" && i + 1 < args.Length) picture = args[++i];
            else open = args[i];
        return new(open, picture);
    }
}

public static class Program
{
    [STAThread]
    public static int Main(string[] args) => Build().StartWithClassicDesktopLifetime(args);

    public static AppBuilder Build() => AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont()
        .With(new Avalonia.Media.FontManagerOptions { DefaultFamilyName = "avares://Avalonia.Fonts.Inter/Assets#Inter" }) // also works where no fonts are installed
        .LogToTrace();
}
