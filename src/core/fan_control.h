#pragma once

namespace redline {

// Called when the fan curve in the driver is written by anything else
// (applying a profile, a reset), so the hysteresis starts over from it.
void fanControlForget();

} // namespace redline
