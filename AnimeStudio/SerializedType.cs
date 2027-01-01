using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace AnimeStudio
{
    public class SerializedType
    {
        public int classID;
        public bool m_IsStrippedType;
        public short m_ScriptTypeIndex = -1;
        public TypeTree m_Type;
        public byte[] m_ScriptID; //Hash128
        public byte[] m_OldTypeHash; //Hash128
        public int[] m_TypeDependencies;
        public string m_KlassName;
        public string m_NameSpace;
        public string m_AsmName;

        public bool Match(params string[] hashes) => hashes.Any(x => x == Convert.ToHexString(m_OldTypeHash));
        public bool HasField(string name) => m_Type?.m_Nodes?.Any(node => node.m_Name == name) == true;
        public TypeTreeNode FindMapKeyNode(string fieldName)
        {
            var nodes = m_Type?.m_Nodes;
            if (nodes == null) return null;
            for (int i = 0; i < nodes.Count; i++)
            {
                if (nodes[i].m_Name != fieldName) continue;
                int baseLevel = nodes[i].m_Level;
                for (int j = i + 1; j < nodes.Count && nodes[j].m_Level > baseLevel; j++)
                {
                    if (nodes[j].m_Level == baseLevel + 3) return nodes[j];
                }
                return null;
            }
            return null;
        }
        public override string ToString()
        {
            var sb = new StringBuilder();
            sb.Append($"classID: {classID} | ");
            sb.Append($"IsStrippedType: {m_IsStrippedType} | ");
            sb.Append($"ScriptTypeIndex: {m_ScriptTypeIndex} | ");
            sb.Append($"KlassName: {m_KlassName} | ");
            sb.Append($"NameSpace: {m_NameSpace} | ");
            sb.Append($"AsmName: {m_AsmName}");
            return sb.ToString();
        }
    }
}
