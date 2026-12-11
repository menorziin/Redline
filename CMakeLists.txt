cmake_minimum_required(VERSION 3.24)

project(Redline LANGUAGES CXX)

if(NOT WIN32)
    message(FATAL_ERROR "Redline targets Windows only (ADLX is a Windows API).")
endif()

set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_RUNTIME_OUTPUT_DIRECTORY ${CMAKE_BINARY_DIR}/bin)
# Static CRT so the binaries run without the VC++ redistributable.
set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")

add_compile_definitions(UNICODE _UNICODE NOMINMAX WIN32_LEAN_AND_MEAN _CRT_SECURE_NO_WARNINGS)
# Sources are UTF-8 (the service has Portuguese strings).
add_compile_options($<$<COMPILE_LANGUAGE:CXX>:/utf-8>)

include(cmake/FetchADLX.cmake)
include(cmake/FetchDeps.cmake)

add_subdirectory(src/core)
add_subdirectory(tools/probe)
add_subdirectory(src/service)

enable_testing()
add_subdirectory(tests/native)
