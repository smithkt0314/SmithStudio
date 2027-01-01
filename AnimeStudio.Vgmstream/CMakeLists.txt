cmake_minimum_required(VERSION 3.20)
project(AnimeStudioVgmstream C)
set(CMAKE_C_STANDARD 11)
set(CMAKE_C_STANDARD_REQUIRED ON)
set(VGMSTREAM_SOURCE "" CACHE PATH "Path to a local vgmstream checkout")
if(NOT EXISTS "${VGMSTREAM_SOURCE}/src/libvgmstream.h")
    message(FATAL_ERROR "Set VGMSTREAM_SOURCE to the vgmstream checkout")
endif()
file(GLOB VGM_SOURCES CONFIGURE_DEPENDS
    "${VGMSTREAM_SOURCE}/src/*.c" "${VGMSTREAM_SOURCE}/src/base/*.c"
    "${VGMSTREAM_SOURCE}/src/coding/*.c" "${VGMSTREAM_SOURCE}/src/coding/libs/*.c"
    "${VGMSTREAM_SOURCE}/src/layout/*.c" "${VGMSTREAM_SOURCE}/src/meta/*.c"
    "${VGMSTREAM_SOURCE}/src/util/*.c")
list(REMOVE_ITEM VGM_SOURCES "${VGMSTREAM_SOURCE}/src/meta/hca.c" "${VGMSTREAM_SOURCE}/src/coding/hca_decoder.c")
add_library(AnimeStudio.Vgmstream SHARED bridge.c hca_metadata.c hca_score.c ${VGM_SOURCES})
target_include_directories(AnimeStudio.Vgmstream PRIVATE
    "${VGMSTREAM_SOURCE}" "${VGMSTREAM_SOURCE}/src" "${VGMSTREAM_SOURCE}/ext_includes"
    "${VGMSTREAM_SOURCE}/ext_includes/ffmpeg")
target_compile_definitions(AnimeStudio.Vgmstream PRIVATE _CRT_SECURE_NO_WARNINGS VGM_STDIO_UNICODE
    VGM_USE_VORBIS VGM_USE_MPEG VGM_USE_FFMPEG VGM_USE_G7221 VGM_USE_G719
    VGM_USE_ATRAC9 VGM_USE_CELT VGM_USE_SPEEX)
foreach(codec libvorbis libmpg123-0 avcodec avformat avutil swresample libcelt-0061 libcelt-0110 libspeex-1)
    target_link_libraries(AnimeStudio.Vgmstream PRIVATE "${CMAKE_BINARY_DIR}/imports/${codec}.lib")
endforeach()
if(MSVC)
    target_compile_options(AnimeStudio.Vgmstream PRIVATE /W2 /MP /utf-8 /wd4996 /wd4018)
endif()
