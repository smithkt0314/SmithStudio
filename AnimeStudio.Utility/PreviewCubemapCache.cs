using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace AnimeStudio
{
    internal sealed class PreviewCubemapCache
    {
        private readonly Dictionary<(string,long), PreviewCubemap> cache = new();
        private long bytes;
        public PreviewCubemap Read(Object source)
        {
            var key=(source.assetsFile.fileName,source.m_PathID);
            if(cache.TryGetValue(key,out var known))return known;
            if(source.type!=ClassIDType.Cubemap)throw new InvalidDataException("Reflection pointer is not a Cubemap.");
            // PGR Cubemap uses the same serialized Texture2D header and six face mip chains.
            var texture=new Texture2D(source.reader);
            if(texture.m_Width!=texture.m_Height || texture.m_Width<=0 || texture.m_Width>2048 || texture.m_MipCount is <1 or >12)
                throw new InvalidDataException("Invalid or oversized lobby cubemap.");
            if(texture.image_data.Size>16*1024*1024-bytes)throw new InvalidDataException("Lobby reflection cache budget reached (16 MiB).");
            var result=new PreviewCubemap {Name=texture.m_Name,Source=source.assetsFile.fileName+":"+source.m_PathID,
                Size=texture.m_Width,MipCount=texture.m_MipCount,Format=texture.m_TextureFormat,Srgb=texture.m_ColorSpace==1};
            if(result.Format==TextureFormat.ARGB32)result.Format=TextureFormat.RGBA32;
            var faceSize=Enumerable.Range(0,result.MipCount).Sum(result.LevelBytes);
            if(texture.image_data.Size<checked(faceSize*6))throw new InvalidDataException("Cubemap face mip chains are truncated.");
            result.Data=texture.image_data.GetData();
            if(texture.m_TextureFormat==TextureFormat.ARGB32)
                for(int i=0;i<result.Data.Length;i+=4)
                {var a=result.Data[i];result.Data[i]=result.Data[i+1];result.Data[i+1]=result.Data[i+2];result.Data[i+2]=result.Data[i+3];result.Data[i+3]=a;}
            bytes+=result.Data.Length;cache.Add(key,result);return result;
        }
    }
}
