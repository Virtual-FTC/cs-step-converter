using System.Text;

namespace RobotImporter;

/// <summary>
/// Picking up and shooting, the way the game does them (a port of mechanisms.py in VRS-RobotImporter).
/// The game doesn't simulate rollers or flywheels. A robot picks up with an invisible box: while the intake motor
/// runs, any game piece touching the box is held. It shoots by pushing held pieces out of a second box, along that
/// box's forward axis. So two boxes and two motors are all it takes, and the robot's size says where the boxes go.
/// </summary>
public static class Mechanisms
{
    public static readonly string[] Sides = { "front", "back", "left", "right" };
    public const string Turret = "turret";
    /// <summary>Metres from the middle of the robot to the hive. "medium" is where the robot starts, facing its raised bin.</summary>
    public static readonly Dictionary<string, double> Distances = new() { ["near"] = 0.65, ["medium"] = 1.03, ["far"] = 1.5 };
    public const int IntakeSlot = 4, ShooterSlot = 5, NectarSlot = 6; // the game runs slot 4 with R / F, slot 5 with V / C and slot 6 with T / G

    // millimetres
    public const double ReachOut = 130, ReachIn = 80, IntakeHeight = 200, AboveRobot = 60;
    public const double WheelRadius = 48, WheelHalfWidth = 20;

    // the raised bin in BioBuzz, metres; and the game's own physics numbers
    public const double LipHeight = 1.343, TopHeight = 1.657, TopSetback = 0.183, BinWidth = 0.42;
    public const double Peak = 1.61, CatapultPeak = 2.0, OverLip = 0.24;
    public const double NectarMass = 0.004628;
    public const double PollenMass = 0.002973, Gravity = 9.81, Drag = 0.09, Tick = 0.01, BallRadius = 0.036;

    /// <summary>A point in the frame these boxes are worked out in: +X left, +Y up, +Z front, mm. From the robot frame (X forward, Y left, Z up).</summary>
    public static Vec3 Luf(Vec3 r) => new(r.Y, r.Z, r.X);

    /// <summary>(centre, size) of a pick-up box along one whole side of the robot. lo/hi are the robot's corners in the LUF frame.</summary>
    public static (Vec3 centre, Vec3 size) IntakeBox(Vec3 lo, Vec3 hi, string side)
    {
        double[] l = { lo.X, lo.Y, lo.Z }, h = { hi.X, hi.Y, hi.Z };
        int k = side is "left" or "right" ? 0 : 2;
        if (side is "left" or "front") { l[k] = h[k] - ReachIn; h[k] = h[k] + ReachOut; }
        else { h[k] = l[k] + ReachIn; l[k] = l[k] - ReachOut; }
        l[1] = 0; h[1] = IntakeHeight;
        var a = new Vec3(l[0], l[1], l[2]); var b = new Vec3(h[0], h[1], h[2]);
        return ((a + b) / 2, b - a);
    }

    /// <summary>(distance, height) of a ball at every game tick until it falls to the height `until`.</summary>
    public static List<(double x, double y)> Fly(double across, double up, double height, double until)
    {
        double x = 0, y = height;
        var path = new List<(double, double)> { (0, height) };
        while ((up > 0 || y > until) && path.Count < 100000)
        {
            up -= Gravity * Tick; across *= 1 - Drag * Tick; up *= 1 - Drag * Tick;
            x += across * Tick; y += up * Tick; path.Add((x, y));
        }
        return path;
    }

    /// <summary>(speed m/s, angle °) of a shot from `height` that drops into the raised bin `distance` away (metres).</summary>
    public static (double speed, double angle) Lob(double distance, double height, double top = Peak)
    {
        double peak = Math.Max(top, height + 0.1), slow = 0, fast = 10, up = 5;
        for (int i = 0; i < 30; i++)
        {
            up = (slow + fast) / 2;
            if (Fly(0, up, height, peak).Max(p => p.y) < peak) slow = up; else fast = up;
        }
        double across = distance / Fly(1, up, height, LipHeight + OverLip)[^1].x; // distance grows in step with speed
        return (Math.Sqrt(across * across + up * up), Math.Atan2(up, across) * 180 / Math.PI);
    }

    /// <summary>Quaternion (x y z w) that points a box's forward axis to `side`, tilted `angle` degrees up.</summary>
    public static double[] Aim(string side, double angle)
    {
        double turn = (side switch { "front" => 180, "left" => 90, "back" => 0, _ => 270 }) * Math.PI / 180 / 2;
        double tilt = -angle * Math.PI / 180 / 2;
        return new[] { Math.Cos(turn) * Math.Sin(tilt), Math.Sin(turn) * Math.Cos(tilt), -Math.Sin(turn) * Math.Sin(tilt), Math.Cos(turn) * Math.Cos(tilt) };
    }

    /// <summary>The box's forward axis in its own frame (+X left, +Y up, +Z back).</summary>
    public static Vec3 Forward(double[] q)
    {
        double x = q[0], y = q[1], z = q[2], w = q[3];
        return new Vec3(2 * (x * z + w * y), 2 * (y * z - w * x), 1 - 2 * (x * x + y * y));
    }

    /// <summary>Does a shot from `height` (m) at this speed and angle go into the raised bin `distance` (m) away, clear of both edges?</summary>
    public static bool Scores(double distance, double height, double speed, double angleDeg, out string why)
    {
        double a = angleDeg * Math.PI / 180;
        var path = Fly(speed * Math.Cos(a), speed * Math.Sin(a), height, 1.2);
        int top = 0; for (int i = 1; i < path.Count; i++) if (path[i].y > path[top].y) top = i;
        double ex = TopSetback, ey = TopHeight - LipHeight, size = Math.Sqrt(ex * ex + ey * ey);
        for (int i = top; i < path.Count; i++)
        {
            double dx = path[i].x - distance, dy = path[i].y - LipHeight;
            double across = (dx * ey - dy * ex) / size;
            if (across <= 0) continue;
            double along = (dx * ex + dy * ey) / size;
            bool ok = along > BallRadius && along < size - BallRadius;
            why = ok ? $"enters the bin opening {along * 100:0} cm up its {size * 100:0} cm face" :
                along <= BallRadius ? "hits the lip of the bin" : "flies over the top of the bin";
            return ok;
        }
        why = "falls short of the bin";
        return false;
    }

    public sealed record Box(string Name, Vec3 Centre, Vec3 Size, double[] Rotation, string Inner);

    public sealed class Plan
    {
        public string Pickup = "none", Shoot = "none", Distance = "medium";
        public string Side = "front";       // the way the shot goes; a turret's is picked by Facing
        public bool GameAims;               // the game turns the shot to the closer bin itself
        public int Pollen, Nectar;          // how many of each it holds
        public Vec3 Lo, Hi;                 // robot corners, LUF mm
        public Box? Intake, Shooter, NectarIntake, NectarShooter;
        public bool Dual;
        public List<Vec3> HoldPath = new(); // where held pieces sit, LUF mm, shooter end first
        public bool FoundChannel, FoundSpace;
        public List<int> InTheOpen = new(); // held pieces that nothing on the robot hides, from 1
        public bool OwnPlaces;              // the team gave the places (heldMm)
        public string PocketsAre = "";      // "in the catapult's tray" when they sit in places of their own, not in a line
        public bool Website;                // for the website's older game
        public string TurretXml = "";       // the <turret> tag, for a game that can turn it
        public string TurretRange = "none";
        public string BlockerXml = "", BlockerMotor = "", BarXml = "", BarMotor = "";
        public double ShotSpeed, ShotAngle, ShotPush, LaunchHeightM;
        public List<string> Motors = new(); // XML
        public List<string> Problems = new();
    }

    /// <summary>Works out the boxes and motors. `points` are robot-frame mm points of every shape; `wheelCentres` are the wheel joint origins (robot frame, mm).</summary>
    /// <param name="blocker">How many triangles of the body slide up as the blocker, and the solid boxes they are made of (robot frame, mm).</param>
    /// <param name="pollenLane">On a dual shooter with two lanes: the middle of the pollen flywheel (robot frame, mm) and its radius. nectarLane is the other one.</param>
    /// <param name="website">Leave out the settings only the newer offline game knows: where held pieces sit, and which pieces the intake takes.</param>
    /// <param name="turret">The point the turret turns about (robot frame, mm) and how many triangles of the body it is; null when it can't turn.</param>
    public static Plan Make(MechanismsConfig m, IEnumerable<Vec3> points, IEnumerable<Vec3> wheelCentres, Func<string, int, string> motorXml, (Vec3 pivot, int triangles)? turret = null, bool website = false, (int triangles, List<Box3> boxes) blocker = default,
        (Vec3 at, double radius)? pollenLane = null, (Vec3 at, double radius)? nectarLane = null, BuiltBar? bar = null, (List<Vec3> at, string what)? pockets = null, Vec3? shooterAt = null)
    {
        var p = new Plan { Pickup = (m.Pickup ?? "none").ToLowerInvariant(), Shoot = (m.Shoot ?? "none").ToLowerInvariant(), Distance = (m.Distance ?? "medium").ToLowerInvariant() };
        if (p.Pickup != "none" && !Sides.Contains(p.Pickup)) { p.Problems.Add($"mechanisms.pickup \"{m.Pickup}\" must be front, back, left, right or none"); p.Pickup = "none"; }
        if (p.Shoot != "none" && p.Shoot != Turret && !Sides.Contains(p.Shoot)) { p.Problems.Add($"mechanisms.shoot \"{m.Shoot}\" must be front, back, left, right, turret or none"); p.Shoot = "none"; }
        if (!Distances.ContainsKey(p.Distance)) { p.Problems.Add($"mechanisms.distance \"{m.Distance}\" must be near, medium or far"); p.Distance = "medium"; }
        if (p.Pickup == "none")
        {
            if (p.Shoot != "none") p.Problems.Add("A robot that shoots must also pick up: set mechanisms.pickup.");
            p.Shoot = "none";
            return p;
        }

        p.Website = website;
        string shooters = (m.Shooters ?? "single").ToLowerInvariant();
        if (shooters is not ("single" or "dual")) p.Problems.Add($"mechanisms.shooters \"{m.Shooters}\" must be single or dual");
        p.Dual = shooters == "dual" && p.Shoot != "none";
        string kind = (m.ShooterKind ?? "flywheel").ToLowerInvariant();
        if (kind is not ("flywheel" or "catapult")) p.Problems.Add($"mechanisms.shooterKind \"{m.ShooterKind}\" must be flywheel or catapult");
        if (m.TurretAim is not ("auto" or "front" or "game")) p.Problems.Add($"mechanisms.turretAim \"{m.TurretAim}\" must be auto, front or game");
        p.GameAims = p.Shoot == Turret && m.TurretAim == "game";
        p.Side = p.Shoot != Turret ? p.Shoot : Facing(TurretOf(m)) ?? "front";
        if (p.Shoot == Turret && Facing(TurretOf(m)) == null) p.Problems.Add($"mechanisms.turret \"{m.Turret}\" must be 360 or from..to in degrees, such as -90..90");
        // the rule: 4 pieces at most, pollen and nectar together
        int holds = Math.Clamp(m.Holds, 1, Questions.MostPieces);
        p.Nectar = p.Dual ? Math.Clamp(m.NectarHolds, 1, Math.Max(1, holds - 1)) : 0;
        p.Pollen = Math.Max(1, holds - p.Nectar);

        double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;
        void Add(Vec3 v) { minX = Math.Min(minX, v.X); minY = Math.Min(minY, v.Y); minZ = Math.Min(minZ, v.Z); maxX = Math.Max(maxX, v.X); maxY = Math.Max(maxY, v.Y); maxZ = Math.Max(maxZ, v.Z); }
        var shape = points.Select(Luf).ToList(); // three per triangle
        foreach (var v in shape) Add(v);
        var ws = new Vec3(WheelHalfWidth, WheelRadius, WheelRadius);
        foreach (var w in wheelCentres) { var c = Luf(w); Add(c - ws); Add(c + ws); }
        p.Lo = new Vec3(minX, minY, minZ); p.Hi = new Vec3(maxX, maxY, maxZ);

        p.Motors.Add(motorXml("intake", IntakeSlot));
        if (p.Shoot != "none") p.Motors.Add(motorXml("shooter", ShooterSlot));
        if (p.Dual) p.Motors.Add(motorXml("nectarShooter", NectarSlot));
        Vec3? turretAxle = null;
        var axle = Vec3.Zero; // where the shot starts, looking down: on the turret's own line
        if (p.Shoot == Turret && m.TurretAim == "auto" && Questions.TurretRange(TurretOf(m)) is { } range && range != "none" && turret is { } t)
        {
            axle = Luf(t.pivot);
            p.TurretRange = range;
            turretAxle = axle;
            p.Motors.Add(motorXml(Turret, p.Dual ? NectarSlot + 1 : NectarSlot));
            var ends = range == "360" ? new[] { "", "" } : range.Split("..");
            p.TurretXml = $"\t<!-- The turret: the last {t.triangles} triangles of the body's shape. The game on this computer turns it and aims it at the raised bin; other games leave it still. 0 = front, + = left -->\n" +
                $"\t<turret link=\"unitycomp_0\" triangles=\"{t.triangles}\" pivot=\"{N(axle.X)} {N(axle.Y)} {N(-axle.Z)}\" rest=\"{N(m.TurretRestDegrees)}\" lower=\"{ends[0]}\" upper=\"{ends[1]}\" speed=\"{N(m.TurretDegreesPerSecond)}\" motor=\"{Turret}\"/>\n";
        }

        if (blocker.triangles > 0)
        {
            // programs can run it as a motor when one is free: + raises it, - lowers it
            int slot = IntakeSlot + p.Motors.Count;
            if (slot <= 7) { p.BlockerMotor = "blocker"; p.Motors.Add(motorXml("blocker", slot)); }
            const double Thin = 20; // a fast piece would pass through a thinner box between two game ticks
            string One(Box3 b)
            {
                Vec3 c = Luf(b.Center), s = Luf(b.Size);
                return string.Join(" ", new[] { c.X, c.Y, -c.Z, Math.Max(Thin, s.X), Math.Max(Thin, s.Y), Math.Max(Thin, s.Z) }.Select(v => Num.F(Math.Round(v, 1), 1)));
            }
            p.BlockerXml = $"\t<!-- The blocker: {blocker.triangles} triangles at the end of the body's shape (before the turret's). The game on this computer slides them up with the B key or right trigger, and pieces bounce off the boxes; other games leave it down. boxes = middle and size, mm -->\n" +
                $"\t<blocker link=\"unitycomp_0\" triangles=\"{blocker.triangles}\" travel=\"{N(m.BlockerTravelMm)}\" speed=\"{N(m.BlockerMmPerSecond)}\" motor=\"{p.BlockerMotor}\" boxes=\"{string.Join(";", blocker.boxes!.Select(One))}\"/>\n";
        }

        if (bar != null)
        {
            int slot = IntakeSlot + p.Motors.Count;
            if (slot <= 7) { p.BarMotor = "flipBar"; p.Motors.Add(motorXml("flipBar", slot)); }
            static string R(params double[] v) => string.Join(" ", v.Select(x => Num.F(Math.Round(x, 1), 1)));
            static string Solid(Box3 b) { Vec3 c = Luf(b.Center), s = Luf(b.Size); return R(c.X, c.Y, -c.Z, Math.Max(10, s.X), Math.Max(10, s.Y), Math.Max(10, s.Z)); }
            string Round(BarRoller r) { var c = Luf(r.At); return R(c.X, c.Y, -c.Z, r.Radius, r.Width); }
            var at = Luf(bar.Pivot);
            p.BarXml = $"\t<!-- The flip-down bar: {bar.Triangles} triangles at the end of the body's shape (before the blocker's and the turret's). The game on this computer swings it with the N key or the Back/View button; other games leave it folded. boxes = middle and size, rollers = middle, radius and width, mm -->\n" +
                $"\t<flipbar link=\"unitycomp_0\" triangles=\"{bar.Triangles}\" pivot=\"{R(at.X, at.Y, -at.Z)}\" side=\"{bar.Side}\" down=\"{N(bar.Degrees)}\" speed=\"{N(m.FlipBarDegreesPerSecond)}\" motor=\"{p.BarMotor}\" boxes=\"{string.Join(";", bar.Boxes.Select(Solid))}\" rollers=\"{string.Join(";", bar.Rollers.Select(Round))}\"/>\n";
        }

        var (ic, isz) = IntakeBox(p.Lo, p.Hi, p.Pickup);
        p.HoldPath = RobotImporter.HoldPath.Make(shape, p.Lo, p.Hi, p.Pickup, holds, p.Shoot != Turret && !p.Dual && shooterAt is { } sat ? Luf(sat) : null, out p.FoundChannel, out p.FoundSpace);
        if (turretAxle is { } ta && p.HoldPath.Count > 0) p.HoldPath[0] = p.HoldPath[0] with { X = ta.X, Z = ta.Z }; // the next shot waits where the turret turns
        if (pockets is { } own && !p.Dual && p.Shoot != Turret) { p.HoldPath = own.at.Select(Luf).ToList(); p.PocketsAre = own.what; }
        // two lanes: the next piece of each kind waits behind its own flywheel
        bool lanes = p.Dual && p.Shoot != Turret && pollenLane != null && nectarLane != null;
        Vec3 Waits((Vec3 at, double radius) lane, double ball)
        {
            var c = Luf(lane.at); double back = lane.radius + ball * 0.9;
            return p.Side switch { "front" => c with { Z = c.Z - back }, "back" => c with { Z = c.Z + back }, "left" => c with { X = c.X - back }, _ => c with { X = c.X + back } };
        }
        if (lanes && p.HoldPath.Count > 0) p.HoldPath[0] = Waits(pollenLane!.Value, BallRadius * 1000);
        if (m.HeldMm is not { Count: > 0 }) p.InTheOpen = RobotImporter.HoldPath.KeepInside(shape, p.Lo, p.Hi, p.HoldPath, holds, p.Pickup, p.PocketsAre == "" ? 6 : 0);
        if (m.HeldMm is { Count: > 0 } mine)
        {
            if (mine.Any(q => q is not { Length: 3 })) p.Problems.Add("mechanisms.heldMm needs [forward, left, up] in mm for each piece");
            else if (mine.Count < p.Pollen) p.Problems.Add($"mechanisms.heldMm has {mine.Count} place(s), but the robot holds {p.Pollen} pollen: give one for each");
            else { p.HoldPath = mine.Select(q => Luf(new Vec3(q[0], q[1], q[2]))).ToList(); p.OwnPlaces = true; p.PocketsAre = ""; p.InTheOpen = RobotImporter.HoldPath.Outside(shape, p.Lo, p.Hi, p.HoldPath, p.Pollen, p.Pickup); }
        }
        // <store> has to come first, or the game holds one piece whatever the limit says
        p.Intake = new Box("Intake", ic, isz, new double[] { 0, 0, 0, 1 },
            (website ? "" : $"\t\t<!--{(p.Dual ? DualComment : SingleComment)}-->\n") +
            $"\t\t<store limit=\"{p.Pollen}\"{(p.Dual ? $" shared=\"{holds}\"" : "")} type=\"pile\" stack_direction=\"0 60 0\"{(website ? "" : $" hold_path=\"{RobotImporter.HoldPath.Text(p.HoldPath)}\"")}/>\n" +
            IntakeTag(website ? "" : "Pollen"));
        var nectarPath = p.Dual ? RobotImporter.HoldPath.Nectar(shape, p.Lo, p.Hi, p.HoldPath) : new();
        if (lanes && nectarPath.Count > 0) nectarPath[0] = Waits(nectarLane!.Value, 46);
        if (p.Dual) RobotImporter.HoldPath.KeepInside(shape, p.Lo, p.Hi, nectarPath, 1, p.Pickup);
        if (p.Dual)
            p.NectarIntake = new Box("Nectar Intake", ic, isz, new double[] { 0, 0, 0, 1 },
                $"\t\t<!--{NectarComment}-->\n" +
                $"\t\t<store limit=\"{p.Nectar}\" shared=\"{holds}\" type=\"pile\" stack_direction=\"0 60 0\" hold_path=\"{RobotImporter.HoldPath.Text(nectarPath)}\"/>\n" +
                IntakeTag("Nectar"));

        if (p.Shoot != "none")
        {
            double top = p.Hi.Y + AboveRobot;
            p.LaunchHeightM = top / 1000;
            double d = Distances[p.Distance];
            var (speed, angle) = Lob(d, top / 1000);
            if (kind == "catapult") // as high as it can go and still score from 10 cm nearer or further
                for (double peak = CatapultPeak; peak > Peak; peak -= 0.05)
                {
                    var (s, a) = Lob(d, top / 1000, peak);
                    if (!new[] { -0.1, 0, 0.1 }.All(off => Scores(d + off, top / 1000, s, a, out _))) continue;
                    (speed, angle) = (s, a);
                    break;
                }
            p.ShotSpeed = speed; p.ShotAngle = angle;
            string side = p.Side;
            double push = speed;
            if (p.GameAims)
            {
                // pushing backwards out of a box that points down tells the (patched) game to add the sideways push itself
                push = -speed * Math.Sin(angle * Math.PI / 180); side = "front"; angle = -90;
            }
            p.ShotPush = push * PollenMass;
            Box ShooterBox(string name, string motor, double mass, (Vec3 at, double radius)? lane) => new(name, new Vec3(lanes && (p.Side is "front" or "back") ? Luf(lane!.Value.at).X : axle.X, top, axle.Z), new Vec3(50, 50, 50), Aim(side, angle),
                $"\t\t<output delay=\"0.5\" velocity=\"{(push * mass).ToString("0.00000", System.Globalization.CultureInfo.InvariantCulture)} 0 0\" velocityMotor=\"\">\n" +
                $"\t\t\t<condition type=\"motor\" name=\"{motor}\" condition=\"=\" pow_pos=\"1\"/>\n\t\t</output>\n");
            p.Shooter = ShooterBox("Shooter", "shooter", PollenMass, pollenLane);
            // the same shot; heavier pieces need a bigger push
            if (p.Dual) p.NectarShooter = ShooterBox("Nectar Shooter", "nectarShooter", NectarMass, nectarLane);
        }
        return p;
    }

    /// <summary>For people reading the URDF. It must come after &lt;parent&gt; and &lt;origin&gt;: the game finds those two by position.</summary>
    public const string SingleComment = " Single shooter: intake takes pollen only (2.8 in); nectar (3.6 in) is kept out ";
    const string DualComment = " Dual shooter: this box takes pollen (2.8 in); the Nectar Intake box takes nectar (3.6 in). 'shared' is the most of both together; a game that does not know it uses 'limit' ";
    const string NectarComment = " Dual shooter: nectar (3.6 in) has its own store and shooter, run by motor 6 ";

    /// <summary>`pieces` limits what the box picks up. Games without that setting pick up everything.</summary>
    static string IntakeTag(string pieces) =>
        $"\t\t<intake delay=\"0.2\"{(pieces == "" ? "" : $" pieces=\"{pieces}\"")}>\n\t\t\t<condition type=\"motor\" name=\"intake\" condition=\"=\" pow_pos=\"1\"/>\n\t\t</intake>\n";

    /// <summary>The turret's range. A config from before that setting existed only says that there is a turret.</summary>
    public static string TurretOf(MechanismsConfig m) =>
        !string.Equals(m.Shoot, Turret, StringComparison.OrdinalIgnoreCase) ? "none" : (m.Turret ?? "none") == "none" ? "360" : m.Turret!;

    /// <summary>The one side it shoots to in a game that can't turn turrets.</summary>
    public static string OneWay(MechanismsConfig m) =>
        string.Equals(m.Shoot, Turret, StringComparison.OrdinalIgnoreCase) ? Facing(TurretOf(m)) ?? "front" : m.Shoot;

    /// <summary>The side a turret shoots to in a game that can't turn it: the front if the turret reaches it, else the side nearest the middle of its range.</summary>
    static string? Facing(string turret)
    {
        var r = Questions.TurretRange(turret);
        if (r is null or "none") return null;
        if (r == "360") return "front";
        var ends = r.Split("..").Select(v => double.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        if (new[] { -360, 0, 360 }.Any(z => ends[0] <= z && z <= ends[1])) return "front";
        int quarter = (int)Math.Round((ends[0] + ends[1]) / 2 / 90);
        return new[] { "front", "left", "back", "right" }[((quarter % 4) + 4) % 4];
    }

    static string N(double v) => Num.F(Math.Round(v, 5), 5);

    /// <summary>The &lt;collider&gt; tags. Boxes use a different frame from the shapes and wheels: the back is +Z in both, but here left is +X.</summary>
    public static string Xml(Plan p)
    {
        var sb = new StringBuilder();
        foreach (var b in new[] { p.Intake, p.Shooter, p.NectarIntake, p.NectarShooter }) // each intake right before its shooter: the game pairs them in order
        {
            if (b == null) continue;
            sb.Append($"\t<collider name=\"{b.Name}\" group=\"0\">\n\t\t<parent link=\"unitycomp_0\"/>\n");
            sb.Append($"\t\t<origin xyz=\"{N(b.Centre.X)} {N(b.Centre.Y)} {N(-b.Centre.Z)}\" rpy=\"{string.Join(" ", b.Rotation.Select(N))}\" scale=\"{N(b.Size.X)} {N(b.Size.Y)} {N(b.Size.Z)}\"/>\n");
            sb.Append(b.Inner);
            sb.Append("\t</collider>\n");
        }
        sb.Append(p.TurretXml);
        sb.Append(p.BlockerXml); // after the turret: the game takes the turret's triangles off the end first
        sb.Append(p.BarXml);     // and the bar's after the blocker's
        return sb.ToString();
    }
}
