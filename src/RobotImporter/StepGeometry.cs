using System.Runtime.InteropServices;
using System.Text;

namespace RobotImporter;

/// <summary>
/// Turns the solids in a STEP file into triangles and measurements. The work is done by native/stepreader.cpp with
/// OpenCASCADE, the CAD library that FreeCAD is made with. Both are part of this program: nothing has to be installed.
/// </summary>
public static partial class StepGeometry
{
    /// <summary>Change this when the reader gives other results, so that parts read by an older version are read again.</summary>
    const string ReaderVersion = "occt-8.0.2-1";

    // Paths are UTF-8. Returns how many solids were found, or -1 with the reason in error.
    [LibraryImport("stepreader", EntryPoint = "step_read", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int StepRead(string step, string folder, double linearDeflection, double angularDeflection, [Out] byte[] error, int errorSize);

    /// <summary>The parts from an earlier run on the same STEP file with the same settings, or null.</summary>
    public static ExtractResult? Cached(string stepPath, string outDir, RobotConfig cfg)
    {
        var stampFile = Path.Combine(outDir, "extract.stamp");
        if (!File.Exists(Path.Combine(outDir, "parts.json")) || !File.Exists(stampFile)) return null;
        return File.ReadAllText(stampFile) == Stamp(stepPath, cfg) ? Load(outDir) : null;
    }

    static string Stamp(string stepPath, RobotConfig cfg) => UrdfFile.Is(stepPath) ? UrdfFile.Stamp(stepPath) :
        FormattableString.Invariant($"{Fingerprint(stepPath)}|{cfg.MeshLinearDeflectionMm}|{cfg.MeshAngularDeflection}|{ReaderVersion}");

    /// <summary>Reads the geometry, unless the same STEP file was already read with the same settings.</summary>
    public static ExtractResult Extract(string stepPath, string outDir, RobotConfig cfg, Action<string> log)
    {
        if (Cached(stepPath, outDir, cfg) is { } ready)
        {
            log("Using the parts already read from this CAD file.");
            return ready;
        }

        Directory.CreateDirectory(outDir);
        var stampFile = Path.Combine(outDir, "extract.stamp");
        File.Delete(stampFile); // written last, so a run that was stopped halfway isn't used
        var parts = Path.Combine(outDir, "parts");
        if (Directory.Exists(parts)) Directory.Delete(parts, true);

        if (UrdfFile.Is(stepPath))
        {
            log("Reading the URDF and its shapes…");
            UrdfFile.Extract(stepPath, outDir, log);
            var read = Load(outDir);
            File.WriteAllText(stampFile, Stamp(stepPath, cfg));
            return read;
        }
        log("Reading the shapes in the STEP file (big robots take a few minutes)…");
        var error = new byte[1024];
        int solids;
        try
        {
            solids = StepRead(Path.GetFullPath(stepPath), Path.GetFullPath(outDir), cfg.MeshLinearDeflectionMm, cfg.MeshAngularDeflection, error, error.Length);
        }
        catch (DllNotFoundException e)
        {
            // only when it is run from the source: the published program has the reader inside
            throw new InvalidOperationException("The STEP reader hasn't been built. See \"Build\" in README.md.", e);
        }
        if (solids < 0) throw new InvalidDataException(Encoding.UTF8.GetString(error, 0, Math.Max(0, Array.IndexOf(error, (byte)0))));
        var result = Load(outDir);
        File.WriteAllText(stampFile, Stamp(stepPath, cfg));
        log($"{solids} solids read.");
        return result;
    }

    public static ExtractResult Load(string outDir)
    {
        var r = Json.Load<ExtractResult>(Path.Combine(outDir, "parts.json"));
        r.Folder = outDir;
        // pollen (2.8 in) or nectar (3.6 in) drawn in the CAD to show where they go: named like one, and as wide as it is tall and deep
        bool Piece(CadPart p)
        {
            var s = p.Box.Size; double lo = Math.Min(s.X, Math.Min(s.Y, s.Z)), hi = Math.Max(s.X, Math.Max(s.Y, s.Z));
            return System.Text.RegularExpressions.Regex.IsMatch(p.Label, "pollen|nectar", System.Text.RegularExpressions.RegexOptions.IgnoreCase) && lo > 60 && hi < 105 && hi - lo < 4;
        }
        r.GamePieces = r.Parts.Where(Piece).Select(p => p.Label).ToList();
        if (r.GamePieces.Count > 0) r.Parts.RemoveAll(Piece);
        if (r.Parts.Count == 0) throw new InvalidDataException("The CAD file has no solid parts in it (only surfaces or nothing). Export solids from your CAD program.");
        return r;
    }

    /// <summary>Tells one file from another (64-bit FNV-1a). .NET's own hashes would need OpenSSL to be installed on Linux.</summary>
    public static string Fingerprint(string file)
    {
        ulong hash = 14695981039346656037;
        long length = 0;
        var buffer = new byte[1 << 20];
        using var stream = File.OpenRead(file);
        for (int read; (read = stream.Read(buffer)) > 0; length += read)
            foreach (var b in buffer.AsSpan(0, read)) hash = (hash ^ b) * 1099511628211;
        return $"{hash:X16}-{length}";
    }
}
