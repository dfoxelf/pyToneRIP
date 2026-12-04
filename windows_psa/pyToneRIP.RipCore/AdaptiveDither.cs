// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;

namespace pyToneRIP.RipCore
{
    /// <summary>Restartable row-stream adaptive ED, with independent state per logical ink group.</summary>
    public sealed partial class AdaptiveDither
    {
        private sealed class Group
        {
            internal int[] Channels;
            internal long[][] Current, Next;
            internal uint Random;
            internal int EmptyRows=3;
        }
        private readonly Group[] groups;
        private readonly long[] levels;
        private readonly int width, canvasWidth, x, y, bitDepth, channelCount, scanYOffset;
        private readonly bool serpentine;
        private int row;

        public AdaptiveDither(string[] inks, DropModel drops, int width, int canvasWidth,
                              int x=0, int y=0, bool serpentine=true,
                              uint randomSeed=0x5EED1234, bool coupleLightInks=true,int scanYOffset=0,bool dotAware=false,bool quadRangeAware=false)
        {
            if (inks==null || inks.Length==0 || inks.Any(string.IsNullOrEmpty) || inks.Distinct(StringComparer.Ordinal).Count()!=inks.Length) throw new ArgumentException("Unique inks required.");
            if (drops==null || width<=0 || canvasWidth<=0 || canvasWidth%8!=0 || x<0 || y<0 || x>canvasWidth-width) throw new ArgumentOutOfRangeException();
            this.width=width; this.canvasWidth=canvasWidth; this.x=x; this.y=y;
            this.scanYOffset=scanYOffset;
            this.serpentine=serpentine; channelCount=inks.Length; bitDepth=drops.BitDepth;
            levels=drops.AdaptiveTable();
            if(dotAware||quadRangeAware)
            {
                var members=Enumerable.Range(0,inks.Length).ToArray();
                groups=new[] {new Group {Channels=members,Current=Errors(members.Length,width),Next=Errors(members.Length,width),Random=randomSeed^Crc32(string.Join(",",inks))}};
                dotState=new DotAwareState(inks.Length,width);
                if(quadRangeAware)rangePriority=new QuadRangePriority();
                return;
            }
            var list=new List<Group>();
            var used=new HashSet<int>();
            string[][] pairs=coupleLightInks ? new[] {new[] {"C","M"},new[] {"LC","LM"}} : new[] {new[] {"C","M"}};
            for (int i=0;i<inks.Length;i++)
            {
                if (used.Contains(i)) continue;
                string[] pair=pairs.FirstOrDefault(p=>p.Contains(inks[i]) && p.All(n=>Array.IndexOf(inks,n)>=0));
                int[] members=pair==null ? new[] {i} : pair.Select(n=>Array.IndexOf(inks,n)).ToArray();
                foreach (int member in members) used.Add(member);
                list.Add(new Group {Channels=members,Current=Errors(members.Length,width),Next=Errors(members.Length,width),
                    Random=randomSeed ^ Crc32(string.Join(",",members.Select(n=>inks[n]))) });
            }
            groups=list.ToArray();
        }

        /// <summary>Inputs are 8- or 16-bit codes selected by each LUT's length. Output is [channel][bit][byte].</summary>
        public byte[][][] ProcessRow(ushort[][] codes, ushort[][] luts, CancellationToken cancellation=default(CancellationToken))
        {
            if (codes==null || luts==null || codes.Length!=channelCount || luts.Length!=channelCount) throw new ArgumentException("Channel count mismatch.");
            var output=new byte[channelCount][][];
            for (int c=0;c<channelCount;c++)
            {
                if (codes[c]==null || codes[c].Length!=width || luts[c]==null || (luts[c].Length!=256 && luts[c].Length!=65536)) throw new ArgumentException("Code row or LUT precision mismatch.");
                foreach (ushort code in codes[c]) if (code>=luts[c].Length) throw new ArgumentException("Code exceeds LUT precision.");
                output[c]=new byte[bitDepth][];
                for (int b=0;b<bitDepth;b++) output[c][b]=new byte[canvasWidth/8];
            }
            cancellation.ThrowIfCancellationRequested();
            foreach (Group group in groups)
            {
                bool active=false;
                foreach (int c in group.Channels)
                    for (int column=0;column<width;column++) if (luts[c][codes[c][column]]!=0) {active=true;break;}
                group.EmptyRows=active ? 0 : Math.Min(4,group.EmptyRows+1);
                if (group.EmptyRows>=4)
                {
                    foreach (var error in group.Current) Array.Clear(error,0,error.Length);
                    foreach (var error in group.Next) Array.Clear(error,0,error.Length);
                    continue;
                }
                foreach (var error in group.Next) Array.Clear(error,0,error.Length);
                if(dotState!=null&&channelCount>1)ScanDotAware(group,codes,luts,output,cancellation);
                else Scan(group,codes,luts,output,cancellation);
                var swap=group.Current; group.Current=group.Next; group.Next=swap;
            }
            row++;
            return output;
        }

        private void Scan(Group group,ushort[][] codes,ushort[][] luts,byte[][][] output,CancellationToken cancellation)
        {
            int count=group.Channels.Length;
            var original=new long[count]; var adjusted=new long[count]; var candidate=new long[count];
            var quantum=new long[count]; var noise=new long[count]; var strengths=new long[count]; var selected=new int[count];
            int direction=serpentine && ((y+row+scanYOffset)&1)!=0 ? -1 : 1;
            for (int column=direction<0 ? width-1 : 0;column>=0 && column<width;column+=direction)
            {
                if ((column&2047)==0) cancellation.ThrowIfCancellationRequested();
                int index=column+1;
                for (int c=0;c<count;c++)
                {
                    int channel=group.Channels[c];
                    original[c]=luts[channel][codes[channel][column]]>>1;
                    adjusted[c]=original[c]-group.Current[c][index];
                    if (original[c]!=0)
                    {
                        group.Random=unchecked(group.Random*0x343fd+0x269ec3);
                        long entry=levels[256+(original[c]>>8)];
                        noise[c]=((group.Random>>16)&255)*((entry>>16)&255);
                        strengths[c]=(entry>>24)&255;
                    }
                    else {noise[c]=0;strengths[c]=0;}
                    candidate[c]=adjusted[c]-noise[c]; quantum[c]=0; selected[c]=0;
                }
                if (count==2)
                {
                    long strength=Math.Min(strengths[0],strengths[1]);
                    long minimum=Math.Min(original[0],original[1]);
                    if (minimum==0) strength=0;
                    else
                    {
                        long ratio=Math.Abs(original[0]-original[1])*255/minimum;
                        if (ratio>510) strength=Math.Max(0,strength+510-ratio);
                    }
                    long gate=candidate[0]+candidate[1]+(256-strength)*127;
                    if (candidate[0]>0 && gate>0)
                    {
                        Select(candidate[0],out quantum[0],out selected[0]);
                        gate+=noise[0]-quantum[0];
                    }
                    if (candidate[1]>0 && gate>0) Select(candidate[1],out quantum[1],out selected[1]);
                }
                else if (candidate[0]>0) Select(candidate[0],out quantum[0],out selected[0]);
                for (int c=0;c<count;c++)
                {
                    int channel=group.Channels[c];
                    for (int b=0;b<bitDepth;b++) if ((selected[c]&(1<<b))!=0) output[channel][b][(x+column)>>3]|=(byte)(0x80>>((x+column)&7));
                    long residual=quantum[c]-adjusted[c], half=residual>>1, quarter=half>>1, sixteenth=quarter>>2;
                    long adaptive=(residual<=16383 ? residual : Math.Max(32767-residual,0))>>2;
                    int neighbour=column+direction;
                    if (neighbour>=0 && neighbour<width)
                    {
                        group.Current[c][neighbour+1]+=adaptive-sixteenth+half;
                        group.Next[c][neighbour+1]+=sixteenth;
                    }
                    neighbour=column-direction;
                    if (neighbour>=0 && neighbour<width) group.Next[c][neighbour+1]+=quarter-sixteenth;
                    group.Next[c][index]+=residual+sixteenth-adaptive-quarter-half;
                }
            }
        }

        private void Select(long candidate,out long quantum,out int code)
        {
            int index=(int)Math.Max(0,Math.Min(2047,256+((candidate-1)>>8)));
            long entry=levels[index]; quantum=((entry>>8)&255)*257; code=(int)(entry&255);
        }
        private static long[][] Errors(int channels,int width) => Enumerable.Range(0,channels).Select(c=>new long[width+2]).ToArray();
        private static uint Crc32(string text)
        {
            uint crc=0xffffffff;
            foreach (byte value in Encoding.UTF8.GetBytes(text))
            {
                crc^=value;
                for (int i=0;i<8;i++) crc=(crc>>1)^((crc&1)!=0 ? 0xedb88320u : 0u);
            }
            return crc^0xffffffff;
        }
    }
}
