# Internal C++ layer shared by the DLL and the probe.
add_library(redline_core_internal STATIC
    adlx_session.cpp
    system_report.cpp
)
target_include_directories(redline_core_internal PUBLIC ${CMAKE_CURRENT_SOURCE_DIR})
target_link_libraries(redline_core_internal PUBLIC adlx_helper)

# Profile parsing, with no driver dependency so it can be unit tested.
add_library(redline_profile STATIC
    profile.cpp
    fan_hysteresis.cpp
)
target_include_directories(redline_profile PUBLIC
    ${CMAKE_CURRENT_SOURCE_DIR}
    ${CMAKE_CURRENT_SOURCE_DIR}/include
)
# Only the types from redline.h are used here; keep the exports' dllexport.
target_compile_definitions(redline_profile PUBLIC REDLINE_BUILD_DLL)
target_link_libraries(redline_profile PUBLIC nlohmann_json::nlohmann_json)

# redline_core.dll: the C API used by the service and the app.
add_library(redline_core SHARED
    api.cpp
    graphics.cpp
    stress.cpp
    log.cpp
    display.cpp
    fan_control.cpp
)
target_include_directories(redline_core PUBLIC ${CMAKE_CURRENT_SOURCE_DIR}/include)
target_compile_definitions(redline_core PRIVATE REDLINE_BUILD_DLL)
target_link_libraries(redline_core PRIVATE redline_core_internal redline_profile)
