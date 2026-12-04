using System;
using System.Collections.Generic;
using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Effects;
using Windows.Foundation;
using Windows.Graphics.DirectX;

namespace pyToneRIP.Services
{
    // All graphics resources are owned by the editor UI thread. The worker
    // passes immutable native tiles; existing atlas slots are never re-uploaded.
    internal sealed class ScreenEditorGpuRenderer:IDisposable
    {
        private sealed class Slot {internal int Index;internal ScreenEditorTileCache.Tile Tile;internal LinkedListNode<long> Node;}
        private readonly byte[] shader;
        private readonly CanvasDevice device;
        private readonly Dictionary<long,Slot> slots=new Dictionary<long,Slot>();
        private readonly LinkedList<long> lru=new LinkedList<long>();
        private CanvasBitmap atlas;
        private byte[] atlasBytes;
        private ScreenEditorTileCache owner;
        internal ScreenEditorGpuRenderer(byte[] shader,CanvasDevice device=null){this.shader=shader;this.device=device??CanvasDevice.GetSharedDevice();}
        internal static bool Eligible(double left,double top,double nativeWidth,double nativeHeight,int width,int height,int channels,int drops)
        {
            return (long)width*height>=256*256&&channels>=1&&channels<=4&&drops<=3
                &&nativeWidth/width<=16&&nativeHeight/height<=16
                &&left>int.MinValue+128&&top>int.MinValue+128
                &&left+nativeWidth<int.MaxValue-128&&top+nativeHeight<int.MaxValue-128
                &&ScreenEditorTileCache.TileCount(left,top,nativeWidth,nativeHeight)<=ScreenEditorTileCache.Capacity;
        }
        private static byte[] Colors(byte[][] palette)
        {
            var bytes=new byte[16*16*4];
            for(int i=0;i<256;i++)
            {
                double r=255,g=255,b=255;bool valid=true;
                for(int c=0;c<palette.Length;c++)
                {
                    int code=((i>>(c*2))&3)*3;if(code+2>=palette[c].Length){valid=false;break;}
                    r*=palette[c][code]/255.0;g*=palette[c][code+1]/255.0;b*=palette[c][code+2]/255.0;
                }
                if(valid){bytes[i*4]=(byte)(b+.5);bytes[i*4+1]=(byte)(g+.5);bytes[i*4+2]=(byte)(r+.5);}bytes[i*4+3]=255;
            }
            return bytes;
        }
        internal CanvasBitmap Render(ScreenEditorTileCache source,List<ScreenEditorTileCache.Tile> tiles,byte[][] palette,double left,double top,double nativeWidth,double nativeHeight,int width,int height)
        {
            using(var effect=new PixelShaderEffect(shader))
            {
                if(!effect.IsSupported(device))throw new NotSupportedException("Editor pixel shader is unavailable on this device.");
                // A single alpha byte stores all four two-bit channel codes.
                // The atlas uses 16 MiB rather than a 64 MiB BGRA allocation.
                if(atlas==null){atlasBytes=new byte[4096*4096];atlas=CanvasBitmap.CreateFromBytes(device,atlasBytes,4096,4096,DirectXPixelFormat.A8UIntNormalized,96);}
                if(!ReferenceEquals(owner,source)){slots.Clear();lru.Clear();owner=source;}
                var pinned=new HashSet<long>();foreach(var tile in tiles)pinned.Add(tile.Key);
                int x0=(int)Math.Floor(left/128),y0=(int)Math.Floor(top/128);
                int columns=(int)Math.Ceiling((left+nativeWidth)/128)-x0,rows=(int)Math.Ceiling((top+nativeHeight)/128)-y0;
                var map=new byte[columns*rows*4];var changed=new List<Slot>();
                foreach(var tile in tiles)
                {
                    Slot slot;
                    if(slots.TryGetValue(tile.Key,out slot)){lru.Remove(slot.Node);lru.AddLast(slot.Node);}
                    else
                    {
                        int index=slots.Count;
                        if(index==ScreenEditorTileCache.Capacity)
                        {
                            var oldest=lru.First;while(oldest!=null&&pinned.Contains(oldest.Value))oldest=oldest.Next;
                            if(oldest==null)throw new InvalidOperationException("Editor GPU tile capacity exceeded.");
                            index=slots[oldest.Value].Index;slots.Remove(oldest.Value);lru.Remove(oldest);
                        }
                        slot=new Slot {Index=index,Node=lru.AddLast(tile.Key)};slots.Add(tile.Key,slot);
                    }
                    if(!ReferenceEquals(slot.Tile,tile))
                    {
                        int ax=(slot.Index&31)*128,ay=(slot.Index>>5)*128;
                        for(int y=0;y<128;y++)Buffer.BlockCopy(tile.Codes,y*128,atlasBytes,(ay+y)*4096+ax,128);
                        slot.Tile=tile;changed.Add(slot);
                    }
                    int m=((tile.Y-y0)*columns+tile.X-x0)*4;
                    map[m+2]=(byte)slot.Index;map[m+1]=(byte)(slot.Index>>8);map[m+3]=255;
                }
                // Batch a cold/large upload into one command, while small pans
                // transfer only changed 128x128 tiles.
                if(changed.Count>32)atlas.SetPixelBytes(atlasBytes);
                else foreach(var slot in changed)atlas.SetPixelBytes(slot.Tile.Codes,(slot.Index&31)*128,(slot.Index>>5)*128,128,128);
                using(var tileMap=CanvasBitmap.CreateFromBytes(device,map,columns,rows,DirectXPixelFormat.B8G8R8A8UIntNormalized,96))
                using(var colors=CanvasBitmap.CreateFromBytes(device,Colors(palette),16,16,DirectXPixelFormat.B8G8R8A8UIntNormalized,96))
                {
                    effect.Source1=atlas;effect.Source2=tileMap;effect.Source3=colors;
                    effect.Source1Interpolation=effect.Source2Interpolation=effect.Source3Interpolation=CanvasImageInterpolation.NearestNeighbor;
                    effect.Source1Mapping=effect.Source2Mapping=effect.Source3Mapping=SamplerCoordinateMapping.Unknown;
                    effect.Properties["ViewLeft"]=new Vector2((float)(left-x0*128.0),(float)(top-y0*128.0));
                    effect.Properties["NativeSize"]=new Vector2((float)nativeWidth,(float)nativeHeight);
                    effect.Properties["OutputSize"]=new Vector2(width,height);
                    var target=new CanvasRenderTarget(device,width,height,96);
                    try {using(var drawing=target.CreateDrawingSession())drawing.DrawImage(effect,Vector2.Zero,new Rect(0,0,width,height));return target;}
                    catch {target.Dispose();throw;}
                }
            }
        }
        public void Dispose(){atlas?.Dispose();atlas=null;atlasBytes=null;slots.Clear();lru.Clear();owner=null;}
    }
}
