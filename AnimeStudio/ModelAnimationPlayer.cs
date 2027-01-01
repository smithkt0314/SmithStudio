using System;
using System.Collections.Generic;
using System.Linq;
using NMatrix = System.Numerics.Matrix4x4;
using NQuaternion = System.Numerics.Quaternion;
using NVector = System.Numerics.Vector3;

namespace AnimeStudio
{
    /// <summary>One model and one sampled clip. Pose/skin/output arrays are reused every frame.</summary>
    public sealed partial class ModelAnimationPlayer
    {
        private readonly ImportedFrame[] frames;
        private readonly int[] parents;
        private readonly Dictionary<string, int> framePaths = new(StringComparer.Ordinal);
        private readonly NMatrix[] world;
        private readonly MeshState[] meshes;
        private ImportedAnimationKeyframedTrack[] tracks;
        private readonly bool allowPartialTracks;
        private float startTime;
        public NVector[] Positions { get; }
        public NVector[] Normals { get; }
        public System.Numerics.Vector4[] Tangents { get; }
        public float Duration { get; private set; }
        public int MatchedTracks { get; private set; }
        public int UnmatchedTracks { get; private set; }
        public int FrameCount => frames.Length;
        public int DuplicatePaths { get; private set; }
        public string ClipName { get; private set; }

        private sealed class MeshState
        {
            public ImportedMesh Mesh;
            public int Offset, Frame;
            public int[] Bones;
            public NMatrix[] Bind, Skin, Normal;
            public readonly List<MorphState> Morphs = new();
            public NVector[] MorphPositions, MorphNormals, MorphTangents;
        }

        public ModelAnimationPlayer(IImported model, bool allowPartialTracks = false)
        {
            ArgumentNullException.ThrowIfNull(model);
            this.allowPartialTracks = allowPartialTracks;
            var nodes = new List<ImportedFrame>();
            var parentList = new List<int>();
            void Add(ImportedFrame frame, int parent)
            {
                if (frame == null) return;
                var index = nodes.Count;
                // Unity prefabs can contain siblings with identical names. Keep
                // all nodes, and resolve ambiguous paths to the first match like
                // ImportedFrame.FindFrameByPath / the existing model converter.
                if (!framePaths.TryAdd(frame.Path, index)) DuplicatePaths++;
                nodes.Add(frame);
                parentList.Add(parent);
                for (int i = 0; i < frame.Count; i++) Add(frame[i], index);
            }
            Add(model.RootFrame, -1);
            frames = nodes.ToArray();
            parents = parentList.ToArray();
            world = new NMatrix[frames.Length];
            tracks = new ImportedAnimationKeyframedTrack[frames.Length];
            meshes = new MeshState[model.MeshList.Count];
            var offset = 0;
            for (int i = 0; i < meshes.Length; i++)
            {
                var mesh = model.MeshList[i];
                var bones = mesh.BoneList ?? new List<ImportedBone>();
                var state = new MeshState { Mesh = mesh, Offset = offset, Frame = FindFrame(mesh.Path),
                    Bones = new int[bones.Count], Bind = new NMatrix[bones.Count], Skin = new NMatrix[bones.Count], Normal = new NMatrix[bones.Count] };
                for (int j = 0; j < bones.Count; j++)
                {
                    state.Bones[j] = FindFrame(bones[j].Path);
                    var m = bones[j].Matrix;
                    // ReadMatrix / ModelConverter already store serialized bind poses
                    // with row-vector layout (translation in M30/M31/M32).
                    // Transposing again drops the inverse-bind translation during skinning.
                    state.Bind[j] = new NMatrix(m.M00, m.M01, m.M02, m.M03, m.M10, m.M11, m.M12, m.M13,
                        m.M20, m.M21, m.M22, m.M23, m.M30, m.M31, m.M32, m.M33);
                }
                meshes[i] = state;
                offset = checked(offset + mesh.VertexList.Count);
            }
            Positions = new NVector[offset];
            Normals = new NVector[offset];
            Tangents = model.MeshList.Any(m => m.hasTangent) ? new System.Numerics.Vector4[offset] : null;
            InitializeMorphs(model);
            Sample(0);
        }

        private int FindFrame(string path) => path != null && framePaths.TryGetValue(path, out var index) ? index : -1;

        public void SetAnimation(ImportedKeyframedAnimation animation)
        {
            if (!TrySetAnimation(animation, out var reason)) throw new InvalidOperationException(reason);
        }

        public bool TrySetAnimation(ImportedKeyframedAnimation animation, out string reason)
        {
            ArgumentNullException.ThrowIfNull(animation);
            reason = null;
            var next = new ImportedAnimationKeyframedTrack[frames.Length];
            var nextMorphs = new ImportedBlendShape[morphs.Length];
            int matched = 0, unmatched = 0, transformTracks = 0, matchedMorphs = 0;
            float begin = float.PositiveInfinity, end = float.NegativeInfinity;
            void Prepare<T>(List<ImportedKeyframe<T>> keys)
            {
                keys.RemoveAll(key => !float.IsFinite(key.time));
                keys.Sort((a, b) => a.time.CompareTo(b.time));
                if (keys.Count == 0) return;
                begin = Math.Min(begin, keys[0].time);
                end = Math.Max(end, keys[^1].time);
            }
            foreach (var track in animation.TrackList)
            {
                if (track.BlendShape?.Keyframes.Count > 0 && morphLookup.TryGetValue((track.Path, track.BlendShape.ChannelName), out var morphIndex))
                {
                    Prepare(track.BlendShape.Keyframes);
                    if (track.BlendShape.Keyframes.Count > 0) { nextMorphs[morphIndex] = track.BlendShape; matchedMorphs++; }
                }
                if (track.Translations.Count + track.Rotations.Count + track.EulerRotations.Count + track.Scalings.Count == 0) continue;
                transformTracks++;
                var frame = FindFrame(track.Path);
                if (frame < 0) { unmatched++; continue; }
                Prepare(track.Translations); Prepare(track.Rotations); Prepare(track.EulerRotations); Prepare(track.Scalings);
                next[frame] = track;
                matched++;
            }
            if (unmatched > 0)
            {
                if (!allowPartialTracks || matched == 0 || unmatched > AnimationSkeleton.MaxMissingBindings(transformTracks))
                {
                    reason = $"선택한 Animator에 없는 본 경로가 {unmatched}개 있습니다. 부분 연결로 인한 잘못된 포즈를 방지하기 위해 재생하지 않습니다.";
                    return false;
                }
            }
            if (matched + matchedMorphs == 0 || !float.IsFinite(begin) || !float.IsFinite(end))
            {
                reason = transformTracks == 0
                    ? animation.PreviewUnsupportedReason ?? "이 클립에는 본의 위치·회전·크기 키가 없습니다. 현재 재생기는 Transform 본 애니메이션을 지원합니다."
                    : matched == 0
                        ? "선택한 Animator와 일치하는 본 경로가 없습니다. 같은 모델용 클립을 선택하세요. Show clips에서 Controller에 연결된 클립을 확인할 수 있습니다."
                        : "일치하는 본은 있지만 유효한 시간 키가 없습니다.";
                return false;
            }
            tracks = next;
            morphTracks = nextMorphs;
            MatchedMorphTracks = matchedMorphs;
            MatchedTracks = matched;
            UnmatchedTracks = unmatched;
            startTime = begin;
            Duration = Math.Max(0, end - begin);
            ClipName = animation.Name;
            Sample(0);
            return true;
        }

        public void Sample(float seconds)
        {
            var time = startTime + Math.Clamp(float.IsFinite(seconds) ? seconds : 0, 0, Duration);
            for (int i = 0; i < frames.Length; i++)
            {
                var frame = frames[i];
                var track = tracks[i];
                var position = SampleVector(track?.Translations, time, ToNumerics(frame.LocalPosition));
                var scale = SampleVector(track?.Scalings, time, ToNumerics(frame.LocalScale));
                var rotation = ToNumerics(frame.LocalRotation);
                if (track?.Rotations.Count > 0) rotation = SampleRotation(track.Rotations, time);
                else if (track?.EulerRotations.Count > 0)
                {
                    var euler = SampleVector(track.EulerRotations, time, NVector.Zero) * (MathF.PI / 180);
                    rotation = NQuaternion.CreateFromRotationMatrix(NMatrix.CreateRotationZ(euler.Z)
                        * NMatrix.CreateRotationX(euler.X) * NMatrix.CreateRotationY(euler.Y));
                }
                var local = NMatrix.CreateScale(scale) * NMatrix.CreateFromQuaternion(rotation) * NMatrix.CreateTranslation(position);
                world[i] = parents[i] < 0 ? local : local * world[parents[i]];
            }
            foreach (var state in meshes)
            {
                ApplyMorphs(state, time);
                var rigid = state.Frame < 0 ? NMatrix.Identity : world[state.Frame];
                var rigidNormal = NormalMatrix(rigid);
                for (int i = 0; i < state.Bones.Length; i++)
                {
                    state.Skin[i] = state.Bones[i] < 0 ? rigid : state.Bind[i] * world[state.Bones[i]];
                    state.Normal[i] = NormalMatrix(state.Skin[i]);
                }
                for (int i = 0; i < state.Mesh.VertexList.Count; i++)
                {
                    var vertex = state.Mesh.VertexList[i];
                    var source = state.MorphPositions == null ? ToNumerics(vertex.Vertex) : state.MorphPositions[i];
                    var normal = state.MorphNormals == null ? ToNumerics(vertex.Normal) : state.MorphNormals[i];
                    var tangent = state.MorphTangents == null ? new NVector(vertex.Tangent.X, vertex.Tangent.Y, vertex.Tangent.Z) : state.MorphTangents[i];
                    var position = NVector.Zero;
                    var direction = NVector.Zero;
                    var tangentDirection = NVector.Zero;
                    var total = 0f;
                    var influences = Math.Min(vertex.Weights?.Length ?? 0, vertex.BoneIndices?.Length ?? 0);
                    for (int j = 0; j < influences; j++)
                    {
                        var bone = vertex.BoneIndices[j];
                        var weight = vertex.Weights[j];
                        if ((uint)bone >= state.Bones.Length || state.Bones[bone] < 0 || !float.IsFinite(weight) || weight <= 0) continue;
                        position += NVector.Transform(source, state.Skin[bone]) * weight;
                        direction += NVector.TransformNormal(normal, state.Normal[bone]) * weight;
                        if (Tangents != null) tangentDirection += NVector.TransformNormal(tangent, state.Skin[bone]) * weight;
                        total += weight;
                    }
                    if (total > 1e-8f) { position /= total; direction /= total; }
                    else
                    {
                        position = NVector.Transform(source, rigid); direction = NVector.TransformNormal(normal, rigidNormal);
                        if (Tangents != null) tangentDirection = NVector.TransformNormal(tangent, rigid);
                    }
                    Positions[state.Offset + i] = position;
                    Normals[state.Offset + i] = direction.LengthSquared() > 1e-12f ? NVector.Normalize(direction) : NVector.UnitY;
                    if (Tangents != null)
                    {
                        var n = Normals[state.Offset + i];
                        tangentDirection -= n * NVector.Dot(n, tangentDirection);
                        if (tangentDirection.LengthSquared() < 1e-12f) tangentDirection = NVector.Cross(n, Math.Abs(n.Y) < .9f ? NVector.UnitY : NVector.UnitX);
                        Tangents[state.Offset + i] = new(NVector.Normalize(tangentDirection), vertex.Tangent.W == 0 ? 1 : vertex.Tangent.W);
                    }
                }
            }
        }

        private static NMatrix NormalMatrix(NMatrix matrix) => NMatrix.Invert(matrix, out var inverse) ? NMatrix.Transpose(inverse) : NMatrix.Identity;
        private static NVector ToNumerics(Vector3 v) => new(v.X, v.Y, v.Z);
        private static NQuaternion ToNumerics(Quaternion q)
        {
            var value = new NQuaternion(q.X, q.Y, q.Z, q.W);
            return value.LengthSquared() > 1e-12f ? NQuaternion.Normalize(value) : NQuaternion.Identity;
        }
        private static int KeyIndex<T>(List<ImportedKeyframe<T>> keys, float time)
        {
            int low = 0, high = keys.Count - 1;
            while (low < high) { int mid = (low + high + 1) / 2; if (keys[mid].time <= time) low = mid; else high = mid - 1; }
            return low;
        }
        private static float KeyFraction<T>(List<ImportedKeyframe<T>> keys, int index, float time)
            => index + 1 >= keys.Count || keys[index + 1].time <= keys[index].time ? 0
                : Math.Clamp((time - keys[index].time) / (keys[index + 1].time - keys[index].time), 0, 1);
        private static NVector SampleVector(List<ImportedKeyframe<Vector3>> keys, float time, NVector fallback)
        {
            if (keys == null || keys.Count == 0) return fallback;
            int index = KeyIndex(keys, time);
            return NVector.Lerp(ToNumerics(keys[index].value), ToNumerics(keys[Math.Min(index + 1, keys.Count - 1)].value), KeyFraction(keys, index, time));
        }
        private static NQuaternion SampleRotation(List<ImportedKeyframe<Quaternion>> keys, float time)
        {
            int index = KeyIndex(keys, time);
            return NQuaternion.Slerp(ToNumerics(keys[index].value), ToNumerics(keys[Math.Min(index + 1, keys.Count - 1)].value), KeyFraction(keys, index, time));
        }
    }
}
