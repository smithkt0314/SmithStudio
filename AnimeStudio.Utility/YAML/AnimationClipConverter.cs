using System;
using System.Linq;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using SevenZip;

namespace AnimeStudio
{
    public class AnimationClipConverter
    {
        public static readonly Regex UnknownPathRegex = new Regex($@"^{UnknownPathPrefix}[0-9]{{1,10}}$", RegexOptions.Compiled);

        private const string UnknownPathPrefix = "path_";
        private const string MissedPropertyPrefix = "missed_";
        private const string ScriptPropertyPrefix = "script_";
        private const string TypeTreePropertyPrefix = "typetree_";

        private readonly Game game;
        private readonly AnimationClip animationClip;
        private readonly CustomCurveResolver m_customCurveResolver;

        private readonly Dictionary<Vector3Curve, List<Keyframe<Vector3>>> m_translations = new Dictionary<Vector3Curve, List<Keyframe<Vector3>>>();
        private readonly Dictionary<QuaternionCurve, List<Keyframe<Quaternion>>> m_rotations = new Dictionary<QuaternionCurve, List<Keyframe<Quaternion>>>();
        private readonly Dictionary<Vector3Curve, List<Keyframe<Vector3>>> m_scales = new Dictionary<Vector3Curve, List<Keyframe<Vector3>>>();
        private readonly Dictionary<Vector3Curve, List<Keyframe<Vector3>>> m_eulers = new Dictionary<Vector3Curve, List<Keyframe<Vector3>>>();
        private readonly Dictionary<FloatCurve, List<Keyframe<Float>>> m_floats = new Dictionary<FloatCurve, List<Keyframe<Float>>>();
        private readonly Dictionary<PPtrCurve, List<PPtrKeyframe>> m_pptrs = new Dictionary<PPtrCurve, List<PPtrKeyframe>>();

        public List<Vector3Curve> Translations { get; private set; }
        public List<QuaternionCurve> Rotations { get; private set; }
        public List<Vector3Curve> Scales { get; private set; }
        public List<Vector3Curve> Eulers { get; private set; }
        public List<FloatCurve> Floats { get; private set; }
        public List<PPtrCurve> PPtrs { get; private set; }

        public AnimationClipConverter(AnimationClip clip)
        {
            game = clip.assetsFile.game;
            animationClip = clip;
            m_customCurveResolver = new CustomCurveResolver(animationClip);
        }

        public static AnimationClipConverter Process(AnimationClip clip)
        {
            var converter = new AnimationClipConverter(clip);
            converter.ProcessInner();
            return converter;
        }
        private void ProcessInner()
        {
            var muscle = animationClip.m_MuscleClip;
            var clip = muscle.m_Clip;
            var bindings = animationClip.m_ClipBindingConstant ?? clip.ConvertValueArrayToGenericBinding();
            var tos = animationClip.FindTOS();
            var acl = clip.m_ACLClip;
            var aclLast = game.Type.IsSRGroup();
            var aclCount = acl.IsSet ? (int)acl.CurveCount : 0;
            var firstStream = aclLast ? 0 : aclCount;
            var firstDense = firstStream + (int)clip.m_StreamedClip.curveCount;
            var firstConstant = firstDense + (int)clip.m_DenseClip.m_CurveCount + (aclLast ? aclCount : 0);

            ProcessStreams(clip.m_StreamedClip.ReadData(), bindings, tos, firstStream);
            clip.m_DenseClip.GetSamples(muscle.m_StopTime, out var dense, out var denseTimes);
            ProcessSamples(dense, denseTimes, (int)clip.m_DenseClip.m_CurveCount, bindings, tos, firstDense);
            if (acl.IsSet)
            {
                acl.Process(game, out var values, out var times);
                ProcessSamples(values, times, aclCount, bindings, tos, aclLast ? firstConstant - aclCount : 0);
                animationClip.m_Compressed = false;
            }
            if (clip.m_ConstantClip != null)
            {
                var values = clip.m_ConstantClip.data;
                ProcessSamples(values, new[] { 0f }, values.Length, bindings, tos, firstConstant);
                if (float.IsFinite(muscle.m_StopTime) && muscle.m_StopTime > 0)
                    ProcessSamples(values, new[] { muscle.m_StopTime }, values.Length, bindings, tos, firstConstant);
            }
            CreateCurves();
        }

        private void CreateCurves()
        {
            m_translations.AsEnumerable().ToList().ForEach(x => x.Key.curve.m_Curve.AddRange(x.Value));
            Translations = m_translations.Keys.ToList();
            m_rotations.AsEnumerable().ToList().ForEach(x => x.Key.curve.m_Curve.AddRange(x.Value));
            Rotations = m_rotations.Keys.ToList();
            m_scales.AsEnumerable().ToList().ForEach(x => x.Key.curve.m_Curve.AddRange(x.Value));
            Scales = m_scales.Keys.ToList();
            m_eulers.AsEnumerable().ToList().ForEach(x => x.Key.curve.m_Curve.AddRange(x.Value));
            Eulers = m_eulers.Keys.ToList();
            m_floats.AsEnumerable().ToList().ForEach(x => x.Key.curve.m_Curve.AddRange(x.Value));
            Floats = m_floats.Keys.ToList();
            m_pptrs.AsEnumerable().ToList().ForEach(x => x.Key.curve.AddRange(x.Value));
            PPtrs = m_pptrs.Keys.ToList();
        }

        private void ProcessStreams(List<StreamedClip.StreamedFrame> frames, AnimationClipBindingConstant bindings,
            Dictionary<uint, string> tos, int firstCurve)
        {
            var values = new float[4];
            var inSlopes = new float[4];
            var outSlopes = new float[4];
            for (var frameIndex = 1; frameIndex < frames.Count - 1; frameIndex++)
            {
                var frame = frames[frameIndex];
                for (var index = 0; index < frame.keyList.Count;)
                {
                    var key = frame.keyList[index];
                    var binding = bindings.FindBinding(firstCurve + key.index);
                    if (binding == null)
                    {
                        index = GetNextCurve(frame, index);
                        continue;
                    }
                    var path = GetCurvePath(tos, binding.path);
                    if (binding.typeID == ClassIDType.Transform && binding.attribute is >= 1 and <= 4)
                    {
                        var dimension = binding.GetDimension();
                        var complete = true;
                        for (int component = 0; component < dimension; component++)
                        {
                            if (index >= frame.keyList.Count || frame.keyList[index].index != key.index + component)
                            {
                                if (component == 0)
                                    index = GetNextCurve(frame, index);
                                complete = false;
                                break;
                            }
                            var current = frame.keyList[index];
                            values[component] = current.value;
                            inSlopes[component] = current.inSlope;
                            outSlopes[component] = current.outSlope;
                            index = GetNextCurve(frame, index);
                        }
                        if (complete)
                            AddTransformCurve(frame.time, binding.attribute, values, inSlopes, outSlopes, 0, path);
                    }
                    else
                    {
                        AddScalarCurve(bindings, binding, path, frame.time, key.value, key.inSlope, key.outSlope);
                        index = GetNextCurve(frame, index);
                    }
                }
            }
        }

        private void ProcessSamples(float[] values, float[] times, int count, AnimationClipBindingConstant bindings,
            Dictionary<uint, string> tos, int firstCurve)
        {
            if (count <= 0 || values == null || times == null)
                return;
            var frameCount = Math.Min(times.Length, values.Length / count);
            var sample = new float[4];
            var inSlopes = new float[4];
            var outSlopes = new float[4];
            for (var curve = 0; curve < count;)
            {
                var binding = bindings.FindBinding(firstCurve + curve);
                if (binding == null)
                    return;
                var transform = binding.typeID == ClassIDType.Transform && binding.attribute is >= 1 and <= 4;
                var dimension = transform ? binding.GetDimension() : 1;
                if (curve + dimension > count)
                    return;
                var path = GetCurvePath(tos, binding.path);
                var sign = 1f;
                Array.Clear(outSlopes);
                for (var frame = 0; frame < frameCount; frame++)
                {
                    var position = frame * count + curve;
                    var length = frame + 1 < frameCount ? times[frame + 1] - times[frame] : 0;
                    var nextSign = sign;
                    if (transform && dimension == 4 && length > 0 &&
                        values[position] * values[position + count] + values[position + 1] * values[position + count + 1] +
                        values[position + 2] * values[position + count + 2] + values[position + 3] * values[position + count + 3] < 0)
                        nextSign = -sign;

                    for (var axis = 0; axis < dimension; axis++)
                    {
                        sample[axis] = values[position + axis] * sign;
                        inSlopes[axis] = outSlopes[axis];
                        outSlopes[axis] = length > 0 ? (values[position + count + axis] * nextSign - sample[axis]) / length : 0;
                    }
                    sign = nextSign;
                    if (transform)
                        AddTransformCurve(times[frame], binding.attribute, sample, inSlopes, outSlopes, 0, path);
                    else
                        AddScalarCurve(bindings, binding, path, times[frame], sample[0], inSlopes[0], outSlopes[0]);
                }
                curve += dimension;
            }
        }

        private void AddScalarCurve(AnimationClipBindingConstant bindings, GenericBinding binding, string path, float time, float value, float inSlope, float outSlope)
        {
            if ((BindingCustomType)binding.customType == BindingCustomType.None)
                AddDefaultCurve(binding, path, time, value, inSlope, outSlope);
            else
                AddCustomCurve(bindings, binding, path, time, value, inSlope, outSlope);
        }

        private void AddCustomCurve(AnimationClipBindingConstant bindings, GenericBinding binding, string path, float time, float value, float inSlope, float outSlope)
        {
            switch ((BindingCustomType)binding.customType)
            {
                case BindingCustomType.AnimatorMuscle:
                    AddAnimatorMuscleCurve(binding, time, value, inSlope, outSlope);
                    break;
                default:
                    string attribute = m_customCurveResolver.ToAttributeName((BindingCustomType)binding.customType, binding.attribute, path);
                    if (binding.isPPtrCurve == 0x01)
                    {
                        PPtrCurve curve = new PPtrCurve(path, attribute, binding.typeID, binding.script.Cast<MonoScript>());
                        AddPPtrKeyframe(curve, bindings, time, (int)value);
                    }
                    else
                    {
                        FloatCurve curve = new FloatCurve(path, attribute, binding.typeID, binding.script.Cast<MonoScript>());
                        AddFloatKeyframe(curve, time, value, inSlope, outSlope);
                    }
                    break;
            }
        }

        private void AddTransformCurve(float time, uint transType, float[] curveValues,
            float[] inSlopeValues, float[] outSlopeValues, int offset, string path)
        {
            switch (transType)
            {
                case 1:
                    {
                        var curve = new Vector3Curve(path);
                        if (!m_translations.TryGetValue(curve, out List<Keyframe<Vector3>> transCurve))
                        {
                            transCurve = new List<Keyframe<Vector3>>();
                            m_translations.Add(curve, transCurve);
                        }

                        float x = curveValues[offset + 0];
                        float y = curveValues[offset + 1];
                        float z = curveValues[offset + 2];

                        float inX = inSlopeValues[0];
                        float inY = inSlopeValues[1];
                        float inZ = inSlopeValues[2];

                        float outX = outSlopeValues[0];
                        float outY = outSlopeValues[1];
                        float outZ = outSlopeValues[2];

                        Vector3 value = new Vector3(x, y, z);
                        Vector3 inSlope = new Vector3(inX, inY, inZ);
                        Vector3 outSlope = new Vector3(outX, outY, outZ);
                        Keyframe<Vector3> transKey = new Keyframe<Vector3>(time, value, inSlope, outSlope, AnimationClipExtensions.DefaultVector3Weight);
                        transCurve.Add(transKey);
                    }
                    break;
                case 2:
                    {
                        var curve = new QuaternionCurve(path);
                        if (!m_rotations.TryGetValue(curve, out List<Keyframe<Quaternion>> rotCurve))
                        {
                            rotCurve = new List<Keyframe<Quaternion>>();
                            m_rotations.Add(curve, rotCurve);
                        }

                        float x = curveValues[offset + 0];
                        float y = curveValues[offset + 1];
                        float z = curveValues[offset + 2];
                        float w = curveValues[offset + 3];

                        float inX = inSlopeValues[0];
                        float inY = inSlopeValues[1];
                        float inZ = inSlopeValues[2];
                        float inW = inSlopeValues[3];

                        float outX = outSlopeValues[0];
                        float outY = outSlopeValues[1];
                        float outZ = outSlopeValues[2];
                        float outW = outSlopeValues[3];

                        Quaternion value = new Quaternion(x, y, z, w);
                        Quaternion inSlope = new Quaternion(inX, inY, inZ, inW);
                        Quaternion outSlope = new Quaternion(outX, outY, outZ, outW);
                        Keyframe<Quaternion> rotKey = new Keyframe<Quaternion>(time, value, inSlope, outSlope, AnimationClipExtensions.DefaultQuaternionWeight);
                        rotCurve.Add(rotKey);
                    }
                    break;
                case 3:
                    {
                        var curve = new Vector3Curve(path);
                        if (!m_scales.TryGetValue(curve, out List<Keyframe<Vector3>> scaleCurve))
                        {
                            scaleCurve = new List<Keyframe<Vector3>>();
                            m_scales.Add(curve, scaleCurve);
                        }

                        float x = curveValues[offset + 0];
                        float y = curveValues[offset + 1];
                        float z = curveValues[offset + 2];

                        float inX = inSlopeValues[0];
                        float inY = inSlopeValues[1];
                        float inZ = inSlopeValues[2];

                        float outX = outSlopeValues[0];
                        float outY = outSlopeValues[1];
                        float outZ = outSlopeValues[2];

                        Vector3 value = new Vector3(x, y, z);
                        Vector3 inSlope = new Vector3(inX, inY, inZ);
                        Vector3 outSlope = new Vector3(outX, outY, outZ);
                        Keyframe<Vector3> scaleKey = new Keyframe<Vector3>(time, value, inSlope, outSlope, AnimationClipExtensions.DefaultVector3Weight);
                        scaleCurve.Add(scaleKey);
                    }
                    break;
                case 4:
                    {
                        var curve = new Vector3Curve(path);
                        if (!m_eulers.TryGetValue(curve, out List<Keyframe<Vector3>> eulerCurve))
                        {
                            eulerCurve = new List<Keyframe<Vector3>>();
                            m_eulers.Add(curve, eulerCurve);
                        }

                        float x = curveValues[offset + 0];
                        float y = curveValues[offset + 1];
                        float z = curveValues[offset + 2];

                        float inX = inSlopeValues[0];
                        float inY = inSlopeValues[1];
                        float inZ = inSlopeValues[2];

                        float outX = outSlopeValues[0];
                        float outY = outSlopeValues[1];
                        float outZ = outSlopeValues[2];

                        Vector3 value = new Vector3(x, y, z);
                        Vector3 inSlope = new Vector3(inX, inY, inZ);
                        Vector3 outSlope = new Vector3(outX, outY, outZ);
                        Keyframe<Vector3> eulerKey = new Keyframe<Vector3>(time, value, inSlope, outSlope, AnimationClipExtensions.DefaultVector3Weight);
                        eulerCurve.Add(eulerKey);
                    }
                    break;
                default:
                    throw new NotImplementedException(transType.ToString());
            }
        }

        private void AddDefaultCurve(GenericBinding binding, string path, float time, float value, float inSlope, float outSlope)
        {
            switch (binding.typeID)
            {
                case ClassIDType.GameObject:
                    {
                        AddGameObjectCurve(binding, path, time, value, inSlope, outSlope);
                    }
                    break;

                case ClassIDType.MonoBehaviour:
                    {
                        AddScriptCurve(binding, path, time, value, inSlope, outSlope);
                    }
                    break;

                default:
                    AddEngineCurve(binding, path, time, value, inSlope, outSlope);
                    break;
            }
        }

        private void AddGameObjectCurve(GenericBinding binding, string path, float time, float value, float inSlope, float outSlope)
        {
            if (binding.attribute == CRC.CalculateDigestAscii("m_IsActive"))
            {
                FloatCurve curve = new FloatCurve(path, "m_IsActive", ClassIDType.GameObject, new PPtr<MonoScript>(0, 0, null));
                AddFloatKeyframe(curve, time, value, inSlope, outSlope);
                return;
            }
            else
            {
                // that means that dev exported animation clip with missing component
                FloatCurve curve = new FloatCurve(path, MissedPropertyPrefix + binding.attribute, ClassIDType.GameObject, new PPtr<MonoScript>(0, 0, null));
                AddFloatKeyframe(curve, time, value, inSlope, outSlope);
            }
        }

        private void AddScriptCurve(GenericBinding binding, string path, float time, float value, float inSlope, float outSlope)
        {
#warning TODO:
            FloatCurve curve = new FloatCurve(path, ScriptPropertyPrefix + binding.attribute, ClassIDType.MonoBehaviour, binding.script.Cast<MonoScript>());
            AddFloatKeyframe(curve, time, value, inSlope, outSlope);
        }

        private void AddEngineCurve(GenericBinding binding, string path, float time, float value, float inSlope, float outSlope)
        {
#warning TODO:
            FloatCurve curve = new FloatCurve(path, TypeTreePropertyPrefix + binding.attribute, binding.typeID, new PPtr<MonoScript>(0, 0, null));
            AddFloatKeyframe(curve, time, value, inSlope, outSlope);
        }

        private void AddAnimatorMuscleCurve(GenericBinding binding, float time, float value, float inSlope, float outSlope)
        {
            FloatCurve curve = new FloatCurve(string.Empty, binding.GetHumanoidMuscle().ToAttributeString(), ClassIDType.Animator, new PPtr<MonoScript>(0, 0, null));
            AddFloatKeyframe(curve, time, value, inSlope, outSlope);
        }

        private void AddFloatKeyframe(FloatCurve curve, float time, float value, float inSlope, float outSlope)
        {
            if (!m_floats.TryGetValue(curve, out List<Keyframe<Float>> floatCurve))
            {
                floatCurve = new List<Keyframe<Float>>();
                m_floats.Add(curve, floatCurve);
            }

            Keyframe<Float> floatKey = new Keyframe<Float>(time, value, inSlope, outSlope, AnimationClipExtensions.DefaultFloatWeight);
            floatCurve.Add(floatKey);
        }

        private void AddPPtrKeyframe(PPtrCurve curve, AnimationClipBindingConstant bindings, float time, int index)
        {
            if (!m_pptrs.TryGetValue(curve, out List<PPtrKeyframe> pptrCurve))
            {
                pptrCurve = new List<PPtrKeyframe>();
                m_pptrs.Add(curve, pptrCurve);
                if (time > 0 && index > 0)
                    AddPPtrKeyframe(curve, bindings, 0.0f, index - 1);
            }

            PPtr<Object> value = bindings.pptrCurveMapping[index];
            PPtrKeyframe pptrKey = new PPtrKeyframe(time, value);
            pptrCurve.Add(pptrKey);
        }

        private int GetNextCurve(StreamedClip.StreamedFrame frame, int currentCurve)
        {
            var curve = frame.keyList[currentCurve];
            int i = currentCurve + 1;
            for (; i < frame.keyList.Count; i++)
            {
                if (frame.keyList[i].index != curve.index)
                {
                    return i;
                }
            }
            return i;
        }

        private static string GetCurvePath(Dictionary<uint, string> tos, uint hash)
        {
            if (tos.TryGetValue(hash, out string path))
            {
                return path;
            }
            else
            {
                return UnknownPathPrefix + hash;
            }
        }
        
    }
}