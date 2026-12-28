# Builds the STEP reader (stepreader.cpp) and OpenCASCADE, the CAD library it uses, as static libraries in native/out/<name>.
# RobotImporter.csproj links them into the program. Run it from anywhere, on Windows, macOS or Linux:
#
#   cmake -DNAME=linux-musl-x64 -P native/build.cmake
#
#   NAME   the folder in native/out: the .NET runtime identifier the program is published for
#   ARCH   macOS only: arm64 or x86_64 (default: this computer's)
#   JOBS   how many files to compile at once (default: one for each processor)
#
# OpenCASCADE takes 5 to 20 minutes the first time. After that only the reader is built again.
cmake_minimum_required(VERSION 3.21)

set(OCCT_TAG V8_0_2)
set(OCCT_SHA256 4b3ecaa559cd4f772a8a763668ca692bf79a36b05c41e8871139eb8d4625de9c)

if(NOT NAME)
  message(FATAL_ERROR "Say what to build for, such as -DNAME=win-x64")
endif()
if(NOT JOBS)
  cmake_host_system_information(RESULT JOBS QUERY NUMBER_OF_LOGICAL_CORES)
endif()

set(here "${CMAKE_CURRENT_LIST_DIR}")
set(out "${here}/out/${NAME}")
set(work "${here}/build/${NAME}")
set(occt "${here}/build/${NAME}/occt-${OCCT_TAG}")

function(run)
  execute_process(COMMAND ${ARGV} COMMAND_ERROR_IS_FATAL ANY)
endfunction()

# The same settings for both. The C++ runtime is linked in on Windows too, so nobody needs the "Visual C++ Redistributable".
set(common -G Ninja -DCMAKE_BUILD_TYPE=Release -DCMAKE_POSITION_INDEPENDENT_CODE=ON -DCMAKE_POLICY_VERSION_MINIMUM=3.5
    -DCMAKE_POLICY_DEFAULT_CMP0091=NEW -DCMAKE_MSVC_RUNTIME_LIBRARY=MultiThreaded)
if(ARCH)
  list(APPEND common "-DCMAKE_OSX_ARCHITECTURES=${ARCH}")
endif()
if(CMAKE_HOST_SYSTEM_NAME STREQUAL "Darwin")
  list(APPEND common -DCMAKE_OSX_DEPLOYMENT_TARGET=12.0) # the oldest that .NET 8 runs on
endif()

if(CMAKE_HOST_SYSTEM_NAME STREQUAL "Linux" AND NOT EXISTS "/usr/include/execinfo.h")
  list(APPEND common "-DCMAKE_CXX_FLAGS=-I${here}/musl")
endif()

if(NOT EXISTS "${occt}/done")
  set(archive "${here}/build/occt-${OCCT_TAG}.tar.gz")
  file(DOWNLOAD "https://github.com/Open-Cascade-SAS/OCCT/archive/refs/tags/${OCCT_TAG}.tar.gz" "${archive}"
       EXPECTED_HASH SHA256=${OCCT_SHA256} SHOW_PROGRESS)
  file(REMOVE_RECURSE "${work}/occt-source" "${work}/occt-build" "${occt}")
  file(ARCHIVE_EXTRACT INPUT "${archive}" DESTINATION "${work}/occt-source")
  file(GLOB source "${work}/occt-source/*")
  # Only the toolkits the reader needs; OpenCASCADE adds the ones those depend on. No drawing, fonts or windows.
  run(${CMAKE_COMMAND} -S "${source}" -B "${work}/occt-build" ${common}
      "-DCMAKE_INSTALL_PREFIX=${occt}" -DINSTALL_DIR_LAYOUT=Unix -DBUILD_LIBRARY_TYPE=Static
      -DBUILD_MODULE_FoundationClasses=OFF -DBUILD_MODULE_ModelingData=OFF -DBUILD_MODULE_ModelingAlgorithms=OFF
      -DBUILD_MODULE_ApplicationFramework=OFF -DBUILD_MODULE_DataExchange=OFF -DBUILD_MODULE_Visualization=OFF
      -DBUILD_MODULE_Draw=OFF -DBUILD_MODULE_DETools=OFF -DBUILD_DOC_Overview=OFF
      "-DBUILD_ADDITIONAL_TOOLKITS=TKDESTEP;TKXCAF;TKMesh"
      -DUSE_FREETYPE=OFF -DUSE_FREEIMAGE=OFF -DUSE_OPENGL=OFF -DUSE_GLES2=OFF -DUSE_XLIB=OFF -DUSE_TK=OFF -DUSE_TCL=OFF
      -DUSE_TBB=OFF -DUSE_VTK=OFF -DUSE_RAPIDJSON=OFF -DUSE_DRACO=OFF -DUSE_FFMPEG=OFF -DUSE_OPENVR=OFF)
  run(${CMAKE_COMMAND} --build "${work}/occt-build" --parallel ${JOBS} --target install)
  file(REMOVE_RECURSE "${work}/occt-source" "${work}/occt-build")
  file(TOUCH "${occt}/done")
endif()

run(${CMAKE_COMMAND} -S "${here}" -B "${work}/reader" ${common} "-DOpenCASCADE_ROOT=${occt}" "-DCMAKE_INSTALL_PREFIX=${out}")
run(${CMAKE_COMMAND} --build "${work}/reader" --parallel ${JOBS} --target install)
message(STATUS "The STEP reader is ready in ${out}")
