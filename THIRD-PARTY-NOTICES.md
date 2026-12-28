# Third-party software in RobotImporter

RobotImporter and RobotImporterUI have the MIT License (see `LICENSE`). The programs also contain:

## Open CASCADE Technology 8.0.2

STEP files are read with Open CASCADE Technology (OCCT), copyright OPEN CASCADE SAS: <https://dev.opencascade.org>.
It is used unchanged, under the GNU Lesser General Public License version 2.1, with the Open CASCADE exception.

* License: <https://github.com/Open-Cascade-SAS/OCCT/blob/V8_0_2/LICENSE_LGPL_21.txt>
* Exception: <https://github.com/Open-Cascade-SAS/OCCT/blob/V8_0_2/OCCT_LGPL_EXCEPTION.txt>
* Source code: <https://github.com/Open-Cascade-SAS/OCCT/tree/V8_0_2>

OCCT is linked into the program. To use a changed version of it, change where `native/build.cmake` gets it and build
RobotImporter again: `build.sh` (Linux, macOS) or `build.ps1` (Windows) does everything.

## .NET 8

Copyright .NET Foundation and Contributors, MIT License: <https://github.com/dotnet/runtime/blob/v8.0.0/LICENSE.TXT>

## In the Linux program

* musl, the C library, MIT License: <https://git.musl-libc.org/cgit/musl/tree/COPYRIGHT>
* The GNU C++ runtime (libstdc++ and libgcc), GPL version 3 with the GCC Runtime Library Exception:
  <https://www.gnu.org/licenses/gcc-exception-3.1.html>
* zlib, zlib License: <https://zlib.net/zlib_license.html>

## In the window (RobotImporterUI)

* Avalonia, MIT License: <https://github.com/AvaloniaUI/Avalonia/blob/master/licence.md>
* SkiaSharp and HarfBuzzSharp, MIT License: <https://github.com/mono/SkiaSharp/blob/main/LICENSE.md>. They contain Skia
  (BSD 3-Clause License: <https://github.com/google/skia/blob/main/LICENSE>) and HarfBuzz
  (<https://github.com/harfbuzz/harfbuzz/blob/main/COPYING>).
* On Windows, ANGLE, BSD 3-Clause License: <https://github.com/google/angle/blob/main/LICENSE>
* The Inter font, SIL Open Font License 1.1: <https://github.com/rsms/inter/blob/master/LICENSE.txt>
