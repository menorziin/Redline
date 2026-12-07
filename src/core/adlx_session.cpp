#include "adlx_session.h"

namespace redline {

AdlxSession::AdlxSession()
{
    m_result = m_helper.Initialize();
    if (ADLX_FAILED(m_result)) {
        m_result = m_helper.InitializeWithIncompatibleDriver();
        m_incompatible = ADLX_SUCCEEDED(m_result);
    }
    m_ok = ADLX_SUCCEEDED(m_result);
}

AdlxSession::~AdlxSession()
{
    if (m_ok)
        m_helper.Terminate();
}

std::string AdlxSession::runtimeVersion()
{
    if (!m_ok)
        return {};
    const char* v = m_helper.QueryVersion();
    return v ? v : "";
}

adlx::IADLXSystem* AdlxSession::system()
{
    return m_ok ? m_helper.GetSystemServices() : nullptr;
}

const char* resultName(ADLX_RESULT res)
{
    switch (res) {
    case ADLX_OK: return "ADLX_OK";
    case ADLX_ALREADY_ENABLED: return "ADLX_ALREADY_ENABLED";
    case ADLX_ALREADY_INITIALIZED: return "ADLX_ALREADY_INITIALIZED";
    case ADLX_FAIL: return "ADLX_FAIL";
    case ADLX_INVALID_ARGS: return "ADLX_INVALID_ARGS";
    case ADLX_BAD_VER: return "ADLX_BAD_VER";
    case ADLX_UNKNOWN_INTERFACE: return "ADLX_UNKNOWN_INTERFACE";
    case ADLX_TERMINATED: return "ADLX_TERMINATED";
    case ADLX_ADL_INIT_ERROR: return "ADLX_ADL_INIT_ERROR";
    case ADLX_NOT_FOUND: return "ADLX_NOT_FOUND";
    case ADLX_INVALID_OBJECT: return "ADLX_INVALID_OBJECT";
    case ADLX_ORPHAN_OBJECTS: return "ADLX_ORPHAN_OBJECTS";
    case ADLX_NOT_SUPPORTED: return "ADLX_NOT_SUPPORTED";
    case ADLX_PENDING_OPERATION: return "ADLX_PENDING_OPERATION";
    case ADLX_GPU_INACTIVE: return "ADLX_GPU_INACTIVE";
    case ADLX_GPU_IN_USE: return "ADLX_GPU_IN_USE";
    case ADLX_NOT_ACTIVE: return "ADLX_NOT_ACTIVE";
    case ADLX_RESET_NEEDED: return "ADLX_RESET_NEEDED";
    case ADLX_TIMEOUT_OPERATION: return "ADLX_TIMEOUT_OPERATION";
    default: return "ADLX_UNKNOWN_RESULT";
    }
}

} // namespace redline
