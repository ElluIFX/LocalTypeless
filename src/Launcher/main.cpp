#define WIN32_LEAN_AND_MEAN
#include <windows.h>

#include <string>

#pragma comment(lib, "user32.lib")

static int ReportLaunchError(DWORD error)
{
    LPWSTR message = nullptr;
    if (FormatMessageW(FORMAT_MESSAGE_ALLOCATE_BUFFER | FORMAT_MESSAGE_FROM_SYSTEM | FORMAT_MESSAGE_IGNORE_INSERTS,
        nullptr, error, 0, reinterpret_cast<LPWSTR>(&message), 0, nullptr))
    {
        MessageBoxW(nullptr, message, L"LocalTypeless", MB_OK | MB_ICONERROR);
        LocalFree(message);
    }

    return static_cast<int>(error);
}

int WINAPI wWinMain(HINSTANCE, HINSTANCE, PWSTR arguments, int showCommand)
{
    std::wstring launcherPath(32768, L'\0');
    const auto capacity = static_cast<DWORD>(launcherPath.size());
    const DWORD length = GetModuleFileNameW(nullptr, launcherPath.data(), capacity);
    if (length == 0)
        return ReportLaunchError(GetLastError());
    if (length >= capacity)
        return ReportLaunchError(ERROR_INSUFFICIENT_BUFFER);
    launcherPath.resize(length);

    const auto separator = launcherPath.find_last_of(L'\\');
    if (separator == std::wstring::npos)
        return ReportLaunchError(ERROR_INVALID_NAME);

    const std::wstring directory = launcherPath.substr(0, separator + 1) + L"Bin";
    const std::wstring executable = directory + L"\\LocalTypeless.exe";
    std::wstring commandLine = L"\"" + executable + L"\"";
    if (*arguments != L'\0')
    {
        commandLine += L' ';
        commandLine += arguments;
    }

    STARTUPINFOW startup = {};
    startup.cb = sizeof(startup);
    startup.dwFlags = STARTF_USESHOWWINDOW;
    startup.wShowWindow = static_cast<WORD>(showCommand);
    PROCESS_INFORMATION process = {};
    if (!CreateProcessW(executable.c_str(), commandLine.data(), nullptr, nullptr, FALSE, 0, nullptr,
        directory.c_str(), &startup, &process))
        return ReportLaunchError(GetLastError());

    CloseHandle(process.hThread);
    CloseHandle(process.hProcess);
    return 0;
}
