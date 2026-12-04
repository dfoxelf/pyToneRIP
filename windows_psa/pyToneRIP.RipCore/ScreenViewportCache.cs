// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Threading;

namespace pyToneRIP.RipCore
{
    public sealed class ScreenViewportFrame
    {
        public byte[] Bgra {get;internal set;}
        public int Width {get;internal set;}
        public int Height {get;internal set;}
        public int NewTiles {get;internal set;}
        public int CachedTiles {get;internal set;}
    }
    /// <summary>Native 128-pixel tiles + summed-area color filtering. Reuses overlap on pan/zoom.</summary>
    public sealed class ScreenViewportCache
    {
        private const int Side=128,Stride=Side+1;
        // Per scene: at most 32 MiB of persistent codes and 32 MiB of RGB pixels.
        // The editor retains at most two prepared scenes. Codes survive color eviction.
        private const int CodeBudget=32*1024*1024,ColorBudget=32*1024*1024;
        private const int ColorBytes=3*Side*Side+256;
        private sealed class Tile
        {
            internal byte[][] Codes;
            internal bool Packed;
            internal int Bytes;
            internal LinkedListNode<long> Node;
            internal int Code(int channel,int pixel)=>Packed?(Codes[channel][pixel>>2]>>((pixel&3)*2))&3:Codes[channel][pixel];
        }
        private sealed class ColorTile
        {
            internal readonly byte[] Rgb=new byte[3*Side*Side];
            internal int PaletteRevision=-1;
            internal LinkedListNode<long> Node;
        }
        private sealed class PrefixTile
        {
            internal readonly int[] R=new int[Stride*Stride],G=new int[Stride*Stride],B=new int[Stride*Stride];
        }
        private readonly ScreenInspectionSampler sampler;
        private readonly Func<int,int,int,ushort> input;
        private readonly Action<int,int,byte[][]> tileGenerated;
        private readonly Dictionary<long,Tile> tiles=new Dictionary<long,Tile>();
        private readonly LinkedList<long> lru=new LinkedList<long>();
        private readonly Dictionary<long,ColorTile> colors=new Dictionary<long,ColorTile>();
        private readonly LinkedList<long> colorLru=new LinkedList<long>();
        private readonly byte[][] raw;
        // Summed-area arrays are needed only while filtering the current tile.
        private readonly PrefixTile prefix=new PrefixTile();
        private ColorTile scratchColor;
        private int codeBytes,viewX0,viewY0,viewX1,viewY1;
        private int paletteRevision;
        private byte[][] palette;
        private int[] colorLookup,powers;
        private readonly object gate=new object();
        public ScreenViewportCache(ScreenInspectionSampler sampler,Func<int,int,int,ushort> input)
            :this(sampler,input,null) { }
        // Optional editor observer; CPU caching does not require a GPU consumer.
        public ScreenViewportCache(ScreenInspectionSampler sampler,Func<int,int,int,ushort> input,Action<int,int,byte[][]> tileGenerated)
        {
            this.sampler=sampler??throw new ArgumentNullException(nameof(sampler));this.input=input??throw new ArgumentNullException(nameof(input));this.tileGenerated=tileGenerated;
            raw=new byte[sampler.Channels][];for(int c=0;c<raw.Length;c++)raw[c]=new byte[Side*Side];
        }
        // Per-channel code -> [R,G,B] transmission. Visibility changes only recolor cached codes.
        public void SetPalette(byte[][] codeRgb)
        {
            if(codeRgb==null||codeRgb.Length!=sampler.Channels)throw new ArgumentException("Invalid screen palette.");
            lock(gate)
            {
                bool same=palette!=null;
                if(same)for(int c=0;c<codeRgb.Length;c++)
                {if(palette[c].Length!=codeRgb[c].Length){same=false;break;}for(int i=0;i<codeRgb[c].Length;i++)if(palette[c][i]!=codeRgb[c][i]){same=false;break;}}
                if(same)return;
                palette=new byte[codeRgb.Length][];for(int c=0;c<palette.Length;c++)palette[c]=(byte[])codeRgb[c].Clone();paletteRevision++;
                long combinations=1;powers=new int[palette.Length];
                for(int c=0;c<palette.Length;c++){powers[c]=(int)Math.Min(int.MaxValue,combinations);combinations*=palette[c].Length/3;if(combinations>65536)break;}
                colorLookup=combinations<=65536?new int[(int)combinations]:null;
                if(colorLookup!=null)for(int i=0;i<colorLookup.Length;i++)
                {
                    int remaining=i;double r=255,g=255,b=255;
                    for(int c=0;c<palette.Length;c++){int radix=palette[c].Length/3,code=(remaining%radix)*3;remaining/=radix;r*=palette[c][code]/255.0;g*=palette[c][code+1]/255.0;b*=palette[c][code+2]/255.0;}
                    colorLookup[i]=((int)(r+.5)<<16)|((int)(g+.5)<<8)|(int)(b+.5);
                }
            }
        }
        private static long Key(int x,int y)=>((long)x<<32)|(uint)y;
        private bool Visible(long key)
        {int x=(int)(key>>32),y=(int)key;return x>=viewX0&&x<viewX1&&y>=viewY0&&y<viewY1;}
        private LinkedListNode<long> Outside(LinkedList<long> list)
        {var node=list.First;while(node!=null&&Visible(node.Value))node=node.Next;return node;}
        private void SetView(int x0,int y0,int x1,int y1)
        {viewX0=x0;viewY0=y0;viewX1=x1;viewY1=y1;}
        private bool MakeCodeRoom(int bytes)
        {
            while(codeBytes+bytes>CodeBudget)
            {
                var old=Outside(lru);
                // An oversized view must not evict its own overlap as it is traversed.
                // Leave misses transient instead of repeatedly flushing the whole view.
                if(old==null)return false;
                codeBytes-=tiles[old.Value].Bytes;tiles.Remove(old.Value);lru.Remove(old);
                ColorTile color;if(colors.TryGetValue(old.Value,out color))
                {colors.Remove(old.Value);colorLru.Remove(color.Node);color.Node=null;scratchColor=color;}
            }
            return true;
        }
        private Tile Pack()
        {
            bool packed=true;
            for(int c=0;c<raw.Length&&packed;c++)for(int p=0;p<Side*Side;p++)if(raw[c][p]>3){packed=false;break;}
            var tile=new Tile {Codes=new byte[raw.Length][],Packed=packed,Bytes=256+raw.Length*24};
            for(int c=0;c<raw.Length;c++)
            {
                if(packed)
                {
                    var codes=new byte[Side*Side/4];
                    for(int p=0;p<codes.Length;p++){int i=p*4;codes[p]=(byte)(raw[c][i]|raw[c][i+1]<<2|raw[c][i+2]<<4|raw[c][i+3]<<6);}
                    tile.Codes[c]=codes;
                }
                else tile.Codes[c]=(byte[])raw[c].Clone();
                tile.Bytes+=tile.Codes[c].Length;
            }
            return tile;
        }
        private void Notify(int tx,int ty)
        {
            if(tileGenerated==null)return;
            // Observers may retain their input. The sampling buffer is reused internally.
            var copy=new byte[raw.Length][];for(int c=0;c<copy.Length;c++)copy[c]=(byte[])raw[c].Clone();
            tileGenerated(tx,ty,copy);
        }
        private Tile Get(int tx,int ty,CancellationToken cancel,ref int created,ref int hit)
        {
            long key=Key(tx,ty);Tile tile;
            if(tiles.TryGetValue(key,out tile))
            {
                hit++;lru.Remove(tile.Node);lru.AddLast(tile.Node);
                if(tileGenerated!=null)
                {
                    for(int c=0;c<raw.Length;c++)for(int p=0;p<Side*Side;p++)raw[c][p]=(byte)tile.Code(c,p);
                    Notify(tx,ty);
                }
            }
            else
            {
                cancel.ThrowIfCancellationRequested();sampler.ReadBlock(tx*Side,ty*Side,Side,Side,input,raw,cancel);
                Notify(tx,ty);tile=Pack();created++;
                if(MakeCodeRoom(tile.Bytes)){tile.Node=lru.AddLast(key);tiles.Add(key,tile);codeBytes+=tile.Bytes;}
            }
            return tile;
        }
        private ColorTile Color(long key,Tile codes,CancellationToken cancel)
        {
            ColorTile t;
            if(colors.TryGetValue(key,out t))
            {
                colorLru.Remove(t.Node);colorLru.AddLast(t.Node);
                if(t.PaletteRevision==paletteRevision)return t;
            }
            else
            {
                t=scratchColor??new ColorTile();scratchColor=null;
                if(codes.Node!=null)
                {
                    if((colors.Count+1)*ColorBytes>ColorBudget)
                    {
                        var old=Outside(colorLru);
                        if(old!=null)
                        {
                            var recycled=colors[old.Value];colors.Remove(old.Value);colorLru.Remove(old);
                            scratchColor=t;t=recycled;t.Node=null;
                        }
                    }
                    if((colors.Count+1)*ColorBytes<=ColorBudget)
                    {t.Node=colorLru.AddLast(key);colors.Add(key,t);}
                }
                if(t.Node==null)scratchColor=t;
            }
            // Never mark a cancelled recolor as a completed table.
            t.PaletteRevision=-1;
            for(int y=0;y<Side;y++)
            {
                cancel.ThrowIfCancellationRequested();
                for(int x=0;x<Side;x++)
                {
                    int p=y*Side+x;
                    if(colorLookup!=null)
                    {
                        int code=0;for(int c=0;c<sampler.Channels;c++)code+=codes.Code(c,p)*powers[c];int rgb=colorLookup[code];t.Rgb[p*3]=(byte)(rgb>>16);t.Rgb[p*3+1]=(byte)(rgb>>8);t.Rgb[p*3+2]=(byte)rgb;
                    }
                    else
                    {
                        double r=255,g=255,b=255;for(int c=0;c<sampler.Channels;c++){int code=codes.Code(c,p)*3;r*=palette[c][code]/255.0;g*=palette[c][code+1]/255.0;b*=palette[c][code+2]/255.0;}
                        t.Rgb[p*3]=(byte)(r+.5);t.Rgb[p*3+1]=(byte)(g+.5);t.Rgb[p*3+2]=(byte)(b+.5);
                    }
                }
            }
            t.PaletteRevision=paletteRevision;
            return t;
        }
        private PrefixTile Integrate(ColorTile color,CancellationToken cancel)
        {
            var t=prefix;var rgb=color.Rgb;
            for(int y=0;y<Side;y++)
            {
                cancel.ThrowIfCancellationRequested();int sr=0,sg=0,sb=0;
                for(int x=0;x<Side;x++)
                {
                    int p=(y*Side+x)*3;sr+=rgb[p];sg+=rgb[p+1];sb+=rgb[p+2];int i=(y+1)*Stride+x+1;
                    t.R[i]=t.R[i-Stride]+sr;t.G[i]=t.G[i-Stride]+sg;t.B[i]=t.B[i-Stride]+sb;
                }
            }
            return t;
        }
        private static void Prefix(PrefixTile t,double x,double y,double sign,double[] output,int destination)
        {
            int ix=Math.Min(Side-1,(int)x),iy=Math.Min(Side-1,(int)y);double fx=x-ix,fy=y-iy;int i=iy*Stride+ix;
            double a=(1-fx)*(1-fy)*sign,b=fx*(1-fy)*sign,c=(1-fx)*fy*sign,d=fx*fy*sign;
            output[destination]+=t.R[i]*a+t.R[i+1]*b+t.R[i+Stride]*c+t.R[i+Stride+1]*d;
            output[destination+1]+=t.G[i]*a+t.G[i+1]*b+t.G[i+Stride]*c+t.G[i+Stride+1]*d;
            output[destination+2]+=t.B[i]*a+t.B[i+1]*b+t.B[i+Stride]*c+t.B[i+Stride+1]*d;
        }
        public ScreenViewportFrame Render(double left,double top,double nativeWidth,double nativeHeight,int width,int height,CancellationToken cancel)
        {
            if(width<=0||height<=0||width>4096||height>4096||nativeWidth<=0||nativeHeight<=0||double.IsNaN(nativeWidth)||double.IsNaN(nativeHeight)||double.IsInfinity(nativeWidth)||double.IsInfinity(nativeHeight)||double.IsNaN(left)||double.IsNaN(top)||double.IsInfinity(left)||double.IsInfinity(top)||left<int.MinValue+Side||top<int.MinValue+Side||left+nativeWidth>int.MaxValue-Side||top+nativeHeight>int.MaxValue-Side)throw new ArgumentException("Invalid screen viewport.");
            lock(gate)
            {
                if(palette==null)throw new InvalidOperationException("Screen palette is required.");
                var output=new byte[checked(width*height*4)];int created=0,hit=0;
                int tx0=(int)Math.Floor(left/Side),ty0=(int)Math.Floor(top/Side),tx1=(int)Math.Ceiling((left+nativeWidth)/Side),ty1=(int)Math.Ceiling((top+nativeHeight)/Side);
                SetView(tx0,ty0,tx1,ty1);
                var accum=new double[checked(width*height*3)];double sx=nativeWidth/width,sy=nativeHeight/height;
                for(int ty=ty0;ty<ty1;ty++)for(int tx=tx0;tx<tx1;tx++)
                {
                    cancel.ThrowIfCancellationRequested();var codes=Get(tx,ty,cancel,ref created,ref hit);var tile=Integrate(Color(Key(tx,ty),codes,cancel),cancel);
                    double ox=tx*(double)Side,oy=ty*(double)Side;
                    int px0=Math.Max(0,(int)Math.Floor((ox-left)/sx)),px1=Math.Min(width,(int)Math.Ceiling((ox+Side-left)/sx));
                    int py0=Math.Max(0,(int)Math.Floor((oy-top)/sy)),py1=Math.Min(height,(int)Math.Ceiling((oy+Side-top)/sy));
                    for(int y=py0;y<py1;y++)for(int x=px0;x<px1;x++)
                    {
                        double x0=Math.Max(0,left+x*sx-ox),x1=Math.Min(Side,left+(x+1)*sx-ox),y0=Math.Max(0,top+y*sy-oy),y1=Math.Min(Side,top+(y+1)*sy-oy);int p=(y*width+x)*3;
                        Prefix(tile,x1,y1,1,accum,p);Prefix(tile,x0,y1,-1,accum,p);Prefix(tile,x1,y0,-1,accum,p);Prefix(tile,x0,y0,1,accum,p);
                    }
                }
                double area=sx*sy;for(int i=0;i<width*height;i++){output[i*4]=(byte)Math.Max(0,Math.Min(255,Math.Round(accum[i*3+2]/area)));output[i*4+1]=(byte)Math.Max(0,Math.Min(255,Math.Round(accum[i*3+1]/area)));output[i*4+2]=(byte)Math.Max(0,Math.Min(255,Math.Round(accum[i*3]/area)));output[i*4+3]=255;}
                return new ScreenViewportFrame {Bgra=output,Width=width,Height=height,NewTiles=created,CachedTiles=hit};
            }
        }
        public byte[][] ReadCodes(int left,int top,int width,int height,CancellationToken cancel)
        {
            lock(gate)
            {
                var result=new byte[sampler.Channels][];for(int c=0;c<result.Length;c++)result[c]=new byte[checked(width*height)];int created=0,hit=0;
                int tx0=(int)Math.Floor(left/(double)Side),ty0=(int)Math.Floor(top/(double)Side),tx1=(int)Math.Ceiling((left+(double)width)/Side),ty1=(int)Math.Ceiling((top+(double)height)/Side);
                SetView(tx0,ty0,tx1,ty1);
                for(int ty=ty0;ty<ty1;ty++)for(int tx=tx0;tx<tx1;tx++)
                {
                    var t=Get(tx,ty,cancel,ref created,ref hit);int x0=Math.Max(left,tx*Side),x1=Math.Min(left+width,(tx+1)*Side),y0=Math.Max(top,ty*Side),y1=Math.Min(top+height,(ty+1)*Side);
                    for(int y=y0;y<y1;y++)for(int c=0;c<result.Length;c++)
                    {
                        int source=(y-ty*Side)*Side+x0-tx*Side,destination=(y-top)*width+x0-left;
                        for(int x=x0;x<x1;x++)result[c][destination++]=(byte)t.Code(c,source++);
                    }
                }
                return result;
            }
        }
    }
}
