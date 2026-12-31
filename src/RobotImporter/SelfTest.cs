namespace RobotImporter;

/// <summary>
/// Builds a made-up FTC robot (chassis, four motors, four mecanum wheels with rollers, an arm on a shaft)
/// as if it had been read from a STEP file, then runs the whole pipeline and its tests.
/// </summary>
public static class SelfTest
{
    public static int Run()
    {
        var dir = Path.Combine(Path.GetTempPath(), "RobotImporter-selftest");
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        var ex = Path.Combine(dir, "extracted");
        Directory.CreateDirectory(Path.Combine(ex, "parts"));
        var cad = new ExtractResult { Source = "selftest", Folder = ex };

        int made = 0; // every part gets a file of its own, also when a test starts its list over
        void Add(string label, string[] path, Mesh m, double volume, params CadCylinder[] cyl)
        {
            int id = made++;
            var stl = $"parts/part_{id}.stl";
            m.WriteBinaryStl(Path.Combine(ex, stl));
            var b = m.Bounds();
            cad.Parts.Add(new CadPart
            {
                Id = id, Label = label, Path = path.ToList(), Stl = stl, Triangles = m.Triangles, Volume = volume,
                BboxMin = b.Min.ToArray(), BboxMax = b.Max.ToArray(), CenterOfMass = b.Center.ToArray(), Cylinders = cyl.ToList(),
            });
        }
        string[] P(params string[] p) => p;
        const string R = "SelfTestBot";
        Add("BasePlate", P(R, "Chassis"), Box(new(-200, -200, 90), new(200, 200, 100)), 400 * 400 * 10);
        Add("ArmTower", P(R, "Chassis"), Box(new(-10, -150, 100), new(10, -130, 250)), 20 * 20 * 150);
        Add("ArmShaft", P(R, "Chassis"), Cyl(new(-30, -140, 230), Vec3.UnitX, 4, 60), Math.PI * 16 * 60, C(4, Vec3.UnitX, new(-30, -140, 230)));
        foreach (var (tag, sx, sy) in new[] { ("FL", -1, 1), ("FR", 1, 1), ("BL", -1, -1), ("BR", 1, -1) })
        {
            var mStart = new Vec3(sx > 0 ? 85 : -205, sy * 150, 52);
            Add($"MotorCan_{tag}", P(R, "Chassis", $"goBILDA_5203_Motor_{tag}"), Cyl(mStart, Vec3.UnitX, 18, 120), Math.PI * 18 * 18 * 120, C(18, Vec3.UnitX, mStart));
            var cx = sx * 235.0;
            var hubStart = new Vec3(cx - 25, sy * 150, 52);
            Add($"Hub_{tag}", P(R, $"Mecanum_Wheel_96mm_{tag}"), Cyl(hubStart, Vec3.UnitX, 30, 50), Math.PI * 900 * 50, C(30, Vec3.UnitX, hubStart));
            int hand = tag is "FL" or "BR" ? -1 : 1; // seen from above, the top rollers point to the middle of the robot
            for (int i = 0; i < 10; i++)
            {
                double a = 2 * Math.PI * i / 10;
                var radial = new Vec3(0, Math.Cos(a), Math.Sin(a));
                var center = new Vec3(cx, sy * 150, 52) + radial * 42;
                var axis = Vec3.UnitX.RotateAbout(radial, hand * Num.Rad(45));
                Add($"Roller_{tag}_{i}", P(R, $"Mecanum_Wheel_96mm_{tag}"), Cyl(center - axis * 20, axis, 10, 40), Math.PI * 100 * 40, C(10, axis, center - axis * 20));
            }
        }
        Add("ArmBearing", P(R, "Arm"), Cyl(new(10, -140, 230), Vec3.UnitX, 8, 20), Math.PI * (64 - 17.64) * 20,
            C(8, Vec3.UnitX, new(10, -140, 230)), C(4.2, Vec3.UnitX, new(10, -140, 230)));
        Add("ArmBeam", P(R, "Arm"), Box(new(12, -132, 222), new(28, 168, 238)), 16 * 300 * 16);
        Json.Save(Path.Combine(ex, "parts.json"), cad);
        // a second robot: the same one with a turret
        var plain = cad.Parts.ToList();
        Add("RingGear", P(R, "Turret v1"), Cyl(new(0, 40, 260), Vec3.UnitZ, 60, 10), Math.PI * 3600 * 10, C(60, Vec3.UnitZ, new(0, 40, 260)));
        Add("SidePlates", P(R, "Turret v1"), Box(new(-40, -30, 270), new(40, 110, 330)), 80 * 140 * 60);
        Add("Flywheel", P(R, "Turret v1"), Cyl(new(-20, -20, 310), Vec3.UnitX, 35, 40), Math.PI * 1225 * 40, C(35, Vec3.UnitX, new(-20, -20, 310)));
        var turretCad = new ExtractResult { Source = "selftest", Folder = ex, Parts = cad.Parts };
        // and a third: the same turret under names that say nothing
        cad.Parts = plain.ToList();
        Add("Part14", P(R, "Upper v3"), Cyl(new(0, 40, 260), Vec3.UnitZ, 60, 10), Math.PI * 3600 * 10, C(60, Vec3.UnitZ, new(0, 40, 260)));
        Add("Part15", P(R, "Upper v3"), Box(new(-40, -30, 270), new(40, 110, 330)), 80 * 140 * 60);
        Add("Part16", P(R), Cyl(new(-20, -20, 310), Vec3.UnitX, 35, 40), Math.PI * 1225 * 40, C(35, Vec3.UnitX, new(-20, -20, 310)));
        var oddCad = new ExtractResult { Source = "selftest", Folder = ex, Parts = cad.Parts };
        cad.Parts = plain;

        var log = new List<string>();
        var analyzer = new Analyzer(cad, log.Add);
        var cfg = analyzer.MakeConfig(Path.Combine(dir, "selftest.step"), "Self Test Bot", dir);
        var b = new Builder(cfg, cad, log.Add);
        b.Build();
        var t = new RobotTests(b, cfg);
        t.RunAll();
        var folder = b.Write();
        var check = GameFolder.Check(folder);
        Report.Write(Path.Combine(dir, "report.md"), cfg, b, t, check, folder);

        RobotConfig asked = cfg;
        RobotConfig Fresh(string front = "auto") => new Analyzer(cad, log.Add).MakeConfig(Path.Combine(dir, "selftest.step"), "Self Test Bot", dir, front);
        string Show(RobotConfig c) { var m = c.Mechanisms; return $"{m.Shooters} {(m.FlipBar ? "bar" : "-")} {c.ForwardAxis} {m.Pickup} {m.ShooterKind} {m.Shoot} {m.Turret} {(c.Drive.Wheels.All(w => w.Mecanum) ? "mecanum" : "plain")}"; }
        string Answers(params string[] given) // typed answers, one per question
        {
            var opts = new Dictionary<string, string>();
            Questions.Ask(opts, new StringReader(string.Join("\n", given) + "\n"), new(), analyze: Fresh);
            return Show(asked = Questions.Apply(Fresh(), opts, Fresh));
        }
        string Flags(params string[] given) // flag, value, flag, value…
        {
            var opts = given.Chunk(2).ToDictionary(p => p[0], p => p[1]);
            try { Questions.CheckFlags(opts); } catch (InvalidDataException) { return "refused"; }
            return Show(asked = Questions.Apply(Fresh(), opts, Fresh));
        }
        Mechanisms.Plan PlanOf(string shooters, string shoot = "front", Action<MechanismsConfig>? more = null)
        {
            var c = Fresh(); c.Mechanisms.Shooters = shooters; c.Mechanisms.Shoot = shoot; more?.Invoke(c.Mechanisms);
            var x = new Builder(c, cad, log.Add); x.Build(); x.Urdf();
            return x.Mech!;
        }
        string Again() // a saved robot, Enter to everything
        {
            bool blocker = asked.Mechanisms.Blocker;
            var kept = Json.Load<RobotConfig>(SaveAsked());
            var opts = new Dictionary<string, string>();
            Questions.Ask(opts, new StringReader(""), Questions.Saved(kept), saved: true);
            var again = Questions.Apply(kept, opts, Fresh);
            return again.Mechanisms.Blocker == blocker ? Show(again) : "the blocker answer was lost";
        }
        int Old(string line) { var p = Path.Combine(dir, "old.config.json"); File.WriteAllText(p, "{" + line + "}"); return Json.Load<RobotConfig>(p).FileVersion; }
        string SaveAsked() { var p = Path.Combine(dir, "asked.config.json"); Json.Save(p, asked); return p; }
        string Urdf(string shooters, string shoot = "front", string turret = "none", string aim = "auto")
        {
            var from = shoot == "turret" ? turretCad : cad;
            var c = new Analyzer(from, log.Add).MakeConfig(Path.Combine(dir, "selftest.step"), "Self Test Bot", dir);
            c.Mechanisms.Shooters = shooters; c.Mechanisms.Shoot = shoot; c.Mechanisms.Turret = turret; c.Mechanisms.TurretAim = aim;
            var x = new Builder(c, from, log.Add); x.Build();
            return x.Urdf();
        }
        MechanismsConfig Site(params string[] more) // a turret and a dual shooter, for the website
        {
            var flags = new[] { "target", "website", "shooter", "dual" }.Concat(more.Contains("turret") ? more : new[] { "turret", "360" }.Concat(more)).ToArray();
            Flags(flags);
            return asked.ForGame();
        }
        string SiteUrdf(string target = "website")
        {
            var c = new Analyzer(turretCad, log.Add).MakeConfig(Path.Combine(dir, "selftest.step"), "Self Test Bot", dir);
            (c.Target, c.Mechanisms.Shooters, c.Mechanisms.Turret) = (target, "dual", "360");
            var x = new Builder(c, turretCad, log.Add); x.Build();
            return x.Urdf();
        }
        // the part question on the robot with odd names: typed answers after the seven questions, or flags
        string Parts(string typed, params string[] flags)
        {
            var c = new Analyzer(oddCad, log.Add).MakeConfig(Path.Combine(dir, "selftest.step"), "Self Test Bot", dir);
            var opts = flags.Chunk(2).ToDictionary(p => p[0], p => p[1]);
            var typing = new StringReader(typed);
            if (flags.Length == 0) opts = new() { ["asked"] = "", ["shoot"] = "turret", ["turret"] = "360" };
            try
            {
                Questions.CheckFlags(opts);
                c = Questions.Apply(c, opts, _ => c);
                var picker = new PartPicker(c, oddCad);
                picker.Run(opts, typing);
            }
            catch (InvalidDataException) { return "refused"; }
            return $"{string.Join("+", c.Mechanisms.TurretGroups.Select(g => g.Split('/').Last()))} {(c.Mechanisms.TurretPivotMm == null ? "-" : $"{c.Mechanisms.TurretPivotMm[0]:0},{c.Mechanisms.TurretPivotMm[1]:0}")} {c.Mechanisms.TurretRestDegrees:0}";
        }
        string Number(string name) // its number in the list
        {
            var c = new Analyzer(oddCad, log.Add).MakeConfig(Path.Combine(dir, "selftest.step"), "Self Test Bot", dir);
            return (new PartPicker(c, oddCad).Choices().FindIndex(i => i.Name == name) + 1).ToString();
        }
        // a panel on two tall slides, held by guides, on a robot whose own name says "shooter"; and two flywheels side by side
        var before = cad.Parts;
        cad.Parts = plain.Where(p => p.Label != "x").ToList();
        Add("Lift slide L", P(R), Box(new(-90, 178, 60), new(-70, 184, 360)), 20 * 6 * 300);
        Add("Lift slide R", P(R), Box(new(70, 178, 60), new(90, 184, 360)), 20 * 6 * 300);
        Add("Slide guide", P(R), Box(new(-92, 176, 220), new(-68, 186, 240)), 5000);
        Add("Honeycomb board", P(R), Box(new(-150, 184, 270), new(150, 187, 360)), 300 * 3 * 90);
        Add("Flywheel A", P(R), Cyl(new(-90, 0, 250), Vec3.UnitX, 38, 46), 200000);
        Add("Flywheel B", P(R), Cyl(new(55, 0, 250), Vec3.UnitX, 38, 33), 150000);
        // the same robot with its left motors on one "motor plate assembly", a standoff named after a motor, and one wheel's rollers mirrored
        var plated = new ExtractResult { Source = "selftest", Folder = ex, Parts = plain.Select(Json.Copy).ToList() };
        foreach (var p in plated.Parts)
        {
            if (p.Label is "MotorCan_FL" or "MotorCan_BL") p.Path = new() { R, "Left pod", "motor plate assembly v1", p.Path[^1] };
            if (p.Label.StartsWith("Roller_FL")) foreach (var cyl in p.Cylinders) cyl.Axis[0] = -cyl.Axis[0];
        }
        RobotConfig platedCfg = new Analyzer(plated, log.Add).MakeConfig(Path.Combine(dir, "selftest.step"), "Self Test Bot", dir);
        var platedBuild = new Builder(platedCfg, plated, log.Add); platedBuild.Build();
        var platedTests = new RobotTests(platedBuild, platedCfg); platedTests.RunAll();
        var wallCad = new ExtractResult { Source = "selftest", Folder = ex, Parts = cad.Parts };
        cad.Parts = before;
        RobotConfig Wall(string target, bool blocker = true)
        {
            var c = new Analyzer(wallCad, log.Add).MakeConfig(Path.Combine(dir, "selftest.step"), "Self Test Bot", dir);
            (c.Target, c.Mechanisms.Shooters, c.Mechanisms.Shoot, c.Mechanisms.Blocker) = (target, "dual", "front", blocker);
            return c;
        }
        string WallUrdf(string target, bool blocker = true) { var x = new Builder(Wall(target, blocker), wallCad, log.Add); x.Build(); return x.Urdf(); }
        // two arms on a shaft that the side plates hold, a roller between them, and a stop in front of the hinge
        cad.Parts = plain.ToList();
        foreach (var (name, x) in new[] { ("Bar arm L", -120.0), ("Bar arm R", 114.0) })
            Add(name, P(R), Box(new(x, 175, 190), new(x + 6, 185, 300)), 6000, C(4, Vec3.UnitX, new(x, 180, 200)), C(4, Vec3.UnitX, new(x, 180, 290)));
        Add("Hinge shaft", P(R), Cyl(new(-150, 180, 200), Vec3.UnitX, 4, 300), 15000, C(4, Vec3.UnitX, new(-150, 180, 200)));
        Add("Flap roller", P(R), Cyl(new(-110, 180, 290), Vec3.UnitX, 30, 220), 60000, C(30, Vec3.UnitX, new(-110, 180, 290)));
        Add("Servo for bar", P(R), Box(new(-140, 100, 200), new(-120, 140, 240)), 30000);
        Add("Hard stop", P(R), Cyl(new(-122, 205, 194), Vec3.UnitX, 5, 10), 800, C(5, Vec3.UnitX, new(-122, 205, 194)));
        var barCad = new ExtractResult { Source = "selftest", Folder = ex, Parts = cad.Parts };
        cad.Parts = before;
        // the same bar as one round part that isn't named a roller, run by a belt from the hinge; a second belt goes down to a motor
        cad.Parts = barCad.Parts.Where(p => p.Label != "Flap roller").ToList();
        Add("Intake bar", P(R), Cyl(new(-90, 180, 290), Vec3.UnitX, 60, 180), 60000, C(4, Vec3.UnitX, new(-90, 180, 290)));
        Add("Belt pulley top", P(R), Cyl(new(95, 180, 290), Vec3.UnitX, 15, 8), 3000, C(4, Vec3.UnitX, new(95, 180, 290)));
        Add("Belt pulley hinge", P(R), Cyl(new(95, 180, 200), Vec3.UnitX, 15, 8), 3000, C(4, Vec3.UnitX, new(95, 180, 200)));
        Add("Drive belt up", P(R), Box(new(96, 165, 185), new(102, 195, 305)), 4000, C(12, Vec3.UnitX, new(96, 180, 200)), C(12, Vec3.UnitX, new(96, 180, 290)));
        Add("Drive belt down", P(R), Box(new(80, 165, 105), new(86, 195, 215)), 4000, C(12, Vec3.UnitX, new(80, 180, 200)), C(12, Vec3.UnitX, new(80, 180, 120)));
        var beltCad = new ExtractResult { Source = "selftest", Folder = ex, Parts = cad.Parts };
        var beltCfg = new Analyzer(beltCad, log.Add).MakeConfig(Path.Combine(dir, "selftest.step"), "Self Test Bot", dir); beltCfg.Target = "offline";
        var beltBuild = new Builder(beltCfg, beltCad, log.Add); beltBuild.Build(); beltBuild.Urdf();
        string beltMoves = string.Join(",", beltCfg.Mechanisms.FlipBarGroups.Select(g => g.Split('/').Last()).OrderBy(x => x, StringComparer.Ordinal));
        // a catapult's tray, and a plus-shaped carousel turned 45 degrees from the robot
        cad.Parts = plain.ToList();
        Add("Catapult tray", P(R, "Catapult"), Box(new(-148, 56, 116), new(148, 134, 162)), 90000);
        var trayCad = new ExtractResult { Source = "selftest", Folder = ex, Parts = cad.Parts };
        cad.Parts = plain.ToList();
        Add("Four-pocket carousel", P(R), new Mesh { V = Box(new(-90, -3, 128), new(90, 3, 180)).V.Concat(Box(new(-3, -90, 128), new(3, 90, 180)).V).ToList() }, 60000, C(4, Vec3.UnitZ, new(0, 0, 128)));
        var wheelCad = new ExtractResult { Source = "selftest", Folder = ex, Parts = cad.Parts };
        cad.Parts = before;
        string Held(ExtractResult c, string kind, string shooters = "single")
        {
            var k = new Analyzer(c, log.Add).MakeConfig(Path.Combine(dir, "selftest.step"), "Self Test Bot", dir);
            (k.Target, k.Mechanisms.ShooterKind, k.Mechanisms.Shooters, k.Mechanisms.Pickup, k.Mechanisms.Shoot) = ("offline", kind, shooters, "front", "front");
            var x = new Builder(k, c, log.Add); x.Build(); x.Urdf();
            return x.Mech!.PocketsAre == "" ? "" : string.Join(";", x.Mech.HoldPath.Select(p => $"{Math.Round(p.X)} {Math.Round(p.Z)}"));
        }
        string inTray = Held(trayCad, "catapult"), inWheel = Held(wheelCad, "flywheel");
        // a box with no lid, 200 mm high, next to a low plate and a thin post: a piece over the box or on the plate is out in the open
        List<Vec3> Kept(out List<int> open, params Vec3[] at)
        {
            var tub = new List<Vec3>();
            foreach (var (a, b) in new (Vec3, Vec3)[] { (new(-150, 0, -200), new(150, 5, 200)), (new(-150, 0, -200), new(-145, 200, 60)), (new(145, 0, -200), new(150, 200, 60)), (new(-150, 0, -200), new(150, 200, -195)), (new(-150, 0, 55), new(150, 200, 60)), (new(-3, 0, -140), new(3, 400, -134)) })
                tub.AddRange(Box(a, b).V);
            var path = at.ToList();
            open = HoldPath.KeepInside(tub, new(-150, 0, -200), new(150, 400, 200), path, path.Count, "front");
            return path;
        }
        var poking = Kept(out _, new Vec3(130, 60, -60)); // halfway through a wall
        var bare = new List<Vec3> { new(0, 60, 0), new(0, 60, 80) }; // on a bare plate nothing hides them, and it says so
        var bareOpen = HoldPath.KeepInside(Box(new(-150, 0, -200), new(150, 5, 200)).V, new(-150, 0, -200), new(150, 400, 200), bare, 2, "front");
        // a box so full of posts that no ball fits between them: in among them is still inside
        var posts = new List<Vec3>();
        for (int px = -140; px <= 140; px += 40) for (int pz = -190; pz <= 190; pz += 40) posts.AddRange(Box(new(px - 5, 0, pz - 5), new(px + 5, 200, pz + 5)).V);
        var crowded = new List<Vec3> { new(0, 300, 0), new(0, 60, 230) };
        var crowdedOpen = HoldPath.KeepInside(posts, new(-150, 0, -200), new(150, 300, 250), crowded, 2, "front");
        var keptIn = Kept(out var keptOpen, new(60, 340, -60), new(-60, 45, 0), new(0, 45, 150));
        // a hood: a thin plate that stands up, then leans along +X or -X (robot frame)
        List<Vec3> HoodPlate(int lean)
        {
            Vec3[] at = { new(0, 0, 200), new(0, 0, 240), new(lean * 12, 0, 270), new(lean * 30, 0, 300) };
            var v = new List<Vec3>();
            foreach (double off in new[] { 0.0, 3.0 })
                for (int i = 0; i + 1 < at.Length; i++)
                {
                    Vec3 o = new(off, 0, 0), w = new(0, 80, 0), a = at[i] + o, b2 = at[i + 1] + o;
                    v.AddRange(new[] { a, a + w, b2, a + w, b2 + w, b2 });
                }
            return v;
        }
        // a shooter on the left of the robot, with a hood that leans back or with none (this robot's front is +Y, so left is -X)
        string Way(bool hood, string? typed = null, string? flag = null)
        {
            cad.Parts = plain.ToList();
            Add("Shooter wheel", P(R, "Shooter"), Cyl(new(-150, 0, 300), Vec3.UnitX, 38, 40), 200000);
            if (hood) Add("Shooter hood", P(R, "Shooter"), new Mesh { V = HoodPlate(-1).Select(p => new Vec3(-p.Y - 100, p.X, p.Z)).ToList() }, 90000);
            var c = new Analyzer(cad, log.Add).MakeConfig(Path.Combine(dir, "selftest.step"), "Self Test Bot", dir);
            c.Target = "offline";
            var opts = new Dictionary<string, string>();
            if (typed != null) opts["asked"] = "";
            if (flag != null) opts["shoot"] = flag;
            c = Questions.Apply(c, opts, _ => c);
            new PartPicker(c, cad).Run(opts, new StringReader(typed ?? ""));
            cad.Parts = before;
            return $"{c.Mechanisms.Shoot} {c.Mechanisms.ShootSure}";
        }
        // six small wheels in a row at one end of a robot whose part names say nothing (0: no row, 2: a row at both ends)
        string Front(int end, string? flag = null)
        {
            cad.Parts = plain.ToList();
            foreach (int e in end == 2 ? new[] { 1, -1 } : end == 0 ? Array.Empty<int>() : new[] { end })
                for (int i = 0; i < 6; i++)
                {
                    var at = new Vec3(-105 + 40 * i, e * 230, 88);
                    Add($"TTB-0010{(i < 3 ? "-LH" : "-RH")}:{i + 1}", P(R), Cyl(at, Vec3.UnitX, 24, 12), Math.PI * 576 * 12, C(24, Vec3.UnitX, at));
                }
            var c = Fresh();
            if (flag != null) c = Questions.Apply(c, new() { ["front"] = flag }, Fresh);
            cad.Parts = before;
            return $"{c.ForwardAxis} {c.FrontSure}";
        }
        // an open box to hold pieces, 200 mm wide, with a shooter wheel at its back
        Mechanisms.Plan Hopper()
        {
            cad.Parts = plain.Where(p => !p.Label.StartsWith("Arm")).ToList();
            foreach (var (name, a, z) in new[] { ("Hopper wall L", new Vec3(-103, -100, 100), new Vec3(-100, 100, 260)), ("Hopper wall R", new Vec3(100, -100, 100), new Vec3(103, 100, 260)),
                ("Hopper wall F", new Vec3(-100, 100, 100), new Vec3(100, 103, 260)), ("Hopper wall B", new Vec3(-100, -103, 100), new Vec3(100, -100, 260)) }) Add(name, P(R), Box(a, z), 90000);
            Add("Shooter wheel", P(R, "Shooter"), Cyl(new(-20, -150, 230), Vec3.UnitX, 38, 40), 200000);
            var c = new Analyzer(cad, log.Add).MakeConfig(Path.Combine(dir, "selftest.step"), "Self Test Bot", dir);
            c.Target = "offline";
            var x = new Builder(c, cad, log.Add); x.Build(); x.Urdf();
            cad.Parts = before;
            return x.Mech!;
        }
        var hopper = Hopper();
        RobotConfig BarBot(string target = "offline") { var c = new Analyzer(barCad, log.Add).MakeConfig(Path.Combine(dir, "selftest.step"), "Self Test Bot", dir); c.Target = target; return c; }
        Builder BarBuild(RobotConfig c) { var x = new Builder(c, barCad, log.Add); x.Build(); return x; }
        var barCfg = BarBot();
        var barBuild = BarBuild(barCfg);
        var picked = BarBot(); picked.Mechanisms.FlipBarGroups = new();
        new PartPicker(picked, barCad).Run(new() { ["flipbar-parts"] = "Bar arm L;Bar arm R", ["flipbar-degrees"] = "120" }, new StringReader(""));
        var expect = new List<(string, bool)>
        {
            ("four wheels found", cfg.Drive.Wheels.Count == 4),
            ("wheel names", string.Join(",", cfg.Drive.Wheels.Select(w => w.Position)) == "frontleft,frontright,backleft,backright"),
            ("all mecanum, X pattern", cfg.Drive.Wheels.All(w => w.Mecanum) && cfg.Drive.Wheels.Select(w => w.RollerHand).SequenceEqual(new[] { "right", "left", "left", "right" })),
            ("a motor on each wheel axle", cfg.Drive.Wheels.All(w => w.MotorCoupling.StartsWith("direct"))),
            ("arm joint found on the shaft", cfg.Joints.Count == 1 && cfg.Joints[0].Enabled && Math.Abs(cfg.Joints[0].Axis[0]) > 0.99),
            ("an intake roller spins, so it isn't a joint to swing, but arms and claws are", !Analyzer.IsDrivenJoint("intake_roller") && !Analyzer.IsDrivenJoint("Intake Spinner") && new[] { "arm", "intake", "Intake roller arm", "claw", "flip down roller bar" }.All(Analyzer.IsDrivenJoint)),
            ("arm sweep stops at the base plate", cfg.Joints.Count == 1 && Math.Min(Math.Abs(cfg.Joints[0].Lower ?? 180), Math.Abs(cfg.Joints[0].Upper ?? 180)) < 60),
            ("questions: Enter gives a single shooter with a pollen intake", Answers("2") is "single - +Y front flywheel front none mecanum"),
            ("questions: the answers are used", Answers("2", "2", "2", "2", "", "3", "2", "3", "180", "3") is "dual bar +Y back catapult turret -90..90 plain" && asked.Mechanisms.Blocker),
            ("questions: Enter keeps saved answers", Again() is "dual bar +Y back catapult turret -90..90 plain"),
            ("questions: turning the front moves the wheels", Answers("2", "1", "", "", "5", "2", "", "2") is "single - -Y front flywheel turret 360 mecanum" && asked.Drive.Wheels.Count == 4),
            ("questions: a front along the up axis is ignored", Answers("2", "1", "1", "1", "6") is "single - +Y front flywheel front none mecanum"),
            ("questions: no shooter, no intake", Answers("2", "", "", "", "", "6", "3") is "single - +Y none flywheel none none mecanum"),
            ("questions: a wrong answer is asked again", Answers("2", "7", "x", "2") is "dual - +Y front flywheel front none mecanum"),
            ("flags do the same", Flags("shooter", "dual", "flipbar", "yes", "intake", "back", "shooter-kind", "catapult", "turret", "-90..45", "wheels", "plain") is "dual bar +Y back catapult turret -90..45 plain"),
            ("blocker: the flag works, and it is no unless somebody says so", Flags("blocker", "yes") is not "refused" && asked.Mechanisms.Blocker && Flags("flipbar", "yes") is not "refused" && !asked.Mechanisms.Blocker && Flags("blocker", "up") is "refused"),
            ("motors: two on one motor plate are two motors", platedCfg.Drive.Wheels.Select(w => w.MotorGroup.Split('/').Last()).SequenceEqual(new[] { "goBILDA_5203_Motor_FL", "goBILDA_5203_Motor_FR", "goBILDA_5203_Motor_BL", "goBILDA_5203_Motor_BR" })),
            ("wheels drawn the wrong way round are a warning, not a failure", platedCfg.Drive.Wheels[0].RollerHand == "left" && platedTests.Results.All(t => t.Verdict != Verdict.Fail) && platedTests.Results.Any(t => t.Name.Contains("X pattern") && t.Verdict == Verdict.Warn)),
            ("blocker: the slides and the panel on them are found, but not the guide", Wall("offline").Mechanisms is { BlockerTravelMm: 160 } wm && string.Join(",", wm.BlockerGroups.Select(g => g.Split('/').Last()).OrderBy(x => x, StringComparer.Ordinal)) == "Honeycomb board,Lift slide L,Lift slide R"),
            ("blocker: it slides offline, and is left alone on the website or without one", WallUrdf("offline") is var wu && wu.Contains("<blocker link=\"unitycomp_0\"") && wu.Contains("travel=\"160\"") && wu.Contains("name=\"blocker\" index=\"7\"") && !WallUrdf("website").Contains("blocker") && !WallUrdf("offline", false).Contains("blocker")),
            ("flip-down bar: the arms, the roller on them, the hinge and the stop are found", barCfg.Mechanisms is { FlipBar: true, FlipBarSide: "front", FlipBarDegrees: > 60 and < 95 } bm && bm.FlipBarGroups.Count == 3 && bm.FlipBarGroups.Any(g => g.EndsWith("Flap roller")) && Math.Abs(bm.FlipBarPivotMm![1] - 180) < 0.1 && Math.Abs(bm.FlipBarPivotMm[2] - 200) < 0.1),
            ("flip-down bar: it swings offline, and is left alone on the website or without one", barBuild.Urdf() is var bu && bu.Contains("<flipbar link=\"unitycomp_0\"") && bu.Contains("side=\"front\"") && bu.Contains("rollers=\"0 ") && barBuild.Bar!.Rollers.Count == 1 && !BarBuild(BarBot("website")).Urdf().Contains("flipbar") && !WallUrdf("offline").Contains("flipbar")),
            ("flip-down bar: swinging takes its end forward and down", FlipBar.Swung(new(0, 0, 100), Vec3.Zero, "front", 90) is { X: > 99, Z: < 1 } && FlipBar.Swung(new(0, 0, 100), Vec3.Zero, "back", 90) is { X: < -99 } && FlipBar.Swung(new(0, 0, 100), Vec3.Zero, "left", 90) is { Y: > 99 }),
            ("flip-down bar: parts and degrees can be chosen, and wrong ones are refused", picked.Mechanisms is { FlipBarDegrees: 120, FlipBarGroups.Count: 3 } && Flags("flipbar-degrees", "500") is "refused" && Flags("flipbar", "no", "flipbar-degrees", "90") is "refused"),
            ("flip-down bar: the belt and pulleys on it swing too, but not the belt down to a motor", beltMoves is "Bar arm L,Bar arm R,Belt pulley hinge,Belt pulley top,Drive belt up,Intake bar"),
            ("flip-down bar: a round bar pushes pieces like a roller, whatever its name", beltBuild.Bar is { Rollers.Count: 1 } bb && Math.Abs(bb.Rollers[0].Radius - 60) < 1),
            ("a catapult holds its pieces side by side in the tray, and a flywheel robot doesn't", inTray.Split(';') is { Length: 4 } ts && ts.Select(t => t.Split(' ')[1]).Distinct().Count() == 1 && ts.Select(t => int.Parse(t.Split(' ')[0])).OrderBy(x => x).SequenceEqual(new[] { -111, -37, 37, 111 }) && Held(trayCad, "flywheel") == ""),
            ("the way it shoots: the top of the hood decides, not the side the shooter sits on", ShootWay.Leans(HoodPlate(-1)) is "back" && ShootWay.Leans(HoodPlate(1)) is "front" && ShootWay.Leans(HoodPlate(0)) is null),
            ("the front: a row of small wheels shows it when no name does, and without one it is a guess that warns", Front(1) is "+Y True" && Front(-1) is "-Y True" && Front(0) is "+Y False" && Front(2) is "+Y False" && Front(0, "+Y") is "+Y True" && Front(0, "-Y") is "-Y True"),
            ("the way it shoots: a hood makes it sure, and without one it is a guess that asks or warns", Way(true) is "back True" && Way(false) is "left False" && Way(false, "2") is "back True" && Way(false, null, "right") is "right True"),
            ("held pieces: with no channel they sit in the hopper, all of them apart", hopper.FoundSpace && !hopper.FoundChannel && hopper.HoldPath.Count == 4 && hopper.HoldPath.All(p => Math.Abs(p.X) < 95 && Math.Abs(p.Z) < 95 && p.Y > 135) && Enumerable.Range(0, 4).All(i => Enumerable.Range(0, i).All(j => (hopper.HoldPath[i] - hopper.HoldPath[j]).Length >= 71.9))),
            ("held pieces: one out in the open moves inside, straight down if it can, and the others stay", poking[0].X <= 120 && keptOpen.Count == 0 && keptIn[0] is { X: 60, Z: -60, Y: > 35 and < 190 } && keptIn[1] == new Vec3(-60, 45, 0)
                && keptIn[2] is { Z: < 30, Y: < 180 } && Enumerable.Range(0, 3).All(i => Enumerable.Range(0, i).All(j => (keptIn[i] - keptIn[j]).Length >= 71.9))),
            ("held pieces: with no room for a ball they go in among the parts, and a bare plate that can't hide them is a warning", crowdedOpen.Count == 0 && crowded.All(q => q.Y < 200 && q.Z < 200) && (crowded[0] - crowded[1]).Length >= 71.9 && bareOpen.Count == 2),
            ("held pieces: the team's own places are used, and wrong ones are refused", PlanOf("single", "front", m => m.HeldMm = Questions.Held("60,10,130;0,0,130;-60,0,130;-120,0,130")) is { OwnPlaces: true, Problems.Count: 0 } ow && (ow.HoldPath[0] - new Vec3(10, 130, 60)).Length < 0.01
                && PlanOf("single", "front", m => m.HeldMm = Questions.Held("60,10,130")).Problems.Count == 1 && Flags("held", "1,2") is "refused" && Questions.Held("auto") is null),
            ("a carousel holds one piece in each pocket, between its walls", inWheel.Split(';') is { Length: 4 } ws4 && ws4.Select(t => t.Split(' ').Select(int.Parse).ToArray()).All(c => Math.Abs(c[0]) is > 35 and < 70 && Math.Abs(c[1]) is > 35 and < 70) && Held(wheelCad, "flywheel", "dual") == ""),
            ("a slide's pinion isn't a joint", !Analyzer.IsDrivenJoint("Slide pinion") && !Analyzer.IsDrivenJoint("Bar arm gear") && Analyzer.IsDrivenJoint("Slide out frame")),
            ("dual: each lane shoots from its own flywheel, nectar from the wide one", wu.Contains("<origin xyz=\"67 ") && wu.Contains("<origin xyz=\"-71.5 ")),
            ("older flags still work", Flags("shooter", "dual", "pickup", "left", "shoot", "turret") is "dual - +Y left flywheel turret 360 mecanum"),
            ("flags that disagree are refused", Flags("turret", "360", "shoot", "back") is "refused" && Flags("turret", "0") is "refused" && Flags("wheels", "omni") is "refused"),
            ("turret ranges", Questions.TurretRange("270") is "-135..135" && Questions.TurretRange("-90 to 45") is "-90..45" && Questions.TurretRange("-180..180") is "360" && Questions.TurretRange("400") is null),
            ("4 pieces at most", PlanOf("single", more: m => m.Holds = 9) is { Pollen: 4, Nectar: 0 } && PlanOf("dual") is { Pollen: 3, Nectar: 1 }),
            ("a turret shoots one way, unless the game aims", PlanOf("single", "turret") is { Side: "front", ShotPush: > 0 } && PlanOf("single", "turret", m => m.Turret = "90..270") is { Side: "back" } && PlanOf("single", "turret", m => m.TurretAim = "game") is { ShotPush: < 0 }),
            ("a catapult's higher shot still scores", PlanOf("single", more: m => m.ShooterKind = "catapult") is var cat && cat.ShotAngle > PlanOf("single").ShotAngle && new[] { 0.93, 1.03, 1.13 }.All(d => Mechanisms.Scores(d, cat.LaunchHeightM, cat.ShotSpeed, cat.ShotAngle, out _))),
            ("single shooter takes pollen only", Urdf("single") is var one && one.Contains("pieces=\"Pollen\"") && !one.Contains("Nectar\"")),
            ("dual shooter adds a nectar store and shooter", Urdf("dual") is var two && two.Contains("pieces=\"Pollen\"") && two.Contains("pieces=\"Nectar\"") && two.Contains("name=\"nectarShooter\" index=\"6\"")),
            ("the turret, its middle and the way it faces are found", new Analyzer(turretCad, log.Add).MakeConfig(Path.Combine(dir, "selftest.step"), "Self Test Bot", dir).Mechanisms is { TurretGroups: ["SelfTestBot/Turret v1"], TurretPivotMm: [0, 40, _], TurretRestDegrees: 180 }),
            ("a turret can turn, all the way or between its stops", Urdf("single", "turret", "360") is var full && full.Contains("rest=\"180\" lower=\"\" upper=\"\"") && full.Contains("name=\"turret\" index=\"6\"") && Urdf("dual", "turret", "-90..45") is var part && part.Contains("lower=\"-90\" upper=\"45\"") && part.Contains("name=\"turret\" index=\"7\"")),
            ("which parts turn: picked by number", Parts($"{Number("Upper v3")},{Number("Part16")}\n2\n") is "Upper v3+Part16 0,40 180"),
            ("which parts turn: a wrong number is asked again, Enter means can't tell", Parts($"99\nx\n{Number("Upper v3")}\n\n") is "Upper v3 0,40 0" && Parts("\n") is " - 0"),
            ("which parts turn: flags", Parts("", "turret-parts", "upper v3;Part16", "turret-faces", "back") is "Upper v3+Part16 0,40 180" && Parts("", "turret-parts", "no such part") is "refused" && Parts("", "turret-parts", "Upper v3", "shoot", "left") is "refused"),
            ("which parts turn: wheels aren't in the list", Number("Mecanum_Wheel_96mm_FL") is "0" && Number("Chassis") is not "0"),
            ("a dual holds 4 in any mix", Urdf("dual") is var mix && System.Text.RegularExpressions.Regex.Matches(mix, "shared=\"4\"").Count == 2 && !Urdf("single").Contains("shared")),
            ("a fixed shooter has nothing that turns", !Urdf("single").Contains("<turret") && !Urdf("single", "turret", "360", "front").Contains("<turret")),
            ("file version: v1 unless v0 is chosen, and the robot file says which", Answers() is "single - +Y front flywheel front none mecanum" && asked.FileVersion == 1 && Fresh().FileVersion == 1 && SiteUrdf().Contains("<robot name=\"Self Test Bot\" fileVersion=\"0\">") && GameFolder.VersionOf(folder) is "v1"),
            ("file version: older configs and flags still work", Old("\"target\": \"website\"") is 0 && Old("\"target\": \"offline\"") is 1 && Old("\"target\": \"\"") is 1 && Old("") is 1 && Old("\"fileVersion\": 0") is 0 && Flags("target", "website") != "refused" && asked.FileVersion == 0
                && Flags("file-version", "1") != "refused" && asked.FileVersion == 1 && Flags("file-version", "v3") is "refused" && Flags("file-version", "2") != "refused" && asked.FileVersion == 2 && !File.ReadAllText(SaveAsked()).Contains("\"target\"")),
            ("website: fewer questions, Enter to all", Answers("3") is "single - +Y front flywheel front none mecanum" && asked.IsV0),
            ("website: the answers are used", Answers("3", "", "3", "2", "4", "3") is "single - +Y back catapult front none plain" && asked.ForGame().Shoot == "left"),
            ("website: Enter keeps saved answers", Again() is "single - +Y back catapult front none plain" && asked.ForGame().Shoot == "left"),
            ("website: a turret and a dual shooter become one shooter that shoots one way", Site() is { Shooters: "single", Shoot: "front", Turret: "none" } && asked.Mechanisms is { Shooters: "dual", Shoot: "turret" } && Questions.WebsiteNotes(asked).Count == 4),
            ("website: the way it shoots can be chosen, or follows the turret's range", Site("website-shoot", "right").Shoot is "right" && Site("turret", "90..270").Shoot is "back"),
            ("website: nothing its game doesn't know", SiteUrdf() is var web && web.Contains("name=\"shooter\" index=\"5\"") && !new[] { "<turret", "hold_path", "pieces=", "shared=", "nectar", "<motor name=\"turret\"", "<!--" }.Any(x => web.Contains(x, StringComparison.OrdinalIgnoreCase))),
            ("offline still gets the turret and the dual shooter", SiteUrdf("offline") is var off && off.Contains("<turret") && off.Contains("nectarShooter") && off.Contains("hold_path")),
            ("no failed tests", t.Results.All(r => r.Verdict != Verdict.Fail)),
            ("website folder check passes", check.Ok && check.Wheels == 4),
        };
        expect.AddRange(UrdfSelfTest.Run(dir));
        foreach (var (name, ok) in expect) Console.WriteLine($"  [{(ok ? "PASS" : "FAIL")}] {name}");
        foreach (var r in t.Results.Where(r => r.Verdict == Verdict.Fail)) Console.WriteLine($"     failed: {r.Area}: {r.Name} — {r.Detail}");
        Console.WriteLine($"Self-test output: {dir}");
        return expect.All(e => e.Item2) ? 0 : 2;
    }

    static CadCylinder C(double r, Vec3 axis, Vec3 p) => new() { Radius = r, Axis = axis.ToArray(6), Point = p.ToArray(6), Area = 2 * Math.PI * r * 10 };

    public static Mesh Box(Vec3 a, Vec3 b)
    {
        var m = new Mesh();
        Vec3[] c = { new(a.X, a.Y, a.Z), new(b.X, a.Y, a.Z), new(b.X, b.Y, a.Z), new(a.X, b.Y, a.Z), new(a.X, a.Y, b.Z), new(b.X, a.Y, b.Z), new(b.X, b.Y, b.Z), new(a.X, b.Y, b.Z) };
        int[][] f = { new[] { 0, 2, 1, 0, 3, 2 }, new[] { 4, 5, 6, 4, 6, 7 }, new[] { 0, 1, 5, 0, 5, 4 }, new[] { 1, 2, 6, 1, 6, 5 }, new[] { 2, 3, 7, 2, 7, 6 }, new[] { 3, 0, 4, 3, 4, 7 } };
        foreach (var face in f) foreach (var i in face) m.V.Add(c[i]);
        return m;
    }

    public static Mesh Cyl(Vec3 start, Vec3 axis, double r, double len, int seg = 24)
    {
        axis = axis.Normalized();
        var u = (Math.Abs(axis.X) < 0.9 ? Vec3.UnitX : Vec3.UnitY).Cross(axis).Normalized();
        var v = axis.Cross(u);
        var m = new Mesh();
        var end = start + axis * len;
        for (int i = 0; i < seg; i++)
        {
            double a0 = 2 * Math.PI * i / seg, a1 = 2 * Math.PI * (i + 1) / seg;
            var p0 = (u * Math.Cos(a0) + v * Math.Sin(a0)) * r; var p1 = (u * Math.Cos(a1) + v * Math.Sin(a1)) * r;
            m.V.AddRange(new[] { start + p0, start + p1, end + p1 }); m.V.AddRange(new[] { start + p0, end + p1, end + p0 });
            m.V.AddRange(new[] { start, start + p1, start + p0 }); m.V.AddRange(new[] { end, end + p0, end + p1 });
        }
        return m;
    }
}
