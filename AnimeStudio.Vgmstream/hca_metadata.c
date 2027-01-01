/* Compile the unmodified upstream parser with a local final-key observer.
   Thread-local state belongs to the one synchronous open, never global playback. */
#include "coding/coding.h"
__declspec(thread) uint64_t as_hca_loaded_key;
__declspec(thread) uint16_t as_hca_loaded_subkey;
static void as_hca_capture_key(hca_codec_data* data, uint64_t key, uint64_t subkey) {
    as_hca_loaded_key = key; as_hca_loaded_subkey = (uint16_t)subkey;
    hca_set_encryption_key(data, key, subkey);
}
#define hca_set_encryption_key as_hca_capture_key
#include "meta/hca.c"

