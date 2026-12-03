// linux.c: a parte do motor que conversa com o kernel do Linux.
// Lista os discos (/sys/block), lê tamanho e setor por ioctl, pede os extents de um arquivo (FIEMAP)
// e traduz endereços do btrfs pela árvore de chunks.

#define _GNU_SOURCE
#include <dirent.h>
#include <errno.h>
#include <fcntl.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <endian.h>
#include <sys/ioctl.h>
#include <sys/stat.h>
#include <sys/statfs.h>
#include <sys/sysmacros.h>
#include <linux/fs.h>
#include <linux/fiemap.h>
#include <linux/btrfs.h>
#include <linux/btrfs_tree.h>
#include <unistd.h>
#include "diskengine.h"

typedef struct {
    de_partition *items;
    size_t count;
    size_t capacity;
    int failed;
} collection;

// Callback interno: guarda cada partição numa lista até o disco terminar de ser lido.
static void collect(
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

// Função de leitura entregue ao parser: pread no /dev aberto, repetindo até ler tudo.
static int read_disk(
    void *ctx,
    uint64_t offset,
    void *buffer,
    size_t size)
{
    int fd = *(int *) ctx;
    size_t done = 0;

    if (offset > (uint64_t) INT64_MAX) {
        return 0;
    }

    while (done < size) {
        ssize_t got = pread(fd, (char *) buffer + done, size - done, (off_t) (offset + done));

        if (got < 0 && errno == EINTR) {
            continue;
        }
        if (got <= 0) {
            return 0;
        }
        done += (size_t) got;
    }

    return 1;
}

// Compara dois nomes de disco para ordenar a lista em ordem alfabética.
static int compare_names(
    const void *a,
    const void *b)
{
    return strcmp(*(char *const *) a, *(char *const *) b);
}

// Lê um número de /sys/block/<disco>/<arquivo> (ex.: size).
static uint64_t read_sys_number(
    const char *disk,
    const char *file)
{
    char path[512];
    unsigned long long value = 0;
    FILE *f;

    snprintf(path, sizeof path, "/sys/block/%s/%s", disk, file);
    f = fopen(path, "r");
    if (!f) {
        return 0;
    }
    if (fscanf(f, "%llu", &value) != 1) {
        value = 0;
    }
    fclose(f);
    return (uint64_t) value;
}

// Monta a mensagem de erro de abertura do /dev (sem permissão ou outro erro).
static void describe_open_error(
    char *err,
    size_t size,
    const char *device,
    int code)
{
    if (code == EACCES || code == EPERM) {
        snprintf(
            err,
            size,
            "Sem permissão para abrir %s: execute como root ou entre no grupo disk",
            device);
    } else {
        snprintf(err, size, "Erro ao abrir %s: %s", device, strerror(code));
    }
}

// Função pública: lista os discos, abre cada /dev, pega tamanho e setor e chama o parser.
int de_scan(
    de_disk_fn disk,
    de_partition_fn partition,
    void *user)
{
    DIR *dir;
    struct dirent *entry;
    char **names = NULL;
    size_t count = 0;
    size_t capacity = 0;
    size_t index;
    int status = 0;

    if (!disk || !partition) {
        return -1;
    }

    dir = opendir("/sys/block");
    if (!dir) {
        return errno ? errno : -1;
    }

    while ((entry = readdir(dir)) != NULL) {
        char *copy;

        if (entry->d_name[0] == '.') {
            continue;
        }
        if (read_sys_number(entry->d_name, "size") == 0) {
            continue;
        }
        if (count == capacity) {
            size_t cap = capacity ? capacity * 2 : 16;
            char **pnew = (char **) realloc(names, cap * sizeof *names);

            if (!pnew) {
                status = ENOMEM;
                break;
            }
            names = pnew;
            capacity = cap;
        }
        copy = strdup(entry->d_name);
        if (!copy) {
            status = ENOMEM;
            break;
        }
        names[count++] = copy;
    }
    closedir(dir);

    if (count > 1) {
        qsort(names, count, sizeof *names, compare_names);
    }

    for (index = 0; index < count; index++) {
        char device[128];
        char err[256] = "";
        uint64_t bytes = 0;
        uint32_t ss = 0;
        collection c = {0};
        size_t i;
        int fd;

        snprintf(device, sizeof device, "/dev/%s", names[index]);
        fd = open(device, O_RDONLY | O_CLOEXEC);
        if (fd < 0) {
            describe_open_error(err, sizeof err, device, errno);
            bytes = read_sys_number(names[index], "size") * 512u;
            ss = (uint32_t) read_sys_number(names[index], "queue/logical_block_size");
            disk(user, device, bytes, ss, err);
            continue;
        }

        {
            unsigned long long size64 = 0;
            int logical = 0;

            if (ioctl(fd, BLKGETSIZE64, &size64) != 0 || size64 == 0 ||
                ioctl(fd, BLKSSZGET, &logical) != 0 || logical <= 0) {
                snprintf(err, sizeof err, "Erro ao consultar geometria: %s", strerror(errno));
            } else {
                bytes = (uint64_t) size64;
                ss = (uint32_t) logical;
                de_parse(read_disk, &fd, bytes, ss, collect, &c, err, sizeof err);
                if (c.failed) {
                    snprintf(err, sizeof err, "Memória insuficiente");
                }
            }
        }

        close(fd);
        disk(user, device, bytes, ss, err);
        if (!err[0]) {
            for (i = 0; i < c.count; i++) {
                partition(user, &c.items[i]);
            }
        }

        free(c.items);
    }

    for (index = 0; index < count; index++) {
        free(names[index]);
    }
    free(names);
    return status;
}

// Escreve "prefixo: descrição do errno" no buffer de erro.
static void set_error(
    char *error,
    size_t size,
    const char *prefix,
    int code)
{
    if (error && size) {
        snprintf(error, size, "%s: %s", prefix, strerror(code));
    }
}

// Função pública: diz em qual dispositivo (major:minor) e sistema de arquivos o arquivo está.
int de_file_info_get(
    int fd,
    de_file_info *info,
    char *error,
    size_t error_size)
{
    struct stat st;
    struct statfs sf;

    if (!info) {
        return -1;
    }
    if (fstat(fd, &st) != 0 || fstatfs(fd, &sf) != 0) {
        int code = errno;
        set_error(error, error_size, "Erro ao consultar o arquivo", code);
        return code ? code : -1;
    }

    info->dev_major = major(st.st_dev);
    info->dev_minor = minor(st.st_dev);
    info->fs_magic = (uint64_t) (unsigned long) sf.f_type;
    info->size = (uint64_t) st.st_size;
    return 0;
}

// Quantos extents o FIEMAP devolve por chamada.
#define DE_FIEMAP_BATCH 128

// Função pública: pede ao kernel (FIEMAP) os extents do arquivo e entrega cada um por callback.
int de_file_extents(
    int fd,
    de_extent_fn emit,
    void *user,
    char *error,
    size_t error_size)
{
    size_t bytes = sizeof(struct fiemap) + DE_FIEMAP_BATCH * sizeof(struct fiemap_extent);
    struct fiemap *map;
    uint64_t start = 0;
    int done = 0;

    if (!emit) {
        return -1;
    }
    map = (struct fiemap *) malloc(bytes);
    if (!map) {
        set_error(error, error_size, "Memória insuficiente", ENOMEM);
        return ENOMEM;
    }

    while (!done) {
        uint32_t i;

        memset(map, 0, bytes);
        map->fm_start = start;
        map->fm_length = FIEMAP_MAX_OFFSET - start;
        map->fm_flags = FIEMAP_FLAG_SYNC;
        map->fm_extent_count = DE_FIEMAP_BATCH;
        if (ioctl(fd, FS_IOC_FIEMAP, map) != 0) {
            int code = errno;
            set_error(error, error_size, "O sistema de arquivos não informou os extents (FIEMAP)", code);
            free(map);
            return code ? code : -1;
        }
        if (map->fm_mapped_extents == 0) {
            break;
        }
        for (i = 0; i < map->fm_mapped_extents; i++) {
            const struct fiemap_extent *e = &map->fm_extents[i];
            de_extent x;

            x.logical = e->fe_logical;
            x.physical = e->fe_physical;
            x.length = e->fe_length;
            x.flags = e->fe_flags;
            x.reserved = 0;
            emit(user, &x);
            start = e->fe_logical + e->fe_length;
            if (e->fe_flags & FIEMAP_EXTENT_LAST) {
                done = 1;
            }
        }
    }

    free(map);
    return 0;
}

// Função pública: acha na árvore de chunks do btrfs o chunk que contém o endereço lógico e calcula a posição no dispositivo.
int de_btrfs_map(
    int fd,
    uint64_t logical,
    uint64_t *physical,
    uint64_t *devid,
    char *device,
    size_t device_size,
    char *error,
    size_t error_size)
{
    struct btrfs_ioctl_search_args args;
    uint64_t min_offset = 0;
    int found = 0;
    uint64_t chunk_start = 0;
    uint64_t chunk_type = 0;
    uint64_t stripe_devid = 0;
    uint64_t stripe_offset = 0;
    struct btrfs_ioctl_dev_info_args info;

    if (!physical || !devid) {
        return -1;
    }

    while (!found) {
        struct btrfs_ioctl_search_key *key = &args.key;
        size_t pos = 0;
        uint32_t i;
        uint64_t last = 0;

        memset(&args, 0, sizeof args);
        key->tree_id = BTRFS_CHUNK_TREE_OBJECTID;
        key->min_objectid = BTRFS_FIRST_CHUNK_TREE_OBJECTID;
        key->max_objectid = BTRFS_FIRST_CHUNK_TREE_OBJECTID;
        key->min_type = BTRFS_CHUNK_ITEM_KEY;
        key->max_type = BTRFS_CHUNK_ITEM_KEY;
        key->min_offset = min_offset;
        key->max_offset = logical;
        key->max_transid = (uint64_t) -1;
        key->nr_items = 4096;

        if (ioctl(fd, BTRFS_IOC_TREE_SEARCH, &args) != 0) {
            int code = errno;
            set_error(
                error,
                error_size,
                code == EPERM ? "Ler a árvore de chunks do btrfs exige root" : "Falha ao ler a árvore de chunks do btrfs",
                code);
            return code ? code : -1;
        }
        if (key->nr_items == 0) {
            break;
        }

        for (i = 0; i < key->nr_items; i++) {
            struct btrfs_ioctl_search_header header;

            if (pos + sizeof header > sizeof args.buf) {
                break;
            }
            memcpy(&header, args.buf + pos, sizeof header);
            pos += sizeof header;
            if (pos + header.len > sizeof args.buf) {
                break;
            }
            if (header.type == BTRFS_CHUNK_ITEM_KEY && header.len >= sizeof(struct btrfs_chunk)) {
                struct btrfs_chunk chunk;
                uint64_t length;

                memcpy(&chunk, args.buf + pos, sizeof chunk);
                length = le64toh(chunk.length);
                if (header.offset <= logical && logical - header.offset < length) {
                    found = 1;
                    chunk_start = header.offset;
                    chunk_type = le64toh(chunk.type);
                    stripe_devid = le64toh(chunk.stripe.devid);
                    stripe_offset = le64toh(chunk.stripe.offset);
                }
            }
            pos += header.len;
            last = header.offset;
        }

        if (found || last >= logical || last == (uint64_t) -1) {
            break;
        }
        min_offset = last + 1;
    }

    if (!found) {
        if (error && error_size) {
            snprintf(error, error_size, "Nenhum chunk do btrfs contém o endereço lógico %llu", (unsigned long long) logical);
        }
        return ENOENT;
    }

    if (chunk_type & (BTRFS_BLOCK_GROUP_RAID0 | BTRFS_BLOCK_GROUP_RAID10 |
                      BTRFS_BLOCK_GROUP_RAID5 | BTRFS_BLOCK_GROUP_RAID6)) {
        if (error && error_size) {
            snprintf(error, error_size, "Perfil RAID0/10/5/6 do btrfs não é suportado no mapeamento");
        }
        return ENOTSUP;
    }

    *physical = stripe_offset + (logical - chunk_start);
    *devid = stripe_devid;

    if (device && device_size) {
        device[0] = 0;
        memset(&info, 0, sizeof info);
        info.devid = stripe_devid;
        if (ioctl(fd, BTRFS_IOC_DEV_INFO, &info) == 0) {
            snprintf(device, device_size, "%s", (const char *) info.path);
        }
    }

    return 0;
}
