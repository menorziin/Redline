add_library(redline_core STATIC
    adlx_session.cpp
    system_report.cpp
)
target_include_directories(redline_core PUBLIC ${CMAKE_CURRENT_SOURCE_DIR})
target_link_libraries(redline_core PUBLIC adlx_helper)
