#pragma once

#include <string>
#include <utility>
#include <vector>

namespace redline {

class AdlxSession;

struct ReportSection {
    std::string title;
    std::vector<std::pair<std::string, std::string>> entries;

    void add(std::string key, std::string value)
    {
        entries.emplace_back(std::move(key), std::move(value));
    }
};

struct SystemReport {
    std::vector<ReportSection> sections;
};

// Walks every ADLX service Redline plans to use and records whether each
// feature is reachable on this machine. Nothing is changed on the system.
SystemReport buildSystemReport(AdlxSession& session);

std::string formatReport(const SystemReport& report);

} // namespace redline
