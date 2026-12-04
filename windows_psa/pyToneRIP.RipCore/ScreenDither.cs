// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace pyToneRIP.RipCore
{
    public sealed class ThresholdMatrix
    {
        public int Width { get; }
        public int Height { get; }
        private readonly ushort[] samples;
        public ThresholdMatrix(int width,int height,ushort[] samples)
        {
            if (width<=0 || height<=0 || samples==null || samples.Length!=checked(width*height)) throw new ArgumentException("Invalid threshold matrix.");
            Width=width;Height=height;this.samples=(ushort[])samples.Clone();
        }
        public ushort this[int x,int y] => samples[y*Width+x];
        public ThresholdMatrix Transpose()
        {
            var result=new ushort[samples.Length];
            for (int y=0;y<Height;y++) for (int x=0;x<Width;x++) result[x*Height+y]=this[x,y];
            return new ThresholdMatrix(Height,Width,result);
        }
        public static ThresholdMatrix FromRanks(int width,int height,byte[] raw,string expectedHash)
        {
            if (raw==null || width<=0 || height<=0 || raw.Length!=checked(width*height*2) || (long)width*height>65536) throw new ArgumentException("Invalid rank matrix.");
            if (expectedHash!=null)
                using (var hash=SHA256.Create())
                    if (!string.Equals(BitConverter.ToString(hash.ComputeHash(raw)).Replace("-",""),expectedHash,StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Rank matrix hash mismatch.");
            int count=width*height;
            var result=new ushort[count]; var seen=new bool[count];
            for (int i=0;i<count;i++)
            {
                int rank=raw[2*i]|raw[2*i+1]<<8;
                if (rank>=count || seen[rank]) throw new InvalidDataException("Incomplete rank permutation.");
                seen[rank]=true;result[i]=(ushort)((long)rank*65536/count);
            }
            return new ThresholdMatrix(width,height,result);
        }
        public static ThresholdMatrix Fast()
        {
            var result=new ushort[64*64];var seed=new[] {0,2,3,1};
            for (int y=0;y<64;y++) for (int x=0;x<64;x++)
            {
                int value=0,divisor=1,weight=1024;
                for (int iteration=0;iteration<6;iteration++)
                {
                    value+=seed[((y*3%64)/divisor)%2+(((x*5%64)/divisor)%2)*2]*weight;
                    divisor*=2;weight/=4;
                }
                result[y*64+x]=(ushort)(value*16);
            }
            return new ThresholdMatrix(64,64,result);
        }
    }

    public enum ScreenKind { Ordered, VeryFast, BlueNoise }

    /// <summary>Stateless row screening with global placement and deterministic per-ink FM phases.</summary>
    public sealed class ScreenDither
    {
        private readonly ThresholdMatrix matrix;
        private readonly DropModel drops;
        private readonly ScreenKind kind;
        private readonly int xOffset,yOffset,phaseX,phaseY;
        private readonly uint seed;
        public ScreenDither(ThresholdMatrix matrix,DropModel drops,ScreenKind kind,string ink,int xOffset=0,int yOffset=0)
        {
            if (matrix==null || drops==null || string.IsNullOrEmpty(ink)) throw new ArgumentNullException();
            this.matrix=matrix;this.drops=drops;this.kind=kind;this.xOffset=xOffset;this.yOffset=yOffset;
            int index=Array.IndexOf(new[] {"K","C","M","Y","LC","LM"},ink);
            if (index<0)
                using (var hash=SHA256.Create()) {byte[] data=hash.ComputeHash(Encoding.UTF8.GetBytes(ink));index=data[0]|data[1]<<8;}
            phaseX=matrix.Width/4*(index%4);phaseY=matrix.Height/4*((index/4)%4);
            seed=unchecked(0x0b10e750u^((uint)(index+1)*0x9e3779b1u));
        }

        public byte[][] ProcessRow(ushort[] codes,ushort[] lut,int canvasWidth,int x,int y,CancellationToken cancellation=default(CancellationToken))
        {
            if (codes==null || codes.Length==0 || lut==null || (lut.Length!=256 && lut.Length!=65536) || canvasWidth<=0 || canvasWidth%8!=0 || x<0 || y<0 || x>canvasWidth-codes.Length) throw new ArgumentException("Invalid screen row.");
            var output=new byte[drops.BitDepth][];
            for (int b=0;b<output.Length;b++) output[b]=new byte[canvasWidth/8];
            int sy=checked(y+yOffset+(kind==ScreenKind.BlueNoise ? phaseY : 0));
            int localY=Mod(sy,matrix.Height),tileY=(sy-localY)/matrix.Height;
            uint tx=0,ty=0;
            int sx=checked(x+xOffset+(kind==ScreenKind.BlueNoise ? phaseX : 0));
            int localX=Mod(sx,matrix.Width),my=localY;
            for (int column=0;column<codes.Length;column++)
            {
                if ((column&2047)==0) cancellation.ThrowIfCancellationRequested();
                if (codes[column]>=lut.Length) throw new ArgumentException("Source exceeds LUT precision.");
                int mx=localX;
                if (kind==ScreenKind.BlueNoise)
                {
                    if (column==0 || localX==0)
                    {
                        int tileX=(sx+column-localX)/matrix.Width;
                        tx=Hash(tileX,tileY,seed);ty=Hash(tileX,tileY,seed^0xa511e9b3u);
                        my=Mod(((ty&0x80000000u)!=0 ? matrix.Height-1-localY : localY)+(int)(ty%(uint)matrix.Height),matrix.Height);
                    }
                    mx=Mod(((tx&0x80000000u)!=0 ? matrix.Width-1-localX : localX)+(int)(tx%(uint)matrix.Width),matrix.Width);
                }
                int value=lut[codes[column]],threshold=matrix[mx,my];
                int code=kind==ScreenKind.VeryFast
                    ? (value!=0 && value>=threshold ? drops.Codes[drops.Codes.Length-1] : 0)
                    : drops.OrderedCode(value,threshold);
                for (int b=0;b<output.Length;b++) if ((code&(1<<b))!=0) output[b][(x+column)>>3]|=(byte)(0x80>>((x+column)&7));
                if (++localX==matrix.Width) localX=0;
            }
            return output;
        }
        private static int Mod(int value,int modulus) {int result=value%modulus;return result<0 ? result+modulus : result;}
        private static uint Hash(int x,int y,uint seed)
        {
            unchecked
            {
                uint value=seed^((uint)x*0x9e3779b1u)^((uint)y*0x85ebca77u);
                value^=value>>16;value*=0x7feb352du;value^=value>>15;value*=0x846ca68bu;value^=value>>16;
                return value;
            }
        }
    }
}
