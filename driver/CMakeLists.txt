cmake_minimum_required(VERSION 3.20)
project(PhoneScreenWebcamVirtualCam LANGUAGES CXX)

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)

# Statically link the CRT so the DLL has no VC++ Redistributable dependency.
set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")

add_compile_definitions(
    UNICODE
    _UNICODE
    _CRT_SECURE_NO_WARNINGS
    WIN32_LEAN_AND_MEAN
    _WIN32_WINNT=0x0601
)

# ---------------------------------------------------------------------------
# Vendored Microsoft DirectShow BaseClasses (MIT). dllentry.cpp and
# dllsetup.cpp are excluded because this DLL provides its own DllMain and
# registration entry points.
# ---------------------------------------------------------------------------
file(GLOB BASECLASSES_SOURCES "${CMAKE_SOURCE_DIR}/third_party/baseclasses/*.cpp")
list(FILTER BASECLASSES_SOURCES EXCLUDE REGEX ".*dllentry\\.cpp$")
list(FILTER BASECLASSES_SOURCES EXCLUDE REGEX ".*dllsetup\\.cpp$")

add_library(baseclasses STATIC ${BASECLASSES_SOURCES})
target_include_directories(baseclasses PUBLIC "${CMAKE_SOURCE_DIR}/third_party/baseclasses")

add_library(VirtualCam SHARED
    src/DllMain.cpp
    src/ClassFactory.cpp
    src/VirtualCamFilter.cpp
    src/VirtualCamPin.cpp
    src/FramePipeClient.cpp
)

target_include_directories(VirtualCam PRIVATE "${CMAKE_SOURCE_DIR}/third_party/baseclasses")
target_compile_definitions(VirtualCam PRIVATE NOMINMAX)

# The Visual Studio generator usually handles a .def source, but Ninja does not
# turn it into /DEF automatically. Pass it explicitly so both work.
target_link_options(VirtualCam PRIVATE "/DEF:${CMAKE_SOURCE_DIR}/VirtualCam.def")

target_link_libraries(VirtualCam PRIVATE
    baseclasses
    strmiids
    ole32
    oleaut32
    uuid
    winmm
    gdi32
    user32
    advapi32
    comctl32
)

set_target_properties(VirtualCam PROPERTIES OUTPUT_NAME "VirtualCam")
