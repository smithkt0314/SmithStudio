cmake_minimum_required(VERSION 3.20)
project(AnimeStudioCriCodecs CXX)
set(CRICODECS_SOURCE "" CACHE PATH "Local CriCodecs checkout")
set(CMAKE_CXX_STANDARD 23)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(root "${CRICODECS_SOURCE}/CriCodecs/src")
add_library(AnimeStudio.CriCodecs SHARED bridge.cpp
    "${root}/hca/hca_key_recovery.cpp" "${root}/hca/hca_reader.cpp"
    "${root}/hca/hca_crypto.cpp" "${root}/hca/hca_packing.cpp"
    "${root}/usm/usm_reader.cpp" "${root}/usm/usm_crypto.cpp"
    "${root}/usm/usm_key_recovery.cpp" "${root}/usm/usm_adx_key_recovery.cpp"
    "${root}/utf/utf_reader.cpp" "${root}/utf/utf_table.cpp" "${root}/utf/utf_builder.cpp" "${root}/utilities/text_encoding.cpp"
    "${root}/adx/adx_decoder.cpp" "${root}/adx/adx_encoder.cpp" "${root}/ahx/ahx_decoder.cpp"
    "${root}/ahx/ahx_encoder.cpp" "${root}/wav/wav_container.cpp"
    "${root}/video/h264.cpp" "${root}/video/mpeg.cpp" "${root}/video/ivf.cpp"
    "${root}/utilities/io_reader_platform.cpp" "${root}/utilities/io_writer_platform.cpp")
target_include_directories(AnimeStudio.CriCodecs PRIVATE "${root}")
target_compile_options(AnimeStudio.CriCodecs PRIVATE /utf-8 /EHsc /W2 /MP /constexpr:steps10000000)
target_compile_definitions(AnimeStudio.CriCodecs PRIVATE NOMINMAX WIN32_LEAN_AND_MEAN)
