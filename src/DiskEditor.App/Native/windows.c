#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <winioctl.h>
#include <setupapi.h>
#include <initguid.h>
#include <ntddstor.h>
#include <stdlib.h>
#include <stdio.h>
#include "diskengine.h"

typedef struct {
    de_partition *items;
    size_t count;
    size_t capacity;
    int failed;
} collection;

static void DE_CALL collect(
    void *user,
    const de_partition *p)
{
    collection *c = (collection *) user;

    if (c->count == c->capacity) {
        size_t cap = c->capacity ? c->capacity * 2 : 16;
        void *pnew = realloc(c->items, cap * sizeof *c->items);

        if (!pnew) {
            c->failed = 1;
            return;
        }
        c->items = (de_partition *) pnew;
        c->capacity = cap;
    }
    c->items[c->count++] = *p;
}

static int read_disk(
    void *ctx,
    uint64_t offset,
    void *buffer,
    size_t size)
{
    HANDLE h = (HANDLE) ctx;
    LARGE_INTEGER pos;
    DWORD got;

    pos.QuadPart = (LONGLONG) offset;
    return size <= MAXDWORD &&
           offset <= INT64_MAX &&
           SetFilePointerEx(h, pos, NULL, FILE_BEGIN) &&
           ReadFile(h, buffer, (DWORD) size, &got, NULL) &&
           got == size;
}

int DE_CALL de_scan(
    de_disk_fn disk,
    de_partition_fn partition,
    void *user)
{
    HDEVINFO set;
    DWORD index;
    int status = 0;

    if (!disk || !partition) {
        return -1;
    }

    set = SetupDiGetClassDevsW(
        &GUID_DEVINTERFACE_DISK,
        NULL,
        NULL,
        DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
    if (set == INVALID_HANDLE_VALUE) {
        return (int) GetLastError();
    }

    for (index = 0;; index++) {
        SP_DEVICE_INTERFACE_DATA iface;
        PSP_DEVICE_INTERFACE_DETAIL_DATA_W detail;
        DWORD needed = 0;
        DWORD got;
        HANDLE h;
        char name[128];
        char err[256] = "";
        uint64_t bytes = 0;
        uint32_t ss = 0;
        collection c = {0};
        size_t i;
        DISK_GEOMETRY_EX geometry;
        STORAGE_DEVICE_NUMBER number;

        iface.cbSize = sizeof iface;
        if (!SetupDiEnumDeviceInterfaces(
                set,
                NULL,
                &GUID_DEVINTERFACE_DISK,
                index,
                &iface)) {
            if (GetLastError() != ERROR_NO_MORE_ITEMS) {
                status = (int) GetLastError();
            }

            break;
        }

        snprintf(name, sizeof name, "Dispositivo %lu", (unsigned long) index);
        SetupDiGetDeviceInterfaceDetailW(set, &iface, NULL, 0, &needed, NULL);
        detail = (PSP_DEVICE_INTERFACE_DETAIL_DATA_W) malloc(needed);
        if (!detail) {
            status = ERROR_NOT_ENOUGH_MEMORY;
            break;
        }

        detail->cbSize = sizeof *detail;
        if (!SetupDiGetDeviceInterfaceDetailW(
                set,
                &iface,
                detail,
                needed,
                NULL,
                NULL)) {
            snprintf(
                err,
                sizeof err,
                "Erro ao identificar dispositivo: %lu",
                (unsigned long) GetLastError());
            disk(user, name, 0, 0, err);
            free(detail);
            continue;
        }

        h = CreateFileW(
            detail->DevicePath,
            GENERIC_READ,
            FILE_SHARE_READ | FILE_SHARE_WRITE,
            NULL,
            OPEN_EXISTING,
            0,
            NULL);
        free(detail);
        if (h == INVALID_HANDLE_VALUE) {
            snprintf(
                err,
                sizeof err,
                "Erro ao abrir para leitura: %lu",
                (unsigned long) GetLastError());
            disk(user, name, 0, 0, err);
            continue;
        }

        if (DeviceIoControl(
                h,
                IOCTL_STORAGE_GET_DEVICE_NUMBER,
                NULL,
                0,
                &number,
                sizeof number,
                &got,
                NULL)) {
            snprintf(
                name,
                sizeof name,
                "Disco físico %lu",
                (unsigned long) number.DeviceNumber);
        }

        if (!DeviceIoControl(
                h,
                IOCTL_DISK_GET_DRIVE_GEOMETRY_EX,
                NULL,
                0,
                &geometry,
                sizeof geometry,
                &got,
                NULL) ||
            geometry.DiskSize.QuadPart <= 0) {
            snprintf(
                err,
                sizeof err,
                "Erro ao consultar geometria: %lu",
                (unsigned long) GetLastError());
        } else {
            bytes = (uint64_t) geometry.DiskSize.QuadPart;
            ss = geometry.Geometry.BytesPerSector;
            de_parse(read_disk, h, bytes, ss, collect, &c, err, sizeof err);
            if (c.failed) {
                snprintf(err, sizeof err, "Memória insuficiente");
            }
        }

        CloseHandle(h);
        disk(user, name, bytes, ss, err);
        if (!err[0]) {
            for (i = 0; i < c.count; i++) {
                partition(user, &c.items[i]);
            }
        }

        free(c.items);
    }

    SetupDiDestroyDeviceInfoList(set);
    return status;
}
