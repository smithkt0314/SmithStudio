#include "hca/hca_codec.hpp"
#include "hca/hca_key_recovery.hpp"
#include "usm/usm_container.hpp"
#include <stop_token>
#include <exception>
#include <cstring>
#include <memory>
#define API extern "C" __declspec(dllexport)
struct recovery_job { std::stop_source stop; };
struct recovery_candidate { uint64_t key; float score; uint32_t sources, evidence, unknown_bits, equivalents; };
API recovery_job* as_cri_job_create() { try { return new recovery_job; } catch (...) { return nullptr; } }
API void as_cri_job_cancel(recovery_job* job) { if (job) job->stop.request_stop(); }
API void as_cri_job_free(recovery_job* job) { delete job; }
API int as_cri_usm_recover(const char* path, recovery_candidate* output, int capacity, char* error, int error_size) {
    try {
        if (!path || !output || capacity < 1) return -1;
        cricodecs::usm::UsmReader source;
        auto loaded = source.load(std::filesystem::u8path(path));
        if (!loaded) { strncpy_s(error, error_size, loaded.error().c_str(), _TRUNCATE); return -1; }
        auto result = cricodecs::usm::recover_key(source);
        if (!result) { strncpy_s(error, error_size, result.error().c_str(), _TRUNCATE); return -1; }
        int used = 0;
        for (const auto& candidate : result->candidates) {
            if (used == capacity) break;
            output[used++] = { candidate.key, candidate.score, (uint32_t)candidate.source_count,
                (uint32_t)candidate.evidence_count, 8, 1 };
        }
        return used;
    } catch (const std::exception& e) { strncpy_s(error, error_size, e.what(), _TRUNCATE); return -1; }
    catch (...) { strncpy_s(error, error_size, "CRI USM recovery failed", _TRUNCATE); return -1; }
}
API int as_cri_hca_recover(recovery_job* job, const char** paths, const uint16_t* subkeys, int count,
    recovery_candidate* output, int capacity, char* error, int error_size) {
    try {
        if (!job || count < 1 || count > 8 || capacity < 1) return -1;
        std::vector<cricodecs::hca::Hca> files;
        files.reserve(count);
        for (int i = 0; i < count; i++) {
            if (job->stop.stop_requested()) return -2;
            auto file = cricodecs::hca::Hca::load(std::filesystem::u8path(paths[i]));
            if (!file) { strncpy_s(error, error_size, file.error().c_str(), _TRUNCATE); return -1; }
            files.emplace_back(std::move(*file));
        }
        std::vector<cricodecs::hca::RecoverySource> sources;
        for (int i = 0; i < count; i++) sources.push_back({ &files[i], subkeys[i], (size_t)i });
        cricodecs::hca::KeyRecoveryOptions options;
        options.worker_count = 2; options.stop_token = job->stop.get_token();
        options.mode = cricodecs::KeyRecoveryMode::SharedBaseKey;
        auto result = cricodecs::hca::recover_key(sources, options);
        if (job->stop.stop_requested()) return -2;
        if (!result) { strncpy_s(error, error_size, result.error().c_str(), _TRUNCATE); return -1; }
        int used = 0;
        for (const auto& candidate : result->candidates) {
            if (used == capacity) break;
            output[used++] = { candidate.key, candidate.score, (uint32_t)candidate.source_count,
                (uint32_t)candidate.evidence_count, candidate.unknown_high_bits, candidate.equivalent_count };
        }
        return used;
    } catch (const std::exception& e) { strncpy_s(error, error_size, e.what(), _TRUNCATE); return -1; }
    catch (...) { strncpy_s(error, error_size, "CRI HCA recovery failed", _TRUNCATE); return -1; }
}
