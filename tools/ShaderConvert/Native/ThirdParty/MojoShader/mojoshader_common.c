#define __MOJOSHADER_INTERNAL__ 1
#include "mojoshader_internal.h"

MOJOSHADER_error MOJOSHADER_out_of_mem_error = { "Out of memory", NULL, MOJOSHADER_POSITION_NONE };
MOJOSHADER_parseData MOJOSHADER_out_of_mem_data = {
    1, &MOJOSHADER_out_of_mem_error,
    NULL, NULL, 0, 0, MOJOSHADER_TYPE_UNKNOWN, 0, 0, NULL,
    0, NULL, 0, NULL, 0, NULL, 0, NULL, 0, NULL, 0, NULL, 0, NULL,
    NULL, NULL, NULL, NULL
};

#if !MOJOSHADER_FORCE_ALLOCATOR
static char empty_allocation;

void *MOJOSHADERCALL MOJOSHADER_internal_malloc(int bytes, void *d)
{
    (void)d;
    if (!bytes) return &empty_allocation;
    return bytes < 0 ? NULL : malloc((size_t)bytes);
}

void MOJOSHADERCALL MOJOSHADER_internal_free(void *ptr, void *d)
{
    (void)d;
    if (ptr != &empty_allocation) free(ptr);
}
#endif

typedef struct {
    MOJOSHADER_malloc get;
    MOJOSHADER_free put;
    void *arg;
} Pool;

static char *duplicate(Pool p, const char *s)
{
    if (!s) return NULL;
    size_t bytes = strlen(s) + 1;
    char *copy = bytes <= INT_MAX ? (char *)p.get((int)bytes, p.arg) : NULL;
    if (copy) memcpy(copy, s, bytes);
    return copy;
}

static int render(char *dst, int cap, const char *fmt, va_list args)
{
    va_list local;
    va_copy(local, args);
    int n = vsnprintf(dst, cap, fmt, local);
    va_end(local);
#if defined(_WIN32) && !defined(MOJOSHADER_USE_SDL_STDLIB)
    if (n < 0) {
        va_copy(local, args);
        n = _vscprintf(fmt, local);
        va_end(local);
    }
#endif
    return n;
}

static char *format(Pool p, char *small, int cap, const char *fmt, va_list args, int *length)
{
    int n = render(small, cap, fmt, args);
    if (n < 0 || n == INT_MAX) return NULL;
    if (length) *length = n;
    if (length && n < cap) return small;
    char *s = (char *)p.get(n + 1, p.arg);
    if (s) {
        if (n < cap) memcpy(s, small, n + 1);
        else if (render(s, n + 1, fmt, args) != n) {
            p.put(s, p.arg);
            return NULL;
        }
    }
    return s;
}

typedef struct Issue {
    struct Issue *older;
    MOJOSHADER_error detail;
} Issue;

struct ErrorList {
    Pool pool;
    int size;
    Issue *latest;
};

ErrorList *errorlist_create(MOJOSHADER_malloc m, MOJOSHADER_free f, void *d)
{
    ErrorList *errors = (ErrorList *)m(sizeof *errors, d);
    const ErrorList initial = {{m, f, d}, 0, NULL};
    if (errors) *errors = initial;
    return errors;
}

int errorlist_count(ErrorList *list)
{
    return list->size;
}

int errorlist_add_va(ErrorList *list, const char *fname, const int errpos,
                     const char *fmt, va_list va)
{
    Pool p = list->pool;
    if ((size_t)list->size >= INT_MAX / sizeof(MOJOSHADER_error)) return 0;
    Issue *node = (Issue *)p.get(sizeof *node, p.arg);
    if (!node) return 0;
    char scratch[128], *file = duplicate(p, fname);
    if (!fname || file) {
        char *msg = format(p, scratch, sizeof scratch, fmt, va, NULL);
        if (msg) {
            const Issue entry = {list->latest, {msg, file, errpos}};
            *node = entry;
            list->latest = node;
            ++list->size;
            return 1;
        }
        p.put(file, p.arg);
    }
    p.put(node, p.arg);
    return 0;
}

int errorlist_add_fmt(ErrorList *list, const char *fname, const int errpos,
                      const char *fmt, ...)
{
    va_list args;
    va_start(args, fmt);
    int ok = errorlist_add_va(list, fname, errpos, fmt, args);
    va_end(args);
    return ok;
}

int errorlist_add(ErrorList *list, const char *fname, const int errpos, const char *str)
{
    return errorlist_add_fmt(list, fname, errpos, "%s", str);
}

static void pop_errors(ErrorList *list, MOJOSHADER_error *dest)
{
    Pool p = list->pool;
    while (list->size) {
        Issue *node = list->latest;
        list->latest = node->older;
        --list->size;
        if (dest) dest[list->size] = node->detail;
        else {
            p.put((void *)node->detail.error, p.arg);
            p.put((void *)node->detail.filename, p.arg);
        }
        p.put(node, p.arg);
    }
}

MOJOSHADER_error *errorlist_flatten(ErrorList *list)
{
    if (!list->size) return NULL;
    int bytes = (int)sizeof(MOJOSHADER_error) * list->size;
    MOJOSHADER_error *data = (MOJOSHADER_error *)list->pool.get(bytes, list->pool.arg);
    if (data) pop_errors(list, data);
    return data;
}

void errorlist_destroy(ErrorList *list)
{
    if (list) {
        pop_errors(list, NULL);
        list->pool.put(list, list->pool.arg);
    }
}

Buffer *buffer_create(size_t blksz, MOJOSHADER_malloc m, MOJOSHADER_free f, void *d)
{
    Buffer *b = (Buffer *)m(sizeof *b, d);
    const Buffer initial = {0, NULL, NULL, blksz, m, f, d};
    if (b) *b = initial;
    return b;
}

static size_t remaining(const Buffer *b)
{
    size_t cap = b->block_size;
    return b->tail && b->tail->bytes < cap ? cap - b->tail->bytes : 0;
}

char *buffer_reserve(Buffer *buffer, const size_t len)
{
    if (!len || len > (size_t)-1 - buffer->total_bytes) return NULL;
    BufferBlock *page = buffer->tail;
    if (len > remaining(buffer)) {
        size_t space = buffer->block_size;
        if (space < len) space = len;
        if (space > INT_MAX - sizeof *page) return NULL;
        page = (BufferBlock *)buffer->m((int)(space + sizeof *page), buffer->d);
        if (!page) return NULL;
        const BufferBlock initial = {(uint8 *)(page + 1), 0, NULL};
        *page = initial;
        BufferBlock **slot = buffer->tail ? &buffer->tail->next : &buffer->head;
        *slot = buffer->tail = page;
    }
    char *base = (char *)page->data + page->bytes;
    page->bytes += len;
    buffer->total_bytes += len;
    return base;
}

int buffer_append(Buffer *buffer, const void *data, size_t len)
{
    const uint8 *src = (const uint8 *)data;
    while (len) {
        size_t chunk = remaining(buffer);
        if (!chunk || len < chunk) chunk = len;
        char *dst = buffer_reserve(buffer, chunk);
        if (!dst) return 0;
        memcpy(dst, src, chunk);
        src += chunk;
        len -= chunk;
    }
    return 1;
}

int buffer_append_va(Buffer *buffer, const char *fmt, va_list va)
{
    Pool p = {buffer->m, buffer->f, buffer->d};
    char local[256];
    int n;
    char *s = format(p, local, sizeof local, fmt, va, &n);
    if (!s) return 0;
    int ok = buffer_append(buffer, s, n);
    if (s != local) p.put(s, p.arg);
    return ok;
}

int buffer_append_fmt(Buffer *buffer, const char *fmt, ...)
{
    va_list args;
    va_start(args, fmt);
    int ok = buffer_append_va(buffer, fmt, args);
    va_end(args);
    return ok;
}

size_t buffer_size(Buffer *buffer)
{
    return buffer->total_bytes;
}

void buffer_patch(Buffer *buffer, const size_t start, const void *data, const size_t len)
{
    if (start > buffer->total_bytes || len > buffer->total_bytes - start) return;
    size_t skip = start, pos = 0;
    const uint8 *bytes = (const uint8 *)data;
    for (BufferBlock *b = buffer->head; pos < len && b; b = b->next) {
        if (skip >= b->bytes) {
            skip -= b->bytes;
            continue;
        }
        size_t span = b->bytes - skip;
        if (span > len - pos) span = len - pos;
        memcpy(b->data + skip, bytes + pos, span);
        pos += span;
        skip = 0;
    }
}

static char *drain(Buffer *b, char *dest)
{
    while (b->head) {
        BufferBlock *part = b->head;
        if (dest) {
            memcpy(dest, part->data, part->bytes);
            dest += part->bytes;
        }
        b->head = part->next;
        b->f(part, b->d);
    }
    b->tail = NULL;
    b->total_bytes = 0;
    return dest;
}

void buffer_empty(Buffer *buffer)
{
    drain(buffer, NULL);
}

void buffer_destroy(Buffer *buffer)
{
    if (buffer) {
        drain(buffer, NULL);
        buffer->f(buffer, buffer->d);
    }
}

char *buffer_merge(Buffer **buffers, const size_t n, size_t *length)
{
    size_t first = 0, total = 0;
    *length = 0;
    while (first < n && !buffers[first]) ++first;
    if (first == n) return NULL;
    for (size_t i = first; i < n; ++i) {
        if (!buffers[i]) continue;
        size_t part = buffer_size(buffers[i]);
        if (part >= INT_MAX - total) return NULL;
        total += part;
    }
    Buffer *owner = buffers[first];
    char *out = (char *)owner->m((int)total + 1, owner->d);
    if (out) {
        char *end = out;
        for (size_t i = first; i < n; ++i)
            if (buffers[i]) end = drain(buffers[i], end);
        *length = total;
        *end = 0;
    }
    return out;
}

char *buffer_flatten(Buffer *buffer)
{
    size_t bytes;
    return buffer_merge(&buffer, 1, &bytes);
}

static unsigned long long whole(float x)
{
    return x < 18446744073709551616.0f ? (unsigned long long)x : ULLONG_MAX;
}

size_t MOJOSHADER_printFloat(char *text, size_t maxlen, float arg)
{
    if (!arg || isnan(arg) || isinf(arg)) {
        const char *value = !arg ? "0.0" : isnan(arg) ? "NaN" : "inf";
        if (maxlen >= 4) memcpy(text, value, 4);
        return 3;
    }

    // Fractional digits use the rounded single-precision remainder from each step.
    char repr[224];
    float rest = fabsf(arg);
    unsigned long long integer = whole(rest);
    size_t used = snprintf(repr, sizeof repr, "%s%llu.", arg < 0 ? "-" : "", integer);
    rest -= (float)integer;
    for (uint64 scale = 10; scale <= 1000000000; scale *= 10) {
        unsigned long long digit = whole(rest * (float)scale);
        if (digit < 10) repr[used++] = (char)('0' + digit);
        else used += snprintf(repr + used, sizeof repr - used, "%llu", digit);
        rest = fabsf((float)(rest - (double)digit / scale));
    }
    if (maxlen) {
        size_t amount = used < maxlen ? used : maxlen - 1;
        memcpy(text, repr, amount);
        text[amount] = 0;
    }
    return used;
}

enum { SLOT_COUNT = 256 };

typedef struct Pair {
    struct Pair *next;
    const void *name, *data;
} Pair;

struct HashTable {
    Pool pool;
    Pair **slots;
    HashTable_HashFn hash;
    HashTable_KeyMatchFn match;
    HashTable_NukeFn dispose;
    void *payload;
    int multi;
};

HashTable *hash_create(void *data, const HashTable_HashFn hashfn,
                       const HashTable_KeyMatchFn keymatchfn, const HashTable_NukeFn nukefn,
                       const int stackable, MOJOSHADER_malloc m, MOJOSHADER_free f, void *d)
{
    HashTable *h = (HashTable *)m(sizeof *h, d);
    if (!h) return NULL;
    size_t bytes = sizeof(Pair *) * SLOT_COUNT;
    Pair **slots = (Pair **)m((int)bytes, d);
    if (!slots) {
        f(h, d);
        return NULL;
    }
    memset(slots, 0, bytes);
    const HashTable initial = {{m, f, d}, slots, hashfn, keymatchfn, nukefn, data, stackable};
    *h = initial;
    return h;
}

static unsigned slot(const HashTable *h, const void *key)
{
    return h->hash(key, h->payload) % SLOT_COUNT;
}

static Pair **locate(const HashTable *h, Pair **link, const void *key)
{
    while (*link && !h->match(key, (*link)->name, h->payload))
        link = &(*link)->next;
    return link;
}

int hash_find(const HashTable *table, const void *key, const void **value)
{
    Pair **head = table->slots + slot(table, key);
    Pair **where = locate(table, head, key);
    Pair *hit = *where;
    if (!hit) return 0;
    if (value) *value = hit->data;
    if (!table->multi && where != head) {
        *where = hit->next;
        hit->next = *head;
        *head = hit;
    }
    return 1;
}

int hash_iter(const HashTable *table, const void *key, const void **value, void **iter)
{
    Pair *cursor = (Pair *)*iter;
    Pair **start = cursor ? &cursor->next : table->slots + slot(table, key);
    cursor = *locate(table, start, key);
    *value = cursor ? cursor->data : NULL;
    *iter = cursor;
    return cursor != NULL;
}

int hash_iter_keys(const HashTable *table, const void **key, void **iter)
{
    Pair *prev = (Pair *)*iter;
    Pair *cursor = prev ? prev->next : NULL;
    if (!cursor) {
        unsigned i = prev ? slot(table, prev->name) + 1 : 0;
        while (i < SLOT_COUNT && !cursor) cursor = table->slots[i++];
    }
    *iter = cursor;
    *key = cursor ? cursor->name : NULL;
    return cursor != NULL;
}

int hash_insert(HashTable *table, const void *key, const void *value)
{
    Pair **head = table->slots + slot(table, key);
    if (!table->multi && hash_find(table, key, NULL)) return 0;
    Pair *node = (Pair *)table->pool.get(sizeof *node, table->pool.arg);
    if (!node) return -1;
    const Pair entry = {*head, key, value};
    *node = entry;
    *head = node;
    return 1;
}

static int unlink_pair(HashTable *h, Pair **where, const void *ctx)
{
    Pair *it = *where;
    if (!it) return 0;
    *where = it->next;
    if (h->dispose) h->dispose(ctx, it->name, it->data, h->payload);
    h->pool.put(it, h->pool.arg);
    return 1;
}

int hash_remove(HashTable *table, const void *key, const void *ctx)
{
    Pair **head = table->slots + slot(table, key);
    return unlink_pair(table, locate(table, head, key), ctx);
}

void hash_destroy(HashTable *table, const void *ctx)
{
    if (!table) return;
    for (unsigned i = 0; i < SLOT_COUNT; ++i) {
        Pair **head = &table->slots[i];
        while (*head) unlink_pair(table, head, ctx);
    }
    Pool p = table->pool;
    p.put(table->slots, p.arg);
    p.put(table, p.arg);
}

static uint32 digest(const char *s, size_t len)
{
    uint32 h = 5381u;
    for (size_t i = 0; i < len; ++i) h = h * 33u ^ (uint32)s[i];
    return h;
}

uint32 hash_hash_string(const void *sym, void *unused)
{
    (void)unused;
    const char *s = (const char *)sym;
    return digest(s, strlen(s));
}

int hash_keymatch_string(const void *a, const void *b, void *unused)
{
    (void)unused;
    return !strcmp((const char *)a, (const char *)b);
}

static void drop_strings(const void *ctx, const void *a, const void *b, void *arg)
{
    (void)ctx;
    Pool *p = (Pool *)arg;
    p->put((void *)a, p->arg);
    p->put((void *)b, p->arg);
}

StringMap *stringmap_create(const int copy, MOJOSHADER_malloc m, MOJOSHADER_free f, void *d)
{
    StringMap *map = hash_create(NULL, hash_hash_string, hash_keymatch_string,
                                 copy ? drop_strings : NULL, 0, m, f, d);
    if (map) map->payload = &map->pool;
    return map;
}

int stringmap_insert(StringMap *smap, const char *key, const char *value)
{
    assert(key);
    if (!smap->dispose) return hash_insert(smap, key, value);
    char *name = duplicate(smap->pool, key), *val = duplicate(smap->pool, value);
    int status = name && (!value || val) ? hash_insert(smap, name, val) : -1;
    if (status <= 0) drop_strings(NULL, name, val, &smap->pool);
    return status;
}

int stringmap_find(const StringMap *smap, const char *key, const char **value)
{
    const void *result = NULL;
    int found = hash_find(smap, key, &result);
    *value = (const char *)result;
    return found;
}

int stringmap_remove(StringMap *smap, const char *key)
{
    return hash_remove(smap, key, NULL);
}

void stringmap_destroy(StringMap *smap)
{
    hash_destroy(smap, NULL);
}

typedef struct Word {
    struct Word *next;
    unsigned length;
} Word;

struct StringCache {
    Pool pool;
    Word *words[SLOT_COUNT];
};

StringCache *stringcache_create(MOJOSHADER_malloc m, MOJOSHADER_free f, void *d)
{
    StringCache *c = (StringCache *)m(sizeof *c, d);
    if (c) {
        const Pool pool = {m, f, d};
        c->pool = pool;
        memset(c->words, 0, sizeof c->words);
    }
    return c;
}

void stringcache_destroy(StringCache *cache)
{
    if (!cache) return;
    Pool p = cache->pool;
    for (unsigned i = 0; i < SLOT_COUNT; ++i) {
        Word *current = cache->words[i];
        while (current) {
            Word *old = current;
            current = current->next;
            p.put(old, p.arg);
        }
    }
    p.put(cache, p.arg);
}

static const char *intern(StringCache *c, const char *s, size_t length, int insert)
{
    if (length >= INT_MAX - sizeof(Word)) return NULL;
    Word **head = c->words + digest(s, length) % SLOT_COUNT;
    Word **link = head;
    Word *w;
    while ((w = *link)) {
        const char *word = (const char *)(w + 1);
        if (w->length >= length && !word[length] && !strncmp(word, s, length)) {
            *link = w->next;
            break;
        }
        link = &w->next;
    }
    if (!w) {
        if (!insert) return NULL;
        w = (Word *)c->pool.get((int)(sizeof *w + length + 1), c->pool.arg);
        if (!w) return NULL;
        w->length = (unsigned)length;
        char *dest = (char *)(w + 1);
        memcpy(dest, s, length);
        dest[length] = 0;
    }
    w->next = *head;
    *head = w;
    return (char *)(w + 1);
}

const char *stringcache_len(StringCache *cache, const char *str, const unsigned int len)
{
    return intern(cache, str, len, 1);
}

const char *stringcache(StringCache *cache, const char *str)
{
    return intern(cache, str, strlen(str), 1);
}

int stringcache_iscached(StringCache *cache, const char *str)
{
    return intern(cache, str, strlen(str), 0) != NULL;
}

const char *stringcache_fmt(StringCache *cache, const char *fmt, ...)
{
    va_list args;
    char local[128];
    int n;
    va_start(args, fmt);
    char *s = format(cache->pool, local, sizeof local, fmt, args, &n);
    va_end(args);
    if (!s) return NULL;
    // Long formatted cache keys historically count the terminator in their length.
    if (n >= (int)sizeof local) s[n - 1] = 0;
    const char *key = intern(cache, s, n, 1);
    if (s != local) cache->pool.put(s, cache->pool.arg);
    return key;
}

#if SUPPORT_PROFILE_SPIRV
#include <spirv/spirv.h>

static const SpirvPatchTable *patches(const MOJOSHADER_parseData *program)
{
    const char *end = program->output + program->output_len;
    return (const SpirvPatchTable *)(end - sizeof(SpirvPatchTable));
}

void MOJOSHADER_spirv_link_attributes(const MOJOSHADER_parseData *vertex,
                                      const MOJOSHADER_parseData *pixel, int is_glspirv)
{
    const SpirvPatchTable *v = patches(vertex), *p = patches(pixel);
    uint32 *vert = (uint32 *)vertex->output, *frag = (uint32 *)pixel->output;
    uint32 location = 0;

    for (int pass = is_glspirv ? 0 : 1; pass < 3; ++pass) {
        const MOJOSHADER_parseData *shader = pass == 2 ? vertex : pixel;
        const MOJOSHADER_attribute *attrs = pass == 1 ? shader->attributes : shader->outputs;
        int count = pass == 1 ? shader->attribute_count : shader->output_count;
        for (int i = 0; i < count; ++i) {
            MOJOSHADER_usage kind = attrs[i].usage;
            int k = attrs[i].index;
            int color = kind == MOJOSHADER_USAGE_COLOR;
            if (pass == 0 && !color) {
                assert(kind == MOJOSHADER_USAGE_DEPTH);
                continue;
            }
            if (pass == 1 && (kind == MOJOSHADER_USAGE_UNKNOWN ||
                              kind == MOJOSHADER_USAGE_DEPTH)) continue;
            assert(kind != MOJOSHADER_USAGE_UNKNOWN);
            uint32 host = v->attrib_offsets[kind][k], input = p->attrib_offsets[kind][k];
            if (!pass) {
                assert(p->output_offsets[k]);
                frag[p->output_offsets[k]] = location;
            } else if (is_glspirv && color && p->output_offsets[k]) continue;
            if (pass == 2) {
                if (input || (!k && (kind == MOJOSHADER_USAGE_POSITION ||
                                    kind == MOJOSHADER_USAGE_POINTSIZE))) continue;
            }
            if (input || pass == 1) frag[input] = location;
            if (host || pass == 2) vert[host] = location;
            ++location;
        }
    }

    uint32 coord = p->attrib_offsets[MOJOSHADER_USAGE_TEXCOORD][0];
    if (coord) {
        int point = v->attrib_offsets[MOJOSHADER_USAGE_POINTSIZE][0] != 0;
        frag[1 + p->pointcoord_var_offset] = point ? p->tid_pvec2i : p->tid_pvec4i;
        frag[1 + p->pointcoord_load_offset] = point ? p->tid_vec2 : p->tid_vec4;
        frag[coord - 1] = point ? SpvDecorationBuiltIn : SpvDecorationLocation;
        if (point) frag[coord] = SpvBuiltInPointCoord;
    }
}
#endif
