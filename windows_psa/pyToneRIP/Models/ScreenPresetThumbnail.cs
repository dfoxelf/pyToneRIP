using System;

namespace pyToneRIP.Models
{
    // Optional embedded illustration. Never participates in printer settings or screen preparation.
    internal static class ScreenPresetThumbnail
    {
        internal const int MaxBytes=300*1024;
        internal static byte[] Decode(string base64)
        {
            if(string.IsNullOrEmpty(base64)||base64.Length>((MaxBytes+2)/3)*4)return null;
            byte[] bytes;
            try {bytes=Convert.FromBase64String(base64);}catch(FormatException){return null;}
            if(bytes.Length<33||bytes.Length>MaxBytes)return null;
            byte[] signature={137,80,78,71,13,10,26,10};
            for(int i=0;i<signature.Length;i++)if(bytes[i]!=signature[i])return null;
            if(bytes[8]!=0||bytes[9]!=0||bytes[10]!=0||bytes[11]!=13||bytes[12]!=73||bytes[13]!=72||bytes[14]!=68||bytes[15]!=82)return null;
            uint w=Read32(bytes,16),h=Read32(bytes,20);
            return w>=1&&w<=256&&h>=1&&h<=256?bytes:null;
        }
        private static uint Read32(byte[] data,int i)=>((uint)data[i]<<24)|((uint)data[i+1]<<16)|((uint)data[i+2]<<8)|data[i+3];
    }
}
