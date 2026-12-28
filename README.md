# RobotImporter

Turns an FTC robot's **STEP file** or **URDF** into a robot you can drive in the [Virtual Robot Simulator](https://robotimporter.vrobotsim.online).

**[Download it](https://github.com/Virtual-FTC/cs-step-converter/releases/latest)** for Windows, Linux or macOS. There is nothing else to install.

![The window: questions on the left, the converted robot in 3D on the right, and the checks below it](docs/window-converted.png)

## Use it

1. Extract the download, keep its files together, and open **`RobotImporterUI`** (on a Mac: `Robot Importer`).
2. Choose your STEP file or URDF. Your robot appears in 3D.
3. Check that the arrow points to the robot's front. If not, press another direction.
4. Choose the file version (below), answer what you know, and press **Convert**.

Stuck? Press **Help** in the program, or F1. It explains every step, question and check.

The robot is saved in `MyRobot import`, next to your CAD file. If a check fails, change your answers and convert it again.

> The programs aren't signed. On Windows, click *More info* > *Run anyway*. On a Mac, first run `xattr -dr com.apple.quarantine` on the extracted folder.

## Which file version?

| | For | Robot file |
|---|---|---|
| **v2** | Games that know `.vrsbot` files. The current BioBuzz game doesn't yet. | `robotfile.vrsbot` |
| **v1** (default) | Older and newer offline games | both |
| **v0** | The website. Turrets and other mechanisms stay still there. | `robotfile.urdf` |

## STEP or URDF?

A STEP file has only shapes, so the importer has to work out what moves. A **URDF** also has the joints and their limits, so arms and slides move just as in your CAD.

From Fusion, export one with the free [ACDC4Robot](https://github.com/bionicdl-sustech/ACDC4Robot) add-in: [how to set up your joints](docs/urdf.md).

## Put it in the game

- **Website:** open [My Robots](https://robotimporter.vrobotsim.online/configpage.html), choose the robot's `game folder`, and press **Import into the game**.
- **Offline:** open the [BioBuzz game](https://github.com/VRS-RobotImporter/RobotImporter/releases/tag/biobuzz-webgl-v0.4.6) and choose the `game folder`.

## In a terminal

The window is optional. `RobotImporter` does the same work:

```
RobotImporter MyRobot.step                              asks a few questions, then converts
RobotImporter MyRobot.step --yes                        asks nothing
RobotImporter MyRobot.urdf                              the same, for a URDF
RobotImporter build "MyRobot import/robot.config.json"  converts again after you edit the settings
RobotImporter --help                                    everything else
```

## Build

GitHub builds all the programs on every push to `main`. To build them yourself:

| | Needs | Run |
|---|---|---|
| Windows | Visual Studio 2022 with *Desktop development with C++*, .NET 8 SDK | `.\build.ps1` |
| Linux | Docker | `./build.sh` |
| macOS | Xcode's command line tools, CMake, Ninja, .NET 8 SDK | `./build.sh` |

The first build is slow, because it compiles the CAD library. The programs appear in `publish/`.

To publish a release, raise `<InformationalVersion>` and `<Version>` in both `.csproj` files, push that, and push a tag such as `csharp-v1.9a`. GitHub then builds the programs and adds them to the release for that tag, also when you made the release on the website.

## More

- [Using a URDF](docs/urdf.md): exporting one from Fusion, with joints and limits
- [Questions and options](docs/questions.md): what each answer does, and its flag
- [Reference](docs/reference.md): how it works, the config file, the game folder format and the source files

## License

The code in this project is under the [MIT License](LICENSE), except for these three files, which contain or are based on other people's work and are not covered by it:

* `src/RobotImporter/Resources/robotFiles.mjs` (from the Virtual Robot Simulator website)
* `src/RobotImporter/GameFolder.cs` (based on `robotFiles.mjs`)
* `src/RobotImporter/Mechanisms.cs` (based on `mechanisms.py` in [VRS-RobotImporter](https://github.com/VRS-RobotImporter/RobotImporter), mostly by Joshua Chen)

The license does not cover the BioBuzz game or robot models made by others. The ready-made programs contain Open CASCADE Technology (LGPL 2.1) and parts of .NET (MIT): see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
