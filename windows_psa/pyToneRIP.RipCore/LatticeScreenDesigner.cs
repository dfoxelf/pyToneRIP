// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
namespace pyToneRIP.RipCore
{
    internal sealed partial class CoordinatedRosetteScreens
    {
        internal string LatticeDesignDetails {get;private set;}
        private sealed class LatticeCandidate
        {
            internal LatticeScreenMath.Coefficient Matrix;
            internal LatticeScreenMath.Geometry Geometry;
            internal int First,Second;
            internal double Low,High;
            internal bool Regular;
        }
        private sealed class LatticeDesign
        {
            internal CoordinatedRosetteScreens Domain;
            internal List<LatticeCandidate> Chosen;
            internal double Cost;
        }
        internal static CoordinatedRosetteScreens Build2016(string[] inks,ushort[][] luts,DropModel drops,int dx,int dy,double lpi,double angle,
            CancellationToken cancel,Action<string> progress=null,ScreenDesignOptions options=null)
        {
            if(inks==null || inks.Length==0 || inks.Any(string.IsNullOrWhiteSpace) || drops==null || dx<=0 || dy<=0
                || double.IsNaN(lpi) || double.IsInfinity(lpi) || lpi<10 || lpi>600 || lpi>Math.Min(dx,dy)/2.0
                || double.IsNaN(angle) || double.IsInfinity(angle) || angle<0 || angle>90)
                throw new ArgumentException("Invalid IEEE 2016 lattice screen geometry.");
            if(luts!=null && (luts.Length!=inks.Length || luts.Any(l=>l==null || (l.Length!=256 && l.Length!=65536))))throw new ArgumentException("Invalid lattice screen curves.");
            return BuildLattice(inks,luts,drops,dx,dy,lpi,angle,options,cancel,progress);
        }
        internal static CoordinatedRosetteScreens BuildLattice(string[] inks,ushort[][] luts,DropModel drops,int dx,int dy,
            double lpi,double angle,ScreenDesignOptions settings,CancellationToken cancel,Action<string> progress=null)
        {
            settings=settings??new ScreenDesignOptions();settings.Validate();cancel.ThrowIfCancellationRequested();
            if(settings.AngleSet!="legacy" || settings.Channels.Any(c=>c.Lpi.HasValue || c.Angle.HasValue))
                throw new ArgumentException("Lattice screens use jointly designed angles and frequencies; individual angles and rulings cannot be overridden.");
            int[] active=Enumerable.Range(0,inks.Length).Where(i=>luts==null || luts[i].Any(v=>v!=0)).ToArray();
            Array.Sort(active,(a,b)=>CompareCurves(luts,a,b));
            if(settings.LatticeCutoff>lpi || settings.LatticeMinimumLpi>lpi)
                throw new ArgumentException("Lattice cutoff and minimum ruling must not exceed the selected maximum LPI.");
            var published=settings.LatticeSet=="design"?null:LatticeScreenMath.Published(settings.LatticeSet);
            if(published!=null && active.Length>published.Length)throw new ArgumentException("The selected published screen set has fewer screens than the active QUAD channels. Select automatic lattice design for an arbitrary channel count.");
            double necessaryUpper=pyToneRIP.Screening.LatticeScreenConstraints.MinimumUpperLpi(settings.LatticeSet,settings.LatticeCutoff,active.Length);
            if(lpi+1e-9<necessaryUpper)throw new ArgumentException(string.Format(CultureInfo.InvariantCulture,
                "Published screen set {0} with cutoff {1:F2} LPI requires maximum LPI of at least {2:F3}; current maximum is {3:F2}. The integer raster grid may require a higher value. Increase maximum LPI or lower the cutoff; no screen was substituted.",settings.LatticeSet,settings.LatticeCutoff,necessaryUpper,lpi));
            int gcd=Gcd(dx,dy),rx=dx/gcd,ry=dy/gcd;
            string shape=published!=null?"square":settings.LatticeBasis;
            int k11=shape=="parallelogram"?2:1,k12=shape=="parallelogram"?1:0,k21=0,k22=shape=="rectangular"?2:1;
            if(shape=="custom_basis"){k11=settings.LatticeBasis11;k12=settings.LatticeBasis12;k21=settings.LatticeBasis21;k22=settings.LatticeBasis22;}
            double shapeDet=(double)k11*k22-(double)k12*k21;
            double shapeMinimum=LatticeScreenMath.Shortest(k22/shapeDet,-k12/shapeDet,-k21/shapeDet,k11/shapeDet);
            double radius=gcd*shapeMinimum/settings.LatticeCutoff;
            int bound=checked((int)Math.Floor(radius+1e-10));
            double requested=published==null?angle:angle-45+(settings.LatticeSet=="diamond_6"?45:0);
            LatticeDesign best=null;var searchClock=System.Diagnostics.Stopwatch.StartNew();long reported=-500;
            // Exhaustive finite enumeration of the selected BSL family. The
            // cutoff bounds the spatial radius; no iteration/quality cutoff.
            for(int a=0;a<=bound;a++)
            {
                if(searchClock.ElapsedMilliseconds-reported>=500)
                {
                    reported=searchClock.ElapsedMilliseconds;
                    progress?.Invoke("Lattice screen search: "+a+"/"+(bound+1));
                }
                for(int b=0;b<=bound;b++)
                {
                cancel.ThrowIfCancellationRequested();if(a==0 && b==0 || a*(double)a+b*(double)b>radius*radius+1e-8)continue;
                double turn=Math.Abs((Math.Atan2(b,a)*180/Math.PI-requested)%90);turn=Math.Min(turn,90-turn);
                // All other cost terms are nonnegative. This bound cannot discard
                // a basis that improves the existing deterministic solution.
                if(best!=null && turn/90>=best.Cost-1e-12)continue;
                int n11=checked(rx*(a*k11-b*k21)),n21=checked(ry*(b*k11+a*k21));
                int n12=checked(rx*(a*k12-b*k22)),n22=checked(ry*(b*k12+a*k22));
                long area=(long)n11*n22-(long)n12*n21;if(area<=0 || area>int.MaxValue)continue;
                if(!LatticeScreenMath.MeetsCutoff(n11,n12,n21,n22,dx,dy,settings.LatticeCutoff))continue;
                double gx=n22*(double)dx/area,gy=-n12*(double)dy/area,hx=-n21*(double)dx/area,hy=n11*(double)dy/area;
                // This finite domain includes every printer reciprocal-lattice
                // vector in its BSL: aliasing and any order of channel products
                // cannot introduce a frequency below MinimumBeatLpi.
                var candidates=published==null?LatticeCandidates(gx,gy,hx,hy,n11,n12,n21,n22,lpi,dx,dy,settings,cancel)
                    :PublishedCandidates(published.Take(active.Length).ToArray(),gx,gy,hx,hy,n11,n12,n21,n22,lpi,dx,dy,settings);
                List<LatticeCandidate> chosen;
                if(published!=null)chosen=candidates.Count==active.Length?candidates:null;
                else chosen=ChooseLattice(candidates,active.Length,settings.LatticeInterscreen,cancel);
                if(chosen==null)continue;
                var symmetry=LatticeScreenMath.Measure(chosen.Select(c=>c.Geometry).ToArray());
                if(symmetry.Interscreen>settings.LatticeInterscreen+1e-9)continue;
                double mean=chosen.Count==0?lpi:chosen.Average(c=>(c.Low+c.High)/2);
                double irregular=chosen.Count==0?0:chosen.Count(c=>!c.Regular)/(double)chosen.Count;
                double cost=(symmetry.Interscreen-1)+(lpi-mean)/lpi+turn/90+.25*irregular;
                if(best==null || cost<best.Cost-1e-12)best=new LatticeDesign {Domain=new CoordinatedRosetteScreens(n11,n21,n22,-n12,dx,dy,inks.Length),Chosen=chosen,Cost=cost};
                }
            }
            progress?.Invoke("Lattice screen search: "+(bound+1)+"/"+(bound+1));
            if(best==null)throw new ArgumentException(string.Format(CultureInfo.InvariantCulture,
                "No lattice screen set satisfies {0} active QUAD channels, maximum {1:F2} LPI, cutoff {2:F2} LPI, symmetry and pixel-period constraints. Increase maximum LPI/DPI, reduce the cutoff or relax symmetry/regularity. No approximate screen was substituted.",active.Length,lpi,settings.LatticeCutoff));
            var result=best.Domain;var matrices=new List<LatticeScreenMath.Coefficient>();
            int regular=0;
            for(int ordinal=0;ordinal<active.Length;ordinal++)
            {
                cancel.ThrowIfCancellationRequested();int channel=active[ordinal];var c=best.Chosen[ordinal];var g=c.Geometry;matrices.Add(c.Matrix);
                var entry=settings.Channels.FirstOrDefault(v=>string.Equals(v.Ink,inks[channel],StringComparison.OrdinalIgnoreCase));
                double phase=settings.Center=="clear_centered"?.5:0;
                var screen=new Screen {A=c.Matrix.A,B=c.Matrix.B,C=c.Matrix.C,D=c.Matrix.D,Ax=g.Fx,Ay=g.Fy,Bx=g.Gx,By=g.Gy,
                    Frequency=Math.Sqrt((g.FirstFrequency*g.FirstFrequency+g.SecondFrequency*g.SecondFrequency)/2),Angle=g.Angle,
                    PhaseU=(entry?.PhaseU??0)+phase,PhaseV=(entry?.PhaseV??0)+phase,DotShape=settings.DotShape};
                if(c.Regular)
                {
                    regular++;
                    // Rank one genuine screen cell and replicate it exactly.
                    // Sorting ties across the mother domain would destroy the
                    // smaller integer period and add unwanted modulation.
                    var cm=c.Matrix;long d=cm.Determinant;
                    int u11=checked((int)(((long)result.M*cm.D+(long)result.N1*cm.C)/d));
                    int u12=checked((int)((-(long)result.M*cm.B-(long)result.N1*cm.A)/d));
                    int u21=checked((int)(((long)result.N*cm.D-(long)result.M1*cm.C)/d));
                    int u22=checked((int)((-(long)result.N*cm.B+(long)result.M1*cm.A)/d));
                    var unit=new CoordinatedRosetteScreens(u11,u21,u22,-u12,dx,dy,1);
                    var mask=unit.BuildLatticeMask(screen,dx,dy,cancel);screen.ThresholdPositions=unit.Count;screen.Thresholds=new ushort[result.Count];
                    for(int y=0;y<result.Height;y++){cancel.ThrowIfCancellationRequested();for(int x=0;x<result.Width;x++)screen.Thresholds[y*result.Width+x]=mask[unit.Index(x,y)];}
                }
                else {screen.Thresholds=result.BuildLatticeMask(screen,dx,dy,cancel);screen.ThresholdPositions=result.Count;}
                screen.Tone=new ClusteredDropControl(drops,settings.DropMode=="fixed_max"?0:Math.Min(.5,screen.Frequency/Math.Sqrt((double)dx*dy)));
                result.Screens[channel]=screen;
                progress?.Invoke(string.Format(CultureInfo.InvariantCulture,"Lattice screen {0}/{1}: {2:F3}/{3:F3} LPI; regular={4}",ordinal+1,active.Length,g.FirstFrequency,g.SecondFrequency,c.Regular));
            }
            for(int i=0;i<inks.Length;i++)if(result.Screens[i]==null)result.Screens[i]=new Screen {Thresholds=new ushort[result.Count],Tone=new ClusteredDropControl(drops,0)};
            var measures=LatticeScreenMath.Measure(best.Chosen.Select(c=>c.Geometry).ToArray());
            result.LatticeDesignDetails=string.Format(CultureInfo.InvariantCulture,
                "IEEE TIP 2016 lattice: set={0}; basis={1}; cutoff={2:F3}; certified minimum={3:F3} LPI; alias-closed integer mother period; regular screens={4}/{5}; inter={6:F6}; intra={7:F6}; angle deviation={8:F6} deg; square-basis minimum regular scale={9}; regular pixel-grid refinement={10}",
                settings.LatticeSet,shape,settings.LatticeCutoff,result.MinimumBeatLpi,regular,active.Length,measures.Interscreen,measures.Intrascreen,measures.AngleDeviation,LatticeScreenMath.MinimumRegularScale(matrices),LatticeScreenMath.RegularRefinement(result.M,-result.N1,result.N,result.M1,matrices));
            result.LatticeDesignDetails+=string.Format(CultureInfo.InvariantCulture,"; mother N=[{0},{1};{2},{3}] pixels",result.M,-result.N1,result.N,result.M1);
            return result;
        }
        private static List<LatticeCandidate> PublishedCandidates(LatticeScreenMath.Coefficient[] matrices,double gx,double gy,double hx,double hy,
            int n11,int n12,int n21,int n22,double lpi,int dx,int dy,ScreenDesignOptions options)
        {
            var result=new List<LatticeCandidate>();
            foreach(var matrix in matrices)
            {
                var g=LatticeScreenMath.Evaluate(gx,gy,hx,hy,matrix,dx,dy);var item=CandidateLattice(matrix,g,n11,n12,n21,n22,lpi,options);
                if(item==null)return new List<LatticeCandidate>();result.Add(item);
            }
            return result;
        }
        private ushort[] BuildLatticeMask(Screen screen,int dx,int dy,CancellationToken cancel)
        {
            if(screen.DotShape=="euclidean_round")return BuildMask(screen,dx,dy,cancel);
            double det=screen.Ax*screen.By-screen.Ay*screen.Bx;
            var cell=new LatticeScreenMath.RoundCell(screen.By/det,-screen.Bx/det,-screen.Ay/det,screen.Ax/det);
            var distances=new double[Count];var order=Enumerable.Range(0,Count).ToArray();
            for(int y=0;y<Height;y++)
            {
                cancel.ThrowIfCancellationRequested();
                for(int x=0;x<Width;x++)
                {
                    double u=screen.Ax*(x+.5)/dx+screen.Ay*(y+.5)/dy+screen.PhaseU,v=screen.Bx*(x+.5)/dx+screen.By*(y+.5)/dy+screen.PhaseV;
                    u-=Math.Round(u);v-=Math.Round(v);
                    distances[y*Width+x]=cell.Distance((screen.By*u-screen.Ay*v)/det,(-screen.Bx*u+screen.Ax*v)/det);
                }
            }
            Array.Sort(order,(a,b)=>{int c=distances[a].CompareTo(distances[b]);return c!=0?c:a.CompareTo(b);});
            cancel.ThrowIfCancellationRequested();var thresholds=new ushort[Count];
            for(int rank=0;rank<Count;rank++)thresholds[order[rank]]=(ushort)(((long)rank*65536+32768)/Count);
            return thresholds;
        }
        private static LatticeCandidate CandidateLattice(LatticeScreenMath.Coefficient matrix,LatticeScreenMath.Geometry g,
            int n11,int n12,int n21,int n22,double lpi,ScreenDesignOptions settings)
        {
            double low=Math.Min(g.FirstFrequency,g.SecondFrequency),high=Math.Max(g.FirstFrequency,g.SecondFrequency);
            double minimum=settings.LatticeMinimumLpi==0?lpi/2:settings.LatticeMinimumLpi;
            if(low<minimum-1e-9 || high>lpi+1e-9 || high/low>settings.LatticeIntrascreen+1e-9 || g.AngleDeviation>settings.LatticeAngleDeviation+1e-9)return null;
            if(settings.DotShape=="euclidean_round" && (high/low>1+1e-9 || g.AngleDeviation>1e-8))return null;
            bool regular=LatticeScreenMath.Regular(n11,n12,n21,n22,matrix);
            return settings.LatticeRequireRegular && !regular?null:new LatticeCandidate {Matrix=matrix,Geometry=g,Low=low,High=high,Regular=regular};
        }
        private static List<LatticeCandidate> LatticeCandidates(double gx,double gy,double hx,double hy,int n11,int n12,int n21,int n22,
            double lpi,int dx,int dy,ScreenDesignOptions settings,CancellationToken cancel)
        {
            double det=gx*hy-gy*hx;
            int boundA=checked((int)Math.Ceiling(lpi*Math.Sqrt(hx*hx+hy*hy)/Math.Abs(det))),boundB=checked((int)Math.Ceiling(lpi*Math.Sqrt(gx*gx+gy*gy)/Math.Abs(det)));
            var vectors=new List<Tuple<int,int,double,double,double>>();
            double minimum=settings.LatticeMinimumLpi==0?lpi/2:settings.LatticeMinimumLpi;
            for(int a=0;a<=boundA;a++)for(int b=-boundB;b<=boundB;b++)
            {
                cancel.ThrowIfCancellationRequested();if(a==0 && b<=0)continue;
                double x=a*gx+b*hx,y=a*gy+b*hy;
                double squared=x*x+y*y,length=Math.Sqrt(squared);
                if(squared<=lpi*lpi+1e-8 && length>=minimum-1e-9)
                    vectors.Add(Tuple.Create(a,b,x,y,length));
            }
            var result=new List<LatticeCandidate>();
            double angleSine=Math.Sin((settings.LatticeAngleDeviation+1e-9)*Math.PI/180);
            for(int i=0;i<vectors.Count;i++)for(int j=i+1;j<vectors.Count;j++)
            {
                cancel.ThrowIfCancellationRequested();var u=vectors[i];var v=vectors[j];
                double low=Math.Min(u.Item5,v.Item5),high=Math.Max(u.Item5,v.Item5);
                if(high>lpi+1e-9 || high/low>settings.LatticeIntrascreen+1e-9)continue;
                double dot=u.Item3*v.Item3+u.Item4*v.Item4,product=u.Item5*v.Item5;
                // Conservative cheap rejection before the exact angle test.
                // The margin retains floating-point boundary cases for Evaluate.
                if(Math.Abs(dot)>product*(angleSine+1e-12))continue;
                double deviation=Math.Abs(Math.Asin(Math.Max(-1,Math.Min(1,dot/product)))*180/Math.PI);
                if(deviation>settings.LatticeAngleDeviation+1e-9)continue;
                if(settings.DotShape=="euclidean_round" && (high/low>1+1e-9 || deviation>1e-8))continue;
                var matrix=new LatticeScreenMath.Coefficient(u.Item1,u.Item2,v.Item1,v.Item2);
                if(matrix.Determinant==0)continue;
                // Orient the second vector to give a positive spatial area.
                if(matrix.Determinant<0){matrix.C=-matrix.C;matrix.D=-matrix.D;}
                var geometry=LatticeScreenMath.Evaluate(gx,gy,hx,hy,matrix,dx,dy);
                var item=CandidateLattice(matrix,geometry,n11,n12,n21,n22,lpi,settings);
                if(item!=null){item.First=i;item.Second=j;result.Add(item);}
            }
            return result.OrderBy(c=>c.Regular?0:1).ThenBy(c=>lpi-c.High+c.High/c.Low-1).ThenBy(c=>c.Geometry.Angle).ToList();
        }
        private static List<LatticeCandidate> ChooseLattice(List<LatticeCandidate> candidates,int count,double ratio,CancellationToken cancel)
        {
            // A deterministic complete compatibility search. No primitive-vector
            // restriction: the published octagon includes (3,0) and (2,2).
            var chosen=new List<LatticeCandidate>();
            return ChooseLatticeRecursive(candidates,count,ratio,chosen,cancel)?chosen:null;
        }
        private static bool CompatibleLattice(LatticeCandidate a,LatticeCandidate b,double ratio)=>
            a.First!=b.First && a.First!=b.Second && a.Second!=b.First && a.Second!=b.Second
            && Math.Max(a.High/b.Low,b.High/a.Low)<=ratio+1e-9;
        private static bool ChooseLatticeRecursive(List<LatticeCandidate> available,int remaining,double ratio,
            List<LatticeCandidate> chosen,CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();if(remaining==0)return true;
            if(available.Count<remaining)return false;
            // Each screen consumes two distinct vectors. This is a necessary,
            // exact feasibility bound, not a limit on search depth or quality.
            var vectors=new HashSet<int>();
            foreach(var c in available){vectors.Add(c.First);vectors.Add(c.Second);}
            if(vectors.Count<remaining*2)return false;
            for(int i=0;i<=available.Count-remaining;i++)
            {
                cancel.ThrowIfCancellationRequested();var c=available[i];chosen.Add(c);
                if(remaining==1)return true;
                var next=new List<LatticeCandidate>();
                for(int j=i+1;j<available.Count;j++)
                {
                    if((j&127)==0)cancel.ThrowIfCancellationRequested();
                    if(CompatibleLattice(c,available[j],ratio))next.Add(available[j]);
                }
                if(ChooseLatticeRecursive(next,remaining-1,ratio,chosen,cancel))return true;
                chosen.RemoveAt(chosen.Count-1);
            }
            return false;
        }
    }
}
