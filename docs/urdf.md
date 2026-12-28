# Using a URDF

A URDF says which parts of a robot move, about which line, and how far. The importer uses that as it is, instead of working it out from the shapes.

## From Fusion, with ACDC4Robot

1. Install the [ACDC4Robot](https://github.com/bionicdl-sustech/ACDC4Robot) add-in.
2. Prepare the design:
   - Make every part that moves its own **component**: each drive wheel, the arm, the slide, the turret.
   - Put everything that doesn't move in one component named **`base_link`**.
   - Connect them with **revolute**, **slider** and **rigid** joints. The add-in doesn't take other kinds, or joints to the root of the design.
   - On each arm and slide, set **both** the minimum and the maximum of the joint. With only one of them, the add-in leaves out both.
   - Don't set limits on the drive wheels.
   - Give parts plain names, such as `Arm`, `Slide`, `Intake`, `Shooter`, `Turret`. The importer uses them.
3. **Move every joint to 0** before you export. The add-in measures the limits from 0 but exports the shapes where they are, so otherwise the limits are off by that much.
4. Export with the format **URDF** (not URDF+). It makes a folder with `MyRobot.urdf` and `meshes`.
5. Open that `.urdf`, or drop the folder on the window. Keep the `meshes` folder beside the file.

## What it does with the joints

| Joint | In the game |
|---|---|
| Drive wheels | The game's own wheels, one motor each |
| With limits | Moves between them. The report warns when parts collide on the way. |
| No limits, named like an arm, claw, lift… | Moves until it hits another part. The report tells you which. |
| No limits, other names (rollers, flywheels) | Stays still. To change that, set `enabled` to `true` in `robot.config.json`. |
| Turret (upright, named `turret`, `shooter`, `launcher` or `flywheel`) | Turns and aims by itself, within its limits (file versions v1 and v2) |
| Slides, and joints that turn without an end | Need one of the game's 8 motors. The wheels use 4, the intake, shooter and turret 1 each. The report warns when none is left. Joints that turn between limits get a servo instead. |
| Rigid | Moves with the part it is fixed to |

## Other programs

Any URDF works if its meshes are **STL** files, or it uses boxes, cylinders and spheres. `package://` paths are looked for around the file. Run xacro files through `xacro` first.

The game can't do these, and the report says so when a robot has them: joints that follow another joint (`mimic`) move by themselves, closed loops of joints are left out, and planar or floating joints stay still.

`RobotImporter inspect MyRobot.urdf` lists the links, joints and limits.
