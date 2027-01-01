using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using ACLLibs;

namespace AnimeStudio
{
    public class ModelConverter : IImported
    {
        public ImportedFrame RootFrame { get; protected set; }
        public List<ImportedMesh> MeshList { get; protected set; } = new List<ImportedMesh>();
        public List<ImportedMaterial> MaterialList { get; protected set; } = new List<ImportedMaterial>();
        public List<ImportedTexture> TextureList { get; protected set; } = new List<ImportedTexture>();
        public List<ImportedKeyframedAnimation> AnimationList { get; protected set; } = new List<ImportedKeyframedAnimation>();
        public List<ImportedMorph> MorphList { get; protected set; } = new List<ImportedMorph>();

        private Options options;
        private Avatar avatar;
        private HashSet<AnimationClip> animationClipHashSet = new HashSet<AnimationClip>();
        private Dictionary<AnimationClip, string> boundAnimationPathDic = new Dictionary<AnimationClip, string>();
        private Dictionary<uint, string> bonePathHash = new Dictionary<uint, string>();
        private Dictionary<Texture2D, string> textureNameDictionary = new Dictionary<Texture2D, string>();
        private Dictionary<Transform, ImportedFrame> transformDictionary = new Dictionary<Transform, ImportedFrame>();
        Dictionary<uint, string> morphChannelNames = new Dictionary<uint, string>();
        private readonly PreviewTextureCache previewTextures = new();
        private readonly OriginalPreviewShaderCache previewShaders = new();
        private readonly Dictionary<Material, ImportedMaterial> previewMaterials = new();
        private readonly Dictionary<(SerializedFile, string), Material> placeholderMaterials = new();

        public AnimationSkeleton CreatePreviewSkeleton(string modelName)
        {
            // Export searches still own their source Avatar; preview searches
            // run after DetachPreviewSources. Both need the same hash aliases.
            if (avatar != null)
                foreach (var pair in avatar.m_TOS) bonePathHash.TryAdd(pair.Key, pair.Value);
            return new(RootFrame,
                options.game.Type.IsZZZGroup() ? System.Text.RegularExpressions.Regex.Replace(modelName, @"_(Model|MainCity|NPC|Transform)$", "") : modelName,
                bonePathHash, MorphList, morphChannelNames,
                options.game.Type.IsZZZGroup() || options.game.Type is GameType.PGR_CN_JP_TW or GameType.PGR_GLB_KR,
                allowMissingBindings: options.game.Type == GameType.YiRenZhiXia,
                matchActorIdentity: options.game.Type == GameType.YiRenZhiXia);
        }

        public bool AllowPartialAnimationTracks => options.game.Type == GameType.YiRenZhiXia;

        /// <summary>Keep converted geometry and binding names, release source Unity objects.</summary>
        public void DetachPreviewSources()
        {
            if (avatar != null)
                foreach (var pair in avatar.m_TOS) bonePathHash.TryAdd(pair.Key, pair.Value);
            avatar = null;
            transformDictionary.Clear();
            textureNameDictionary.Clear();
            boundAnimationPathDic.Clear();
            animationClipHashSet.Clear();
            AnimationList.Clear();
            options.materials?.Clear();
            previewTextures.Detach();
            previewShaders.Detach();
            previewMaterials.Clear();
            if (!options.previewMaterials) MaterialList.Clear();
            TextureList.Clear();
        }

        /// <summary>Decode only the requested clip against this model's bone hashes.</summary>
        public ImportedKeyframedAnimation ConvertPreviewAnimation(AnimationClip clip)
        {
            AnimationList.Clear();
            animationClipHashSet.Clear();
            animationClipHashSet.Add(clip);
            try
            {
                ConvertAnimations();
                var animation = AnimationList.Single();
                if (!animation.TrackList.Any(t => t.Translations.Count + t.Rotations.Count + t.EulerRotations.Count + t.Scalings.Count > 0))
                    animation.PreviewUnsupportedReason = clip.m_ClipBindingConstant?.genericBindings?.Any(b => b.typeID == ClassIDType.Animator) == true
                        ? "이 클립은 Animator/Humanoid 곡선을 사용하지만 재생 가능한 Transform 본 키가 없습니다. Humanoid 리타겟팅은 아직 지원하지 않습니다."
                        : "이 클립에는 재생 가능한 Transform 본 키가 없습니다. 재질·효과·기타 속성 곡선만 있는 클립은 현재 재생하지 못합니다.";
                return animation;
            }
            finally { animationClipHashSet.Clear(); AnimationList.Clear(); }
        }

        public ModelConverter(GameObject m_GameObject, Options options, AnimationClip[] animationList = null)
        {
            this.options = options;

            if (m_GameObject.m_Animator != null)
            {
                InitWithAnimator(m_GameObject.m_Animator);
                if (animationList == null && this.options.collectAnimations)
                {
                    CollectAnimationClip(m_GameObject.m_Animator);
                }
            }
            else
            {
                InitWithGameObject(m_GameObject);
            }
            if (animationList != null)
            {
                foreach (var animationClip in animationList)
                {
                    animationClipHashSet.Add(animationClip);
                }
            }
            ConvertAnimations();
        }

        public ModelConverter(string rootName, List<GameObject> m_GameObjects, Options options, AnimationClip[] animationList = null)
        {
            this.options = options;

            RootFrame = CreateFrame(rootName, Vector3.Zero, new Quaternion(0, 0, 0, 0), Vector3.One);
            foreach (var m_GameObject in m_GameObjects)
            {
                if (m_GameObject.m_Animator != null && animationList == null && this.options.collectAnimations)
                {
                    CollectAnimationClip(m_GameObject.m_Animator);
                }

                var m_Transform = m_GameObject.m_Transform;
                ConvertTransforms(m_Transform, RootFrame);
                CreateBonePathHash(m_Transform);
            }
            foreach (var m_GameObject in m_GameObjects)
            {
                var m_Transform = m_GameObject.m_Transform;
                ConvertMeshRenderer(m_Transform);
            }
            if (animationList != null)
            {
                foreach (var animationClip in animationList)
                {
                    animationClipHashSet.Add(animationClip);
                }
            }
            ConvertAnimations();
        }

        public ModelConverter(Animator m_Animator, Options options, AnimationClip[] animationList = null)
        {
            this.options = options;

            InitWithAnimator(m_Animator);
            if (animationList == null && this.options.collectAnimations)
            {
                CollectAnimationClip(m_Animator);
            }
            else
            {
                if (animationList != null)
                {
                foreach (var animationClip in animationList)
                {
                    animationClipHashSet.Add(animationClip);
                }
            }
            }
            ConvertAnimations();
        }

        private void InitWithAnimator(Animator m_Animator)
        {
            m_Animator.assetsFile?.assetsManager?.EnsureAnimatorAvatarLoaded(m_Animator);
            if (m_Animator.m_Avatar.TryGet(out var m_Avatar))
                avatar = m_Avatar;

            m_Animator.m_GameObject.TryGet(out var m_GameObject);
            InitWithGameObject(m_GameObject, m_Animator.m_HasTransformHierarchy);
            bonePathHash[0] = GetTransformPath(m_GameObject.m_Transform);
            if (avatar != null && !string.IsNullOrEmpty(bonePathHash[0]))
            {
                // Avatar and clip paths are relative to the avatar root, while the
                // prefab may keep extra ancestor transforms above the Animator object.
                // Map those hashes to the real frame paths so clip search and playback
                // resolve the same bones.
                var animatorPath = bonePathHash[0];
                foreach (var pair in avatar.m_TOS)
                {
                    if (string.IsNullOrEmpty(pair.Value)) continue;
                    var frame = RootFrame?.FindFrameByPath(animatorPath + "/" + pair.Value);
                    if (frame != null)
                        bonePathHash[pair.Key] = frame.Path;
                }
            }
        }

        private void InitWithGameObject(GameObject m_GameObject, bool hasTransformHierarchy = true)
        {
            var m_Transform = m_GameObject.m_Transform;
            if (!hasTransformHierarchy)
            {
                ConvertTransforms(m_Transform, null);
                DeoptimizeTransformHierarchy();
            }
            else
            {
                var frameList = new List<ImportedFrame>();
                var tempTransform = m_Transform;
                while (tempTransform.m_Father.TryGet(out var m_Father))
                {
                    frameList.Add(ConvertTransform(m_Father));
                    tempTransform = m_Father;
                }
                if (frameList.Count > 0)
                {
                    RootFrame = frameList[frameList.Count - 1];
                    for (var i = frameList.Count - 2; i >= 0; i--)
                    {
                        var frame = frameList[i];
                        var parent = frameList[i + 1];
                        parent.AddChild(frame);
                    }
                    ConvertTransforms(m_Transform, frameList[0]);
                }
                else
                {
                    ConvertTransforms(m_Transform, null);
                }

                CreateBonePathHash(m_Transform);
            }

            ConvertMeshRenderer(m_Transform);
        }

        private void ConvertMeshRenderer(Transform m_Transform)
        {
            m_Transform.m_GameObject.TryGet(out var m_GameObject);
            if (options.previewActiveOnly && m_GameObject.ToType()?["m_IsActive"] is false) return;

            if (m_GameObject.m_MeshRenderer != null)
            {
                ConvertMeshRenderer(m_GameObject.m_MeshRenderer);
            }

            if (m_GameObject.m_SkinnedMeshRenderer != null)
            {
                ConvertMeshRenderer(m_GameObject.m_SkinnedMeshRenderer);
            }

            if (m_GameObject.m_Animation != null)
            {
                foreach (var animation in m_GameObject.m_Animation.m_Animations)
                {
                    if (animation.TryGet(out var animationClip))
                    {
                        if (!boundAnimationPathDic.ContainsKey(animationClip))
                        {
                            boundAnimationPathDic.Add(animationClip, GetTransformPath(m_Transform));
                        }
                        animationClipHashSet.Add(animationClip);
                    }
                }
            }

            foreach (var pptr in m_Transform.m_Children)
            {
                if (pptr.TryGet(out var child))
                    ConvertMeshRenderer(child);
            }
        }

        private void CollectAnimationClip(Animator m_Animator)
        {
            if (m_Animator.m_Controller.TryGet(out var m_Controller))
            {
                switch (m_Controller)
                {
                    case AnimatorOverrideController m_AnimatorOverrideController:
                        {
                            if (m_AnimatorOverrideController.m_Controller.TryGet<AnimatorController>(out var m_AnimatorController))
                            {
                                foreach (var pptr in m_AnimatorController.m_AnimationClips)
                                {
                                    if (pptr.TryGet(out var m_AnimationClip))
                                    {
                                        animationClipHashSet.Add(m_AnimationClip);
                                    }
                                }
                            }
                            break;
                        }

                    case AnimatorController m_AnimatorController:
                        {
                            foreach (var pptr in m_AnimatorController.m_AnimationClips)
                            {
                                if (pptr.TryGet(out var m_AnimationClip))
                                {
                                    animationClipHashSet.Add(m_AnimationClip);
                                }
                            }
                            break;
                        }
                }
            }
        }

        private ImportedFrame ConvertTransform(Transform trans)
        {
            var frame = new ImportedFrame(trans.m_Children.Count);
            transformDictionary.Add(trans, frame);
            trans.m_GameObject.TryGet(out var m_GameObject);
            frame.Name = m_GameObject.m_Name;
            SetFrame(frame, trans.m_LocalPosition, trans.m_LocalRotation, trans.m_LocalScale);
            return frame;
        }

        private static ImportedFrame CreateFrame(string name, Vector3 t, Quaternion q, Vector3 s)
        {
            var frame = new ImportedFrame();
            frame.Name = name;
            SetFrame(frame, t, q, s);
            return frame;
        }

        private static void SetFrame(ImportedFrame frame, Vector3 t, Quaternion q, Vector3 s)
        {
            frame.LocalPosition = new Vector3(-t.X, t.Y, t.Z);
            frame.LocalRotation = new Quaternion(q.X, -q.Y, -q.Z, q.W);
            frame.LocalScale = s;
        }

        private void ConvertTransforms(Transform trans, ImportedFrame parent)
        {
            var frame = ConvertTransform(trans);
            if (parent == null)
            {
                RootFrame = frame;
            }
            else
            {
                parent.AddChild(frame);
            }
            foreach (var pptr in trans.m_Children)
            {
                if (pptr.TryGet(out var child))
                    ConvertTransforms(child, frame);
            }
        }

        private void ConvertMeshRenderer(Renderer meshR)
        {
            if (options.previewActiveOnly && meshR.ToType()?["m_Enabled"] is false) return;
            var mesh = GetMesh(meshR);
            if (mesh == null)
                return;
            var iMesh = new ImportedMesh();
            meshR.m_GameObject.TryGet(out var m_GameObject2);
            iMesh.Path = GetTransformPath(m_GameObject2.m_Transform);
            iMesh.SubmeshList = new List<ImportedSubmesh>();
            var subHashSet = new HashSet<int>();
            var combine = false;
            int firstSubMesh = 0;
            if (meshR.m_StaticBatchInfo?.subMeshCount > 0)
            {
                firstSubMesh = meshR.m_StaticBatchInfo.firstSubMesh;
                var finalSubMesh = meshR.m_StaticBatchInfo.firstSubMesh + meshR.m_StaticBatchInfo.subMeshCount;
                for (int i = meshR.m_StaticBatchInfo.firstSubMesh; i < finalSubMesh; i++)
                {
                    subHashSet.Add(i);
                }
                combine = true;
            }
            else if (meshR.m_SubsetIndices?.Length > 0)
            {
                firstSubMesh = (int)meshR.m_SubsetIndices.Min(x => x);
                foreach (var index in meshR.m_SubsetIndices)
                {
                    subHashSet.Add((int)index);
                }
                combine = true;
            }

            iMesh.hasNormal = mesh.m_Normals?.Length > 0;
            iMesh.hasUV = new bool[8];
            iMesh.uvType = new int[8];
            for (int uv = 0; uv < 8; uv++)
            {
                var key = $"UV{uv}";
                iMesh.hasUV[uv] = mesh.GetUV(uv)?.Length > 0 && options.uvs[key].Item1;
                iMesh.uvType[uv] = options.uvs[key].Item2;
            }
            iMesh.hasTangent = mesh.m_Tangents != null && mesh.m_Tangents.Length == mesh.m_VertexCount * 4;
            iMesh.hasColor = mesh.m_Colors?.Length > 0;

            int firstFace = 0;
            for (int i = 0; i < mesh.m_SubMeshes.Count; i++)
            {
                int numFaces = (int)mesh.m_SubMeshes[i].indexCount / 3;
                if (subHashSet.Count > 0 && !subHashSet.Contains(i))
                {
                    firstFace += numFaces;
                    continue;
                }
                var submesh = mesh.m_SubMeshes[i];
                var iSubmesh = new ImportedSubmesh();
                Material mat = null;
                if (i - firstSubMesh < meshR.m_Materials.Count)
                {
                    if (meshR.m_Materials[i - firstSubMesh].TryGet(out var m_Material))
                    {
                        mat = m_Material;
                    }
                }
                if (mat != null) mat = ResolvePlaceholderMaterial(mat, meshR, mesh);
                ImportedMaterial iMat = ConvertMaterial(mat);
                iSubmesh.Material = iMat.Name;
                iSubmesh.BaseVertex = (int)mesh.m_SubMeshes[i].firstVertex;

                //Face
                iSubmesh.FaceList = new List<ImportedFace>(numFaces);
                var end = firstFace + numFaces;
                for (int f = firstFace; f < end; f++)
                {
                    var face = new ImportedFace();
                    face.VertexIndices = new int[3];
                    face.VertexIndices[0] = (int)(mesh.m_Indices[f * 3 + 2] - submesh.firstVertex);
                    face.VertexIndices[1] = (int)(mesh.m_Indices[f * 3 + 1] - submesh.firstVertex);
                    face.VertexIndices[2] = (int)(mesh.m_Indices[f * 3] - submesh.firstVertex);
                    iSubmesh.FaceList.Add(face);
                }
                firstFace = end;

                iMesh.SubmeshList.Add(iSubmesh);
            }

            // Shared vertex list
            iMesh.VertexList = new List<ImportedVertex>((int)mesh.m_VertexCount);
            for (var j = 0; j < mesh.m_VertexCount; j++)
            {
                var iVertex = new ImportedVertex();
                //Vertices
                int c = 3;
                if (mesh.m_Vertices.Length == mesh.m_VertexCount * 4)
                {
                    c = 4;
                }
                iVertex.Vertex = new Vector3(-mesh.m_Vertices[j * c], mesh.m_Vertices[j * c + 1], mesh.m_Vertices[j * c + 2]);
                //Normals
                if (iMesh.hasNormal)
                {
                    if (mesh.m_Normals.Length == mesh.m_VertexCount * 3)
                    {
                        c = 3;
                    }
                    else if (mesh.m_Normals.Length == mesh.m_VertexCount * 4)
                    {
                        c = 4;
                    }
                    iVertex.Normal = new Vector3(-mesh.m_Normals[j * c], mesh.m_Normals[j * c + 1], mesh.m_Normals[j * c + 2]);
                }
                //UV
                iVertex.UV = new float[8][];
                for (int uv = 0; uv < 8; uv++)
                {
                    if (iMesh.hasUV[uv])
                    {
                        c = 4;
                        var m_UV = mesh.GetUV(uv);
                        if (m_UV.Length == mesh.m_VertexCount * 2)
                        {
                            c = 2;
                        }
                        else if (m_UV.Length == mesh.m_VertexCount * 3)
                        {
                            c = 3;
                        }
                        iVertex.UV[uv] = new[] { m_UV[j * c], m_UV[j * c + 1] };
                    }
                }
                //Tangent
                if (iMesh.hasTangent)
                {
                    iVertex.Tangent = new Vector4(-mesh.m_Tangents[j * 4], mesh.m_Tangents[j * 4 + 1], mesh.m_Tangents[j * 4 + 2], mesh.m_Tangents[j * 4 + 3]);
                }
                //Colors
                if (iMesh.hasColor)
                {
                    if (mesh.m_Colors.Length == mesh.m_VertexCount * 3)
                    {
                        iVertex.Color = new Color(mesh.m_Colors[j * 3], mesh.m_Colors[j * 3 + 1], mesh.m_Colors[j * 3 + 2], 1.0f);
                    }
                    else
                    {
                        iVertex.Color = new Color(mesh.m_Colors[j * 4], mesh.m_Colors[j * 4 + 1], mesh.m_Colors[j * 4 + 2], mesh.m_Colors[j * 4 + 3]);
                    }
                }
                //BoneInfluence
                if (mesh.m_Skin?.Count > 0)
                {
                    var inf = mesh.m_Skin[j];
                    iVertex.BoneIndices = new int[4];
                    iVertex.Weights = new float[4];
                    for (var k = 0; k < 4; k++)
                    {
                        iVertex.BoneIndices[k] = inf.boneIndex[k];
                        iVertex.Weights[k] = inf.weight[k];
                    }
                }
                iMesh.VertexList.Add(iVertex);
            }

            if (meshR is SkinnedMeshRenderer sMesh)
            {
                //Bone
                /*
                 * 0 - None
                 * 1 - m_Bones
                 * 2 - m_BoneNameHashes
                 */
                var boneType = 0;
                if (sMesh.m_Bones.Count > 0)
                {
                    if (sMesh.m_Bones.Count == mesh.m_BindPose.Length)
                    {
                        var verifiedBoneCount = sMesh.m_Bones.Count(x => x.TryGet(out _));
                        if (verifiedBoneCount > 0)
                        {
                            boneType = 1;
                        }
                        if (verifiedBoneCount != sMesh.m_Bones.Count)
                        {
                            //尝试使用m_BoneNameHashes 4.3 and up
                            if (mesh.m_BindPose.Length > 0 && (mesh.m_BindPose.Length == mesh.m_BoneNameHashes?.Length))
                            {
                                //有效bone数量是否大于SkinnedMeshRenderer
                                var verifiedBoneCount2 = mesh.m_BoneNameHashes.Count(x => FixBonePath(GetPathFromHash(x)) != null);
                                if (verifiedBoneCount2 > verifiedBoneCount)
                                {
                                    boneType = 2;
                                }
                            }
                        }
                    }
                }
                if (boneType == 0)
                {
                    //尝试使用m_BoneNameHashes 4.3 and up
                    if (mesh.m_BindPose.Length > 0 && (mesh.m_BindPose.Length == mesh.m_BoneNameHashes?.Length))
                    {
                        var verifiedBoneCount = mesh.m_BoneNameHashes.Count(x => FixBonePath(GetPathFromHash(x)) != null);
                        if (verifiedBoneCount > 0)
                        {
                            boneType = 2;
                        }
                    }
                }

                if (boneType == 1)
                {
                    var boneCount = sMesh.m_Bones.Count;
                    iMesh.BoneList = new List<ImportedBone>(boneCount);
                    for (int i = 0; i < boneCount; i++)
                    {
                        var bone = new ImportedBone();
                        if (sMesh.m_Bones[i].TryGet(out var m_Transform))
                        {
                            bone.Path = GetTransformPath(m_Transform);
                        }
                        var convert = Matrix4x4.Scale(new Vector3(-1, 1, 1));
                        bone.Matrix = convert * mesh.m_BindPose[i] * convert;
                        iMesh.BoneList.Add(bone);
                    }
                }
                else if (boneType == 2)
                {
                    var boneCount = mesh.m_BindPose.Length;
                    iMesh.BoneList = new List<ImportedBone>(boneCount);
                    for (int i = 0; i < boneCount; i++)
                    {
                        var bone = new ImportedBone();
                        var boneHash = mesh.m_BoneNameHashes[i];
                        var path = GetPathFromHash(boneHash);
                        bone.Path = FixBonePath(path);
                        var convert = Matrix4x4.Scale(new Vector3(-1, 1, 1));
                        bone.Matrix = convert * mesh.m_BindPose[i] * convert;
                        iMesh.BoneList.Add(bone);
                    }
                }

                //Morphs
                if (mesh.m_Shapes?.channels?.Count > 0)
                {
                    var morph = new ImportedMorph();
                    MorphList.Add(morph);
                    morph.Path = iMesh.Path;
                    morph.Channels = new List<ImportedMorphChannel>(mesh.m_Shapes.channels.Count);
                    for (int i = 0; i < mesh.m_Shapes.channels.Count; i++)
                    {
                        var channel = new ImportedMorphChannel();
                        morph.Channels.Add(channel);
                        var shapeChannel = mesh.m_Shapes.channels[i];

                        var blendShapeName = "blendShape." + shapeChannel.name;
                        var crc = new SevenZip.CRC();
                        var bytes = Encoding.UTF8.GetBytes(blendShapeName);
                        crc.Update(bytes, 0, (uint)bytes.Length);
                        morphChannelNames[crc.GetDigest()] = blendShapeName;

                        morphChannelNames[shapeChannel.nameHash] = shapeChannel.name;

                        channel.Name = shapeChannel.name.Split('.').Last();
                        channel.DefaultWeight = sMesh.m_BlendShapeWeights != null && i < sMesh.m_BlendShapeWeights.Length ? sMesh.m_BlendShapeWeights[i] : 0;
                        channel.KeyframeList = new List<ImportedMorphKeyframe>(shapeChannel.frameCount);
                        var frameEnd = shapeChannel.frameIndex + shapeChannel.frameCount;
                        for (int frameIdx = shapeChannel.frameIndex; frameIdx < frameEnd; frameIdx++)
                        {
                            var keyframe = new ImportedMorphKeyframe();
                            channel.KeyframeList.Add(keyframe);
                            keyframe.Weight = mesh.m_Shapes.fullWeights[frameIdx];
                            var shape = mesh.m_Shapes.shapes[frameIdx];
                            keyframe.hasNormals = shape.hasNormals;
                            keyframe.hasTangents = shape.hasTangents;
                            keyframe.VertexList = new List<ImportedMorphVertex>((int)shape.vertexCount);
                            var vertexEnd = shape.firstVertex + shape.vertexCount;
                            for (int j = (int)shape.firstVertex; j < vertexEnd; j++)
                            {
                                var destVertex = new ImportedMorphVertex();
                                keyframe.VertexList.Add(destVertex);
                                var morphVertex = mesh.m_Shapes.vertices[j];
                                destVertex.Index = morphVertex.index;
                                var sourceVertex = iMesh.VertexList[(int)morphVertex.index];
                                destVertex.Vertex = new ImportedVertex();
                                var morphPos = morphVertex.vertex;
                                destVertex.Vertex.Vertex = sourceVertex.Vertex + new Vector3(-morphPos.X, morphPos.Y, morphPos.Z);
                                if (shape.hasNormals)
                                {
                                    var morphNormal = morphVertex.normal;
                                    destVertex.Vertex.Normal = new Vector3(-morphNormal.X, morphNormal.Y, morphNormal.Z);
                                }
                                if (shape.hasTangents)
                                {
                                    var morphTangent = morphVertex.tangent;
                                    destVertex.Vertex.Tangent = new Vector4(-morphTangent.X, morphTangent.Y, morphTangent.Z, 0);
                                }
                            }
                        }
                    }
                }
            }

            //TODO combine mesh
            if (combine)
            {
                meshR.m_GameObject.TryGet(out var m_GameObject);
                var frame = RootFrame.FindChild(m_GameObject.m_Name);
                if (frame != null)
                {
                    frame.LocalPosition = RootFrame.LocalPosition;
                    frame.LocalRotation = RootFrame.LocalRotation;
                    while (frame.Parent != null)
                    {
                        frame = frame.Parent;
                        frame.LocalPosition = RootFrame.LocalPosition;
                        frame.LocalRotation = RootFrame.LocalRotation;
                    }
                }
            }

            MeshList.Add(iMesh);
        }

        private static Mesh GetMesh(Renderer meshR)
        {
            if (meshR is SkinnedMeshRenderer sMesh)
            {
                if (sMesh.m_Mesh.TryGet(out var m_Mesh))
                {
                    return m_Mesh;
                }
            }
            else
            {
                meshR.m_GameObject.TryGet(out var m_GameObject);
                if (m_GameObject.m_MeshFilter != null)
                {
                    if (m_GameObject.m_MeshFilter.m_Mesh.TryGet(out var m_Mesh))
                    {
                        return m_Mesh;
                    }
                }
            }

            return null;
        }

        private string GetTransformPath(Transform transform)
        {
            if (transformDictionary.TryGetValue(transform, out var frame))
            {
                return frame.Path;
            }
            return null;
        }

        private string FixBonePath(AnimationClip m_AnimationClip, string path)
        {
            if (boundAnimationPathDic.TryGetValue(m_AnimationClip, out var basePath))
            {
                path = basePath + "/" + path;
            }
            return FixBonePath(path);
        }

        private string FixBonePath(string path)
        {
            var frame = RootFrame.FindFrameByPath(path);
            return frame?.Path;
        }

        private static string GetTransformPathByFather(Transform transform)
        {
            transform.m_GameObject.TryGet(out var m_GameObject);
            if (transform.m_Father.TryGet(out var father))
            {
                return GetTransformPathByFather(father) + "/" + m_GameObject.m_Name;
            }

            return m_GameObject.m_Name;
        }

        private static string NormalizeMaterialToken(string value)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            var builder = new System.Text.StringBuilder(value.Length);
            foreach (var c in value) if (char.IsLetterOrDigit(c)) builder.Append(char.ToLowerInvariant(c));
            return builder.ToString();
        }

        private Material ResolvePlaceholderMaterial(Material placeholder, Renderer renderer, Mesh mesh)
        {
            if (placeholder?.m_Name == null
                || !placeholder.m_Name.StartsWith("character_", StringComparison.OrdinalIgnoreCase)
                || !placeholder.m_Name.EndsWith("General_mat", StringComparison.OrdinalIgnoreCase)) return placeholder;
            var file = renderer?.assetsFile ?? placeholder.assetsFile;
            var meshName = mesh?.m_Name;
            if (file == null || string.IsNullOrEmpty(meshName)) return placeholder;
            int cut = meshName.LastIndexOf('_');
            if (cut < 0 || cut + 1 >= meshName.Length) return placeholder;
            var part = meshName[(cut + 1)..];
            var key = (file, part.ToLowerInvariant());
            if (placeholderMaterials.TryGetValue(key, out var cached)) return cached ?? placeholder;
            var modelPrefix = NormalizeMaterialToken(RootFrame?.Name?.Split('#')[0]);
            Material best = null;
            foreach (var info in file.m_Objects)
            {
                if (info.classID != (int)ClassIDType.Material) continue;
                if (!file.TryGetObject(info.m_PathID, out var obj) || obj is not Material candidate) continue;
                if (ReferenceEquals(candidate, placeholder) || string.IsNullOrEmpty(candidate.m_Name)
                    || candidate.m_Name.StartsWith("character_", StringComparison.OrdinalIgnoreCase)) continue;
                var tokens = candidate.m_Name.Split(new[] { '#', '_', '.', ' ' }, StringSplitOptions.RemoveEmptyEntries);
                if (!tokens.Any(t => t.Equals(part, StringComparison.OrdinalIgnoreCase))) continue;
                var candidatePrefix = NormalizeMaterialToken(candidate.m_Name.Split('#')[0]);
                if (best == null || (modelPrefix.Length > 0 && candidatePrefix == modelPrefix))
                {
                    best = candidate;
                    if (modelPrefix.Length > 0 && candidatePrefix == modelPrefix) break;
                }
            }
            placeholderMaterials[key] = best;
            return best ?? placeholder;
        }

        private ImportedMaterial ConvertMaterial(Material mat)
        {
            ImportedMaterial iMat;
            if (mat != null)
            {
                if (options.previewMaterials && previewMaterials.TryGetValue(mat, out var cached)) return cached;
                if (options.exportMaterials)
                {
                    options.materials.Add(mat);
                }
                iMat = options.previewMaterials ? null : ImportedHelpers.FindMaterial(mat.m_Name, MaterialList);
                if (iMat != null)
                {
                    return iMat;
                }
                iMat = new ImportedMaterial();
                iMat.Name = mat.m_Name;
                if (options.previewMaterials)
                {
                    if (MaterialList.Any(m => m.Name == iMat.Name)) iMat.Name += " #" + MaterialList.Count;
                    previewMaterials.Add(mat, iMat);
                    string shaderName = null;
                    try { if (mat.m_Shader.TryGet(out var shader)) shaderName = shader.Name; }
                    catch (Exception e) when (e is not OutOfMemoryException) { Logger.Warning("Preview shader: " + e.Message); }
                    iMat.Preview = PreviewMaterial.Read(mat.m_Name, shaderName, mat.m_SavedProperties.m_Colors, mat.m_SavedProperties.m_Floats,
                        mat.ShaderKeywords, mat.CustomRenderQueue, mat.StringTags.GetValueOrDefault("RenderType", ""));
                    iMat.Preview.Main = previewTextures.Read(mat, "_BaseMap", "_MainTex", "_AlbedoTex", "_BaseColorMap");
                    iMat.Preview.Normal = previewTextures.Read(mat, "_BumpMap", "_NormalMap", "_NormalTex");
                    iMat.Preview.Mask = previewTextures.Read(mat, "_MaskTex", "_OcclusionMap");
                    iMat.Preview.Emission = previewTextures.Read(mat, "_EmissionMap", "_EmissionTex");
                    iMat.Preview.Pbr = previewTextures.Read(mat, "_PBRMask", "_MetallicGlossMap");
                    if (!string.IsNullOrEmpty(shaderName) && shaderName.StartsWith("UC/", StringComparison.Ordinal))
                    {
                        // UC characters use the diffuse alpha as a pattern blend mask and
                        // take the base outfit colour from a ramp selected by vertex colour.
                        // Without this the alpha mask looks like broken white/blue patches.
                        iMat.Preview.UcToon = true;
                        iMat.Preview.Unlit = true;
                        iMat.Preview.Transparent = false;
                        iMat.Preview.DepthWrite = true;
                        iMat.Preview.Cutoff = -1;
                        iMat.Preview.Profile = "UC toon approximation";
                        iMat.Preview.Ramp = previewTextures.Read(mat, "_RampMap");
                    }
                    try
                    {
                        if (mat.m_Shader.TryGet(out var originalShader)) previewShaders.Attach(iMat.Preview, mat, originalShader, previewTextures);
                    }
                    catch (Exception e) when (e is not OutOfMemoryException)
                    {
                        iMat.Preview.OriginalShaderError = e.Message;
                        Logger.Warning($"Original preview shader {mat.m_Name}: {e.Message}");
                    }
                }
                //default values
                iMat.Diffuse = new Color(0.8f, 0.8f, 0.8f, 1);
                iMat.Ambient = new Color(0.2f, 0.2f, 0.2f, 1);
                iMat.Emissive = new Color(0, 0, 0, 1);
                iMat.Specular = new Color(0.2f, 0.2f, 0.2f, 1);
                iMat.Reflection = new Color(0, 0, 0, 1);
                iMat.Shininess = 20f;
                iMat.Transparency = 0f;
                foreach (var col in mat.m_SavedProperties.m_Colors)
                {
                    switch (col.Key)
                    {
                        case "_Color":
                            iMat.Diffuse = col.Value;
                            break;
                        case "_SColor":
                            iMat.Ambient = col.Value;
                            break;
                        case "_EmissionColor":
                            iMat.Emissive = col.Value;
                            break;
                        case "_SpecularColor":
                            iMat.Specular = col.Value;
                            break;
                        case "_ReflectColor":
                            iMat.Reflection = col.Value;
                            break;
                    }
                }

                foreach (var flt in mat.m_SavedProperties.m_Floats)
                {
                    switch (flt.Key)
                    {
                        case "_Shininess":
                            iMat.Shininess = flt.Value;
                            break;
                        case "_Transparency":
                            iMat.Transparency = flt.Value;
                            break;
                    }
                }

                //textures
                iMat.Textures = new List<ImportedMaterialTexture>();
                foreach (var texEnv in mat.m_SavedProperties.m_TexEnvs)
                {
                    if (!options.convertTextures || options.previewMaterials) continue;
                    if (!texEnv.Value.m_Texture.TryGet<Texture2D>(out var m_Texture2D)) //TODO other Texture
                    {
                        continue;
                    }

                    var texture = new ImportedMaterialTexture();
                    iMat.Textures.Add(texture);

                    int dest = -1;
                    if (options.texs.TryGetValue(texEnv.Key, out var target))
                        dest = target;
                    else if (texEnv.Key == "_MainTex")
                        dest = 0;
                    else if (texEnv.Key == "_BumpMap")
                        dest = 3;
                    else if (texEnv.Key.Contains("Specular"))
                        dest = 2;
                    else if (texEnv.Key.Contains("Normal"))
                        dest = 1;

                    texture.Dest = dest;

                    var ext = $".{options.imageFormat.ToString().ToLower()}";
                    if (textureNameDictionary.TryGetValue(m_Texture2D, out var textureName))
                    {
                        texture.Name = textureName;
                    }
                    else if (ImportedHelpers.FindTexture(m_Texture2D.m_Name + ext, TextureList) != null) //已有相同名字的图片
                    {
                        for (int i = 1; ; i++)
                        {
                            var name = m_Texture2D.m_Name + $" ({i}){ext}";
                            if (ImportedHelpers.FindTexture(name, TextureList) == null)
                            {
                                texture.Name = name;
                                textureNameDictionary.Add(m_Texture2D, name);
                                break;
                            }
                        }
                    }
                    else
                    {
                        texture.Name = m_Texture2D.m_Name + ext;
                        textureNameDictionary.Add(m_Texture2D, texture.Name);
                    }

                    texture.Offset = texEnv.Value.m_Offset;
                    texture.Scale = texEnv.Value.m_Scale;
                    ConvertTexture2D(m_Texture2D, texture.Name);
                }

                MaterialList.Add(iMat);
            }
            else
            {
                iMat = new ImportedMaterial();
            }
            return iMat;
        }

        private void ConvertTexture2D(Texture2D m_Texture2D, string name)
        {
            var iTex = ImportedHelpers.FindTexture(name, TextureList);
            if (iTex != null)
            {
                return;
            }

            var stream = m_Texture2D.ConvertToStream(options.imageFormat, true);
            if (stream != null)
            {
                using (stream)
                {
                    iTex = new ImportedTexture(stream, name);
                    TextureList.Add(iTex);
                }
            }
        }

        private void ConvertAnimations()
        {
            foreach (var animationClip in animationClipHashSet)
            {
                var iAnim = new ImportedKeyframedAnimation();
                var name = animationClip.m_Name;
                if (AnimationList.Exists(x => x.Name == name))
                {
                    for (int i = 1; ; i++)
                    {
                        var fixName = name + $"_{i}";
                        if (!AnimationList.Exists(x => x.Name == fixName))
                        {
                            name = fixName;
                            break;
                        }
                    }
                }
                iAnim.Name = name;
                iAnim.SampleRate = animationClip.m_SampleRate;
                iAnim.TrackList = new List<ImportedAnimationKeyframedTrack>();
                AnimationList.Add(iAnim);
                if (animationClip.m_Legacy)
                {
                    foreach (var m_CompressedRotationCurve in animationClip.m_CompressedRotationCurves)
                    {
                        var track = iAnim.FindTrack(FixBonePath(animationClip, m_CompressedRotationCurve.m_Path));

                        var numKeys = m_CompressedRotationCurve.m_Times.m_NumItems;
                        var data = m_CompressedRotationCurve.m_Times.UnpackInts();
                        var times = new float[numKeys];
                        int t = 0;
                        for (int i = 0; i < numKeys; i++)
                        {
                            t += data[i];
                            times[i] = t * 0.01f;
                        }
                        var quats = m_CompressedRotationCurve.m_Values.UnpackQuats();

                        for (int i = 0; i < numKeys; i++)
                        {
                            var quat = quats[i];
                            var value = new Quaternion(quat.X, -quat.Y, -quat.Z, quat.W);
                            track.Rotations.Add(new ImportedKeyframe<Quaternion>(times[i], value));
                        }
                    }
                    foreach (var m_RotationCurve in animationClip.m_RotationCurves)
                    {
                        var track = iAnim.FindTrack(FixBonePath(animationClip, m_RotationCurve.path));
                        foreach (var m_Curve in m_RotationCurve.curve.m_Curve)
                        {
                            var value = new Quaternion(m_Curve.value.X, -m_Curve.value.Y, -m_Curve.value.Z, m_Curve.value.W);
                            track.Rotations.Add(new ImportedKeyframe<Quaternion>(m_Curve.time, value));
                        }
                    }
                    foreach (var m_PositionCurve in animationClip.m_PositionCurves)
                    {
                        var track = iAnim.FindTrack(FixBonePath(animationClip, m_PositionCurve.path));
                        foreach (var m_Curve in m_PositionCurve.curve.m_Curve)
                        {
                            track.Translations.Add(new ImportedKeyframe<Vector3>(m_Curve.time, new Vector3(-m_Curve.value.X, m_Curve.value.Y, m_Curve.value.Z)));
                        }
                    }
                    foreach (var m_ScaleCurve in animationClip.m_ScaleCurves)
                    {
                        var track = iAnim.FindTrack(FixBonePath(animationClip, m_ScaleCurve.path));
                        foreach (var m_Curve in m_ScaleCurve.curve.m_Curve)
                        {
                            track.Scalings.Add(new ImportedKeyframe<Vector3>(m_Curve.time, new Vector3(m_Curve.value.X, m_Curve.value.Y, m_Curve.value.Z)));
                        }
                    }
                    if (animationClip.m_EulerCurves != null)
                    {
                        foreach (var m_EulerCurve in animationClip.m_EulerCurves)
                        {
                            var track = iAnim.FindTrack(FixBonePath(animationClip, m_EulerCurve.path));
                            foreach (var m_Curve in m_EulerCurve.curve.m_Curve)
                            {
                                track.EulerRotations.Add(new ImportedKeyframe<Vector3>(m_Curve.time, new Vector3(m_Curve.value.X, -m_Curve.value.Y, -m_Curve.value.Z)));
                            }
                        }
                    }
                    foreach (var m_FloatCurve in animationClip.m_FloatCurves)
                    {
                        if (m_FloatCurve.classID == ClassIDType.SkinnedMeshRenderer) //BlendShape
                        {
                            var channelName = m_FloatCurve.attribute;
                            int dotPos = channelName.IndexOf('.');
                            if (dotPos >= 0)
                            {
                                channelName = channelName.Substring(dotPos + 1);
                            }

                            var path = FixBonePath(animationClip, m_FloatCurve.path);
                            if (!MorphList.Any(m => m.Path == path && m.Channels.Any(c => c.Name == channelName)))
                                path = GetPathByChannelName(channelName) ?? path;
                            var track = iAnim.FindTrack(path, channelName);
                            if (track.BlendShape == null)
                            {
                                track.BlendShape = new ImportedBlendShape();
                                track.BlendShape.ChannelName = channelName;
                            }
                            foreach (var m_Curve in m_FloatCurve.curve.m_Curve)
                            {
                                track.BlendShape.Keyframes.Add(new ImportedKeyframe<float>(m_Curve.time, m_Curve.value));
                            }
                        }
                    }
                }
                else
                {
                    var m_Clip = animationClip.m_MuscleClip.m_Clip;
                    // YiRen animation clips keep the muscle clip as a rest-pose
                    // reference. Their real curves are stored in the ACL
                    // compressed_tracks blob together with one path hash per
                    // track. Decode that instead of the empty serialized curves.
                    if (TryConvertCompressedAnimationTracks(animationClip, iAnim))
                        continue;
                    var m_ClipBindingConstant = animationClip.m_ClipBindingConstant ?? m_Clip.ConvertValueArrayToGenericBinding();
                    var m_ACLClip = m_Clip.m_ACLClip;
                    var aclCount = m_ACLClip.CurveCount;
                    if (m_ACLClip.IsSet && !options.game.Type.IsSRGroup())
                    {
                        m_ACLClip.Process(options.game, out var values, out var times);
                        for (int frameIndex = 0; frameIndex < times.Length; frameIndex++)
                        {
                            var time = times[frameIndex];
                            var frameOffset = frameIndex * m_ACLClip.CurveCount;
                            for (int curveIndex = 0; curveIndex < m_ACLClip.CurveCount;)
                            {
                                var index = curveIndex;
                                ReadCurveData(iAnim, m_ClipBindingConstant.FindBinding(index), time, values, (int)frameOffset, ref curveIndex);
                            }

                        }
                    }
                    var firstStream = options.game.Type.IsSRGroup() ? 0 : (int)aclCount;
                    var streamCount = m_Clip.m_StreamedClip.curveCount;
                    var streamBindings = new List<(int Index, int Count, GenericBinding Binding)>();
                    for (int index = 0; index < streamCount;)
                    {
                        var binding = m_ClipBindingConstant.FindBinding(firstStream + index);
                        if (binding == null)
                            break;
                        var count = binding.typeID == ClassIDType.Transform && binding.attribute is >= 1 and <= 4
                            ? binding.GetDimension() : 1;
                        if (binding.typeID is ClassIDType.Transform or ClassIDType.SkinnedMeshRenderer && index + count <= streamCount)
                            streamBindings.Add((index, count, binding));
                        index += count;
                    }
                    if (streamBindings.Count > 0)
                    {
                        StreamedCurveSampler.Sample(m_Clip.m_StreamedClip, animationClip.m_SampleRate, animationClip.m_MuscleClip.m_StopTime,
                            (time, values, present) =>
                            {
                                foreach (var (index, count, binding) in streamBindings)
                                {
                                    if (Array.IndexOf(present, false, index, count) >= 0)
                                        continue;
                                    var curveIndex = index;
                                    ReadCurveData(iAnim, binding, time, values, 0, ref curveIndex);
                                }
                            },
                            frame =>
                            {
                                var values = frame.keyList.Select(key => key.value).ToArray();
                                for (int index = 0; index < values.Length;)
                                {
                                    var binding = m_ClipBindingConstant.FindBinding(firstStream + frame.keyList[index].index);
                                    ReadCurveData(iAnim, binding, frame.time, values, 0, ref index);
                                }
                            });
                    }
                    var m_DenseClip = m_Clip.m_DenseClip;
                    m_DenseClip.GetSamples(animationClip.m_MuscleClip.m_StopTime, out var denseValues, out var denseTimes);
                    for (int frameIndex = 0; frameIndex < denseTimes.Length; frameIndex++)
                    {
                        var frameOffset = frameIndex * m_DenseClip.m_CurveCount;
                        for (int curveIndex = 0; curveIndex < m_DenseClip.m_CurveCount;)
                        {
                            var index = streamCount + curveIndex;
                            if (!options.game.Type.IsSRGroup())
                                index += (int)aclCount;
                            ReadCurveData(iAnim, m_ClipBindingConstant.FindBinding((int)index), denseTimes[frameIndex], denseValues, (int)frameOffset, ref curveIndex);
                        }
                    }
                    if (m_ACLClip.IsSet && options.game.Type.IsSRGroup())
                    {
                        m_ACLClip.Process(options.game, out var values, out var times);
                        for (int frameIndex = 0; frameIndex < times.Length; frameIndex++)
                        {
                            var time = times[frameIndex];
                            var frameOffset = frameIndex * m_ACLClip.CurveCount;
                            for (int curveIndex = 0; curveIndex < m_ACLClip.CurveCount;)
                            {
                                var index = (int)(curveIndex + m_DenseClip.m_CurveCount + streamCount);
                                ReadCurveData(iAnim, m_ClipBindingConstant.FindBinding(index), time, values, (int)frameOffset, ref curveIndex);
                            }

                        }
                    }
                    if (m_Clip.m_ConstantClip != null)
                    {
                        var m_ConstantClip = m_Clip.m_ConstantClip;
                        var denseCount = m_Clip.m_DenseClip.m_CurveCount;
                        var stop = animationClip.m_MuscleClip.m_StopTime;
                        foreach (var time in float.IsFinite(stop) && stop > 0 ? new[] { 0f, stop } : new[] { 0f })
                        {
                            for (int curveIndex = 0; curveIndex < m_ConstantClip.data.Length;)
                            {
                                var index = aclCount + streamCount + denseCount + curveIndex;
                                ReadCurveData(iAnim, m_ClipBindingConstant.FindBinding((int)index), time, m_ConstantClip.data, 0, ref curveIndex);
                            }
                        }
                    }
                }
            }
        }

        private bool TryConvertCompressedAnimationTracks(AnimationClip animationClip, ImportedKeyframedAnimation iAnim)
        {
            if (options.game.Type != GameType.YiRenZhiXia
                || !animationClip.m_AclCompressionEnabled
                || animationClip.m_CompressTracks == null || animationClip.m_CompressTracks.Length == 0
                || animationClip.m_CompressSkeletonPathHash == null || animationClip.m_CompressSkeletonPathHash.Length == 0)
                return false;

            float[] values;
            float[] times;
            try
            {
                DBACL.DecompressTracksV2(animationClip.m_CompressTracks, null, null, null, out values, out times);
            }
            catch (Exception ex) when (ex is InvalidDataException or DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
            {
                return false;
            }

            var trackCount = animationClip.m_CompressSkeletonPathHash.Length;
            var stride = trackCount * 10;
            if (values.Length == 0 || times.Length == 0 || (long)values.Length != (long)times.Length * stride)
                return false;

            var paths = new string[trackCount];
            for (int trackIndex = 0; trackIndex < trackCount; trackIndex++)
            {
                var hash = animationClip.m_CompressSkeletonPathHash[trackIndex];
                paths[trackIndex] = FixBonePath(GetPathFromHash(hash)) ?? "unknown " + hash;
            }

            // ZZZV2 writes one qvvf frame per sample: 10 floats per track in
            // track order (rotation xyzw, translation xyz, scale xyz).
            for (int frameIndex = 0; frameIndex < times.Length; frameIndex++)
            {
                var time = times[frameIndex];
                var frameOffset = frameIndex * stride;
                for (int trackIndex = 0; trackIndex < trackCount; trackIndex++)
                {
                    var track = iAnim.FindTrack(paths[trackIndex]);
                    var offset = frameOffset + trackIndex * 10;
                    track.Rotations.Add(new ImportedKeyframe<Quaternion>(time, new Quaternion(
                        values[offset], -values[offset + 1], -values[offset + 2], values[offset + 3])));
                    track.Translations.Add(new ImportedKeyframe<Vector3>(time, new Vector3(
                        -values[offset + 4], values[offset + 5], values[offset + 6])));
                    track.Scalings.Add(new ImportedKeyframe<Vector3>(time, new Vector3(
                        values[offset + 7], values[offset + 8], values[offset + 9])));
                }
            }
            return true;
        }

        private void ReadCurveData(ImportedKeyframedAnimation iAnim, GenericBinding binding, float time, float[] data, int offset, ref int curveIndex)
        {
            if (binding == null)
            {
                curveIndex++;
                return;
            }
            var dimension = binding.typeID == ClassIDType.Transform && binding.attribute is >= 1 and <= 4
                ? binding.GetDimension() : 1;
            if ((long)offset + curveIndex + dimension > data.Length)
            {
                curveIndex += dimension;
                return;
            }
            if (binding.typeID == ClassIDType.SkinnedMeshRenderer) //BlendShape
            {
                var channelName = GetChannelNameFromHash(binding.attribute);
                if (string.IsNullOrEmpty(channelName))
                {
                    curveIndex++;
                    return;
                }
                int dotPos = channelName.IndexOf('.');
                if (dotPos >= 0)
                {
                    channelName = channelName.Substring(dotPos + 1);
                }

                var path = FixBonePath(GetPathFromHash(binding.path));
                if (!MorphList.Any(m => m.Path == path && m.Channels.Any(c => c.Name == channelName)))
                    path = GetPathByChannelName(channelName) ?? path;
                path ??= "unknown " + binding.path;
                var track = iAnim.FindTrack(path, channelName);
                if (track.BlendShape == null)
                {
                    track.BlendShape = new ImportedBlendShape();
                    track.BlendShape.ChannelName = channelName;
                }
                track.BlendShape.Keyframes.Add(new ImportedKeyframe<float>(time, data[curveIndex++ + offset]));
            }
            else if (binding.typeID == ClassIDType.Transform)
            {
                var path = FixBonePath(GetPathFromHash(binding.path)) ?? "unknown " + binding.path;
                var track = iAnim.FindTrack(path);

                switch (binding.attribute)
                {
                    case 1:
                        track.Translations.Add(new ImportedKeyframe<Vector3>(time, new Vector3
                        (
                            -data[curveIndex++ + offset],
                            data[curveIndex++ + offset],
                            data[curveIndex++ + offset]
                        )));
                        break;
                    case 2:
                        track.Rotations.Add(new ImportedKeyframe<Quaternion>(time, new Quaternion
                        (
                            data[curveIndex++ + offset],
                            -data[curveIndex++ + offset],
                            -data[curveIndex++ + offset],
                            data[curveIndex++ + offset]
                        )));
                        break;
                    case 3:
                        track.Scalings.Add(new ImportedKeyframe<Vector3>(time, new Vector3
                        (
                            data[curveIndex++ + offset],
                            data[curveIndex++ + offset],
                            data[curveIndex++ + offset]
                        )));
                        break;
                    case 4:
                        track.EulerRotations.Add(new ImportedKeyframe<Vector3>(time, new Vector3
                        (
                            data[curveIndex++ + offset],
                            -data[curveIndex++ + offset],
                            -data[curveIndex++ + offset]
                        )));
                        break;
                    default:
                        curveIndex++;
                        break;
                }
            }
            else
            {
                curveIndex++;
            }
        }

        private string GetPathFromHash(uint hash)
        {
            bonePathHash.TryGetValue(hash, out var boneName);
            if (string.IsNullOrEmpty(boneName))
            {
                boneName = avatar?.FindBonePath(hash);
            }
            if (string.IsNullOrEmpty(boneName))
            {
                boneName = "unknown " + hash;
            }
            return boneName;
        }

        private void CreateBonePathHash(Transform m_Transform)
        {
            var name = GetTransformPathByFather(m_Transform);
            var crc = new SevenZip.CRC();
            var bytes = Encoding.UTF8.GetBytes(name);
            crc.Update(bytes, 0, (uint)bytes.Length);
            bonePathHash[crc.GetDigest()] = name;
            int index;
            while ((index = name.IndexOf("/", StringComparison.Ordinal)) >= 0)
            {
                name = name.Substring(index + 1);
                crc = new SevenZip.CRC();
                bytes = Encoding.UTF8.GetBytes(name);
                crc.Update(bytes, 0, (uint)bytes.Length);
                bonePathHash[crc.GetDigest()] = name;
            }
            foreach (var pptr in m_Transform.m_Children)
            {
                if (pptr.TryGet(out var child))
                    CreateBonePathHash(child);
            }
        }

        private void DeoptimizeTransformHierarchy()
        {
            if (avatar == null)
                throw new Exception("Transform hierarchy has been optimized, but can't find Avatar to deoptimize.");
            // 1. Figure out the skeletonPaths from the unstripped avatar
            var skeletonPaths = new List<string>();
            foreach (var id in avatar.m_Avatar.m_AvatarSkeleton.m_ID)
            {
                var path = avatar.FindBonePath(id);
                skeletonPaths.Add(path);
            }
            // 2. Restore the original transform hierarchy
            // Prerequisite: skeletonPaths follow pre-order traversal
            for (var i = 1; i < skeletonPaths.Count; i++) // start from 1, skip the root transform because it will always be there.
            {
                var path = skeletonPaths[i];
                var strs = path.Split('/');
                string transformName;
                ImportedFrame parentFrame;
                if (strs.Length == 1)
                {
                    transformName = path;
                    parentFrame = RootFrame;
                }
                else
                {
                    transformName = strs.Last();
                    var parentFramePath = path.Substring(0, path.LastIndexOf('/'));
                    parentFrame = RootFrame.FindRelativeFrameWithPath(parentFramePath);
                }
                var skeletonPose = avatar.m_Avatar.m_DefaultPose;
                var xform = skeletonPose.m_X[i];
                var frame = RootFrame.FindChild(transformName);
                if (frame != null)
                {
                    SetFrame(frame, xform.t, xform.q, xform.s);
                }
                else
                {
                    frame = CreateFrame(transformName, xform.t, xform.q, xform.s);
                }
                parentFrame.AddChild(frame);
            }
        }

        private string GetPathByChannelName(string channelName)
        {
            string result = null;
            foreach (var morph in MorphList)
            {
                foreach (var channel in morph.Channels)
                {
                    if (channel.Name == channelName)
                    {
                        if (result != null && result != morph.Path) return null;
                        result = morph.Path;
                    }
                }
            }
            return result;
        }

        private string GetChannelNameFromHash(uint attribute)
        {
            if (morphChannelNames.TryGetValue(attribute, out var name))
            {
                return name;
            }
            else
            {
                return null;
            }
        }

        public record Options
        {
            public ImageFormat imageFormat;
            public Game game;
            public bool collectAnimations;
            public bool exportMaterials;
            public bool convertTextures = true;
            public bool previewMaterials;
            public bool previewActiveOnly;
            public HashSet<Material> materials;
            public Dictionary<string, (bool, int)> uvs;
            public Dictionary<string, int> texs; 
        }
    }
}
