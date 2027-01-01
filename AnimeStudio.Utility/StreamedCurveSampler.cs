using System;

namespace AnimeStudio
{
    internal static class StreamedCurveSampler
    {
        private const double TimeTolerance = 1e-4;

        public static void Sample(StreamedClip clip, float sampleRate, float stop, Action<float, float[], bool[]> addFrame,
            Action<StreamedClip.StreamedFrame> addSparseFrame)
        {
            var frames = clip.ReadData(calculateSlopes: false);
            if (frames.Count < 3 || clip.curveCount == 0)
                return;
            var first = frames[1].time;
            if (!float.IsFinite(first))
                return;
            var last = stop > first && float.IsFinite(stop) ? stop : frames[^2].time;
            if (!float.IsFinite(last) || last < first)
                last = first;
            if (!float.IsFinite(sampleRate) || sampleRate <= 0)
                sampleRate = 60;
            var sampleCount = Math.Ceiling((last - (double)first) * sampleRate);
            if ((sampleCount + 1) * clip.curveCount > 20_000_000)
            {
                // Keep the source keys when baking every channel would make the preview too large.
                for (int i = 1; i < frames.Count - 1; i++)
                    addSparseFrame(frames[i]);
                return;
            }

            var values = new float[clip.curveCount];
            var found = new bool[values.Length];
            var keys = new (float Time, float[] Coefficients)[values.Length];
            var next = 0;
            for (var frameIndex = 0; ; frameIndex++)
            {
                var expectedTime = first + frameIndex / (double)sampleRate;
                var atEnd = expectedTime >= last - TimeTolerance;
                var time = atEnd ? last : (float)expectedTime;
                for (; next < frames.Count - 1 && (next == 0 || frames[next].time <= time + TimeTolerance); next++)
                {
                    foreach (var key in frames[next].keyList)
                    {
                        if ((uint)key.index >= (uint)keys.Length)
                            continue;
                        keys[key.index] = (next == 0 ? float.NegativeInfinity : frames[next].time, key.coeff);
                        found[key.index] = true;
                    }
                }
                for (int i = 0; i < keys.Length; i++)
                {
                    var (start, coefficients) = keys[i];
                    if (coefficients == null)
                        continue;
                    var t = float.IsFinite(start) ? Math.Max(0, time - start) : 0;
                    values[i] = t == 0 ? coefficients[3] :
                        ((coefficients[0] * t + coefficients[1]) * t + coefficients[2]) * t + coefficients[3];
                }
                addFrame(time, values, found);
                if (atEnd)
                    return;
            }
        }
    }
}
