// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace pyToneRIP.RipCore
{
    // Clustered Void and Cluster (CV&C): Frank et al., IEEE TIP 29 (2020),
    // 3023-3038, DOI 10.1109/TIP.2019.2955295, section III, equations 11-16.
    // One-pixel tone increments retain all tile ranks (not 13 sampled tones).
    // The paper leaves the screen-design HVS point spread function unspecified;
    // this implementation explicitly uses a normalised Gaussian, sigma=pitch*.35.
    // QUAD separation and adjacent-drop quantisation are applied outside this class.
    internal static class ClusteredVoidAndCluster
    {
        internal sealed class Result
        {
            internal ushort[] Thresholds;
            internal int BaseLevels,IntermediateLevels,Swaps;
        }
        internal static Result Build(int width,int height,ClusteredVacScreen.Geometry geometry,CancellationToken cancel,Action<double[],int,double[],int,int,int> fieldAdd=null)
        {
            int n=checked(width*height),det=geometry.U*geometry.Q-geometry.V*geometry.P;
            if(det<=0)throw new ArgumentException("Invalid periodic cell basis.");
            var groups=new Dictionary<long,List<int>>();var distance=new double[n];
            for(int y=0;y<height;y++)
            {
                cancel.ThrowIfCancellationRequested();
                for(int x=0;x<width;x++)
                {
                    int p=y*width+x;
                    long un=(long)geometry.U*(2*x+1)*height+(long)geometry.V*(2*y+1)*width;
                    long vn=(long)geometry.P*(2*x+1)*height+(long)geometry.Q*(2*y+1)*width;
                    double u=un/(2.0*n),v=vn/(2.0*n);
                    // Exact rational cell ownership, including pixels exactly on
                    // boundaries. Floating rounding here can change base patterns.
                    int cu=FloorDivide(un+n,2L*n),cv=FloorDivide(vn+n,2L*n);
                    int cx=Mod(geometry.Q*cu-geometry.V*cv,det),cy=Mod(-geometry.P*cu+geometry.U*cv,det);
                    long key=(long)cx*det+cy;List<int> cell;
                    if(!groups.TryGetValue(key,out cell)){cell=new List<int>();groups.Add(key,cell);}
                    cell.Add(p);distance[p]=(u-cu)*(u-cu)+(v-cv)*(v-cv);
                }
            }
            var cells=groups.OrderBy(k=>k.Key).Select(k=>k.Value.ToArray()).ToArray();
            foreach(int[] cell in cells)Array.Sort(cell,(a,b)=>{int c=distance[a].CompareTo(distance[b]);return c!=0?c:a.CompareTo(b);});
            var field=new double[n];var ranks=new int[n];var candidates=new List<int>();
            var filter=new PeriodicGaussian(width,height,.35*width/Math.Sqrt(det),.35*height/Math.Sqrt(det),fieldAdd);
            var visited=new int[n];
            int rank=0;uint random=0x6a09e667u;var result=new Result();
            for(int level=0;rank<n;level++)
            {
                cancel.ThrowIfCancellationRequested();candidates.Clear();
                foreach(int[] cell in cells)if(level<cell.Length)candidates.Add(cell[level]);
                result.BaseLevels++;
                // A stage never changes the prescribed Euclidean microcell
                // sequence. Only the order of the stage's new pixels is searched.
                while(candidates.Count!=0)
                {
                    cancel.ThrowIfCancellationRequested();
                    // Seeded pseudo-random initial candidate, as in the paper.
                    // Reproducible initialisation is not a phase shift of tiles.
                    // With one-pixel increments Omega1 contains this pixel only.
                    random^=random<<13;random^=random>>17;random^=random<<5;
                    int selected=candidates[(int)(random%(uint)candidates.Count)],previous=-1;
                    filter.Add(field,selected,1);
                    int stamp=rank+1;visited[selected]=stamp;
                    while(candidates.Count>1)
                    {
                        cancel.ThrowIfCancellationRequested();
                        int next=-1;double minimum=double.PositiveInfinity;
                        foreach(int p in candidates)if(p!=selected && (field[p]<minimum || (field[p]==minimum && p<next)))
                        {minimum=field[p];next=p;}
                        // The author's reverse-swap convergence criterion, without
                        // their optional maximum iteration budget. Longer exact
                        // cycles are detected rather than looping forever.
                        if(next==previous || visited[next]==stamp)break;
                        filter.Add(field,selected,-1);filter.Add(field,next,1);
                        previous=selected;selected=next;visited[selected]=stamp;result.Swaps++;
                    }
                    ranks[selected]=rank++;candidates.Remove(selected);result.IntermediateLevels++;
                }
            }
            result.Thresholds=new ushort[n];
            for(int p=0;p<n;p++)result.Thresholds[p]=(ushort)(((long)ranks[p]*65536+32768)/n);
            return result;
        }
        private static int Mod(int x,int period){x%=period;return x<0?x+period:x;}
        private static int FloorDivide(long value,long denominator)
        {long q=value/denominator;return checked((int)(value%denominator<0?q-1:q));}
        private sealed class PeriodicGaussian
        {
            private readonly int width,height;
            private readonly Action<double[],int,double[],int,int,int> fieldAdd;
            private struct Run {internal int First,Count;}
            private readonly Run[] runs;
            private readonly int[] dx,dy;private readonly double[] weight;
            internal PeriodicGaussian(int w,int h,double sx,double sy,Action<double[],int,double[],int,int,int> fieldAdd)
            {
                width=w;height=h;this.fieldAdd=fieldAdd;var xs=new List<int>();var ys=new List<int>();var weights=new List<double>();
                // Numerical support to double precision; not an optimisation-pass
                // limit. The torus folds contributions across the tile edges.
                int rx=(int)Math.Ceiling(Math.Sqrt(-2*Math.Log(1e-16))*sx),ry=(int)Math.Ceiling(Math.Sqrt(-2*Math.Log(1e-16))*sy);
                double sum=0;
                for(int y=-ry;y<=ry;y++)for(int x=-rx;x<=rx;x++)
                {double v=Math.Exp(-.5*(x*x/(sx*sx)+y*y/(sy*sy)));xs.Add(Mod(x,w));ys.Add(Mod(y,h));weights.Add(v);sum+=v;}
                dx=xs.ToArray();dy=ys.ToArray();weight=weights.Select(v=>v/sum).ToArray();
                if(fieldAdd!=null)
                {
                    var rows=new List<Run>();
                    for(int first=0;first<weight.Length;)
                    {
                        int end=first+1;while(end<weight.Length&&dy[end]==dy[first]&&dx[end]==dx[end-1]+1)end++;
                        rows.Add(new Run {First=first,Count=end-first});first=end;
                    }
                    runs=rows.ToArray();
                }
            }
            internal void Add(double[] field,int p,int amount)
            {
                int x=p%width,y=p/width;
                if(fieldAdd!=null)
                {
                    foreach(var run in runs)
                    {
                        int yy=y+dy[run.First];if(yy>=height)yy-=height;
                        int xx=x+dx[run.First];if(xx>=width)xx-=width;
                        int done=0;
                        while(done<run.Count)
                        {
                            int count=Math.Min(width-xx,run.Count-done);
                            fieldAdd(field,yy*width+xx,weight,run.First+done,count,amount);done+=count;xx=0;
                        }
                    }
                    return;
                }
                for(int k=0;k<weight.Length;k++)
                {
                    int yy=y+dy[k];if(yy>=height)yy-=height;
                    int xx=x+dx[k];if(xx>=width)xx-=width;
                    field[yy*width+xx]+=amount*weight[k];
                }
            }
        }
    }
}
