namespace RobotImporter;

public enum Verdict { Pass, Warn, Fail }

public sealed record TestResult(string Area, string Name, Verdict Verdict, string Detail);

/// <summary>Checks the built robot: every joint, the four drive wheels and their motors, and the game's gamepad drive.</summary>
public sealed class RobotTests
{
    readonly Builder b;
    readonly RobotConfig cfg;
    public readonly List<TestResult> Results = new();
    public readonly List<string> GamepadTable = new();
    public readonly List<string> MotorTable = new();
    public readonly List<string> JointTable = new();

    public RobotTests(Builder b, RobotConfig cfg) { this.b = b; this.cfg = cfg; }

    void Add(string area, string name, Verdict v, string detail) => Results.Add(new(area, name, v, detail));

    public void RunAll()
    {
        TestStructure();
        TestJoints();
        TestDrive();
        TestMechanisms();
        foreach (var w in b.Warnings.Where(w => w.StartsWith(Builder.NoMotor, StringComparison.Ordinal)).Distinct())
            Add("Joints", $"{w[Builder.NoMotor.Length..].Trim().Split(' ')[0]} has a motor", Verdict.Warn, w + " It can't be driven in the game. A joint that turns and has limits gets a servo, and needs no motor.");
    }

    // ------------------------------------------------------------------ picking up and shooting

    public readonly List<string> MechanismTable = new();
    public const string HeldName = "Held pieces sit inside the robot", WayName = "Which way it shoots", FrontName = "Which end is the front";

    void TestMechanisms()
    {
        if (b.Mech == null) b.Urdf();
        var m = b.Mech!;
        foreach (var pr in m.Problems) Add("Pick up / shoot", "Config", Verdict.Fail, pr);
        if (m.Intake == null)
        {
            Add("Pick up / shoot", "Intake", Verdict.Warn, "mechanisms.pickup is none: the robot can't pick up or shoot game pieces.");
            return;
        }
        var lo = m.Intake.Centre - m.Intake.Size / 2; var hi = m.Intake.Centre + m.Intake.Size / 2;
        string side = m.Pickup;
        // along the whole side, from the floor up, and past the robot's edge
        bool across = side is "front" or "back"
            ? lo.X <= m.Lo.X + 0.5 && hi.X >= m.Hi.X - 0.5
            : lo.Z <= m.Lo.Z + 0.5 && hi.Z >= m.Hi.Z - 0.5;
        double past = side switch { "front" => hi.Z - m.Hi.Z, "back" => m.Lo.Z - lo.Z, "left" => hi.X - m.Hi.X, _ => m.Lo.X - lo.X };
        bool floor = Math.Abs(lo.Y) < 0.5 && hi.Y >= 100;
        Add("Pick up / shoot", $"Intake box covers the {side}", across && floor && past >= 100 ? Verdict.Pass : Verdict.Fail,
            $"{m.Intake.Size.X:0} × {m.Intake.Size.Y:0} × {m.Intake.Size.Z:0} mm (left-right × up × front-back): the whole {side} side, from the floor to {hi.Y:0} mm, reaching {past:0} mm past the robot; holds {m.Pollen + m.Nectar} pieces while motor 4 (intake) runs");
        MechanismTable.Add($"| Intake | {side} | {m.Intake.Size.X:0} × {m.Intake.Size.Y:0} × {m.Intake.Size.Z:0} mm | motor 4 \"intake\" (R / F keys) |");
        var hp = m.HoldPath;
        bool inside = hp.Count >= m.Pollen && hp.All(q => q.X >= m.Lo.X && q.X <= m.Hi.X && q.Y >= 0 && q.Y <= m.Hi.Y && q.Z >= m.Lo.Z && q.Z <= m.Hi.Z);
        if (!m.Website)
        {
            bool line = !m.FoundChannel && !m.FoundSpace && !m.OwnPlaces && m.PocketsAre == "";
            string how = m.OwnPlaces ? "in the places from heldMm" : m.PocketsAre != "" ? $"each one {m.PocketsAre}"
                : m.FoundChannel ? $"clear channel up to the turret found: a low line from the {side}, and the next shot up at {(hp.Count > 0 ? hp[0].Y : 0):0} mm"
                : m.FoundSpace ? "in the open space between the intake and the shooter"
                : "I couldn't find an open space or channel for held pieces, so they sit in a line through the robot's middle and may show inside solid parts";
            string where = string.Join(";", hp.Take(cfg.Mechanisms.Holds).Select(q => $"{q.Z:0},{q.X:0},{q.Y:0}"));
            Add("Pick up / shoot", HeldName, !inside ? Verdict.Fail : line || m.InTheOpen.Count > 0 ? Verdict.Warn : Verdict.Pass, $"{how}.{(m.InTheOpen.Count > 0 ? $" Piece {string.Join(" and ", m.InTheOpen)} may show outside the robot: {(m.OwnPlaces ? "check your numbers for it" : "no parts are around it")}." : "")} Places now (forward,left,up mm): {where}. To move them, run again with --held \"{where}\" and your own numbers");
        }
        if (cfg.Mechanisms.Holds < 1 || cfg.Mechanisms.Holds > 4)
            Add("Pick up / shoot", "Pieces held", Verdict.Warn, $"holds is {cfg.Mechanisms.Holds}, but a robot may hold 1 to 4 pieces; I used {m.Pollen + m.Nectar}");

        Add("Pick up / shoot", "Pieces it takes", Verdict.Pass, m.Dual ? $"up to {m.Pollen + m.Nectar} pieces, pollen and nectar in any mix, each with its own shooter ({m.Pollen} pollen and {m.Nectar} nectar in older games)" : m.Website ? $"pollen only, {m.Pollen} at most: when tested, the website's game left nectar on the floor" : $"pollen only, {m.Pollen} at most");
        if (m.Shooter == null)
        {
            Add("Pick up / shoot", "Shooter", Verdict.Pass, "no shooter (mechanisms.shoot is none): the robot picks up and carries pieces");
            return;
        }
        if (!cfg.Mechanisms.ShootSure && Mechanisms.Sides.Contains(m.Shoot) && !(m.Website && Mechanisms.Sides.Contains(cfg.Mechanisms.WebsiteShoot)))
            Add("Pick up / shoot", WayName, Verdict.Warn, $"I'm not sure which way this robot shoots. I guessed {m.Side}. Check it, then run again with --shoot front, back, left or right");
        bool above = m.Shooter.Centre.Y > m.Hi.Y;
        Add("Pick up / shoot", "Shooter box is above the robot", above ? Verdict.Pass : Verdict.Fail,
            $"launch point {m.Shooter.Centre.Y:0} mm up, the robot is {m.Hi.Y:0} mm tall, so pieces can't hit it on the way out");
        // the box's forward axis must point where the config says, tilted up by the shot angle
        var fwd = Mechanisms.Forward(m.Shooter.Rotation);
        if (m.GameAims)
        {
            Add("Pick up / shoot", "Turret aim", fwd.Y < -0.999 && m.ShotPush < 0 ? Verdict.Pass : Verdict.Fail,
                $"box points down with a backward push of {m.ShotPush:0.00000}: the game turns that into a shot at the closer of the team's two bins");
        }
        else
        {
            var want = m.Side switch { "front" => new Vec3(0, 0, -1), "back" => new Vec3(0, 0, 1), "left" => new Vec3(1, 0, 0), _ => new Vec3(-1, 0, 0) };
            double flat = Math.Sqrt(fwd.X * fwd.X + fwd.Z * fwd.Z);
            double dir = (fwd.X * want.X + fwd.Z * want.Z) / Math.Max(1e-9, flat);
            double tilt = Math.Atan2(fwd.Y, flat) * 180 / Math.PI;
            Add("Pick up / shoot", $"Shooter points {m.Side}", dir > 0.999 && Math.Abs(tilt - m.ShotAngle) < 0.5 ? Verdict.Pass : Verdict.Fail,
                $"shot leaves at {tilt:0.0}° up, towards the robot's {m.Side}" + (m.Shoot == Mechanisms.Turret ? m.TurretXml != "" ? " in a game that can't turn its turret" : $" (its turret, {cfg.Mechanisms.Turret}, stays still)" : ""));
        }
        if (b.BlockerTriangles > 0)
        {
            double up = cfg.Mechanisms.BlockerTravelMm, low = b.BlockerBoxes.Min(x => x.Min.Z), high = b.BlockerBoxes.Max(x => x.Max.Z);
            Add("Blocker", "Slides up", up is >= 25 and <= 1016 && b.BlockerTriangles < b.Links[0].Mesh.Triangles && b.BlockerBoxes.Count > 0 ? Verdict.Pass : Verdict.Fail,
                $"{b.BlockerTriangles:N0} of the body's {b.Links[0].Mesh.Triangles:N0} triangles slide up {up:0} mm ({up / 25.4:0.0} in): its top goes from {high:0} to {high + up:0} mm; {b.BlockerBoxes.Count} solid boxes stop game pieces" + (m.BlockerMotor == "" ? ". No motor is free for programs, so only the button moves it" : ""));
        }
        if (b.Bar is { } bar)
        {
            bool sane = bar.Degrees is >= 10 and <= 200 && bar.Triangles < b.Links[0].Mesh.Triangles && bar.Boxes.Count + bar.Rollers.Count > 0;
            Add("Flip-down bar", "Swings down", !sane ? Verdict.Fail : bar.LowWhenDown < m.Lo.Y + 5 ? Verdict.Warn : Verdict.Pass,
                $"{bar.Triangles:N0} of the body's {b.Links[0].Mesh.Triangles:N0} triangles swing {bar.Degrees:0} degrees to the {bar.Side} about a hinge {bar.Pivot.Z - m.Lo.Y:0} mm up; when down it reaches {bar.ReachWhenDown:0} mm past the hinge and its lowest point is {bar.LowWhenDown - m.Lo.Y:0} mm off the floor" +
                (bar.LowWhenDown < m.Lo.Y + 5 ? ". That is in the floor: check the degrees (mechanisms.flipBarDegrees)" : "") + (m.BarMotor == "" ? ". No motor is free for programs, so only the button moves it" : ""));
        }
        if (m.TurretXml != "")
        {
            var tp = Mechanisms.Luf(b.TurretPivot);
            bool on = tp.X > m.Lo.X && tp.X < m.Hi.X && tp.Z > m.Lo.Z && tp.Z < m.Hi.Z;
            string range = m.TurretRange == "360" ? "all the way round" : $"from {m.TurretRange.Replace("..", " to ")} degrees";
            Add("Pick up / shoot", "Turret turns", on && b.TurretTriangles > 0 && b.TurretTriangles < b.Links[0].Mesh.Triangles ? Verdict.Pass : Verdict.Fail,
                $"{b.TurretTriangles:N0} of the body's {b.Links[0].Mesh.Triangles:N0} triangles turn {range}, about a point {tp.Z:0} mm forward and {tp.X:0} mm left of the robot's middle; the game on this computer aims it at the raised bin");
            MechanismTable.Add($"| Turret | {range} | aims by itself | motor {(m.Dual ? 7 : 6)} \"turret\" ({(m.Dual ? "Y / H keys, or X / left trigger" : "G / T keys, or D-pad right / left")}) turns it by hand |");
        }
        // fly the ball with the game's own gravity, drag and tick, from the chosen distance and 10 cm nearer or further
        double d = Mechanisms.Distances[m.Distance];
        var misses = new List<string>(); string first = "";
        foreach (var off in new[] { -0.1, 0, 0.1 })
        {
            bool ok = Mechanisms.Scores(d + off, m.LaunchHeightM, m.ShotSpeed, m.ShotAngle, out var why);
            if (off == 0) first = why;
            if (!ok) misses.Add($"{(d + off):0.00} m: {why}");
        }
        Add("Pick up / shoot", $"Shot lands in the raised bin from {d:0.00} m ({m.Distance})", misses.Count == 0 ? Verdict.Pass : Verdict.Fail,
            misses.Count == 0 ? $"{m.ShotSpeed:0.00} m/s at {m.ShotAngle:0.0}°: {first}; also scores from 10 cm nearer and further" : string.Join("; ", misses));
        MechanismTable.Add($"| Shooter | {(m.GameAims ? "turret (closer bin)" : m.Shoot == Mechanisms.Turret ? $"turret, facing {m.Side}" : m.Side)} | {m.ShotSpeed:0.00} m/s at {m.ShotAngle:0.0}° from {m.LaunchHeightM * 1000:0} mm, aimed for {d:0.00} m | motor 5 \"shooter\" (V / C keys) |");
        if (m.Dual) MechanismTable.Add($"| Nectar shooter | the same way | the same shot with a push for nectar's weight; holds {m.Nectar} | motor 6 \"nectarShooter\" (T / G keys) |");
    }

    // ------------------------------------------------------------------ structure

    void TestStructure()
    {
        var names = b.Links.Select(l => l.UrdfName).ToList();
        Add("Structure", "Link names are unique", names.Distinct().Count() == names.Count ? Verdict.Pass : Verdict.Fail, string.Join(", ", names));
        var orphan = b.Links.Skip(1).Where(l => !b.Joints.Any(j => j.Child == l)).ToList();
        Add("Structure", "Every link hangs from the base through joints", orphan.Count == 0 ? Verdict.Pass : Verdict.Fail,
            orphan.Count == 0 ? $"{b.Links.Count} links, {b.Joints.Count} joints" : "Not connected: " + string.Join(", ", orphan.Select(o => o.Name)));
        var empty = b.Links.Where(l => !l.IsWheel && l.Mesh.Triangles == 0).ToList();
        Add("Structure", "Every link has a mesh", empty.Count == 0 ? Verdict.Pass : Verdict.Fail,
            empty.Count == 0 ? $"{b.Links.Where(l => !l.IsWheel).Sum(l => l.Mesh.Triangles):N0} triangles in total" : "Empty: " + string.Join(", ", empty.Select(e => e.Name)));
        var basePart = b.Links[0];
        if (basePart.Mesh.Triangles > 0 && cfg.Drive.Wheels.Count > 0)
        {
            double low = basePart.Mesh.V.Min(v => v.Z);
            Add("Structure", "Nothing hangs below the wheels", low > -2 ? Verdict.Pass : Verdict.Warn,
                low > -2 ? $"lowest point of the frame is {low:0.#} mm above the floor" : $"part of the frame is {-low:0.#} mm below the bottom of the wheels; it will drag on the field");
        }
    }

    // ------------------------------------------------------------------ joints

    void TestJoints()
    {
        var mech = b.Joints.Where(j => j.Wheel == null).ToList();
        if (mech.Count == 0)
        {
            Add("Joints", "Moving parts", Verdict.Warn, "No joints besides the wheels were found or enabled. If the robot has an arm or slide, describe it in \"joints\" in the config.");
            return;
        }
        foreach (var j in mech)
        {
            string n = $"{j.Name} ({j.Type}, {j.Parent.Name} → {j.Child.Name})";
            bool fromCad = j.Config?.FromCad == true; // the team put it there, so it is right even when it looks odd
            // 1. The pivot point is on the moving part and next to the part it is attached to
            var childPts = Sample(j.Child.Mesh, 6000);
            double toChild = childPts.Count == 0 ? double.MaxValue : childPts.Min(p => j.Type == "prismatic" ? (p - j.Pivot).Length : p.DistanceToLine(j.Pivot, j.Axis));
            double toParent = j.Parent.Mesh.Triangles == 0 ? 0 : Sample(j.Parent.Mesh, 20000).Min(p => (p - j.Pivot).Length);
            Add("Joints", $"{n}: pivot point", toChild < 15 && toParent < 40 ? Verdict.Pass : fromCad ? Verdict.Warn : Verdict.Fail,
                $"pivot {Mm(j.Pivot)}: {toChild:0.#} mm from the moving part, {toParent:0.#} mm from {j.Parent.Name}" +
                (toChild < 15 && toParent < 40 ? "" : ". The pivot is not where the parts meet: " + (fromCad ? "check this joint in the CAD." : "fix pivotMm/axis in the config.")));

            // 2. Sweep the joint and find where it hits something
            var (lo, hi, baseline, samples) = Sweep(j, childPts);
            bool prism = j.Type == "prismatic";
            string U(double v) => prism ? $"{v:0} mm" : $"{Num.Deg(v):0}°";
            if (j.Lower == null || j.Upper == null)
            {
                j.Lower ??= lo; j.Upper ??= hi;
                if (j.Type == "revolute" && j.Upper - j.Lower < Num.Rad(1)) { j.Lower = -Math.PI / 2; j.Upper = Math.PI / 2; }
                if (j.Config != null) { j.Config.Lower = Math.Round(prism ? j.Lower.Value : Num.Deg(j.Lower.Value), 1); j.Config.Upper = Math.Round(prism ? j.Upper.Value : Num.Deg(j.Upper.Value), 1); }
            }
            double range = hi - lo;
            var verdict = range > (prism ? 5 : Num.Rad(10)) ? Verdict.Pass : fromCad ? Verdict.Warn : Verdict.Fail;
            Add("Joints", $"{n}: moves freely", verdict,
                verdict == Verdict.Pass ? $"free from {U(lo)} to {U(hi)} before it hits another part ({samples} points checked, {baseline} touching at the start)"
                                        : $"it can only move {U(lo)} to {U(hi)}: the moving part overlaps another part. Check which parts belong to {j.Child.Name}.");
            double tol = prism ? 2 : Num.Rad(1);
            bool inside = j.Type == "continuous" || (j.Lower >= lo - tol && j.Upper <= hi + tol);
            Add("Joints", $"{n}: limits", inside ? Verdict.Pass : Verdict.Warn,
                $"limits {U(j.Lower ?? 0)} to {U(j.Upper ?? 0)}" + (inside ? "" : $"; the parts collide beyond {U(lo)}…{U(hi)}"));
            JointTable.Add($"| {j.Name} | {j.Type} | {j.Parent.Name} → {j.Child.Name} | {Mm(j.Pivot)} | {Num.V3(j.Axis, 3)} | {U(lo)} … {U(hi)} | {U(j.Lower ?? 0)} … {U(j.Upper ?? 0)} |");
        }
    }

    /// <summary>Points spread over the mesh surface (not just its corners), at most max of them.</summary>
    static List<Vec3> Sample(Mesh m, int max)
    {
        var pts = m.V.Distinct().ToList();
        double area = 0;
        for (int i = 0; i < m.V.Count; i += 3) area += (m.V[i + 1] - m.V[i]).Cross(m.V[i + 2] - m.V[i]).Length / 2;
        if (area > 0)
        {
            double perPoint = area / Math.Max(1, max - Math.Min(pts.Count, max / 2));
            var rng = new Random(12345);
            double carry = 0;
            for (int i = 0; i < m.V.Count; i += 3)
            {
                Vec3 a = m.V[i], b = m.V[i + 1], c = m.V[i + 2];
                carry += (b - a).Cross(c - a).Length / 2 / perPoint;
                while (carry >= 1)
                {
                    carry -= 1;
                    double u = rng.NextDouble(), v = rng.NextDouble();
                    if (u + v > 1) { u = 1 - u; v = 1 - v; }
                    pts.Add(a + (b - a) * u + (c - a) * v);
                }
            }
        }
        if (pts.Count <= max) return pts;
        var step = (double)pts.Count / max;
        return Enumerable.Range(0, max).Select(i => pts[(int)(i * step)]).ToList();
    }

    /// <summary>Moves the child through its range in small steps and returns how far it can go each way without passing through other parts.</summary>
    (double lo, double hi, int baseline, int samples) Sweep(BuiltJoint j, List<Vec3> childPts)
    {
        bool prism = j.Type == "prismatic";
        var moving = Descendants(j.Child);
        var grid = new VoxelGrid(3);
        foreach (var l in b.Links.Where(l => !moving.Contains(l) && !l.IsWheel)) grid.AddMesh(l.Mesh);
        // touching right at the shaft or slide rail is expected: ignore points within the bearing zone
        double zone = j.PivotRadius + 12;
        var pts = prism ? childPts : childPts.Where(p => p.DistanceToLine(j.Pivot, j.Axis) > zone).ToList();
        if (pts.Count == 0) return (prism ? 0 : -Math.PI, prism ? 500 : Math.PI, 0, 0);
        int Hits(double q) => pts.Count(p => grid.Hit(prism ? p + j.Axis * q : j.Pivot + (p - j.Pivot).RotateAbout(j.Axis, q)));
        int baseline = Hits(0);
        int allowed = baseline + Math.Max(3, pts.Count / 200);
        // small enough steps that no point jumps over a 3 mm cell between two checks
        double reachMm = prism ? 1 : Math.Max(1, pts.Max(p => p.DistanceToLine(j.Pivot, j.Axis)));
        double step = prism ? 1.5 : Math.Min(Num.Rad(1), 1.5 / reachMm), max = prism ? 1500 : Math.PI;
        double Go(int dir)
        {
            double q = 0;
            while (Math.Abs(q) + step <= max + 1e-9)
            {
                if (Hits(q + dir * step) > allowed) return q;
                q += dir * step;
            }
            return q;
        }
        return (Go(-1), Go(1), baseline, pts.Count);
    }

    HashSet<BuiltLink> Descendants(BuiltLink l)
    {
        var set = new HashSet<BuiltLink> { l };
        bool grew = true;
        while (grew) { grew = false; foreach (var j in b.Joints) if (set.Contains(j.Parent) && set.Add(j.Child)) grew = true; }
        return set;
    }

    // ------------------------------------------------------------------ drive

    sealed record WheelModel(string Pos, Vec3 P, Vec3 Roller, double R);

    void TestDrive()
    {
        var wheels = b.Joints.Where(j => j.Wheel != null).ToList();
        Add("Wheels", "Four drive wheels", wheels.Count == 4 ? Verdict.Pass : Verdict.Fail,
            wheels.Count == 4 ? string.Join(", ", wheels.Select(w => $"{w.Name} {Mm(w.Pivot)}")) : $"found {wheels.Count}. Add the missing wheels to drive.wheels in the config.");
        if (wheels.Count == 0) return;
        var pos = wheels.Select(w => w.Name).ToHashSet();
        var expected = new[] { "frontleft", "frontright", "backleft", "backright" };
        Add("Wheels", "Named for the game's gamepad drive", expected.All(pos.Contains) ? Verdict.Pass : Verdict.Fail,
            "the game drives frontleft, frontright, backleft and backright; this robot has " + string.Join(", ", pos));
        foreach (var w in wheels)
        {
            var r = w.Pivot.Y >= 0 ? "left" : "right"; var f = w.Pivot.X >= 0 ? "front" : "back";
            if (f + r != w.Name) Add("Wheels", $"{w.Name} is where its name says", Verdict.Fail, $"it sits at the {f}-{r} of the robot");
        }
        var radii = wheels.Select(w => w.Wheel!.RadiusMm).ToList();
        Add("Wheels", "Same size", radii.Max() - radii.Min() < 0.03 * radii.Max() ? Verdict.Pass : Verdict.Fail,
            "radius " + string.Join(" / ", radii.Select(r => $"{r:0.#} mm")));
        var bottoms = wheels.Select(w => w.Pivot.Z - w.Wheel!.RadiusMm).ToList();
        Add("Wheels", "All four touch the floor", bottoms.Max() - bottoms.Min() < 2 ? Verdict.Pass : Verdict.Fail,
            bottoms.Max() - bottoms.Min() < 2 ? "level within 2 mm" : $"one wheel is {bottoms.Max() - bottoms.Min():0.#} mm higher: the robot would rock");
        if (!cfg.FrontSure)
        {
            var other = (cfg.ForwardAxis[0] == '+' ? "-" : "+") + cfg.ForwardAxis[1..];
            Add("Wheels", FrontName, Verdict.Warn, $"I'm not sure which end of this robot is the front. I guessed the CAD's {cfg.ForwardAxis} end. If the intake is at the other end, run again with --front {other}");
        }
        var axles = wheels.Select(w => w.Axis).ToList();
        Add("Wheels", "Axles line up across the robot", axles.All(a => Math.Abs(a.Y) > 0.999) ? Verdict.Pass : Verdict.Fail,
            axles.All(a => Math.Abs(a.Y) > 0.999) ? "every axle points left-right" : "an axle is not left-right: check upAxis/forwardAxis");
        if (wheels.Count == 4 && expected.All(pos.Contains))
        {
            Vec3 P(string n) => wheels.First(w => w.Name == n).Pivot;
            double sym = Math.Max(Math.Abs(P("frontleft").X - P("frontright").X), Math.Abs(P("backleft").X - P("backright").X));
            double track = Math.Max(Math.Abs(P("frontleft").Y + P("frontright").Y), Math.Abs(P("backleft").Y + P("backright").Y));
            Add("Wheels", "Wheels form a rectangle", sym < 5 && track < 5 ? Verdict.Pass : Verdict.Warn,
                $"wheelbase {P("frontleft").X - P("backleft").X:0} mm, track {P("frontleft").Y - P("frontright").Y:0} mm" + (sym < 5 && track < 5 ? "" : " (not symmetric: the robot will drift a little when strafing)"));
        }
        bool mecanum = wheels.All(w => w.Wheel!.Mecanum);
        Add("Wheels", "Mecanum wheels", mecanum ? Verdict.Pass : Verdict.Warn, mecanum
            ? "rollers: " + string.Join(", ", wheels.Select(w => $"{w.Name} {w.Wheel!.RollerHand}"))
            : "plain wheels: it drives and turns, but can't drive sideways. If they are mecanum, build again with --wheels mecanum.");
        if (!mecanum) { TestMotors(wheels); if (wheels.Count == 4 && expected.All(pos.Contains)) TestGamepad(wheels); return; }
        var hands = wheels.ToDictionary(w => w.Name, w => w.Wheel!.RollerHand);
        if (hands.Values.All(h => h is "left" or "right") && expected.All(hands.ContainsKey))
        {
            bool x = hands["frontleft"] == "right" && hands["backright"] == "right" && hands["frontright"] == "left" && hands["backleft"] == "left";
            Add("Wheels", "Rollers in an X pattern (seen from above)", x ? Verdict.Pass : Verdict.Warn,
                x ? "front-left and back-right rollers run one way, front-right and back-left the other: strafing works"
                  : (hands.Values.Distinct().Count() == 1 ? "the CAD uses the same mecanum wheel on all four corners" : "the CAD's mecanum wheels don't make an X")
                    + ". That's fine in the game: it puts its own wheel on each corner, the right way round. On the real robot, check that the rollers on top of the wheels point to the middle of the robot, or it can't drive sideways.");
        }
        else Add("Wheels", "Rollers in an X pattern (seen from above)", Verdict.Warn, "roller direction could not be read from the CAD; the game uses the usual X pattern");

        TestMotors(wheels);
        if (wheels.Count == 4 && expected.All(pos.Contains)) TestGamepad(wheels);
    }

    void TestMotors(List<BuiltJoint> wheels)
    {
        var m = cfg.Drive.Motor;
        foreach (var w in wheels)
        {
            var wc = w.Wheel!;
            bool has = wc.MotorGroup != "";
            Add("Motors", $"{w.Name} has a motor", has ? Verdict.Pass : Verdict.Warn,
                has ? $"{wc.MotorGroup.Split('/').Last()}: {wc.MotorCoupling}" : "I didn't find this wheel's motor in the CAD. That's fine in the game: every wheel gets its own motor there.");
        }
        var groups = wheels.Select(w => w.Wheel!.MotorGroup).Where(g => g != "").ToList();
        if (groups.Count != groups.Distinct().Count()) Add("Motors", "One motor per wheel", Verdict.Fail, "two wheels use the same motor");
        double speed = m.FreeSpeedRpm / 60 * 2 * Math.PI * wheels.Average(w => w.Wheel!.RadiusMm) / 1000;
        Add("Motors", "Motor model", Verdict.Pass, $"{m.Model}: {m.FreeSpeedRpm} rpm free speed, {m.StallTorqueNm} N·m stall, {m.EncoderTicksPerRev} ticks/rev → top speed about {speed:0.00} m/s");

        // Spin each motor alone and see which way the robot goes
        var model = Model(wheels);
        double rate = m.FreeSpeedRpm / 60 * 2 * Math.PI;
        foreach (var w in wheels)
        {
            var speeds = wheels.Select(o => o == w ? rate : 0.0).ToArray();
            var t = Twist(model, speeds);
            MotorTable.Add($"| {w.Name} | +1 | {Dir(t)} | {t.vx:0.00} | {t.vy:0.00} | {Num.Deg(t.wz):0} |");
            bool moves = Math.Abs(t.vx) > 0.02;
            bool diagonal = !wheels.All(x => x.Wheel!.Mecanum) || Math.Abs(t.vy) > 0.02;
            Add("Motors", $"{w.Name} motor turns its wheel", moves && diagonal ? Verdict.Pass : Verdict.Fail,
                $"power on this motor alone moves the robot {Dir(t)}");
        }
    }

    // Standard mecanum mixing: left stick = move (y forward, x right), right stick x = turn right.
    // The game does its own mixing; in the live game W/S, A/D and Q/E (and the sticks) map to these moves.
    static (double fl, double fr, double bl, double br) GameMix(double x, double y, double r) =>
        (y + x + r, y - x - r, y - x + r, y + x - r);

    void TestGamepad(List<BuiltJoint> wheels)
    {
        var model = Model(wheels);
        double rate = cfg.Drive.Motor.FreeSpeedRpm / 60 * 2 * Math.PI; // rad/s at full power
        var cases = new (string name, double x, double y, double r, string expect)[]
        {
            ("Left stick up", 0, 1, 0, "forward"),
            ("Left stick down", 0, -1, 0, "backward"),
            ("Left stick right", 1, 0, 0, "sideways (right)"),
            ("Left stick left", -1, 0, 0, "sideways (left)"),
            ("Right stick right", 0, 0, 1, "turn right"),
            ("Right stick left", 0, 0, -1, "turn left"),
            ("Left stick up-right", 0.7, 0.7, 0, "diagonal"),
            ("Up + right stick right", 0, 0.6, 0.4, "arc"),
            ("Sticks released", 0, 0, 0, "stop"),
        };
        double fwd = Twist(model, Speeds(GameMix(0, 1, 0), wheels, rate)).vx;
        bool slides = wheels.All(w => w.Wheel!.Mecanum); // plain wheels can't go sideways
        foreach (var c0 in cases)
        {
            var c = slides ? c0 : c0 with { expect = c0.expect.StartsWith("sideways") ? "stop" : c0.expect == "diagonal" ? "forward" : c0.expect };
            var mix = GameMix(c.x, c.y, c.r);
            // the game does not scale powers down; a real motor tops out at full power
            double peak = new[] { mix.fl, mix.fr, mix.bl, mix.br }.Max(Math.Abs);
            var t = Twist(model, Speeds(mix, wheels, rate));
            double v = Math.Sqrt(t.vx * t.vx + t.vy * t.vy);
            double reach = wheels.Max(w => Math.Sqrt(w.Pivot.X * w.Pivot.X + w.Pivot.Y * w.Pivot.Y)) / 1000;
            double spin = Math.Abs(t.wz) * reach; // m/s at the corners
            bool ok = c.expect switch
            {
                "forward" => t.vx > 0.05 && Math.Abs(t.vy) < 0.05 * Math.Abs(t.vx) && spin < 0.05 * Math.Abs(t.vx),
                "backward" => t.vx < -0.05 && Math.Abs(t.vy) < 0.05 * Math.Abs(t.vx) && spin < 0.05 * Math.Abs(t.vx),
                "sideways (right)" or "sideways (left)" => Math.Abs(t.vy) > 0.3 * Math.Abs(fwd) && Math.Abs(t.vx) < 0.05 * Math.Abs(t.vy) && spin < 0.05 * Math.Abs(t.vy),
                "turn right" or "turn left" => Math.Abs(t.wz) > 0.1 && v < 0.05 * spin,
                "diagonal" => t.vx > 0.05 && Math.Abs(t.vy) > 0.05 && spin < 0.1 * v,
                "arc" => t.vx > 0.05 && Math.Abs(t.wz) > 0.05,
                "stop" => v < 1e-9 && Math.Abs(t.wz) < 1e-9,
                _ => false,
            };
            // stick right must go right (vy < 0), right stick right must turn right (clockwise, wz < 0)
            if (c.expect.StartsWith("sideways") && ok && Math.Sign(t.vy) != -Math.Sign(c.x)) ok = false;
            if (c.expect.StartsWith("turn") && ok && Math.Sign(t.wz) != -Math.Sign(c.r)) ok = false;
            if (c.expect == "diagonal" && ok && t.vy > 0) ok = false;
            GamepadTable.Add($"| {c.name} | {c.x:0.0} / {c.y:0.0} / {c.r:0.0} | {mix.fl:0.00} {mix.fr:0.00} {mix.bl:0.00} {mix.br:0.00} | {Dir(t)} | {t.vx:0.00} | {t.vy:0.00} | {Num.Deg(t.wz):0} | {(ok ? "PASS" : "FAIL")} |"
                + (peak > 1 ? " power over 1 is clipped by the motor" : ""));
            Add("Gamepad", $"{c.name} → {c.expect}", ok ? Verdict.Pass : Verdict.Fail, $"robot moves {Dir(t)} (vx {t.vx:0.00} m/s, vy {t.vy:0.00} m/s, turn {Num.Deg(t.wz):0}°/s)");
        }
    }

    static double[] Speeds((double fl, double fr, double bl, double br) mix, List<BuiltJoint> wheels, double rate)
    {
        double Clip(double v) => Math.Clamp(v, -1, 1) * rate;
        return wheels.Select(w => w.Name switch
        {
            "frontleft" => Clip(mix.fl), "frontright" => Clip(mix.fr), "backleft" => Clip(mix.bl), _ => Clip(mix.br),
        }).ToArray();
    }

    List<WheelModel> Model(List<BuiltJoint> wheels) => wheels.Select(w =>
    {
        var wc = w.Wheel!;
        Vec3 e; // the way this wheel pushes: along the axis of the roller touching the floor (across it, the roller just rolls)
        if (!wc.Mecanum) e = new Vec3(1, 0, 0); // plain wheel: pushes forward
        else
        {
            // the game puts its own mecanum wheel on each corner, always in an X, whatever the CAD shows
            var hand = w.Name is "frontleft" or "backright" ? "right" : "left";
            e = hand == "left" ? new Vec3(1, 1, 0).Normalized() : new Vec3(1, -1, 0).Normalized();
        }
        return new WheelModel(w.Name, w.Pivot / 1000, e, wc.RadiusMm / 1000);
    }).ToList();

    /// <summary>
    /// Robot motion from wheel speeds (rad/s). Each wheel only pushes along the axis of its floor roller:
    /// (wheel rim speed · forward) · n = (v + ω × p) · n, with n along the roller (for a plain wheel: forward). Solved by least squares.
    /// </summary>
    static (double vx, double vy, double wz) Twist(List<WheelModel> wheels, double[] omega)
    {
        int n = wheels.Count;
        var A = new double[n, 3]; var bb = new double[n];
        for (int i = 0; i < n; i++)
        {
            var w = wheels[i];
            var nrm = w.Roller;
            double dn = nrm.X;                             // wheel pushes along +x
            A[i, 0] = nrm.X; A[i, 1] = nrm.Y; A[i, 2] = w.P.X * nrm.Y - w.P.Y * nrm.X;
            bb[i] = omega[i] * w.R * dn;
        }
        // normal equations 3x3
        var M = new double[3, 3]; var r = new double[3];
        for (int i = 0; i < n; i++)
            for (int a = 0; a < 3; a++) { r[a] += A[i, a] * bb[i]; for (int c = 0; c < 3; c++) M[a, c] += A[i, a] * A[i, c]; }
        // plain wheels, or rollers that all run one way, say nothing about one direction: take the smallest motion that fits
        for (int a = 0; a < 3; a++) M[a, a] += 1e-7;
        var x = Solve3(M, r);
        return (x[0], x[1], x[2]);
    }

    static double[] Solve3(double[,] M, double[] r)
    {
        double D(double[,] m) => m[0, 0] * (m[1, 1] * m[2, 2] - m[1, 2] * m[2, 1]) - m[0, 1] * (m[1, 0] * m[2, 2] - m[1, 2] * m[2, 0]) + m[0, 2] * (m[1, 0] * m[2, 1] - m[1, 1] * m[2, 0]);
        double det = D(M);
        if (Math.Abs(det) < 1e-14) return new double[3];
        var res = new double[3];
        for (int k = 0; k < 3; k++)
        {
            var c = (double[,])M.Clone();
            for (int i = 0; i < 3; i++) c[i, k] = r[i];
            res[k] = D(c) / det;
        }
        return res;
    }

    static string Dir((double vx, double vy, double wz) t)
    {
        var parts = new List<string>();
        double v = Math.Sqrt(t.vx * t.vx + t.vy * t.vy);
        if (Math.Abs(t.vx) > 0.02 && Math.Abs(t.vx) > 0.2 * v) parts.Add(t.vx > 0 ? "forward" : "backward");
        if (Math.Abs(t.vy) > 0.02 && Math.Abs(t.vy) > 0.2 * v) parts.Add(t.vy > 0 ? "left" : "right");
        if (Math.Abs(t.wz) > 0.1) parts.Add(t.wz > 0 ? "turning left" : "turning right");
        return parts.Count == 0 ? "stays still" : string.Join(" + ", parts);
    }

    static string Mm(Vec3 v) => $"({v.X:0}, {v.Y:0}, {v.Z:0}) mm";
}
