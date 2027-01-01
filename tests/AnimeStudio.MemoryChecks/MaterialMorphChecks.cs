using AnimeStudio;
using NVector = System.Numerics.Vector3;

static class MaterialMorphChecks
{
    internal static void Run(Action<bool, string> check)
    {
        var opaque = PreviewMaterial.Read("Body", "PGR/Character", new[] { KeyValuePair.Create("_AlbedoColor", new Color(.5f, .6f, .7f, 1)) },
            new[] { KeyValuePair.Create("_FirstShadow", .51f), KeyValuePair.Create("_Cutoff", .5f), KeyValuePair.Create("_EmissionIntensity", 2f) }, Array.Empty<string>());
        check(opaque.Toon && !opaque.Transparent && opaque.Cutoff < 0 && opaque.BaseColor.R == .5f, "Material profile: toon properties and opaque alpha do not imply alpha test");
        var alpha = PreviewMaterial.Read("Alpha", "PGR/Character", Array.Empty<KeyValuePair<string, Color>>(), new[] {
            KeyValuePair.Create("_SrcBlend", 5f), KeyValuePair.Create("_DstBlend", 10f), KeyValuePair.Create("_ZWrite", 0f), KeyValuePair.Create("_Cull", 0f) }, Array.Empty<string>());
        check(alpha.Transparent && !alpha.DepthWrite && alpha.Cull == 0 && alpha.RenderQueue == 3000, "Material profile preserves blending, depth-write and double-sided rendering");
        var cutout = PreviewMaterial.Read("Hair", "Cutout", Array.Empty<KeyValuePair<string, Color>>(), Array.Empty<KeyValuePair<string, float>>(), new[] { "_ALPHATEST_ON" });
        check(!cutout.Transparent && cutout.Cutoff == .5f, "Cutout profile is distinct from alpha blending");

        var root = new ImportedFrame { Name = "Model", LocalScale = Vector3.One, LocalRotation = Quaternion.Zero };
        var bone = new ImportedFrame { Name = "Bone", LocalPosition = new(1, 0, 0), LocalScale = Vector3.One, LocalRotation = Quaternion.Zero };
        root.AddChild(bone);
        var mesh = new ImportedMesh { Path = root.Path, hasTangent = true, VertexList = new() {
            new ImportedVertex { Vertex = new(2, 0, 0), Normal = new(0, 1, 0), Tangent = new(1,0,0,-1), Weights = new[] { 1f }, BoneIndices = new[] { 0 } } },
            BoneList = new() { new ImportedBone { Path = bone.Path, Matrix = new Matrix4x4(new float[] { 1,0,0,-1, 0,1,0,0, 0,0,1,0, 0,0,0,1 }) } } };
        ImportedMorphKeyframe Frame(float weight, Vector3 position, Vector3 normal) => new() { Weight = weight, hasNormals = true, hasTangents = true,
            VertexList = new() { new ImportedMorphVertex { Index = 0, Vertex = new() { Vertex = position, Normal = normal, Tangent = new(0,0,.3f,0) } } } };
        var model = new TestImported { RootFrame = root, MeshList = new() { mesh } };
        model.MorphList.Add(new() { Path = root.Path, Channels = new() {
            new ImportedMorphChannel { Name = "Smile", DefaultWeight = 25, KeyframeList = new() { Frame(100, new(2,3,0), new(1,0,0)), Frame(50, new(2,1,0), new(.5f,0,0)) } },
            new ImportedMorphChannel { Name = "Depth", KeyframeList = new() { Frame(100, new(2,0,1), Vector3.Zero) } } } });
        var skeleton = new AnimationSkeleton(root, "Model", morphs: model.MorphList);
        check(skeleton.Matches(new(Array.Empty<uint>(), Array.Empty<string>(), Morphs: new[] { new MorphClipBinding(0, AnimationSkeleton.HashPath("blendShape.Smile")) }), "FaceOnly"),
            "Morph-only compatible clips can be discovered without a Controller");
        check(!skeleton.Matches(new(Array.Empty<uint>(), Array.Empty<string>(), Morphs: new[] { new MorphClipBinding(0, AnimationSkeleton.HashPath("blendShape.Other")) }), "FaceOnly"),
            "Unknown morph channels are excluded from automatic matches");
        var player = new ModelAnimationPlayer(model);
        void Near(NVector actual, NVector expected, string message) => check(NVector.Distance(actual, expected) < .0001f, message + ": " + actual);
        Near(player.Positions[0], new(2,.5f,0), "Renderer default morph weight and in-between frame interpolation");
        check(player.Tangents[0].Z > .1f, "Morph tangent deltas are applied before skinning");
        player.SetMorphWeight(0, 100); player.SetMorphWeight(1, 50); player.Sample(0);
        Near(player.Positions[0], new(2,3,.5f), "Sparse morph channels accumulate before skinning");
        Near(player.Normals[0], NVector.Normalize(new(1,1,0)), "Morph normal deltas accumulate on base normals");
        player.SetMorphWeight(1, 0); player.SetMorphWeight(0, 200); player.Sample(0);
        Near(player.Positions[0], new(2,7,0), "Morph extrapolation beyond the last in-between frame");
        player.SetMorphWeight(0, -50); player.Sample(0);
        Near(player.Positions[0], new(2,-1,0), "Negative morph weights extrapolate from neutral");
        var shape = new ImportedBlendShape { ChannelName = "Smile", Keyframes = new() { new(0,0), new(2,100) } };
        var track = new ImportedAnimationKeyframedTrack { Path = root.Path, BlendShape = shape };
        player.ResetMorphWeights();
        player.SetAnimation(new() { Name = "FaceOnly", TrackList = new() { track } }); player.Sample(1);
        check(player.MatchedTracks == 0 && player.MatchedMorphTracks == 1 && player.Duration == 2, "BlendShape-only clips have a valid timeline");
        Near(player.Positions[0], new(2,1,0), "Animation BlendShape curve samples the matching mesh/channel");
        player.SetMorphWeight(0, 100); player.Sample(1);
        Near(player.Positions[0], new(2,3,0), "Manual override takes precedence over the animation curve");
        player.SetMorphWeight(0, null); player.Sample(1);
        Near(player.Positions[0], new(2,1,0), "Clearing override restores animated weights");
        var rotate = new ImportedAnimationKeyframedTrack { Path = bone.Path };
        rotate.Rotations.Add(new(0, new(0,0,MathF.Sqrt(.5f),MathF.Sqrt(.5f))));
        player.SetAnimation(new() { Name = "SkinAndMorph", TrackList = new() { rotate, track } });
        player.SetMorphWeight(0, 100); player.Sample(0);
        Near(player.Positions[0], new(-2,1,0), "Morph deformation is transformed by the animated bone");
        var tangent = player.Tangents[0];
        var tangentDirection = new NVector(tangent.X,tangent.Y,tangent.Z);
        check(Math.Abs(tangentDirection.Length()-1)<.0001f && Math.Abs(NVector.Dot(tangentDirection,player.Normals[0]))<.0001f && tangent.W==-1,
            "Animated tangents remain unit length, perpendicular to morphed normals and preserve handedness");
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++) player.Sample(i / 1000f);
        check(GC.GetAllocatedBytesForCurrentThread() - before < 1024, "Morph playback reuses scratch/output arrays without per-frame allocation");
        Console.WriteLine("PASS: material shader profiles/render states; morph defaults, in-betweens, extrapolation, normals, animation/overrides, skin order and allocation-free sampling");
    }
}
