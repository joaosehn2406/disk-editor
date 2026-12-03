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

#ifdef __linux__
typedef struct {
    uint32_t dev_major;
    uint32_t dev_minor;
    uint64_t fs_magic;
    uint64_t size;
} de_file_info;

typedef struct {
    uint64_t logical;
    uint64_t physical;
    uint64_t length;
    uint32_t flags;
    uint32_t reserved;
} de_extent;

typedef void (DE_CALL *de_extent_fn)(
    void *user,
    const de_extent *extent);

DE_API int DE_CALL de_file_info_get(
    int fd,
    de_file_info *info,
    char *error,
    size_t error_size);

DE_API int DE_CALL de_file_extents(
    int fd,
    de_extent_fn emit,
    void *user,
    char *error,
    size_t error_size);

DE_API int DE_CALL de_btrfs_map(
    int fd,
    uint64_t logical,
    uint64_t *physical,
    uint64_t *devid,
    char *device,
    size_t device_size,
    char *error,
    size_t error_size);
#endif

#endif
