cmake_minimum_required(VERSION 3.20)
project(MozgCamera LANGUAGES CXX)

set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")

add_library(MozgCamera SHARED CameraCapture.cpp)
target_compile_features(MozgCamera PRIVATE cxx_std_17)
target_compile_definitions(MozgCamera PRIVATE UNICODE _UNICODE WIN32_LEAN_AND_MEAN NOMINMAX)
target_link_libraries(MozgCamera PRIVATE mf mfplat mfreadwrite mfuuid ole32 windowscodecs)

add_executable(MozgCameraSmokeTest CameraSmokeTest.cpp)
target_compile_features(MozgCameraSmokeTest PRIVATE cxx_std_17)
target_compile_definitions(MozgCameraSmokeTest PRIVATE UNICODE _UNICODE WIN32_LEAN_AND_MEAN NOMINMAX)
