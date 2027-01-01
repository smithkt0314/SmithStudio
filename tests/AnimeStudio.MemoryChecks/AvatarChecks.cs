using AnimeStudio;

internal static class AvatarChecks
{
    internal static void Dependencies(string[] paths)
    {
        using var catalog = new FolderAssetCatalog(GameManager.GetGameByType(GameType.ZZZ));
        catalog.BuildSources(paths, false, CancellationToken.None);
        var entries = catalog.FindAssets(a => a.Type == ClassIDType.Animator && a.Name == "Avatar_Female_Size01_Norma_Maozi", 10);
        if (entries.Count == 0) throw new Exception("Norma Animator missing from catalog");
        bool external = false;
        foreach (var entry in entries)
        {
            using var session = new CatalogAssetSession(catalog);
            var animator = (Animator)session.Load(entry);
            if (animator.m_Avatar.m_FileID <= 0) continue;
            external = true;
            if (!session.Manager.EnsureAnimatorAvatarLoaded(animator) || !animator.m_Avatar.TryGet(out var avatar))
                throw new Exception("Catalog Avatar dependency did not resolve");
            if (avatar.m_PathID != -546052703926643575 || !avatar.Name.Contains("Norma_Maozi")) throw new Exception("Wrong Avatar dependency");
            Console.WriteLine($"PASS dependency: {entry.Name}, Avatar={avatar.Name}, {avatar.m_TOS.Count} paths, sources={session.LoadedSources.Count}, no global CAB map required");
            var model = new ModelConverter(animator, new ModelConverter.Options { game = catalog.Game,
                collectAnimations = false, exportMaterials = false, convertTextures = false,
                materials = new HashSet<Material>(), uvs = Enumerable.Range(0, 8).ToDictionary(i => "UV" + i, _ => (true, 0)),
                texs = new Dictionary<string, int>() }, Array.Empty<AnimationClip>());
            if (model.RootFrame == null || !model.MeshList.Any(m => m.VertexList.Count > 0)) throw new Exception("Animator preview geometry missing");
            Console.WriteLine($"PASS model conversion: {entry.Name}, meshes={model.MeshList.Count}, vertices={model.MeshList.Sum(m => m.VertexList.Count)}");
        }
        if (!external) throw new Exception("No external Avatar pointer exercised");
    }
    internal static void Run(string path)
    {
        var manager = new AssetsManager { Game = GameManager.GetGameByType(GameType.ZZZ), SkipProcess = true, LazyLoadObjects = true };
        try
        {
            manager.LoadFiles(new[] { path }, mergeSplitAssets: false);
            int checkedAvatars = 0;
            foreach (var file in manager.assetsFileList)
            foreach (var info in file.m_Objects.Where(o => o.classID == (int)ClassIDType.Avatar))
            {
                if (!file.TryGetObject(info.m_PathID, out var asset) || asset is not Avatar avatar) throw new Exception("Avatar lazy load failed");
                if (avatar.reader.BytesLeft() != 0 || avatar.m_TOS.Count != avatar.m_Avatar.m_AvatarSkeleton.m_ID.Length)
                    throw new Exception("Avatar table count/object boundary mismatch");
                foreach (uint hash in avatar.m_Avatar.m_AvatarSkeleton.m_ID)
                    if (avatar.FindBonePath(hash) == null) throw new Exception("Skeleton bone path missing");
                var pointer = new PPtr<Avatar>(0, info.m_PathID, file);
                if (!pointer.TryGet(out var linked) || !ReferenceEquals(linked, avatar)) throw new Exception("Avatar pointer failed");
                if (avatar.m_HumanDescription == null) throw new Exception("Human description missing");
                Console.WriteLine($"PASS Avatar: {avatar.Name}, {avatar.m_TOS.Count} paths, all skeleton hashes resolve, complete object consumed, lazy pointer resolves");
                Console.WriteLine($"PASS Avatar layout: optional root-motion flag={avatar.HasRootMotionSkeletonFlag}, value={avatar.m_Avatar.m_UseNextLevelForRootMotionSkeleton}");
                if (!avatar.HasRootMotionSkeletonFlag)
                {
                    var normal = new Avatar(new ObjectReader(file.reader, file, info, GameManager.GetGameByType(GameType.Normal)));
                    if (normal.m_TOS.Count != avatar.m_TOS.Count || normal.reader.BytesLeft() != 0) throw new Exception("Normal Unity Avatar regression");
                    Console.WriteLine("PASS Avatar: standard Unity 2019.4 layout remains identical");
                }
                var rawReader = new ObjectReader(file.reader, file, info, manager.Game); rawReader.Reset(); rawReader.ReadAlignedString(); rawReader.ReadUInt32();
                _ = new AvatarConstant(rawReader, true); rawReader.AlignStream();
                long tableOffset = rawReader.Position - rawReader.byteStart;
                rawReader.Reset(); byte[] raw = rawReader.ReadBytes((int)info.byteSize);
                if (avatar.HasRootMotionSkeletonFlag)
                {
                    var falseFlag = (byte[])raw.Clone();
                    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(falseFlag.AsSpan((int)tableOffset), 0);
                    using var flagBytes = new EndianBinaryReader(new MemoryStream(falseFlag), file.reader.Endian);
                    var flagInfo = new ObjectInfo { byteStart = 0, byteSize = (uint)falseFlag.Length, m_PathID = info.m_PathID, classID = info.classID, serializedType = info.serializedType };
                    var flagAvatar = new Avatar(new ObjectReader(flagBytes, file, flagInfo, manager.Game));
                    if (!flagAvatar.HasRootMotionSkeletonFlag || flagAvatar.m_Avatar.m_UseNextLevelForRootMotionSkeleton || flagAvatar.m_TOS.Count != avatar.m_TOS.Count)
                        throw new Exception("Optional false flag was not recognized");
                    Console.WriteLine("PASS Avatar: optional flag=false variant preserves its full bone table");
                    tableOffset += 4;
                }
                System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan((int)tableOffset), -1);
                using var bytes = new EndianBinaryReader(new MemoryStream(raw), file.reader.Endian);
                var malformed = new ObjectInfo { byteStart = 0, byteSize = (uint)raw.Length, m_PathID = info.m_PathID, classID = info.classID, serializedType = info.serializedType };
                try { _ = new Avatar(new ObjectReader(bytes, file, malformed, manager.Game)); throw new Exception("Negative bone table accepted"); }
                catch (InvalidDataException) { Console.WriteLine("PASS Avatar: invalid table count is rejected at its own boundary"); }
                checkedAvatars++;
            }
            if (checkedAvatars == 0) throw new Exception("No Avatar in fixture");
        }
        finally { manager.Clear(); }
    }
}
