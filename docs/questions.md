# Questions and options

`RobotImporter MyRobot.step` asks these questions in a terminal. Each one also has a flag, for scripts; `RobotImporter --help` lists them all.

The first question is **"Which file version do you want?"**
(`--file-version v2|v1|v0`; Enter means v1, which opens in the most games; v0 is for the website). Not every robot has all of these parts, so press Enter for the
usual answer:

| Question | Flag | Enter means |
|---|---|---|
| Is this a single shooter (pollen only) or a dual shooter (pollen and nectar)? | `--shooter single\|dual` | single |
| Does it have a flip-down bar at the bottom for knocking pollen off the flower? | `--flipbar yes\|no`, `--flipbar-parts "a;b"`, `--flipbar-degrees <degrees>` | yes when parts are named like one, such as "Intake bar arm"; otherwise no |
| Does it have a blocker device that slides up? | `--blocker yes\|no`, `--blocker-parts "a;b"`, `--blocker-travel <inches>` | no |
| Which way does the robot's front point in the CAD? | `--front +X` (or `-X +Y -Y +Z -Z`) | work it out from the CAD |
| Where is the intake: front, back, left side or right side? | `--intake front\|back\|left\|right\|none` | work it out from the part names |
| What kind of shooter: flywheel or catapult? | `--shooter-kind flywheel\|catapult\|none` | flywheel |
| Does it shoot from a turret or in a fixed direction? (v2, v1) | `--turret none\|360\|180\|-90..45`, `--shoot front\|back\|left\|right` | work it out from the part names |
| Where do held pieces sit? (never asked; only if they look wrong in the game) | `--held "forward,left,up;..."` in mm, first shot first, or `--held auto` | worked out from the CAD; the test report prints the places used |
| Which way should it shoot? If it has a turret, choose the way the turret should point. (v0) | `--website-shoot front\|back\|left\|right` | a fixed shooter's own side; the front for a turret |
| What drive wheels does it use: mecanum or plain wheels? | `--wheels mecanum\|plain` | work it out from the CAD |

**File version v2** has everything, in one robot file: `robotfile.vrsbot`. Only games that know that file can open it, and the BioBuzz game from 2026 doesn't yet.

**File version v1** is the same robot, saved as both `robotfile.vrsbot` and `robotfile.urdf`, so the offline BioBuzz game can open it too.

**File version v0** is for the website (robotimporter.vrobotsim.online). The robot gets one shooter that always shoots the same way, and no turning turret, because the website's older game
can't do more yet. The single/dual, flip-down bar, blocker, turret and "which parts turn" questions are skipped. Aim by turning the robot. The
website's intake picks up pollen, but left nectar on the floor when tested on December 25, 2026, and the shot is set for pollen. What the robot really has stays in
`robot.config.json`, so `build robot.config.json --file-version v1` (or `v2` or `v0`) switches the same robot over. All write the same
game folder, so the last one built is the one in it. The older flag `--target website|offline` still works.

The version is noted in the robot file (`<robot name="..." fileVersion="1">`), in `robot.config.json` and in `report.md`, and `RobotImporter check` shows it.
Robots made before version 1.9 don't have it. When a game or another program saves the robot again, the note may be lost.

**Rule:** a robot holds 4 pieces at most: pollen (single shooter), or pollen and nectar together (dual shooter).

The answers are saved in `robot.config.json`, and `build` reuses them. If you import the same robot again, Enter keeps each saved
answer. In a script, add `--yes` (use the guesses) or any of the flags: then nothing is asked. Flags also work with `build`.
`--pickup` is the older name of `--intake`. `--ask` asks even when the answers are piped in. Your STEP file is never changed.

What the answers do in the game:

* A single shooter takes pollen only (2.8 in); nectar (3.6 in) is kept out. A dual shooter holds up to 4 pieces, pollen and nectar in
  any mix, and has a second shooter for nectar with a push for its weight, run by motor 6 (T / G keys). Tested with a real
  dual-shooter design on December 25, 2026: two launchers side by side each shoot from their own place, the wider one nectar. Older games, and the website, hold 3 pollen and 1 nectar instead (`nectarHolds`).
  The game's Preload menu puts each piece in the right place on a dual. It can still put nectar in a single shooter.
* For a turret there is one more question after the CAD file has been read: **which parts turn with it?** You pick them from a numbered
  list with sizes and places, so odd part names don't matter. If it can't tell which way the turret faces, it asks that too. If nobody
  knows which way a fixed shooter points and no part is named like one, it asks for the shooter's parts the same way.
  Flags: `--turret-parts "name1;name2"`, `--turret-faces back`, `--shooter-parts "name"`. With `--yes`, or answers as flags, nothing is asked.
* A flip-down bar swings in the game on this computer (December 25, 2026 or later) and knocks pollen out of a flower. **N** key or gamepad
  **Back/View** button: down, and again: folded up. Its rollers spin while it is down, and it only pushes pollen and nectar. The importer
  finds its arms, what sits on them, the hinge and the stop, then asks "Which of these parts swing down as the flip-down bar?" and
  "How far does it swing down?". The CAD should show it folded up. Programs can use it as the motor `flipBar` (+ down, - up) when a
  motor is free. On the website it stays folded.
  A belt that runs from the hinge to a roller on the arms swings too, with its pulleys. A round bar pushes pieces like a roller, even
  if it is only named "Intake bar".
* A blocker slides up in the game on this computer (December 25, 2026 or later), and pollen and nectar bounce off it. **B** key or gamepad
  **right trigger**: once to raise it, again to lower it. After the CAD file has been read, you pick the parts that slide and say how many
  inches they go up. The CAD should show it lowered. Programs can use it as the motor `blocker` (+ up, - down) when a motor is free.
  Other robots drive through it: only game pieces hit it. Older games, and the website, leave it down.
* Pollen and nectar drawn in the CAD file (parts named that, the size of one) are left out of the robot.
* A catapult shoots in a higher arc, still one piece at a time. Its arm stays still in the game. In the offline game its pieces sit side by side in the
  tray, when a part of the catapult is named like one (tray, cup, basket, bucket, cradle, scoop...).
* A single shooter with a carousel (a part named carousel, spindexer or revolver) holds one piece in each pocket in the offline game.
* A turret turns and aims by itself at the raised bin in the game on this computer (December 24, 2026 or later), within the range
  you give. To turn it by hand: G / T keys or D-pad right / left (dual shooter: Y / H keys, X button / left trigger); 2 seconds after
  you let go it aims by itself again. Programs can use it as the motor `turret`. The shot leaves the way the turret points, and
  its strength is set for the distance. Only the turret's shape turns: its solid shape for bumping into things stays still.
  Older games, and the website, leave it still and shoot one way: the front, or the side nearest the middle of its range.
  `--turret-aim front` turns this off.
* Plain wheels drive and turn but can't go sideways.
