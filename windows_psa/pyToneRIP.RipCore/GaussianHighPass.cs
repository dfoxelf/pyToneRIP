// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Threading;

namespace pyToneRIP.RipCore
{
    public sealed class InvertedGrayRows : IGrayRows
    {
        private readonly IGrayRows source;
        public int Width => source.Width;
        public int Height => source.Height;
        public int BitsPerSample => source.BitsPerSample;
        public InvertedGrayRows(IGrayRows source) {this.source=source ?? throw new ArgumentNullException(nameof(source));}
        public void ReadRow(int y,ushort[] destination,CancellationToken cancellation)
        {
            source.ReadRow(y,destination,cancellation);
            int maximum=BitsPerSample==16 ? 65535 : 255;
            for (int i=0;i<destination.Length;i++) destination[i]=(ushort)(maximum-destination[i]);
        }
    }

    /// <summary>G_sigma=1(QUAD(code))-QUAD(code), using four clamped halo rows and O(width) memory.</summary>
    public sealed class GaussianHighPass
    {
        private sealed class Cached
        {
            internal double[] Horizontal;
            internal ushort[] Codes;
            internal LinkedListNode<int> Node;
        }
        private readonly IGrayRows source;
        private readonly ushort[] lut;
        private readonly double[] weights=new double[5];
        private readonly Dictionary<int,Cached> cache=new Dictionary<int,Cached>();
        private readonly LinkedList<int> order=new LinkedList<int>();
        private readonly object gate=new object();
        public GaussianHighPass(IGrayRows codes,ushort[] lut)
        {
            if (codes==null || lut==null || lut.Length!=(1<<codes.BitsPerSample)) throw new ArgumentException("Invalid Gaussian code source or precision.");
            source=codes;this.lut=(ushort[])lut.Clone();
            double total=0;
            for (int i=0;i<5;i++) {weights[i]=Math.Exp(-(i*i)/2.0);total+=weights[i]*(i==0 ? 1 : 2);}
            for (int i=0;i<5;i++) weights[i]/=total;
        }
        public double[] ReadRow(int y,CancellationToken cancellation=default(CancellationToken))
        {
            if (y<0 || y>=source.Height) throw new ArgumentOutOfRangeException(nameof(y));
            lock (gate)
            {
                var needed=new Cached[9];
                for (int i=0;i<9;i++) needed[i]=Horizontal(Math.Max(0,Math.Min(source.Height-1,y+i-4)),cancellation);
                var result=new double[source.Width];
                for (int x=0;x<result.Length;x++)
                {
                    double value=weights[0]*needed[4].Horizontal[x];
                    for (int distance=1;distance<=4;distance++) value+=weights[distance]*(needed[4-distance].Horizontal[x]+needed[4+distance].Horizontal[x]);
                    result[x]=value-lut[needed[4].Codes[x]]/65535.0;
                }
                return result;
            }
        }
        private Cached Horizontal(int y,CancellationToken cancellation)
        {
            Cached row;
            if (cache.TryGetValue(y,out row)) {order.Remove(row.Node);order.AddLast(row.Node);return row;}
            var codes=new ushort[source.Width];source.ReadRow(y,codes,cancellation);
            var result=new double[source.Width];
            for (int x=0;x<result.Length;x++)
            {
                if ((x&2047)==0) cancellation.ThrowIfCancellationRequested();
                double value=weights[0]*lut[codes[x]]/65535.0;
                for (int d=1;d<=4;d++) value+=weights[d]*(lut[codes[Math.Max(0,x-d)]]+lut[codes[Math.Min(source.Width-1,x+d)]])/65535.0;
                result[x]=value;
            }
            row=new Cached {Horizontal=result,Codes=codes,Node=order.AddLast(y)};cache.Add(y,row);
            while (cache.Count>9) {int key=order.First.Value;order.RemoveFirst();cache.Remove(key);}
            return row;
        }
    }
}
