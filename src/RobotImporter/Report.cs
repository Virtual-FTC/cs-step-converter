using System.Text;

namespace RobotImporter;

public static class Report
{
    static string? Version => System.Reflection.CustomAttributeExtensions.GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(typeof(Report).Assembly)?.InformationalVersion;

    public static string Write(string path, RobotConfig cfg, Builder b, RobotTests t, GameFolder.Result check, string folder)
    {
        var sb = new StringBuilder();
        int fail = t.Results.Count(r => r.Verdict == Verdict.Fail) + check.Problems.Count;
        int warn = t.Results.Count(r => r.Verdict == Verdict.Warn) + check.Warnings.Count;
        sb.AppendLine($"# {GameFolder.CleanName(cfg.RobotName)}: import report");
        sb.AppendLine();
        sb.AppendLine($"Made {DateTime.Now:yyyy-MM-dd HH:mm} by RobotImporter {Version} from `{Path.GetFileName(cfg.StepFile)}`.");
        sb.AppendLine();
        sb.AppendLine(fail == 0 ? $"**All tests passed** ({warn} warning(s))." : $"**{fail} test(s) failed**, {warn} warning(s). Fix them in `robot.config.json` and run `RobotImporter build robot.config.json` again.");
        sb.AppendLine();
        sb.AppendLine($"Game folder: `{folder}`");
        sb.AppendLine();
        sb.AppendLine("## Put it in the game");
        if (!cfg.IsV0)
        {
            sb.AppendLine(cfg.FileVersion == 1 ? "1. Open the offline BioBuzz game (`Play BioBuzz.bat`)." : "1. Open a game that knows `.vrsbot` files. For older ones, make a v1 file first: `RobotImporter build robot.config.json --file-version v1`.");
            sb.AppendLine("2. Choose the game folder above, connect a gamepad, and drive: left stick moves, right stick turns.");
            sb.AppendLine("3. For the website, make a v0 file first: `RobotImporter build robot.config.json --file-version v0`.");
        }
        else
        {
        sb.AppendLine("1. Open https://robotimporter.vrobotsim.online/configpage.html (My Robots on the home page).");
        sb.AppendLine("2. Under **Choose the folder it made**, choose or drop the game folder above. The page should say " +
                      $"*Ready: {check.Wheels} wheels, {check.Megabytes:0.0} MB*.");
        sb.AppendLine("3. Press **Import into the game**, connect a gamepad, and drive: left stick moves, right stick turns.");
        }
        sb.AppendLine();
        sb.AppendLine("## Robot");
        sb.AppendLine($"- File version: v{cfg.FileVersion}{(cfg.FileVersion switch { 0 => " (for the website)", 1 => " (for older and newer games)", _ => " (only for games that know .vrsbot files)" })}.");
        sb.AppendLine($"- Axes: up = CAD {cfg.UpAxis}, forward = CAD {cfg.ForwardAxis}. The game folder uses the game's own format: STL in mm, joint origins in cm, y up, front = -z, left = -x.");
        sb.AppendLine($"- Drive: {cfg.Drive.Type}, {cfg.Drive.Wheels.Count} wheels, motor {cfg.Drive.Motor.Model}.");
        sb.AppendLine();
        sb.AppendLine("| URDF link | Name | Solids | Triangles | Mass (kg) |");
        sb.AppendLine("|---|---|---|---|---|");
        foreach (var l in b.Links)
            sb.AppendLine($"| {l.UrdfName} | {l.Name}{(l.IsWheel ? " (wheel: drawn by the game)" : "")} | {l.Parts.Count} | {(l.IsWheel ? "-" : l.Mesh.Triangles.ToString("N0"))} | {l.MassKg:0.00} |");
        sb.AppendLine();
        if (t.JointTable.Count > 0)
        {
            sb.AppendLine("## Joints");
            sb.AppendLine("| Joint | Type | Parent → child | Pivot (robot axes) | Axis | Free range | Limits written |");
            sb.AppendLine("|---|---|---|---|---|---|---|");
            foreach (var r in t.JointTable) sb.AppendLine(r);
            sb.AppendLine();
        }
        if (t.MotorTable.Count > 0)
        {
            sb.AppendLine("## Motor test: one motor at a time");
            sb.AppendLine("| Motor | Power | Robot moves | vx (m/s) | vy (m/s) | turn (°/s) |");
            sb.AppendLine("|---|---|---|---|---|---|");
            foreach (var r in t.MotorTable) sb.AppendLine(r);
            sb.AppendLine();
        }
        if (t.GamepadTable.Count > 0)
        {
            sb.AppendLine("## Gamepad test (simulated)");
            sb.AppendLine("Stick to wheel power: frontleft = y + x + r, frontright = y − x − r, backleft = y − x + r, backright = y + x − r (x = left stick right, y = left stick up, r = right stick right). Robot motion is worked out from the wheel positions and roller angles. vx > 0 is forward, vy > 0 is left, turn > 0 is to the left.");
            sb.AppendLine();
            sb.AppendLine("| Input | x / y / r | Powers FL FR BL BR | Robot moves | vx (m/s) | vy (m/s) | turn (°/s) | Result |");
            sb.AppendLine("|---|---|---|---|---|---|---|---|");
            foreach (var r in t.GamepadTable) sb.AppendLine(r);
            sb.AppendLine();
        }
        if (t.MechanismTable.Count > 0)
        {
            sb.AppendLine("## Picking up and shooting");
            sb.AppendLine("The game does both with invisible boxes (`<collider>` tags in the robot file). While motor 4 runs, a game piece that touches the intake box is held; while motor 5 runs, held pieces are pushed out of the shooter box along its forward axis. The shot is worked out with the game's own gravity, drag and time step to drop into the raised bin.");
            sb.AppendLine();
            sb.AppendLine("| Box | Side | Size / shot | Run by |");
            sb.AppendLine("|---|---|---|---|");
            foreach (var r in t.MechanismTable) sb.AppendLine(r);
            sb.AppendLine();
        }
        sb.AppendLine("## All tests");
        sb.AppendLine("| Result | Area | Test | Detail |");
        sb.AppendLine("|---|---|---|---|");
        foreach (var r in t.Results) sb.AppendLine($"| {r.Verdict.ToString().ToUpperInvariant()} | {r.Area} | {r.Name} | {r.Detail.Replace("|", "/")} |");
        sb.AppendLine($"| {(check.Ok ? "PASS" : "FAIL")} | Game folder | {GameFolder.CheckName(folder)} | {(check.Ok ? $"Ready: {check.Wheels} wheels, {check.Megabytes:0.0} MB" : string.Join(" ", check.Problems))} |");
        foreach (var w in check.Warnings) sb.AppendLine($"| WARN | Game folder | {GameFolder.CheckName(folder)} | {w} |");
        sb.AppendLine();
        var notes = cfg.Notes.Concat(Questions.WebsiteNotes(cfg)).Concat(b.Warnings).Distinct().ToList();
        if (notes.Count > 0)
        {
            sb.AppendLine("## Notes");
            foreach (var n in notes) sb.AppendLine("- " + n);
        }
        File.WriteAllText(path, sb.ToString());
        return path;
    }
}
