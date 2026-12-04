// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using pyToneRIP.RipCore;

namespace pyToneRIP.RipWindows
{
    // Desktop-only WIC decoder. CopyPixels requests one source row. No
    // ColorConvertedBitmap or automatic ICC transform participates in RIP data.
    public sealed class TiffGrayDocument : IDisposable
    {
        private readonly FileStream input;
        private readonly TiffBitmapDecoder decoder;
        private readonly int thread=Thread.CurrentThread.ManagedThreadId;
        private bool disposed;
        public int PageCount {get {EnsureOpen();return decoder.Frames.Count;}}
        public TiffGrayDocument(string path)
        {
            input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            try
            {
                decoder=new TiffBitmapDecoder(input,BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.None);
                if(decoder.Frames.Count==0) throw new InvalidDataException("TIFF has no pages.");
            }
            catch {input.Dispose();throw;}
        }
        public TiffGrayPage OpenPage(int pageIndex,int processingBits,bool allowColor=true)
        {
            EnsureOpen();
            if(pageIndex<0 || pageIndex>=PageCount || (processingBits!=8 && processingBits!=16)) throw new ArgumentOutOfRangeException(nameof(pageIndex));
            return new TiffGrayPage(this,decoder.Frames[pageIndex],processingBits,allowColor);
        }
        internal void EnsureOpen()
        {
            if(disposed) throw new ObjectDisposedException(nameof(TiffGrayDocument));
            if(Thread.CurrentThread.ManagedThreadId!=thread) throw new InvalidOperationException("TIFF decoding must stay on its owning thread.");
        }
        public void Dispose()
        {
            if(disposed) return;
            EnsureOpen();disposed=true;input.Dispose();
        }
    }

    public sealed class TiffGrayPage : IGrayRows,IRgbRows
    {
        private readonly TiffGrayDocument document;
        private readonly BitmapFrame frame;
        private readonly PixelFormat format;
        private readonly int sourceBits,channels,stride;
        private readonly bool bgr,alpha,premultiplied,indexed;
        private readonly SampleColorSpace space;
        private readonly byte[] buffer;
        private readonly ushort[] pixels;
        private readonly IList<Color> palette;
        private readonly ushort[] palette16;
        private readonly IGrayRows oriented;
        private readonly IRgbRows orientedRgb;
        public int Orientation {get;}
        public double DpiX {get;}
        public double DpiY {get;}
        public int Width => oriented.Width;
        public int Height => oriented.Height;
        public int BitsPerSample {get;}
        int IRgbRows.BitsPerSample=>sourceBits;

        internal TiffGrayPage(TiffGrayDocument document,BitmapFrame frame,int bits,bool allowColor)
        {
            this.document=document;this.frame=frame;BitsPerSample=bits;format=frame.Format;
            int photo=Tag(frame,262,1),compression=Tag(frame,259,1);
            Orientation=Tag(frame,274,1);
            if(Orientation<1 || Orientation>8) throw new InvalidDataException("Invalid TIFF orientation.");
            if(!allowColor && bits==8 && (format!=PixelFormats.Gray8 || photo!=1 || Orientation!=1 || (compression!=1 && compression!=5)))
                throw new InvalidDataException("8-bit input requires single-channel BlackIsZero TIFF with Orientation=1 and uncompressed or LZW data.");
            sourceBits=8;channels=1;space=SampleColorSpace.Gray;
            if(format==PixelFormats.Gray8 || format==PixelFormats.Gray16) sourceBits=format==PixelFormats.Gray16?16:8;
            else if(format==PixelFormats.Rgb24 || format==PixelFormats.Bgr24) {channels=3;space=SampleColorSpace.Rgb;bgr=format==PixelFormats.Bgr24;}
            else if(format==PixelFormats.Rgb48) {channels=3;space=SampleColorSpace.Rgb;sourceBits=16;}
            else if(format==PixelFormats.Bgra32 || format==PixelFormats.Pbgra32 || format==PixelFormats.Bgr32)
            {channels=4;space=SampleColorSpace.Rgb;bgr=true;alpha=format!=PixelFormats.Bgr32;premultiplied=format==PixelFormats.Pbgra32;}
            else if(format==PixelFormats.Rgba64 || format==PixelFormats.Prgba64)
            {channels=4;space=SampleColorSpace.Rgb;sourceBits=16;alpha=true;premultiplied=format==PixelFormats.Prgba64;}
            else if(format==PixelFormats.Cmyk32) {channels=4;space=SampleColorSpace.Cmyk;}
            else if(photo==5 && format.BitsPerPixel==64) {channels=4;space=SampleColorSpace.Cmyk;sourceBits=16;}
            else if(format==PixelFormats.BlackWhite || format==PixelFormats.Gray2 || format==PixelFormats.Gray4) {sourceBits=8;}
            else if(format==PixelFormats.Indexed1 || format==PixelFormats.Indexed2 || format==PixelFormats.Indexed4 || format==PixelFormats.Indexed8)
            {
                indexed=true;palette=frame.Palette?.Colors;
                if(palette==null || palette.Count==0) throw new InvalidDataException("TIFF palette is missing.");
                palette16=(frame.Metadata as BitmapMetadata)?.GetQuery("/ifd/{ushort=320}") as ushort[];
                if(palette16!=null)
                {
                    if(palette16.Length!=3*(1<<format.BitsPerPixel)) throw new InvalidDataException("Original 16-bit TIFF palette has an invalid size.");
                    channels=3;sourceBits=16;space=SampleColorSpace.Rgb;
                }
                else if(bits==16) throw new InvalidDataException("Original 16-bit TIFF palette is unavailable.");
                else {channels=4;space=SampleColorSpace.Rgb;alpha=true;}
            }
            else throw new NotSupportedException("Unsupported TIFF pixel format: "+format);
            // WIC has already mapped WhiteIsZero to its Gray pixel format.
            // Do not invert again; photo remains metadata, never a second transform.
            stride=checked((int)(((long)frame.PixelWidth*format.BitsPerPixel+7)/8));
            buffer=new byte[stride];pixels=new ushort[checked(frame.PixelWidth*channels)];
            var stored=new StoredRows(this);
            oriented=Orientation==1 ? (IGrayRows)stored : new OrientedGrayRows(stored,Orientation);
            if(photo==2 && space==SampleColorSpace.Rgb && !indexed)
            {
                var storedRgb=new StoredRgbRows(this);orientedRgb=Orientation==1?(IRgbRows)storedRgb:new OrientedRgbRows(storedRgb,Orientation);
            }
            DpiX=Orientation>=5 ? frame.DpiY:frame.DpiX;DpiY=Orientation>=5 ? frame.DpiX:frame.DpiY;
        }
        public void ReadRow(int y,ushort[] output,CancellationToken cancel)
        {
            document.EnsureOpen();oriented.ReadRow(y,output,cancel);
        }
        private void ReadStored(int y,ushort[] output,CancellationToken cancel)
        {
            document.EnsureOpen();cancel.ThrowIfCancellationRequested();
            if(y<0 || y>=frame.PixelHeight || output==null || output.Length<frame.PixelWidth) throw new ArgumentOutOfRangeException(nameof(y));
            ReadSamples(y,cancel);
            GrayConversion.Convert(pixels,frame.PixelWidth,sourceBits,BitsPerSample,space,alpha,premultiplied,output,cancel);
        }
        private void ReadSamples(int y,CancellationToken cancel)
        {
            document.EnsureOpen();cancel.ThrowIfCancellationRequested();
            frame.CopyPixels(new Int32Rect(0,y,frame.PixelWidth,1),buffer,stride,0);
            int bpp=format.BitsPerPixel;
            if(indexed || bpp<8)
            {
                int mask=(1<<bpp)-1;
                for(int x=0;x<frame.PixelWidth;x++)
                {
                    int value=(buffer[(x*bpp)>>3]>>(8-bpp-((x*bpp)&7)))&mask;
                    if(indexed)
                    {
                        if(palette16!=null)
                        {
                            int count=1<<bpp,p=3*x;
                            pixels[p]=palette16[value];pixels[p+1]=palette16[count+value];pixels[p+2]=palette16[2*count+value];
                        }
                        else
                        {
                            if(value>=palette.Count) throw new InvalidDataException("TIFF palette index is out of range.");
                            Color color=palette[value];int p=4*x;
                            pixels[p]=color.R;pixels[p+1]=color.G;pixels[p+2]=color.B;pixels[p+3]=color.A;
                        }
                    }
                    else pixels[x]=(ushort)(value*255/mask);
                }
            }
            else
            {
                int bytes=sourceBits/8;
                for(int x=0;x<frame.PixelWidth;x++)
                    for(int c=0;c<channels;c++)
                    {
                        int offset=(x*channels+(bgr && c<3 ? 2-c:c))*bytes;
                        pixels[x*channels+c]=(ushort)(bytes==1?buffer[offset]:buffer[offset]|buffer[offset+1]<<8);
                    }
            }
            // Bgr32's fourth byte is padding, not alpha. Compact before passing
            // the row to the numeric converter, whose RGB stride is three.
            if(format==PixelFormats.Bgr32)
                for(int x=0;x<frame.PixelWidth;x++) {pixels[3*x]=pixels[4*x];pixels[3*x+1]=pixels[4*x+1];pixels[3*x+2]=pixels[4*x+2];}
        }
        public void ReadRgbRow(int y,ushort[] output,CancellationToken cancel)
        {
            document.EnsureOpen();if(orientedRgb==null) throw new NotSupportedException("RGB selector calibration requires original RGB TIFF samples.");
            orientedRgb.ReadRgbRow(y,output,cancel);
        }
        private static int Tag(BitmapFrame frame,int tag,int fallback)
        {
            var metadata=frame.Metadata as BitmapMetadata;
            object value=metadata?.GetQuery("/ifd/{ushort="+tag+"}");
            return value==null?fallback:Convert.ToInt32(value,System.Globalization.CultureInfo.InvariantCulture);
        }
        private sealed class StoredRows : IGrayRows
        {
            private readonly TiffGrayPage owner;
            internal StoredRows(TiffGrayPage owner) {this.owner=owner;}
            public int Width => owner.frame.PixelWidth;
            public int Height => owner.frame.PixelHeight;
            public int BitsPerSample => owner.BitsPerSample;
            public void ReadRow(int y,ushort[] output,CancellationToken cancel) => owner.ReadStored(y,output,cancel);
        }
        private sealed class StoredRgbRows : IRgbRows
        {
            private readonly TiffGrayPage owner;
            internal StoredRgbRows(TiffGrayPage owner) {this.owner=owner;}
            public int Width=>owner.frame.PixelWidth;
            public int Height=>owner.frame.PixelHeight;
            public int BitsPerSample=>owner.sourceBits;
            public void ReadRgbRow(int y,ushort[] output,CancellationToken cancel)
            {
                if(y<0 || y>=Height || output==null || output.Length<checked(Width*3)) throw new ArgumentOutOfRangeException(nameof(y));
                owner.ReadSamples(y,cancel);int channels=owner.format==PixelFormats.Bgr32?3:owner.channels;
                for(int x=0;x<Width;x++) Array.Copy(owner.pixels,x*channels,output,x*3,3);
            }
        }
    }
}
