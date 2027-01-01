using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace AnimeStudio
{
    public sealed partial class FolderAssetCatalog
    {
        private const int BindingCacheVersion = 1;
        private const int BindingMagic = 0x31424341; // ACB1
        private string bindingPartition;

        internal AnimationClipBindings ReadAnimationBindings(CatalogAssetSession session, CatalogAsset asset,
            CancellationToken token, out bool cached)
        {
            cached = false;
            token.ThrowIfCancellationRequested();
            var stamp = ScanCache.Stamp(asset.Source);
            string path = null;
            if (stamp.HasValue && !string.IsNullOrEmpty(bindingCacheDirectory))
            {
                // Cache signatures, never the Animator-specific match verdict.
                // Ownership, unique paths and morph channels are checked every time.
                bindingPartition ??= Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                    BindingCacheVersion + "|" + Newtonsoft.Json.JsonConvert.SerializeObject(Game)
                    + (string.IsNullOrEmpty(UnityVersion) ? string.Empty : "|UnityVersion:" + UnityVersion))));
                var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                    Path.GetFullPath(asset.Source).ToUpperInvariant() + "|" + asset.SerializedFileName.ToUpperInvariant() + "|" + asset.PathID)));
                path = Path.Combine(bindingCacheDirectory, "AnimationBindings-v1", bindingPartition, key + ".binding");
                try
                {
                    using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                    if (file.Length is < 64 or > 8 * 1024 * 1024) throw new InvalidDataException("Invalid binding cache size.");
                    using var fields = new BinaryReader(file, Encoding.UTF8, leaveOpen: true);
                    var expected = fields.ReadBytes(32);
                    using var body = new BoundedStream(file, 32, file.Length - 32, leaveOpen: true);
                    if (!CryptographicOperations.FixedTimeEquals(expected, SHA256.HashData(body)))
                        throw new InvalidDataException("Damaged animation binding cache.");
                    file.Position = 32;
                    if (fields.ReadInt32() != BindingMagic || fields.ReadInt32() != BindingCacheVersion
                        || fields.ReadInt64() != stamp.Value.Length || fields.ReadInt64() != stamp.Value.Modified
                        || fields.ReadInt64() != asset.SerializedSize || fields.ReadInt64() != asset.Offset)
                        throw new InvalidDataException("Animation source changed.");
                    var result = ReadBindings(fields);
                    if (file.Position != file.Length || !result.Readable) throw new InvalidDataException("Invalid binding cache payload.");
                    token.ThrowIfCancellationRequested();
                    cached = true;
                    return result;
                }
                catch (Exception e) when (IsBindingCacheError(e)) { }
            }

            var binding = session.ReadAnimationBindingsUncached(asset, token);
            token.ThrowIfCancellationRequested();
            // Unreadable/transient results must be retried, never persisted as a rejection.
            if (path != null && binding.Readable && stamp == ScanCache.Stamp(asset.Source))
            {
                var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                    {
                        using var fields = new BinaryWriter(file, Encoding.UTF8, leaveOpen: true);
                        fields.Write(new byte[32]);
                        fields.Write(BindingMagic); fields.Write(BindingCacheVersion);
                        fields.Write(stamp.Value.Length); fields.Write(stamp.Value.Modified);
                        fields.Write(asset.SerializedSize); fields.Write(asset.Offset);
                        WriteBindings(fields, binding); fields.Flush();
                        if (file.Length > 8 * 1024 * 1024) return binding;
                        using var body = new BoundedStream(file, 32, file.Length - 32, leaveOpen: true);
                        var hash = SHA256.HashData(body);
                        token.ThrowIfCancellationRequested();
                        file.Position = 0; fields.Write(hash); fields.Flush();
                    }
                    File.Move(temporary, path, overwrite: true);
                }
                catch (Exception e) when (IsBindingCacheError(e)) { }
                finally
                {
                    try { if (File.Exists(temporary)) File.Delete(temporary); }
                    catch (Exception e) when (IsBindingCacheError(e)) { }
                }
            }
            return binding;
        }

        private static bool IsBindingCacheError(Exception e) => e is IOException or InvalidDataException
            or UnauthorizedAccessException or ArgumentException or FormatException;
    }
}
