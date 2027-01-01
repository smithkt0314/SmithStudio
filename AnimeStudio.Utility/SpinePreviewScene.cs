using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading;
using Matrix = System.Numerics.Matrix4x4;
using Tint = System.Numerics.Vector4;

namespace AnimeStudio
{
    public sealed record SpinePreviewLayer(string Name, SpinePreviewAsset Asset, Matrix Transform, Tint Color,
        string Animation = null, string Skin = null);
    public sealed record SpinePreviewScene(string Name, SpinePreviewLayer[] Layers);

    public static class SpinePreviewSceneLoader
    {
        private sealed record Instance(MonoBehaviour Renderer, MonoBehaviour Data, Transform Transform, Transform Root);

        /// <summary>Find actual prefab instances and keep each root as a separate composition.</summary>
        public static SpinePreviewAsset Compose(AnimeStudio.Object selected, SpinePreviewAsset single, CancellationToken token = default)
        {
            var owner = SpineSkeletonExporter.ResolveSkeletonData(selected, token);
            if (owner == null) return single;
            var instances = new List<Instance>();
            foreach (var file in selected.assetsFile.assetsManager.assetsFileList.ToArray())
                foreach (var info in file.m_Objects)
                {
                    token.ThrowIfCancellationRequested();
                    if (info.classID != (int)ClassIDType.MonoBehaviour || info.serializedType?.m_Type?.m_Nodes
                        ?.Any(n => n.m_Name is "skeletonDataAsset" or "m_SkeletonDataAsset") != true) continue;
                    if (!file.TryGetObject(info.m_PathID, out var obj) || obj is not MonoBehaviour renderer || renderer.m_Enabled == 0
                        || !renderer.m_GameObject.TryGet(out var go)) continue;
                    var fields = JObject.FromObject(renderer.ToType());
                    var data = Resolve<MonoBehaviour>(renderer, fields["skeletonDataAsset"] ?? fields["m_SkeletonDataAsset"]);
                    var transform = GetTransform(go);
                    if (data == null || transform == null) continue;
                    var root = transform; var seen = new HashSet<Transform>();
                    while (root.m_Father.TryGet(out var parent) && seen.Add(root)) root = parent;
                    instances.Add(new(renderer, data, transform, root));
                }
            var roots = instances.Where(i => Same(i.Data, owner)).Select(i => i.Root).Distinct()
                .OrderByDescending(r => r.m_GameObject.TryGet(out var go) && (go.Name.Contains("CG", StringComparison.OrdinalIgnoreCase)
                    || go.Name.Contains("Movie", StringComparison.OrdinalIgnoreCase)))
                .ThenBy(r => r.m_GameObject.TryGet(out var go) ? go.Name : "", StringComparer.OrdinalIgnoreCase).ToArray();
            if (roots.Length == 0) return single;
            var assets = new Dictionary<MonoBehaviour, SpinePreviewAsset> { [owner] = single };
            var scenes = new List<SpinePreviewScene>();
            try
            {
                foreach (var root in roots)
                {
                    var byTransform = instances.Where(i => ReferenceEquals(i.Root, root)).GroupBy(i => i.Transform)
                        .ToDictionary(g => g.Key, g => g.ToArray());
                    var layers = new List<(SpinePreviewLayer Layer, int SortLayer, int SortOrder, int Sequence)>();
                    var visited = new HashSet<Transform>();
                    void Visit(Transform node, Matrix parent, bool isRoot)
                    {
                        token.ThrowIfCancellationRequested();
                        if (!visited.Add(node) || visited.Count > 10000) return;
                        if (!node.m_GameObject.TryGet(out var go)) return;
                        var goFields = JObject.FromObject(go.ToType());
                        if ((bool?)goFields["m_IsActive"] == false) return;
                        var q = node.m_LocalRotation;
                        var rotation = new System.Numerics.Quaternion(q.X, q.Y, q.Z, q.W);
                        if (rotation.LengthSquared() < .00001f) rotation = System.Numerics.Quaternion.Identity;
                        var local = Matrix.CreateScale(node.m_LocalScale.X, node.m_LocalScale.Y, node.m_LocalScale.Z)
                            * Matrix.CreateFromQuaternion(System.Numerics.Quaternion.Normalize(rotation))
                            * Matrix.CreateTranslation(node.m_LocalPosition.X, node.m_LocalPosition.Y, node.m_LocalPosition.Z);
                        var world = isRoot ? Matrix.Identity : local * parent;
                        if (byTransform.TryGetValue(node, out var atNode))
                            foreach (var instance in atNode)
                            {
                                var fields = JObject.FromObject(instance.Renderer.ToType());
                                if (!assets.TryGetValue(instance.Data, out var asset))
                                {
                                    asset = SpinePreviewLoader.TryLoad(instance.Data, null, null, null, token)
                                        ?? throw new InvalidDataException("Spine prefab 스켈레톤을 읽지 못했습니다: " + instance.Data.Name);
                                    assets.Add(instance.Data, asset);
                                    if (assets.Values.SelectMany(a => a.Pages).Select(p => p.Texture).Distinct().Sum(t => (long)(t.Pixels?.Length ?? 0)) > 96L * 1024 * 1024)
                                        throw new InvalidDataException("합성 Spine atlas의 디코딩 예산(96 MiB)을 넘었습니다.");
                                }
                                string animation = null;
                                int sortingLayer = 0, sortingOrder = 0;
                                foreach (var pointer in go.m_Components)
                                    if (pointer.TryGet(out var component))
                                    {
                                        if (component is Renderer renderer)
                                        {
                                            var sorting = JObject.FromObject(renderer.ToType());
                                            sortingLayer = (int?)sorting["m_SortingLayer"] ?? 0;
                                            sortingOrder = (int?)sorting["m_SortingOrder"] ?? 0;
                                        }
                                        if (component is MonoBehaviour animator && animator.serializedType?.m_Type?.m_Nodes?.Any(n => n.m_Name == "animationName") == true)
                                            animation = (string)JObject.FromObject(animator.ToType())["animationName"];
                                    }
                                // SkeletonGraphic uses Canvas reference pixels (100 by Unity default).
                                var meshScale = fields["m_RaycastTarget"] != null ? 100f * ((float?)fields["layoutScale"] ?? 1) : 1;
                                var flipX = (int?)fields["initialFlipX"] == 1 ? -1 : 1;
                                var flipY = (int?)fields["initialFlipY"] == 1 ? -1 : 1;
                                var transform = Matrix.CreateScale(meshScale * flipX, meshScale * flipY, 1) * world;
                                var tint = Color(fields["m_Color"]) * Color(fields["m_SkeletonColor"]);
                                layers.Add((new(go.Name, asset, transform, tint, animation, (string)fields["initialSkinName"]), sortingLayer, sortingOrder, layers.Count));
                            }
                        foreach (var pointer in node.m_Children) if (pointer.TryGet(out var child)) Visit(child, world, false);
                    }
                    Visit(root, Matrix.Identity, true);
                    if (layers.Count > 1)
                        scenes.Add(new(root.m_GameObject.TryGet(out var rootGo) ? rootGo.Name : "Prefab", layers
                            .OrderBy(l => l.SortLayer).ThenBy(l => l.SortOrder).ThenBy(l => l.Sequence).Select(l => l.Layer).ToArray()));
                }
                if (scenes.Count == 0) { foreach (var a in assets.Values.Where(a => !ReferenceEquals(a, single))) a.Dispose(); return single; }
                scenes.Add(new("Single: " + single.Name, new[] { new SpinePreviewLayer(single.Name, single, Matrix.Identity, Tint.One) }));
                return new SpinePreviewAsset { Name = single.Name, Version = single.Version, ReaderVersion = single.ReaderVersion, Source = single.Source, Data = single.Data, Data38 = single.Data38,
                    SceneAssets = assets.Values.ToArray(), Scenes = scenes.ToArray(), Pages = assets.Values.SelectMany(a => a.Pages).Distinct().ToArray() };
            }
            catch { foreach (var a in assets.Values.Where(a => !ReferenceEquals(a, single))) a.Dispose(); throw; }
        }
        private static Tint Color(JToken c) => c == null ? Tint.One : new((float?)c["r"] ?? 1, (float?)c["g"] ?? 1, (float?)c["b"] ?? 1, (float?)c["a"] ?? 1);
        private static Transform GetTransform(GameObject go)
        {
            foreach (var p in go.m_Components) if (p.TryGet(out var c) && c is Transform t) return t;
            return null;
        }
        private static bool Same(AnimeStudio.Object a, AnimeStudio.Object b) => a.m_PathID == b.m_PathID && ReferenceEquals(a.assetsFile, b.assetsFile);
        private static T Resolve<T>(AnimeStudio.Object owner, JToken p) where T : AnimeStudio.Object => p?["m_FileID"] != null && p["m_PathID"] != null
            && new PPtr<T>((int)p["m_FileID"], (long)p["m_PathID"], owner.assetsFile).TryGet(out var v) ? v : null;
    }
}
