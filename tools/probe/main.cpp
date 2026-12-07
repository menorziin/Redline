// redline-probe: read-only check of which ADLX features work on this
// machine. Meant to be run on a system with only the AMD display driver
// installed ("Driver Only"), to confirm Redline can work without AMD Software.

#include <filesystem>
#include <fstream>
#include <iostream>
#include <string>

#include <windows.h>

#include "adlx_session.h"
#include "system_report.h"

namespace {

std::wstring exeDir()
{
    wchar_t path[MAX_PATH] = {};
    DWORD len = GetModuleFileNameW(nullptr, path, MAX_PATH);
    std::wstring p(path, len);
    size_t slash = p.find_last_of(L"\\/");
    return slash == std::wstring::npos ? L"." : p.substr(0, slash);
}

bool hasArg(int argc, char** argv, const char* arg)
{
    for (int i = 1; i < argc; ++i)
        if (std::string(argv[i]) == arg)
            return true;
    return false;
}

} // namespace

int main(int argc, char** argv)
{
    std::string text;
    int exitCode = 0;
    {
        redline::AdlxSession session;
        text = redline::formatReport(redline::buildSystemReport(session));
        exitCode = session.ok() ? 0 : 1;
    }

    std::cout << "Redline probe\n\n" << text;

    const std::wstring outPath = exeDir() + L"\\redline-probe.txt";
    std::ofstream out(std::filesystem::path(outPath), std::ios::binary);
    if (out) {
        out << text;
        std::wcout << L"Report saved to " << outPath << L"\n";
    }

    if (!hasArg(argc, argv, "--no-pause")) {
        std::cout << "\nPress Enter to exit...";
        std::cin.get();
    }
    return exitCode;
}
