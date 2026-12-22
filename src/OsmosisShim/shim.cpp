#include <windows.h>

// Minimal replacement for SHGetFolderPathW, which Windows 10 Mobile's
// kernelbase.dll does not export. WebKit uses it to locate a writable
// per-user folder; the app's temporary directory is always writable and
// isolated inside the package's AppContainer.
extern "C" HRESULT WINAPI SHGetFolderPathW(HWND, int, HANDLE, DWORD, LPWSTR pszPath) {
    if (!pszPath) return E_INVALIDARG;
    DWORD n = GetTempPathW(MAX_PATH, pszPath);
    if (n == 0 || n >= MAX_PATH) return E_FAIL;
    return S_OK;
}

BOOL WINAPI DllMain(HINSTANCE, DWORD, LPVOID) {
    return TRUE;
}
