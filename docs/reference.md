# Reference

For people who edit the config file, read the game folder, or change the program.

## How it works

| Step | How |
|---|---|
| Start from a STEP file | `StepFile.cs` reads the STEP header, units, part names and assembly tree. |
| Or from a general URDF | `UrdfFile.cs` puts every link where it is with all joints at 0, and `Solids.cs` splits the meshes into solids and finds their round faces. The joints, axes and limits come from the file, so the two "joints" steps below only check them. See [Using a URDF](urdf.md). |
| Read the shapes | `StepGeometry.cs` and `native/stepreader.cpp` use [Open CASCADE Technology](https://dev.opencascade.org) to turn every solid into a triangle mesh and to list its volume, bounding box, inertia axes and cylindrical faces. It is part of the program. Results are cached, so a rebuild after editing the config is instant. |
| Find 4 wheels (usually mecanum) | `Analyzer.cs`: round, disc-shaped assemblies at the bottom of the robot, of equal size, with axles in the same direction. Mecanum wheels are recognised by their rollers (many equal parts) or names. The roller angle is measured from the roller geometry, so a wheel mounted on the wrong side is caught. |
| Find the motors on those wheels | Parts named like motors (goBILDA 5202/5203/5204, REV HD Hex, Core Hex, UltraPlanetary, NeveRest…), or motor-sized cans, whose shaft is on the wheel axle (direct drive) or parallel to it (belt, chain or gears). |
| Check the pivot points / joints | A pivot is where two sub-assemblies share a shaft and its hole/bearing on **one** line. (Bolted parts share several parallel lines: a bolt pattern, so they are not treated as joints.) Sub-assemblies named like arms, lifts or slides with no shaft found are listed in the config, switched off, for you to finish. |
| Make sure the joints work, test them | Every joint is swept through its whole range in small steps and checked for collisions with the rest of the robot. The free range becomes the joint limits. The pivot point must be on the moving part and next to its parent. The link tree must have one root and no loops. |
| Create a config file | `robot.config.json`: everything that was found, in plain words and CAD millimetres, ready to edit. |
| Write the robot | `Builder.cs` writes `robotfile.vrsbot` and one `unitycomp_N.stl` per moving part, in the exact layout the game's importer reads (see below), with the drive motors wired to the game's four drive slots and a motor or servo for each mechanism joint. |
| Test the motors on the four wheels | Each motor is powered alone; the robot's motion is worked out from the wheel positions and the measured roller angles. Every wheel must have its own motor, and each motor must move the robot (diagonally, for mecanum). |
| Pick up and shoot (colliders) | `Mechanisms.cs` (a port of `mechanisms.py` in the Python Robot Importer) adds the game's invisible pick-up and shooting boxes: `<collider>` tags run by motor 4 (intake) and motor 5 (shooter). The intake side comes from parts named like an intake, or from the config. The shooting direction comes from which way the shooter's hood leans (`ShootWay.cs`); if it can't tell, the program asks or prints PLEASE CHECK. Held pieces wait inside the robot: in a clear path up to the shooter, in the open space between the intake and the shooter, or in a catapult's tray or a carousel's pockets (`HoldPath.cs`, `Pockets.cs`), or where `--held` puts them (games without `hold_path` support hold them in front of the robot instead). The shot's speed and angle are worked out with the game's own gravity, drag and time step so the piece drops into the raised bin. |
| Run it with a gamepad | The program simulates the game's own gamepad code (`InputActionManager.MecanumMotion` in UPM-RobotConstructorKit): forward, back, strafe both ways, turn both ways, diagonal, arc and stop. Each must move the robot the right way with no unwanted turning or drift. |
| The website's own check | `GameFolder.cs` is a C# port of `readGameFolder()` from the site's `robotFiles.mjs` (embedded in the program), plus the game's wiring rules (motor slots, motor directions, wheel corners, wheel type), the same ones `checks.py` in the Python Robot Importer uses. |

## The files it makes

They go in `MyRobot import`, next to the STEP file or URDF:

| File | What it is |
|---|---|
| `<robot> game folder/` | The robot for the game. |
| `robot.config.json` | What was found. Edit it, then run `RobotImporter build robot.config.json`. |
| `report.md` | Every test with PASS / WARN / FAIL, the joints, and the motor and gamepad tests. |
| `extracted/` | The shapes from the STEP file, kept so they don't have to be read again. You can delete it. |

The exit code is 0 when every test passed and 2 when one failed.

## The config file

Lengths are millimetres in the STEP file's own axes; angles are degrees. The most useful settings:

| Setting | Meaning |
|---|---|
| `robotName` | Name shown in the game (40 characters, no `\ / : * ? " < > \| .`). |
| `upAxis`, `forwardAxis` | `+X -X +Y -Y +Z -Z`. Found from the wheels; if the robot drives backwards in the game, flip the sign of `forwardAxis`. |
| `simplifyGridMm`, `maxTrianglesPerLink` | Mesh size. The browser stores meshes as text, so smaller is faster. |
| `robotMassKg` | Spread over the parts by volume. |
| `drive.motor` | Motor model, free speed, gear ratio, stall torque, encoder ticks (default goBILDA 5203 312 RPM), and what the game's `<motor>` tag gets: `gameBrand` (3), `gameRatio` (20, a whole number) and `gameTorque` (297.4). |
| `drive.wheels[]` | One per wheel: `position` (frontleft, frontright, backleft, backright: the names the game's gamepad code uses), `groups` (the wheel's assembly paths), centre, axle, radius, `mecanum`, `rollerHand`, `gameWheelType` (`2:0` = the game's mecanum wheel, `0:0` = its plain wheel), `motorGroup`. |
| `mechanisms` | `pickup`: front, back, left, right or none (default front). `shoot`: front, back, left, right, `turret` or none. `distance`: near (0.65 m), medium (1.03 m, where the robot starts) or far (1.5 m) from the raised bin. `shooters`: `single` (pollen only) or `dual` (a second shooter for nectar). `shooterKind`: flywheel or catapult. `turret`: none, 360 or from..to in degrees (0 = front, + = left). `turretAim`: auto (it turns and aims), front (one fixed way), or `game` (the older way, for a game that aims by itself). `turretGroups`: the assemblies that turn. `turretPivotMm`: a point on the line they turn about, in CAD axes. `turretRestDegrees`: the way the turret faces in the CAD. `turretDegreesPerSecond`: how fast it turns (180). `flipBar`: true or false (written down only). `holds`: pieces held at once, 4 at most. `nectarHolds`: how many of those are nectar on a dual robot (1). Found from part names such as *intake*, *roller bar*, *claw* and *shooter*, *flywheel*, *launcher*, *turret*. |
| `links[]` | Which assembly paths make up each moving part. `"*"` = everything else (the chassis). |
| `joints[]` | `type` revolute / continuous / prismatic / fixed, `parent`, `child`, `pivotMm`, `axis`, `lower`/`upper` (null = found by the sweep), `enabled`. |

Assembly paths look like `Robot/Drivetrain/Mecanum Wheel FL` (the names in the CAD tree, joined by `/`).

**Roller hand.** Seen from above, with the robot's front at the top: `left` means the roller touching the floor
runs from front-left to back-right, `right` the other way. A correct mecanum drive ("X pattern") has
frontleft and backright `right`, frontright and backleft `left`: the rollers on top of the wheels point to the middle of the
robot. The game puts its own wheels on in that pattern, so a CAD that shows them otherwise only gets a warning.

## The game folder format

The robot file is **`robotfile.vrsbot`**. It is XML that looks like a URDF but isn't one: positions are in cm from the robot's middle, y is up,
and it has tags of its own. That is why it no longer ends in `.urdf`, which now always means a general URDF.

| File version | Files written |
|---|---|
| v2 | `robotfile.vrsbot` only |
| v1 (default) | `robotfile.vrsbot`, and the same robot as `robotfile.urdf` for games that don't read `.vrsbot` yet |
| v0 | `robotfile.urdf` only, because the website takes nothing else |

Both names are read everywhere in these programs; `.vrsbot` is used when both are there.

The website (`robotFiles.mjs`) and the game's importer read this. It matches what the Python Robot Importer
(`to_vrs.py` in VRS-RobotImporter/RobotImporter) writes, which has been tested in the game:

* The robot file and, beside it, `unitycomp_N.stl` for every link that is not a wheel. `unitycomp_0` is the chassis.
  A link is just `<link name="unitycomp_N"><mass value="…"/></link>`: the game loads the STL with the link's name.
* Every STL is binary, in **millimetres**, in the **robot's** frame (not the link's). Joint origins are in
  **centimetres**, also in the robot's frame (not relative to the parent). Axes: **y up, front = −z, left = −x**
  (the game turns the robot half way round). The origin is on the floor between the drive wheels, so each wheel is in
  its own quadrant: the game picks each wheel's roller direction from that.
* A drive wheel is a `revolute` joint with `<limit lower="" upper=""/>` and, last, `<wheel type="2:0" offset="+/0" …/>`.
  Its axis points inward, its child link has no STL (the game draws its own wheel), and all wheels sit at the height of
  the lowest one. The tag order is parent, child, axis, origin, limit, wheel.
* Drive motors: `<motor name="frontLeft" index="0" brand="3" ratio="20"><override rpm=… torque=… encoder=…/><powered joints="unityjoint_N + 1"/></motor>`.
  The game's names are for a robot facing the other way: its frontLeft (slot 0) is the real **back-right** wheel,
  backLeft (1) the real front-right, frontRight (2) the real back-left, backRight (3) the real front-left. Its "Right"
  wheels are powered `- 1`. Slot 4 is the intake and 5 the shooter; other joint motors take the free slots up to 7 (the game has 8 motors), and limited revolute joints get a `<servo>`.
* Mechanism joint limits are radians (revolute) or cm (prismatic).
* Picking up and shooting are `<collider name="Intake|Shooter" group="0">` boxes on `unitycomp_0`. Box positions and
  sizes are in mm and use their own frame: +Z is the robot's back (as above) but **+X is its left**. The intake box
  spans the whole chosen side, from the floor to 200 mm and 130 mm past the robot, and holds pieces while motor
  `intake` (slot 4) runs. `<store limit="4" type="pile" …/>` must come **before** `<intake>`, and every `<condition>`
  needs a `condition` attribute or the robot won't open. The shooter is a 50 mm box 60 mm above the robot, turned (its
  `rpy` is a quaternion x y z w) to point the shot; only the first `velocity` number is used, the push: speed in m/s
  times the pollen's mass (0.002973 kg). With `turretAim` set to `game`, a turret has a negative push and a box pointing down.
  On a dual, both `<store>` tags have `shared="4"`: the most of both kinds together.
  A turret that turns is one more line, `<turret link triangles pivot rest lower upper speed motor/>`: the last `triangles`
  triangles of that link's STL are the turret. Games that don't know the tag skip it.
  The robot's body collisions need nothing in the robot file: the game makes convex colliders from each `unitycomp_N.stl`.

## Tested

* `RobotImporter selftest` and the sample STEP (`samples/test_mecanum_bot.step`, made with
  `samples/make_test_robot.py`): 4 mecanum wheels found with the right roller directions, a motor on each axle,
  the arm's pivot found on its shaft, the arm sweep stops where it hits the chassis, all tests pass.
* On the live site in a browser: the website accepts the sample game folder (*Ready: 4 wheels*), the game imports and
  saves the robot with its arm, and in a Tele-Op match the keyboard drives it forward (W), strafes it (D) and turns it (E).
  A real gamepad still needs to be tried by a person.
* Pick-up and shooting: for front, left and turret shooters the `<collider>` output is identical to the Python
  `mechanisms.py`. In the live game, `samples/test_shooter_bot.step` (intake roller at the front, flywheel at the back;
  shooting set to front) imported and saved; with 4 pollen preloaded, the shooter (V) put them in the blue bin
  (score 10 → 32), and the intake (R) picked 3 pollen off the floor, which it then shot back at the bin.

## Where it runs

Windows 10, macOS 12, or 64-bit (x64) Linux, or newer. The window needs a normal Linux desktop (glibc, X11 and fontconfig), so on Alpine only `RobotImporter` works.

While changing the program, `dotnet run` in `src/RobotImporter` works after one build. On Linux, first make a reader for your own system:
`cmake -DNAME=linux-x64 -P native/build.cmake`.

## Source files

| File | |
|---|---|
| `Program.cs` | Command line. |
| `StepFile.cs` | STEP (ISO 10303-21) reader: header, units, part names, assembly tree. |
| `UrdfFile.cs`, `Solids.cs` | Reads a general URDF, and measures its meshes. |
| `StepGeometry.cs` + `native/stepreader.cpp` | Reads the shapes in the STEP file with Open CASCADE. `native/build.cmake` builds both. |
| `src/RobotImporter.UI/` | The optional window: `Help.txt` is the text behind its Help button, `Converter.cs` runs RobotImporter, `Robot.cs` reads the game folder, `Renderer.cs` and `RobotView.cs` draw it. |
| `Analyzer.cs` | Finds the robot's axes, wheels, roller angles, motors, sub-assemblies and pivots; writes the first config. |
| `Builder.cs` | Links, joints, meshes, masses; writes the robot file and STL files. |
| `Mechanisms.cs` | Pick-up and shooting boxes, the shot's path, and their `<collider>` tags. |
| `Questions.cs` | The questions, and the command-line flags that answer them. |
| `Pockets.cs` | Where held pieces sit in a catapult's tray or a carousel's pockets. |
| `HoldPath.cs` | Where held pieces sit inside the robot (`hold_path`). `RobotImporter holdpath <game folder>` adds it to a finished folder. |
| `Tests.cs` | Structure, joint sweep, wheel, motor, gamepad, and pick-up/shooting tests. |
| `GameFolder.cs` | The website's folder checks, ported from `Resources/robotFiles.mjs`. |
| `Report.cs` | `report.md`. |
| `SelfTest.cs`, `UrdfSelfTest.cs` | Made-up mecanum robots for `selftest`. |
| `Geometry.cs` | Vectors, boxes, meshes, STL read/write, mesh simplification, voxel grid. |
| `samples/make_test_robot.py` | FreeCAD script that makes `samples/test_mecanum_bot.step` (and, with `SHOOTER=1`, `samples/test_shooter_bot.step`). |
| `samples/test_urdf_bot/` | A general URDF laid out like ACDC4Robot's, written by `selftest`. |
| `samples/expected output/` | What the program makes from each sample STEP file. |
