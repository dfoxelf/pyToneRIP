// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Xml;

namespace pyToneRIP.RipCore
{
    public sealed class TicketOption
    {
        public string Id {get;}
        public IReadOnlyDictionary<string,string> Properties {get;}
        public TicketOption(string id,IDictionary<string,string> properties)
        {Id=id??"";Properties=new Dictionary<string,string>(properties??new Dictionary<string,string>(),StringComparer.Ordinal);}
    }
    public sealed class TicketFeatures
    {
        private const string Namespace="http://schemas.microsoft.com/windows/2003/08/printing/printschemaframework";
        private readonly Dictionary<string,TicketOption> features=new Dictionary<string,TicketOption>(StringComparer.Ordinal);
        public IReadOnlyDictionary<string,TicketOption> Features=>features;
        public static TicketFeatures Parse(byte[] xml)
        {
            var result=new TicketFeatures();
            if(xml==null || xml.Length==0) return result;
            if(xml.Length>16*1024*1024) throw new InvalidDataException("PrintTicket exceeds the size limit.");
            var document=new XmlDocument {XmlResolver=null};
            using(var stream=new MemoryStream(xml,false)) using(var reader=XmlReader.Create(stream,new XmlReaderSettings {DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=16*1024*1024})) document.Load(reader);
            var root=document.DocumentElement;
            if(root==null || root.LocalName!="PrintTicket" || root.NamespaceURI!=Namespace) throw new InvalidDataException("Expected a PrintTicket document.");
            var parameters=new Dictionary<string,string>(StringComparer.Ordinal);
            foreach(XmlNode node in root.ChildNodes)
                if(Is(node,"ParameterInit")) {var value=Child(node,"Value");if(value!=null && value.InnerText.Length>0) parameters[Name(node)]=value.InnerText;}
            foreach(XmlNode node in root.ChildNodes)
                if(Is(node,"Feature"))
                {
                    var option=Child(node,"Option");if(option==null) continue;
                    var properties=new Dictionary<string,string>(StringComparer.Ordinal);
                    foreach(XmlNode property in option.SelectNodes(".//*"))
                        if(Is(property,"ScoredProperty") || Is(property,"Property"))
                        {
                            var value=Child(property,"Value");string text=value?.InnerText;
                            var reference=Child(property,"ParameterRef");
                            if(text==null && reference!=null) parameters.TryGetValue(Name(reference),out text);
                            if(text!=null) properties[Name(property)]=text;
                        }
                    result.features[Name(node)]=new TicketOption(Name(option),properties);
                }
            return result;
        }
        public TicketFeatures Clone() {var copy=new TicketFeatures();copy.Merge(this);return copy;}
        public void Merge(TicketFeatures child)
        {
            if(child==null) throw new ArgumentNullException(nameof(child));
            foreach(var entry in child.features)
            {
                TicketOption old;var props=new Dictionary<string,string>(StringComparer.Ordinal);
                if(features.TryGetValue(entry.Key,out old) && old.Id==entry.Value.Id) foreach(var property in old.Properties) props[property.Key]=property.Value;
                foreach(var property in entry.Value.Properties) props[property.Key]=property.Value;
                features[entry.Key]=new TicketOption(entry.Value.Id,props);
            }
        }
        public string Option(string name,string fallback) {TicketOption value;return features.TryGetValue(name,out value) ? value.Id:fallback;}
        public string Property(string feature,string name,string fallback)
        {TicketOption option;string value;return features.TryGetValue(feature,out option) && option.Properties.TryGetValue(name,out value) ? value:fallback;}
        public void ValidateHostFeatures()
        {
            foreach(var entry in features)
            {
                string name=entry.Key,option=entry.Value.Id;
                if(name.Contains("NUp"))
                {
                    string count;
                    if(entry.Value.Properties.TryGetValue("PagesPerSheet",out count) ? int.Parse(count,CultureInfo.InvariantCulture)!=1 : option!="None" && option!="Identity" && option!="OneUp") throw new NotSupportedException("High-precision XPS rendering does not support host N-up.");
                }
                if(name.Contains("Duplex") && option!="OneSided" && option!="None") throw new NotSupportedException("High-precision XPS rendering requires a one-sided ticket.");
                if(name=="PageScaling" && option!="None" && option!="Identity") throw new NotSupportedException("High-precision XPS rendering requires application-composed page scaling.");
                if(name=="PageForceFrontSide" && option!="None" && option!="False") throw new NotSupportedException("Front-side blank insertion requires a supported duplex workflow.");
            }
        }
        private static bool Is(XmlNode node,string name)=>node.LocalName==name && node.NamespaceURI==Namespace;
        private static XmlNode Child(XmlNode parent,string name) {foreach(XmlNode node in parent.ChildNodes) if(Is(node,name)) return node;return null;}
        private static string Name(XmlNode node) {string name=node.Attributes?["name"]?.Value??"";int index=name.IndexOf(':');return index<0?name:name.Substring(index+1);}
    }
    public sealed class XpsPagePlan
    {
        public int SourcePage {get;private set;}
        public int Width {get;private set;}
        public int Height {get;private set;}
        public int Rotation {get;private set;}
        public double DpiX {get;private set;}
        public double DpiY {get;private set;}
        public long PhysicalWidthUm {get;private set;}
        public long PhysicalHeightUm {get;private set;}
        public static XpsPagePlan Calculate(int index,double width,double height,TicketFeatures ticket)
        {
            if(ticket==null || index<0 || !Valid(width) || !Valid(height)) throw new ArgumentException("Invalid XPS page dimensions.");
            ticket.ValidateHostFeatures();string option=ticket.Option("PageOrientation","Portrait");int rotation;
            switch(option) {case "Portrait":rotation=0;break;case "Landscape":rotation=1;break;case "ReversePortrait":rotation=2;break;case "ReverseLandscape":rotation=3;break;default:throw new InvalidDataException("Unsupported XPS orientation: "+option);}
            double x=Number(ticket.Property("PageResolution","ResolutionX","600")),y=Number(ticket.Property("PageResolution","ResolutionY","600"));
            if(!Valid(x) || !Valid(y) || x>9600 || y>9600) throw new InvalidDataException("Invalid XPS rasterization DPI.");
            string mw=ticket.Property("PageMediaSize","MediaSizeWidth",null),mh=ticket.Property("PageMediaSize","MediaSizeHeight",null);
            if(mw!=null && mh!=null) {width=Number(mw)*96/25400;height=Number(mh)*96/25400;}
            else if(rotation%2!=0) {double swap=width;width=height;height=swap;}
            double px=width*x/96,py=height*y/96;
            if(!Valid(px) || !Valid(py) || px<1 || py<1 || px>=2147483648.0 || py>=2147483648.0) throw new InvalidDataException("XPS raster dimensions exceed the native coordinate range.");
            return new XpsPagePlan {SourcePage=index,Width=(int)px,Height=(int)py,Rotation=rotation,DpiX=x,DpiY=y,PhysicalWidthUm=checked((long)Math.Round(width*25400/96,MidpointRounding.ToEven)),PhysicalHeightUm=checked((long)Math.Round(height*25400/96,MidpointRounding.ToEven))};
        }
        public bool SameMedia(XpsPagePlan other)=>other!=null && Math.Abs(PhysicalWidthUm-other.PhysicalWidthUm)<=2 && Math.Abs(PhysicalHeightUm-other.PhysicalHeightUm)<=2;
        private static bool Valid(double value)=>value>0 && !double.IsNaN(value) && !double.IsInfinity(value);
        private static double Number(string value)=>double.Parse(value,NumberStyles.Float,CultureInfo.InvariantCulture);
    }
}
