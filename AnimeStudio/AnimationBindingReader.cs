using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace AnimeStudio
{
    // Walk serialized layout, skipping bulk curve arrays instead of constructing keyframes.
    // Unknown layouts and legacy clips use the existing complete parser.
    internal static class AnimationBindingReader
    {
        private static readonly ConcurrentDictionary<string, Layout> layouts = new();
        private sealed class Layout
        {
            public TypeTreeNode[] Nodes;
            public int[] End, Parent, Fixed;
            public bool[] Target;
            public int Binding = -1, Legacy = -1;
            public bool Supported;
            public Layout(TypeTree tree)
            {
                Nodes = tree.m_Nodes.ToArray(); End = new int[Nodes.Length]; Parent = new int[Nodes.Length];
                Fixed = new int[Nodes.Length]; Target = new bool[Nodes.Length];
                var stack = new Stack<int>();
                for (int i=0;i<Nodes.Length;i++)
                {
                    while(stack.Count>0 && Nodes[stack.Peek()].m_Level>=Nodes[i].m_Level) End[stack.Pop()]=i;
                    Parent[i]=stack.Count>0?stack.Peek():-1; stack.Push(i);
                    if(Nodes[i].m_Name=="m_ClipBindingConstant") Binding=i;
                    if(Nodes[i].m_Name=="m_Legacy") Legacy=i;
                }
                while(stack.Count>0)End[stack.Pop()]=Nodes.Length;
                bool streamed=false,dense=false,constant=false;
                for(int i=Nodes.Length-1;i>=0;i--)
                {
                    var n=Nodes[i];var parent=Parent[i]>=0?Nodes[Parent[i]]:null;
                    var observed=i==Binding || i==Legacy || (parent?.m_Type=="StreamedClip" && n.m_Name=="curveCount")
                        || (parent?.m_Type=="DenseClip" && n.m_Name is "m_CurveCount" or "m_FrameCount")
                        || (parent?.m_Type=="ConstantClip" && n.m_Name=="data");
                    if(parent?.m_Type=="StreamedClip" && n.m_Name=="curveCount")streamed=true;
                    if(parent?.m_Type=="DenseClip" && n.m_Name=="m_CurveCount")dense=true;
                    if(parent?.m_Type=="ConstantClip" && n.m_Name=="data")constant=true;
                    Target[i] |= observed;
                    if(Parent[i]>=0)Target[Parent[i]]|=Target[i];
                    if(n.m_Type is "string" or "Array" or "TypelessData")Fixed[i]=-1;
                    else if(n.m_ByteSize>=0)Fixed[i]=n.m_ByteSize;
                    else
                    {
                        int size=0;
                        for(int child=i+1;child<End[i];child=End[child])
                        { if(Fixed[child]<0){size=-1;break;} size+=Fixed[child];if((Nodes[child].m_MetaFlag&0x4000)!=0)size=(size+3)&~3; }
                        Fixed[i]=size;
                    }
                }
                Supported=Binding>=0 && Legacy>=0 && streamed && dense && constant;
            }
        }

        public static bool TryRead(ObjectReader reader, out AnimationClipBindings result)
        {
            result=null;
            if(reader.version[0]!=2022 || reader.Game.Type is not (GameType.PGR_CN_JP_TW or GameType.PGR_GLB_KR)
                || reader.serializedType?.m_Type?.m_Nodes is not {Count:>0})return false;
            var hash=Convert.ToHexString(reader.serializedType.m_OldTypeHash);
            if(layouts.Count>128)layouts.Clear();
            var layout=layouts.GetOrAdd(hash,_=>new Layout(reader.serializedType.m_Type));
            if(!layout.Supported)return false;
            bool legacy=false,streamed=false,constant=false;uint dense=0,frames=0;
            AnimationClipBindingConstant bindings=null;
            void Seek(long bytes)
            {
                var end=checked(reader.Position+bytes);
                if(bytes<0 || end>reader.byteStart+reader.byteSize)throw new InvalidDataException("Animation field exceeds object bounds.");
                reader.Position=end;
            }
            void Walk(int index)
            {
                var node=layout.Nodes[index];
                if(index==layout.Binding){bindings=new AnimationClipBindingConstant(reader);return;}
                if(index==layout.Legacy){legacy=reader.ReadBoolean();return;}
                var parent=layout.Parent[index]>=0?layout.Nodes[layout.Parent[index]]:null;
                if(parent?.m_Type=="StreamedClip" && node.m_Name=="curveCount")streamed=(node.m_ByteSize==2?reader.ReadUInt16():reader.ReadUInt32())>0;
                else if(parent?.m_Type=="DenseClip" && node.m_Name=="m_CurveCount")dense=reader.ReadUInt32();
                else if(parent?.m_Type=="DenseClip" && node.m_Name=="m_FrameCount")frames=reader.ReadUInt32();
                else if(node.m_Type is "string" or "TypelessData")
                { Seek(reader.ReadInt32());if(node.m_Type=="string")reader.AlignStream(); }
                else if(node.m_Type=="Array")
                {
                    var count=reader.ReadInt32();if(count<0)throw new InvalidDataException("Negative animation array length.");
                    var element=index+2;
                    if(parent?.m_Name=="data" && layout.Parent[layout.Parent[index]]>=0
                        && layout.Nodes[layout.Parent[layout.Parent[index]]].m_Type=="ConstantClip")constant=count>0;
                    var stride=layout.Fixed[element];
                    if(stride>=0 && !layout.Target[element])
                    {
                        if((layout.Nodes[element].m_MetaFlag&0x4000)!=0)stride=(stride+3)&~3;
                        Seek(checked((long)stride*count));
                    }
                    else for(int i=0;i<count;i++)Walk(element);
                }
                else if(layout.Fixed[index]>=0 && !layout.Target[index])Seek(layout.Fixed[index]);
                else for(int child=index+1;child<layout.End[index] && bindings==null && !legacy;child=layout.End[child])Walk(child);
                if((node.m_MetaFlag&0x4000)!=0)reader.AlignStream();
            }
            try
            {
                reader.Reset(); Walk(0);
                if(legacy || bindings==null)return false;
                var hashes=new HashSet<uint>();var morphs=new List<MorphClipBinding>();
                if(streamed || dense>0 && frames>0 || constant)
                    foreach(var binding in bindings.genericBindings)
                    {
                        if(binding.typeID==ClassIDType.Transform && binding.attribute is >=1 and <=4)hashes.Add(binding.path);
                        else if(binding.typeID==ClassIDType.SkinnedMeshRenderer)morphs.Add(new(binding.path,binding.attribute));
                    }
                result=new(hashes.OrderBy(h=>h).ToArray(),Array.Empty<string>(),Morphs:morphs.ToArray());
                return true;
            }
            catch(Exception e)when(e is EndOfStreamException or InvalidDataException or ArgumentException or OverflowException){return false;}
        }
    }
}
