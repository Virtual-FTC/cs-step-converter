#!/bin/sh
# Builds RobotImporter for this computer (Linux or macOS) into publish/<name>: one program that needs nothing else installed.
# On Linux it needs Docker, on macOS Xcode's command line tools, CMake, Ninja and the .NET 8 SDK. On Windows use build.ps1.
# The first time takes long (OpenCASCADE is compiled); after that it's a minute or two.
set -e
cd "$(dirname "$0")"

publish() {
  cmake -DNAME="$1" -P native/build.cmake
  dotnet publish src/RobotImporter/RobotImporter.csproj -c Release -r "$1" -o "publish/$1"
}

case "$(uname -s)" in
  Darwin)
    if [ "$(uname -m)" = arm64 ]; then publish osx-arm64; else publish osx-x64; fi ;;
  Linux)
    # Alpine's C library can be put inside the program, so the result runs on every Linux distribution
    if [ -f /etc/alpine-release ]; then
      apk add --no-cache build-base clang cmake ninja zlib-dev zlib-static
      publish linux-musl-x64
    else
      docker run --rm -v "$PWD:/src" -w /src mcr.microsoft.com/dotnet/sdk:8.0-alpine3.24 sh build.sh
    fi ;;
  *) echo "Use build.ps1 on Windows."; exit 1 ;;
esac
