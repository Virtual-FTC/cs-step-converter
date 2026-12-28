#!/bin/sh
# Builds RobotImporter and RobotImporterUI for this computer (Linux or macOS) into publish/<name>. They need nothing else installed.
# On Linux it needs Docker, on macOS Xcode's command line tools, CMake, Ninja and the .NET 8 SDK. On Windows use build.ps1.
# The first time takes long (OpenCASCADE is compiled); after that it's a minute or two.
set -e
cd "$(dirname "$0")"

publish() { # <name> <the window's own name for this system>
  cmake -DNAME="$1" -P native/build.cmake
  dotnet publish src/RobotImporter/RobotImporter.csproj -c Release -r "$1" -o "publish/$1"
  dotnet publish src/RobotImporter.UI/RobotImporter.UI.csproj -c Release -r "$2" -o "publish/$1/ui"
}

# macOS: an app that can be double-clicked, with both programs in it
app() {
  app="publish/$1/Robot Importer.app/Contents"
  version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' src/RobotImporter/RobotImporter.csproj)
  mkdir -p "$app/MacOS"
  cp publish/"$1"/ui/* "publish/$1/RobotImporter" "$app/MacOS/"
  sed "s/VERSION/$version/" src/RobotImporter.UI/Info.plist > "$app/Info.plist"
}

case "$(uname -s)" in
  Darwin)
    if [ "$(uname -m)" = arm64 ]; then name=osx-arm64; else name=osx-x64; fi
    publish $name $name
    app $name ;;
  Linux)
    # Alpine's C library can be put inside the program, so the result runs on every Linux distribution
    if [ -f /etc/alpine-release ]; then
      apk add --no-cache build-base clang cmake ninja zlib-dev zlib-static
      # A window needs the system's own graphics libraries, so that one is for ordinary (glibc) distributions
      publish linux-musl-x64 linux-x64
    else
      docker run --rm -v "$PWD:/src" -w /src mcr.microsoft.com/dotnet/sdk:8.0-alpine3.24 sh build.sh
    fi ;;
  *) echo "Use build.ps1 on Windows."; exit 1 ;;
esac
