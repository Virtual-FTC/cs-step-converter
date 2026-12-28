using System.Text;

namespace RobotImporter;

/// <summary>
/// Writes a made-up robot the way ACDC4Robot does (joint frames and meshes turned every which way, meshes in mm), then reads and builds it.
/// samples/test_urdf_bot is a copy of what it writes.
/// </summary>
public static class UrdfSelfTest
{
    sealed record Body(string Name, string Parent, string Type, Vec3 At, Vec3 Axis, double? Lower, double? Upper, params Mesh[] Solids);

    public static List<(string, bool)> Run(string dir)
    {
        var folder = Path.Combine(dir, "test_urdf_bot");
        var bodies = Robot();
        var urdf = Write(folder, bodies);
        var log = new List<string>();
        var work = Path.Combine(folder, "test_urdf_bot import");
        var cad = StepGeometry.Extract(urdf, Path.Combine(work, "extracted"), new RobotConfig(), log.Add);
        var cfg = new Analyzer(cad, log.Add).MakeConfig(urdf, "Test URDF Bot", work);
        var b = new Builder(cfg, cad, log.Add); b.Build();
        var t = new RobotTests(b, cfg); t.RunAll();
        var game = b.Write();
        var text = File.ReadAllText(Path.Combine(game, GameFolder.RobotFile));
        foreach (var r in t.Results.Where(r => r.Verdict == Verdict.Fail)) Console.WriteLine($"     failed: {r.Area}: {r.Name} — {r.Detail}");

        // every solid is back where it was drawn
        var drawn = bodies.SelectMany(x => x.Solids).Select(m => m.Bounds()).ToList();
        bool Placed() => drawn.Count == cad.Parts.Count && drawn.All(d => cad.Parts.Any(p => (p.Box.Min - d.Min).Length < 0.01 && (p.Box.Max - d.Max).Length < 0.01));
        CadJoint J(string name) => cad.Joints!.Single(j => j.Child.Split('/').Last() == name);
        bool Turns(string name, Vec3 at, Vec3 axis) => (Vec3.From(J(name).Point) - at).Length < 0.01 && (J(name).AxisV - axis).Length < 1e-4;
        JointConfig? C(string child) => cfg.Joints.SingleOrDefault(j => j.Child == child);
        var can = cad.Parts.First(p => p.Triangles == 24 * 4 && Math.Abs(p.Box.Size.X - 120) < 0.01);

        RobotConfig Make(string front) => new Analyzer(cad, log.Add).MakeConfig(urdf, "Test URDF Bot", work, front);
        string Entered()
        {
            var opts = new Dictionary<string, string>();
            Questions.Ask(opts, new StringReader(""), new(), analyze: Make);
            return Questions.Apply(Make("auto"), opts, Make).Mechanisms.Turret;
        }
        bool Unpowered(RobotTests of) => of.Results.Any(r => r is { Verdict: Verdict.Warn, Name: "slide_1_joint has a motor" });
        RobotTests Dual() // the second shooter takes a motor too
        {
            var c = Make("auto"); c.Mechanisms.Shooters = "dual";
            var x = new Builder(c, cad, log.Add); x.Build();
            var tests = new RobotTests(x, c); tests.RunAll();
            return tests;
        }
        string Refused(string xml)
        {
            var file = Path.Combine(dir, "bad.urdf");
            File.WriteAllText(file, xml);
            try { StepGeometry.Extract(file, Path.Combine(dir, "bad"), new RobotConfig(), _ => { }); return ""; } catch (InvalidDataException e) { return e.Message; }
        }
        const string Cube = "<visual><geometry><box size=\"0.3 0.2 0.1\"/></geometry></visual>";
        UrdfFile Parse(string xml) { var file = Path.Combine(dir, "small.urdf"); File.WriteAllText(file, xml); return UrdfFile.Read(file); }

        return new()
        {
            ("urdf: every solid is where it was drawn", Placed()),
            ("urdf: joints have the right place, axis and limits", Turns("Arm_v3_1", new(10, -140, 230), Vec3.UnitX) && J("Arm_v3_1") is { Lower: -20, Upper: 35 } && Turns("Slide_1", new(150, 0, 100), Vec3.UnitZ) && J("Slide_1") is { Lower: 0, Upper: 150 }),
            ("urdf: round faces are found in the meshes", can.Cylinders.Count == 1 && Math.Abs(can.Cylinders[0].Radius - 18) < 0.05 && Math.Abs(can.Cylinders[0].AxisV.X) > 0.9999 && Math.Abs(can.Volume / (Math.PI * 18 * 18 * 120) - 1) < 0.02),
            ("urdf: four mecanum wheels, each with a motor", cfg.Drive.Wheels.Count == 4 && cfg.Drive.Wheels.All(w => w.Mecanum && w.MotorCoupling.StartsWith("direct")) && cfg.Drive.Wheels.Select(w => w.RollerHand).SequenceEqual(new[] { "right", "left", "left", "right" })),
            ("urdf: the arm and the slide move, with the limits from the CAD", C("arm_v3_1") is { Enabled: true, Lower: -20, Upper: 35, FromCad: true } && C("slide_1") is { Enabled: true, Type: "prismatic", Upper: 150 }),
            ("urdf: what is fixed to the arm moves with it, and the claw hangs from it", b.Links.Single(l => l.Name == "arm_v3_1").Parts.Count == 2 && C("claw_1") is { Enabled: true, Type: "revolute", Parent: "arm_v3_1" }),
            ("urdf: a claw with no limits moves until it hits something, and the team is told", C("claw_1") is { Lower: not null } && cfg.Notes.Any(n => n.StartsWith("PLEASE CHECK: no limits") && n.Contains("claw_1"))),
            ("urdf: wheels and flywheels aren't joints to drive", cfg.Joints.All(j => !j.Child.Contains("mecanum")) && C("flywheel_1") is { Enabled: false }),
            ("urdf: the turret turns about its joint, as far as its limits, also when its axis points down", cfg.Mechanisms is { Shoot: "turret", TurretPivotMm: [0, 40, _], TurretRestDegrees: 180 } m && m.Turret == "150..270"),
            ("urdf: Enter to every question keeps the turret's range, and another front turns it", Entered() is "150..270" && Make("-Y").Mechanisms.Turret is "-30..90"),
            ("urdf: limits get to the game in radians and cm", text.Contains($"<limit lower=\"{Num.F(Num.Rad(-20), 4)}\" upper=\"{Num.F(Num.Rad(35), 4)}\"/>") && text.Contains("<limit lower=\"0\" upper=\"15\"/>")),
            ("urdf: no failed tests, and the website folder check passes", t.Results.All(r => r.Verdict != Verdict.Fail) && GameFolder.Check(game).Ok),
            ("urdf: a slide gets the last of the 8 motors, and a warning when there is none left", text.Contains("<motor name=\"slide_1_joint\" index=\"7\"") && !Unpowered(t) && Unpowered(Dual())),
            ("vrsbot: v2 writes only that, v1 both files, and v0 only robotfile.urdf", File.ReadAllText(Path.Combine(game, GameFolder.OldRobotFile)) == text && GameFolder.FileNames(2).SequenceEqual(new[] { "robotfile.vrsbot" }) && GameFolder.FileNames(0).SequenceEqual(new[] { "robotfile.urdf" }) && GameFolder.VersionOf(game) == "v1"),
            ("urdf: simple shapes, unnamed limits and extra bases are read", Parse($"<robot name=\"r\"><link name=\"a\">{Cube}</link><link name=\"b\">{Cube}</link><link name=\"c\"/><joint name=\"j\" type=\"prismatic\"><origin xyz=\"0 0 1\" rpy=\"0 0 1.5707963\"/><parent link=\"a\"/><child link=\"b\"/><limit upper=\"0.2\" effort=\"1\" velocity=\"1\"/></joint></robot>")
                is { Links.Count: 3, Notes.Count: 1 } small && small.Joints[0] is { Lower: 0, Upper: 0.2 } && (small.Links.Single(l => l.Name == "b").At.Turn(Vec3.UnitX) - Vec3.UnitY).Length < 1e-6),
            ("urdf: a game robot, a missing mesh, a circle and a damaged file are refused with a reason", Refused(text).Contains("already been converted") && Refused("<robot name=\"r\"><link name=\"a\"><visual><geometry><mesh filename=\"package://x/meshes/no.stl\"/></geometry></visual></link></robot>").Contains("no.stl")
                && Refused("<robot name=\"r\"><link name=\"a\"/><link name=\"b\"/><joint name=\"i\" type=\"fixed\"><parent link=\"a\"/><child link=\"b\"/></joint><joint name=\"j\" type=\"fixed\"><parent link=\"b\"/><child link=\"a\"/></joint></robot>").Contains("circle") && Refused("<robot").Contains("damaged")),
        };
    }

    static List<Body> Robot()
    {
        Mesh Box(double a, double b, double c, double d, double e, double f) => SelfTest.Box(new(a, b, c), new(d, e, f));
        var chassis = new List<Mesh> { Box(-200, -200, 90, 200, 200, 100), Box(-10, -150, 100.5, 10, -130, 250), Box(110, -20, 100.5, 125, 20, 300) };
        var wheels = new List<Body>();
        foreach (var (tag, sx, sy) in new[] { ("FL", -1, 1), ("FR", 1, 1), ("BL", -1, -1), ("BR", 1, -1) })
        {
            chassis.Add(SelfTest.Cyl(new(sx > 0 ? 85 : -205, sy * 150, 52), Vec3.UnitX, 18, 120));
            var at = new Vec3(sx * 235, sy * 150, 52);
            var solids = new List<Mesh> { SelfTest.Cyl(at - Vec3.UnitX * 25, Vec3.UnitX, 30, 50) };
            for (int i = 0; i < 10; i++)
            {
                var radial = Vec3.UnitY.RotateAbout(Vec3.UnitX, 2 * Math.PI * i / 10);
                var axis = Vec3.UnitX.RotateAbout(radial, (tag is "FL" or "BR" ? -1 : 1) * Num.Rad(45));
                solids.Add(SelfTest.Cyl(at + radial * 42 - axis * 20, axis, 10, 40));
            }
            wheels.Add(new($"Mecanum_Wheel_{tag}_1", "base_link", "continuous", at, Vec3.UnitX, null, null, solids.ToArray()));
        }
        var robot = new List<Body> { new("base_link", "", "", Vec3.Zero, Vec3.Zero, null, null, chassis.ToArray()) };
        robot.AddRange(wheels);
        robot.Add(new("Arm_v3_1", "base_link", "revolute", new(10, -140, 230), Vec3.UnitX, -20, 35, Box(12, -148, 222, 28, 160, 238)));
        robot.Add(new("Arm_cover_1", "Arm_v3_1", "fixed", new(20, 0, 238), Vec3.Zero, null, null, Box(12, 40, 238.5, 28, 100, 245)));
        robot.Add(new("Claw_1", "Arm_v3_1", "continuous", new(20, 165, 230), Vec3.UnitX, null, null, Box(12, 161, 222, 28, 200, 238)));
        robot.Add(new("Slide_1", "base_link", "prismatic", new(150, 0, 100), Vec3.UnitZ, 0, 150, Box(126, -15, 102, 140, 15, 290)));
        robot.Add(new("Turret_1", "base_link", "revolute", new(0, 40, 105), -Vec3.UnitZ, -90, 30, SelfTest.Cyl(new(0, 40, 101), Vec3.UnitZ, 50, 10)));
        robot.Add(new("Flywheel_1", "Turret_1", "continuous", new(0, 5, 150), Vec3.UnitX, null, null, SelfTest.Cyl(new(-20, 5, 150), Vec3.UnitX, 30, 40)));
        return robot;
    }

    static string Write(string folder, List<Body> bodies)
    {
        Directory.CreateDirectory(Path.Combine(folder, "meshes"));
        string N(double v) => v.ToString("0.#########", System.Globalization.CultureInfo.InvariantCulture);
        string V(Vec3 v) => $"{N(v.X)} {N(v.Y)} {N(v.Z)}";
        Vec3 Back(UrdfFile.Place p, Vec3 v) => new(p.X.Dot(v), p.Y.Dot(v), p.Z.Dot(v));
        string Origin(UrdfFile.Place from, UrdfFile.Place to)
        {
            Vec3 x = Back(from, to.X), y = Back(from, to.Y), z = Back(from, to.Z);
            return $"<origin xyz=\"{V(Back(from, to.At - from.At) / 1000)}\" rpy=\"{V(new(Math.Atan2(y.Z, z.Z), -Math.Asin(Math.Clamp(x.Z, -1, 1)), Math.Atan2(x.Y, x.X)))}\"/>";
        }
        UrdfFile.Place Turned(Vec3 at, int i)
        {
            Vec3 R(Vec3 v) => v.RotateAbout(Vec3.UnitZ, i * 0.7).RotateAbout(Vec3.UnitX, i * 1.1);
            return new(at, R(Vec3.UnitX), R(Vec3.UnitY), R(Vec3.UnitZ));
        }
        var frames = new Dictionary<string, UrdfFile.Place>();
        var sb = new StringBuilder("<?xml version='1.0' encoding='utf-8'?>\n<robot name=\"Test_URDF_Bot\">\n    <!--Laid out like the URDFs of ACDC4Robot: https://github.com/bionicdl-sustech/ACDC4Robot-->\n");
        var joints = new StringBuilder();
        for (int i = 0; i < bodies.Count; i++)
        {
            var b = bodies[i];
            var frame = frames[b.Name] = i == 0 ? UrdfFile.Place.None : Turned(b.At, i);
            var own = Turned(new(13 * i, -7 * i, 5), i + 3); // where the component's own middle is in the assembly
            var all = new Mesh();
            foreach (var s in b.Solids) all.Append(s);
            all.Transformed(p => Back(own, p - own.At)).WriteBinaryStl(Path.Combine(folder, "meshes", b.Name + ".stl"));
            var shape = $"            {Origin(frame, own)}\n            <geometry>\n                <mesh filename=\"meshes/{b.Name}.stl\" scale=\"0.001 0.001 0.001\"/>\n            </geometry>\n";
            sb.Append($"    <link name=\"{b.Name}\">\n        <inertial>\n            <mass value=\"{N(i == 0 ? 6 : 0.4)}\"/>\n            <inertia ixx=\"0.01\" iyy=\"0.01\" izz=\"0.01\" ixy=\"0\" iyz=\"0\" ixz=\"0\"/>\n        </inertial>\n");
            sb.Append($"        <visual name=\"{b.Name}_visual\">\n{shape}        </visual>\n        <collision name=\"{b.Name}_collision\">\n{shape}        </collision>\n    </link>\n");
            if (i == 0) continue;
            joints.Append($"    <joint name=\"{b.Name}_Joint_{i}\" type=\"{b.Type}\">\n        {Origin(frames[b.Parent], frame)}\n        <parent link=\"{b.Parent}\"/>\n        <child link=\"{b.Name}\"/>\n");
            if (b.Type != "fixed") joints.Append($"        <axis xyz=\"{V(Back(frame, b.Axis))}\"/>\n");
            double unit = b.Type == "prismatic" ? 0.001 : Math.PI / 180;
            if (b.Lower != null) joints.Append($"        <limit lower=\"{N(b.Lower.Value * unit)}\" upper=\"{N(b.Upper!.Value * unit)}\" effort=\"100\" velocity=\"100\"/>\n");
            joints.Append("    </joint>\n");
        }
        var file = Path.Combine(folder, "test_urdf_bot.urdf");
        File.WriteAllText(file, sb.Append(joints).Append("</robot>\n").ToString(), new UTF8Encoding(false));
        return file;
    }
}
