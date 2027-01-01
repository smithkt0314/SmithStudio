using System;
using System.Runtime.InteropServices;
using FMOD;

namespace AnimeStudio
{
    // FMOD requests small PCM blocks on its streaming thread; no decoded-clip array.
    public sealed class VgmAudioPlayback : IDisposable
    {
        private readonly VgmAudioDecoder decoder;
        private readonly SOUND_PCMREADCALLBACK readCallback;
        private readonly SOUND_PCMSETPOSCALLBACK seekCallback;
        public Sound Sound { get; private set; }
        public Exception DecodeError { get; private set; }

        public VgmAudioPlayback(FMOD.System system, VgmAudioDecoder source, MODE loopMode)
        {
            decoder = source;
            var info = decoder.Info;
            var length = checked(info.Samples * info.Channels * 2);
            if (length > uint.MaxValue) throw new NotSupportedException("이 트랙은 미리보기 길이 제한을 넘습니다. WAV/RF64 내보내기를 사용해 주세요.");
            readCallback = ReadPcm; seekCallback = SeekPcm;
            var extra = new CREATESOUNDEXINFO
            {
                cbsize = Marshal.SizeOf<CREATESOUNDEXINFO>(), length = (uint)length,
                numchannels = info.Channels, defaultfrequency = info.SampleRate, format = SOUND_FORMAT.PCM16,
                decodebuffersize = (uint)Math.Max(1024, info.SampleRate / 10),
                pcmreadcallback = readCallback, pcmsetposcallback = seekCallback
            };
            var result = system.createStream("vgmstream", MODE.OPENUSER | loopMode, ref extra, out var sound);
            if (result != RESULT.OK) { if (sound != null && sound.isValid()) sound.release(); throw new InvalidOperationException("FMOD audio stream: " + result); }
            Sound = sound;
        }
        private unsafe RESULT ReadPcm(IntPtr sound, IntPtr data, uint length)
        {
            var output = new Span<byte>((void*)data, checked((int)length));
            try
            {
                var frames = decoder.Read(data, output.Length / (decoder.Info.Channels * 2));
                output[(frames * decoder.Info.Channels * 2)..].Clear();
                return RESULT.OK;
            }
            catch (Exception error) { output.Clear(); DecodeError = error; return RESULT.ERR_FILE_BAD; }
        }
        private RESULT SeekPcm(IntPtr sound, int subsound, uint position, TIMEUNIT unit)
        {
            try
            {
                var frame = unit == TIMEUNIT.PCM ? position : unit == TIMEUNIT.PCMBYTES ? position / (decoder.Info.Channels * 2L)
                    : unit == TIMEUNIT.MS ? position * decoder.Info.SampleRate / 1000L : throw new NotSupportedException("Unsupported audio seek unit.");
                decoder.Seek(frame); return RESULT.OK;
            }
            catch (Exception error) { DecodeError = error; return RESULT.ERR_FILE_COULDNOTSEEK; }
        }
        public void Dispose()
        {
            var sound = Sound; Sound = null;
            // Release waits for FMOD's stream callback before releasing decoder/source resources.
            if (sound != null && sound.isValid()) sound.release();
            GC.KeepAlive(readCallback); GC.KeepAlive(seekCallback);
        }
    }
}
