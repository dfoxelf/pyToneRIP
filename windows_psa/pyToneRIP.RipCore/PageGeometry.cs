// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;

namespace pyToneRIP.RipCore
{
    public sealed class PrintablePage
    {
        public string Id {get;set;}
        public string DisplayName {get;set;}
        public bool Implemented {get;set;}
        public bool OfflineValidated {get;set;}
        public string BlockedReason {get;set;}
        public double[] PhysicalMediaSizeMm {get;set;}
        public string WindowsMediaSizeName {get;set;}
        public double WidthPoints {get;set;}
        public double HeightPoints {get;set;}
        public double ImageableLeft {get;set;}
        public double ImageableBottom {get;set;}
        public double ImageableRight {get;set;}
        public double ImageableTop {get;set;}
        public bool Borderless {get;set;}
        public int? SpecialMediaSelector {get;set;}
        public int? NativeWidthMils {get;set;}
        public int? NativeHeightMils {get;set;}
        public int? NativeBottomMils {get;set;}
        public int? MediaSizeCode {get;set;}
        public string SheetGeometryClass {get;set;}="standard_sheet";
        public double PrintableHeightPoints=>ImageableTop-ImageableBottom;
        public double PrintableWidthPoints=>ImageableRight-ImageableLeft;
        public PrintablePage Clone()=>(PrintablePage)MemberwiseClone();
    }

    public sealed class PageGeometryOptions
    {
        public int PageUnits {get;set;}
        public int? LeadingFeedMils {get;set;}
        public bool UseImageableMargins {get;set;}
        public bool UseImageableBottom {get;set;}
        public int? BottomMarginMils {get;set;}
        public int? TopMarginMils {get;set;}
        public int? BorderlessBottomExtensionMils {get;set;}
        public bool BorderlessTopExtraUnit {get;set;}=true;
    }

    public struct NativePageGeometry
    {
        public int Width,Height,Top,Bottom;
        public static NativePageGeometry Calculate(PrintablePage page,PageGeometryOptions options)
        {
            if (page==null || options==null || options.PageUnits<=0 || !Positive(page.WidthPoints) || !Positive(page.HeightPoints)) throw new ArgumentException("Invalid page dimensions or command grid.");
            if (page.NativeWidthMils.HasValue!=page.NativeHeightMils.HasValue || page.NativeWidthMils.HasValue!=page.NativeBottomMils.HasValue) throw new ArgumentException("Incomplete native page format.");
            int units=options.PageUnits;
            int width=Round(page.WidthPoints*units/72),height=Round(page.HeightPoints*units/72);
            bool native=page.NativeWidthMils.HasValue;
            if (native)
            {
                if (page.NativeWidthMils<=0 || page.NativeHeightMils<=0) throw new ArgumentException("Invalid native page dimensions.");
                width=Round((double)page.NativeWidthMils.Value*units/1000);
                height=Round((double)page.NativeHeightMils.Value*units/1000);
            }
            int top=!options.LeadingFeedMils.HasValue ? -units
                : page.SpecialMediaSelector==0x0201 ? 0 : Round((double)units*options.LeadingFeedMils.Value/1000);
            int bottom=checked(height+Round(units*8.0/9));
            if (options.UseImageableMargins)
            {
                top=Round((page.HeightPoints-page.ImageableTop)*units/72);
                bottom=Round((page.HeightPoints-page.ImageableBottom)*units/72);
            }
            else if (native)
            {
                top++;bottom=height-Round((double)page.NativeBottomMils.Value*units/1000);
            }
            else if (options.UseImageableBottom)
            {
                bottom=options.BottomMarginMils.HasValue ? height-Round((double)options.BottomMarginMils.Value*units/1000)
                    : Round(page.ImageableTop*units/72);
                if (options.LeadingFeedMils<0) top++;
            }
            if (options.TopMarginMils.HasValue) top=Round((double)options.TopMarginMils.Value*units/1000);
            if (page.Borderless && options.BorderlessBottomExtensionMils.HasValue)
            {
                if (top<0 && options.BorderlessTopExtraUnit) top++;
                bottom=height+Round((double)options.BorderlessBottomExtensionMils.Value*units/1000)-1;
            }
            return new NativePageGeometry {Width=width,Height=height,Top=top,Bottom=bottom};
        }
        private static int Round(double value) => checked((int)Math.Round(value,MidpointRounding.ToEven));
        private static bool Positive(double value) => value>0 && !double.IsInfinity(value) && !double.IsNaN(value);
    }
}
