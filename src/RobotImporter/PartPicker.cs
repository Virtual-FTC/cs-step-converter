using System.Text.RegularExpressions;

namespace RobotImporter;

/// <summary>
/// The one question that needs the CAD file read first: which parts turn with the turret? Part names often don't say, so it shows a
/// numbered list with sizes and places. When nobody knows which way the shooter points, it asks for the shooter's parts the same way.
/// The answers go into robot.config.json. Flags: --turret-parts, --turret-faces and --shooter-parts.
/// </summary>
public sealed class PartPicker
{
    const int Page = 15;
    static readonly (string value, string text)[] Faces = { ("front", "Front"), ("back", "Back"), ("left", "Left side"), ("right", "Right side") };

    public sealed record Item(string Key, int Depth, List<CadPart> Parts) { public string Name => Key.Split('/').Last(); }

    readonly RobotConfig cfg;
    readonly ExtractResult cad;
    readonly RobotFrame frame;
    readonly HashSet<CadPart> wheels;
    readonly Box3 robot;

    public PartPicker(RobotConfig cfg, ExtractResult cad)
    {
        (this.cfg, this.cad) = (cfg, cad);
        Vec3 up = Analyzer.ParseAxis(cfg.UpAxis), forward = Analyzer.ParseAxis(cfg.ForwardAxis);
        frame = new RobotFrame { Up = up, Forward = forward, Left = up.Cross(forward) };
        wheels = cad.Parts.Where(p => cfg.Drive.Wheels.Any(w => w.Groups.Any(g => Analyzer.InGroup(p, g)))).ToHashSet();
        // the wheels mark the robot's middle better than everything does: CAD files often have a stray part lying far away
        robot = InRobot(wheels.Count > 0 ? wheels : cad.Parts);
    }

    Box3 InRobot(IEnumerable<CadPart> parts)
    {
        var b = Analyzer.BoxOf(parts);
        var r = Box3.None;
        r.Add(frame.ToRobot(b.Min)); r.Add(frame.ToRobot(b.Max));
        return r;
    }

    /// <summary>The assemblies and parts right inside one (null: the whole file). Wheels are left out, since they can't be on a turret.</summary>
    List<Item> Inside(Item? of) => (of?.Parts ?? cad.Parts)
        .Where(p => !wheels.Contains(p) && p.Path.Count + 1 > (of?.Depth ?? 0))
        .GroupBy(p => string.Join("/", p.Path.Append(p.Label).Take((of?.Depth ?? 0) + 1)))
        .Select(g => new Item(g.Key, (of?.Depth ?? 0) + 1, g.ToList())).ToList();

    bool HoldsWheel(Item i) => wheels.Any(w => Analyzer.InGroup(w, i.Key));

    /// <summary>What to choose from, biggest first. An assembly that holds drive wheels, or everything, is opened up.</summary>
    public List<Item> Choices()
    {
        var list = Inside(null);
        while (true)
        {
            var open = list.FirstOrDefault(i => (list.Count == 1 || HoldsWheel(i)) && i.Parts.Any(p => p.Path.Count + 1 > i.Depth));
            if (open == null) break;
            list.Remove(open);
            list.AddRange(Inside(open));
        }
        return Sorted(list);
    }

    static List<Item> Sorted(IEnumerable<Item> l) => l.OrderByDescending(i => i.Parts.Sum(p => p.Volume)).ThenBy(i => i.Key, StringComparer.Ordinal).ToList();

    /// <summary>"Shooter v8: 130 parts, 210 x 180 x 160 mm, front left, 200 to 360 mm up"</summary>
    public string Describe(Item i)
    {
        var b = InRobot(i.Parts); var s = b.Size;
        var at = b.Center - robot.Center;
        double f = at.X / Math.Max(1, robot.Size.X / 2), l = at.Y / Math.Max(1, robot.Size.Y / 2);
        string where = $"{(f > 0.25 ? "front" : f < -0.25 ? "back" : "")} {(l > 0.25 ? "left" : l < -0.25 ? "right" : "")}".Trim();
        return $"{i.Name}: {i.Parts.Count} part{(i.Parts.Count == 1 ? "" : "s")}, {s.X:0} x {s.Y:0} x {s.Z:0} mm, {(where == "" ? "middle" : where)}, {b.Min.Z - robot.Min.Z:0} to {b.Max.Z - robot.Min.Z:0} mm up";
    }

    /// <summary>Uses the flags, and asks when the team is there to answer. Returns true when the settings changed.</summary>
    public bool Run(Dictionary<string, string> opts, TextReader input) => RunShooter(opts, input) | RunBar(opts, input) | RunBlocker(opts, input);

    /// <summary>Which parts swing down as the flip-down bar, and how far?</summary>
    bool RunBar(Dictionary<string, string> opts, TextReader input)
    {
        var m = cfg.Mechanisms;
        if (!m.FlipBar) return false;
        bool ask = opts.ContainsKey("asked") && !cfg.ForWebsite, changed = false;
        List<CadPart> Of(List<string> groups) => cad.Parts.Where(p => !wheels.Contains(p) && groups.Any(g => Analyzer.InGroup(p, g))).ToList();
        string side = Mechanisms.Sides.Contains(m.Pickup) ? m.Pickup : "front";
        if (m.FlipBarGroups.Count == 0 || side != m.FlipBarSide) // settings from before bars could swing, or the intake was moved to another side
        {
            if (m.FlipBarGroups.Count == 0) new Analyzer(cad, _ => { }).FindBar(m, frame, wheels);
            else FlipBar.Fill(m, frame, cad, wheels, Of(m.FlipBarGroups));
            changed = true;
        }
        List<string>? parts = opts.TryGetValue("flipbar-parts", out var names) ? Find("flipbar-parts", names)
            : ask ? Pick(input, "Which of these parts swing down as the flip-down bar? Leave out its servos, gears and stops.", m.FlipBarGroups) : null;
        if (parts != null && !parts.SequenceEqual(m.FlipBarGroups))
        {
            changed = true;
            if (parts.Count > 0) FlipBar.Fill(m, frame, cad, wheels, Of(parts));
            else (m.FlipBarGroups, m.FlipBarPivotMm) = (new(), null);
        }
        if (m.FlipBarGroups.Count == 0 || m.FlipBarPivotMm == null)
        {
            if (!cfg.ForWebsite) Console.WriteLine(parts?.Count > 0 ? "I couldn't find a hinge on those parts, so the bar stays folded in the game. Pick the arms that hold it." : "Then the flip-down bar stays folded in the game. Run this again to choose its parts.");
            return changed;
        }
        string Deg() => m.FlipBarDegrees.ToString("0", System.Globalization.CultureInfo.InvariantCulture);
        if (opts.TryGetValue("flipbar-degrees", out var far)) { m.FlipBarDegrees = Questions.Swing(far)!.Value; changed = true; }
        else if (ask)
            while (true)
            {
                Console.WriteLine();
                Console.WriteLine("How far does it swing down from where your CAD shows it folded up, in degrees?");
                Console.Write($"Type the degrees, or press Enter for {Deg()}: ");
                var line = input.ReadLine()?.Trim();
                if (string.IsNullOrEmpty(line)) break;
                if (Questions.Swing(line) is { } d) { m.FlipBarDegrees = d; changed = true; break; }
                Console.WriteLine("Please type degrees from 10 to 200, such as 135.");
            }
        if (!cfg.ForWebsite) Console.WriteLine($"Flip-down bar: {Names(m.FlipBarGroups)}. It swings {Deg()} degrees down to the {m.FlipBarSide}.");
        return changed;
    }

    /// <summary>Which parts slide up as the blocker, and how far?</summary>
    bool RunBlocker(Dictionary<string, string> opts, TextReader input)
    {
        var m = cfg.Mechanisms;
        if (!m.Blocker) return false;
        bool ask = opts.ContainsKey("asked") && !cfg.ForWebsite, changed = false;
        if (m.BlockerGroups.Count == 0) // settings from before blockers could slide
        {
            (m.BlockerGroups, m.BlockerTravelMm) = new Analyzer(cad, _ => { }).FindBlocker(frame, wheels);
            changed = m.BlockerGroups.Count > 0;
        }
        List<string>? parts = opts.TryGetValue("blocker-parts", out var names) ? Find("blocker-parts", names)
            : ask ? Pick(input, "Which of these parts slide up as the blocker? Leave out rails, servos and guides that stay where they are.", m.BlockerGroups) : null;
        if (parts != null)
        {
            if (!parts.SequenceEqual(m.BlockerGroups))
                m.BlockerTravelMm = Analyzer.UsualTravel(cad.Parts.Where(p => parts.Any(g => Analyzer.InGroup(p, g))), cfg.UpAxis[^1] - 'X');
            m.BlockerGroups = parts;
            changed = true;
            if (parts.Count == 0) { Console.WriteLine("Then the blocker stays still in the game. Run this again to choose its parts."); return true; }
        }
        string In(double mm) => (mm / 25.4).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
        if (opts.TryGetValue("blocker-travel", out var far)) { m.BlockerTravelMm = Math.Round(Questions.Inches(far)!.Value, 1); changed = true; }
        else if (ask)
            while (true)
            {
                Console.WriteLine();
                Console.WriteLine("How far does it slide up from where your CAD shows it, in inches?");
                Console.Write($"Type the inches, or press Enter for {In(m.BlockerTravelMm)}: ");
                var line = input.ReadLine()?.Trim();
                if (string.IsNullOrEmpty(line)) break;
                if (Questions.Inches(line) is { } mm) { m.BlockerTravelMm = Math.Round(mm, 1); changed = true; break; }
                Console.WriteLine("Please type inches from 1 to 40, such as 11.5.");
            }
        if (m.BlockerGroups.Count > 0 && !cfg.ForWebsite) Console.WriteLine($"Blocker: {Names(m.BlockerGroups)}. It slides up {In(m.BlockerTravelMm)} inches.");
        return changed;
    }

    bool RunShooter(Dictionary<string, string> opts, TextReader input)
    {
        var m = cfg.Mechanisms;
        bool ask = opts.ContainsKey("asked"), changed = false;
        bool sideKnown = cfg.ForWebsite && Mechanisms.Sides.Contains(m.WebsiteShoot);

        List<string>? shooter = opts.TryGetValue("shooter-parts", out var names) ? Find("shooter-parts", names) : null;
        bool unsure = opts.GetValueOrDefault("shoot", "auto") == "auto";
        if (shooter == null && ask && unsure && !sideKnown && m.Shoot is not ("none" or Mechanisms.Turret) && m.ShooterParts.Count == 0)
            shooter = Pick(input, "Your CAD file has no part named like a shooter. Which of these parts are the shooter?", new());
        if (shooter is { Count: > 0 })
        {
            m.ShooterParts = shooter;
            if (unsure && m.Shoot is not ("none" or Mechanisms.Turret))
            {
                var way = ShootWay.Find(cad.Parts.Where(p => shooter.Any(g => Analyzer.InGroup(p, g))).ToList(), SideOf(shooter) ?? m.Shoot, frame, cad.Folder);
                (m.Shoot, m.ShootSure) = (way.Side, way.Sure);
            }
            Console.WriteLine($"Shooter: {Names(shooter)}. It shoots {(m.Shoot == Mechanisms.Turret ? "from the turret" : "to the " + m.Shoot)}.");
            changed = true;
        }

        if (ask && unsure && !sideKnown && !m.ShootSure && Mechanisms.Sides.Contains(m.Shoot))
        {
            m.Shoot = Questions.Pick(input, "I can't tell for certain which way your robot shoots. Which way does a piece leave it?", Faces, m.Shoot);
            m.ShootSure = changed = true;
        }

        if (m.Shoot != Mechanisms.Turret || m.TurretAim != "auto") return changed;
        List<string>? turret = opts.TryGetValue("turret-parts", out names) ? Find("turret-parts", names) : null;
        bool chosen = turret != null;
        if (turret == null && ask && !cfg.ForWebsite) // on the website nothing turns
        {
            turret = Pick(input, "One more question, now that I've read your CAD file. Which of these parts turn with the turret?", m.TurretGroups);
            chosen = turret.Count > 0 && !turret.SequenceEqual(m.TurretGroups);
            if (turret.Count == 0)
            {
                m.TurretGroups = new(); m.TurretPivotMm = null;
                Console.WriteLine("Then the turret stays still in the game, and the robot shoots one way. Run this again to choose its parts.");
                return true;
            }
        }
        bool known = true;
        if (chosen)
        {
            known = new Analyzer(cad, _ => { }).UseTurret(m, frame, turret!, out var note);
            cfg.Notes.RemoveAll(n => n.StartsWith(Analyzer.TurretNote, StringComparison.Ordinal) || n.StartsWith("Turret: ", StringComparison.Ordinal));
            note = note.Replace(Analyzer.TurretNote, "Turret:");
            cfg.Notes.Add(note);
            Console.WriteLine(note);
            changed = true;
        }
        string? faces = opts.GetValueOrDefault("turret-faces");
        if (faces == null && ask && chosen && !known) faces = Questions.Pick(input, "Which way does the turret face in the CAD? (The way a piece would leave it.)", Faces, "front");
        if (faces != null) { m.TurretRestDegrees = faces switch { "left" => 90, "back" => 180, "right" => -90, _ => 0 }; changed = true; }
        return changed;
    }

    static string Names(IEnumerable<string> keys) => string.Join(", ", keys.Select(k => k.Split('/').Last()));

    string? SideOf(List<string> groups)
    {
        var at = InRobot(cad.Parts.Where(p => groups.Any(g => Analyzer.InGroup(p, g)))).Center - robot.Center;
        double f = at.X / Math.Max(1, robot.Size.X / 2), l = at.Y / Math.Max(1, robot.Size.Y / 2);
        if (Math.Max(Math.Abs(f), Math.Abs(l)) < 0.25) return null;
        return Math.Abs(f) >= Math.Abs(l) ? (f > 0 ? "front" : "back") : (l > 0 ? "left" : "right");
    }

    /// <summary>Names given with a flag, split by ";": a whole assembly path, a part's or assembly's name, or a piece of its name.</summary>
    public List<string> Find(string flag, string names)
    {
        var all = new Analyzer(cad, _ => { }).Nodes().Where(n => !n.Value.Any(wheels.Contains) && n.Value.Count < cad.Parts.Count).Select(n => n.Key).ToList();
        var found = new List<string>();
        foreach (var name in names.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);
            var hits = all.Where(k => Same(k, name)).ToList();
            if (hits.Count == 0) hits = all.Where(k => Same(k.Split('/').Last(), name)).ToList();
            if (hits.Count == 0) hits = all.Where(k => k.Split('/').Last().Contains(name, StringComparison.OrdinalIgnoreCase)).ToList();
            if (hits.Count == 0)
                throw new InvalidDataException($"--{flag}: no part or assembly is named \"{name}\" (drive wheels don't count). The biggest ones are:\n" +
                    string.Join("\n", Choices().Take(Page).Select(c => "  " + Describe(c))));
            found.AddRange(hits);
        }
        if (found.Count == 0) throw new InvalidDataException($"--{flag} needs a name, or several with ; between them");
        return Outermost(found);
    }

    static List<string> Outermost(IEnumerable<string> keys)
    {
        var l = keys.Distinct().ToList();
        return l.Where(k => !l.Any(o => o != k && k.StartsWith(o + "/", StringComparison.Ordinal))).ToList();
    }

    /// <summary>Shows the list and reads the numbers. Empty: none of these. `now` is what Enter keeps.</summary>
    List<string> Pick(TextReader input, string question, List<string> now)
    {
        var rest = Choices();
        // what was found from the names comes first, so that Enter confirms something you can see
        var shown = now.Select(k => new Item(k, k.Split('/').Length, cad.Parts.Where(p => Analyzer.InGroup(p, k)).ToList())).Where(i => i.Parts.Count > 0).ToList();
        if (shown.Count < now.Count) { now = new(); shown.Clear(); }
        rest.RemoveAll(i => now.Contains(i.Key));
        Console.WriteLine();
        Console.WriteLine(question);
        Console.WriteLine("(Name: how many parts, front-back x left-right x up-down size, where it is.)");
        for (int i = 0; i < shown.Count; i++) Console.WriteLine($"  {i + 1} = {Describe(shown[i])}   <- my guess, from the names");
        void More()
        {
            foreach (var i in rest.Take(Page)) { shown.Add(i); Console.WriteLine($"  {shown.Count} = {Describe(i)}"); }
            rest = rest.Skip(Page).ToList();
            if (rest.Count > 0) Console.WriteLine($"  … and {rest.Count} smaller. To see them, type: more");
        }
        More();
        Console.WriteLine("Type the numbers of every part that belongs, such as 2 or 2,5. To see what is inside number 2, type: in 2");
        while (true)
        {
            Console.Write(now.Count > 0 ? $"Type numbers, 0 for none of these, or press Enter for {string.Join(",", Enumerable.Range(1, now.Count))}: " : "Type numbers, or press Enter if you can't tell: ");
            var line = input.ReadLine()?.Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(line)) return now;
            if (line == "0") return new();
            if (line == "more") { if (rest.Count > 0) More(); else Console.WriteLine("That is all of them."); continue; }
            var look = Regex.Match(line, @"^in\s*(\d+)$");
            if (look.Success && int.TryParse(look.Groups[1].Value, out var n) && n >= 1 && n <= shown.Count)
            {
                var of = shown[n - 1];
                var inside = Sorted(Inside(of));
                while (inside.Count == 1 && Inside(inside[0]).Count > 0) inside = Sorted(Inside(inside[0]));
                if (inside.Count == 0) { Console.WriteLine($"Number {n} is a single part."); continue; }
                Console.WriteLine($"Inside {of.Name}{(inside.Count > Page ? $", the biggest {Page} of {inside.Count}" : "")}:");
                foreach (var i in inside.Take(Page)) { shown.Add(i); Console.WriteLine($"  {shown.Count} = {Describe(i)}"); }
                continue;
            }
            var picks = line.Split(new[] { ',', ' ', ';' }, StringSplitOptions.RemoveEmptyEntries).Select(s => int.TryParse(s, out var v) && v >= 1 && v <= shown.Count ? v : 0).ToList();
            if (picks.Count > 0 && !picks.Contains(0)) return Outermost(picks.Select(v => shown[v - 1].Key));
            Console.WriteLine($"Please type numbers from 1 to {shown.Count}, such as 2 or 2,5.");
        }
    }
}
