# Third-party software in RobotImporter

RobotImporter itself has the MIT License (see `LICENSE`). The program also contains:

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
