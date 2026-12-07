#pragma once

#include <string>

#include "SDK/ADLXHelper/Windows/Cpp/ADLXHelper.h"

namespace redline {

// Owns the ADLX lifetime for the process. ADLX is loaded from the AMD
// display driver (amdadlx64.dll), so this works without AMD Software
// installed as long as the driver itself is present.
class AdlxSession {
public:
    AdlxSession();
    ~AdlxSession();

    AdlxSession(const AdlxSession&) = delete;
    AdlxSession& operator=(const AdlxSession&) = delete;

    bool ok() const { return m_ok; }
    // True when the driver was older than the SDK and ADLX had to be
    // started in compatibility mode (some features may be missing).
    bool incompatibleDriver() const { return m_incompatible; }
    ADLX_RESULT lastResult() const { return m_result; }
    std::string runtimeVersion();

    adlx::IADLXSystem* system();

private:
    ADLXHelper m_helper;
    ADLX_RESULT m_result = ADLX_FAIL;
    bool m_ok = false;
    bool m_incompatible = false;
};

const char* resultName(ADLX_RESULT res);

} // namespace redline
