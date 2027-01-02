using System.IO;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace AnimeStudio.Hub;

internal sealed record UnrealProfile(string Id, string Label)
{
    public string SearchName => Id.StartsWith("GAME_", StringComparison.OrdinalIgnoreCase) ? Id[5..] : Id;
}

internal static class UnrealProfileCatalog
{
    internal static UnrealProfile[] Read(string executable)
    {
        var assemblyPath = Path.Combine(Path.GetDirectoryName(executable)!, "CUE4Parse.dll");
        using var file = File.OpenRead(assemblyPath);
        using var image = new PEReader(file);
        if (!image.HasMetadata)
            throw new BadImageFormatException("CUE4Parse.dll에서 .NET 메타데이터를 찾을 수 없습니다.");
        var metadata = image.GetMetadataReader();

        // Read the selected FModel build's enum without loading its managed or native dependencies.
        foreach (var handle in metadata.TypeDefinitions)
        {
            var type = metadata.GetTypeDefinition(handle);
            if (!metadata.StringComparer.Equals(type.Namespace, "CUE4Parse.UE4.Versions") ||
                !metadata.StringComparer.Equals(type.Name, "EGame"))
                continue;

            var profiles = new Dictionary<uint, string>();
            foreach (var fieldHandle in type.GetFields())
            {
                var field = metadata.GetFieldDefinition(fieldHandle);
                var valueHandle = field.GetDefaultValue();
                if (valueHandle.IsNil)
                    continue;
                var value = metadata.GetConstant(valueHandle);
                if (value.TypeCode is not (ConstantTypeCode.UInt32 or ConstantTypeCode.Int32))
                    continue;
                var id = metadata.GetString(field.Name);
                var code = metadata.GetBlobReader(value.Value).ReadUInt32();
                if (profiles.TryAdd(code, id))
                    continue;
                // Prefer the engine version number over aliases such as GAME_UE5_LATEST.
                if (id == EngineId(code))
                    profiles[code] = id;
            }

            if (profiles.Count > 0)
                return profiles.OrderBy(pair => (pair.Key & 0xff) == 0).ThenBy(pair => pair.Key)
                    .Select(pair => new UnrealProfile(pair.Value,
                        (pair.Key & 0xffff) == 0 ? pair.Value : $"{pair.Value} ({EngineId(pair.Key)})"))
                    .ToArray();
        }

        throw new InvalidDataException("FModel의 게임 프로필 목록을 읽을 수 없습니다.");
    }

    private static string EngineId(uint code) => $"GAME_UE{code >> 24}_{(code >> 16) & 0xff}";
}
