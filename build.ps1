# Builds RobotImporter.exe and RobotImporterUI.exe into publish\win-x64. They need nothing else installed.
# It needs Visual Studio 2022 or newer (or its Build Tools) with "Desktop development with C++", and the .NET 8 SDK.
# The first time takes long (OpenCASCADE is compiled); after that it's a minute or two.
$ErrorActionPreference = "Stop"
$name = "win-x64"

# Use Visual Studio's compiler, CMake and Ninja
$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
if (-not (Test-Path $vswhere)) { throw "Visual Studio with 'Desktop development with C++' isn't installed." }
$vs = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $vs) { throw "Visual Studio is missing 'Desktop development with C++'." }
cmd /c "`"$vs\VC\Auxiliary\Build\vcvars64.bat`" >nul && set" | ForEach-Object {
  if ($_ -match "^([^=]+)=(.*)$") { Set-Item -Path "env:$($Matches[1])" -Value $Matches[2] }
}

Push-Location $PSScriptRoot
try {
  # Without this, CMake may pick another compiler that happens to be installed
  $env:CC = "cl"; $env:CXX = "cl"
  cmake "-DNAME=$name" -P native/build.cmake
  if ($LASTEXITCODE -ne 0) { throw "The STEP reader could not be built." }
  dotnet publish src/RobotImporter/RobotImporter.csproj -c Release -r $name -o "publish/$name"
  if ($LASTEXITCODE -ne 0) { throw "RobotImporter could not be built." }
  dotnet publish src/RobotImporter.UI/RobotImporter.UI.csproj -c Release -r $name -o "publish/$name/ui"
  if ($LASTEXITCODE -ne 0) { throw "RobotImporterUI could not be built." }
}
finally { Pop-Location }
