enable_language(RC)

add_executable(redline-service WIN32
    main.cpp
    game_notify.cpp
    overlay.cpp
    hotkey.cpp
    frametime.cpp
    cputemp.cpp
    service.rc
)
target_link_libraries(redline-service PRIVATE redline_core shell32 advapi32 ole32 dwmapi shcore)
# The manifest comes from service.rc.
target_link_options(redline-service PRIVATE /MANIFEST:NO)
