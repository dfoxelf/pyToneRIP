// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
namespace pyToneRIP.RipCore
{
    // Independent finite-device adaptations of common spectral-lattice designs.
    // Uniform: hexagonal mother lattice, nonorthogonal carrier pairs.
    // Lattice-based: square mother lattice, square carrier pairs.
    // The original experimental screen sets are retained. IEEE 2016 has its
    // own entry point and algorithm ID; see LatticeScreenDesigner.cs.
    // Sources and finite-grid limitations: docs/COORDINATED_ROSETTES_RU.md.
    internal sealed partial class CoordinatedRosetteScreens
    {
        internal sealed class Screen
        {
            internal double Frequency,Angle,Ax,Ay,Bx,By;
            internal double PhaseU,PhaseV;
            internal string DotShape;
            internal int A,B,C,D;
            internal int ThresholdPositions;
            internal ushort[] Thresholds;
            internal ClusteredDropControl Tone;
        }
        internal readonly int M,N,M1,N1,Width,Height,Shift,Count;
        internal readonly Screen[] Screens;
        internal readonly double MinimumBeatLpi;
        private CoordinatedRosetteScreens(int m,int n,int m1,int n1,int dpiX,int dpiY,int channels)
        {
            M=m;N=n;M1=m1;N1=n1;Count=checked((int)((long)m*m1+(long)n*n1));
            Height=Gcd(m1,n);Width=Count/Height;
            long a,b;Bezout(m1,n,out a,out b);Shift=(int)Mod(-(b*m-a*n1),Width);
            double ax=m1*(double)dpiX/Count,ay=n1*(double)dpiY/Count,bx=-n*(double)dpiX/Count,by=m*(double)dpiY/Count;
            MinimumBeatLpi=Shortest(ax,ay,bx,by);Screens=new Screen[channels];
        }
        internal static CoordinatedRosetteScreens Build(string[] inks,ushort[][] luts,DropModel drops,int dpiX,int dpiY,double lpi,double angle,bool uniform,CancellationToken cancel,Action<string> progress=null,ScreenDesignOptions options=null)
        {
            if(inks==null || inks.Length==0 || inks.Any(string.IsNullOrWhiteSpace) || drops==null || dpiX<=0 || dpiY<=0
                || double.IsNaN(lpi) || double.IsInfinity(lpi) || lpi<10 || lpi>600 || lpi>Math.Min(dpiX,dpiY)/4.0
                || double.IsNaN(angle) || double.IsInfinity(angle) || angle<0 || angle>90)throw new ArgumentException("Invalid coordinated screen geometry.");
            if(luts!=null && (luts.Length!=inks.Length || luts.Any(l=>l==null || (l.Length!=256 && l.Length!=65536))))throw new ArgumentException("Invalid coordinated screen curves.");
            cancel.ThrowIfCancellationRequested();
            if(options!=null)
            {
                options.Validate();
                if(options.AngleSet!="legacy" || options.Channels.Any(c=>c.Lpi.HasValue || c.Angle.HasValue))
                    throw new ArgumentException("Mother-lattice screens use coordinated frequencies and angles; only channel phases can be overridden.");
                if(uniform && options.DotShape=="euclidean_round")throw new ArgumentException("Nonorthogonal screens require the physical simple-round dot shape.");
            }
            var active=Enumerable.Range(0,inks.Length).Where(i=>luts==null || luts[i].Any(v=>v!=0)).ToArray();
            // Geometry is assigned by the complete QUAD curve, not CMYK names.
            Array.Sort(active,(a,b)=>CompareCurves(luts,a,b));
            var pairs=Carriers(Math.Max(1,active.Length),uniform,cancel);
            double maxNorm=pairs.Max(p=>Math.Sqrt(p.Item1*p.Item1+p.Item2*p.Item2+(uniform?p.Item1*p.Item2:0)));
            double target=lpi/maxNorm;var result=Pick(target,angle,uniform,dpiX,dpiY,inks.Length,pairs,lpi,cancel);
            double gx=result.M1*(double)dpiX/result.Count,gy=result.N1*(double)dpiY/result.Count;
            double hx=-result.N*(double)dpiX/result.Count,hy=result.M*(double)dpiY/result.Count;
            for(int ordinal=0;ordinal<active.Length;ordinal++)
            {
                cancel.ThrowIfCancellationRequested();int channel=active[ordinal],a=pairs[ordinal].Item1,b=pairs[ordinal].Item2;
                int c=-b,d=uniform?a+b:a;
                var screen=new Screen {A=a,B=b,C=c,D=d,Ax=a*gx+b*hx,Ay=a*gy+b*hy,Bx=c*gx+d*hx,By=c*gy+d*hy};
                if(options!=null)
                {
                    var entry=options.Channels.FirstOrDefault(v=>string.Equals(v.Ink,inks[channel],StringComparison.OrdinalIgnoreCase));
                    double phase=options.Center=="clear_centered"?.5:0;
                    screen.PhaseU=(entry?.PhaseU??0)+phase;screen.PhaseV=(entry?.PhaseV??0)+phase;screen.DotShape=options.DotShape;
                }
                screen.Frequency=Math.Sqrt((screen.Ax*screen.Ax+screen.Ay*screen.Ay+screen.Bx*screen.Bx+screen.By*screen.By)/2);
                screen.Angle=(Math.Atan2(screen.Ay,screen.Ax)*180/Math.PI%180+180)%180;
                screen.Thresholds=result.BuildMask(screen,dpiX,dpiY,cancel);
                screen.Tone=new ClusteredDropControl(drops,options?.DropMode=="fixed_max"?0:Math.Min(.5,screen.Frequency/Math.Sqrt((double)dpiX*dpiY)));
                result.Screens[channel]=screen;
                progress?.Invoke("Coordinated rosette: "+(ordinal+1)+" / "+active.Length+" screens; minimum lattice frequency "+result.MinimumBeatLpi.ToString("F2",System.Globalization.CultureInfo.InvariantCulture)+" LPI");
            }
            for(int i=0;i<inks.Length;i++)if(result.Screens[i]==null)result.Screens[i]=new Screen {Thresholds=new ushort[result.Count],Tone=new ClusteredDropControl(drops,0)};
            return result;
        }
        private static List<Tuple<int,int>> Carriers(int count,bool hex,CancellationToken cancel)
        {
            for(int radius=1;;radius=checked(radius+1))
            {
                cancel.ThrowIfCancellationRequested();var candidates=new List<Tuple<int,int>>();
                for(int a=1;a<=radius+1;a++)for(int b=0;b<=radius+1;b++)
                {
                    if(Gcd(a,b)!=1)continue;
                    double norm=Math.Sqrt(a*(double)a+b*(double)b+(hex?a*(double)b:0));
                    if(norm>=Math.Max(1,radius-.75) && norm<=radius+.75)candidates.Add(Tuple.Create(a,b));
                }
                if(candidates.Count<count)continue;
                // Prefer a narrow frequency annulus; deterministic tie order.
                return candidates.OrderBy(p=>Math.Abs(Math.Sqrt(p.Item1*(double)p.Item1+p.Item2*(double)p.Item2+(hex?p.Item1*(double)p.Item2:0))-radius))
                    .ThenBy(p=>Math.Atan2(p.Item2,p.Item1)).Take(count).OrderBy(p=>Math.Atan2(p.Item2,p.Item1)).ToList();
            }
        }
        private static CoordinatedRosetteScreens Pick(double target,double angle,bool hex,int dx,int dy,int channels,List<Tuple<int,int>> pairs,double ceiling,CancellationToken cancel)
        {
            double r=angle*Math.PI/180,factor=hex?2/Math.Sqrt(3):1;
            int m=(int)Math.Round(dx/target*Math.Cos(hex?r-Math.PI/6:r)*factor),n=(int)Math.Round(dy/target*Math.Sin(hex?r-Math.PI/6:r)*factor);
            int m1=(int)Math.Round(dy/target*Math.Cos(r)*factor),n1=(int)Math.Round(dx/target*Math.Sin(r)*factor);
            CoordinatedRosetteScreens best=null;double bestCost=double.PositiveInfinity;
            for(int expansion=2;best==null;expansion=checked(expansion+1))
            {
                cancel.ThrowIfCancellationRequested();
                for(int im=m-expansion;im<=m+expansion;im++)for(int jn=n-expansion;jn<=n+expansion;jn++)
                for(int km=m1-expansion;km<=m1+expansion;km++)for(int ln=n1-expansion;ln<=n1+expansion;ln++)
                {
                    cancel.ThrowIfCancellationRequested();
                    if(!hex && ((long)km*dx!=(long)im*dy || (long)ln*dy!=(long)jn*dx))continue;
                    long det=(long)im*km+(long)jn*ln;if(det<=0 || det>int.MaxValue)continue;
                    double ax=km*(double)dx/det,ay=ln*(double)dy/det,bx=-jn*(double)dx/det,by=im*(double)dy/det;
                    double f=Math.Sqrt(ax*ax+ay*ay),h=Math.Sqrt(bx*bx+by*by);if(f==0 || h==0)continue;
                    double cosine=(ax*bx+ay*by)/f/h;
                    // Keep the two axes near the intended mother-lattice shape.
                    double cost=Math.Pow(f/target-1,2)+Math.Pow(h/target-1,2)+4*Math.Pow(cosine-(hex?.5:0),2)
                        +Math.Pow(Math.Sin((Math.Atan2(ay,ax)-r)),2);
                    if(cost>=bestCost)continue;
                    bool fits=true;
                    foreach(var p in pairs)
                    {
                        int a=p.Item1,b=p.Item2,c=-b,d=hex?a+b:a;
                        double aX=a*ax+b*bx,aY=a*ay+b*by,bX=c*ax+d*bx,bY=c*ay+d*by;
                        if(Math.Max(Math.Sqrt(aX*aX+aY*aY),Math.Sqrt(bX*bX+bY*bY))>ceiling){fits=false;break;}
                    }
                    if(!fits || Gcd(km,jn)==0)continue;
                    bestCost=cost;best=new CoordinatedRosetteScreens(im,jn,km,ln,dx,dy,channels);
                }
            }
            return best;
        }
        private ushort[] BuildMask(Screen screen,int dpiX,int dpiY,CancellationToken cancel)
        {
            var distance=new double[Count];var order=Enumerable.Range(0,Count).ToArray();
            double det=screen.Ax*screen.By-screen.Ay*screen.Bx;
            for(int y=0;y<Height;y++)
            {
                cancel.ThrowIfCancellationRequested();
                for(int x=0;x<Width;x++)
                {
                    double u=screen.Ax*(x+.5)/dpiX+screen.Ay*(y+.5)/dpiY+screen.PhaseU,v=screen.Bx*(x+.5)/dpiX+screen.By*(y+.5)/dpiY+screen.PhaseV;
                    u-=Math.Round(u);v-=Math.Round(v);
                    if(screen.DotShape=="euclidean_round")
                    {
                        double aa=Math.Abs(u)*2,bb=Math.Abs(v)*2;
                        distance[y*Width+x]=aa+bb<=1?aa*aa+bb*bb:2-(aa-1)*(aa-1)-(bb-1)*(bb-1);
                    }
                    else
                    {
                        double best=double.PositiveInfinity;
                        for(int a=-1;a<=1;a++)for(int b=-1;b<=1;b++)
                        {double px=(screen.By*(u+a)-screen.Ay*(v+b))/det,py=(-screen.Bx*(u+a)+screen.Ax*(v+b))/det;best=Math.Min(best,px*px+py*py);}
                        distance[y*Width+x]=best;
                    }
                }
            }
            Array.Sort(order,(a,b)=>{int c=distance[a].CompareTo(distance[b]);return c!=0?c:a.CompareTo(b);});
            cancel.ThrowIfCancellationRequested();var thresholds=new ushort[Count];
            for(int i=0;i<Count;i++)thresholds[order[i]]=(ushort)(((long)i*65536+32768)/Count);
            return thresholds;
        }
        internal int Index(int x,int y)
        {long band=Floor(y,Height);return checked((int)((y-band*Height)*Width+Mod(x+band*Shift,Width)));}
        internal byte[][] ProcessRow(int channel,DropModel drops,ushort[] codes,ushort[] lut,int canvasWidth,int x,int y,int globalX,int globalY,CancellationToken cancel)
        {
            var screen=Screens[channel];var output=new byte[drops.BitDepth][];for(int b=0;b<output.Length;b++)output[b]=new byte[canvasWidth/8];
            int index=Index(globalX,globalY),rowStart=index-index%Width;
            for(int column=0;column<codes.Length;column++)
            {
                if((column&2047)==0)cancel.ThrowIfCancellationRequested();
                if(codes[column]>=lut.Length)throw new ArgumentException("Coordinated AM source exceeds LUT precision.");
                int code=screen.Tone.Code(lut[codes[column]],screen.Thresholds[index]);
                for(int b=0;b<output.Length;b++)if((code&(1<<b))!=0)output[b][(x+column)>>3]|=(byte)(0x80>>((x+column)&7));
                if(++index==rowStart+Width)index=rowStart;
            }
            return output;
        }
        private static int CompareCurves(ushort[][] luts,int a,int b)
        {if(luts!=null){int length=Math.Min(luts[a].Length,luts[b].Length);for(int i=0;i<length;i++){int c=luts[b][i].CompareTo(luts[a][i]);if(c!=0)return c;}}return a.CompareTo(b);}
        private static double Shortest(double ax,double ay,double bx,double by)
        {
            for(;;)
            {
                double aLength=ax*ax+ay*ay,bLength=bx*bx+by*by;
                if(aLength>bLength)
                {
                    double t=ax;ax=bx;bx=t;t=ay;ay=by;by=t;
                    t=aLength;aLength=bLength;bLength=t;
                }
                double n=Math.Round((ax*bx+ay*by)/aLength);
                if(n==0)return Math.Sqrt(aLength);
                double nextX=bx-n*ax,nextY=by-n*ay;
                // At the half-integer boundary, floating rounding can alternate
                // between two equal-length vectors. Lagrange reduction must
                // strictly shorten the longer vector; a tied step adds no new
                // shortest vector and must not be repeated.
                if(nextX*nextX+nextY*nextY>=bLength)return Math.Sqrt(aLength);
                bx=nextX;by=nextY;
            }
        }
        private static long Floor(long a,long b){long q=a/b;return a%b<0?q-1:q;}
        private static long Mod(long a,long b){long r=a%b;return r<0?r+b:r;}
        private static int Gcd(int a,int b){a=Math.Abs(a);b=Math.Abs(b);while(b!=0){int t=a%b;a=b;b=t;}return a;}
        private static void Bezout(long a,long b,out long x,out long y)
        {long sa=a<0?-1:1,sb=b<0?-1:1;a=Math.Abs(a);b=Math.Abs(b);long x0=1,x1=0,y0=0,y1=1;while(b!=0){long q=a/b,t=a-q*b;a=b;b=t;t=x0-q*x1;x0=x1;x1=t;t=y0-q*y1;y0=y1;y1=t;}x=x0*sa;y=y0*sb;}
    }

    internal sealed class ClusteredDropControl
    {
        private readonly DropModel drops;
        private readonly int[] controls,offsets;
        internal ClusteredDropControl(DropModel drops,double width)
        {
            this.drops=drops;int steps=drops.Values.Length-1,maximum=drops.Values[steps];offsets=new int[steps];controls=new int[65536];
            for(int j=0;j<steps;j++)offsets[j]=(int)Math.Round(((drops.Values[j+1]+drops.Values[j])/(2.0*maximum)-.5)*width*65536);
            int lower=offsets[0],upper=65536+offsets[steps-1];controls[0]=lower-1;
            int previous=lower;
            for(int v=1;v<maximum;v++)
            {
                // Coverage is monotone in both control and target. Bracket the
                // next exact integer inverse from the preceding solution; no
                // interpolation or reduced tone resolution is used.
                int lo=previous,stride=1,hi=Math.Min(upper,lo+stride);long target=(long)v*65536;
                while(Coverage(hi,steps)<target)
                {
                    lo=hi+1;stride*=2;hi=Math.Min(upper,lo+stride);
                }
                while(lo<hi)
                {
                    int middle=lo+(hi-lo)/2;
                    if(Coverage(middle,steps)<target)lo=middle+1;else hi=middle;
                }
                controls[v]=lo;previous=lo;
            }
            for(int v=maximum;v<65536;v++)controls[v]=upper;
        }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        private long Coverage(int control,int steps)
        {
            long sum=0;
            for(int j=0;j<steps;j++)sum+=(long)(drops.Values[j+1]-drops.Values[j])*Math.Max(0,Math.Min(65536,control-offsets[j]));
            return sum;
        }
        internal int Code(int value,int threshold)
        {if(value<0 || value>65535 || threshold<0 || threshold>65535)throw new ArgumentOutOfRangeException();for(int j=offsets.Length-1;j>=0;j--)if(threshold<controls[value]-offsets[j])return drops.Codes[j+1];return 0;}
        internal int Cut(int value,int level)=>Math.Max(0,Math.Min(65536,controls[value]-offsets[level-1]));
    }
}
