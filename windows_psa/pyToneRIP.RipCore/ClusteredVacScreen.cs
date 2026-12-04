// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Threading;
namespace pyToneRIP.RipCore
{
    // Retained CV&C geometry and adjacent-drop output, independent of the
    // retired catalogue of spot shapes. Preserve the tested 2020 variant.
    internal sealed class ClusteredVacScreen
    {
        internal sealed class Geometry
        {
            internal int U,V,P,Q;
            internal double Frequency,Angle;
        }
        internal int Width,Height;
        internal Geometry Basis;
        internal ushort[] Thresholds;
        internal static ClusteredVacScreen Build(int dpiX,int dpiY,double lpi,double angle,CancellationToken cancel,Action<double[],int,double[],int,int,int> fieldAdd=null)
        {
            if(dpiX<=0 || dpiY<=0 || double.IsNaN(lpi) || double.IsInfinity(lpi) || lpi<10 || lpi>600 || lpi>Math.Min(dpiX,dpiY)/4.0
                || double.IsNaN(angle) || double.IsInfinity(angle) || angle<0 || angle>90)throw new ArgumentException("Invalid CV&C geometry.");
            cancel.ThrowIfCancellationRequested();int gcd=Gcd(dpiX,dpiY),ax=dpiX/gcd,ay=dpiY/gcd;
            int scale=Math.Max(1,(int)Math.Floor(Math.Sqrt(65536.0/ax/ay)));scale=Math.Min(scale,Math.Max(1,4096/Math.Max(ax,ay)));
            int width=checked(ax*scale),height=checked(ay*scale);
            if((long)width*height>65536 || width>4096 || height>4096)throw new ArgumentException("Unsupported CV&C raster aspect ratio.");
            double unit=(double)dpiX/width,r=lpi/unit,a=angle*Math.PI/180;
            int u=(int)Math.Round(r*Math.Cos(a)),v=(int)Math.Round(r*Math.Sin(a));if(u==0 && v==0)u=1;
            var geometry=new Geometry {U=u,V=v,P=-v,Q=u,Frequency=unit*Math.Sqrt((double)u*u+(double)v*v),Angle=Math.Atan2(v,u)*180/Math.PI};
            return new ClusteredVacScreen {Width=width,Height=height,Basis=geometry,Thresholds=ClusteredVoidAndCluster.Build(width,height,geometry,cancel,fieldAdd).Thresholds};
        }
        internal int Index(int x,int y)
        {int xx=x%Width,yy=y%Height;if(xx<0)xx+=Width;if(yy<0)yy+=Height;return yy*Width+xx;}
        internal byte[][] ProcessRow(DropModel drops,ushort[] codes,ushort[] lut,int canvasWidth,int x,int globalX,int globalY,CancellationToken cancel)
        {
            var output=new byte[drops.BitDepth][];for(int b=0;b<output.Length;b++)output[b]=new byte[canvasWidth/8];
            int index=Index(globalX,globalY),rowStart=index-index%Width;
            for(int column=0;column<codes.Length;column++)
            {
                if((column&2047)==0)cancel.ThrowIfCancellationRequested();
                if(codes[column]>=lut.Length)throw new ArgumentException("CV&C source exceeds LUT precision.");
                int code=drops.OrderedCode(lut[codes[column]],Thresholds[index]);
                for(int b=0;b<output.Length;b++)if((code&(1<<b))!=0)output[b][(x+column)>>3]|=(byte)(0x80>>((x+column)&7));
                if(++index==rowStart+Width)index=rowStart;
            }
            return output;
        }
        private static int Gcd(int a,int b){while(b!=0){int t=a%b;a=b;b=t;}return a;}
    }
}
