using System.Globalization;
using System.Text.RegularExpressions;

namespace RobotImporter;

/// <summary>
/// The questions about the robot, asked before it is processed (reading a big STEP file can take a long time, so nobody has to
/// wait for them). Not every robot has every part, so each question can be answered with none, no or "not sure". Pressing Enter
/// takes the saved answer, else a guess from the CAD, else the usual robot: a single shooter and an intake for pollen.
/// The answers go into robot.config.json, so "build" reuses them. Every question also has a command-line flag.
/// Nothing is asked when an answer or --yes is on the command line, or input is redirected (unless --ask is given).
/// </summary>
public static class Questions
{
    public const int MostPieces = 4; // game rule: no robot may hold more
    const string Auto = "auto", Part = "part";
    static readonly (string, string) NotSure = (Auto, "Not sure: work it out from the CAD file");

    static readonly (string value, string text)[] Version =
    {
        ("v2", "v2: the newest, only for games that know .vrsbot files"),
        ("v1", "v1: for older and newer games, with turrets, dual shooters, blockers and flip-down bars like v2"),
        ("v0", "v0: the oldest, for the website (robotimporter.vrobotsim.online)"),
    };
    static readonly (string value, string text)[] WebsiteShoot =
        { NotSure, ("front", "Front"), ("back", "Back"), ("left", "Left side"), ("right", "Right side") };
    static readonly (string value, string text)[] Shooter =
    {
        ("single", "Single shooter: pollen only"),
        ("dual", "Dual shooter: pollen and nectar"),
    };
    static readonly (string value, string text)[] Blocker = { ("no", "No"), ("yes", "Yes") };
    static readonly (string value, string text)[] FlipBar = { ("no", "No"), ("yes", "Yes") };
    static readonly (string value, string text)[] Front =
        { NotSure, ("+X", "+X axis"), ("-X", "-X axis"), ("+Y", "+Y axis"), ("-Y", "-Y axis"), ("+Z", "+Z axis"), ("-Z", "-Z axis") };
    static readonly (string value, string text)[] Intake =
        { NotSure, ("front", "Front"), ("back", "Back"), ("left", "Left side"), ("right", "Right side"), ("none", "None: it has no intake") };
    static readonly (string value, string text)[] Kind =
        { ("flywheel", "Flywheel"), ("catapult", "Catapult"), ("none", "None: it has no shooter") };
    static readonly (string value, string text)[] Aim =
    {
        NotSure, ("360", "Turret that turns all the way round (full 360)"), (Part, "Turret that turns part of the way"),
        ("front", "Fixed: shoots to the front"), ("back", "Fixed: shoots to the back"),
        ("left", "Fixed: shoots to the left"), ("right", "Fixed: shoots to the right"),
    };
    static readonly (string value, string text)[] Wheels =
        { NotSure, ("mecanum", "Mecanum wheels (it can drive sideways)"), ("plain", "Plain wheels") };

    /// <summary>What each flag accepts. --turret also takes a range.</summary>
    static readonly Dictionary<string, string[]> Allowed = new()
    {
        ["file-version"] = Values(Version), ["website-shoot"] = Values(WebsiteShoot),
        ["shooter"] = Values(Shooter), ["flipbar"] = Values(FlipBar), ["blocker"] = Values(Blocker), ["front"] = Values(Front), ["intake"] = Values(Intake),
        ["shooter-kind"] = Values(Kind), ["shoot"] = new[] { Auto, "front", "back", "left", "right", Mechanisms.Turret, "none" },
        ["turret-aim"] = new[] { "auto", "front", "game" }, ["wheels"] = Values(Wheels),
        ["turret-faces"] = new[] { "front", "back", "left", "right" },
    };
    static string[] Values((string value, string text)[] c) => c.Select(x => x.value).ToArray();

    public static bool AnyFlag(Dictionary<string, string> opts) =>
        opts.ContainsKey("held") || opts.ContainsKey("turret") || opts.ContainsKey("pickup") || opts.ContainsKey("turret-parts") || opts.ContainsKey("shooter-parts") || opts.ContainsKey("blocker-parts") || opts.ContainsKey("blocker-travel") || opts.ContainsKey("flipbar-parts") || opts.ContainsKey("flipbar-degrees") || Allowed.Keys.Any(opts.ContainsKey);

    public static bool Interactive(Dictionary<string, string> opts) =>
        !opts.ContainsKey("yes") && !AnyFlag(opts) && (opts.ContainsKey("ask") || !Console.IsInputRedirected);

    /// <summary>Checks the answers given as flags and writes them one way. --pickup is the older name of --intake.</summary>
    public static void CheckFlags(Dictionary<string, string> opts)
    {
        if (opts.Remove("pickup", out var pickup)) opts.TryAdd("intake", pickup);
        // --target is what --file-version was called before
        if (opts.Remove("target", out var target)) opts.TryAdd("file-version", target.Trim().ToLowerInvariant() switch { "website" => "v0", "offline" => "v1", _ => throw new InvalidDataException("--target must be one of: website, offline") });
        if (opts.TryGetValue("file-version", out var version) && version.Trim() is "0" or "1" or "2") opts["file-version"] = "v" + version.Trim();
        foreach (var (flag, allowed) in Allowed)
            if (opts.TryGetValue(flag, out var given))
                opts[flag] = allowed.FirstOrDefault(v => v.Equals(given.Trim(), StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidDataException($"--{flag} must be one of: {string.Join(", ", allowed)}");
        if (opts.TryGetValue("turret", out var t))
            opts["turret"] = TurretRange(t) ?? throw new InvalidDataException("--turret must be none, 360, the degrees it can turn in all (such as 180), or from..to (such as -90..90)");
        if (opts.TryGetValue("blocker-travel", out var far) && Inches(far) == null) throw new InvalidDataException("--blocker-travel must be inches, such as 11.5");
        if (opts.ContainsKey("blocker-parts") || opts.ContainsKey("blocker-travel"))
        {
            if (opts.GetValueOrDefault("blocker") == "no") throw new InvalidDataException("--blocker no doesn't go with --blocker-parts or --blocker-travel");
            opts["blocker"] = "yes";
        }
        if (opts.TryGetValue("flipbar-degrees", out var swing) && Swing(swing) == null) throw new InvalidDataException("--flipbar-degrees must be from 10 to 200, such as 135");
        if (opts.ContainsKey("flipbar-parts") || opts.ContainsKey("flipbar-degrees"))
        {
            if (opts.GetValueOrDefault("flipbar") == "no") throw new InvalidDataException("--flipbar no doesn't go with --flipbar-parts or --flipbar-degrees");
            opts["flipbar"] = "yes";
        }
        if (opts.TryGetValue("held", out var held)) Held(held);
        bool turret = opts.TryGetValue("turret", out t) && t != "none";
        var shoot = opts.GetValueOrDefault("shoot");
        if (turret && shoot is not (null or Auto or Mechanisms.Turret)) throw new InvalidDataException($"--turret {t} and --shoot {shoot} don't go together: a turret isn't fixed to one side");
        if (t == "none" && shoot == Mechanisms.Turret) throw new InvalidDataException("--turret none and --shoot turret don't go together");
        if (opts.ContainsKey("turret-parts"))
        {
            if (t == "none" || shoot is not (null or Auto or Mechanisms.Turret)) throw new InvalidDataException("--turret-parts is only for a robot that shoots from a turret");
            turret = true;
        }
        if (turret) opts["shoot"] = Mechanisms.Turret;
        if (opts.GetValueOrDefault("shooter-kind") == "none") opts["shoot"] = "none";
    }

    /// <summary>"forward,left,up;…" in mm, one for each held piece. null for auto.</summary>
    public static List<double[]>? Held(string s)
    {
        if (s.Trim().Equals(Auto, StringComparison.OrdinalIgnoreCase)) return null;
        var l = s.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => p.Split(',').Select(n => double.TryParse(n.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && Math.Abs(v) < 1000 ? v : double.NaN).ToArray()).ToList();
        if (l.Count is < 1 or > MostPieces || l.Any(p => p.Length != 3 || p.Any(double.IsNaN)))
            throw new InvalidDataException($"--held must be auto, or forward,left,up in mm for each piece with ; between them, {MostPieces} at most, such as \"60,0,130;60,75,130\"");
        return l;
    }

    /// <summary>How far a bar swings: 10 to 200 degrees; null when it isn't.</summary>
    public static double? Swing(string s) =>
        double.TryParse(s.Trim().ToLowerInvariant().Replace("°", "").Replace("degrees", "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && d is >= 10 and <= 200 ? Math.Round(d, 1) : null;

    /// <summary>A distance in inches from 1 to 40, as mm; null when it isn't one.</summary>
    public static double? Inches(string s) =>
        double.TryParse(s.Trim().TrimEnd('"').Replace("inches", "").Replace("in", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && d is >= 1 and <= 40 ? d * 25.4 : null;

    /// <summary>"none", "360" or "from..to" in degrees (0 = the robot's front, + = left). A single number is the whole turn, centred on the front.</summary>
    public static string? TurretRange(string s)
    {
        s = s.Trim().ToLowerInvariant().Replace("°", "").Replace("degrees", "").Trim();
        if (s is "none" or "no") return "none";
        if (s is "full") return "360";
        static bool Num(string v, out double d) => double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out d) && double.IsFinite(d);
        static string T(double d) => d.ToString("0.#", CultureInfo.InvariantCulture);
        if (Num(s, out var all)) return all is <= 0 or > 360 ? null : all == 360 ? "360" : $"{T(-all / 2)}..{T(all / 2)}";
        var m = Regex.Match(s, @"^([+-]?[\d.]+?)\s*(?:\.\.|to)\s*([+-]?\d[\d.]*)$");
        if (!m.Success || !Num(m.Groups[1].Value, out var from) || !Num(m.Groups[2].Value, out var to)) return null;
        if (from >= to || to - from > 360 || from < -360 || to > 360) return null;
        return to - from == 360 ? "360" : $"{T(from)}..{T(to)}";
    }

    /// <summary>
    /// Asks everything and puts the answers in `opts`. `normal` holds what Enter means for each flag (saved answers, or guesses
    /// from the part names). `analyze` reads parts that were already taken out of the CAD, with a given front; null when there are none.
    /// </summary>
    public static void Ask(Dictionary<string, string> opts, TextReader input, Dictionary<string, string> normal, bool saved = false, Func<string, RobotConfig>? analyze = null)
    {
        string Normal(string flag, string usual) => normal.GetValueOrDefault(flag) ?? usual;
        opts["asked"] = ""; // so PartPicker knows somebody is there to answer
        Console.WriteLine("Before I start, a few questions about your robot. Not every robot has all of these parts.");
        Console.WriteLine(saved ? "Press Enter to keep the answer you gave last time." : "Press Enter if you're not sure.");

        int number = 0;
        string Q(string question) => $"{++number}. {question}";
        opts["file-version"] = Pick(input, Q("Which file version do you want?"), Version, Normal("file-version", "v1"));
        bool website = opts["file-version"] == "v0";
        if (website) Console.WriteLine("OK. I'll use settings that work on the website: one shooter that shoots one way, and no turning turret, sliding blocker or flip-down bar. That leaves fewer questions.");

        var guess = analyze?.Invoke(Auto);
        if (!website)
        {
        opts["shooter"] = Pick(input, Q("Is this a single shooter (pollen only) or a dual shooter (pollen and nectar)?"), Shooter, Normal("shooter", guess?.Mechanisms.Shooters ?? "single"));

        opts["flipbar"] = Pick(input, Q("Does it have a flip-down bar at the bottom for knocking pollen off the flower?"), FlipBar, Normal("flipbar", guess?.Mechanisms.FlipBar == true ? "yes" : "no"));
        if (opts["flipbar"] == "yes") Console.WriteLine("Note: when I've read your CAD file, I'll ask which parts swing down. In the game, press N or the gamepad's Back/View button to flip it down, and again to fold it up.");

        opts["blocker"] = Pick(input, Q("Does it have a blocker device that slides up?"), Blocker, Normal("blocker", guess?.Mechanisms.Blocker == true ? "yes" : "no"));
        if (opts["blocker"] == "yes") Console.WriteLine("Note: when I've read your CAD file, I'll ask which parts slide up. In the game, press B or the right trigger to raise it, and again to lower it.");
        }

        opts["front"] = Pick(input, Q("Which way does the robot's front point in the CAD?"), Front, Normal("front", guess?.ForwardAxis ?? Auto));

        // which side is which depends on the front, so look again when it isn't the one guessed
        if (guess != null && opts["front"] != Auto && opts["front"] != guess.ForwardAxis && opts["front"][^1] != guess.UpAxis[^1]) guess = analyze!(opts["front"]);
        opts["intake"] = Pick(input, Q("Where is the intake: front, back, left side or right side?"), Intake, Normal("intake", guess?.Mechanisms.Pickup ?? Auto));

        opts["shooter-kind"] = Pick(input, Q("What kind of shooter: flywheel or catapult?"), Kind, Normal("shooter-kind", "flywheel"));
        if (opts["shooter-kind"] == "catapult") Console.WriteLine("Note: in the game a catapult shoots in a higher arc, one piece at a time.");
        if (opts["shooter-kind"] == "none") { opts["shoot"] = "none"; opts["turret"] = "none"; }
        else
        {
            if (opts["intake"] == "none") Console.WriteLine("Note: the game can only shoot from a robot with an intake, so this robot won't shoot there.");
            if (website)
            {
                opts["website-shoot"] = Pick(input, Q("Which way should it shoot? If it has a turret, choose the way the turret should point."), WebsiteShoot, Normal("website-shoot", Auto));
                Console.WriteLine("Note: the website's game can't turn turrets yet, so your robot always shoots the same way. Aim by turning the robot.");
            }
            else
            {
            var was = Normal("turret", guess?.Mechanisms.Turret ?? "none");
            var way = Normal("shoot", guess is { Mechanisms.ShootSure: true } g ? g.Mechanisms.Shoot : Auto);
            if (way == Mechanisms.Turret) way = was is "none" or "360" ? "360" : Part;
            if (way == "none") way = "front";
            way = Pick(input, Q("Does it shoot from a turret or in a fixed direction?"), Aim, way);
            if (way is "360" or Part)
            {
                opts["shoot"] = Mechanisms.Turret;
                opts["turret"] = way == "360" ? way : AskRange(input, was is "none" or "360" ? "-90..90" : was);
                Console.WriteLine("Note: in the game on this computer the turret turns and aims by itself. On the website it still shoots in one direction.");
                Console.WriteLine("When I've read your CAD file, I'll show you its parts and ask which ones turn. A big file can take several minutes, so please check back.");
            }
            else
            {
                opts["shoot"] = way;
                if (way != Auto) opts["turret"] = "none";
            }
            }
        }

        Console.WriteLine();
        Console.WriteLine("Rule: " + HoldRule(website ? "single" : opts["shooter"]));

        opts["wheels"] = Pick(input, Q("What drive wheels does it use: mecanum or plain wheels?"), Wheels, Normal("wheels", guess != null ? WheelKind(guess) : Auto));
        Console.WriteLine();
        Console.WriteLine(opts.GetValueOrDefault("shoot") == Mechanisms.Turret || opts.GetValueOrDefault("blocker") == "yes" || opts.GetValueOrDefault("flipbar") == "yes" ? "Thanks. Now I'll read your CAD file." : "Thanks, that's all I need.");
    }

    public static string HoldRule(string shooters) =>
        $"Holds up to {MostPieces} pieces: {(shooters == "dual" ? "pollen or nectar (dual shooter)" : "pollen (single shooter)")}.";

    static string AskRange(TextReader input, string normal)
    {
        Console.WriteLine();
        Console.WriteLine("   How far can the turret turn, in degrees?");
        Console.WriteLine("   Type the whole turn, such as 180, if its middle is the robot's front.");
        Console.WriteLine("   Or type from..to, such as -90..45 (0 = front, + = left, - = right).");
        while (true)
        {
            Console.Write($"Type the degrees, or press Enter for {normal}: ");
            var line = input.ReadLine()?.Trim();
            if (string.IsNullOrEmpty(line)) return normal;
            var r = TurretRange(line);
            if (r != null && r != "none") return r;
            Console.WriteLine("Please type degrees up to 360, such as 180 or -90..45.");
        }
    }

    internal static string Pick(TextReader input, string question, (string value, string text)[] choices, string normal)
    {
        int n0 = Math.Max(0, Array.FindIndex(choices, c => c.value == normal));
        Console.WriteLine();
        Console.WriteLine(question);
        for (int i = 0; i < choices.Length; i++) Console.WriteLine($"  {i + 1} = {choices[i].text}");
        while (true)
        {
            Console.Write($"Type a number, or press Enter for {n0 + 1}: ");
            var line = input.ReadLine()?.Trim();
            if (string.IsNullOrEmpty(line)) return choices[n0].value;
            if (int.TryParse(line, out var n) && n >= 1 && n <= choices.Length && line[0] != '+') return choices[n - 1].value;
            Console.WriteLine($"Please type a number from 1 to {choices.Length}.");
        }
    }

    // ------------------------------------------------------------------ what Enter means

    /// <summary>The answers a config already holds.</summary>
    public static Dictionary<string, string> Saved(RobotConfig cfg)
    {
        var m = cfg.Mechanisms;
        return new()
        {
            ["file-version"] = "v" + cfg.FileVersion, ["website-shoot"] = m.WebsiteShoot,
            ["shooter"] = m.Shooters, ["flipbar"] = m.FlipBar ? "yes" : "no", ["blocker"] = m.Blocker ? "yes" : "no", ["front"] = cfg.ForwardAxis, ["intake"] = m.Pickup,
            ["shooter-kind"] = m.Shoot == "none" ? "none" : m.ShooterKind, ["shoot"] = m.ShootSure ? m.Shoot : Auto, ["turret"] = Mechanisms.TurretOf(m), ["wheels"] = WheelKind(cfg),
        };
    }

    /// <summary>Guesses from the part names alone, for a CAD file that hasn't been read yet.</summary>
    public static Dictionary<string, string> FromNames(IEnumerable<string> names)
    {
        var all = string.Join("\n", names).ToLowerInvariant();
        var g = new Dictionary<string, string>();
        if (all.Contains("turret")) { g["shoot"] = Mechanisms.Turret; g["turret"] = "360"; }
        if (Regex.IsMatch(all, Analyzer.DualName)) g["shooter"] = "dual";
        if (all.Contains("blocker")) g["blocker"] = "yes";
        if (all.Contains("catapult") && !all.Contains("flywheel")) g["shooter-kind"] = "catapult";
        if (all.Contains("mecanum")) g["wheels"] = "mecanum";
        return g;
    }

    static string WheelKind(RobotConfig cfg) => cfg.Drive.Wheels.Count == 0 ? Auto : cfg.Drive.Wheels.All(w => w.Mecanum) ? "mecanum" : "plain";

    // ------------------------------------------------------------------ using the answers

    /// <summary>Does this front need the CAD read again? (It can move the intake to another side and rename the wheels.)</summary>
    public static bool NewFront(RobotConfig cfg, Dictionary<string, string> opts) =>
        opts.TryGetValue("front", out var f) && f != Auto && f != cfg.ForwardAxis && f[^1] != cfg.UpAxis[^1];

    /// <summary>Puts the answers in the config the analyzer made, or in a saved one. `reanalyze` reads the CAD again with another front.</summary>
    public static RobotConfig Apply(RobotConfig cfg, Dictionary<string, string> opts, Func<string, RobotConfig> reanalyze)
    {
        string? Answer(string flag) => opts.TryGetValue(flag, out var v) && v != Auto ? v : null;
        if (NewFront(cfg, opts)) cfg = reanalyze(opts["front"]);
        else if (Answer("front") is { } front && front != cfg.ForwardAxis)
            cfg.Notes.Add($"The front can't be {front}, because the robot stands along the CAD's {cfg.UpAxis} axis. I used {cfg.ForwardAxis} instead.");

        if (Answer("front") is { } said && said == cfg.ForwardAxis) cfg.FrontSure = true;

        if (Answer("file-version") is { } version) cfg.FileVersion = version[1] - '0';
        var m = cfg.Mechanisms;
        // a new answer about a fixed shooter counts on the website too
        if (opts.TryGetValue("website-shoot", out var site)) m.WebsiteShoot = site; else if (Answer("shoot") != null) m.WebsiteShoot = Auto;
        m.Shooters = Answer("shooter") ?? m.Shooters;
        m.FlipBar = Answer("flipbar") is { } bar ? bar == "yes" : m.FlipBar;
        m.Blocker = Answer("blocker") is { } blocker ? blocker == "yes" : m.Blocker;
        m.Pickup = Answer("intake") ?? m.Pickup;
        var kind = Answer("shooter-kind");
        if (kind is not (null or "none")) m.ShooterKind = kind;
        m.TurretAim = Answer("turret-aim") ?? m.TurretAim;
        if (Answer("shoot") is { } side) (m.Shoot, m.ShootSure) = (side, true);
        if (opts.TryGetValue("held", out var held)) m.HeldMm = Held(held);
        if (m.Shoot == "none" && kind is not (null or "none") && Answer("shoot") == null) (m.Shoot, m.ShootSure) = ("front", false); // it has one, so it shoots somewhere
        if (Answer("turret") == "none" && m.Shoot == Mechanisms.Turret) (m.Shoot, m.ShootSure) = ("front", false);
        m.Turret = m.Shoot != Mechanisms.Turret ? "none" : Answer("turret") ?? Mechanisms.TurretOf(m);
        if (m.Pickup == "none") { m.Shoot = "none"; m.Turret = "none"; }
        if (Answer("wheels") is { } wheels)
        {
            foreach (var w in cfg.Drive.Wheels) w.SetKind(wheels == "mecanum");
            cfg.Drive.Type = wheels == "mecanum" ? "mecanum" : "tank";
        }

        cfg.Notes.RemoveAll(n => n.StartsWith("Answers used:", StringComparison.Ordinal));
        cfg.Notes.Add($"Answers used: {m.Shooters} shooter{(m.Shoot == "none" ? " (but it doesn't shoot)" : $", {m.ShooterKind}")}, flip-down bar: {(m.FlipBar ? "yes" : "no")}, blocker that slides up: {(m.Blocker ? "yes" : "no")}, " +
            $"front {cfg.ForwardAxis}, intake {m.Pickup}, shoots {(m.Shoot == Mechanisms.Turret ? $"from a turret ({(m.Turret == "360" ? "full 360" : m.Turret + " degrees")})" : m.Shoot)}, " +
            $"{(cfg.Drive.Wheels.Count == 0 ? "no" : cfg.Drive.Wheels.All(w => w.Mecanum) ? "mecanum" : "plain")} wheels. {HoldRule(m.Shooters)}");
        return cfg;
    }

    /// <summary>What a team should know about its robot on the website, in plain words.</summary>
    public static List<string> WebsiteNotes(RobotConfig cfg)
    {
        var l = new List<string>();
        if (!cfg.IsV0) return l;
        var (has, gets) = (cfg.Mechanisms, cfg.ForGame());
        l.Add("Made as a v0 file, with settings the website's game can handle.");
        if (has.Blocker) l.Add("The website's game can't slide a blocker yet, so it stays down there.");
        if (has.FlipBar) l.Add("The website's game can't swing a flip-down bar yet, so it stays folded there.");
        if (has.Shoot == "none" || has.Pickup == "none") return l;
        var way = gets.Shoot switch { "front" => "straight ahead", "back" => "straight back", "left" => "to its left", _ => "to its right" };
        l.Add(has.Shoot == Mechanisms.Turret
            ? $"The website's game can't turn turrets yet, so your robot will shoot {way}. Aim by turning the robot."
            : $"Your robot will shoot {way}. Aim by turning the robot.");
        if (has.Shooters == "dual") l.Add("The website's game can't use a dual shooter yet, so your robot has a single shooter there.");
        l.Add("Go for pollen on the website. When tested, its game didn't let an imported robot pick up nectar, and the shot is set for pollen's weight.");
        return l;
    }
}
