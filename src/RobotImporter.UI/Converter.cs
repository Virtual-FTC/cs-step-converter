using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RobotImporter.UI;

/// <summary>One line of the test results, such as "[PASS] Wheels: Four drive wheels — found 4".</summary>
public sealed record Check(string Verdict, string Title, string Detail)
{
    public string Mark => Verdict switch { "PASS" => "✓", "WARN" => "!", _ => "✕" };
    public string Colour => Verdict switch { "PASS" => "#3FA66B", "WARN" => "#D9982B", _ => "#D9534F" };
}

public sealed class Outcome
{
    public int ExitCode;
    public string? GameFolder, Report, Preview, Error;
    public readonly List<Check> Checks = new();
}

/// <summary>Runs the RobotImporter program, which does all the work, and reads what it says.</summary>
public static partial class Converter
{
    /// <summary>The program next to this one. When this is run from its source, ROBOT_IMPORTER says where it is.</summary>
    public static string? Find()
    {
        var name = OperatingSystem.IsWindows() ? "RobotImporter.exe" : "RobotImporter";
        return new[] { Environment.GetEnvironmentVariable("ROBOT_IMPORTER"), Path.Combine(AppContext.BaseDirectory, name) }.FirstOrDefault(File.Exists);
    }

    public static async Task<Outcome> Run(string program, IEnumerable<string> arguments, Action<string> line, CancellationToken stop)
    {
        var start = new ProcessStartInfo(program)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in arguments) start.ArgumentList.Add(a);
        using var p = Process.Start(start) ?? throw new InvalidOperationException("RobotImporter could not be started.");
        using var _ = stop.Register(() => { try { p.Kill(true); } catch (InvalidOperationException) { } }); // it may just have finished
        p.StandardInput.Close();

        var result = new Outcome();
        async Task Read(StreamReader from)
        {
            while (await from.ReadLineAsync() is { } text)
            {
                lock (result) Understand(result, text);
                line(text);
            }
        }
        await Task.WhenAll(Read(p.StandardOutput), Read(p.StandardError));
        await p.WaitForExitAsync(CancellationToken.None);
        stop.ThrowIfCancellationRequested();
        result.ExitCode = p.ExitCode;
        return result;
    }

    static void Understand(Outcome r, string text)
    {
        if (CheckLine().Match(text) is { Success: true } m) r.Checks.Add(new(m.Groups[1].Value, m.Groups[2].Value, InWindowWords(m.Groups[3].Value)));
        else if (text.StartsWith("Game folder: ")) r.GameFolder = text["Game folder: ".Length..].Trim();
        else if (text.StartsWith("Preview: ")) r.Preview = text["Preview: ".Length..].Trim();
        else if (text.StartsWith("Report: ")) r.Report = text["Report: ".Length..].Trim();
        else if (text.StartsWith("ERROR: ")) r.Error = text["ERROR: ".Length..].Trim();
    }

    /// <summary>What to do about it is said for the command line. Here there is a question for it.</summary>
    static string InWindowWords(string s) =>
        s.Replace("run again with --shoot front, back, left or right", "answer \"Which way does it shoot?\" and convert it again")
         .Replace("run again with --held", "open \"If it picks the wrong parts\" and fill in where held pieces sit:");

    [GeneratedRegex(@"^\s+\[(PASS|WARN|FAIL)\s*\] (.*?)(?: — |: (?="")|$)(.*)$")]
    private static partial Regex CheckLine();

    /// <summary>The robot's own folder, where RobotImporter puts everything: next to the STEP file, or in another folder.</summary>
    public static string WorkFolder(string step, string? inside = null) =>
        Path.Combine(inside ?? Path.GetDirectoryName(Path.GetFullPath(step))!, Path.GetFileNameWithoutExtension(step) + " import");

    /// <summary>The answers in a robot.config.json, by the name of the flag they are for. Empty when there is none, or it can't be read.</summary>
    public static Dictionary<string, string> SavedAnswers(string configFile)
    {
        var a = new Dictionary<string, string>();
        if (!File.Exists(configFile)) return a;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(configFile), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            var root = doc.RootElement;
            void Take(JsonElement from, string key, string flag)
            {
                if (!from.TryGetProperty(key, out var v)) return;
                var s = v.ValueKind switch { JsonValueKind.String => v.GetString(), JsonValueKind.True => "yes", JsonValueKind.False => "no", _ => null };
                if (!string.IsNullOrEmpty(s)) a[flag] = s;
            }
            Take(root, "robotName", "name"); Take(root, "target", "target"); // from before there were file versions
            Take(root, "forwardAxis", "front");
            if (root.TryGetProperty("fileVersion", out var version) && version.TryGetInt32(out int number)) a["file-version"] = "v" + number;
            if (root.TryGetProperty("mechanisms", out var m))
            {
                Take(m, "pickup", "intake"); Take(m, "shoot", "shoot"); Take(m, "shootSure", "sure"); Take(m, "shooters", "shooter"); Take(m, "shooterKind", "shooter-kind");
                Take(m, "turret", "turret"); Take(m, "websiteShoot", "website-shoot"); Take(m, "flipBar", "flipbar"); Take(m, "blocker", "blocker");
            }
            if (root.TryGetProperty("drive", out var d) && d.TryGetProperty("wheels", out var wheels) && wheels.ValueKind == JsonValueKind.Array && wheels.GetArrayLength() > 0)
                a["wheels"] = wheels.EnumerateArray().All(w => w.TryGetProperty("mecanum", out var yes) && yes.ValueKind == JsonValueKind.True) ? "mecanum" : "plain";
        }
        catch (Exception e) when (e is JsonException or IOException or InvalidOperationException or UnauthorizedAccessException) { a.Clear(); }
        if (a.Remove("target", out var target)) a["file-version"] = target == "website" ? "v0" : "v1";
        if (a.Remove("sure", out var sure) && sure == "no" && a.GetValueOrDefault("shoot") != "none") a.Remove("shoot"); // only a guess
        return a;
    }
}
