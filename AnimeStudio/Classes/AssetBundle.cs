using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace AnimeStudio
{
    public class AssetInfo
    {
        public int preloadIndex;
        public int preloadSize;
        public string path;
        public PPtr<Object> asset;

        public AssetInfo(ObjectReader reader)
        {
            preloadIndex = reader.ReadInt32();
            preloadSize = reader.ReadInt32();
            if (reader.serializedType?.HasField("path") == true)
            {
                path = reader.ReadAlignedString();
            }
            asset = new PPtr<Object>(reader);
        }
    }

    public sealed class AssetBundle : NamedObject
    {
        public List<PPtr<Object>> m_PreloadTable;
        public List<KeyValuePair<string, AssetInfo>> m_Container;

        public AssetBundle(ObjectReader reader) : base(reader)
        {
            if (reader.Game.Type.IsArknightsEndfieldCB3() || reader.Game.Type.IsArknightsEndfield())
            {
                var m_PathFlags = reader.ReadInt32();
            }

            var m_PreloadTableSize = reader.ReadInt32();
            m_PreloadTable = new List<PPtr<Object>>();
            for (int i = 0; i < m_PreloadTableSize; i++)
            {
                m_PreloadTable.Add(new PPtr<Object>(reader));
            }

            var m_ContainerSize = reader.ReadInt32();
            m_Container = new List<KeyValuePair<string, AssetInfo>>();
            var keyNode = reader.serializedType?.FindMapKeyNode("m_Container");
            bool stringKey = keyNode == null || keyNode.m_Type == "string";
            for (int i = 0; i < m_ContainerSize; i++)
            {
                string key;
                if (stringKey)
                {
                    key = reader.ReadAlignedString();
                }
                else
                {
                    key = Convert.ToHexString(reader.ReadBytes(keyNode.m_ByteSize > 0 ? keyNode.m_ByteSize : 8));
                }
                var info = new AssetInfo(reader);
                if (!stringKey && !string.IsNullOrEmpty(info.path))
                {
                    key = info.path;
                }
                m_Container.Add(new KeyValuePair<string, AssetInfo>(key, info));
            }
        }
    }
}
