namespace RobotImporter;

/// <summary>What RobotImporterUI needs to show a robot before it's converted: every part's shape, how the robot stands, and what was found.</summary>
public sealed class PreviewFile
{
    public string UpAxis { get; set; } = "";
    public string ForwardAxis { get; set; } = "";
    /// <summary>The front worked out from the CAD, whatever was answered.</summary>
    public string FoundForwardAxis { get; set; } = "";
    /// <summary>The robot's own axes in the CAD: the floor between the wheels, and the directions to the front, the left and up.</summary>
    public double[] Origin { get; set; } = new double[3];
    public double[] Forward { get; set; } = new double[3];
    public double[] Left { get; set; } = new double[3];
    public double[] Up { get; set; } = new double[3];
    public int Wheels { get; set; }
    public List<PreviewPart> Parts { get; set; } = new();
}

public sealed class PreviewPart
{
    /// <summary>In CAD mm; relative to the preview file.</summary>
    public string Stl { get; set; } = "";
    public string Path { get; set; } = "";
    public int Triangles { get; set; }
    /// <summary>From corner to corner, mm.</summary>
    public double Size { get; set; }
    /// <summary>wheel, turret, blocker, flipbar, joint, or nothing.</summary>
    public string Kind { get; set; } = "";
}

public static class Preview
{
    public static string Write(string step, string work, ExtractResult cad, string front)
    {
        var none = new Action<string>(_ => { });
        var cfg = new Analyzer(cad, none).MakeConfig(step, "robot", work);
        var found = cfg.ForwardAxis;
        var opts = new Dictionary<string, string> { ["front"] = front };
        if (Questions.NewFront(cfg, opts)) cfg = new Analyzer(cad, none).MakeConfig(step, "robot", work, front);
        var frame = Builder.FrameOf(cfg, cad);
        var m = cfg.Mechanisms;

        string Kind(CadPart p)
        {
            bool In(IEnumerable<string> groups) => groups.Any(g => Analyzer.InGroup(p, g));
            if (cfg.Drive.Wheels.Any(w => In(w.Groups))) return "wheel";
            if (m.Shoot == Mechanisms.Turret && In(m.TurretGroups)) return "turret";
            if (m.Blocker && In(m.BlockerGroups)) return "blocker";
            if (m.FlipBar && In(m.FlipBarGroups)) return "flipbar";
            var moving = cfg.Joints.Where(j => j.Enabled).Select(j => j.Child).ToHashSet();
            return In(cfg.Links.Where(l => moving.Contains(l.Name)).SelectMany(l => l.Groups).Where(g => g != "*")) ? "joint" : "";
        }
        var file = new PreviewFile
        {
            UpAxis = cfg.UpAxis, ForwardAxis = cfg.ForwardAxis, FoundForwardAxis = found, Wheels = cfg.Drive.Wheels.Count,
            Origin = frame.Origin.ToArray(), Forward = frame.Forward.ToArray(), Left = frame.Left.ToArray(), Up = frame.Up.ToArray(),
            Parts = cad.Parts.Select(p => new PreviewPart { Stl = p.Stl, Path = p.FullPath, Triangles = p.Triangles, Size = Math.Round(p.Box.Size.Length, 1), Kind = Kind(p) }).ToList(),
        };
        var path = Path.Combine(cad.Folder, "preview.json");
        Json.Save(path, file);
        return path;
    }
}
