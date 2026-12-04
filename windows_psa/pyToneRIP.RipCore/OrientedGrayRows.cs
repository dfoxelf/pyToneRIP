// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Threading;

namespace pyToneRIP.RipCore
{
    // TIFF orientation / quarter-turn layout with a bounded transposed band.
    // The source stays owned by its caller; this view never closes it.
    public sealed class OrientedGrayRows : IGrayRows
    {
        private readonly IGrayRows source;
        private readonly int orientation,bandRows;
        private readonly ushort[] raw;
        private readonly object gate=new object();
        private ushort[][] band;
        private int bandStart=-1;
        public int Width {get;}
        public int Height {get;}
        public int BitsPerSample => source.BitsPerSample;

        public OrientedGrayRows(IGrayRows source,int orientation,int cacheBytes=16*1024*1024)
        {
            if (source==null || source.Width<=0 || source.Height<=0 || orientation<1 || orientation>8 || cacheBytes<=0) throw new ArgumentException("Invalid oriented raster.");
            this.source=source;this.orientation=orientation;
            Width=orientation>=5 ? source.Height : source.Width;
            Height=orientation>=5 ? source.Width : source.Height;
            raw=new ushort[source.Width];
            bandRows=Math.Max(1,Math.Min(32,(int)Math.Min(int.MaxValue,cacheBytes/((long)Width*2+32))));
        }
        public void ReadRow(int y,ushort[] output,CancellationToken cancel)
        {
            if(y<0 || y>=Height || output==null || output.Length<Width) throw new ArgumentOutOfRangeException(nameof(y));
            cancel.ThrowIfCancellationRequested();
            lock(gate)
            {
                if(orientation<5)
                {
                    source.ReadRow(orientation==3 || orientation==4 ? Height-1-y : y,raw,cancel);
                    if(orientation==2 || orientation==3) for(int x=0;x<Width;x++) output[x]=raw[Width-1-x];
                    else Array.Copy(raw,output,Width);
                    return;
                }
                int start=y/bandRows*bandRows;
                if(start!=bandStart)
                {
                    int count=Math.Min(bandRows,Height-start);
                    var next=new ushort[count][];
                    for(int i=0;i<count;i++) next[i]=new ushort[Width];
                    for(int sy=0;sy<source.Height;sy++)
                    {
                        cancel.ThrowIfCancellationRequested();source.ReadRow(sy,raw,cancel);
                        for(int i=0;i<count;i++)
                        {
                            // Orientation 5=transpose, 6=clockwise, 7=transverse,
                            // 8=counterclockwise, matching TIFF's stored origin.
                            int sx=orientation==7 || orientation==8 ? source.Width-1-(start+i) : start+i;
                            int dx=orientation==6 || orientation==7 ? Width-1-sy : sy;
                            next[i][dx]=raw[sx];
                        }
                    }
                    band=next;bandStart=start;
                }
                Array.Copy(band[y-start],output,Width);
            }
        }
    }

    // White page with an image at a signed position. Clipping never rescales
    // the image and never changes the precision or screen coordinates.
    public sealed class PlacedGrayRows : IGrayRows
    {
        private readonly IGrayRows source;
        private readonly int left,top;
        private readonly ushort[] row;
        private readonly object gate=new object();
        public int Width {get;}
        public int Height {get;}
        public int BitsPerSample => source.BitsPerSample;
        public PlacedGrayRows(IGrayRows source,int width,int height,int left,int top)
        {
            if(source==null || width<=0 || height<=0) throw new ArgumentException("Invalid placement.");
            this.source=source;Width=width;Height=height;this.left=left;this.top=top;row=new ushort[source.Width];
        }
        public void ReadRow(int y,ushort[] output,CancellationToken cancel)
        {
            if(y<0 || y>=Height || output==null || output.Length<Width) throw new ArgumentOutOfRangeException(nameof(y));
            cancel.ThrowIfCancellationRequested();
            lock(gate)
            {
                ushort white=(ushort)(BitsPerSample==8 ? 255 : 65535);
                for(int x=0;x<Width;x++) output[x]=white;
                long sy=(long)y-top;
                if(sy<0 || sy>=source.Height) return;
                int begin=(int)Math.Max(0L,-(long)left),end=(int)Math.Min(source.Width,(long)Width-left);
                if(begin>=end) return;
                source.ReadRow((int)sy,row,cancel);
                Array.Copy(row,begin,output,left+begin,end-begin);
            }
        }
    }
}
