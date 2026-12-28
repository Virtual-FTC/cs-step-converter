# The STEP reader. native/build.cmake builds this, after OpenCASCADE.
cmake_minimum_required(VERSION 3.21)
project(stepreader CXX)
set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_VISIBILITY_PRESET hidden)

find_package(Threads REQUIRED)
find_package(OpenCASCADE REQUIRED CONFIG PATHS "${OpenCASCADE_ROOT}" NO_DEFAULT_PATH)
set(cad TKDESTEP TKXCAF TKMesh)
add_compile_definitions(OCCT_STATIC_BUILD) # or its headers say that it is in a DLL, on Windows

# Linked into the published program, together with OpenCASCADE's own static libraries
add_library(stepreader STATIC stepreader.cpp)
target_link_libraries(stepreader PRIVATE ${cad})
install(TARGETS stepreader ARCHIVE DESTINATION lib)
file(GLOB archives "${OpenCASCADE_ROOT}/lib*/*.a" "${OpenCASCADE_ROOT}/lib*/*.lib")
install(FILES ${archives} DESTINATION lib)

# The same as one shared library, for `dotnet run` and `dotnet build`, which don't make native programs
add_library(stepreader-shared SHARED stepreader.cpp)
target_link_libraries(stepreader-shared PRIVATE ${cad} Threads::Threads)
set_target_properties(stepreader-shared PROPERTIES OUTPUT_NAME stepreader ARCHIVE_OUTPUT_DIRECTORY shared)
install(TARGETS stepreader-shared RUNTIME DESTINATION shared LIBRARY DESTINATION shared ARCHIVE DESTINATION shared)
