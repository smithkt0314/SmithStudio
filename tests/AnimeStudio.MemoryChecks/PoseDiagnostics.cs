using AnimeStudio;
using System.Text.Json;
using NMatrix = System.Numerics.Matrix4x4;
using NVector = System.Numerics.Vector3;
using NQuaternion = System.Numerics.Quaternion;

static class PoseDiagnostics
{
    internal static void Run(ModelConverter model, ImportedKeyframedAnimation clip)
    {
        var frames = new List<ImportedFrame>();
        var parents = new List<int>();
        void Add(ImportedFrame f, int parent)
        {
            var index = frames.Count;
            frames.Add(f); parents.Add(parent);
            for (int i = 0; i < f.Count; i++) Add(f[i], index);
        }
        Add(model.RootFrame, -1);
        var worlds = new NMatrix[frames.Count];
        for (int i = 0; i < frames.Count; i++)
        {
            var f = frames[i]; var q = f.LocalRotation;
            var local = NMatrix.CreateScale(V(f.LocalScale)) * NMatrix.CreateFromQuaternion(new(q.X, q.Y, q.Z, q.W)) * NMatrix.CreateTranslation(V(f.LocalPosition));
            worlds[i] = parents[i] < 0 ? local : local * worlds[parents[i]];
        }
        var player = new ModelAnimationPlayer(model);
        var initial = player.Positions.ToArray();
        var folder = Path.GetFullPath("artifacts/animation-pose");
        Directory.CreateDirectory(folder);
        void Bounds(string label, NVector[] vertices)
        {
            var min = vertices.Aggregate(new NVector(float.PositiveInfinity), NVector.Min);
            var max = vertices.Aggregate(new NVector(float.NegativeInfinity), NVector.Max);
            Console.WriteLine($"POSE BOUNDS {label} min={min} max={max} size={max-min}");
        }
        Bounds("rest", initial);
        var vertexOffset = 0;
        for (int i = 0; i < model.MeshList.Count; i++)
        {
            var mesh = model.MeshList[i];
            var frame = frames.FindIndex(f => f.Path == mesh.Path);
            var expected = frame < 0 ? NMatrix.Identity : worlds[frame];
            float maxError = 0;
            foreach (var bone in mesh.BoneList ?? new())
            {
                var boneFrame = frames.FindIndex(f => f.Path == bone.Path);
                if (boneFrame < 0) continue;
                var actual = M(bone.Matrix) * worlds[boneFrame];
                maxError = Math.Max(maxError, Error(actual, expected));
            }
            Console.WriteLine($"POSE MESH {mesh.Path} vertices={mesh.VertexList.Count} bones={mesh.BoneList?.Count} bindRestMaxError={maxError}");
            if (model.RootFrame.Name == "R3KalieninaMd010031" && (mesh.Path.EndsWith("Eye") || mesh.Path.EndsWith("Face") || mesh.Path.EndsWith("Body")))
            {
                float vertexError = 0;
                for (int j = 0; j < mesh.VertexList.Count; j++)
                    vertexError = Math.Max(vertexError, NVector.Distance(initial[vertexOffset + j], NVector.Transform(V(mesh.VertexList[j].Vertex), expected)));
                if (vertexError > 0.0001f) throw new Exception($"Real bind-pose vertex reconstruction failed: {mesh.Path}: {vertexError}");
                Console.WriteLine($"PASS: REAL BIND RECONSTRUCTION {mesh.Path}: maxVertexError={vertexError}");
            }
            vertexOffset += mesh.VertexList.Count;
        }
        if (!player.TrySetAnimation(clip, out var reason)) throw new Exception(reason);
        Bounds("time0", player.Positions);
        player.Sample(player.Duration / 2);
        Bounds("timeHalf", player.Positions);
        for (int sample = 0; sample <= 32; sample++)
        {
            player.Sample(player.Duration * sample / 32);
            if (player.Positions.Any(p => !float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z)))
                throw new Exception("Nonfinite animated vertex");
            var offset = 0;
            foreach (var mesh in model.MeshList)
            {
                if (mesh.BoneList?.Count == 1)
                {
                    var a = mesh.VertexList[0];
                    var far = Enumerable.Range(0, mesh.VertexList.Count).MaxBy(i => NVector.DistanceSquared(V(a.Vertex), V(mesh.VertexList[i].Vertex)));
                    var sourceDistance = NVector.Distance(V(a.Vertex), V(mesh.VertexList[far].Vertex));
                    var skinnedDistance = NVector.Distance(player.Positions[offset], player.Positions[offset + far]);
                    if (Math.Abs(sourceDistance - skinnedDistance) > 0.001f)
                        throw new Exception($"Rigid bone mesh distorted: {mesh.Path}: {sourceDistance} -> {skinnedDistance}");
                }
                offset += mesh.VertexList.Count;
            }
        }
        Console.WriteLine("PASS: 33 real animation poses finite; single-bone meshes retain their shape");
        var dto = new {
            Frames = frames.Select((f,i) => new {f.Path, Parent=parents[i], f.LocalPosition,f.LocalRotation,f.LocalScale}),
            Meshes = model.MeshList.Select(m => new {m.Path, Bones=m.BoneList, Vertices=m.VertexList.Select(v=>new {v.Vertex,v.Normal,v.Weights,v.BoneIndices})}),
            Animation = clip
        };
        File.WriteAllText(Path.Combine(folder, clip.Name + ".json"), JsonSerializer.Serialize(dto, new JsonSerializerOptions { IncludeFields=true, WriteIndented=true }));
        Console.WriteLine($"POSE DUMP {clip.Name}: bound={player.MatchedTracks} unmatched={player.UnmatchedTracks} duration={player.Duration}");
    }
    static NVector V(Vector3 v) => new(v.X,v.Y,v.Z);
    static NMatrix M(Matrix4x4 m) => new(m.M00,m.M01,m.M02,m.M03,m.M10,m.M11,m.M12,m.M13,m.M20,m.M21,m.M22,m.M23,m.M30,m.M31,m.M32,m.M33);
    static float Error(NMatrix a, NMatrix b)
    {
        var sum=0f;
        for(int i=0;i<4;i++) for(int j=0;j<4;j++) sum=Math.Max(sum,Math.Abs(a[i,j]-b[i,j]));
        return sum;
    }
}
