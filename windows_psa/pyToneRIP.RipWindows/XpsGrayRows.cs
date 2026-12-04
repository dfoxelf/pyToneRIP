// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Threading;
using pyToneRIP.RipCore;
namespace pyToneRIP.RipWindows
{
    // Restartable bounded Gray16 view of Windows' original float32 XPS output.
    // The caller owns the document and must retain it for the lifetime of rows.
    public sealed class XpsGrayRows : IGrayRows,IRgbRows
    {
        private readonly XpsNativeDocument document;
        private readonly int page,rotation,bandRows;
        private readonly float dpiX,dpiY;
        private readonly float[] row;
        private ushort[][] band;
        private float[] floatBand;
        private int floatBandRows;
        private readonly ushort[] rgbScratch;
        private int bandStart=-1;
        public int Width {get;}
        public int Height {get;}
        public int BitsPerSample=>16;
        public XpsGrayRows(XpsNativeDocument document,int page,int width,int height,int rotation,float dpiX,float dpiY,int cacheBytes=16*1024*1024)
        {
            if(document==null || width<=0 || height<=0 || rotation<0 || rotation>3 || cacheBytes<=0) throw new ArgumentException("Invalid XPS raster plan.");
            this.document=document;this.page=page;Width=width;Height=height;this.rotation=rotation;this.dpiX=dpiX;this.dpiY=dpiY;
            bandRows=Math.Max(1,Math.Min(128,(int)Math.Min(int.MaxValue,cacheBytes/((long)width*32))));row=new float[checked(width*4)];rgbScratch=new ushort[width];
        }
        public void ReadRow(int y,ushort[] output,CancellationToken cancel)
        {
            document.EnsureOpen();
            if(y<0 || y>=Height || output==null || output.Length<Width) throw new ArgumentOutOfRangeException(nameof(y));
            cancel.ThrowIfCancellationRequested();
            int start=y/bandRows*bandRows;
            if(start!=bandStart)
            {
                document.BeginPage(page,rotation%2==0?dpiX:dpiY,rotation%2==0?dpiY:dpiX);
                int count=Math.Min(bandRows,Height-start);var raw=new float[checked(Width*count*4)];
                int x=rotation==1 ? Height-start-count:rotation==3?start:0;
                int sy=rotation==2?Height-start-count:rotation%2==0?start:0;
                document.RenderRectangle(x,sy,rotation%2==0?Width:count,rotation%2==0?count:Width,raw,cancel);
                var next=new ushort[count][];
                for(int i=0;i<count;i++)
                {
                    cancel.ThrowIfCancellationRequested();
                    for(int dx=0;dx<Width;dx++)
                    {
                        int source=rotation==0 ? i*Width+dx:rotation==1 ? dx*count+count-1-i:rotation==2 ? (count-1-i)*Width+Width-1-dx:(Width-1-dx)*count+i;
                        Array.Copy(raw,source*4,row,dx*4,4);
                    }
                    next[i]=new ushort[Width];long below,above;
                    GrayConversion.FromScRgb(row,Width,next[i],out below,out above,cancel);
                }
                band=next;floatBand=raw;floatBandRows=count;bandStart=start;
            }
            Array.Copy(band[y-start],output,Width);
        }
        public void ReadRgbRow(int y,ushort[] output,CancellationToken cancel)
        {
            if(output==null || output.Length<checked(Width*3)) throw new ArgumentException("Invalid RGB16 destination.");
            ReadRow(y,rgbScratch,cancel);int i=y-bandStart,count=floatBandRows;
            for(int x=0;x<Width;x++)
            {
                int source=rotation==0?i*Width+x:rotation==1?x*count+count-1-i:rotation==2?(count-1-i)*Width+Width-1-x:(Width-1-x)*count+i;
                Array.Copy(floatBand,source*4,row,x*4,4);
            }
            GrayConversion.ScRgbToRgb16(row,Width,output,cancel);
        }
    }
}
