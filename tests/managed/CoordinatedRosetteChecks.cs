// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using System.Threading;
namespace pyToneRIP.RipCore.Checks
{
    internal static class CoordinatedRosetteChecks
    {
        internal static int Run()
        {
            foreach(bool hex in new[]{false,true})foreach(int count in new[]{1,4,8})foreach(var dpi in new[]{new[]{1440,1440},new[]{1440,720}})
            {
                var drops=new DropModel(new[]{.18,.44,1.0},2);var inks=Enumerable.Range(0,count+1).Select(i=>"Ink"+i).ToArray();
                var luts=Enumerable.Range(0,count).Select(c=>Enumerable.Range(0,256).Select(i=>(ushort)(i*257*(c+1)/(count+1))).ToArray()).Concat(new[]{new ushort[256]}).ToArray();
                var set=CoordinatedRosetteScreens.Build(inks,luts,drops,dpi[0],dpi[1],150,45,hex,CancellationToken.None);
                Require(set.Count==set.Width*set.Height && set.MinimumBeatLpi>0,"Coordinated domain is invalid.");
                double gx=set.M1*(double)dpi[0]/set.Count,gy=set.N1*(double)dpi[1]/set.Count,hx=-set.N*(double)dpi[0]/set.Count,hy=set.M*(double)dpi[1]/set.Count;
                // Independent enumeration checks the Gauss-reduced spectral bound.
                double shortest=double.PositiveInfinity;
                for(int a=-8;a<=8;a++)for(int b=-8;b<=8;b++)if(a!=0 || b!=0)shortest=Math.Min(shortest,Math.Sqrt(Math.Pow(a*gx+b*hx,2)+Math.Pow(a*gy+b*hy,2)));
                Require(Math.Abs(shortest-set.MinimumBeatLpi)<1e-9,"Coordinated minimum frequency is incorrect.");
                for(int c=0;c<count;c++)
                {
                    var s=set.Screens[c];Require(s.Frequency<=150+1e-8 && s.Frequency>0,"Carrier exceeds the selected frequency ceiling.");
                    Require(Math.Abs(s.Ax-(s.A*gx+s.B*hx))<1e-9 && Math.Abs(s.By-(s.C*gy+s.D*hy))<1e-9,"Carrier left the mother lattice.");
                    if(!hex)Require(Math.Abs(s.Ax*s.Bx+s.Ay*s.By)<1e-8 && Math.Abs(s.Ax*s.Ax+s.Ay*s.Ay-s.Bx*s.Bx-s.By*s.By)<1e-8,"Lattice-based carrier is not physically square.");
                    foreach(int v in new[]{0,3277,11796,16384,28835,32768,49151,65535})
                    {
                        double mean=s.Thresholds.Average(t=>(double)drops.Values[Array.IndexOf(drops.Codes,s.Tone.Code(v,t))]);
                        Require(Math.Abs(mean-v)<=65535.0/set.Count+2,"Coordinated screen changed ink beyond its finite-domain accuracy.");
                    }
                    foreach(int x in new[]{-987,0,1234})foreach(int y in new[]{-432,0,567})
                        Require(set.Index(x,y)==set.Index(x+set.M,y+set.N) && set.Index(x,y)==set.Index(x-set.N1,y+set.M1),"Coordinated lattice has a seam.");
                }
                if(count>1)Require(set.Screens.Take(count).Skip(1).Any(s=>!s.Thresholds.SequenceEqual(set.Screens[0].Thresholds)),"Channels share one screen instead of a screen set.");
                Require(set.Screens[count].Tone.Code(0,0)==0,"Unused QUAD channel emitted ink.");
                var lut8=Enumerable.Range(0,256).Select(i=>(ushort)(i*257)).ToArray();var lut16=Enumerable.Range(0,65536).Select(i=>(ushort)i).ToArray();
                var codes=Enumerable.Range(0,256).Select(i=>(ushort)i).ToArray();var dither=new AmRosetteDither(drops,set,0,dpi[0],dpi[1],150,-17,11);
                foreach(int y in new[]{0,set.Height-1,set.Height,set.Height+1})
                {
                    var a=dither.ProcessRow(codes,lut8,256,0,y);var b=dither.ProcessRow(codes.Select(v=>(ushort)(v*257)).ToArray(),lut16,256,0,y);
                    Require(a.Zip(b,(p,q)=>p.SequenceEqual(q)).All(v=>v),"Coordinated 8/16-bit streaming mismatch.");
                    for(int x=0;x<256;x++)
                    {int code=dither.CodeAtThreshold(lut8[x],dither.ThresholdAt(x-17,y+11));for(int bit=0;bit<2;bit++)Require(((a[bit][x/8]>>(7-x%8))&1)==((code>>bit)&1),"Coordinated row phase is wrong.");}
                }
                var source=new FlatRows();
                var pipeline=new RasterPipeline(source,inks,luts,Enumerable.Range(0,inks.Length).ToArray(),inks.Length,drops,
                    hex?HalftoneKind.UniformRosette:HalftoneKind.LatticeScreenSet,null,256,rasterDpiX:dpi[0],rasterDpiY:dpi[1]);
                pipeline.CoordinatedScreens=set;
                Require(pipeline.ReadRows().Count()==source.Height,"Coordinated screen lost pipeline rows.");
                Console.WriteLine("Coordinated rosette PASS: {0}, {1} active inks, {2}x{3} DPI, {4} ranks, minimum lattice {5:F3} LPI",hex?"Uniform":"Lattice-Based",count,dpi[0],dpi[1],set.Count,set.MinimumBeatLpi);
            }
            foreach(var sizes in new[]{new[]{1.0},new[]{.18,.44,1.0},new[]{.08,.24,.5}})
            {
                var drops=new DropModel(sizes);var tone=new ClusteredDropControl(drops,.2);
                foreach(int v in new[]{0,3277,11796,16384,28835,32768,49151,65535})
                {double mean=0;for(int t=0;t<65536;t++)mean+=drops.Values[Array.IndexOf(drops.Codes,tone.Code(v,t))]/65536.0;Require(Math.Abs(mean-Math.Min(v,drops.Values.Last()))<=1,"Clustered variable drops changed nominal ink.");}
                foreach(int t in new[]{0,3277,16384,32768,49151,65535})
                {int last=0;for(int v=0;v<65536;v++){int next=drops.Values[Array.IndexOf(drops.Codes,tone.Code(v,t))];Require(next>=last,"Clustered variable drops are nonmonotone.");last=next;}}
            }
            foreach(string removed in new[]{"AM Rosette / Round","AM Rosette / Balanced Hex"})
            {try{RasterPipeline.ParseAlgorithm(removed);throw new Exception("Removed screen ID is still active.");}catch(ArgumentException){}}
            Require(RasterPipeline.ParseAlgorithm("Uniform Rosette")==HalftoneKind.UniformRosette && RasterPipeline.ParseAlgorithm("Lattice-Based Screen Set")==HalftoneKind.LatticeScreenSet,"Coordinated IDs are disconnected.");
            return 14;
        }
        private sealed class FlatRows:IGrayRows
        {
            public int Width=>256;public int Height=>3;public int BitsPerSample=>8;
            public void ReadRow(int y,ushort[] row,CancellationToken cancel)
            {cancel.ThrowIfCancellationRequested();for(int x=0;x<Width;x++)row[x]=(ushort)x;}
        }
        private static void Require(bool condition,string message){if(!condition)throw new Exception(message);}
    }
}
