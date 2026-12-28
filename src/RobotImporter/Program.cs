using System.Text;

namespace RobotImporter;

public static class Program
{
    const string Usage = """
        RobotImporter: turns a robot's STEP file into a game folder for the Virtual Robot Simulator
        (https://robotimporter.vrobotsim.online/configpage.html → "Choose the folder it made").

        Usage:
          RobotImporter <robot.step>                Do everything: read, find wheels/motors/joints, write the config, build, test.
          RobotImporter init  <robot.step>          Read the STEP file and write robot.config.json (no game folder yet).
          RobotImporter build <robot.config.json>   Build and test the game folder from an edited config.
          RobotImporter check <game folder>         Run the website's folder checks on a game folder.
          RobotImporter holdpath <game folder>      Make held pieces sit inside the robot, for a folder from any importer.
          RobotImporter inspect <robot.step>        Show the STEP file's parts and assemblies (no FreeCAD needed).
          RobotImporter selftest                    Build and test a made-up mecanum robot (no FreeCAD needed).

        Options:
          --name "Robot Name"     name shown in the game (default: the STEP file's top assembly)
          --out <folder>          where to put the work folder (default: next to the STEP file)
          --freecad <path>        FreeCADCmd(.exe) to use (default: searched for; or set FREECAD_CMD)

        Answers (it asks these questions before it starts, unless one of them or --yes is given):
          --target website|offline  where you'll play it. website: one shooter that shoots one way, and no turning turret,
                                  because the website's game can't do more yet. offline: everything (the default for flags)
          --website-shoot <side>  front, back, left or right: which way it shoots on the website
          --shooter single|dual   one shooter for pollen only, or a second one for nectar (default single)
          --flipbar yes|no        a flip-down bar for knocking pollen off the flower (offline game: N key or Back/View button)
          --flipbar-parts "a;b"   the arms that swing down, by name, with ; between them
          --flipbar-degrees <deg> how far it swings down
          --blocker yes|no        a blocker device that slides up (offline game: B key or right trigger; default no)
          --blocker-parts "a;b"   the parts that slide up, by name, with ; between them
          --blocker-travel <in>   how far it slides up, in inches
          --front <axis>          the CAD axis the robot's front points along: +X -X +Y -Y +Z -Z
          --intake <side>         front, back, left, right or none (--pickup is the same)
          --shooter-kind <kind>   flywheel, catapult or none (default flywheel)
          --turret <range>        none, 360, degrees in all such as 180, or from..to such as -90..45 (0 = front, + = left)
          --shoot <side>          front, back, left, right, turret or none: which way a fixed shooter points
          --held "f,l,up;..."     where held pieces sit in the offline game, in mm: forward and left of the robot's middle, and up from
                                  the floor. The first one is shot first. auto: work it out (default). report.md lists the places
          --wheels mecanum|plain  the drive wheels
          --turret-aim <how>      auto: the turret turns and aims in the game (default). front: it shoots one fixed way.
                                  game: the older way, for a game that aims turrets by itself
          --turret-parts "a;b"    the parts or assemblies that turn with the turret, by name, with ; between them
          --turret-faces <side>   front, back, left or right: the way the turret faces in the CAD, if I can't tell
          --shooter-parts "a;b"   the shooter's parts, when their names don't say so
          --yes                   ask nothing: use the saved answers or the guesses
          --ask                   ask even when the answers are piped in from a file or program

        Needs FreeCAD 0.21 or newer to read STEP geometry: https://www.freecad.org/downloads.php
        """;

    public static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        try { return Run(args); }
        catch (Exception e) when (e is FileNotFoundException or InvalidDataException or FormatException or InvalidOperationException or IOException)
        {
            Console.Error.WriteLine("ERROR: " + e.Message);
            return 1;
        }
    }

    static int Run(string[] args)
    {
        var opts = new Dictionary<string, string>();
        var pos = new List<string>();
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] is "--yes" or "--ask") opts[args[i][2..]] = "";
            else if (args[i].StartsWith("--") && i + 1 < args.Length) opts[args[i][2..]] = args[++i];
            else if (args[i] is "-h" or "--help" or "/?") { Console.WriteLine(Usage); return 0; }
            else pos.Add(args[i]);
        }
        if (pos.Count == 0) { Console.WriteLine(Usage); return 0; }
        string cmd = pos[0].ToLowerInvariant();
        if (cmd is "init" or "build" or "check" or "inspect" or "holdpath" or "run") { if (pos.Count < 2) { Console.WriteLine(Usage); return 1; } }
        else if (cmd == "selftest") return SelfTest.Run();
        else { pos.Insert(0, "run"); cmd = "run"; }

        Questions.CheckFlags(opts);
        string target = pos[1];
        switch (cmd)
        {
            case "inspect":
            {
                var s = StepFile.Read(target);
                Console.WriteLine($"{Path.GetFileName(target)}: {s.Schema}, made by {(s.OriginatingSystem == "" ? "unknown" : s.OriginatingSystem)}, units {s.LengthUnit}");
                Console.WriteLine($"{s.EntityCount:N0} entities, {s.SolidCount} solids, {s.ProductNames.Count} parts/assemblies");
                Console.WriteLine(s.TreeText());
                return 0;
            }
            case "check":
            {
                var r = GameFolder.Check(target);
                PrintCheck(r);
                return r.Ok ? 0 : 2;
            }
            case "holdpath":
            {
                Console.WriteLine(HoldPath.AddTo(target));
                var r = GameFolder.Check(target);
                PrintCheck(r);
                return r.Ok ? 0 : 2;
            }
            case "init":
            {
                var (cfg, path) = Init(target, opts, overwrite: true);
                PickParts(cfg, path, FreeCad.Extract(cfg.StepFile, Path.Combine(Path.GetDirectoryName(path)!, "extracted"), cfg, _ => { }), opts);
                Console.WriteLine($"Wrote {path}. Look it over, then run: RobotImporter build \"{path}\"");
                return 0;
            }
            case "build":
                if (Questions.AnyFlag(opts)) UpdateSaved(target, opts);
                return Build(target, opts);
            default: // run
            {
                var work = WorkFolder(target, opts);
                var cfgPath = Path.Combine(work, "robot.config.json");
                if (File.Exists(cfgPath))
                {
                    Console.WriteLine($"Using the existing {cfgPath} (delete it to start over).");
                    if (Questions.Interactive(opts)) Questions.Ask(opts, Console.In, Questions.Saved(Json.Load<RobotConfig>(cfgPath)), saved: true);
                    if (Questions.AnyFlag(opts)) UpdateSaved(cfgPath, opts);
                }
                else Init(target, opts, overwrite: false);
                return Build(cfgPath, opts);
            }
        }
    }

    static string WorkFolder(string step, Dictionary<string, string> opts)
    {
        var root = opts.TryGetValue("out", out var o) ? o : Path.GetDirectoryName(Path.GetFullPath(step))!;
        var dir = Path.Combine(root, Path.GetFileNameWithoutExtension(step) + " import");
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>Puts new answers in a saved config. Another front means finding the wheels and joints again, so the old config is kept beside the new one.</summary>
    static void UpdateSaved(string cfgPath, Dictionary<string, string> opts)
    {
        var cfg = Json.Load<RobotConfig>(cfgPath);
        cfg = Questions.Apply(cfg, opts, front =>
        {
            var work = Path.GetDirectoryName(Path.GetFullPath(cfgPath))!;
            var keep = Path.Combine(work, $"robot.config.before-{DateTime.Now:yyyyMMdd-HHmmss}.json");
            File.Copy(cfgPath, keep, true);
            Console.WriteLine($"The front changed, so I'm finding the wheels and joints again. Your old settings are in {keep}.");
            if (opts.TryGetValue("freecad", out var fc)) cfg.FreecadPath = fc;
            var cad = FreeCad.Extract(cfg.StepFile, Path.Combine(work, "extracted"), cfg, Console.WriteLine);
            var fresh = new Analyzer(cad, Console.WriteLine).MakeConfig(cfg.StepFile, cfg.RobotName, cfg.OutputFolder, front);
            fresh.FreecadPath = cfg.FreecadPath;
            var (was, now) = (cfg.Mechanisms, fresh.Mechanisms); // the answers that don't depend on the front
            (now.Shooters, now.ShooterKind, now.FlipBar, now.FlipBarGroups, now.FlipBarPivotMm, now.FlipBarSide, now.FlipBarDegrees, now.Blocker, now.BlockerGroups, now.BlockerTravelMm, now.Distance, now.Holds, now.NectarHolds, now.HeldMm, now.TurretAim) =
                (was.Shooters, was.ShooterKind, was.FlipBar, was.FlipBarGroups, was.FlipBarPivotMm, was.FlipBarSide, was.FlipBarDegrees, was.Blocker, was.BlockerGroups, was.BlockerTravelMm, was.Distance, was.Holds, was.NectarHolds, null, was.TurretAim); // held places are measured from the front, so they start over
            if (cfg.Drive.Wheels.Count > 0) // what kind of wheels it has doesn't depend on the front either
            {
                bool mecanum = cfg.Drive.Wheels.All(w => w.Mecanum);
                foreach (var w in fresh.Drive.Wheels) w.SetKind(mecanum);
                fresh.Drive.Type = cfg.Drive.Type;
            }
            if (was.Shoot is Mechanisms.Turret or "none") (now.Shoot, now.Turret) = (was.Shoot, was.Turret);
            return fresh;
        });
        Json.Save(cfgPath, cfg);
        Console.WriteLine(cfg.Notes[^1]);
    }

    static (RobotConfig, string) Init(string step, Dictionary<string, string> opts, bool overwrite)
    {
        if (!File.Exists(step)) throw new FileNotFoundException("No such file: " + step);
        var work = WorkFolder(step, opts);
        if (Questions.Interactive(opts)) // before the slow part
        {
            Console.WriteLine("Taking a quick look at your CAD file…");
            var ready = FreeCad.Cached(step, Path.Combine(work, "extracted"), new RobotConfig());
            Questions.Ask(opts, Console.In, Questions.FromNames(ready == null ? StepFile.QuickNames(step) : Array.Empty<string>()),
                analyze: ready == null ? null : front => new Analyzer(ready, _ => { }).MakeConfig(step, "robot", work, front));
        }
        var info = StepFile.Read(step);
        Console.WriteLine($"STEP file: {info.SolidCount} solids, {info.ProductNames.Count} parts/assemblies, units {info.LengthUnit}, from {(info.OriginatingSystem == "" ? "unknown CAD" : info.OriginatingSystem)}");
        if (info.SolidCount == 0) Console.WriteLine("WARNING: the STEP file has no solid bodies listed; FreeCAD may find only surfaces.");
        var seed = new RobotConfig();
        if (opts.TryGetValue("freecad", out var fc)) seed.FreecadPath = fc;
        var cad = FreeCad.Extract(step, Path.Combine(work, "extracted"), seed, Console.WriteLine);
        var analyzer = new Analyzer(cad, Console.WriteLine);
        var name = opts.TryGetValue("name", out var n) ? n : info.RootName();
        var cfg = analyzer.MakeConfig(step, GameFolder.CleanName(name), work);
        cfg = Questions.Apply(cfg, opts, front => new Analyzer(cad, Console.WriteLine).MakeConfig(step, GameFolder.CleanName(name), work, front));
        cfg.FreecadPath = seed.FreecadPath;
        var path = Path.Combine(work, "robot.config.json");
        Json.Save(path, cfg);
        Console.WriteLine($"Wheels: {string.Join(", ", cfg.Drive.Wheels.Select(w => $"{w.Position} (r {w.RadiusMm:0.#} mm, {(w.Mecanum ? "mecanum " + w.RollerHand : "plain")}, motor: {(w.MotorGroup == "" ? "none found" : w.MotorGroup.Split('/').Last())})"))}");
        Console.WriteLine($"Joints: {(cfg.Joints.Count == 0 ? "none found" : string.Join(", ", cfg.Joints.Select(j => $"{j.Name} ({j.Type}{(j.Enabled ? "" : ", disabled")})")))}");
        foreach (var note in cfg.Notes) Console.WriteLine("  * " + note);
        Console.WriteLine("Config: " + path);
        return (cfg, path);
    }

    static void PickParts(RobotConfig cfg, string cfgPath, ExtractResult cad, Dictionary<string, string> opts)
    {
        if (new PartPicker(cfg, cad).Run(opts, Console.In)) Json.Save(cfgPath, cfg);
    }

    static int Build(string cfgPath, Dictionary<string, string> opts)
    {
        var cfg = Json.Load<RobotConfig>(cfgPath);
        if (opts.TryGetValue("freecad", out var fc)) cfg.FreecadPath = fc;
        if (opts.TryGetValue("name", out var n)) cfg.RobotName = n;
        var work = Path.GetDirectoryName(Path.GetFullPath(cfgPath))!;
        if (string.IsNullOrWhiteSpace(cfg.OutputFolder)) cfg.OutputFolder = work;
        var cad = FreeCad.Extract(cfg.StepFile, Path.Combine(work, "extracted"), cfg, Console.WriteLine);

        if (cfg.Mechanisms.Shoot == Mechanisms.Turret && cfg.Mechanisms.TurretGroups.Count == 0 && cfg.Mechanisms.TurretPivotMm == null)
        {
            // saved by a version from before turrets could turn
            var found = new Analyzer(cad, _ => { }).MakeConfig(cfg.StepFile, cfg.RobotName, cfg.OutputFolder, cfg.ForwardAxis).Mechanisms;
            if (found.TurretPivotMm != null)
            {
                (cfg.Mechanisms.TurretGroups, cfg.Mechanisms.TurretPivotMm, cfg.Mechanisms.TurretRestDegrees) = (found.TurretGroups, found.TurretPivotMm, found.TurretRestDegrees);
                if (cfg.Mechanisms.TurretAim == "front") cfg.Mechanisms.TurretAim = "auto";
                Console.WriteLine($"This robot's settings are from before turrets could turn. I found its turret: {found.TurretGroups[0]}.");
            }
        }
        PickParts(cfg, cfgPath, cad, opts);
        Console.WriteLine("Building links and joints…");
        var b = new Builder(cfg, cad, Console.WriteLine);
        b.Build();
        Console.WriteLine("Testing joints, wheels, motors and the gamepad drive…");
        var t = new RobotTests(b, cfg);
        t.RunAll();
        var folder = b.Write();
        var check = GameFolder.Check(folder);
        Json.Save(cfgPath, cfg); // keeps the joint limits the sweep found
        var report = Report.Write(Path.Combine(work, "report.md"), cfg, b, t, check, folder);

        Console.WriteLine();
        foreach (var r in t.Results) Console.WriteLine($"  [{r.Verdict.ToString().ToUpperInvariant(),-4}] {r.Area}: {r.Name} — {r.Detail}");
        PrintCheck(check);
        int fails = t.Results.Count(r => r.Verdict == Verdict.Fail) + check.Problems.Count;
        Console.WriteLine();
        var notes = Questions.WebsiteNotes(cfg);
        foreach (var n1 in notes) Console.WriteLine(n1);
        if (notes.Count > 0) Console.WriteLine();
        foreach (var r in t.Results.Where(r => r.Verdict == Verdict.Warn && r.Name is RobotTests.WayName or RobotTests.HeldName)) Console.WriteLine($"PLEASE CHECK: {r.Detail}\n");
        Console.WriteLine($"Game folder: {folder}");
        Console.WriteLine($"Report:      {report}");
        Console.WriteLine(fails == 0
            ? cfg.Target == "offline"
                ? "All tests passed. Open the offline BioBuzz game (Play BioBuzz.bat), choose the game folder, and drive it with a gamepad."
                : "All tests passed. Open https://robotimporter.vrobotsim.online/configpage.html, choose the game folder, press Import, and drive it with a gamepad."
            : $"{fails} test(s) failed: see the report, fix robot.config.json, and run build again.");
        return fails == 0 ? 0 : 2;
    }

    static void PrintCheck(GameFolder.Result r)
    {
        Console.WriteLine(r.Ok
            ? $"  [PASS] Website folder check: \"Ready: {r.Wheels} wheels, {r.Megabytes:0.0} MB\" (robot name \"{r.Name}\", {r.Parts.Count} part files)"
            : "  [FAIL] Website folder check: " + string.Join(" ", r.Problems));
        foreach (var w in r.Warnings) Console.WriteLine("  [WARN] Website folder check: " + w);
    }
}
