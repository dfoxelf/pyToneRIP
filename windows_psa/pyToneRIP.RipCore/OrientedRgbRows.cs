// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Threading;
namespace pyToneRIP.RipCore
{
    public sealed class OrientedRgbRows : IRgbRows
    {
        private readonly IRgbRows source;
        private readonly int orientation,bandRows;
        private readonly ushort[] raw;
        private ushort[][] band;
        private int bandStart=-1;
        private readonly object gate=new object();
        public int Width {get;}
        public int Height {get;}
        public int BitsPerSample=>source.BitsPerSample;
        public OrientedRgbRows(IRgbRows source,int orientation,int cacheBytes=16*1024*1024)
        {
            if(source==null || source.Width<=0 || source.Height<=0 || orientation<1 || orientation>8 || cacheBytes<=0) throw new ArgumentException("Invalid RGB orientation.");
            this.source=source;this.orientation=orientation;Width=orientation>=5?source.Height:source.Width;Height=orientation>=5?source.Width:source.Height;
            raw=new ushort[checked(source.Width*3)];bandRows=Math.Max(1,Math.Min(32,(int)Math.Min(int.MaxValue,cacheBytes/((long)Width*6+32))));
        }
        public void ReadRgbRow(int y,ushort[] output,CancellationToken cancel)
        {
            if(y<0 || y>=Height || output==null || output.Length<checked(Width*3)) throw new ArgumentOutOfRangeException(nameof(y));
            cancel.ThrowIfCancellationRequested();
            lock(gate)
            {
                if(orientation<5)
                {
                    source.ReadRgbRow(orientation==3 || orientation==4 ? Height-1-y:y,raw,cancel);
                    if(orientation==2 || orientation==3) for(int x=0;x<Width;x++) Array.Copy(raw,(Width-1-x)*3,output,x*3,3);
                    else Array.Copy(raw,output,Width*3);
                    return;
                }
                int start=y/bandRows*bandRows;
                if(start!=bandStart)
                {
                    int count=Math.Min(bandRows,Height-start);var next=new ushort[count][];for(int i=0;i<count;i++) next[i]=new ushort[checked(Width*3)];
                    for(int sy=0;sy<source.Height;sy++)
                    {
                        cancel.ThrowIfCancellationRequested();source.ReadRgbRow(sy,raw,cancel);
                        for(int i=0;i<count;i++)
                        {
                            int sx=orientation==7 || orientation==8?source.Width-1-(start+i):start+i,dx=orientation==6 || orientation==7?Width-1-sy:sy;
                            Array.Copy(raw,sx*3,next[i],dx*3,3);
                        }
                    }
                    band=next;bandStart=start;
                }
                Array.Copy(band[y-start],output,Width*3);
            }
        }
    }
}
