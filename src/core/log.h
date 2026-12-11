#pragma once

#include "redline/redline.h"

namespace redline {

// Writes one line to the process log, if one was opened with rl_log_open.
// printf-style formatting. Safe to call from any thread.
void log(int32_t level, const char* fmt, ...);

// Logs the outcome of a call that changes driver state and returns st,
// so setters can end with `return logged(st, "...", ...)`.
rl_status logged(rl_status st, const char* fmt, ...);

} // namespace redline
