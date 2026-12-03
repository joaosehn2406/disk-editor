#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <winioctl.h>
#include <stdio.h>
#include <string.h>
#include <wchar.h>

#pragma comment(lib, "advapi32.lib")

static const wchar_t fixture_path[] = L"C:\\Demo\\prova.bin";
static const char marker[] = "A File Crispr - prova por LBA";

static int fail(const wchar_t *operation)
{
    fwprintf(stderr, L"%ls (Win32 %lu)\n", operation, GetLastError());
    return 1;
}

static BOOL enable_volume_privilege(void)
{
    HANDLE token;
    if (!OpenProcessToken(GetCurrentProcess(), TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, &token))
        return FALSE;
    TOKEN_PRIVILEGES privileges = {0};
    privileges.PrivilegeCount = 1;
    privileges.Privileges[0].Attributes = SE_PRIVILEGE_ENABLED;
    BOOL ok = LookupPrivilegeValueW(NULL, L"SeManageVolumePrivilege", &privileges.Privileges[0].Luid) &&
        AdjustTokenPrivileges(token, FALSE, &privileges, 0, NULL, NULL);
    DWORD error = GetLastError();
    CloseHandle(token);
    SetLastError(error);
    return ok && error == ERROR_SUCCESS;
}

static int initialize(void)
{
    if (!CreateDirectoryW(L"C:\\Demo", NULL) && GetLastError() != ERROR_ALREADY_EXISTS)
        return fail(L"CreateDirectory");

    HANDLE file = CreateFileW(fixture_path, GENERIC_WRITE, 0, NULL, CREATE_NEW,
        FILE_ATTRIBUTE_NORMAL, NULL);
    if (file == INVALID_HANDLE_VALUE)
        return fail(L"CreateFile (o arquivo de prova deve ser novo)");

    static BYTE data[65536];
    memset(data, '.', sizeof data);
    memcpy(data, marker, sizeof marker - 1);
    DWORD written;
    int result = 0;
    if (!WriteFile(file, data, sizeof data, &written, NULL) || written != sizeof data ||
        !FlushFileBuffers(file))
        result = fail(L"WriteFile/FlushFileBuffers");
    CloseHandle(file);
    if (result == 0)
        wprintf(L"Arquivo criado: %ls\n", fixture_path);
    return result;
}

static int inspect(HANDLE file, HANDLE volume, const wchar_t *path)
{
    wchar_t resolved[MAX_PATH];
    DWORD resolved_length = GetFinalPathNameByHandleW(file, resolved, ARRAYSIZE(resolved),
        FILE_NAME_NORMALIZED | VOLUME_NAME_DOS);
    if (resolved_length == 0 || resolved_length >= ARRAYSIZE(resolved) ||
        _wcsnicmp(resolved, L"\\\\?\\C:\\", 7) != 0) {
        fwprintf(stderr, L"Informe um arquivo em C:.\n");
        return 1;
    }

    BY_HANDLE_FILE_INFORMATION info;
    wchar_t filesystem[16];
    if (!GetFileInformationByHandle(file, &info) ||
        !GetVolumeInformationByHandleW(file, NULL, 0, NULL, NULL, NULL,
            filesystem, ARRAYSIZE(filesystem)))
        return fail(L"Informacoes do arquivo");
    if (_wcsicmp(filesystem, L"NTFS") != 0 ||
        (info.dwFileAttributes & (FILE_ATTRIBUTE_COMPRESSED | FILE_ATTRIBUTE_ENCRYPTED |
            FILE_ATTRIBUTE_SPARSE_FILE | FILE_ATTRIBUTE_REPARSE_POINT))) {
        fwprintf(stderr, L"O arquivo deve ter dados comuns alocados em NTFS.\n");
        return 1;
    }

    DWORD sectors_per_cluster, sector_size, unused_free, unused_total;
    FILE_STORAGE_INFO storage;
    if (!GetDiskFreeSpaceW(L"C:\\", &sectors_per_cluster, &sector_size, &unused_free, &unused_total) ||
        !GetFileInformationByHandleEx(file, FileStorageInfo, &storage, sizeof storage))
        return fail(L"Geometria de C:");
    DWORD alignment = max(storage.PhysicalBytesPerSectorForPerformance,
        storage.PhysicalBytesPerSectorForAtomicity);
    DWORD read_size = max(alignment, sector_size);
    ULONGLONG cluster_size = (ULONGLONG)sectors_per_cluster * sector_size;
    ULONGLONG file_size = ((ULONGLONG)info.nFileSizeHigh << 32) | info.nFileSizeLow;
    if (sector_size == 0 || read_size % sector_size != 0 || file_size < read_size) {
        fwprintf(stderr, L"Arquivo curto para a leitura alinhada.\n");
        return 1;
    }

    STARTING_VCN_INPUT_BUFFER start = {0};
    RETRIEVAL_POINTERS_BUFFER pointers;
    DWORD returned;
    BOOL ok = DeviceIoControl(file, FSCTL_GET_RETRIEVAL_POINTERS, &start, sizeof start,
        &pointers, sizeof pointers, &returned, NULL);
    if (!ok && GetLastError() != ERROR_MORE_DATA)
        return fail(L"FSCTL_GET_RETRIEVAL_POINTERS");
    if (returned < sizeof pointers || pointers.ExtentCount == 0 || pointers.StartingVcn.QuadPart != 0 ||
        pointers.Extents[0].Lcn.QuadPart < 0 || pointers.Extents[0].NextVcn.QuadPart <= 0) {
        fwprintf(stderr, L"O primeiro cluster precisa ter um extent alocado.\n");
        return 1;
    }

    RETRIEVAL_POINTER_BASE base;
    VOLUME_DISK_EXTENTS extents;
    if (!DeviceIoControl(volume, FSCTL_GET_RETRIEVAL_POINTER_BASE, NULL, 0, &base,
        sizeof base, &returned, NULL))
        return fail(L"FSCTL_GET_RETRIEVAL_POINTER_BASE");
    if (!DeviceIoControl(volume, IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS, NULL, 0, &extents,
        sizeof extents, &returned, NULL))
        return fail(L"IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS");

    LONGLONG volume_start = extents.Extents[0].StartingOffset.QuadPart;
    LONGLONG volume_length = extents.Extents[0].ExtentLength.QuadPart;
    if (extents.NumberOfDiskExtents != 1 || volume_start < 0 || volume_length < sector_size ||
        base.FileAreaOffset.QuadPart < 0 || cluster_size == 0) {
        fwprintf(stderr, L"C: deve ser um volume simples em um unico disco.\n");
        return 1;
    }
    ULONGLONG extent_offset = (ULONGLONG)base.FileAreaOffset.QuadPart * sector_size +
        (ULONGLONG)pointers.Extents[0].Lcn.QuadPart * cluster_size;
    ULONGLONG disk_offset = volume_start + extent_offset;
    if (extent_offset > (ULONGLONG)volume_length - sector_size || disk_offset % sector_size != 0) {
        fwprintf(stderr, L"O setor calculado esta fora de C: ou desalinhado.\n");
        return 1;
    }

    BYTE *data = VirtualAlloc(NULL, read_size, MEM_RESERVE | MEM_COMMIT, PAGE_READWRITE);
    if (!data)
        return fail(L"VirtualAlloc");
    if ((alignment && (ULONG_PTR)data % alignment != 0) ||
        !ReadFile(file, data, read_size, &returned, NULL) || returned != read_size) {
        int result = fail(L"Leitura alinhada sem cache");
        VirtualFree(data, 0, MEM_RELEASE);
        return result;
    }

    wprintf(L"%ls\nDisco=%lu  C:=[%llu, %llu)  Setor=%lu bytes\n"
        L"LCN=%lld  Offset=%llu  LBA=%llu  ByteNoSetor=0\n"
        L"Byte=%02X  ASCII=%lc  UptimeMs=%llu\n",
        path, extents.Extents[0].DiskNumber, (ULONGLONG)volume_start,
        (ULONGLONG)volume_start + volume_length, sector_size,
        pointers.Extents[0].Lcn.QuadPart, disk_offset, disk_offset / sector_size,
        (unsigned)data[0], (wint_t)(data[0] >= 32 && data[0] <= 126 ? data[0] : '.'),
        GetTickCount64());
    VirtualFree(data, 0, MEM_RELEASE);
    return 0;
}

int wmain(int argc, wchar_t **argv)
{
    if (argc != 2) {
        fwprintf(stderr, L"Uso: FileCrisprGuest.exe init | C:\\Demo\\prova.bin\n");
        return 2;
    }
    if (wcscmp(argv[1], L"init") == 0)
        return initialize();
    if (!enable_volume_privilege())
        return fail(L"SeManageVolumePrivilege (execute como administrador dentro da VM)");

    HANDLE file = CreateFileW(argv[1], GENERIC_READ, FILE_SHARE_READ, NULL, OPEN_EXISTING,
        FILE_FLAG_NO_BUFFERING, NULL);
    if (file == INVALID_HANDLE_VALUE)
        return fail(L"Abrir arquivo por nome");
    HANDLE volume = CreateFileW(L"\\\\.\\C:", GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE,
        NULL, OPEN_EXISTING, 0, NULL);
    int result = volume == INVALID_HANDLE_VALUE ? fail(L"Abrir C: (execute como administrador)")
        : inspect(file, volume, argv[1]);
    if (volume != INVALID_HANDLE_VALUE)
        CloseHandle(volume);
    CloseHandle(file);
    return result;
}
