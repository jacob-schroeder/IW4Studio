#include "mojoshader.h"
#include <stdlib.h>
#include <stdint.h>
#include <stdio.h>
#include <string.h>

#ifdef _WIN32
#define PUBLIC_API __declspec(dllexport)
#else
#define PUBLIC_API __attribute__((visibility("default")))
#endif

static char *duplicate(const char *src, size_t n)
{
    char *s = n == SIZE_MAX ? NULL : (char *)malloc(n + 1);
    if (s) {
        memcpy(s, src, n);
        s[n] = 0;
    }
    return s;
}

static char *diagnostics(const MOJOSHADER_error *errors, int count)
{
    if (count <= 0 || !errors) return NULL;
    size_t total = (size_t)count;
    for (int i = 0; i < count; ++i) {
        size_t n = strlen(errors[i].error);
        if (n > SIZE_MAX - total) return NULL;
        total += n;
    }
    char *text = (char *)malloc(total);
    if (text) {
        char *next = text;
        for (int i = 0; i < count; ++i) {
            if (i) *next++ = '\n';
            size_t n = strlen(errors[i].error);
            memcpy(next, errors[i].error, n);
            next += n;
        }
        *next = 0;
    }
    return text;
}

static const char *binding(const MOJOSHADER_attribute *input)
{
    static const char *const uv[] = {
        "vertex.texcoord[0]", "vertex.texcoord[1]", "vertex.texcoord[2]", "vertex.texcoord[3]",
        "vertex.texcoord[4]", "vertex.texcoord[5]", "vertex.texcoord[6]", "vertex.texcoord[7]"
    };
    unsigned i = (unsigned)input->index;
    if (!input->name || !*input->name) return NULL;
    if (input->usage == MOJOSHADER_USAGE_TEXCOORD && i < 8) return uv[i];
    if (input->usage == MOJOSHADER_USAGE_COLOR && i == 1) return "vertex.color.secondary";
    if (i) return NULL;
    switch (input->usage) {
        case MOJOSHADER_USAGE_COLOR:       return "vertex.color.primary";
        case MOJOSHADER_USAGE_NORMAL:      return "vertex.normal";
        case MOJOSHADER_USAGE_BLENDWEIGHT: return "vertex.weight";
        case MOJOSHADER_USAGE_POSITION:    return "vertex.position";
        case MOJOSHADER_USAGE_FOG:         return "vertex.fogcoord";
        default:                           return NULL;
    }
}

typedef struct {
    const char *start, *limit, *value;
} Change;

static int locate(const char *src, const char *name, Change *change)
{
    char key[96];
    int len = snprintf(key, sizeof key, "ATTRIB %s = vertex.attrib[", name);
    if ((unsigned)len >= sizeof key) return 0;
    const char *line = strstr(src, key);
    if (!line || (line > src && line[-1] != '\n')) return 0;

    const char *number = line + len;
    size_t digits = strspn(number, "0123456789");
    if (!digits || strstr(number, key)) return 0;
    const char *close = number + digits;
    if (close[0] != ']' || close[1] != ';') return 0;
    if (close[2] && close[2] != '\n' && strncmp(close + 2, "\r\n", 2)) return 0;
    change->start = number - (sizeof "vertex.attrib[" - 1);
    change->limit = close + 1;
    return 1;
}

static char *restore_inputs(const MOJOSHADER_parseData *data, char **error)
{
    size_t n = (size_t)data->attribute_count, length = (size_t)data->output_len;
    if (n > (SIZE_MAX - 1 - length) / 64) return NULL;
    size_t capacity = length + 1 + 64 * n;
    Change *edits = n ? (Change *)calloc(n, sizeof(Change)) : NULL;
    if (n && !edits) return NULL;

    char message[96] = "Cannot preserve vertex input semantics in translated assembly.";
    const char *source = data->output;
    char *result = NULL;
    for (size_t i = 0; i < n; ++i) {
        const MOJOSHADER_attribute *in = data->attributes + i;
        Change edit;
        edit.value = binding(in);
        if (!edit.value) {
            snprintf(message, sizeof message, "Unsupported vertex input semantic %d[%d].",
                     (int)in->usage, in->index);
            goto invalid;
        }
        if (!locate(source, in->name, &edit)) goto invalid;

        // Metadata order determines diagnostics, declaration order determines output.
        size_t pos = i;
        while (pos && edits[pos - 1].start > edit.start) {
            edits[pos] = edits[pos - 1];
            --pos;
        }
        if (pos && edits[pos - 1].limit > edit.start) goto invalid;
        if (pos < i && edits[pos + 1].start < edit.limit) goto invalid;
        edits[pos] = edit;
    }

    result = (char *)malloc(capacity);
    if (result) {
        const char *cursor = source;
        char *dest = result;
        for (size_t i = 0; i < n; ++i) {
            size_t keep = (size_t)(edits[i].start - cursor);
            size_t added = strlen(edits[i].value);
            if (added > 64 || edits[i].limit > source + length) goto invalid;
            memcpy(dest, cursor, keep);
            memcpy(dest + keep, edits[i].value, added);
            dest += keep + added;
            cursor = edits[i].limit;
        }
        size_t tail = (size_t)(source + length - cursor);
        memcpy(dest, cursor, tail);
        dest[tail] = 0;
        if (strstr(result, "vertex.attrib")) goto invalid;
    }
    free(edits);
    return result;

invalid:
    free(edits);
    free(result);
    *error = duplicate(message, strlen(message));
    return NULL;
}

#ifdef __cplusplus
extern "C" {
#endif

PUBLIC_API int iw4_translate_d3d9(const char *profile, const unsigned char *bytes,
                                   unsigned int length, char **output, char **error)
{
    if (output) *output = NULL;
    if (error) *error = NULL;
    if (!error || !output || error == output) return 1;

    const MOJOSHADER_parseData *data = MOJOSHADER_parse(
        profile, NULL, bytes, length, NULL, 0, NULL, 0, NULL, NULL, NULL);
    if (data->error_count || !data->output)
        *error = diagnostics(data->errors, data->error_count);
    else if (data->output_len >= 0)
        *output = data->shader_type == MOJOSHADER_TYPE_VERTEX
            ? restore_inputs(data, error)
            : duplicate(data->output, (size_t)data->output_len);
    MOJOSHADER_freeParseData(data);
    return *output ? 0 : 1;
}

PUBLIC_API void iw4_shader_free(void *buffer)
{
    free(buffer);
}

#ifdef __cplusplus
}
#endif
