// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
namespace pyToneRIP.RipCore
{
    public interface IRgbRows
    {
        int Width {get;}
        int Height {get;}
        int BitsPerSample {get;}
        void ReadRgbRow(int y,ushort[] rgb,CancellationToken cancel);
    }
    public sealed class CalibrationRows
    {
        private sealed class Cached {internal ushort[][] Coverage;internal LinkedListNode<int> Node;}
        private readonly IGrayRows gray;
        private readonly IRgbRows rgb;
        private readonly int bits,limit,maximum,cacheRows;
        private readonly string[] inks;
        private readonly int[,] selectors;
        private readonly int[] first,last;
        private readonly ushort[] source;
        private readonly Dictionary<int,Cached> cache=new Dictionary<int,Cached>();
        private readonly LinkedList<int> lru=new LinkedList<int>();
        private readonly object gate=new object();
        public int Width {get;}
        public int Height {get;}
        private CalibrationRows(IGrayRows gray,IRgbRows rgb,string[] inks,int inkLimit,int processingBits,CancellationToken cancel,int cacheBytes)
        {
            if(inks==null || inks.Length==0 || inks.Any(string.IsNullOrEmpty) || inks.Distinct(StringComparer.Ordinal).Count()!=inks.Length || inkLimit<0 || inkLimit>100 || (processingBits!=8 && processingBits!=16) || cacheBytes<=0 || (gray==null)==(rgb==null)) throw new ArgumentException("Invalid calibration source or ink selection.");
            this.gray=gray;this.rgb=rgb;this.inks=(string[])inks.Clone();limit=inkLimit;bits=processingBits;maximum=(1<<bits)-1;
            Width=gray?.Width??rgb.Width;Height=gray?.Height??rgb.Height;
            if(Width<=0 || Height<=0) throw new ArgumentException("Invalid calibration image geometry.");
            cacheRows=Math.Max(1,Math.Min(64,(int)Math.Min(int.MaxValue,cacheBytes/((long)inks.Length*Width*2+128))));
            if(gray!=null)
            {
                if(gray.BitsPerSample!=processingBits) throw new ArgumentException("Calibration grayscale precision differs from processing precision.");
                source=new ushort[Width];int begin=-1,end=-1;
                for(int y=0;y<Height;y++)
                {
                    gray.ReadRow(y,source,cancel);
                    if(source.Any(value=>value<250*(bits==16?257:1))) {if(begin<0) begin=y;end=y+1;}
                }
                if(begin<0) throw new ArgumentException("Per-channel calibration image contains no target rows.");
                if(end-begin<inks.Length) throw new ArgumentException("Per-channel calibration image is too short for selected inks.");
                first=new int[inks.Length];last=new int[inks.Length];
                for(int c=0;c<inks.Length;c++) {first[c]=begin+(end-begin)*c/inks.Length;last[c]=begin+(end-begin)*(c+1)/inks.Length;}
            }
            else
            {
                if(rgb.BitsPerSample!=8 && rgb.BitsPerSample!=16) throw new ArgumentException("RGB calibration source must have unsigned 8- or 16-bit samples.");
                source=new ushort[checked(Width*3)];selectors=new int[256,256];for(int r=0;r<256;r++) for(int b=0;b<256;b++) selectors[r,b]=-1;
                int[] red={127,191,223,239,247,251,253,254,255,255},blue={255,255,255,255,255,255,255,255,127,191};
                string[] names={"K","C","M","Y","LC","LM","LK","LLK","O","G"};
                for(int i=0;i<names.Length;i++)
                {
                    string ink=names[i];if(ink=="K" && !inks.Contains(ink,StringComparer.Ordinal)) ink=new[] {"PK","MK"}.FirstOrDefault(name=>inks.Contains(name,StringComparer.Ordinal))??ink;
                    int channel=Array.IndexOf(inks,ink);if(channel>=0) selectors[red[i],blue[i]]=channel;
                }
            }
        }
        public static CalibrationRows PerChannel(IGrayRows source,string[] inks,int inkLimit,CancellationToken cancel,int cacheBytes=8*1024*1024)=>new CalibrationRows(source,null,inks,inkLimit,source.BitsPerSample,cancel,cacheBytes);
        public static CalibrationRows RgbSelectors(IRgbRows source,string[] inks,int inkLimit,int processingBits,CancellationToken cancel,int cacheBytes=8*1024*1024)=>new CalibrationRows(null,source,inks,inkLimit,processingBits,cancel,cacheBytes);
        // Views emit BlackIsZero so sizing/rotation uses the ordinary grayscale
        // path. The dither pipeline then recovers exact raw ink coverage codes.
        public IGrayRows GrayView(string ink=null)
        {
            int channel=ink==null?-1:Array.IndexOf(inks,ink);if(ink!=null && channel<0) throw new ArgumentException("Calibration ink is not selected: "+ink);return new View(this,channel);
        }
        private void Read(int y,int channel,ushort[] output,CancellationToken cancel)
        {
            if(y<0 || y>=Height || output==null || output.Length<Width) throw new ArgumentOutOfRangeException(nameof(y));
            cancel.ThrowIfCancellationRequested();
            lock(gate)
            {
                Cached value;
                if(cache.TryGetValue(y,out value)) {lru.Remove(value.Node);lru.AddLast(value.Node);}
                else
                {
                    var coverage=new ushort[inks.Length][];for(int c=0;c<inks.Length;c++) coverage[c]=new ushort[Width];
                    if(gray!=null)
                    {
                        gray.ReadRow(y,source,cancel);
                        for(int c=0;c<inks.Length;c++) if(y>=first[c] && y<last[c])
                            for(int x=0;x<Width;x++) coverage[c][x]=(ushort)(((maximum-source[x])*limit+(bits==16?50:0))/100);
                    }
                    else
                    {
                        rgb.ReadRgbRow(y,source,cancel);int scale=rgb.BitsPerSample==16?257:1;
                        for(int x=0;x<Width;x++)
                        {
                            if((x&4095)==0) cancel.ThrowIfCancellationRequested();int r=source[3*x],g=source[3*x+1],b=source[3*x+2];
                            if(r>255*scale || g>255*scale || b>255*scale) throw new ArgumentException("Calibration RGB sample exceeds source precision.");
                            if(r%scale!=0 || b%scale!=0) continue;int c=selectors[r/scale,b/scale];if(c<0) continue;
                            int amount=(255*scale-g)*(257/scale);coverage[c][x]=(ushort)(bits==16?(amount*limit+50)/100:amount*limit/(100*257));
                        }
                    }
                    if(cache.Count>=cacheRows) {int oldest=lru.First.Value;lru.RemoveFirst();cache.Remove(oldest);}
                    value=new Cached {Coverage=coverage,Node=lru.AddLast(y)};cache.Add(y,value);
                }
                for(int x=0;x<Width;x++)
                {
                    int amount=channel>=0?value.Coverage[channel][x]:0;
                    if(channel<0) for(int c=0;c<inks.Length;c++) amount=Math.Max(amount,value.Coverage[c][x]);
                    output[x]=(ushort)(maximum-amount);
                }
            }
        }
        private sealed class View : IGrayRows
        {
            private readonly CalibrationRows owner;private readonly int channel;
            internal View(CalibrationRows owner,int channel) {this.owner=owner;this.channel=channel;}
            public int Width=>owner.Width;
            public int Height=>owner.Height;
            public int BitsPerSample=>owner.bits;
            public void ReadRow(int y,ushort[] output,CancellationToken cancel)=>owner.Read(y,channel,output,cancel);
        }
    }
}
