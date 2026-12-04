// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using System.Threading;
namespace pyToneRIP.RipCore.Checks
{
    internal static class LatticeScreenChecks
    {
        internal static int Run()
        {
            Require(RasterPipeline.ParseAlgorithm("Lattice-Based Screen Set")==HalftoneKind.LatticeScreenSet && RasterPipeline.ParseAlgorithm("Lattice-Based Screen Set / 2016")==HalftoneKind.Lattice2016,"Old and new screen IDs were conflated.");
            PublishedTables();
            var drops=new DropModel(new[]{.18,.44,1.0},2);
            foreach(var test in new[]{new[]{1440,1440,4,150},new[]{1440,720,4,150},new[]{2880,1440,6,240},new[]{2880,2880,8,300}})
            {
                var inks=Enumerable.Range(0,test[2]).Select(i=>"Gray"+i).ToArray();
                var luts=inks.Select((_,c)=>Enumerable.Range(0,256).Select(i=>(ushort)(i*257*(c+1)/(inks.Length+1))).ToArray()).ToArray();
                var options=new ScreenDesignOptions();
                var set=CoordinatedRosetteScreens.Build2016(inks,luts,drops,test[0],test[1],test[3],45,CancellationToken.None,options:options);
                Require(set.MinimumBeatLpi>=options.LatticeCutoff-1e-9 && set.LatticeDesignDetails!=null,"No valid all-orders bound was established.");
                double gx=set.M1*(double)test[0]/set.Count,gy=set.N1*(double)test[1]/set.Count,hx=-set.N*(double)test[0]/set.Count,hy=set.M*(double)test[1]/set.Count;
                double shortest=double.PositiveInfinity;
                for(int a=-20;a<=20;a++)for(int b=-20;b<=20;b++)if(a!=0 || b!=0)shortest=Math.Min(shortest,Math.Sqrt(Math.Pow(a*gx+b*hx,2)+Math.Pow(a*gy+b*hy,2)));
                Near(shortest,set.MinimumBeatLpi,1e-9,"Independent shortest lattice vector");
                for(int c=0;c<inks.Length;c++)
                {
                    var s=set.Screens[c];Near(s.A*gx+s.B*hx,s.Ax,1e-8,"Basis membership");Near(s.C*gy+s.D*hy,s.By,1e-8,"Basis membership");
                    // The printer's reciprocal basis also belongs to the BSL.
                    Near(set.M*gx-set.N1*hx,test[0],1e-7,"Horizontal alias closure");
                    Near(set.M*gy-set.N1*hy,0,1e-7,"Cross alias closure");
                    Near(set.N*gy+set.M1*hy,test[1],1e-7,"Vertical alias closure");
                    foreach(int value in new[]{0,3277,11796,32768,49151,65535})
                    {
                        double mean=s.Thresholds.Average(t=>(double)drops.Values[Array.IndexOf(drops.Codes,s.Tone.Code(value,t))]);
                        Require(Math.Abs(mean-value)<=65535.0/s.ThresholdPositions+2,"Nominal QUAD amount changed beyond the true cell quantization.");
                    }
                    foreach(int x in new[]{-97,0,103})foreach(int y in new[]{-87,0,91})
                        Require(set.Index(x,y)==set.Index(x+set.M,y+set.N) && set.Index(x,y)==set.Index(x-set.N1,y+set.M1),"Common period has a seam.");
                    var matrix=new LatticeScreenMath.Coefficient(s.A,s.B,s.C,s.D);
                    if(LatticeScreenMath.Regular(set.M,-set.N1,set.N,set.M1,matrix))
                    {
                        var g=LatticeScreenMath.Evaluate(gx,gy,hx,hy,matrix,test[0],test[1]);
                        for(int y=0;y<set.Height;y++)for(int x=0;x<set.Width;x++)
                        {
                            int first=set.Index(x+(int)Math.Round(g.N11),y+(int)Math.Round(g.N21));
                            int second=set.Index(x+(int)Math.Round(g.N12),y+(int)Math.Round(g.N22));
                            Require(s.Thresholds[set.Index(x,y)]==s.Thresholds[first] && s.Thresholds[set.Index(x,y)]==s.Thresholds[second],"Ranking destroyed the regular screen cell.");
                        }
                    }
                }
                var a8=Enumerable.Range(0,256).Select(i=>(ushort)i).ToArray();var l8=Enumerable.Range(0,256).Select(i=>(ushort)(i*257)).ToArray();var l16=Enumerable.Range(0,65536).Select(i=>(ushort)i).ToArray();
                var dither=new AmRosetteDither(drops,set,0,-17,11);
                var row8=dither.ProcessRow(a8,l8,256,0,set.Height+3);
                var row16=dither.ProcessRow(a8.Select(v=>(ushort)(v*257)).ToArray(),l16,256,0,set.Height+3);
                Require(row8.Zip(row16,(a,b)=>a.SequenceEqual(b)).All(v=>v),"8/16-bit lattice streaming differs.");
                var pipeline=new RasterPipeline(new FlatRows(),inks,luts,Enumerable.Range(0,inks.Length).ToArray(),inks.Length,drops,HalftoneKind.Lattice2016,null,256,
                    rasterDpiX:test[0],rasterDpiY:test[1],rosetteLpi:test[3]);
                pipeline.CoordinatedScreens=set;
                Require(pipeline.ReadRows().Count()==3,"The new algorithm was not connected to the streaming pipeline.");
                Console.WriteLine("Lattice 2016 PASS: "+test[2]+" QUAD channels, "+test[0]+"x"+test[1]+" DPI; "+set.LatticeDesignDetails);
            }
            // Reproduce Table II A at its stated 600 DPI, including fractional
            // cells. We sample a common integer period; no PWM is invented.
            var names=Enumerable.Range(0,6).Select(i=>"G"+i).ToArray();
            var curves=names.Select(_=>Enumerable.Range(0,256).Select(i=>(ushort)(i*257)).ToArray()).ToArray();
            var reported=new ScreenDesignOptions {LatticeSet="octagon_6",LatticeCutoff=50};
            try{CoordinatedRosetteScreens.Build2016(names.Take(4).ToArray(),curves.Take(4).ToArray(),drops,1440,1440,150,45,CancellationToken.None,options:reported);throw new Exception("Incompatible Octagon ruling was accepted.");}
            catch(ArgumentException error){Require(error.Message.Contains("158.114"),"Octagon failure did not explain its necessary ruling.");}
            var corrected=CoordinatedRosetteScreens.Build2016(names.Take(4).ToArray(),curves.Take(4).ToArray(),drops,1440,1440,180,45,CancellationToken.None,options:reported);
            Require(corrected.MinimumBeatLpi>=50,"Octagon correction relaxed the cutoff.");
            var preset=new ScreenDesignOptions {LatticeSet="octagon_6",LatticeCutoff=60,LatticeMinimumLpi=120};
            var octagon=CoordinatedRosetteScreens.Build2016(names,curves,drops,600,600,190,45,CancellationToken.None,options:preset);
            Near(octagon.MinimumBeatLpi,60,1e-9,"Published octagon minimum frequency");
            preset.LatticeRequireRegular=true;
            try{CoordinatedRosetteScreens.Build2016(names,curves,drops,600,600,190,45,CancellationToken.None,options:preset);throw new Exception("Non-integer screen periods passed strict regularity.");}catch(ArgumentException){}
            var regular=CoordinatedRosetteScreens.Build2016(names,curves,drops,3600,3600,190,45,CancellationToken.None,options:preset);
            Require(regular.LatticeDesignDetails.Contains("regular screens=6/6"),"Sufficient regular resolution did not produce regular screens.");
            var impossible=new ScreenDesignOptions {LatticeCutoff=140};
            try{CoordinatedRosetteScreens.Build2016(names,curves,drops,1440,1440,150,45,CancellationToken.None,options:impossible);throw new Exception("Impossible moire bound silently relaxed.");}catch(ArgumentException){}
            foreach(string shape in new[]{"rectangular","parallelogram","custom_basis"})
            {
                var options=new ScreenDesignOptions {LatticeBasis=shape,LatticeBasis11=2,LatticeBasis12=1};
                var set=CoordinatedRosetteScreens.Build2016(names.Take(2).ToArray(),curves.Take(2).ToArray(),drops,1440,720,180,45,CancellationToken.None,options:options);
                Require(set.MinimumBeatLpi>=50-1e-9,"Non-square BSL did not preserve the bound.");
            }
            using(var cancel=new CancellationTokenSource())
            {cancel.Cancel();try{CoordinatedRosetteScreens.Build2016(names,curves,drops,1440,1440,150,45,cancel.Token);throw new Exception("Lattice search ignored cancellation.");}catch(OperationCanceledException){}}
            Console.WriteLine("Lattice 2016 PASS: published reproduction, exact regularity, oblique/rectangular bases, infeasibility and cancellation.");
            return 6;
        }
        private static void PublishedTables()
        {
            var a=LatticeScreenMath.Published("octagon_6").Select(c=>LatticeScreenMath.Evaluate(60,0,0,60,c,600,600)).ToArray();
            foreach(string preset in new[]{"octagon_6","square_7","diamond_6"})
            {
                var coefficients=LatticeScreenMath.Published(preset);
                for(int count=1;count<=coefficients.Length;count++)
                    Near(pyToneRIP.Screening.LatticeScreenConstraints.MinimumUpperLpi(preset,50,count),
                        coefficients.Take(count).Max(c=>50*Math.Sqrt((double)c.A*c.A+(double)c.B*c.B)),1e-12,"UI/RIP bound agrees with the published matrices");
            }
            Near(a[0].FirstFrequency,60*Math.Sqrt(10),1e-9,"Table II A ruling");Near(a[2].N11,10.0/3,1e-9,"Table II A fractional tile");
            Near(a[3].N11,2.5,1e-9,"Table II A diagonal tile");Near(a[5].N21,4,1e-9,"Table II A sixth tile");
            var s4=LatticeScreenMath.Measure(a.Take(4).ToArray());var s6=LatticeScreenMath.Measure(a);
            Near(s4.Interscreen,Math.Sqrt(1.25),1e-9,"Table III octagon four-screen ratio");Near(s6.Interscreen,Math.Sqrt(2),1e-9,"Table III octagon six-screen ratio");
            Near(s6.Intrascreen,1,1e-12,"Table III intra ratio");Near(s6.AngleDeviation,0,1e-12,"Table III orthogonality");
            Require(LatticeScreenMath.MinimumRegularScale(LatticeScreenMath.Published("octagon_6")).ToString()=="60","Equations 45-46 octagon minimum regular scale is wrong.");
            Require(LatticeScreenMath.RegularRefinement(10,0,0,10,LatticeScreenMath.Published("octagon_6")).ToString()=="6","Published octagon integer-grid refinement is wrong.");
            Require(LatticeScreenMath.MeetsCutoff(10,0,0,10,600,600,60) && !LatticeScreenMath.MeetsCutoff(10,0,0,10,600,600,60.00000000000001),"Exact cutoff test accepted an insufficient frequency through rounding tolerance.");
            var seven=LatticeScreenMath.Published("square_7").Select(c=>LatticeScreenMath.Evaluate(81.28,0,0,81.28,c,812.8,812.8)).ToArray();
            Near(seven[0].N11,4,1e-9,"Table IV first tile");Near(seven[6].N11,30.0/13,1e-9,"Table IV seventh tile");
            Near(LatticeScreenMath.Measure(seven).Interscreen,Math.Sqrt(13)/2,1e-9,"Table VI seven-screen ratio");
            var diamond=LatticeScreenMath.Published("diamond_6").Select(c=>LatticeScreenMath.Evaluate(81.28,81.28,-81.28,81.28,c,812.8,812.8)).ToArray();
            Near(diamond[0].N11,1,1e-9,"Table V first tile");Near(diamond[2].N11,2.5,1e-9,"Table V fractional tile");
            Near(LatticeScreenMath.Measure(diamond).Interscreen,Math.Sqrt(2.5),1e-9,"Table VI diamond ratio");
            var hex=new[]{new LatticeScreenMath.Coefficient(0,2,-2,1),new LatticeScreenMath.Coefficient(2,0,-1,2),new LatticeScreenMath.Coefficient(1,2,-3,2),new LatticeScreenMath.Coefficient(1,1,-2,2),new LatticeScreenMath.Coefficient(2,1,-2,3),new LatticeScreenMath.Coefficient(-1,3,-3,1)};
            var h=hex.Select(c=>LatticeScreenMath.Evaluate(90,0,45,90,c,600,600)).ToArray();var hm=LatticeScreenMath.Measure(h);
            Near(h[0].FirstFrequency,Math.Sqrt(90.0*90+180.0*180),1e-9,"Table II B ruling");
            Near(hm.Interscreen,1.69,.01,"Table III hex inter ratio");Near(hm.Intrascreen,1.24,.01,"Table III hex intra ratio");Near(hm.AngleDeviation,12.34,.01,"Table III hex angle deviation");
            Near(LatticeScreenMath.Shortest(1,0,100,1),1,1e-12,"Shortest-vector reduction of a skew basis");
            Near(new LatticeScreenMath.RoundCell(1,0,20,1).Distance(10.29,.49),.29*.29+.49*.49,1e-12,"Physical round-dot distance in an oblique cell");
            Console.WriteLine("Lattice 2016 paper tables PASS: II A/B, III, IV, V, VI and exact regularity equations.");
        }
        private static void Near(double actual,double expected,double error,string name)=>Require(Math.Abs(actual-expected)<=error,name+": "+actual+" != "+expected);
        private sealed class FlatRows:IGrayRows
        {
            public int Width=>256;public int Height=>3;public int BitsPerSample=>8;
            public void ReadRow(int y,ushort[] row,CancellationToken cancel){cancel.ThrowIfCancellationRequested();for(int x=0;x<256;x++)row[x]=(ushort)x;}
        }
        private static void Require(bool ok,string error){if(!ok)throw new Exception(error);}
    }
}
