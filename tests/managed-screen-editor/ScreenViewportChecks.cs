using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using pyToneRIP.RipCore;

internal static class ScreenViewportChecks
{
    private sealed class Rows:IGrayRows
    {
        public int Width {get;set;}=64;public int Height {get;set;}=32;public int BitsPerSample {get;set;}
        public void ReadRow(int y,ushort[] row,CancellationToken cancel){for(int x=0;x<Width;x++)row[x]=(ushort)(((x*17+y*31)&255)*(BitsPerSample==16?257:1));}
    }
    private static void Check(bool value,string name){if(!value)throw new Exception(name);}
    private static int Main()
    {
        try
        {
            string[] inks={"C","M","Y","K"};double[] sizes={.2,.46,1};
            foreach(int bits in new[]{8,16})foreach(string algorithm in new[]{"AM Rosette","Hybrid AM/FM","Uniform Rosette"})
            {
                var source=new Rows {BitsPerSample=bits};var raw=bits==16?QuadRuntime.CompileRaw16(0,0,1):QuadRuntime.CompileRaw8(0,0,1);var tables=inks.Select(_=>raw).ToArray();
                var settings=new ScreenDesignOptions {AngleSet=algorithm=="Uniform Rosette"?"legacy":"set_1",Channels=new[]{new ScreenChannelOptions {Ink="K",PhaseU=.25,PhaseV=.375}}};
                var inspection=new ScreenInspection(algorithm,inks,tables,sizes,2,720,1440,150,40,settings);var expected=inspection.Render(source,null,17,-23,CancellationToken.None);var sampler=inspection.Prepare(CancellationToken.None);var row=new ushort[source.Width];
                Check(ReferenceEquals(sampler,inspection.Prepare(CancellationToken.None)),"Prepared screens were rebuilt.");
                for(int y=0;y<source.Height;y++){source.ReadRow(y,row,CancellationToken.None);for(int x=0;x<source.Width;x++)for(int c=0;c<inks.Length;c++)Check(sampler.Code(c,x+17,y-23,row[x])==expected[c][y*source.Width+x],"Sampler differs from print pipeline: "+algorithm+" / "+bits);}
                Console.WriteLine("PASS exact production codes + persistent screen: "+algorithm+" / "+bits);
            }
            var lut=QuadRuntime.CompileRaw8(0,0,1);var screen=new ScreenInspection("AM Rosette",inks,inks.Select(_=>lut).ToArray(),sizes,2,1440,1440,150,45,new ScreenDesignOptions());var prepared=screen.Prepare(CancellationToken.None);
            Func<int,int,int,ushort> input=(c,x,y)=>(ushort)((x*13+y*23+c*37)&255);
            var cache=new ScreenViewportCache(prepared,input);var palette=new byte[4][];
            for(int c=0;c<4;c++){palette[c]=new byte[12];for(int code=0;code<4;code++)for(int rgb=0;rgb<3;rgb++)palette[c][code*3+rgb]=(byte)(code==0?255:255-(code*37+c*11+rgb*17)%230);}
            cache.SetPalette(palette);
            double left=-17,top=-23,nw=53.75,nh=41.125;int ow=67,oh=49;
            var result=cache.Render(left,top,nw,nh,ow,oh,CancellationToken.None);Check(result.NewTiles==4,"Initial tile count.");
            for(int y=0;y<oh;y++)for(int x=0;x<ow;x++)
            {
                double x0=left+x*nw/ow,x1=left+(x+1)*nw/ow,y0=top+y*nh/oh,y1=top+(y+1)*nh/oh,area=(x1-x0)*(y1-y0);var sums=new double[3];
                for(int yy=(int)Math.Floor(y0);yy<(int)Math.Ceiling(y1);yy++)for(int xx=(int)Math.Floor(x0);xx<(int)Math.Ceiling(x1);xx++)
                {
                    var color=new[]{255.0,255,255};for(int c=0;c<4;c++){int code=prepared.Code(c,xx,yy,input(c,xx,yy));for(int rgb=0;rgb<3;rgb++)color[rgb]*=palette[c][code*3+rgb]/255.0;}
                    double weight=(Math.Min(x1,xx+1)-Math.Max(x0,xx))*(Math.Min(y1,yy+1)-Math.Max(y0,yy));for(int rgb=0;rgb<3;rgb++)sums[rgb]+=Math.Floor(color[rgb]+.5)*weight;
                }
                for(int rgb=0;rgb<3;rgb++)Check(Math.Abs(result.Bgra[(y*ow+x)*4+2-rgb]-Math.Round(sums[rgb]/area))<=1,"Fractional area filter or negative tile seam.");
            }
            var hit=cache.Render(left,top,nw,nh,ow,oh,CancellationToken.None);Check(hit.NewTiles==0&&hit.CachedTiles==4&&hit.Bgra.SequenceEqual(result.Bgra),"Repeated view did not reuse tiles.");
            hit=cache.Render(-5,-12,40,30,128,100,CancellationToken.None);Check(hit.NewTiles==0,"Pan/zoom recomputed overlapping tiles.");
            var codes=cache.ReadCodes(-11,-9,47,41,CancellationToken.None);for(int y=0;y<41;y++)for(int x=0;x<47;x++)for(int c=0;c<4;c++)Check(codes[c][y*47+x]==prepared.Code(c,x-11,y-9,input(c,x-11,y-9)),"Tile code extraction.");
            Console.WriteLine("PASS exact area filtering, negative coordinates, tile seams, pan/zoom cache, native codes");
            var before=codes.Select(c=>(byte[])c.Clone()).ToArray();
            var neutral=ScreenDisplayPalette.Create(sizes,new[]{new byte[]{0,255,255},new byte[]{255,0,255},new byte[]{255,255,0},new byte[]{0,0,0}},new[]{true,true,true,true},true,new[]{100.0,50,20,5});
            Check(neutral[0][9]<neutral[1][9]&&neutral[1][9]<neutral[2][9]&&neutral[2][9]<neutral[3][9],"Relative monochrome strength has no effect.");
            cache.SetPalette(neutral);var mono=cache.Render(left,top,nw,nh,ow,oh,CancellationToken.None);Check(mono.NewTiles==0,"Monochrome recomputed native tiles.");
            for(int i=0;i<mono.Bgra.Length;i+=4)Check(mono.Bgra[i]==mono.Bgra[i+1]&&mono.Bgra[i]==mono.Bgra[i+2],"Monochrome has a color cast.");
            var after=cache.ReadCodes(-11,-9,47,41,CancellationToken.None);for(int c=0;c<4;c++)Check(before[c].SequenceEqual(after[c]),"Display strength changed drop codes.");
            Console.WriteLine("PASS monochrome, relative strengths and unchanged cached native codes");

            var clock=Stopwatch.StartNew();var large=new ScreenViewportCache(prepared,(c,x,y)=>128);large.SetPalette(palette);
            var first=large.Render(-1344,-1344,2688,2688,500,500,CancellationToken.None);long cold=clock.ElapsedMilliseconds;clock.Restart();
            Check(first.NewTiles==484,"Large viewport must exceed the former 256-tile limit.");
            for(int i=0;i<5;i++)
            {
                var moved=large.Render(-1344+i*3,-1344+i*2,2688,2688,500,500,CancellationToken.None);
                Check(moved.NewTiles==0&&moved.CachedTiles==484,"Panning discarded visible native codes.");
            }
            Console.WriteLine("BENCH 484 native tiles, 500x500 screen: first="+cold+" ms; cached pan average="+(clock.ElapsedMilliseconds/5.0).ToString("0.0")+" ms; cold tiles="+first.NewTiles);
            var oldSource=new Rows {Width=1360,Height=1360,BitsPerSample=8};clock.Restart();screen.Render(oldSource,null,0,0,CancellationToken.None);Console.WriteLine("BENCH previous full native raster stage only="+clock.ElapsedMilliseconds+" ms (without its color composition)");
            return 0;
        }
        catch(Exception error){Console.Error.WriteLine(error);return 1;}
    }
}
