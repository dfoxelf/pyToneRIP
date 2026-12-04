// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Threading;

namespace pyToneRIP.RipCore
{
    public interface IGrayRows
    {
        int Width { get; }
        int Height { get; }
        int BitsPerSample { get; }
        void ReadRow(int y,ushort[] destination,CancellationToken cancellation);
    }

    public enum ResampleFilter { Nearest, Bilinear, Bicubic, Mitchell, Lanczos }

    public sealed class CroppedGrayRows : IGrayRows
    {
        private readonly IGrayRows source;
        private readonly int left,top;
        private readonly ushort[] sourceRow;
        private readonly object gate=new object();
        public int Width { get; }
        public int Height { get; }
        public int BitsPerSample => source.BitsPerSample;
        public CroppedGrayRows(IGrayRows source,int left,int top,int width,int height)
        {
            if (source==null || left<0 || top<0 || width<=0 || height<=0 || left>source.Width-width || top>source.Height-height) throw new ArgumentException("Invalid crop.");
            this.source=source;this.left=left;this.top=top;Width=width;Height=height;sourceRow=new ushort[source.Width];
        }
        public void ReadRow(int y,ushort[] destination,CancellationToken cancellation)
        {
            if (y<0 || y>=Height || destination==null || destination.Length!=Width) throw new ArgumentException("Invalid crop row.");
            lock (gate) {source.ReadRow(y+top,sourceRow,cancellation);Array.Copy(sourceRow,left,destination,0,Width);}
        }
    }

    /// <summary>Separable reconstruction with a bounded LRU of horizontal rows.</summary>
    public sealed class ResampledGrayRows : IGrayRows
    {
        private sealed class Axis {internal int[] Indices;internal double[] Weights;}
        private sealed class Cached {internal double[] Values;internal LinkedListNode<int> Node;}
        private readonly IGrayRows source;
        private readonly Axis[] horizontal;
        private readonly ResampleFilter filter;
        private readonly int cacheRows;
        private readonly ushort[] sourceRow;
        private readonly Dictionary<int,Cached> cache=new Dictionary<int,Cached>();
        private readonly LinkedList<int> order=new LinkedList<int>();
        private readonly object gate=new object();
        public int Width { get; }
        public int Height { get; }
        public int BitsPerSample => source.BitsPerSample;
        public ResampledGrayRows(IGrayRows source,int width,int height,ResampleFilter filter,long cacheBytes=32L*1024*1024)
        {
            if (source==null || source.Width<=0 || source.Height<=0 || (source.BitsPerSample!=8 && source.BitsPerSample!=16) || width<=0 || height<=0 || cacheBytes<0) throw new ArgumentException("Invalid resampling dimensions or precision.");
            this.source=source;Width=width;Height=height;this.filter=filter;
            cacheRows=(int)Math.Max(1,Math.Min(int.MaxValue,cacheBytes/(width*8L+128)));
            sourceRow=new ushort[source.Width];
            horizontal=new Axis[width];
            for (int x=0;x<width;x++) horizontal[x]=BuildAxis(source.Width,width,x,filter);
        }
        public void ReadRow(int y,ushort[] destination,CancellationToken cancellation)
        {
            if (y<0 || y>=Height || destination==null || destination.Length!=Width) throw new ArgumentException("Invalid resampling row.");
            lock (gate)
            {
                cancellation.ThrowIfCancellationRequested();
                Axis axis=BuildAxis(source.Height,Height,y,filter);
                var values=new double[Width];
                for (int tap=0;tap<axis.Indices.Length;tap++)
                {
                    double weight=axis.Weights[tap];if (weight==0) continue;
                    double[] row=Horizontal(axis.Indices[tap],cancellation);
                    for (int x=0;x<Width;x++) values[x]+=row[x]*weight;
                }
                int maximum=BitsPerSample==16 ? 65535 : 255;
                for (int x=0;x<Width;x++) destination[x]=(ushort)Math.Floor(Math.Max(0,Math.Min(maximum,values[x]))+.5);
            }
        }
        private double[] Horizontal(int y,CancellationToken cancellation)
        {
            Cached hit;
            if (cache.TryGetValue(y,out hit)) {order.Remove(hit.Node);order.AddLast(hit.Node);return hit.Values;}
            source.ReadRow(y,sourceRow,cancellation);
            var result=new double[Width];
            for (int x=0;x<Width;x++)
            {
                if ((x&2047)==0) cancellation.ThrowIfCancellationRequested();
                Axis axis=horizontal[x];double value=0;
                for (int i=0;i<axis.Indices.Length;i++) value+=sourceRow[axis.Indices[i]]*axis.Weights[i];
                result[x]=value;
            }
            cache[y]=new Cached {Values=result,Node=order.AddLast(y)};
            while (cache.Count>cacheRows) {int key=order.First.Value;order.RemoveFirst();cache.Remove(key);}
            return result;
        }
        private static Axis BuildAxis(int source,int target,int index,ResampleFilter filter)
        {
            if (source==target) return new Axis {Indices=new[] {index},Weights=new[] {1.0}};
            double scale=(double)source/target,center=(index+.5)*scale-.5;
            if (filter==ResampleFilter.Nearest) return new Axis {Indices=new[] {Math.Max(0,Math.Min(source-1,(int)Math.Floor(center+.5)))},Weights=new[] {1.0}};
            int support=filter==ResampleFilter.Bilinear ? 1 : filter==ResampleFilter.Lanczos ? 3 : 2;
            double widen=Math.Max(1,scale),radius=support*widen;
            int taps=checked((int)Math.Ceiling(2*radius)+1),start=(int)Math.Ceiling(center-radius);
            var positions=new int[taps];var weights=new double[taps];double total=0;
            for (int i=0;i<taps;i++)
            {
                int coordinate=start+i;positions[i]=Math.Max(0,Math.Min(source-1,coordinate));
                double weight=coordinate<0 || coordinate>=source ? 0 : Kernel(Math.Abs((coordinate-center)/widen),filter);
                weights[i]=weight;total+=weight;
            }
            if (total==0 || double.IsNaN(total)) throw new InvalidOperationException("Empty reconstruction footprint.");
            for (int i=0;i<taps;i++) weights[i]/=total;
            return new Axis {Indices=positions,Weights=weights};
        }
        private static double Kernel(double x,ResampleFilter filter)
        {
            switch (filter)
            {
                case ResampleFilter.Bilinear:return Math.Max(1-x,0);
                case ResampleFilter.Bicubic:return x<1 ? (1.5*x-2.5)*x*x+1 : x<2 ? ((-.5*x+2.5)*x-4)*x+2 : 0;
                case ResampleFilter.Mitchell:return x<1 ? ((7*x-12)*x*x+16.0/3)/6 : x<2 ? (((-7.0/3*x+12)*x-20)*x+32.0/3)/6 : 0;
                case ResampleFilter.Lanczos:return x<3 ? Sinc(x)*Sinc(x/3) : 0;
                default:throw new ArgumentOutOfRangeException(nameof(filter));
            }
        }
        private static double Sinc(double x) => x==0 ? 1 : Math.Sin(Math.PI*x)/(Math.PI*x);
    }
}
