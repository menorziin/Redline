# The ADLX SDK is distributed by AMD under its own license agreement, so it is
# fetched at configure time instead of being vendored into this repository.
# Only the headers and the helper sources are used; the runtime
# (amdadlx64.dll) ships with the AMD display driver.

include(FetchContent)

set(REDLINE_ADLX_REPO "https://github.com/GPUOpen-LibrariesAndSDKs/ADLX.git"
    CACHE STRING "ADLX SDK repository")
set(REDLINE_ADLX_TAG "32b5a740d42295c5dfe9026b9f52683da0f3af91"
    CACHE STRING "ADLX SDK commit (2.0.0.125)")

FetchContent_Declare(adlx
    GIT_REPOSITORY ${REDLINE_ADLX_REPO}
    GIT_TAG        ${REDLINE_ADLX_TAG}
)
# ADLX has no top-level CMakeLists.txt, so this only downloads the sources.
FetchContent_MakeAvailable(adlx)

add_library(adlx_helper STATIC
    ${adlx_SOURCE_DIR}/SDK/ADLXHelper/Windows/Cpp/ADLXHelper.cpp
    ${adlx_SOURCE_DIR}/SDK/Platform/Windows/WinAPIs.cpp
)
target_include_directories(adlx_helper PUBLIC ${adlx_SOURCE_DIR})
