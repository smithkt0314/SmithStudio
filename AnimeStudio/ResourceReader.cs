using System.IO;

using System.Buffers;
using System.Threading;

namespace AnimeStudio
{
    public class ResourceReader
    {
        private bool needSearch;
        private string path;
        private SerializedFile assetsFile;
        private long offset;
        private long size;
        private BinaryReader reader;

        public int Size { get => (int)size; }

        public ResourceReader(string path, SerializedFile assetsFile, long offset, long size)
        {
            needSearch = true;
            this.path = path;
            this.assetsFile = assetsFile;
            this.offset = offset;
            this.size = size;
        }

        public ResourceReader(BinaryReader reader, long offset, long size)
        {
            this.reader = reader;
            this.offset = offset;
            this.size = size;
        }

        private BinaryReader GetReader()
        {
            if (needSearch)
            {
                var resourceFileName = Path.GetFileName(path);
                if (assetsFile.assetsManager.resourceFileReaders.TryGetValue(resourceFileName, out reader))
                {
                    needSearch = false;
                    return reader;
                }
                var manager = assetsFile.assetsManager;
                if (manager.LazyLoadObjects && manager.LoadDependency?.Invoke(resourceFileName) == true
                    && manager.resourceFileReaders.TryGetValue(resourceFileName, out reader))
                {
                    needSearch = false;
                    return reader;
                }
                var assetsFileDirectory = Path.GetDirectoryName(assetsFile.fullName);
                var resourceFilePath = Path.Combine(assetsFileDirectory, resourceFileName);
                if (!File.Exists(resourceFilePath))
                {
                    var findFiles = Directory.GetFiles(assetsFileDirectory, resourceFileName, SearchOption.AllDirectories);
                    if (findFiles.Length > 0)
                    {
                        resourceFilePath = findFiles[0];
                    }
                }
                if (File.Exists(resourceFilePath))
                {
                    needSearch = false;
                    reader = new BinaryReader(File.OpenRead(resourceFilePath));
                    assetsFile.assetsManager.resourceFileReaders.TryAdd(resourceFileName, reader);
                    return reader;
                }
                throw new FileNotFoundException($"Can't find the resource file {resourceFileName}");
            }
            else
            {
                return reader;
            }
        }

        public byte[] GetData()
        {
            var binaryReader = GetReader();
            binaryReader.BaseStream.Position = offset;
            return binaryReader.ReadBytes((int)size);
        }

        public void GetData(byte[] buff)
        {
            var binaryReader = GetReader();
            binaryReader.BaseStream.Position = offset;
            binaryReader.BaseStream.ReadExactly(buff, 0, (int)size);
        }

        public void WriteData(string path)
        {
            using var writer = File.Create(path);
            CopyTo(writer);
        }

        public void CopyTo(Stream destination, CancellationToken token = default)
        {
            var source = GetReader().BaseStream;
            var original = source.Position;
            var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
            try
            {
                source.Position = offset;
                var remaining = size;
                while (remaining > 0)
                {
                    token.ThrowIfCancellationRequested();
                    var read = source.Read(buffer, 0, (int)System.Math.Min(remaining, buffer.Length));
                    if (read == 0) throw new EndOfStreamException("Resource data is truncated.");
                    destination.Write(buffer, 0, read);
                    remaining -= read;
                }
            }
            finally
            {
                try { if (source.CanSeek) source.Position = original; }
                finally { ArrayPool<byte>.Shared.Return(buffer); }
            }
        }
    }
}
