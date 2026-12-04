// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text.RegularExpressions;
using System.Threading;

namespace pyToneRIP.RipCore
{
    // Bounded scanline generator. The same geometric font is used by the
    // Python implementation; no operating-system fonts or full-page bitmap.
    public sealed class TonalTestPage : IGrayRows
    {
        private sealed class Shape
        {
            internal double X,Y,W,H,A,B; internal int Kind; internal string Text;
        }
        [DataContract]
        private sealed class FontData
        {
            [DataMember(Name="glyphs")] public Dictionary<string,string> Glyphs {get;set;}
        }
        private readonly List<Shape> shapes=new List<Shape>();
        private readonly Dictionary<char,List<double[]>> outlines=new Dictionary<char,List<double[]>>();
        private readonly Dictionary<string,ushort[]> masks=new Dictionary<string,ushort[]>();
        private readonly int dpi;
        private double headerY;
        public double BodyY {get;private set;}
        public double WidthMm=>190;
        public double HeightMm {get;private set;}
        public int Width {get;private set;}
        public int Height {get;private set;}
        public int BitsPerSample=>16;
        public TonalTestPage(string printerLabel,string day=null,int dpi=360)
        {
            if(dpi!=360 && dpi!=720) throw new ArgumentException("Tonal target DPI must be 360 or 720.");
            this.dpi=dpi;
            using(var input=typeof(TonalTestPage).Assembly.GetManifestResourceStream("pyToneRIP.RipCore.Data.tonal_test_font.json")??throw new FileNotFoundException("Tonal target font is missing."))
            {
                var font=(FontData)new DataContractJsonSerializer(typeof(FontData),new DataContractJsonSerializerSettings {UseSimpleDictionaryFormat=true}).ReadObject(input);
                foreach(var glyph in font.Glyphs) outlines[glyph.Key[0]]=Outline(glyph.Value);
            }
            Header("pyToneRIP - Tonal Test",11);
            string label=new string((printerLabel??"").Take(128).Select(c=>c>=32 && c<=126?c:'?').ToArray());
            Header(label+(label.Length>0?" | ":"")+(day??DateTime.Today.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture)),8);
            Header("16-bit grayscale | "+dpi.ToString(CultureInfo.InvariantCulture)+" DPI",8);
            BodyY=headerY+1.5;
            Add(0,0,186,14,1,1,0);Add(0,18,186,14,2,0,1);
            Add(6,40,72,72,3,1,0);Add(108,40,72,72,3,1,21);
            Add(6,119,72,72,3,0,0);Add(108,119,72,72,3,0,21);
            Text(8,114+BodyY,"Continuous",8);Text(111,114+BodyY,"21 rings",8);
            for(int j=0;j<21;j++) Add(j*186.0/21,205,186.0/21,12,0,1-j/20.0,0);
            Add(0,224,186,12,1,1,0);
            for(int j=0;j<51;j++) Add(j*186.0/51,243,186.0/51,12,0,1-j/50.0,0);
            for(int j=0;j<=10;j++) {string labelNumber=(10-j).ToString(CultureInfo.InvariantCulture);Text(j*18.3,218+BodyY,labelNumber,7.5);Text(j*18.3,256+BodyY,labelNumber,7.5);}
            HeightMm=256+7.5*25.4/72+BodyY+4;
            Width=(int)Math.Floor(WidthMm*dpi/25.4+.5);Height=(int)Math.Floor(HeightMm*dpi/25.4+.5);
        }
        private void Text(double x,double y,string text,double points)
        {
            double h=points*25.4/72;
            shapes.Add(new Shape {X=x,Y=y,W=text.Length*h*16/24,H=h,Kind=4,A=points,Text=text});
        }
        private void Header(string text,double points)
        {
            int capacity=Math.Max(10,(int)Math.Floor(186/(points*25.4/72*16/24)));
            while(text.Length>0)
            {
                int n=Math.Min(text.Length,capacity);
                if(n<text.Length) {int split=text.LastIndexOf(' ',n);if(split>0) n=split;}
                Text(0,headerY,text.Substring(0,n),points);headerY+=points*25.4/72+.5;text=text.Substring(n).TrimStart(' ');
            }
        }
        private void Add(double x,double y,double w,double h,int kind,double a,double b)
            =>shapes.Add(new Shape {X=x,Y=y+BodyY,W=w,H=h,Kind=kind,A=a,B=b});
        private static List<double[]> Outline(string path)
        {
            var tokens=Regex.Matches(path,@"[MLQ]|-?\d+").Cast<Match>().Select(m=>m.Value).ToArray();
            var edges=new List<double[]>();double x=0,y=0;int pos=0;
            while(pos<tokens.Length)
            {
                string op=tokens[pos++];double a=double.Parse(tokens[pos++],CultureInfo.InvariantCulture),b=double.Parse(tokens[pos++],CultureInfo.InvariantCulture);
                if(op=="M") {x=a;y=b;}
                else if(op=="L") {edges.Add(new[] {x,y,a,b});x=a;y=b;}
                else
                {
                    double c=double.Parse(tokens[pos++],CultureInfo.InvariantCulture),d=double.Parse(tokens[pos++],CultureInfo.InvariantCulture),px=x,py=y;
                    for(int k=1;k<=12;k++) {double t=k/12.0,s=1-t,nx=s*s*x+2*s*t*a+t*t*c,ny=s*s*y+2*s*t*b+t*t*d;edges.Add(new[] {px,py,nx,ny});px=nx;py=ny;}
                    x=c;y=d;
                }
            }
            return edges;
        }
        private ushort[] Mask(char character,int height)
        {
            string key=((int)character).ToString(CultureInfo.InvariantCulture)+":"+height;
            ushort[] mask;if(masks.TryGetValue(key,out mask)) return mask;
            int width=(int)Math.Ceiling(height*16.0/24);mask=new ushort[width*height];
            List<double[]> edges;if(!outlines.TryGetValue(character,out edges)) edges=outlines['?'];
            for(int py=0;py<height;py++) for(int px=0;px<width;px++)
            {
                double gx=(px+.5)*16/width,gy=(py+.5)*24/height,distance=1e30;
                foreach(var e in edges)
                {
                    double dx=e[2]-e[0],dy=e[3]-e[1],den=dx*dx+dy*dy,t=den>0?((gx-e[0])*dx+(gy-e[1])*dy)/den:0;
                    t=Math.Max(0,Math.Min(1,t));double ex=gx-e[0]-t*dx,ey=gy-e[1]-t*dy;distance=Math.Min(distance,ex*ex+ey*ey);
                }
                double alpha=Math.Max(0,Math.Min(1,.5+(.8-Math.Sqrt(distance))*height/24));mask[py*width+px]=(ushort)Math.Floor(alpha*65535+.5);
            }
            masks.Add(key,mask);return mask;
        }
        public void ReadRow(int y,ushort[] destination,CancellationToken cancellation)
        {
            if(y<0 || y>=Height || destination==null || destination.Length<Width) throw new ArgumentException("Invalid tonal target row.");
            cancellation.ThrowIfCancellationRequested();for(int x=0;x<Width;x++) destination[x]=65535;
            double my=(y+.5)*25.4/dpi-2;
            foreach(var p in shapes)
            {
                if(my<p.Y || my>=p.Y+p.H) continue;
                int x0=Math.Max(0,(int)Math.Ceiling((p.X+2)*dpi/25.4-.5)),x1=Math.Min(Width,(int)Math.Ceiling((p.X+p.W+2)*dpi/25.4-.5));
                double v=(my-p.Y)/p.H;
                for(int x=x0;x<x1;x++)
                {
                    double mx=(x+.5)*25.4/dpi-2,u=(mx-p.X)/p.W,ink;
                    if(p.Kind==4)
                    {
                        double advance=p.H*16/24;int index=(int)Math.Floor((mx-p.X)/advance);
                        int gh=(int)Math.Ceiling(p.A*dpi/72),gw=(int)Math.Ceiling(gh*16.0/24),px=(int)Math.Floor(((mx-p.X)-index*advance)/advance*gw),py=(int)Math.Floor(v*gh);
                        if(index<0 || index>=p.Text.Length || px<0 || px>=gw || py<0 || py>=gh) continue;
                        double alpha=Mask(p.Text[index],gh)[py*gw+px]/65535.0;
                        destination[x]=(ushort)Math.Floor(destination[x]*(1-alpha)+.5);continue;
                    }
                    if(p.Kind==0) ink=p.A;
                    else if(p.Kind==1) ink=p.A+(p.B-p.A)*u;
                    else if(p.Kind==2) ink=p.A+(p.B-p.A)*v;
                    else
                    {
                        double radius=Math.Sqrt((u-.5)*(u-.5)+(v-.5)*(v-.5))*2;if(radius>1) continue;
                        if(p.B>0) radius=Math.Min(p.B-1,Math.Floor(radius*p.B))/(p.B-1);ink=p.A!=0?1-radius:radius;
                    }
                    destination[x]=(ushort)Math.Floor((1-ink)*65535+.5);
                }
            }
        }
    }
}
