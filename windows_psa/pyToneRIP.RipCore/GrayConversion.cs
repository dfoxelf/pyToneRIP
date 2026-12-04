// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Threading;

namespace pyToneRIP.RipCore
{
    public enum SampleColorSpace { Gray, Rgb, Cmyk }

    public static class GrayConversion
    {
        // Input is encoded unsigned samples. Alpha is last; compositing is onto
        // white. The 8-bit path intentionally retains its integer coefficients.
        public static void Convert(ushort[] pixels,int width,int sourceBits,int targetBits,
            SampleColorSpace space,bool alpha,bool premultiplied,ushort[] output,CancellationToken cancel)
        {
            if (pixels==null || output==null || width<=0 || output.Length<width ||
                (sourceBits!=8 && sourceBits!=16) || (targetBits!=8 && targetBits!=16) ||
                !Enum.IsDefined(typeof(SampleColorSpace),space)) throw new ArgumentException("Invalid pixel conversion.");
            int colors=space==SampleColorSpace.Gray ? 1 : space==SampleColorSpace.Rgb ? 3 : 4;
            int channels=colors+(alpha?1:0);
            if (pixels.Length<checked(width*channels)) throw new ArgumentException("Incomplete pixel row.");
            int max=sourceBits==8 ? 255 : 65535;
            for (int x=0;x<width;x++)
            {
                if ((x&4095)==0) cancel.ThrowIfCancellationRequested();
                int p=x*channels;
                for(int c=0;c<channels;c++) if(pixels[p+c]>max) throw new ArgumentException("Sample exceeds source precision.");
                if (sourceBits==8 && targetBits==8 && space!=SampleColorSpace.Cmyk)
                {
                    int r=pixels[p],g=colors==1?r:pixels[p+1],b=colors==1?r:pixels[p+2];
                    if (alpha)
                    {
                        int a=pixels[p+colors];
                        r=Composite8(r,a,premultiplied);g=Composite8(g,a,premultiplied);b=Composite8(b,a,premultiplied);
                    }
                    output[x]=(ushort)((r*19595+g*38470+b*7471+32768)>>16);
                    continue;
                }
                double value;
                if (space==SampleColorSpace.Cmyk)
                {
                    value=(299.0*(max-pixels[p])+587.0*(max-pixels[p+1])+114.0*(max-pixels[p+2]))/(1000.0*max);
                    value*=1.0-pixels[p+3]/(double)max;
                }
                else if (colors==1) value=pixels[p]/(double)max;
                else value=(299.0*pixels[p]+587.0*pixels[p+1]+114.0*pixels[p+2])/(1000.0*max);
                if (alpha)
                {
                    double a=pixels[p+colors]/(double)max;
                    value=(premultiplied?value:value*a)+1.0-a;
                }
                int gray=(int)Math.Floor(Math.Min(1.0,value)*65535.0+0.5);
                output[x]=(ushort)(targetBits==8 ? (gray+128)/257 : gray);
            }
        }

        public static void FromScRgb(float[] rgba,int width,ushort[] output,out long below,out long above,CancellationToken cancel)
        {
            if (rgba==null || output==null || width<=0 || rgba.Length<checked(width*4) || output.Length<width) throw new ArgumentException("Invalid scRGB row.");
            below=above=0;
            for(int x=0;x<width;x++)
            {
                if ((x&4095)==0) cancel.ThrowIfCancellationRequested();
                int p=4*x;double a=rgba[p+3],r=rgba[p],g=rgba[p+1],b=rgba[p+2];
                if (!Finite(a) || a<0 || a>1 || !Finite(r) || !Finite(g) || !Finite(b)) throw new ArgumentException("XPS raster contains non-finite samples or invalid alpha.");
                if (r==g && r==b) {r=Encode(r+1.0-a);g=b=r;}
                else {r=Encode(r+1.0-a);g=Encode(g+1.0-a);b=Encode(b+1.0-a);}
                double value=(299*r+587*g+114*b)/1000.0;
                if (value<0) {below++;value=0;} else if(value>1) {above++;value=1;}
                output[x]=(ushort)Math.Floor(value*65535.0+0.5);
            }
        }
        private static int Composite8(int value,int alpha,bool premultiplied) => premultiplied ? Math.Min(255,value+255-alpha) : (value*alpha+255*(255-alpha)+127)/255;
        public static void ScRgbToRgb16(float[] rgba,int width,ushort[] output,CancellationToken cancel)
        {
            if(rgba==null || output==null || width<=0 || rgba.Length<checked(width*4) || output.Length<checked(width*3)) throw new ArgumentException("Invalid scRGB row.");
            for(int x=0;x<width;x++)
            {
                if((x&4095)==0) cancel.ThrowIfCancellationRequested();int p=4*x;double a=rgba[p+3],r=rgba[p],g=rgba[p+1],b=rgba[p+2];
                if(!Finite(a) || a<0 || a>1 || !Finite(r) || !Finite(g) || !Finite(b)) throw new ArgumentException("XPS raster contains non-finite samples or invalid alpha.");
                if(r==g && r==b) {r=Encode(r+1.0-a);g=b=r;}else {r=Encode(r+1.0-a);g=Encode(g+1.0-a);b=Encode(b+1.0-a);}
                output[3*x]=RgbSample(r);output[3*x+1]=RgbSample(g);output[3*x+2]=RgbSample(b);
            }
        }
        private static ushort RgbSample(double value)=>(ushort)Math.Floor(Math.Max(0,Math.Min(1,value))*65535.0+.5);
        private static double Encode(double value) => value<=0.0031308 ? 12.92*value : 1.055*Math.Pow(value,1.0/2.4)-0.055;
        private static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
    }
}
