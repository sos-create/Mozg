cmake_minimum_required(VERSION 3.20)
project(MozgCamera LANGUAGES CXX)

add_library(MozgCamera SHARED CameraCapture.cpp)
target_compile_features(MozgCamera PRIVATE cxx_std_17)
target_compile_definitions(MozgCamera PRIVATE UNICODE _UNICODE WIN32_LEAN_AND_MEAN NOMINMAX)
target_link_libraries(MozgCamera PRIVATE mfplat mfreadwrite mfuuid ole32 windowscodecs)
set_target_properties(MozgCamera PROPERTIES OUTPUT_NAME "MozgCamera")
