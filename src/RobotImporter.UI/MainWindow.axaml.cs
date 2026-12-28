using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace RobotImporter.UI;

public sealed partial class MainWindow : Window
{
    const string Website = "https://robotimporter.vrobotsim.online/configpage.html";
    static readonly (string, string)[] YesNo = { ("", "Not sure"), ("yes", "Yes"), ("no", "No") };

    readonly Arguments arguments;
    CancellationTokenSource? running;
    string? gameFolder, report;

    public MainWindow() : this(new Arguments(null, null)) { }

    public MainWindow(Arguments arguments)
    {
        this.arguments = arguments;
        InitializeComponent();

        // the same questions and choices as Questions.cs in RobotImporter; an empty value means the flag is left out
        Fill(Target, ("website", "On the website"), ("offline", "In the offline BioBuzz game"));
        Fill(FrontAxis, ("", "Not sure"), ("+X", "+X"), ("-X", "-X"), ("+Y", "+Y"), ("-Y", "-Y"), ("+Z", "+Z"), ("-Z", "-Z"));
        Fill(Intake, ("", "Not sure"), ("front", "Front"), ("back", "Back"), ("left", "Left side"), ("right", "Right side"), ("none", "It has no intake"));
        Fill(Kind, ("", "Not sure"), ("flywheel", "Flywheel"), ("catapult", "Catapult"), ("none", "It has no shooter"));
        Fill(WebsiteShoot, ("auto", "Not sure"), ("front", "To the front"), ("back", "To the back"), ("left", "To the left"), ("right", "To the right"));
        Fill(Aim, ("", "Not sure"), ("360", "From a turret that turns all the way round"), ("part", "From a turret that turns part of the way"),
            ("front", "To the front"), ("back", "To the back"), ("left", "To the left"), ("right", "To the right"));
        Fill(Shooters, ("", "Not sure"), ("single", "Pollen only (single shooter)"), ("dual", "Pollen and nectar (dual shooter)"));
        Fill(FlipBar, YesNo);
        Fill(Blocker, YesNo);
        Fill(Wheels, ("", "Not sure"), ("mecanum", "Mecanum wheels"), ("plain", "Plain wheels"));
        foreach (var box in new[] { Target, Kind, Aim }) box.SelectionChanged += (_, _) => ShowQuestions();
        ShowQuestions();

        StepBox.TextChanged += (_, _) => StepChosen();
        SaveBox.TextChanged += (_, _) => StepChosen();
        BrowseStep.Click += async (_, _) =>
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Choose your robot's STEP file",
                FileTypeFilter = new[] { new FilePickerFileType("STEP files") { Patterns = new[] { "*.step", "*.stp", "*.STEP", "*.STP" } }, FilePickerFileTypes.All },
            });
            if (files.FirstOrDefault()?.TryGetLocalPath() is { } path) StepBox.Text = path;
        };
        BrowseSave.Click += async (_, _) => { if (await ChooseFolder("Where should the robot be saved?") is { } path) SaveBox.Text = path; };
        OpenFolder.Click += async (_, _) => { if (await ChooseFolder("Choose a game folder") is { } path) Open(path); };
        Convert.Click += async (_, _) => { if (running != null) running.Cancel(); else await Start(); };

        FromFront.Click += (_, _) => View.Look(180, 8);
        FromSide.Click += (_, _) => View.Look(90, 8);
        FromBack.Click += (_, _) => View.Look(0, 8);
        FromTop.Click += (_, _) => View.Look(180, 90);
        ShowWheels.IsCheckedChanged += (_, _) => { View.ShowWheels = ShowWheels.IsChecked == true; View.Changed(); };
        ShowBoxes.IsCheckedChanged += (_, _) => { View.ShowBoxes = ShowBoxes.IsChecked == true; View.Changed(); };
        ShowPieces.IsCheckedChanged += (_, _) => { View.ShowPieces = ShowPieces.IsChecked == true; View.Changed(); };

        OpenWebsite.Click += async (_, _) => await Launcher.LaunchUriAsync(new Uri(Website));
        ShowFolder.Click += async (_, _) => { if (Directory.Exists(gameFolder)) await Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(gameFolder)); };
        ShowReport.Click += async (_, _) => { if (File.Exists(report)) await Launcher.LaunchFileInfoAsync(new FileInfo(report)); };

        AddHandler(DragDrop.DragOverEvent, (_, e) => e.DragEffects = running == null && Dropped(e) != null ? DragDropEffects.Copy : DragDropEffects.None);
        AddHandler(DragDrop.DropEvent, (_, e) => { if (running == null && Dropped(e) is { } path) Open(path); });
        Closing += (_, _) => running?.Cancel();
        Opened += async (_, _) =>
        {
            if (arguments.Open is { } path) Open(path);
            if (arguments.Picture is { } file) await SavePicture(file);
        };
    }

    static string? Dropped(DragEventArgs e) => e.DataTransfer.TryGetFiles()?.FirstOrDefault()?.TryGetLocalPath();

    async Task<string?> ChooseFolder(string title) =>
        (await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title })).FirstOrDefault()?.TryGetLocalPath();

    // ------------------------------------------------------------------ the questions

    static void Fill(ComboBox box, params (string value, string text)[] choices)
    {
        foreach (var (value, text) in choices) box.Items.Add(new ComboBoxItem { Tag = value, Content = text });
        box.SelectedIndex = 0;
    }

    static string Answer(ComboBox box) => (box.SelectedItem as ComboBoxItem)?.Tag as string ?? "";

    static void Choose(ComboBox box, string? value)
    {
        int i = box.Items.OfType<ComboBoxItem>().ToList().FindIndex(c => (string?)c.Tag == value);
        box.SelectedIndex = Math.Max(0, i);
    }

    void ShowQuestions()
    {
        bool offline = Answer(Target) == "offline", shoots = Answer(Kind) != "none";
        WebsitePanel.IsVisible = !offline && shoots;
        AimPanel.IsVisible = offline && shoots;
        RangePanel.IsVisible = Answer(Aim) == "part";
        OfflinePanel.IsVisible = PartsPanel.IsVisible = offline;
    }

    static string Text(TextBox box) => box.Text?.Trim() ?? "";

    /// <summary>The path in the box. Windows' "Copy as path" puts quotes round it.</summary>
    static string PathIn(TextBox box) => Text(box).Trim('"');

    string filledFrom = "";
    bool filledIn;

    void StepChosen()
    {
        var step = PathIn(StepBox);
        string config = "";
        if (File.Exists(step) && !Directory.Exists(step)) config = Path.Combine(Converter.WorkFolder(step, PathIn(SaveBox)), "robot.config.json");
        SavedPanel.IsVisible = File.Exists(config);
        if (config == filledFrom) return;
        filledFrom = config;
        StartOver.IsChecked = false;
        // keep what was answered before the file was chosen, but not another robot's saved answers
        bool saved = SavedPanel.IsVisible;
        if (saved || filledIn && config != "") FillIn(Converter.SavedAnswers(config));
        if (config != "") filledIn = saved;
    }

    void FillIn(Dictionary<string, string> a)
    {
        string? Get(string flag) => a.GetValueOrDefault(flag);
        NameBox.Text = Get("name");
        if (Get("target") is { } target) Choose(Target, target);
        Choose(FrontAxis, Get("front"));
        Choose(Intake, Get("intake"));
        Choose(Kind, Get("shoot") == "none" ? "none" : Get("shooter-kind"));
        Choose(WebsiteShoot, Get("website-shoot"));
        var turret = Get("turret") ?? "none";
        Choose(Aim, Get("shoot") == "turret" ? turret is "360" or "none" ? "360" : "part" : Get("shoot"));
        if (turret is not ("360" or "none")) Range.Text = turret;
        Choose(Shooters, Get("shooter"));
        Choose(FlipBar, Get("flipbar"));
        Choose(Blocker, Get("blocker"));
        Choose(Wheels, Get("wheels"));
    }

    List<string> Flags(string step)
    {
        var l = new List<string> { step, "--yes" };
        void Add(string flag, string value) { if (value != "") { l.Add("--" + flag); l.Add(value); } }
        bool offline = Answer(Target) == "offline", shoots = Answer(Kind) != "none";
        Add("name", Text(NameBox));
        Add("out", PathIn(SaveBox));
        Add("target", Answer(Target));
        Add("front", Answer(FrontAxis));
        Add("intake", Answer(Intake));
        Add("shooter-kind", Answer(Kind));
        Add("wheels", Answer(Wheels));
        Add("shooter-parts", Text(ShooterParts));
        if (!offline && shoots) Add("website-shoot", Answer(WebsiteShoot));
        if (!offline) return l;
        Add("held", Text(HeldPlaces));
        if (shoots)
        {
            var aim = Answer(Aim);
            if (aim is "360" or "part") { Add("turret", aim == "part" ? Text(Range) : aim); Add("turret-parts", Text(TurretParts)); }
            else if (aim != "") { Add("turret", "none"); Add("shoot", aim); }
            else Add("turret-parts", Text(TurretParts));
            Add("shooter", Answer(Shooters));
        }
        Add("flipbar", Answer(FlipBar));
        if (Answer(FlipBar) != "no") { Add("flipbar-parts", Text(FlipBarParts)); Add("flipbar-degrees", Text(FlipBarDegrees)); }
        Add("blocker", Answer(Blocker));
        if (Answer(Blocker) != "no") { Add("blocker-parts", Text(BlockerParts)); Add("blocker-travel", Text(BlockerTravel)); }
        return l;
    }

    // ------------------------------------------------------------------ converting

    async Task Start()
    {
        var step = PathIn(StepBox);
        if (!File.Exists(step)) { Say("Choose your robot's STEP file first.", step == "" ? "" : "There is no file " + step, bad: true); return; }
        if (Converter.Find() is not { } program)
        {
            Say("The RobotImporter program is missing.", $"It has to be in the same folder as this program: {AppContext.BaseDirectory}", bad: true);
            return;
        }

        var log = new StringBuilder();
        Log.Text = "";
        Checks.ItemsSource = null;
        gameFolder = report = null;
        using var stop = running = new CancellationTokenSource();
        Convert.Content = "Stop";
        ShowResults(true);
        OpenFolder.IsEnabled = false;
        Busy.IsVisible = true;
        Say("Converting…", "");
        try
        {
            var config = Path.Combine(Converter.WorkFolder(step, PathIn(SaveBox)), "robot.config.json");
            if (StartOver.IsChecked == true && File.Exists(config))
                File.Move(config, Path.Combine(Path.GetDirectoryName(config)!, $"robot.config.before-{DateTime.Now:yyyyMMdd-HHmmss}.json"));

            var result = await Converter.Run(program, Flags(step), line => Dispatcher.UIThread.Post(() =>
            {
                log.AppendLine(line);
                Log.Text = log.ToString();
                Log.CaretIndex = Log.Text.Length;
                if (running != null && line.Trim() != "") BannerDetail.Text = line.Trim();
            }), stop.Token);

            Checks.ItemsSource = result.Checks.OrderBy(c => c.Verdict switch { "FAIL" => 0, "WARN" => 1, _ => 2 }).ToList();
            (gameFolder, report) = (result.GameFolder, result.Report);
            if (result.GameFolder == null)
            {
                Say("Your robot couldn't be converted.", result.Error ?? $"RobotImporter stopped with code {result.ExitCode}. The Log tab says how far it got.", bad: true);
                return;
            }
            View.Show(null);
            await ShowRobot(result.GameFolder);
            int failed = result.Checks.Count(c => c.Verdict == "FAIL"), look = result.Checks.Count(c => c.Verdict == "WARN");
            var toCheck = look == 0 ? "" : look == 1 ? "There is 1 thing to look at under Checks." : $"There are {look} things to look at under Checks.";
            if (failed > 0) Say($"Converted, but {(failed == 1 ? "1 check" : failed + " checks")} failed.", "See Checks below. Change your answers and convert it again.", bad: true);
            else Say("Your robot is ready.", (Answer(Target) == "website" ? "Open the website, choose the game folder, and press Import. " : "Open the offline game and choose the game folder. ") + toCheck);
            filledFrom = "";
            StepChosen(); // shows what it found
            if (failed == 0 && Answer(Target) == "website") OpenWebsite.IsVisible = true;
        }
        catch (OperationCanceledException) { Say("Stopped.", ""); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException or System.ComponentModel.Win32Exception)
        {
            Say("Your robot couldn't be converted.", e.Message, bad: true);
        }
        finally
        {
            running = null;
            Convert.Content = "Convert";
            OpenFolder.IsEnabled = true;
            Busy.IsVisible = false;
        }
    }

    void Say(string text, string detail, bool bad = false)
    {
        Banner.IsVisible = true;
        Banner.Background = new SolidColorBrush(Color.Parse(bad ? "#33D9534F" : "#223FA66B"));
        BannerText.Text = text;
        BannerDetail.Text = detail;
        BannerDetail.IsVisible = detail != "" || Busy.IsVisible;
        OpenWebsite.IsVisible = false;
        ShowFolder.IsVisible = gameFolder != null;
        ShowReport.IsVisible = report != null;
    }

    /// <summary>The checks and the log under the robot. There are none when only looking at a game folder.</summary>
    void ShowResults(bool show)
    {
        if (show == Tabs.IsVisible && Right.RowDefinitions[4].Height.Value > 0 == show) return;
        Tabs.IsVisible = show;
        Right.RowDefinitions[3].Height = new GridLength(show ? 5 : 0);
        Right.RowDefinitions[4].Height = new GridLength(show ? 240 : 0);
    }

    // ------------------------------------------------------------------ looking

    /// <summary>A STEP file to convert, or a finished game folder to look at (also one inside the folder given).</summary>
    async void Open(string path)
    {
        if (File.Exists(path) && !path.EndsWith(".urdf", StringComparison.OrdinalIgnoreCase)) { StepBox.Text = path; return; }
        try
        {
            var folder = File.Exists(path) ? Path.GetDirectoryName(path)! : path;
            if (!Robot.IsGameFolder(folder) && Directory.Exists(folder)) folder = Directory.EnumerateDirectories(folder).FirstOrDefault(Robot.IsGameFolder) ?? folder;
            gameFolder = report = null;
            Checks.ItemsSource = null;
            Log.Text = "";
            ShowResults(false);
            await ShowRobot(folder);
            gameFolder = folder;
            Say($"Looking at {Path.GetFileName(folder.TrimEnd('/', '\\'))}", "");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { Say("That folder can't be shown.", e.Message, bad: true); }
    }

    async Task ShowRobot(string folder)
    {
        var robot = await Task.Run(() => Robot.Load(folder));
        View.Show(robot);
        Empty.IsVisible = false;
        ViewTools.IsVisible = true;
        var size = robot.High - robot.Low;
        Caption.Text = $"{robot.Name}\n{size.X / 10:0} × {size.Z / 10:0} × {size.Y / 10:0} cm (wide × long × high)\n{robot.Triangles:N0} triangles";
        MoverPanel.Children.Clear();
        foreach (var m in robot.Movers)
        {
            var value = new TextBlock { Width = 58, VerticalAlignment = VerticalAlignment.Center };
            var slider = new Slider { Minimum = m.Min, Maximum = m.Max, Value = m.Value, Width = 170, VerticalAlignment = VerticalAlignment.Center };
            void Moved() { m.Value = (float)slider.Value; value.Text = $"{m.Value:0}{(m.Unit == "°" ? "" : " ")}{m.Unit}"; View.Changed(); }
            slider.PropertyChanged += (_, e) => { if (e.Property == Slider.ValueProperty) Moved(); };
            Moved();
            MoverPanel.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 0, 18, 0),
                Children = { new TextBlock { Text = "Move " + m.Name, VerticalAlignment = VerticalAlignment.Center }, slider, value },
            });
        }
    }

    async Task SavePicture(string file)
    {
        int code = 1;
        try
        {
            await Task.Delay(1500); // for the robot to load and be drawn smoothly
            if (arguments.Open is { } path && File.Exists(path)) { await Start(); await Task.Delay(1500); }
            using var picture = new RenderTargetBitmap(new PixelSize((int)Bounds.Width, (int)Bounds.Height));
            picture.Render(this);
            picture.Save(file);
            code = arguments.Open == null || View.Robot != null ? 0 : 1;
            if (code != 0) Console.Error.WriteLine($"{BannerText.Text} {BannerDetail.Text}");
        }
        catch (Exception e) { Console.Error.WriteLine(e); }
        ((Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)Application.Current!.ApplicationLifetime!).Shutdown(code);
    }
}
