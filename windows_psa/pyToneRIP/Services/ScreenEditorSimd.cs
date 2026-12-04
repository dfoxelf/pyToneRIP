using System;
using System.Numerics;

namespace pyToneRIP.Services
{
    // UWP editor only. RipCore has no SIMD assembly dependency and printing
    // keeps its scalar path unless an inspection caller supplies this callback.
    internal static class ScreenEditorSimd
    {
        internal static readonly Action<double[],int,double[],int,int,int> Accumulator=
            Vector.IsHardwareAccelerated?(Action<double[],int,double[],int,int,int>)Add:null;
        internal static void Add(double[] field,int destination,double[] weights,int source,int count,int amount)
        {
            int i=0,lanes=Vector<double>.Count;
            if(amount==1)
            {
                for(;i<=count-lanes;i+=lanes)
                    (new Vector<double>(field,destination+i)+new Vector<double>(weights,source+i)).CopyTo(field,destination+i);
            }
            else if(amount==-1)
            {
                for(;i<=count-lanes;i+=lanes)
                    (new Vector<double>(field,destination+i)-new Vector<double>(weights,source+i)).CopyTo(field,destination+i);
            }
            for(;i<count;i++)field[destination+i]+=amount*weights[source+i];
        }
    }
}
