/* Expose the exact upstream tester without changing its implementation. */
#include "coding/hca_decoder.c"
int as_hca_score(void* data, uint64_t key, uint16_t subkey) {
    hca_keytest_t test = {0}; test.key = key; test.subkey = subkey;
    return test_hca_score(data, &test);
}
