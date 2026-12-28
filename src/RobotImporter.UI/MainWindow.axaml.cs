using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;

namespace RobotImporter.UI;

public sealed partial class MainWindow : Window
{
    const string Website = "https://robotimporter.vrobotsim.online/configpage.html";
    static readonly (string, string)[] YesNo = { ("", "Not sure"), ("yes", "Yes"), ("no", "No") };

    readonly Arguments arguments;
    CancellationTokenSource? running, previewing;
    Task preview = Task.CompletedTask;
    Robot? cad, converted; // the two things the view can show
    bool Converting => running != null;
    string? gameFolder, report;

    public MainWindow() : this(new Arguments(null, null)) { }

    public MainWindow(Arguments arguments)
    {
        this.arguments = arguments;
        InitializeComponent();

        // the same questions and choices as Questions.cs in RobotImporter; an empty value means the flag is left out
        Fill(FileVersion, ("v2", "v2 (newest, only .vrsbot games)"), ("v1", "v1 (older and newer games)"), ("v0", "v0 (the website)"));
        Choose(FileVersion, "v1");
        foreach (var axis in new[] { "+X", "-X", "+Y", "-Y", "+Z", "-Z" })
        {
            var button = new RadioButton { Content = axis, GroupName = "front", Theme = (ControlTheme)Application.Current!.FindResource(typeof(ToggleButton))! };
            button.Classes.Add("choice");
            button.IsCheckedChanged += (_, _) => { if (button.IsChecked == true && !fillingIn) FrontPicked(); };
            FrontAxis.Children.Add(button);
        }
        Fill(Intake, ("", "Not sure"), ("front", "Front"), ("back", "Back"), ("left", "Left side"), ("right", "Right side"), ("none", "It has no intake"));
        Fill(Kind, ("", "Not sure"), ("flywheel", "Flywheel"), ("catapult", "Catapult"), ("none", "It has no shooter"));
        Fill(WebsiteShoot, ("auto", "Not sure"), ("front", "To the front"), ("back", "To the back"), ("left", "To the left"), ("right", "To the right"));
        Fill(Aim, ("", "Not sure"), ("360", "From a turret that turns all the way round"), ("part", "From a turret that turns part of the way"),
            ("front", "To the front"), ("back", "To the back"), ("left", "To the left"), ("right", "To the right"));
        Fill(Shooters, ("", "Not sure"), ("single", "Pollen only (single shooter)"), ("dual", "Pollen and nectar (dual shooter)"));
        Fill(FlipBar, YesNo);
        Fill(Blocker, YesNo);
        Fill(Wheels, ("", "Not sure"), ("mecanum", "Mecanum wheels"), ("plain", "Plain wheels"));
        foreach (var box in new[] { FileVersion, Kind, Aim }) box.SelectionChanged += (_, _) => ShowQuestions();
        foreach (var box in new[] { Intake, Aim, WebsiteShoot }) box.SelectionChanged += (_, _) => { if (!fillingIn) if (box.SelectedIndex > 0) answered.Add(box); else answered.Remove(box); };
        Range.TextChanging += (_, _) => { if (!fillingIn) answered.Add(Aim); };
        ShowQuestions();

        StepBox.TextChanged += (_, _) => StepChosen();
        SaveBox.TextChanged += (_, _) => StepChosen();
        BrowseStep.Click += async (_, _) =>
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Choose your robot's STEP or URDF file",
                FileTypeFilter = new[] { new FilePickerFileType("STEP and URDF files") { Patterns = new[] { "*.step", "*.stp", "*.urdf", "*.STEP", "*.STP", "*.URDF" } }, FilePickerFileTypes.All },
            });
            if (files.FirstOrDefault()?.TryGetLocalPath() is { } path) Open(path);
        };
        BrowseSave.Click += async (_, _) => { if (await ChooseFolder("Where should the robot's folder be made?") is { } path) SaveBox.Text = File.Exists(PathIn(StepBox)) ? Converter.WorkFolder(PathIn(StepBox), path) : path; };
        OpenFolder.Click += async (_, _) => { if (await ChooseFolder("Choose a game folder") is { } path) Open(path); };
        Convert.Click += async (_, _) => { if (running != null) running.Cancel(); else await Start(); };

        Help.Click += (_, _) => ShowHelp();
        FileHelp.Click += (_, _) => ShowHelp("Getting a file");
        KeyDown += (_, e) => { if (e.Key == Key.F1) ShowHelp(); };

        FromFront.Click += (_, _) => View.Look(180, 8);
        FromSide.Click += (_, _) => View.Look(90, 8);
        FromBack.Click += (_, _) => View.Look(0, 8);
        FromTop.Click += (_, _) => View.Look(180, 90);
        ShowCad.IsCheckedChanged += (_, _) => { if (ShowCad.IsChecked == true && cad != null && View.Robot != cad) Display(cad); };
        ShowConverted.IsCheckedChanged += (_, _) => { if (ShowConverted.IsChecked == true && converted != null && View.Robot != converted) Display(converted); };
        ShowWheels.IsCheckedChanged += (_, _) => { View.ShowWheels = ShowWheels.IsChecked == true; View.Changed(); };
        ShowBoxes.IsCheckedChanged += (_, _) => { View.ShowBoxes = ShowBoxes.IsChecked == true; View.Changed(); };
        ShowPieces.IsCheckedChanged += (_, _) => { View.ShowPieces = ShowPieces.IsChecked == true; View.Changed(); };

        OpenWebsite.Click += async (_, _) => await Launcher.LaunchUriAsync(new Uri(Website));
        ShowFolder.Click += async (_, _) => { if (Directory.Exists(gameFolder)) await Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(gameFolder)); };
        ShowReport.Click += async (_, _) => { if (File.Exists(report)) await Launcher.LaunchFileInfoAsync(new FileInfo(report)); };

        AddHandler(DragDrop.DragOverEvent, (_, e) => e.DragEffects = running == null && Dropped(e) != null ? DragDropEffects.Copy : DragDropEffects.None);
        AddHandler(DragDrop.DropEvent, (_, e) => { if (running == null && Dropped(e) is { } path) Open(path); });
        Closing += (_, _) => { running?.Cancel(); previewing?.Cancel(); };
        Opened += async (_, _) =>
        {
            if (arguments.Open is { } path) Open(path);
            if (arguments.Picture is { } file) await SavePicture(file);
        };
    }

    HelpWindow? help;

    /// <summary>Beside this window, so it can be read while answering the questions.</summary>
    void ShowHelp(string? topic = null)
    {
        if (help == null)
        {
            help = new HelpWindow();
            help.Closed += (_, _) => help = null;
            help.Show(this);
        }
        if (topic != null) help.Show(topic);
        help.Activate();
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

    // ---- the front: one button for each CAD axis. The one worked out from the CAD is pressed when the file has been read

    /// <summary>The axis whose button is pressed, or nothing before a CAD file has been read.</summary>
    string Front => FrontAxis.Children.OfType<RadioButton>().FirstOrDefault(b => b.IsChecked == true)?.Content as string ?? "";

    void ChooseFront(string? axis)
    {
        bool before = fillingIn;
        fillingIn = true;
        foreach (var b in FrontAxis.Children.OfType<RadioButton>()) b.IsChecked = (string?)b.Content == axis;
        fillingIn = before;
    }

    readonly HashSet<ComboBox> answered = new(); // the sides somebody chose, not filled in from last time

    void FrontPicked()
    {
        // the sides filled in from last time were for the other front, so they're worked out again
        foreach (var box in new[] { Intake, Aim, WebsiteShoot })
            if (!answered.Contains(box) && Answer(box) is "front" or "back" or "left" or "right" or "part") box.SelectedIndex = 0; // a turret's range is measured from the front too
        ShowFrontHint();
        TurnCad(); // while the file is still being read, that turns it when it's done
    }

    /// <summary>Turns the CAD file in the view to the front that was chosen.</summary>
    void TurnCad()
    {
        if (cad == null || cadStep != PathIn(StepBox) || Front == cad.FrontAxis) return;
        cad.TurnFront(Front);
        converted = null; // it was made with another front
        Display(cad);
        ShowCadBanner();
    }

    void ShowCadBanner() => Say("This is your CAD file.", "Check that the arrow points to the robot's front. Then answer the questions and press Convert.");

    /// <summary>For a CAD file that was just read, or null for none.</summary>
    void ShowFront(Robot? robot)
    {
        // the front can't be up or down
        foreach (var b in FrontAxis.Children.OfType<RadioButton>()) b.IsEnabled = robot == null || ((string)b.Content!)[^1] != robot.UpAxis[^1];
        if (robot != null) ChooseFront(robot.FrontAxis);
        ShowFrontHint(robot);
    }

    void ShowFrontHint(Robot? robot = null)
    {
        robot ??= cad;
        FrontHint.Text = robot == null ? Front == "" ? "Worked out when the CAD file is read." : "You chose this."
            : Front == robot.FoundFront ? "Worked out from your CAD file. See the arrow."
            : $"You chose this. Your CAD file looks like {robot.FoundFront}.";
    }

    void ShowQuestions()
    {
        bool newest = Answer(FileVersion) != "v0", shoots = Answer(Kind) != "none";
        WebsitePanel.IsVisible = !newest && shoots;
        AimPanel.IsVisible = newest && shoots;
        RangePanel.IsVisible = Answer(Aim) == "part";
        OfflinePanel.IsVisible = PartsPanel.IsVisible = newest;
    }

    static string Text(TextBox box) => box.Text?.Trim() ?? "";

    /// <summary>The path in the box. Windows' "Copy as path" puts quotes round it.</summary>
    static string PathIn(TextBox box) => Text(box).Trim('"');

    string filledFrom = "", chosen = "", suggested = "";
    bool filledIn, fillingIn;

    void StepChosen()
    {
        var step = PathIn(StepBox);
        bool newRobot = File.Exists(step) && step != chosen;
        if (newRobot)
        {
            if (chosen != "") { ChooseFront(null); answered.Clear(); } // those were the last robot's
            chosen = step;
            // its own folder next to it, or where the last robot's folder was put
            var elsewhere = PathIn(SaveBox) is var now && now != "" && now != suggested ? File.Exists(now) ? null : now.EndsWith(" import") ? Path.GetDirectoryName(now) : now : null;
            var folder = Converter.WorkFolder(step, elsewhere);
            if (elsewhere == null) suggested = folder;
            SaveBox.Text = folder; // comes back here, for the saved answers
            SaveBox.CaretIndex = folder.Length; // the end of the path says the most
        }
        AllowQuestions();
        ToolTip.SetTip(SaveBox, SaveBox.Text);
        string config = "";
        if (File.Exists(step)) config = Path.Combine(RobotFolder(step), "robot.config.json");
        ReadSaved(config);
        if (newRobot) StartPreview();
    }

    /// <summary>The questions and Convert are greyed out until there is a CAD file.</summary>
    void AllowQuestions()
    {
        QuestionsPanel.IsEnabled = File.Exists(PathIn(StepBox));
        Convert.IsEnabled = QuestionsPanel.IsEnabled || Converting; // it's the Stop button then
    }

    /// <summary>Where everything about this robot goes: what the "Save in" box says.</summary>
    string RobotFolder(string step) => PathIn(SaveBox) is { Length: > 0 } folder ? folder : Converter.WorkFolder(step);

    void ReadSaved(string config)
    {
        SavedPanel.IsVisible = File.Exists(config);
        if (config == filledFrom) return;
        filledFrom = config;
        StartOver.IsChecked = false;
        // keep what was answered before the file was chosen, but not another robot's saved answers
        bool saved = SavedPanel.IsVisible;
        fillingIn = true;
        if (saved || filledIn && config != "") FillIn(Converter.SavedAnswers(config));
        fillingIn = false;
        if (cad != null && cadStep == PathIn(StepBox) && !Converting)
        {
            if (Front == "") ChooseFront(cad.FrontAxis);
            else TurnCad();
        }
        ShowFrontHint();
        if (config != "") filledIn = saved;
    }

    void FillIn(Dictionary<string, string> a)
    {
        string? Get(string flag) => a.GetValueOrDefault(flag);
        NameBox.Text = Get("name");
        Choose(FileVersion, Get("file-version") ?? "v1");
        ChooseFront(Get("front"));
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
        bool newest = Answer(FileVersion) != "v0", shoots = Answer(Kind) != "none";
        Add("name", Text(NameBox));
        Add("work", RobotFolder(step));
        Add("file-version", Answer(FileVersion));
        Add("front", Front);
        Add("intake", Answer(Intake));
        Add("shooter-kind", Answer(Kind));
        Add("wheels", Answer(Wheels));
        Add("shooter-parts", Text(ShooterParts));
        if (!newest && shoots) Add("website-shoot", Answer(WebsiteShoot));
        if (!newest) return l;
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

    /// <summary>Reads the CAD file and shows it. Converting reuses what this has read.</summary>
    async void StartPreview()
    {
        var step = PathIn(StepBox);
        if (!File.Exists(step) || Converter.Find() is not { } program) return;
        previewing?.Cancel();
        var stop = previewing = new CancellationTokenSource();
        try
        {
            await preview; // the one before it is stopping
            await Task.Delay(300, stop.Token); // the last of a few quick changes
            await (preview = ShowCadFile(program, step, stop.Token));
        }
        catch (OperationCanceledException) { }
        finally { if (previewing == stop) previewing = null; stop.Dispose(); }
    }

    async Task ShowCadFile(string program, string step, CancellationToken stop)
    {
        bool another = cad == null || cadStep != step;
        if (another) { cad = converted = null; View.Show(null); ViewTools.IsVisible = false; MoverPanel.Children.Clear(); Caption.Text = ""; Empty.IsVisible = true; gameFolder = report = null; ShowResults(false); ShowFront(null); }
        Empty.Text = "Reading your CAD file\u2026";
        if (!Converting) { Busy.IsVisible = true; Say("Reading your CAD file\u2026", ""); }
        try
        {
            var result = await Converter.Run(program, new[] { "preview", step, "--work", RobotFolder(step) }, line => Dispatcher.UIThread.Post(() => { if (!stop.IsCancellationRequested && !Converting && Busy.IsVisible && line.Trim() != "") { BannerDetail.IsVisible = true; BannerDetail.Text = line.Trim(); } }), stop);
            if (result.Preview == null) throw new InvalidDataException(result.Error ?? $"RobotImporter stopped with code {result.ExitCode}.");
            var robot = await Task.Run(() => Robot.LoadPreview(result.Preview), stop);
            robot.Name = Path.GetFileName(step);
            stop.ThrowIfCancellationRequested();
            if (Front != "") robot.TurnFront(Front); // chosen before or while it was read
            (cad, cadStep) = (robot, step);
            converted = null; // it was made with other answers
            ShowFront(cad);
            Display(cad, sameRobot: !another);
            if (Converting) return;
            Busy.IsVisible = false;
            ShowCadBanner();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or JsonException or KeyNotFoundException or System.ComponentModel.Win32Exception)
        {
            Empty.Text = "Your robot will show up here";
            if (Converting) return; // converting says what is wrong
            Busy.IsVisible = false;
            Say("This file can't be shown.", e.Message, bad: true);
        }
    }
    string cadStep = "";

    async Task Start()
    {
        var step = PathIn(StepBox);
        if (!File.Exists(step)) { Say("Choose your robot's STEP or URDF file first.", step == "" ? "" : "There is no file " + step, bad: true); return; }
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
        OpenFolder.IsEnabled = FrontAxis.IsEnabled = false;
        Busy.IsVisible = true;
        Say("Converting…", "");
        try
        {
            // let the preview finish: it reads the same shapes, so they don't have to be read twice
            using (stop.Token.Register(() => previewing?.Cancel()))
                try { await preview; } catch (OperationCanceledException) { }
            stop.Token.ThrowIfCancellationRequested();
            var config = Path.Combine(RobotFolder(step), "robot.config.json");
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
            converted = await Task.Run(() => Robot.Load(result.GameFolder));
            Display(converted);
            View.Fit();
            int failed = result.Checks.Count(c => c.Verdict == "FAIL"), look = result.Checks.Count(c => c.Verdict == "WARN");
            var toCheck = look == 0 ? "" : look == 1 ? "There is 1 thing to look at under Checks." : $"There are {look} things to look at under Checks.";
            if (failed > 0) Say($"Converted, but {(failed == 1 ? "1 check" : failed + " checks")} failed.", "See Checks below. Change your answers and convert it again.", bad: true);
            else Say("Your robot is ready.", (Answer(FileVersion) == "v0" ? "Open the website, choose the game folder, and press Import. " : Answer(FileVersion) == "v2" ? "Open it in a game that knows .vrsbot files, or choose v1 for older games. " : "Open the offline game and choose the game folder. ") + toCheck);
            filledFrom = "";
            StepChosen(); // shows what it found
            if (failed == 0 && Answer(FileVersion) == "v0") OpenWebsite.IsVisible = true;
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
            OpenFolder.IsEnabled = FrontAxis.IsEnabled = true;
            Busy.IsVisible = false;
            AllowQuestions();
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

    /// <summary>A STEP file or URDF to convert (also a folder with one URDF, as exported), or a finished game folder to look at (also one inside the folder given).</summary>
    async void Open(string path)
    {
        if (File.Exists(path) && !Robot.IsGameFile(path)) { StepBox.Text = path; return; }
        try
        {
            if (Directory.Exists(path) && !Robot.IsGameFolder(path) && Directory.GetFiles(path, "*.urdf") is [var urdf]) { StepBox.Text = urdf; return; }
            var folder = File.Exists(path) ? Path.GetDirectoryName(path)! : path;
            if (!Robot.IsGameFolder(folder) && Directory.Exists(folder)) folder = Directory.EnumerateDirectories(folder).FirstOrDefault(Robot.IsGameFolder) ?? folder;
            gameFolder = report = null;
            Checks.ItemsSource = null;
            Log.Text = "";
            ShowResults(false);
            previewing?.Cancel();
            var robot = await Task.Run(() => Robot.Load(folder));
            cad = null;
            Display(converted = robot, sameRobot: false);
            gameFolder = folder;
            Busy.IsVisible = false;
            Say($"Looking at {Path.GetFileName(folder.TrimEnd('/', '\\'))}", "");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { Say("That folder can't be shown.", e.Message, bad: true); }
    }

    void Display(Robot robot, bool sameRobot = true)
    {
        View.Show(robot, sameRobot);
        Stages.IsVisible = cad != null && converted != null;
        ShowCad.IsChecked = robot == cad;
        ShowConverted.IsChecked = robot == converted;
        ShowWheels.IsVisible = ShowBoxes.IsVisible = ShowPieces.IsVisible = !robot.IsPreview;
        Empty.IsVisible = false;
        ViewTools.IsVisible = true;
        var size = robot.High - robot.Low;
        Caption.Text = $"{robot.Name}\n{size.X / 10:0} × {size.Z / 10:0} × {size.Y / 10:0} cm (wide × long × high)\n{(robot.IsPreview ? $"{robot.Solids:N0} parts, " : "")}{robot.Triangles:N0} triangles{(robot.IsPreview ? "" : "\nFile version: " + robot.FileVersion)}";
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
            await preview;
            if (file.EndsWith(".cad.png")) await Task.Delay(1500); // only the CAD file
            else if (arguments.Open is { } path && File.Exists(path)) { await Start(); await Task.Delay(1500); }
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
