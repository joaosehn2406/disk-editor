#ifndef DISKENGINE_H
#define DISKENGINE_H

#include <stdint.h>
#include <stddef.h>

#ifdef _WIN32
#define DE_API __declspec(dllexport)
#define DE_CALL __cdecl
#else
#define DE_API
#define DE_CALL
#endif

typedef int (*de_read_fn)(
    void *context,
    uint64_t offset,
    void *buffer,
    size_t length);

typedef struct {
    uint64_t start;
    uint64_t length;
    char type[48];
} de_partition;

typedef void (DE_CALL *de_partition_fn)(
    void *user,
    const de_partition *partition);

/* Returns zero on success, including an absent partition table. */
DE_API int DE_CALL de_parse(
    de_read_fn read,
    void *ctx,
    uint64_t bytes,
    uint32_t sector,
    de_partition_fn emit,
    void *user,
    char *error,
    size_t error_size);

typedef void (DE_CALL *de_disk_fn)(
    void *user,
    const char *name,
    uint64_t bytes,
    uint32_t sector,
    const char *error);

DE_API int DE_CALL de_scan(
    de_disk_fn disk,
    de_partition_fn partition,
    void *user);

#endif
