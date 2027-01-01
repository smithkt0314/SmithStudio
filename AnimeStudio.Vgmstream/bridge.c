/* Small stable ABI around the public API of the user's vgmstream checkout. */
#include "libvgmstream.h"
#include <stdint.h>
#include <string.h>
#include <stdlib.h>
#include "base/api_internal.h"
#include "coding/coding.h"
#include "coding/libs/clhca.h"
extern __declspec(thread) uint64_t as_hca_loaded_key;
extern __declspec(thread) uint16_t as_hca_loaded_subkey;
extern int as_hca_score(void*, uint64_t, uint16_t);

#define API __declspec(dllexport)
typedef struct {
    int64_t samples, loop_start, loop_end;
    int32_t channels, sample_rate, subsong_count, subsong_index, has_loop;
} as_vgm_info;

static void* as_vgm_create(libstreamfile_t* sf, int subsong, as_vgm_info* info) {
    if (!sf) return NULL;
    libvgmstream_config_t config = {0};
    config.disable_config_override = true;
    config.ignore_loop = true;
    config.force_sfmt = LIBVGMSTREAM_SFMT_PCM16;
    libvgmstream_t* lib = libvgmstream_create(sf, subsong, &config);
    libstreamfile_close(sf);
    if (!lib) return NULL;
    const libvgmstream_format_t* f = lib->format;
    if (f->sample_format != LIBVGMSTREAM_SFMT_PCM16 || f->sample_size != 2) {
        libvgmstream_free(lib);
        return NULL;
    }
    info->samples = f->play_samples;
    info->loop_start = f->loop_start;
    info->loop_end = f->loop_end;
    info->channels = f->channels;
    info->sample_rate = f->sample_rate;
    info->subsong_count = f->subsong_count;
    info->subsong_index = f->subsong_index;
    info->has_loop = f->loop_end > f->loop_start;
    return lib;
}
API void* as_vgm_open(const char* filename, int subsong, as_vgm_info* info) {
    return as_vgm_create(libstreamfile_open_from_stdio(filename), subsong, info);
}
typedef struct {
    libstreamfile_t api;
    libstreamfile_t* inner;
    int64_t start, length;
    char* real_name;
    char* virtual_name;
} as_slice;
static libstreamfile_t* as_slice_open(const char* path, int64_t start, int64_t length);
static int as_slice_read(void* user, uint8_t* dst, int64_t offset, int length) {
    as_slice* s = user;
    if (offset < 0 || offset >= s->length || length <= 0) return 0;
    if (length > s->length - offset) length = (int)(s->length - offset);
    return s->inner->read(s->inner->user_data, dst, s->start + offset, length);
}
static int64_t as_slice_size(void* user) { return ((as_slice*)user)->length; }
static const char* as_slice_name(void* user) { return ((as_slice*)user)->virtual_name; }
static libstreamfile_t* as_slice_reopen(void* user, const char* name) {
    as_slice* s = user;
    return strcmp(name, s->virtual_name) == 0 ? as_slice_open(s->real_name, s->start, s->length) : NULL;
}
static void as_slice_close(libstreamfile_t* sf) {
    as_slice* s = sf->user_data;
    libstreamfile_close(s->inner); free(s->real_name); free(s->virtual_name); free(s);
}
static libstreamfile_t* as_slice_open(const char* path, int64_t start, int64_t length) {
    libstreamfile_t* inner = libstreamfile_open_from_stdio(path);
    if (!inner) return NULL;
    int64_t size = inner->get_size(inner->user_data);
    if (start < 0 || length <= 0 || start > size || length > size - start) { libstreamfile_close(inner); return NULL; }
    as_slice* s = calloc(1, sizeof(*s));
    if (!s) { libstreamfile_close(inner); return NULL; }
    s->inner = inner; s->start = start; s->length = length;
    s->real_name = _strdup(path); s->virtual_name = malloc(strlen(path) + 5);
    if (!s->real_name || !s->virtual_name) { s->api.user_data = s; as_slice_close(&s->api); return NULL; }
    strcpy(s->virtual_name, path); strcat(s->virtual_name, ".wem");
    s->api.user_data = s; s->api.read = as_slice_read; s->api.get_size = as_slice_size;
    s->api.get_name = as_slice_name; s->api.open = as_slice_reopen; s->api.close = as_slice_close;
    return &s->api;
}
API void* as_vgm_open_slice(const char* filename, int64_t offset, int64_t length, as_vgm_info* info) {
    return as_vgm_create(as_slice_open(filename, offset, length), 0, info);
}
API void as_vgm_close(void* handle) { if (handle) libvgmstream_free(handle); }
API int as_vgm_read(void* handle, void* pcm, int frames) {
    libvgmstream_t* lib = handle;
    if (!lib || !pcm || frames <= 0) return -1;
    if (lib->decoder->done) return 0;
    if (libvgmstream_fill(lib, pcm, frames) < 0) return -1;
    return lib->decoder->buf_samples;
}
API void as_vgm_seek(void* handle, int64_t frame) {
    /* The current API seek leaves its decode-EOR latch set after the final block.
       Reset through the public API before seeking, including replay after EOF. */
    libvgmstream_reset(handle);
    if (frame > 0) libvgmstream_seek(handle, frame);
}
API int as_vgm_describe(void* handle, char* text, int length) { return libvgmstream_format_describe(handle, text, length); }
API void as_vgm_name(void* handle, char* text, int length) {
    if (!handle || !text || length <= 0) return;
    strncpy_s(text, length, ((libvgmstream_t*)handle)->format->stream_name, _TRUNCATE);
}
API const char** as_vgm_extensions(int* count) { return libvgmstream_get_extensions(count); }
API void as_vgm_set_log(void (*callback)(int, const char*)) { libvgmstream_set_log(LIBVGMSTREAM_LOG_LEVEL_ALL, callback); }

typedef struct { uint64_t key; uint32_t subkey; int encrypted, tracks, index; } as_hca_info;
static VGMSTREAM* as_hca_stream(libvgmstream_t* lib) {
    if (!lib) return NULL;
    VGMSTREAM* v = ((libvgmstream_priv_t*)lib->priv)->vgmstream;
    return v && v->coding_type == coding_CRI_HCA ? v : NULL;
}
API void* as_hca_open(const char* path, int index, as_hca_info* info) {
    as_hca_loaded_key = 0; as_hca_loaded_subkey = 0;
    as_vgm_info audio = {0};
    libvgmstream_t* lib = as_vgm_open(path, index, &audio);
    VGMSTREAM* v = as_hca_stream(lib);
    if (!v) { as_vgm_close(lib); return NULL; }
    info->key = as_hca_loaded_key; info->subkey = as_hca_loaded_subkey;
    info->encrypted = hca_get_info(v->codec_data)->encryptionEnabled;
    info->tracks = audio.subsong_count > 0 ? audio.subsong_count : 1;
    info->index = audio.subsong_index > 0 ? audio.subsong_index : 1;
    return lib;
}
API int as_hca_test(void* handle, uint64_t key, uint32_t subkey) {
    VGMSTREAM* v = as_hca_stream(handle);
    return v ? as_hca_score(v->codec_data, key, (uint16_t)subkey) : -1;
}
API int as_hca_bytes(void* handle, int64_t offset, uint8_t* buffer, int length) {
    VGMSTREAM* v = as_hca_stream(handle);
    if (!v || offset < 0 || length <= 0) return 0;
    return (int)read_streamfile(buffer, offset, length, hca_get_streamfile(v->codec_data));
}
API int as_hca_apply(void* handle, uint64_t key, uint32_t subkey) {
    VGMSTREAM* v = as_hca_stream(handle);
    if (!v) return 0;
    /* The base key is supplied; retain the AWB subkey captured for this open. */
    hca_set_encryption_key(v->codec_data, key, (uint16_t)subkey);
    libvgmstream_reset(handle);
    return 1;
}
API void* as_vgm_open_key(const char* path, int index, uint64_t key, as_vgm_info* info) {
    void* handle = as_vgm_open(path, index, info);
    if (handle && !as_hca_apply(handle, key, as_hca_loaded_subkey)) { as_vgm_close(handle); return NULL; }
    return handle;
}
