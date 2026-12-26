using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;

namespace RobotImporter;

/// <summary>Finds FreeCAD's command-line program and runs the embedded extraction script with it.</summary>
public static class FreeCad
{
    public static string ReadResource(string name)
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
            ?? throw new InvalidOperationException("Missing embedded resource " + name);
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }

    public static string? Find(string? configured)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(configured)) candidates.Add(configured);
        var env = Environment.GetEnvironmentVariable("FREECAD_CMD");
        if (!string.IsNullOrWhiteSpace(env)) candidates.Add(env);

        string[] names = OperatingSystem.IsWindows()
            ? new[] { "FreeCADCmd.exe", "freecadcmd.exe" }
            : new[] { "freecadcmd", "FreeCADCmd", "freecad.cmd" };
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(System.IO.Path.PathSeparator))
            foreach (var n in names) candidates.Add(System.IO.Path.Combine(dir, n));

        if (OperatingSystem.IsWindows())
        {
            foreach (var root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                                         Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                                         Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) + "\\Programs" })
            {
                if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;
                foreach (var d in Directory.GetDirectories(root, "FreeCAD*").OrderByDescending(x => x))
                    candidates.Add(System.IO.Path.Combine(d, "bin", "FreeCADCmd.exe"));
            }
        }
        else if (OperatingSystem.IsMacOS())
        {
            foreach (var app in new[] { "/Applications/FreeCAD.app", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + "/Applications/FreeCAD.app" })
            {
                candidates.Add(app + "/Contents/Resources/bin/freecadcmd");
                candidates.Add(app + "/Contents/MacOS/FreeCADCmd");
            }
        }
        else
        {
            candidates.AddRange(new[] { "/usr/bin/freecadcmd", "/usr/local/bin/freecadcmd", "/snap/bin/freecad.cmd", "/opt/mamba/envs/fc/bin/freecadcmd" });
        }
        return candidates.FirstOrDefault(File.Exists);
    }

    /// <summary>The parts from an earlier run on the same STEP file with the same settings, or null.</summary>
    public static ExtractResult? Cached(string stepPath, string outDir, RobotConfig cfg)
    {
        var stampFile = System.IO.Path.Combine(outDir, "extract.stamp");
        if (!File.Exists(System.IO.Path.Combine(outDir, "parts.json")) || !File.Exists(stampFile)) return null;
        return File.ReadAllText(stampFile) == Stamp(stepPath, cfg, ReadResource("freecad_extract.py")) ? Load(outDir) : null;
    }

    static string Stamp(string stepPath, RobotConfig cfg, string script) =>
        Hash(File.ReadAllBytes(stepPath)) + "|" + cfg.MeshLinearDeflectionMm + "|" + cfg.MeshAngularDeflection + "|" + Hash(System.Text.Encoding.UTF8.GetBytes(script));

    /// <summary>Runs the extraction unless the same STEP file was already extracted with the same settings.</summary>
    public static ExtractResult Extract(string stepPath, string outDir, RobotConfig cfg, Action<string> log)
    {
        Directory.CreateDirectory(outDir);
        var script = ReadResource("freecad_extract.py");
        var stamp = Stamp(stepPath, cfg, script);
        var stampFile = System.IO.Path.Combine(outDir, "extract.stamp");
        var json = System.IO.Path.Combine(outDir, "parts.json");
        if (File.Exists(json) && File.Exists(stampFile) && File.ReadAllText(stampFile) == stamp)
        {
            log("FreeCAD: using the parts already extracted from this STEP file.");
            return Load(outDir);
        }

        var exe = Find(cfg.FreecadPath) ?? throw new FileNotFoundException(
            "FreeCAD was not found. Install FreeCAD 0.21 or newer from https://www.freecad.org/downloads.php, " +
            "or put the path of FreeCADCmd(.exe) in \"freecadPath\" in robot.config.json or in the FREECAD_CMD environment variable.");
        var scriptPath = System.IO.Path.Combine(outDir, "freecad_extract.py");
        File.WriteAllText(scriptPath, script);
        if (Directory.Exists(System.IO.Path.Combine(outDir, "parts"))) Directory.Delete(System.IO.Path.Combine(outDir, "parts"), true);

        log($"FreeCAD: reading the STEP file with {exe} (big robots take a few minutes)…");
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        psi.ArgumentList.Add(scriptPath);
        psi.Environment["RI_STEP"] = System.IO.Path.GetFullPath(stepPath);
        psi.Environment["RI_OUT"] = System.IO.Path.GetFullPath(outDir);
        psi.Environment["RI_LINEAR_DEFLECTION"] = cfg.MeshLinearDeflectionMm.ToString(System.Globalization.CultureInfo.InvariantCulture);
        psi.Environment["RI_ANGULAR_DEFLECTION"] = cfg.MeshAngularDeflection.ToString(System.Globalization.CultureInfo.InvariantCulture);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Could not start FreeCAD");
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        p.WaitForExit();
        File.WriteAllText(System.IO.Path.Combine(outDir, "freecad_output.txt"), stdout.Result + "\n" + stderr.Result);
        if (!File.Exists(json))
            throw new InvalidOperationException("FreeCAD did not finish reading the STEP file. See " + System.IO.Path.Combine(outDir, "freecad_output.txt"));
        File.WriteAllText(stampFile, stamp);
        var r = Load(outDir);
        log($"FreeCAD {r.FreecadVersion}: {r.Parts.Count} solids extracted.");
        return r;
    }

    public static ExtractResult Load(string outDir)
    {
        var r = Json.Load<ExtractResult>(System.IO.Path.Combine(outDir, "parts.json"));
        r.Folder = outDir;
        // pollen (2.8 in) or nectar (3.6 in) drawn in the CAD to show where they go: named like one, and as wide as it is tall and deep
        bool Piece(CadPart p)
        {
            var s = p.Box.Size; double lo = Math.Min(s.X, Math.Min(s.Y, s.Z)), hi = Math.Max(s.X, Math.Max(s.Y, s.Z));
            return System.Text.RegularExpressions.Regex.IsMatch(p.Label, "pollen|nectar", System.Text.RegularExpressions.RegexOptions.IgnoreCase) && lo > 60 && hi < 105 && hi - lo < 4;
        }
        r.GamePieces = r.Parts.Where(Piece).Select(p => p.Label).ToList();
        if (r.GamePieces.Count > 0) r.Parts.RemoveAll(Piece);
        if (r.Parts.Count == 0) throw new InvalidDataException("The STEP file has no solid parts in it (only surfaces or nothing). Export solids from your CAD program.");
        return r;
    }

    static string Hash(byte[] b) => Convert.ToHexString(SHA256.HashData(b))[..16];
}
