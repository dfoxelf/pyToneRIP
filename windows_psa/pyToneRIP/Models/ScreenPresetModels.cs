using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace pyToneRIP.Models
{
    [DataContract]
    public sealed class ScreenPreset
    {
        [DataMember(Order=1)] public string Schema {get;set;}="pytone-rip.screen-preset";
        [DataMember(Order=2)] public int Version {get;set;}=1;
        [DataMember(Order=3)] public string Id {get;set;}=Guid.NewGuid().ToString("N");
        [DataMember(Order=4)] public string Name {get;set;}="Screen";
        [DataMember(Order=5)] public string Model {get;set;}
        [DataMember(Order=6)] public string Mode {get;set;}
        [DataMember(Order=7)] public int DpiX {get;set;}
        [DataMember(Order=8)] public int DpiY {get;set;}
        [DataMember(Order=9)] public double[] Drops {get;set;}
        [DataMember(Order=10)] public string[] Inks {get;set;}
        [DataMember(Order=11)] public string Algorithm {get;set;}
        [DataMember(Order=12)] public double Lpi {get;set;}=150;
        [DataMember(Order=13)] public double Angle {get;set;}=45;
        [DataMember(Order=14)] public ScreeningSelection Design {get;set;}=new ScreeningSelection();
        [DataMember(Order=15, EmitDefaultValue=false)] public ScreenDisplaySelection Display {get;set;}
        [DataMember(Order=16, EmitDefaultValue=false)] public string MicrostructurePng {get;set;}
        [DataMember(Order=17, EmitDefaultValue=false)] public ScreenEditorInput Editor {get;set;}
        public void Validate()
        {
            Guid id;
            if(Schema!="pytone-rip.screen-preset" || Version!=1 || !Guid.TryParseExact(Id,"N",out id)
                || string.IsNullOrWhiteSpace(Name) || Name.Length>120 || string.IsNullOrWhiteSpace(Model) || string.IsNullOrWhiteSpace(Mode)
                || DpiX<=0 || DpiY<=0 || Drops==null || Drops.Length==0 || Drops.Any(v=>double.IsNaN(v)||double.IsInfinity(v)||v<0||v>1)
                || Inks==null || Inks.Length==0 || Inks.Any(string.IsNullOrWhiteSpace) || Inks.Distinct(StringComparer.Ordinal).Count()!=Inks.Length
                || !Algorithms.Contains(Algorithm) || double.IsNaN(Lpi) || double.IsInfinity(Lpi) || Lpi<10 || Lpi>600
                || double.IsNaN(Angle) || double.IsInfinity(Angle) || Angle<0 || Angle>90 || Design==null)
                throw new InvalidDataException("Invalid or unsupported screen preset.");
            if(Display?.InkStrengths!=null && Display.InkStrengths.Any(p=>!Inks.Contains(p.Key)||double.IsNaN(p.Value)||double.IsInfinity(p.Value)||p.Value<0||p.Value>100))
                throw new InvalidDataException("Relative inspection ink strength must be 0–100%.");
        }
        public bool Matches(PyToneRipConfiguration config,int dx,int dy)=>config?.Printer?.Model==Model && config.Printer.Mode==Mode
            && dx==DpiX && dy==DpiY && (config.Channels?.LogicalInks??new List<string>()).SequenceEqual(Inks);
        public static readonly string[] Algorithms={"AM Rosette","Hybrid AM/FM","AM Rosette / CV&C (2020)","Uniform Rosette","Lattice-Based Screen Set","Lattice-Based Screen Set / 2016","Rational Supercell AM","Precision Rosette AM","Adaptive Precision AM","Balanced Rosette AM"};
    }
    [DataContract]
    public sealed class ScreenDisplaySelection
    {
        [DataMember] public bool Monochrome {get;set;}
        [DataMember] public Dictionary<string,double> InkStrengths {get;set;}=new Dictionary<string,double>();
    }
    [DataContract]
    public sealed class ScreenEditorInput
    {
        [DataMember] public string Input {get;set;}="field";
        [DataMember] public double Tone {get;set;}=12.5;
        [DataMember] public Dictionary<string,double> Demands {get;set;}
        [DataMember(EmitDefaultValue=false)] public Dictionary<string,double> PhotoIntensities {get;set;}
        [DataMember] public List<string> VisibleInks {get;set;}
        [DataMember] public double RegionMm {get;set;}=24;
        [DataMember] public double PhotoWidthMm {get;set;}=100;
        [DataMember] public double Zoom {get;set;}=8;
        [DataMember] public string PointView {get;set;}="drops";
        [DataMember] public double CenterX {get;set;}
        [DataMember] public double CenterY {get;set;}
        [DataMember] public bool UseQuad {get;set;}
        [DataMember(EmitDefaultValue=false)] public string QuadPath {get;set;}
        [DataMember(EmitDefaultValue=false)] public string PhotoToken {get;set;}
        [DataMember(EmitDefaultValue=false)] public double? Rotation {get;set;}
        [DataMember(EmitDefaultValue=false)] public Dictionary<string,double> ChannelAngles {get;set;}
        [OnDeserializing] private void Defaults(StreamingContext context)
        {Input="field";Tone=12.5;RegionMm=24;PhotoWidthMm=100;Zoom=8;PointView="drops";}
        public void Validate()
        {
            if(!new[]{"field","gradient","photo"}.Contains(Input)||!new[]{"drops","pixels"}.Contains(PointView)
                ||!Finite(Tone)||Tone<0||Tone>100||!Finite(RegionMm)||RegionMm<=0||!Finite(PhotoWidthMm)||PhotoWidthMm<=0
                ||!Finite(Zoom)||Zoom<.5||Zoom>128||!Finite(CenterX)||!Finite(CenterY)||Math.Abs(CenterX)>2000000000||Math.Abs(CenterY)>2000000000
                ||Demands!=null&&Demands.Any(p=>!Finite(p.Value)||p.Value<0||p.Value>100)
                ||PhotoIntensities!=null&&PhotoIntensities.Any(p=>!Finite(p.Value)||p.Value<0||p.Value>100)
                ||Rotation.HasValue&&(!Finite(Rotation.Value)||Rotation.Value<0||Rotation.Value>360)
                ||ChannelAngles!=null&&ChannelAngles.Any(p=>!Finite(p.Value)||p.Value<0||p.Value>360))
                throw new InvalidDataException("Invalid editor inspection settings.");
        }
        private static bool Finite(double n)=>!double.IsNaN(n)&&!double.IsInfinity(n);
    }
    [DataContract]
    public sealed class ScreenEditorContext
    {
        [DataMember] public string Session {get;set;}
        [DataMember] public string PrinterUri {get;set;}
        [DataMember] public string QueueName {get;set;}
        [DataMember] public string Language {get;set;}
        [DataMember] public string PresetDirectory {get;set;}
        [DataMember] public PyToneRipConfiguration Configuration {get;set;}
    }
    [DataContract]
    public sealed class ScreenEditorResult
    {
        [DataMember] public string Session {get;set;}
        [DataMember] public string PresetId {get;set;}
    }
    public static class ScreenJson
    {
        public static string Write<T>(T value)
        {
            using(var stream=new MemoryStream()) {Serializer<T>().WriteObject(stream,value);return Encoding.UTF8.GetString(stream.ToArray());}
        }
        public static T Read<T>(string json)
        {
            if(json==null || json.Length>2*1024*1024)throw new InvalidDataException("Screen document is too large.");
            using(var stream=new MemoryStream(Encoding.UTF8.GetBytes(json)))return (T)Serializer<T>().ReadObject(stream);
        }
        private static DataContractJsonSerializer Serializer<T>()=>new DataContractJsonSerializer(typeof(T),new DataContractJsonSerializerSettings {UseSimpleDictionaryFormat=true});
    }
}
