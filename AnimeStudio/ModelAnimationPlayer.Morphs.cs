using System;
using System.Collections.Generic;
using System.Linq;
using NVector = System.Numerics.Vector3;

namespace AnimeStudio
{
    public sealed record MorphChannelInfo(string Path, string Name, float DefaultWeight)
    {
        public override string ToString() => Path[(Path.LastIndexOf('/') + 1)..] + " / " + Name;
    }

    public sealed partial class ModelAnimationPlayer
    {
        private sealed class MorphState
        {
            public int Index;
            public MorphFrame[] Frames;
        }
        private sealed record MorphFrame(float Weight, MorphDelta[] Deltas);
        private readonly record struct MorphDelta(int Index, NVector Position, NVector Normal, NVector Tangent);
        private MorphChannelInfo[] morphs = Array.Empty<MorphChannelInfo>();
        private readonly Dictionary<(string, string), int> morphLookup = new();
        private ImportedBlendShape[] morphTracks;
        private float?[] morphOverrides;
        private float[] morphWeights;
        public IReadOnlyList<MorphChannelInfo> MorphChannels => morphs;
        public int MatchedMorphTracks { get; private set; }

        private void InitializeMorphs(IImported model)
        {
            var channels = new List<MorphChannelInfo>();
            foreach (var morph in model.MorphList ?? new())
            {
                var mesh = Array.Find(meshes, m => m.Mesh.Path == morph.Path);
                if (mesh == null) continue;
                foreach (var channel in morph.Channels)
                {
                    var frames = channel.KeyframeList.Where(f => float.IsFinite(f.Weight) && f.Weight != 0)
                        .GroupBy(f => f.Weight).Select(g => g.Last()).Select(f => new MorphFrame(f.Weight,
                            f.VertexList.Where(v => v.Index < mesh.Mesh.VertexList.Count).Select(v => new MorphDelta((int)v.Index,
                                ToNumerics(v.Vertex.Vertex) - ToNumerics(mesh.Mesh.VertexList[(int)v.Index].Vertex),
                                f.hasNormals ? ToNumerics(v.Vertex.Normal) : NVector.Zero,
                                f.hasTangents ? new(v.Vertex.Tangent.X, v.Vertex.Tangent.Y, v.Vertex.Tangent.Z) : NVector.Zero)).ToArray())).ToList();
                    frames.Add(new(0, Array.Empty<MorphDelta>())); // Neutral pose is implicit in Unity.
                    frames.Sort((a, b) => a.Weight.CompareTo(b.Weight));
                    var index = channels.Count;
                    channels.Add(new(morph.Path, channel.Name, float.IsFinite(channel.DefaultWeight) ? channel.DefaultWeight : 0));
                    morphLookup.TryAdd((morph.Path, channel.Name), index);
                    mesh.Morphs.Add(new() { Index = index, Frames = frames.ToArray() });
                }
                if (mesh.Morphs.Count > 0)
                {
                    mesh.MorphPositions = new NVector[mesh.Mesh.VertexList.Count];
                    mesh.MorphNormals = new NVector[mesh.Mesh.VertexList.Count];
                    if (Tangents != null) mesh.MorphTangents = new NVector[mesh.Mesh.VertexList.Count];
                }
            }
            morphs = channels.ToArray();
            morphTracks = new ImportedBlendShape[morphs.Length];
            morphOverrides = new float?[morphs.Length];
            morphWeights = new float[morphs.Length];
        }

        public float GetMorphWeight(int index) => morphWeights[index];
        public bool HasMorphOverride(int index) => morphOverrides[index].HasValue;
        public void SetMorphWeight(int index, float? weight)
        {
            if ((uint)index >= morphs.Length) throw new ArgumentOutOfRangeException(nameof(index));
            if (weight.HasValue && !float.IsFinite(weight.Value)) throw new ArgumentOutOfRangeException(nameof(weight));
            morphOverrides[index] = weight;
        }
        public void ResetMorphWeights() => Array.Clear(morphOverrides);

        private void ApplyMorphs(MeshState mesh, float time)
        {
            if (mesh.MorphPositions == null) return;
            for (int i = 0; i < mesh.Mesh.VertexList.Count; i++)
            {
                mesh.MorphPositions[i] = ToNumerics(mesh.Mesh.VertexList[i].Vertex);
                mesh.MorphNormals[i] = ToNumerics(mesh.Mesh.VertexList[i].Normal);
                if (mesh.MorphTangents != null)
                {
                    var tangent = mesh.Mesh.VertexList[i].Tangent;
                    mesh.MorphTangents[i] = new(tangent.X, tangent.Y, tangent.Z);
                }
            }
            foreach (var channel in mesh.Morphs)
            {
                var index = channel.Index;
                var weight = morphOverrides[index] ?? SampleFloat(morphTracks[index]?.Keyframes, time, morphs[index].DefaultWeight);
                morphWeights[index] = weight;
                if (weight == 0 || channel.Frames.Length < 2) continue;
                var frames = channel.Frames;
                int upper = 1;
                while (upper < frames.Length - 1 && frames[upper].Weight < weight) upper++;
                var a = frames[upper - 1]; var b = frames[upper];
                var fraction = (weight - a.Weight) / (b.Weight - a.Weight);
                AddMorphFrame(mesh, a, 1 - fraction);
                AddMorphFrame(mesh, b, fraction);
            }
        }

        private static void AddMorphFrame(MeshState mesh, MorphFrame frame, float factor)
        {
            if (factor == 0) return;
            foreach (var delta in frame.Deltas)
            {
                mesh.MorphPositions[delta.Index] += delta.Position * factor;
                mesh.MorphNormals[delta.Index] += delta.Normal * factor;
                if (mesh.MorphTangents != null) mesh.MorphTangents[delta.Index] += delta.Tangent * factor;
            }
        }
        private static float SampleFloat(List<ImportedKeyframe<float>> keys, float time, float fallback)
        {
            if (keys == null || keys.Count == 0) return fallback;
            var index = KeyIndex(keys, time);
            var value = keys[index].value + (keys[Math.Min(index + 1, keys.Count - 1)].value - keys[index].value) * KeyFraction(keys, index, time);
            return float.IsFinite(value) ? value : fallback;
        }
    }
}
