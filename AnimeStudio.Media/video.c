/* Bounded, synchronous video decoder. The managed owner schedules frames. */
#include <libavformat/avformat.h>
#include <libavcodec/avcodec.h>
#include <libswscale/swscale.h>
#include <libavutil/imgutils.h>
#include <libavutil/log.h>
#include <stdlib.h>
#include <math.h>
#include <string.h>
#define API __declspec(dllexport)
typedef void (*as_log_callback)(int level, const char* text);
static as_log_callback log_sink;
static void as_video_log(void* context, int level, const char* format, va_list arguments) {
    if (!log_sink || level > AV_LOG_WARNING) return;
    char text[2048]; int prefix = 1;
    av_log_format_line2(context, level, format, arguments, text, sizeof(text), &prefix);
    log_sink(level, text);
}
API void as_video_set_log(as_log_callback callback) { log_sink = callback; av_log_set_callback(as_video_log); }
typedef struct {
    AVFormatContext* format;
    AVCodecContext* codec;
    AVPacket* packet;
    AVFrame* frame;
    struct SwsContext* scaler;
    unsigned char* bgra[4];
    int bgra_lines[4];
    int stream, draining, width, height;
    uint64_t rejected_data;
    double fps, duration, start, next_time, seek_target;
} video_decoder;
typedef struct { int width, height; double fps, duration; } video_info;
static int failure(int code, char* error, int length) { av_strerror(code, error, length); return code; }
API void as_video_close(video_decoder* d) {
    if (!d) return;
    sws_freeContext(d->scaler); av_freep(&d->bgra[0]); av_frame_free(&d->frame); av_packet_free(&d->packet);
    avcodec_free_context(&d->codec); avformat_close_input(&d->format); free(d);
}
API video_decoder* as_video_open(const char* path, video_info* info, char* error, int length) {
    video_decoder* d = calloc(1, sizeof(*d));
    if (!d) { failure(AVERROR(ENOMEM), error, length); return NULL; }
    int r = avformat_open_input(&d->format, path, NULL, NULL);
    if (r < 0) goto fail;
    r = avformat_find_stream_info(d->format, NULL); if (r < 0) goto fail;
    const AVCodec* codec = NULL;
    r = av_find_best_stream(d->format, AVMEDIA_TYPE_VIDEO, -1, -1, &codec, 0); if (r < 0) goto fail;
    d->stream = r;
    AVStream* s = d->format->streams[r];
    d->codec = avcodec_alloc_context3(codec); if (!d->codec) { r = AVERROR(ENOMEM); goto fail; }
    r = avcodec_parameters_to_context(d->codec, s->codecpar); if (r < 0) goto fail;
    d->codec->thread_count = 2; /* Bounded reference/decode buffers, even on large CPUs. */
    /* CRI H.264 can carry nonfatal access-unit metadata rejected by EXPLODE.
     * Let FFmpeg handle it normally; reject corrupt decoded frames below. */
    d->codec->err_recognition = AV_EF_CAREFUL;
    r = avcodec_open2(d->codec, codec, NULL); if (r < 0) goto fail;
    d->width = d->codec->width; d->height = d->codec->height;
    if (d->width <= 0 || d->height <= 0 || (int64_t)d->width * d->height > 33554432) { r = AVERROR(EINVAL); goto fail; }
    /* swscale's SIMD writers require aligned/padded image storage. A pinned
     * managed byte[] has neither guaranteed alignment nor trailing padding;
     * writing into it directly can corrupt the managed heap on later GC. */
    r = av_image_alloc(d->bgra, d->bgra_lines, d->width, d->height, AV_PIX_FMT_BGRA, 64);
    if (r < 0) goto fail;
    AVRational rate = av_guess_frame_rate(d->format, s, NULL);
    d->fps = rate.num && rate.den ? av_q2d(rate) : 30.0;
    d->start = s->start_time == AV_NOPTS_VALUE ? 0 : s->start_time * av_q2d(s->time_base);
    d->duration = s->duration != AV_NOPTS_VALUE ? s->duration * av_q2d(s->time_base) :
        d->format->duration != AV_NOPTS_VALUE ? (double)d->format->duration / AV_TIME_BASE :
        s->nb_frames > 0 ? s->nb_frames / d->fps : 0;
    d->packet = av_packet_alloc(); d->frame = av_frame_alloc();
    if (!d->packet || !d->frame) { r = AVERROR(ENOMEM); goto fail; }
    info->width = d->width; info->height = d->height; info->fps = d->fps; info->duration = d->duration;
    return d;
fail: failure(r, error, length); as_video_close(d); return NULL;
}
API int as_video_read(video_decoder* d, unsigned char* bgra, int stride, double* pts, char* error, int length) {
    int r, bad_packets = 0, packets_without_frame = 0;
    if (!d || !bgra || stride < d->width * 4) return failure(AVERROR(EINVAL), error, length);
    for (;;) {
        r = avcodec_receive_frame(d->codec, d->frame);
        if (r == AVERROR_EOF) return 0;
        if (r == AVERROR(EAGAIN)) {
            if (d->draining) return 0;
            do {
                av_packet_unref(d->packet);
                r = av_read_frame(d->format, d->packet);
            } while (r >= 0 && d->packet->stream_index != d->stream);
            if (r == AVERROR_EOF) { d->draining = 1; r = avcodec_send_packet(d->codec, NULL); }
            else if (r >= 0) {
                if (++packets_without_frame > 64) { d->rejected_data++; av_packet_unref(d->packet); return failure(AVERROR_INVALIDDATA, error, length); }
                r = avcodec_send_packet(d->codec, d->packet); av_packet_unref(d->packet);
            }
            /* Some CRI H.264 streams start with a rejected access unit, then
             * decode normally. Reject corrupt frames but allow bounded packet
             * recovery, as FFmpeg's player does. A bad key must still fail. */
            if (r == AVERROR_INVALIDDATA) d->rejected_data++;
            if (r == AVERROR_INVALIDDATA && !d->draining && ++bad_packets <= 16) continue;
            if (r < 0 && r != AVERROR_EOF) return failure(r, error, length);
            continue;
        }
        if (r == AVERROR_INVALIDDATA) d->rejected_data++;
        if (r == AVERROR_INVALIDDATA && !d->draining && ++bad_packets <= 16) continue;
        if (r < 0) return failure(r, error, length);
        if ((d->frame->flags & AV_FRAME_FLAG_CORRUPT) || d->frame->decode_error_flags) {
            d->rejected_data++;
            av_frame_unref(d->frame);
            if (++bad_packets <= 16) continue;
            return failure(AVERROR_INVALIDDATA, error, length);
        }
        bad_packets = 0; packets_without_frame = 0;
        AVStream* s = d->format->streams[d->stream];
        double t = d->frame->best_effort_timestamp == AV_NOPTS_VALUE ? d->next_time :
            d->frame->best_effort_timestamp * av_q2d(s->time_base) - d->start;
        d->next_time = t + 1.0 / d->fps;
        if (t + 0.5 / d->fps < d->seek_target) { av_frame_unref(d->frame); continue; }
        /* Keep the output dimensions fixed even if a stream changes coded size. */
        d->scaler = sws_getCachedContext(d->scaler, d->frame->width, d->frame->height, d->frame->format,
            d->width, d->height, AV_PIX_FMT_BGRA, SWS_BILINEAR, NULL, NULL, NULL);
        if (!d->scaler) return failure(AVERROR(ENOMEM), error, length);
        r = sws_scale(d->scaler, (const uint8_t* const*)d->frame->data, d->frame->linesize, 0, d->frame->height, d->bgra, d->bgra_lines);
        av_frame_unref(d->frame);
        if (r <= 0) return failure(AVERROR(EINVAL), error, length);
        for (int row = 0; row < d->height; row++)
            memcpy(bgra + (size_t)row * stride, d->bgra[0] + (size_t)row * d->bgra_lines[0], (size_t)d->width * 4);
        *pts = t < 0 ? 0 : t; return 1;
    }
}
API uint64_t as_video_rejected_data(video_decoder* d) { return d ? d->rejected_data : 0; }
API int as_video_seek(video_decoder* d, double seconds, char* error, int length) {
    AVStream* s = d->format->streams[d->stream];
    int64_t stamp = (int64_t)((seconds + d->start) / av_q2d(s->time_base));
    int r = av_seek_frame(d->format, d->stream, stamp, AVSEEK_FLAG_BACKWARD);
    if (r < 0) return failure(r, error, length);
    avcodec_flush_buffers(d->codec); av_packet_unref(d->packet); av_frame_unref(d->frame);
    d->draining = 0; d->next_time = seconds; d->seek_target = seconds; return 0;
}
