// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Text;
using System.Threading;

namespace pyToneRIP.RipCore
{
    public enum VariableDitherKind { Ostromoukhov, ZhouFang, EntropyZhouFang, X2Y1 }

    /// <summary>One-channel, multilevel variable-coefficient ED with persistent row and noise state.</summary>
    public sealed class VariableDither
    {
        private readonly VariableDitherKind kind;
        private readonly DropModel drops;
        private readonly int width,canvasWidth,x,y,height,xOffset,yOffset;
        private readonly bool serpentine;
        private readonly uint seed;
        private readonly double entropyStrength;
        private readonly double[] endpoints;
        private readonly double[,] coefficients;
        private readonly short[] noise;
        private double[] current,next;
        private int row,emptyRows=3,noiseIndex;

        public VariableDither(VariableDitherKind kind,DropModel drops,string ink,int width,int height,int canvasWidth,
                              int x=0,int y=0,int xOffset=0,int yOffset=0,bool serpentine=true,uint seed=0x5EED1234,double entropyStrength=7.6)
        {
            if (drops==null || string.IsNullOrEmpty(ink) || width<=0 || height<=0 || canvasWidth<=0 || canvasWidth%8!=0 || x<0 || y<0 || x>canvasWidth-width || double.IsNaN(entropyStrength) || double.IsInfinity(entropyStrength)) throw new ArgumentException("Invalid diffusion geometry.");
            this.kind=kind;this.drops=drops;this.width=width;this.height=height;this.canvasWidth=canvasWidth;
            this.x=x;this.y=y;this.xOffset=xOffset;this.yOffset=yOffset;this.serpentine=serpentine;this.seed=seed;this.entropyStrength=entropyStrength;
            current=new double[width+2];next=new double[width+2];endpoints=new double[drops.Values.Length];
            for (int i=0;i<endpoints.Length;i++) endpoints[i]=drops.Values[i]/65535.0;
            coefficients=kind==VariableDitherKind.Ostromoukhov ? DiffusionTables.Ostromoukhov : DiffusionTables.ZhouFang;
            if (kind==VariableDitherKind.X2Y1) noise=NoiseSequence(seed^Crc32(ink));
        }

        public byte[][] ProcessRow(ushort[] codes,ushort[] nextCodes,ushort[] lut,double[] highpass=null,CancellationToken cancellation=default(CancellationToken))
        {
            if (codes==null || codes.Length!=width || lut==null || (lut.Length!=256 && lut.Length!=65536) || row>=height) throw new ArgumentException("Invalid diffusion row or precision.");
            if (row+1<height && (nextCodes==null || nextCodes.Length!=width)) throw new ArgumentException("Next source row is required for clipped error propagation.");
            if (kind==VariableDitherKind.EntropyZhouFang && (highpass==null || highpass.Length!=width)) throw new ArgumentException("Entropy diffusion requires a high-pass row.");
            var output=new byte[drops.BitDepth][];
            for (int b=0;b<output.Length;b++) output[b]=new byte[canvasWidth/8];
            bool active=false;
            for (int i=0;i<width;i++)
            {
                if (codes[i]>=lut.Length || (nextCodes!=null && nextCodes[i]>=lut.Length)) throw new ArgumentException("Code exceeds LUT precision.");
                if (lut[codes[i]]!=0) active=true;
            }
            emptyRows=active ? 0 : Math.Min(4,emptyRows+1);
            if (emptyRows>=4) {Array.Clear(current,0,current.Length);Array.Clear(next,0,next.Length);row++;return output;}
            int direction=serpentine && (row&1)!=0 ? -1 : 1;
            for (int column=direction<0 ? width-1 : 0;column>=0 && column<width;column+=direction)
            {
                if ((column&2047)==0) cancellation.ThrowIfCancellationRequested();
                int index=column+1;
                double original=lut[codes[column]]/65535.0,adjusted=original+current[index];
                if (kind!=VariableDitherKind.X2Y1) adjusted=Clamp(adjusted);
                int level=Math.Max(0,Math.Min(255,(int)(adjusted*255)));
                int upper=1;
                while (upper+1<endpoints.Length && adjusted>endpoints[upper]) upper++;
                double lower=endpoints[upper-1],higher=endpoints[upper],fraction=(adjusted-lower)/(higher-lower),threshold;
                if (kind==VariableDitherKind.Ostromoukhov) threshold=.5;
                else if (kind==VariableDitherKind.X2Y1)
                {
                    double originalFraction=Clamp((original-lower)/(higher-lower));
                    int position=(int)(originalFraction*65535+.5);
                    if (position>32767) position=65535-position;
                    int knot=position>>9,rest=position&511;
                    int amplitude=(int)((DiffusionTables.Amplitudes[knot]*(512-rest)+DiffusionTables.Amplitudes[knot+1]*rest)/512.0);
                    threshold=.5;
                    if (amplitude>0)
                    {
                        int perturbation=(int)(noise[noiseIndex]*amplitude/16384.0);
                        noiseIndex=(noiseIndex+1)&32767;threshold-=perturbation/65535.0;
                    }
                }
                else
                {
                    threshold=(128.0+(Hash(column+x+xOffset,row+y+yOffset,seed)&127)*DiffusionTables.ThresholdModulation[level])/255.0;
                    if (kind==VariableDitherKind.EntropyZhouFang) threshold+=entropyStrength*Entropy(adjusted)*highpass[column];
                    threshold=Clamp(threshold);
                }
                bool high=fraction>=threshold;
                double error=adjusted-(high ? higher : lower);
                int code=drops.Codes[high ? upper : upper-1];
                int future=column+direction;
                if (kind==VariableDitherKind.X2Y1)
                {
                    if (future>=0 && future<width) current[future+1]+=error*(11.0/19.0);
                    if (row+1<height)
                    {
                        int diagonal=column-direction;
                        if (diagonal>=0 && diagonal<width) next[diagonal+1]+=error*(3.0/19.0);
                        next[index]+=error*(4.0/19.0);
                        if (future>=0 && future<width) next[future+1]+=error*(1.0/19.0);
                    }
                }
                else
                {
                    if (future>=0 && future<width) Accumulate(current,future+1,lut[codes[future]]/65535.0,error*coefficients[level,0]);
                    if (row+1<height)
                    {
                        int diagonal=column-direction;
                        if (diagonal>=0 && diagonal<width) Accumulate(next,diagonal+1,lut[nextCodes[diagonal]]/65535.0,error*coefficients[level,1]);
                        Accumulate(next,index,lut[nextCodes[column]]/65535.0,error*coefficients[level,2]);
                    }
                }
                for (int b=0;b<output.Length;b++) if ((code&(1<<b))!=0) output[b][(x+column)>>3]|=(byte)(0x80>>((x+column)&7));
            }
            var swap=current;current=next;next=swap;Array.Clear(next,0,next.Length);row++;
            return output;
        }

        private static double Clamp(double value) => Math.Max(0,Math.Min(1,value));
        private static void Accumulate(double[] errors,int index,double original,double contribution) {errors[index]=Clamp(original+errors[index]+contribution)-original;}
        private static double Entropy(double value)
        {
            if (value<=0 || value>=1) return 0;
            double position=value*65536;int index=(int)position;double fraction=position-index;
            return DiffusionTables.Entropy[index]+fraction*(DiffusionTables.Entropy[index+1]-DiffusionTables.Entropy[index]);
        }
        private static uint Hash(int x,int y,uint seed)
        {
            unchecked {uint value=seed^((uint)x*0x9e3779b1u)^((uint)y*0x85ebca77u);value^=value>>16;value*=0x7feb352du;value^=value>>15;value*=0x846ca68bu;return value^(value>>16);}
        }
        private static uint Crc32(string value)
        {
            uint crc=0xffffffff;
            foreach (byte b in Encoding.UTF8.GetBytes(value)) {crc^=b;for (int i=0;i<8;i++) crc=(crc>>1)^((crc&1)!=0 ? 0xedb88320u : 0u);}
            return crc^0xffffffff;
        }
        private sealed class Mt19937
        {
            private readonly uint[] state=new uint[624];private int position=624;
            internal Mt19937(uint seed) {state[0]=seed;unchecked {for (int i=1;i<624;i++) state[i]=1812433253u*(state[i-1]^(state[i-1]>>30))+(uint)i;}}
            internal uint Next()
            {
                if (position>=624)
                {
                    for (int i=0;i<624;i++) {uint y=(state[i]&0x80000000u)|(state[(i+1)%624]&0x7fffffffu);state[i]=state[(i+397)%624]^(y>>1)^((y&1)!=0 ? 0x9908b0dfu : 0u);}
                    position=0;
                }
                uint value=state[position++];value^=value>>11;value^=(value<<7)&0x9d2c5680u;value^=(value<<15)&0xefc60000u;return value^(value>>18);
            }
        }
        private static short[] NoiseSequence(uint seed)
        {
            var random=new Mt19937(seed);var noise=new short[32768];
            for (int i=0;i<noise.Length;i++) noise[i]=(short)(i-16384);
            for (int i=1;i<noise.Length;i++)
            {
                ulong bound=(ulong)i+1,limit=(0x100000000UL/bound)*bound,draw;
                do {draw=random.Next();} while (draw>=limit);
                int other=(int)(draw%bound);short swap=noise[i];noise[i]=noise[other];noise[other]=swap;
            }
            return noise;
        }
    }
}
