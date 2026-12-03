// parser.c: interpreta a tabela de partições (MBR, EBR e GPT) a partir dos bytes do disco.
// Não abre nada: lê os setores pela função de leitura que recebe e devolve cada partição por callback.

#include "diskengine.h"
#include <stdlib.h>
#include <stdio.h>
#include <string.h>

// Lê um inteiro de 32 bits little-endian (byte menos significativo primeiro).
static uint32_t u32(const unsigned char *p)
{
    return (uint32_t) p[0] |
           (uint32_t) p[1] << 8 |
           (uint32_t) p[2] << 16 |
           (uint32_t) p[3] << 24;
}

// Lê um inteiro de 64 bits little-endian.
static uint64_t u64(const unsigned char *p)
{
    return (uint64_t) u32(p) | (uint64_t) u32(p + 4) << 32;
}

// Calcula o CRC32 que o GPT usa para saber se o cabeçalho e a tabela não estão corrompidos.
static uint32_t crc32(
    const unsigned char *p,
    size_t n)
{
    uint32_t c = ~0u;
    size_t i;
    int b;

    for (i = 0; i < n; i++) {
        c ^= p[i];
        for (b = 0; b < 8; b++) {
            c = (c >> 1) ^ (0xedb88320u & (0u - (c & 1u)));
        }
    }

    return ~c;
}

// Escreve a mensagem de erro e devolve -1.
static int fail(
    char *e,
    size_t n,
    const char *s)
{
    if (n) {
        snprintf(e, n, "%s", s);
    }

    return -1;
}

// Diz se o tipo MBR é de partição estendida (0x05, 0x0F, 0x85), que guarda partições lógicas.
static int extended(unsigned t)
{
    return t == 0x05 || t == 0x0f || t == 0x85;
}

// Confere se a faixa que começa em start e tem len setores cabe dentro do disco.
static int range(
    uint64_t start,
    uint64_t len,
    uint64_t total)
{
    return len && start < total && len <= total - start;
}

// Lê um setor inteiro pelo número (LBA) usando a função de leitura recebida.
static int sector_read(
    de_read_fn rd,
    void *ctx,
    uint64_t lba,
    uint32_t ss,
    unsigned char *buf)
{
    return rd(ctx, lba * (uint64_t) ss, buf, ss);
}

// Monta um de_partition e entrega pelo callback.
static void output(
    de_partition_fn emit,
    void *user,
    uint64_t s,
    uint64_t n,
    const char *type)
{
    de_partition p;

    p.start = s;
    p.length = n;
    snprintf(p.type, sizeof p.type, "%s", type);
    emit(user, &p);
}

// Lê o GPT: cabeçalho no LBA 1 ("EFI PART" + CRC32) e depois a tabela de entradas (+ CRC32).
static int gpt(
    de_read_fn rd,
    void *ctx,
    uint64_t total,
    uint32_t ss,
    de_partition_fn emit,
    void *user,
    char *err,
    size_t en)
{
    unsigned char *h = NULL;
    unsigned char *table = NULL;
    uint32_t hs;
    uint32_t count;
    uint32_t es;
    uint32_t expected;
    uint32_t i;
    uint64_t lba;
    uint64_t table_bytes;
    uint64_t sectors;
    uint64_t first;
    uint64_t last;
    int rc = -1;

    h = (unsigned char *) malloc(ss);
    if (!h) {
        return fail(err, en, "Memória insuficiente");
    }

    if (total < 2 || !sector_read(rd, ctx, 1, ss, h)) {
        fail(err, en, "Cabeçalho GPT truncado");
        goto done;
    }

    hs = u32(h + 12);
    if (memcmp(h, "EFI PART", 8) ||
        u32(h + 8) != 0x00010000 ||
        hs < 92 ||
        hs > ss ||
        u64(h + 24) != 1 ||
        u64(h + 32) >= total ||
        u64(h + 32) == 1) {
        fail(err, en, "Cabeçalho GPT inválido");
        goto done;
    }

    expected = u32(h + 16);
    memset(h + 16, 0, 4);
    if (crc32(h, hs) != expected) {
        fail(err, en, "CRC do cabeçalho GPT inválido");
        goto done;
    }

    first = u64(h + 40);
    last = u64(h + 48);
    lba = u64(h + 72);
    count = u32(h + 80);
    es = u32(h + 84);
    if (first > last ||
        first < 2 ||
        last >= total ||
        u64(h + 32) <= last ||
        !count ||
        es < 128 ||
        (es % 8) ||
        count > 16384 ||
        es > 4096) {
        fail(err, en, "Limites GPT inválidos");
        goto done;
    }

    table_bytes = (uint64_t) count * es;
    sectors = (table_bytes + ss - 1) / ss;
    if (lba < 2 ||
        !range(lba, sectors, total) ||
        lba + sectors > first ||
        table_bytes > 64u * 1024u * 1024u) {
        fail(err, en, "Tabela GPT fora do disco");
        goto done;
    }

    table = (unsigned char *) malloc((size_t) (sectors * ss));
    if (!table) {
        fail(err, en, "Memória insuficiente");
        goto done;
    }

    if (!rd(ctx, lba * (uint64_t) ss, table, (size_t) (sectors * ss))) {
        fail(err, en, "Tabela GPT truncada");
        goto done;
    }

    if (crc32(table, (size_t) table_bytes) != u32(h + 88)) {
        fail(err, en, "CRC da tabela GPT inválido");
        goto done;
    }

    for (i = 0; i < count; i++) {
        unsigned char *p = table + (size_t) i * es;
        unsigned j;
        int used = 0;
        uint64_t a;
        uint64_t b;

        for (j = 0; j < 16; j++) {
            used |= p[j];
        }

        if (!used) {
            continue;
        }

        a = u64(p + 32);
        b = u64(p + 40);
        if (a > b || a < first || b > last) {
            fail(err, en, "Partição GPT fora dos limites");
            goto done;
        }
    }

    for (i = 0; i < count; i++) {
        unsigned char *p = table + (size_t) i * es;
        unsigned j;
        int used = 0;
        char type[48];

        for (j = 0; j < 16; j++) {
            used |= p[j];
        }

        if (!used) {
            continue;
        }

        snprintf(
            type,
            sizeof type,
            "GPT %08X-%04X-%04X",
            u32(p),
            (unsigned) (p[4] | p[5] << 8),
            (unsigned) (p[6] | p[7] << 8));
        output(emit, user, u64(p + 32), u64(p + 40) - u64(p + 32) + 1, type);
    }
    rc = 0;

done:
    free(table);
    free(h);
    return rc;
}

// Função pública: lê o LBA 0, confere 55 AA e decide entre GPT (tipo 0xEE) e MBR com cadeia de EBRs.
int de_parse(
    de_read_fn rd,
    void *ctx,
    uint64_t bytes,
    uint32_t ss,
    de_partition_fn emit,
    void *user,
    char *err,
    size_t en)
{
    unsigned char *buf;
    uint64_t total;
    int i;
    int rc = -1;
    int protective = 0;

    if (en) {
        err[0] = 0;
    }

    if (!rd ||
        !emit ||
        ss < 512 ||
        ss > 65536 ||
        (ss & (ss - 1)) ||
        bytes < ss ||
        bytes % ss) {
        return fail(err, en, "Geometria inválida");
    }

    total = bytes / ss;
    buf = (unsigned char *) malloc(ss);
    if (!buf) {
        return fail(err, en, "Memória insuficiente");
    }

    if (!sector_read(rd, ctx, 0, ss, buf)) {
        fail(err, en, "Setor inicial truncado");
        goto done;
    }

    if (buf[510] != 0x55 || buf[511] != 0xaa) {
        rc = 0;
        goto done;
    }

    for (i = 0; i < 4; i++) {
        if (buf[446 + i * 16 + 4] == 0xee) {
            protective = 1;
        }
    }

    if (protective) {
        rc = gpt(rd, ctx, total, ss, emit, user, err, en);
        goto done;
    }

    {
        unsigned char mbr[64];

        memcpy(mbr, buf + 446, 64);
        for (i = 0; i < 4; i++) {
            unsigned char *p = mbr + i * 16;
            unsigned t = p[4];
            uint64_t a = u32(p + 8);
            uint64_t n = u32(p + 12);
            char type[48];

            if (!t && !a && !n) {
                continue;
            }

            if (!t || !range(a, n, total) || !a) {
                fail(err, en, "Partição MBR fora dos limites");
                goto done;
            }

            if (!extended(t)) {
                snprintf(type, sizeof type, "MBR 0x%02X", t);
                output(emit, user, a, n, type);
            } else {
                uint64_t base = a;
                uint64_t end = a + n;
                uint64_t current = a;
                uint64_t seen[1024];
                size_t used = 0;

                for (;;) {
                    unsigned char *q;
                    uint64_t next;
                    uint64_t rel;
                    uint64_t len;
                    unsigned kind;
                    size_t k;

                    for (k = 0; k < used; k++) {
                        if (seen[k] == current) {
                            fail(err, en, "Ciclo na cadeia EBR");
                            goto done;
                        }
                    }

                    if (used == 1024 || current < base || current >= end) {
                        fail(err, en, "Cadeia EBR fora dos limites");
                        goto done;
                    }
                    seen[used++] = current;

                    if (!sector_read(rd, ctx, current, ss, buf) ||
                        buf[510] != 0x55 ||
                        buf[511] != 0xaa) {
                        fail(err, en, "EBR inválido ou truncado");
                        goto done;
                    }

                    q = buf + 446;
                    kind = q[4];
                    rel = u32(q + 8);
                    len = u32(q + 12);
                    if (kind) {
                        if (extended(kind) ||
                            !rel ||
                            rel >= end - current ||
                            !range(current + rel, len, end)) {
                            fail(err, en, "Partição lógica fora dos limites");
                            goto done;
                        }
                        snprintf(type, sizeof type, "MBR lógica 0x%02X", kind);
                        output(emit, user, current + rel, len, type);
                    } else if (rel || len) {
                        fail(err, en, "Entrada EBR inválida");
                        goto done;
                    }

                    q += 16;
                    kind = q[4];
                    rel = u32(q + 8);
                    len = u32(q + 12);
                    if (!kind && !rel && !len) {
                        break;
                    }

                    if (!extended(kind) || !rel || !range(base + rel, len, end)) {
                        fail(err, en, "Ligação EBR inválida");
                        goto done;
                    }
                    next = base + rel;
                    current = next;
                }
            }
        }
    }
    rc = 0;

done:
    free(buf);
    return rc;
}
