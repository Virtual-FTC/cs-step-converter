using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace RobotImporter;

/// <summary>What the STEP reader (native/stepreader.cpp) and the URDF reader (UrdfFile.cs) write to parts.json.</summary>
public sealed class ExtractResult
{
    public string Source { get; set; } = "";
    public string Units { get; set; } = "mm";
    public List<CadPart> Parts { get; set; } = new();
    /// <summary>The joints a URDF lists. null: a STEP file, which has none, so they have to be found.</summary>
    public List<CadJoint>? Joints { get; set; }
    /// <summary>What the URDF says the robot weighs, when that is likely.</summary>
    public double? MassKg { get; set; }
    /// <summary>What the team should know about the file.</summary>
    public List<string> Notes { get; set; } = new();
    [JsonIgnore] public string Folder = "";
    /// <summary>Names of pollen and nectar that were drawn in the CAD file. They are not part of the robot, so they were taken out of Parts.</summary>
    [JsonIgnore] public List<string> GamePieces = new();
}

/// <summary>A joint the CAD file itself lists, in the CAD's axes.</summary>
public sealed class CadJoint
{
    public string Name { get; set; } = "";
    public string Type { get; set; } = "";
    /// <summary>Assembly paths of the two links. The parent of a joint on the base is "".</summary>
    public string Parent { get; set; } = "";
    public string Child { get; set; } = "";
    public double[] Point { get; set; } = new double[3];
    public double[] Axis { get; set; } = new double[3];
    /// <summary>Degrees, or mm when it slides. null: no limits.</summary>
    public double? Lower { get; set; }
    public double? Upper { get; set; }
    [JsonIgnore] public bool Slides => Type == "prismatic";
    [JsonIgnore] public Vec3 AxisV => Vec3.From(Axis).Normalized();
}

public sealed class CadPart
{
    public int Id { get; set; }
    public string Label { get; set; } = "";
    public List<string> Path { get; set; } = new();
    public string Stl { get; set; } = "";
    public int Triangles { get; set; }
    public double Volume { get; set; }
    public double Area { get; set; }
    public double[] BboxMin { get; set; } = new double[3];
    public double[] BboxMax { get; set; } = new double[3];
    public double[] CenterOfMass { get; set; } = new double[3];
    public double[][]? InertiaAxes { get; set; }
    public double[]? InertiaMoments { get; set; }
    public List<CadCylinder> Cylinders { get; set; } = new();

    [JsonIgnore] public Box3 Box => new(Vec3.From(BboxMin), Vec3.From(BboxMax));
    [JsonIgnore] public Vec3 Center => Vec3.From(CenterOfMass);
    /// <summary>Assembly path including the part itself, e.g. "Robot/Drive/Wheel FL/Roller 3".</summary>
    [JsonIgnore] public string FullPath => string.Join("/", Path.Append(Label));
    [JsonIgnore] public string GroupPath => string.Join("/", Path);
}

public sealed class CadCylinder
{
    public double Radius { get; set; }
    public double[] Axis { get; set; } = new double[3];
    public double[] Point { get; set; } = new double[3];
    public double Area { get; set; }
    [JsonIgnore] public Vec3 AxisV => Vec3.From(Axis).Normalized();
    [JsonIgnore] public Vec3 PointV => Vec3.From(Point);
}

// ---------------------------------------------------------------- config file

/// <summary>robot.config.json: written by "init" from what was found in the CAD file, edited by the user, read by "build".</summary>
public sealed class RobotConfig
{
    public string _readme { get; set; } = "Made by RobotImporter. Edit it, then run: RobotImporter build robot.config.json. Lengths are millimetres in the CAD file's own axes; angles are degrees.";
    public string RobotName { get; set; } = "My Robot";
    /// <summary>The CAD file: a STEP file or a general URDF.</summary>
    public string StepFile { get; set; } = "";
    public string OutputFolder { get; set; } = "";
    public double MeshLinearDeflectionMm { get; set; } = 0.5;
    public double MeshAngularDeflection { get; set; } = 0.35;
    /// <summary>Simplifies the meshes on a grid of this size (mm). 0 keeps every triangle.</summary>
    public double SimplifyGridMm { get; set; } = 1.5;
    public int MaxTrianglesPerLink { get; set; } = 150000;
    /// <summary>"auto" or an axis of the CAD file: +X -X +Y -Y +Z -Z.</summary>
    public string UpAxis { get; set; } = "auto";
    public string ForwardAxis { get; set; } = "auto";
    /// <summary>false: nothing in the CAD says which end is the front, so forwardAxis is only a guess and the importer warns.</summary>
    public bool FrontSure { get; set; } = true;
    public double RobotMassKg { get; set; } = 12;
    /// <summary>2: the newest version of the game's robot files, robotfile.vrsbot. 1: the same robot, also under the older name for games that don't know that yet. 0: the oldest, for the website's game. The game folder says which it is (fileVersion in its robot file).</summary>
    public int FileVersion { get; set; } = UsualVersion;
    /// <summary>Not the newest: the games that are out can't open version 2 yet.</summary>
    public const int UsualVersion = 1;
    [JsonIgnore] public bool IsV0 => FileVersion == 0;
    /// <summary>What configs said before there were file versions: website is v0, offline is v1. It is read, but not written any more.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Target { get => null; set { if (!string.IsNullOrEmpty(value)) FileVersion = value.Equals("website", StringComparison.OrdinalIgnoreCase) ? 0 : 1; } }
    /// <summary>What to build. File version 0 can't have turning turrets or a dual shooter, so there it is one shooter that shoots one way. The settings themselves keep what the robot really has, for version 1.</summary>
    public MechanismsConfig ForGame() => IsV0 ? Mechanisms.ForWebsite() : Mechanisms;
    public DriveConfig Drive { get; set; } = new();
    public MechanismsConfig Mechanisms { get; set; } = new();
    public List<LinkConfig> Links { get; set; } = new();
    public List<JointConfig> Joints { get; set; } = new();
    public List<string> Notes { get; set; } = new();
}

/// <summary>Picking up and shooting game pieces. The game does both with invisible boxes (&lt;collider&gt; tags) run by motors 4 and 5.</summary>
public sealed class MechanismsConfig
{
    public string _help { get; set; } = "pickup: front, back, left, right or none. shoot: front, back, left, right, turret or none. shooterKind: flywheel or catapult. turret: none, 360, or from..to in degrees (0 = front, + = left). distance: near, medium or far from the raised bin. holds: 4 at most. In the game, R/F run the intake and V/C the shooter.";
    /// <summary>Side of the robot that picks up: front, back, left, right, or none.</summary>
    public string Pickup { get; set; } = "front";
    /// <summary>Where it shoots: front, back, left, right, turret (aims at the closer bin by itself) or none.</summary>
    public string Shoot { get; set; } = "none";
    /// <summary>false: the way it shoots is only a guess. The importer then asks, or warns when nobody is there to answer.</summary>
    public bool ShootSure { get; set; } = true;
    /// <summary>single: one shooter, pollen only. dual: a second shooter for nectar (motor 6, T / G keys).</summary>
    public string Shooters { get; set; } = "single";
    /// <summary>flywheel, or catapult: the same shot in a higher arc, still one piece at a time.</summary>
    public string ShooterKind { get; set; } = "flywheel";
    /// <summary>How far a turret turns: none, 360, or from..to in degrees (0 = the robot's front, + = left).</summary>
    public string Turret { get; set; } = "none";
    /// <summary>auto: the turret turns and aims in the game on this computer; a game that can't turn it (the website's, for now) shoots one fixed way. front: always one fixed way. game: the older way of leaving the aiming to a game; elsewhere that shot goes straight up.</summary>
    public string TurretAim { get; set; } = "auto";
    /// <summary>Which way it shoots on the website: front, back, left or right. auto: the side a fixed shooter points, or for a turret the front (or the side nearest the middle of its range).</summary>
    public string WebsiteShoot { get; set; } = "auto";

    public MechanismsConfig ForWebsite()
    {
        var m = (MechanismsConfig)MemberwiseClone();
        m.Shooters = "single";
        m.Turret = "none";
        m.Blocker = m.FlipBar = false; // its game can't move them
        if (Shoot != "none") m.Shoot = RobotImporter.Mechanisms.Sides.Contains(WebsiteShoot) ? WebsiteShoot : RobotImporter.Mechanisms.OneWay(this);
        return m;
    }
    /// <summary>Assembly paths of the parts that turn with the turret. Found from the names.</summary>
    public List<string> TurretGroups { get; set; } = new();
    /// <summary>A point on the line the turret turns about, in the CAD's axes. Found from its biggest upright round parts.</summary>
    public double[]? TurretPivotMm { get; set; }
    /// <summary>The way the turret faces in the CAD: degrees, 0 = the robot's front, + = left. Found from its flywheel or camera.</summary>
    public double TurretRestDegrees { get; set; } = 0;
    public double TurretDegreesPerSecond { get; set; } = 180;
    public string _flipBar { get; set; } = "flipBar: does the robot have a flip-down bar at the bottom for knocking pollen off the flower? It swings in the offline BioBuzz game (N key or the Back/View button); on the website it stays folded. flipBarGroups: the parts that swing. flipBarPivotMm: a point on the hinge line. flipBarDegrees: how far it swings towards flipBarSide. The CAD should show it folded up.";
    public bool FlipBar { get; set; } = false;
    /// <summary>Assembly paths of the parts that swing. Guessed from the names, then picked by the team.</summary>
    public List<string> FlipBarGroups { get; set; } = new();
    /// <summary>A point on the hinge line, in the CAD's axes.</summary>
    public double[]? FlipBarPivotMm { get; set; }
    public string FlipBarSide { get; set; } = "front";
    /// <summary>How far it swings from where the CAD shows it, folded up, until it is down.</summary>
    public double FlipBarDegrees { get; set; } = 0;
    public double FlipBarDegreesPerSecond { get; set; } = 270;
    public string _blocker { get; set; } = "blocker: does the robot have a blocker device that slides up? It slides in the offline BioBuzz game (B key or right trigger); on the website it stays down. blockerGroups: the parts that slide. blockerTravelMm: how far up. The CAD should show it lowered.";
    public bool Blocker { get; set; } = false;
    /// <summary>Assembly paths of the parts that slide up. Guessed from the names, then picked by the team.</summary>
    public List<string> BlockerGroups { get; set; } = new();
    /// <summary>How far it slides up from where the CAD shows it.</summary>
    public double BlockerTravelMm { get; set; } = 0;
    public double BlockerMmPerSecond { get; set; } = 400;
    /// <summary>Dual shooter with two lanes side by side: the middle of each one's flywheel in the CAD's axes, and its radius. null: both shoot from the robot's middle.</summary>
    public double[]? PollenFlywheelMm { get; set; }
    public double[]? NectarFlywheelMm { get; set; }
    /// <summary>near, medium or far: how far from the raised bin the shot is aimed for.</summary>
    public string Distance { get; set; } = "medium";
    /// <summary>How many pieces it holds at once, nectar included. The rule is 4 at most.</summary>
    public int Holds { get; set; } = 4;
    public string _heldMm { get; set; } = "heldMm: where held pieces sit in the offline game, when the importer picked bad places. null: it picks them. Otherwise one [forward, left, up] for each piece, in mm: forward and left from the robot's middle, up from the floor. The piece that is shot first comes first. report.md lists the places it uses now.";
    /// <summary>The team's own places for held pieces (robot frame, mm), first shot first. null: found from the CAD.</summary>
    public List<double[]>? HeldMm { get; set; }
    /// <summary>How many of those are nectar on a dual-shooter robot, in a game that can't mix them freely. The rest are pollen.</summary>
    public int NectarHolds { get; set; } = 1;
    /// <summary>Parts the importer took for the intake and the shooter (for your information).</summary>
    public List<string> IntakeParts { get; set; } = new();
    public List<string> ShooterParts { get; set; } = new();
}

public sealed class DriveConfig
{
    public string Type { get; set; } = "mecanum";
    public MotorSpec Motor { get; set; } = new();
    public List<WheelConfig> Wheels { get; set; } = new();
}

public sealed class MotorSpec
{
    public string Model { get; set; } = "goBILDA 5203 Yellow Jacket 19.2:1 (312 RPM)";
    public double FreeSpeedRpm { get; set; } = 312;
    public double GearRatio { get; set; } = 19.2;
    public double StallTorqueNm { get; set; } = 2.38;
    public double EncoderTicksPerRev { get; set; } = 537.7;
    /// <summary>What the game's &lt;motor&gt; tag gets: brand number, a whole-number ratio (the game uses int.TryParse) and torque in the game's units. These defaults are what the game has been tested with.</summary>
    public int GameBrand { get; set; } = 3;
    public int GameRatio { get; set; } = 20;
    public double GameTorque { get; set; } = 297.4;
}

public sealed class WheelConfig
{
    /// <summary>frontleft, frontright, backleft or backright: the drive names the game's gamepad code uses.</summary>
    public string Position { get; set; } = "";
    /// <summary>Assembly paths of the parts that make up the wheel (hub, rollers…). They are left out of the meshes: the game draws its own wheels.</summary>
    public List<string> Groups { get; set; } = new();
    public double[] CenterMm { get; set; } = new double[3];
    public double[] Axis { get; set; } = new double[3];
    public double RadiusMm { get; set; }
    public double WidthMm { get; set; }
    public bool Mecanum { get; set; } = true;
    /// <summary>Roller direction seen from above: "left" or "right" handed, or "unknown".</summary>
    public string RollerHand { get; set; } = "unknown";
    /// <summary>Value of the type attribute on the &lt;wheel&gt; tag: "2:0" is the game's mecanum wheel, "0:0" its plain wheel. Never empty.</summary>
    public string GameWheelType { get; set; } = "2:0";
    public string MotorGroup { get; set; } = "";
    public string MotorCoupling { get; set; } = "unknown";
    public bool ReverseMotor { get; set; } = false;

    public void SetKind(bool mecanum)
    {
        Mecanum = mecanum;
        GameWheelType = mecanum ? "2:0" : "0:0";
        if (!mecanum) RollerHand = "none"; else if (RollerHand == "none") RollerHand = "unknown";
    }
}

public sealed class LinkConfig
{
    public string Name { get; set; } = "";
    /// <summary>Assembly paths (or part paths) whose parts belong to this link. "*" means every part not used elsewhere.</summary>
    public List<string> Groups { get; set; } = new();
}

public sealed class JointConfig
{
    public string Name { get; set; } = "";
    public bool Enabled { get; set; } = true;
    /// <summary>revolute, continuous, prismatic or fixed.</summary>
    public string Type { get; set; } = "revolute";
    public string Parent { get; set; } = "base";
    public string Child { get; set; } = "";
    public double[] PivotMm { get; set; } = new double[3];
    public double[] Axis { get; set; } = new double[3];
    /// <summary>Degrees (revolute) or mm (prismatic). null = find the free range by sweeping the joint.</summary>
    public double? Lower { get; set; }
    public double? Upper { get; set; }
    public double EffortNm { get; set; } = 5;
    public double VelocityRadS { get; set; } = 3;
    public string DetectedBy { get; set; } = "";
    /// <summary>The CAD file lists this joint, so its place, axis and limits are the team's own.</summary>
    public bool FromCad { get; set; }
}

public static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        TypeInfoResolver = JsonTypes.Default,
    };
    public static T Load<T>(string path) => JsonSerializer.Deserialize(File.ReadAllText(path), Info<T>())
        ?? throw new InvalidDataException(path + " is empty");
    public static void Save<T>(string path, T value) => File.WriteAllText(path, JsonSerializer.Serialize(value, Info<T>()));
    public static T Copy<T>(T value) => JsonSerializer.Deserialize(JsonSerializer.Serialize(value, Info<T>()), Info<T>())!;
    static JsonTypeInfo<T> Info<T>() => (JsonTypeInfo<T>)Options.GetTypeInfo(typeof(T));
}

/// <summary>The code to read and write these is made when the program is built: a native program can't make it while it runs.</summary>
[JsonSerializable(typeof(ExtractResult))]
[JsonSerializable(typeof(CadPart))]
[JsonSerializable(typeof(RobotConfig))]
[JsonSerializable(typeof(PreviewFile))]
public sealed partial class JsonTypes : JsonSerializerContext { }
