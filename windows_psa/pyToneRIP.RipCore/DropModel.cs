// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;

namespace pyToneRIP.RipCore
{
    public sealed class DropModel
    {
        internal readonly int[] Values, Codes;
        public int BitDepth { get; }
        public DropModel(double[] sizes, int? rasterBitDepth = null)
        {
            if (sizes == null) throw new ArgumentNullException(nameof(sizes));
            var values = new List<int> { 0 };
            var codes = new List<int> { 0 };
            for (int i=0;i<sizes.Length;i++)
            {
                if (double.IsNaN(sizes[i]) || double.IsInfinity(sizes[i]) || sizes[i]>1) throw new ArgumentException("Invalid drop size.");
                if (sizes[i]<=0) continue;
                int value=(int)(sizes[i]*65535);
                if (value<=values[values.Count-1]) throw new ArgumentException("Drop endpoints must increase strictly.");
                values.Add(value); codes.Add(i+1);
            }
            if (values.Count==1) throw new ArgumentException("No active drops.");
            int bits=0;
            for (int code=codes[codes.Count-1];code!=0;code>>=1) bits++;
            BitDepth=rasterBitDepth ?? bits;
            if (BitDepth<bits || BitDepth>4) throw new ArgumentOutOfRangeException(nameof(rasterBitDepth));
            Values=values.ToArray(); Codes=codes.ToArray();
        }

        public int OrderedCode(int value, int threshold)
        {
            if (value<0 || value>65535 || threshold<0 || threshold>65535) throw new ArgumentOutOfRangeException();
            for (int i=Values.Length-1;i>0;i--)
            {
                int lower=Values[i-1];
                if (value<=lower) continue;
                int span=Values[i]-lower;
                long point=value-lower;
                if (span<65535) point=point*65535/span;
                return point>=threshold ? Codes[i] : Codes[i-1];
            }
            return 0;
        }

        internal long[] AdaptiveTable()
        {
            var table=new long[2048];
            int start=0, previousLevel=0, previousBase=0;
            for (int drop=1;drop<Values.Length;drop++)
            {
                int level=Values[drop]*127/65535;
                if (level<=previousLevel) throw new ArgumentException("Adaptive endpoints overlap on the 7-bit grid.");
                int end=level+256, length=end-start, basis=previousBase;
                for (int index=start;index<=end;index++)
                {
                    int distance=index-start, strength;
                    if (previousLevel==0)
                    {
                        basis=(level-previousLevel)*distance/length+1;
                        strength=(end-index)*255/length;
                    }
                    else
                    {
                        basis=((level-previousLevel)*distance+(end-index)*previousBase)/length;
                        strength=0;
                    }
                    table[index]=(long)(uint)Codes[drop] | ((long)level<<8) | ((long)basis<<16) | ((long)strength<<24);
                }
                start=end; previousLevel=level; previousBase=basis;
            }
            for (int i=start;i<table.Length;i++) table[i]=(long)(uint)Codes[Codes.Length-1] | ((long)previousLevel<<8);
            return table;
        }
    }
}
