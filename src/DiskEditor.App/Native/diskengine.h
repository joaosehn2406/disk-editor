// diskengine.h: contrato entre o C e o C#.
// Define as estruturas de dados e as 5 funções públicas do libdiskengine.so.
// parser.c e linux.c implementam essas funções; o C# as chama por P/Invoke (DllImport).

#ifndef DISKENGINE_H
#define DISKENGINE_H

#include <stdint.h>
#include <stddef.h>

// Marca uma função como pública: só ela fica visível para o C# dentro do .so.
#define DE_API __attribute__((visibility("default")))

// Função de leitura que quem chama entrega ao parser: lê length bytes a partir de offset.
// Devolve 1 se leu tudo e 0 se falhou. É assim que o parser lê o disco sem saber de onde vêm os bytes.
typedef int (*de_read_fn)(
    void *context,
    uint64_t offset,
    void *buffer,
    size_t length);

// Uma partição encontrada: LBA inicial, tamanho em setores e tipo (ex.: "GPT 0FC63DAF-8483-4772").
typedef struct {
    uint64_t start;
    uint64_t length;
    char type[48];
} de_partition;

// Callback que recebe cada partição encontrada.
typedef void (*de_partition_fn)(
    void *user,
    const de_partition *partition);

// Interpreta MBR, EBR e GPT lendo os setores pela função read e entrega cada partição por emit.
// Devolve 0 em caso de sucesso, inclusive quando o disco não tem tabela de partições.
DE_API int de_parse(
    de_read_fn read,
    void *ctx,
    uint64_t bytes,
    uint32_t sector,
    de_partition_fn emit,
    void *user,
    char *error,
    size_t error_size);

// Callback que recebe cada disco encontrado: nome (/dev/...), tamanho, setor e erro (vazio se deu certo).
typedef void (*de_disk_fn)(
    void *user,
    const char *name,
    uint64_t bytes,
    uint32_t sector,
    const char *error);

// Lista todos os discos do computador e as partições de cada um.
DE_API int de_scan(
    de_disk_fn disk,
    de_partition_fn partition,
    void *user);

// Em qual dispositivo (major:minor) e sistema de arquivos (número mágico do statfs) um arquivo está.
typedef struct {
    uint32_t dev_major;
    uint32_t dev_minor;
    uint64_t fs_magic;
    uint64_t size;
} de_file_info;

// Um pedaço contíguo do arquivo: posição no arquivo, posição no disco, tamanho e flags do FIEMAP.
typedef struct {
    uint64_t logical;
    uint64_t physical;
    uint64_t length;
    uint32_t flags;
    uint32_t reserved;
} de_extent;

// Callback que recebe cada extent do arquivo.
typedef void (*de_extent_fn)(
    void *user,
    const de_extent *extent);

// Preenche info com o dispositivo e o sistema de arquivos do arquivo aberto em fd.
DE_API int de_file_info_get(
    int fd,
    de_file_info *info,
    char *error,
    size_t error_size);

// Lista os extents do arquivo aberto em fd (FIEMAP) e entrega cada um por emit.
DE_API int de_file_extents(
    int fd,
    de_extent_fn emit,
    void *user,
    char *error,
    size_t error_size);

// Converte um endereço lógico do btrfs em posição no dispositivo (physical) e diz qual dispositivo é.
DE_API int de_btrfs_map(
    int fd,
    uint64_t logical,
    uint64_t *physical,
    uint64_t *devid,
    char *device,
    size_t device_size,
    char *error,
    size_t error_size);
#endif
