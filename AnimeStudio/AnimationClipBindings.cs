using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace AnimeStudio
{
    public sealed record MorphClipBinding(uint PathHash, uint AttributeHash, string Path = null, string Channel = null);
    /// <summary>Binding signatures only; no expanded animation keyframes.</summary>
    public sealed record AnimationClipBindings(uint[] Hashes, string[] Paths, bool Readable = true, MorphClipBinding[] Morphs = null)
    {
        public static AnimationClipBindings Read(AnimationClip clip)
        {
            var paths = new HashSet<string>(StringComparer.Ordinal);
            var hashes = new HashSet<uint>();
            var morphs = new List<MorphClipBinding>();
            if (clip.m_Legacy)
            {
                foreach (var curve in clip.m_RotationCurves ?? new())
                    if (curve.curve.m_Curve.Count > 0) paths.Add(curve.path ?? string.Empty);
                foreach (var curve in clip.m_CompressedRotationCurves ?? new())
                    if (curve.m_Times.m_NumItems > 0) paths.Add(curve.m_Path ?? string.Empty);
                foreach (var curve in (clip.m_PositionCurves ?? new()).Concat(clip.m_ScaleCurves ?? new()).Concat(clip.m_EulerCurves ?? new()))
                    if (curve.curve.m_Curve.Count > 0) paths.Add(curve.path ?? string.Empty);
                foreach (var curve in clip.m_FloatCurves ?? new())
                    if (curve.classID == ClassIDType.SkinnedMeshRenderer && curve.attribute.StartsWith("blendShape.", StringComparison.Ordinal) && curve.curve.m_Curve.Count > 0)
                        morphs.Add(new(0, 0, curve.path ?? string.Empty, curve.attribute.Split('.').Last()));
            }
            else if (clip.m_MuscleClip?.m_Clip is { } data)
            {
                var hasValues = data.m_StreamedClip?.curveCount > 0
                    || (data.m_DenseClip?.m_CurveCount > 0 && data.m_DenseClip.m_FrameCount > 0)
                    || data.m_ConstantClip?.data?.Length > 0 || data.m_ACLClip?.CurveCount > 0;
                if (hasValues)
                {
                    var bindings = clip.m_ClipBindingConstant ?? data.ConvertValueArrayToGenericBinding();
                    foreach (var binding in bindings.genericBindings)
                    {
                        if (binding.typeID == ClassIDType.Transform && binding.attribute is >= 1 and <= 4)
                            hashes.Add(binding.path);
                        else if (binding.typeID == ClassIDType.SkinnedMeshRenderer) morphs.Add(new(binding.path, binding.attribute));
                    }
                }
            }
            return new(hashes.OrderBy(h => h).ToArray(), paths.OrderBy(p => p, StringComparer.Ordinal).ToArray(), Morphs: morphs.ToArray());
        }
    }

    /// <summary>Matches the same bone paths used by ModelConverter, without decoding clip curves.</summary>
    public sealed class AnimationSkeleton
    {
        private readonly string anchor;
        private readonly string modelName;
        private readonly bool hasModelIdentity;
        private readonly bool requireIdentity;
        private readonly bool allowMissingBindings;
        private readonly bool matchActorIdentity;
        private readonly string[] modelActorIds;
        private readonly string modelActorName;
        private readonly bool facialRig;
        private readonly string characterFamily;
        private readonly string modelDirectory, modelFile, familyPrefix, familyDirectory;
        private readonly uint modelHash, anchorHash;
        private readonly Dictionary<string, int> pathCounts = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> literalPaths = new(StringComparer.Ordinal);
        private readonly Dictionary<uint, string> hashPaths = new();
        private readonly Dictionary<(string, uint), bool> morphPaths = new();
        private readonly Dictionary<uint, string> morphNames = new();

        public AnimationSkeleton(ImportedFrame root, string modelName, IReadOnlyDictionary<uint, string> aliases = null,
            IReadOnlyList<ImportedMorph> morphs = null, IReadOnlyDictionary<uint, string> channelNames = null,
            bool requireIdentity = false, bool allowMissingBindings = false, bool matchActorIdentity = false)
        {
            ArgumentNullException.ThrowIfNull(root);
            this.modelName = modelName ?? root.Name ?? string.Empty;
            this.requireIdentity = requireIdentity;
            this.allowMissingBindings = allowMissingBindings;
            this.matchActorIdentity = matchActorIdentity;
            modelActorIds = matchActorIdentity
                ? Regex.Matches(this.modelName, @"(?<!\d)\d{4,6}(?!\d)").Select(match => match.Value)
                    .Distinct(StringComparer.Ordinal).ToArray()
                : Array.Empty<string>();
            facialRig = this.modelName.Contains("facial", StringComparison.OrdinalIgnoreCase);
            if (matchActorIdentity && modelActorIds.Length > 0)
            {
                var actorToken = Regex.Match(this.modelName, @"(?<!\d)\d{4,6}(?!\d)");
                if (actorToken.Success)
                    modelActorName = NormalizeActorName(this.modelName[..actorToken.Index]);
            }
            var family = Regex.Match(this.modelName, @"^([re]\d+[a-z]+?)(?=md(?:\d|common))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            characterFamily = family.Success ? family.Groups[1].Value : null;
            modelDirectory = "/" + this.modelName + "/"; modelFile = "/" + this.modelName + ".";
            familyPrefix = characterFamily + "md"; familyDirectory = "/" + familyPrefix;
            hasModelIdentity = this.modelName.Length >= 4 && !new[] { "Root", "Armature", "Bip001", "Model", "Player", "Character", "GameObject", "Rig", "Skeleton", "Scene", "Prefab", "Animator", "Enemy", "Actor", "Hero", "Body", "Weapon" }.Contains(this.modelName, StringComparer.OrdinalIgnoreCase);
            var nodes = new List<ImportedFrame>();
            void Add(ImportedFrame frame)
            {
                nodes.Add(frame);
                pathCounts[frame.Path] = pathCounts.GetValueOrDefault(frame.Path) + 1;
                for (int i = 0; i < frame.Count; i++) Add(frame[i]);
            }
            Add(root);
            foreach (var frame in nodes)
            {
                var path = frame.Path;
                while (true)
                {
                    var resolved = pathCounts[frame.Path] == 1 ? frame.Path : null;
                    if (literalPaths.TryGetValue(path, out var previous) && previous != resolved) literalPaths[path] = null;
                    else literalPaths.TryAdd(path, resolved);
                    var slash = path.IndexOf('/');
                    if (slash < 0) break;
                    path = path[(slash + 1)..];
                }
            }
            anchor = aliases != null && aliases.TryGetValue(0, out var animatorPath) ? ResolvePath(animatorPath) : root.Path;
            modelHash = HashPath(this.modelName);
            anchorHash = HashPath(anchor ?? string.Empty);
            if (aliases == null)
                foreach (var pair in literalPaths) Register(HashPath(pair.Key), pair.Value);
            else
                foreach (var pair in aliases) Register(pair.Key, ResolvePath(pair.Value));
            Register(0, anchor);
            if (morphs != null) foreach (var morph in morphs) foreach (var channel in morph.Channels)
            {
                var path = ResolvePath(morph.Path);
                if (path == null) continue;
                morphPaths[(path, HashPath("blendShape." + channel.Name))] = true;
                morphPaths[(path, HashPath(channel.Name))] = true;
                morphNames[HashPath("blendShape." + channel.Name)] = channel.Name;
                morphNames[HashPath(channel.Name)] = channel.Name;
                if (channelNames != null) foreach (var pair in channelNames)
                    if (pair.Value.Split('.').Last() == channel.Name) { morphPaths[(path, pair.Key)] = true; morphNames[pair.Key] = channel.Name; }
            }
        }

        public static uint HashPath(string path)
        {
            var bytes = Encoding.UTF8.GetBytes(path);
            var crc = new SevenZip.CRC();
            crc.Update(bytes, 0, (uint)bytes.Length);
            return crc.GetDigest();
        }

        private string ResolvePath(string path)
        {
            if (string.IsNullOrEmpty(path)) return anchor;
            return literalPaths.GetValueOrDefault(path);
        }

        private void Register(uint hash, string path)
        {
            if (hashPaths.TryGetValue(hash, out var previous) && previous != path) hashPaths[hash] = null;
            else hashPaths.TryAdd(hash, path);
        }

        public bool Matches(AnimationClipBindings bindings, string clipName, string container = "", bool linked = false)
        {
            if (!MayOwnClip(clipName, container, linked)) return false;
            if (!linked && IsForeignClip(clipName, container)) return false;
            int bindingCount = bindings.Hashes.Length + bindings.Paths.Length + (bindings.Morphs?.Length ?? 0);
            if (!bindings.Readable || bindingCount == 0 || anchor == null) return false;
            var specific = false;
            int missing = 0;
            int transformBindings = bindings.Hashes.Length + bindings.Paths.Length;
            foreach (var hash in bindings.Hashes)
            {
                if (!hashPaths.TryGetValue(hash, out var path) || path == null)
                {
                    missing++;
                    continue;
                }
                if (path != anchor && !path.StartsWith(anchor + "/", StringComparison.Ordinal))
                {
                    missing++;
                    continue;
                }
                if (path.StartsWith(anchor + "/", StringComparison.Ordinal)) specific = true;
                if (hash != 0 && path == anchor && hasModelIdentity && (hash == modelHash || hash == anchorHash)) specific = true;
            }
            foreach (var bindingPath in bindings.Paths)
            {
                var path = ResolvePath(bindingPath);
                if (path == null || (path != anchor && !path.StartsWith(anchor + "/", StringComparison.Ordinal)))
                {
                    missing++;
                    continue;
                }
                if (path.StartsWith(anchor + "/", StringComparison.Ordinal)) specific = true;
                if (path == anchor && hasModelIdentity && bindingPath.Split('/').Contains(modelName, StringComparer.Ordinal)) specific = true;
            }
            if (missing > 0 && (!allowMissingBindings || missing > MaxMissingBindings(transformBindings)
                || (specific == false && linked == false)))
                return false;
            foreach (var morph in bindings.Morphs ?? Array.Empty<MorphClipBinding>())
            {
                var path = morph.Path != null ? ResolvePath(morph.Path) : hashPaths.GetValueOrDefault(morph.PathHash);
                var attribute = morph.Channel != null ? HashPath("blendShape." + morph.Channel) : morph.AttributeHash;
                if (path == null || !morphPaths.ContainsKey((path, attribute)))
                {
                    // Match the converter's unique-channel fallback, never a same-name channel on another mesh.
                    var found = false; string unique = null;
                    if (!morphNames.ContainsKey(attribute)) return false;
                    foreach (var pair in morphPaths)
                        if (pair.Key.Item2 == attribute) { if (found && unique != pair.Key.Item1) return false; found = true; unique = pair.Key.Item1; }
                    if (!found) return false;
                    path = unique;
                }
                if (path != anchor && !path.StartsWith(anchor + "/", StringComparison.Ordinal)) return false;
                specific = true;
            }
            // Hash 0 / empty root paths alone match every model. Require a
            // Controller link or model identity as additional evidence.
            var identity = hasModelIdentity && (HasNameIdentity(clipName)
                || clipName.EndsWith(modelName, StringComparison.OrdinalIgnoreCase)
                || container.Contains(modelDirectory, StringComparison.OrdinalIgnoreCase)
                || container.Contains(modelFile, StringComparison.OrdinalIgnoreCase));
            // PGR reuses complete skeletons across characters. Structural compatibility
            // alone cannot identify the owner; shared MdCommon clips stay in their family.
            var familyIdentity = characterFamily != null &&
                (container.Contains(familyDirectory, StringComparison.OrdinalIgnoreCase)
                || clipName.StartsWith(familyPrefix, StringComparison.OrdinalIgnoreCase));
            return requireIdentity
                ? (specific || linked || identity) && (linked || identity || familyIdentity)
                : specific || linked || identity;
        }

        public static int MaxMissingBindings(int total) => total >= 10 ? Math.Max(1, total / 4) : 0;

        private bool IsForeignClip(string clipName, string container)
        {
            if (!matchActorIdentity || modelActorIds.Length == 0 || string.IsNullOrEmpty(container)) return false;
            var match = Regex.Match(container, @"(?:^|[/\\])(?:actor|actors)[/\\](\d+)(?:_([A-Za-z0-9][A-Za-z0-9_]*))?(?=[_./\\]|$)",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (!match.Success)
                return !(HasNameIdentity(clipName) || clipName.EndsWith(modelName, StringComparison.OrdinalIgnoreCase));
            var actorId = match.Groups[1].Value;
            if (actorId.Trim('0').Length == 0)
                return !modelActorIds.Contains(actorId, StringComparer.Ordinal);
            if (!modelActorIds.Contains(actorId, StringComparer.Ordinal)) return true;
            // Facial pose clips are authored for the dedicated facial rig. The body
            // skeleton also carries the same face joints, so without this check the
            // facial animation library would flood every body rig's clip list.
            if (!facialRig && container.Contains("facialanimation", StringComparison.OrdinalIgnoreCase)) return true;
            // Characters in this game can share an actor id while using different
            // skins and clip sets (e.g. 9100 lveyingzhixing / zhangchulan / ...).
            if (!facialRig && modelActorName != null && match.Groups[2].Success)
            {
                var containerName = NormalizeActorName(match.Groups[2].Value);
                if (containerName.Length > 0
                    && !string.Equals(containerName, modelActorName, StringComparison.Ordinal)
                    && !(modelActorName.Length >= 4 && containerName.Contains(modelActorName, StringComparison.Ordinal))
                    && !(containerName.Length >= 4 && modelActorName.Contains(containerName, StringComparison.Ordinal)))
                    return true;
            }
            return false;
        }

        private static string NormalizeActorName(string name)
        {
            if (string.IsNullOrEmpty(name)) return string.Empty;
            var builder = new StringBuilder(name.Length);
            foreach (var c in name)
                if (char.IsLetterOrDigit(c)) builder.Append(char.ToLowerInvariant(c));
            return builder.ToString();
        }

        private bool HasNameIdentity(string clipName)
        {
            if (!clipName.StartsWith(modelName, StringComparison.OrdinalIgnoreCase)) return false;
            // ZZZ outfits can share a skeleton (Ellen / EllenOnCampus). A name
            // prefix without a separator is not evidence of the same owner.
            return !modelName.StartsWith("Avatar_", StringComparison.OrdinalIgnoreCase)
                || clipName.Length == modelName.Length || "_./- ".Contains(clipName[modelName.Length]);
        }

        /// <summary>Cheap ownership gate before opening a bundle; bone compatibility is checked afterwards.</summary>
        public bool MayOwnClip(string clipName, string container = "", bool linked = false)
        {
            if (hasModelIdentity && modelName.StartsWith("Avatar_", StringComparison.OrdinalIgnoreCase)
                && clipName.StartsWith(modelName + "_Cam_", StringComparison.OrdinalIgnoreCase) && !linked) return false;
            if (!requireIdentity || linked) return true;
            return hasModelIdentity && (HasNameIdentity(clipName)
                || clipName.EndsWith(modelName, StringComparison.OrdinalIgnoreCase)
                || container.Contains(modelDirectory, StringComparison.OrdinalIgnoreCase)
                || container.Contains(modelFile, StringComparison.OrdinalIgnoreCase))
                || characterFamily != null && (container.Contains(familyDirectory, StringComparison.OrdinalIgnoreCase)
                    || clipName.StartsWith(familyPrefix, StringComparison.OrdinalIgnoreCase));
        }
    }
}
