// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
namespace pyToneRIP.RipCore
{
    public enum LayoutOrientation {Auto,Portrait,Landscape}
    public sealed class ImageSizeRequest
    {
        public double? WidthMm {get;set;}
        public double? HeightMm {get;set;}
        public double? ScalePercent {get;set;}
        public bool Fit {get;set;}
        public bool NativeSize {get;set;}
        public ResampleFilter Resampling {get;set;}=ResampleFilter.Lanczos;
        public LayoutOrientation Orientation {get;set;}=LayoutOrientation.Auto;
        public bool Center {get;set;}=true;
        public double? Xmm {get;set;}
        public double? Ymm {get;set;}
        public bool WindowsPage {get;set;}
        public void Validate()
        {
            foreach(double? n in new[] {WidthMm,HeightMm,ScalePercent}) if(n.HasValue && (!Finite(n.Value) || n.Value<=0)) throw new ArgumentException("Image size/scale must be finite and positive.");
            int modes=(WidthMm.HasValue || HeightMm.HasValue?1:0)+(ScalePercent.HasValue?1:0)+(Fit?1:0)+(NativeSize?1:0);
            if(modes>1) throw new ArgumentException("Select only one sizing mode: width/height, scale, fit or native size.");
            if(Center && (Xmm.HasValue || Ymm.HasValue)) throw new ArgumentException("Centering cannot be combined with explicit position.");
            foreach(double? n in new[] {Xmm,Ymm}) if(n.HasValue && (!Finite(n.Value) || n.Value<0)) throw new ArgumentException("Image position must be finite and non-negative.");
            if(!Enum.IsDefined(typeof(ResampleFilter),Resampling) || !Enum.IsDefined(typeof(LayoutOrientation),Orientation)) throw new ArgumentException("Invalid image processing mode.");
        }
        private static bool Finite(double value)=>!double.IsNaN(value) && !double.IsInfinity(value);
    }
    public sealed class PageLayout
    {
        public IGrayRows Rendered {get;private set;}
        public int CanvasWidth {get;private set;}
        public int CanvasHeight {get;private set;}
        public int PlacementX {get;private set;}
        public int PlacementY {get;private set;}
        public static PageLayout Calculate(IGrayRows source,double? dpiX,double? dpiY,PrintablePage page,PrintMode mode,ImageSizeRequest request)
        {
            if(source==null || page==null || mode==null || request==null) throw new ArgumentNullException(nameof(source));
            request.Validate();
            int canvasRaw=checked((int)(page.PrintableWidthPoints*mode.HorizontalDpi/72.0)),canvasWidth=canvasRaw-canvasRaw%8;
            int canvasHeight=checked((int)(page.PrintableHeightPoints*mode.VerticalDpi/72.0));
            if(canvasWidth<=0 || canvasHeight<=0) throw new ArgumentException("PPD printable region does not produce a positive raster canvas.");
            if(request.WindowsPage)
            {
                if(page.WidthPoints<=0 || page.HeightPoints<=0) throw new ArgumentException("Physical page dimensions must be positive.");
                int left=Clamp(Round(source.Width*page.ImageableLeft/page.WidthPoints),0,source.Width-1);
                int right=Clamp(Round(source.Width*page.ImageableRight/page.WidthPoints),left+1,source.Width);
                int top=Clamp(Round(source.Height*(page.HeightPoints-page.ImageableTop)/page.HeightPoints),0,source.Height-1);
                int bottom=Clamp(Round(source.Height*(page.HeightPoints-page.ImageableBottom)/page.HeightPoints),top+1,source.Height);
                IGrayRows cropped=new CroppedGrayRows(source,left,top,right-left,bottom-top);
                return new PageLayout {Rendered=Resize(cropped,canvasWidth,canvasHeight,request.Resampling),CanvasWidth=canvasWidth,CanvasHeight=canvasHeight};
            }
            IGrayRows oriented=source;
            bool rotate=request.Orientation==LayoutOrientation.Portrait && source.Width>source.Height || request.Orientation==LayoutOrientation.Landscape && source.Height>source.Width;
            if(rotate) {oriented=new OrientedGrayRows(source,8);var swap=dpiX;dpiX=dpiY;dpiY=swap;}
            double printableW=page.PrintableWidthPoints*25.4/72.0,printableH=page.PrintableHeightPoints*25.4/72.0,aspect=oriented.Width/(double)oriented.Height,width,height;
            if(request.WidthMm.HasValue || request.HeightMm.HasValue)
            {
                if(request.WidthMm.HasValue && request.HeightMm.HasValue) {width=Math.Min(request.WidthMm.Value,request.HeightMm.Value*aspect);height=width/aspect;}
                else if(request.WidthMm.HasValue) {width=request.WidthMm.Value;height=width/aspect;}
                else {height=request.HeightMm.Value;width=height*aspect;}
            }
            else if(request.NativeSize || request.ScalePercent.HasValue)
            {
                if(!dpiX.HasValue || !dpiY.HasValue || dpiX<=0 || dpiY<=0 || double.IsNaN(dpiX.Value) || double.IsNaN(dpiY.Value) || double.IsInfinity(dpiX.Value) || double.IsInfinity(dpiY.Value)) throw new ArgumentException("Native size/scale requires valid source resolution.");
                double scale=(request.ScalePercent??100.0)/100.0;width=oriented.Width/dpiX.Value*25.4*scale;height=oriented.Height/dpiY.Value*25.4*scale;
            }
            else {height=Math.Min(printableW/aspect,printableH);width=height*aspect;}
            int targetW=Math.Max(1,Round(width*mode.HorizontalDpi/25.4)),targetH=Math.Max(1,Round(height*mode.VerticalDpi/25.4));
            bool fit=request.Fit || !request.WidthMm.HasValue && !request.HeightMm.HasValue && !request.ScalePercent.HasValue && !request.NativeSize;
            if(fit && (targetW>canvasWidth || targetH>canvasHeight))
            {
                double scale=Math.Min(canvasWidth/(double)targetW,canvasHeight/(double)targetH);targetW=Math.Max(1,(int)Math.Floor(targetW*scale));targetH=Math.Max(1,(int)Math.Floor(targetH*scale));
            }
            if(targetW>canvasWidth || targetH>canvasHeight) throw new ArgumentException("Image exceeds the printable region.");
            int x=request.Center?(canvasWidth-targetW)/2:Round((request.Xmm??0)*mode.HorizontalDpi/25.4),y=request.Center?(canvasHeight-targetH)/2:Round((request.Ymm??0)*mode.VerticalDpi/25.4);
            if((long)x+targetW>canvasWidth || (long)y+targetH>canvasHeight) throw new ArgumentException("Image placement exceeds the printable region.");
            return new PageLayout {Rendered=Resize(oriented,targetW,targetH,request.Resampling),CanvasWidth=canvasWidth,CanvasHeight=canvasHeight,PlacementX=x,PlacementY=y};
        }
        private static int Clamp(int value,int low,int high)=>Math.Min(Math.Max(value,low),high);
        private static int Round(double n)=>checked((int)Math.Round(n,MidpointRounding.ToEven));
        private static IGrayRows Resize(IGrayRows source,int width,int height,ResampleFilter filter)=>source.Width==width && source.Height==height ? source:new ResampledGrayRows(source,width,height,filter);
    }
}
