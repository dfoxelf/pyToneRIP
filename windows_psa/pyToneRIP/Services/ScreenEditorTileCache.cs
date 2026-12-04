using System;
using System.Collections.Generic;
using System.Threading;
using pyToneRIP.RipCore;

namespace pyToneRIP.Services
{
    // Editor-only immutable packed drop codes. One byte per native pixel for up
    // to four channels. Never exports large per-angle threshold textures.
    internal sealed class ScreenEditorTileCache
    {
        internal const int Side=128,Capacity=1024;
        internal sealed class Tile
        {
            internal int X,Y;
            internal byte[] Codes;
            internal LinkedListNode<long> Node;
            internal long Key=>KeyOf(X,Y);
        }
        private readonly ScreenInspectionSampler sampler;
        private readonly Func<int,int,int,ushort> source;
        private readonly Dictionary<long,Tile> tiles=new Dictionary<long,Tile>();
        private readonly LinkedList<long> lru=new LinkedList<long>();
        private HashSet<long> capture;
        internal bool Enabled=true;
        internal ScreenEditorTileCache(ScreenInspectionSampler sampler,Func<int,int,int,ushort> source)
        {this.sampler=sampler;this.source=source;}
        internal static long KeyOf(int x,int y)=>((long)x<<32)|(uint)y;
        internal static int TileCount(double left,double top,double width,double height)
        {
            double x=Math.Ceiling((left+width)/Side)-Math.Floor(left/Side);
            double y=Math.Ceiling((top+height)/Side)-Math.Floor(top/Side);
            return x>0&&y>0&&x*y<=Capacity?(int)(x*y):Capacity+1;
        }
        private static void Bounds(double left,double top,double width,double height,out int x0,out int y0,out int x1,out int y1)
        {x0=(int)Math.Floor(left/Side);y0=(int)Math.Floor(top/Side);x1=(int)Math.Ceiling((left+width)/Side);y1=(int)Math.Ceiling((top+height)/Side);}
        internal int Available(double left,double top,double width,double height)
        {
            Bounds(left,top,width,height,out int x0,out int y0,out int x1,out int y1);int count=0;
            for(int y=y0;y<y1;y++)for(int x=x0;x<x1;x++)if(tiles.ContainsKey(KeyOf(x,y)))count++;
            return count;
        }
        internal void Observe(int x,int y,byte[][] codes)
        {
            long key=KeyOf(x,y);
            if(!Enabled||capture!=null&&!capture.Contains(key)||tiles.ContainsKey(key))return;
            Add(x,y,codes,capture);
        }
        internal void CaptureView(double left,double top,double width,double height)
        {
            Bounds(left,top,width,height,out int x0,out int y0,out int x1,out int y1);
            capture=new HashSet<long>();for(int y=y0;y<y1;y++)for(int x=x0;x<x1;x++)capture.Add(KeyOf(x,y));
        }
        private Tile Add(int x,int y,byte[][] codes,HashSet<long> pinned)
        {
            var packed=new byte[Side*Side];
            for(int c=0;c<codes.Length;c++)for(int p=0;p<packed.Length;p++)packed[p]|=(byte)(codes[c][p]<<(c*2));
            var tile=new Tile {X=x,Y=y,Codes=packed};tile.Node=lru.AddLast(tile.Key);tiles.Add(tile.Key,tile);
            while(tiles.Count>Capacity)
            {
                var old=lru.First;while(old!=null&&pinned!=null&&pinned.Contains(old.Value))old=old.Next;
                if(old==null)throw new InvalidOperationException("Editor viewport exceeds tile capacity.");
                tiles.Remove(old.Value);lru.Remove(old);
            }
            return tile;
        }
        internal List<Tile> Read(double left,double top,double width,double height,CancellationToken cancel,out int created,out int cached)
        {
            Bounds(left,top,width,height,out int x0,out int y0,out int x1,out int y1);
            var pinned=new HashSet<long>();for(int y=y0;y<y1;y++)for(int x=x0;x<x1;x++)pinned.Add(KeyOf(x,y));
            if(pinned.Count>Capacity)throw new InvalidOperationException("Editor viewport exceeds tile capacity.");
            var result=new List<Tile>(pinned.Count);created=cached=0;
            for(int y=y0;y<y1;y++)for(int x=x0;x<x1;x++)
            {
                cancel.ThrowIfCancellationRequested();Tile tile;
                if(tiles.TryGetValue(KeyOf(x,y),out tile)){cached++;lru.Remove(tile.Node);lru.AddLast(tile.Node);}
                else
                {
                    var codes=new byte[sampler.Channels][];for(int c=0;c<codes.Length;c++)codes[c]=new byte[Side*Side];
                    sampler.ReadBlock(x*Side,y*Side,Side,Side,source,codes,cancel);
                    tile=Add(x,y,codes,pinned);created++;
                }
                result.Add(tile);
            }
            return result;
        }
    }
}
