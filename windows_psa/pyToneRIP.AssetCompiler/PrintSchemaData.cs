// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using pyToneRIP.RipCore;
namespace pyToneRIP.AssetCompiler
{
    public sealed class StandardPageOption
    {
        public string Id {get;set;}
        public int WidthUm {get;set;}
        public int HeightUm {get;set;}
    }
    public sealed class PrintSchemaData
    {
        public const string Keywords="http://schemas.microsoft.com/windows/2003/08/printing/printschemakeywords";
        public const string PrivateNamespace="https://pytone-rip.local/printticket/2026/phase12";
        public Dictionary<string,StandardPageOption> StandardPages {get;set;}
        public Dictionary<string,StandardPageOption> LegacyStandardPages {get;set;}
        private pyToneRIP.PrintSchema.StandardMediaCatalog mediaReference;
        public Dictionary<string,string[]> PaperTerms {get;set;}
        public Dictionary<string,string[]> RollTerms {get;set;}
        public string[] Locales {get;set;}
        public static readonly int[] RasterDpi={300,360,600,720};
        public static PrintSchemaData Load()
        {
            using(var stream=typeof(PrintSchemaData).Assembly.GetManifestResourceStream("pyToneRIP.AssetCompiler.Data.print-schema.json")??throw new FileNotFoundException("Print Schema source data is missing."))
                using(var reader=new StreamReader(stream,Encoding.UTF8))
                {
                    string json=reader.ReadToEnd();
                    var result=new JavaScriptSerializer().Deserialize<PrintSchemaData>(json);
                    result.mediaReference=pyToneRIP.PrintSchema.StandardMediaCatalog.Parse(json);
                    return result;
                }
        }
        public StandardPageOption Standard(PrintablePage page)
        {
            double[] size=PhysicalMm(page);
            if(!string.IsNullOrEmpty(page.WindowsMediaSizeName) && !page.WindowsMediaSizeName.StartsWith("Page_",StringComparison.Ordinal)) return new StandardPageOption {Id=page.WindowsMediaSizeName,WidthUm=Round(size[0]*1000),HeightUm=Round(size[1]*1000)};
            // Existing queues keep their established option identities and dimensions.
            if(IsoB5(page,size)) return null;
            StandardPageOption value;return LegacyStandardPages.TryGetValue(page.Id,out value)?value:null;
        }
        /// <summary>Full Microsoft reference lookup, separate from legacy queue identity.</summary>
        public StandardPageOption FindStandard(PrintablePage page)
        {
            double[] size=PhysicalMm(page);
            string id=page.WindowsMediaSizeName;
            if(string.IsNullOrEmpty(id) || id.StartsWith("Page_",StringComparison.Ordinal)) id=page.Id;
            var entry=mediaReference.Resolve(id,Round(size[0]*1000),Round(size[1]*1000));
            return entry==null?null:new StandardPageOption {Id=entry.Id,WidthUm=entry.WidthUm,HeightUm=entry.HeightUm};
        }
        public double[] WindowsMm(PrintablePage page)
        {
            var standard=Standard(page);if(standard!=null) return new[] {standard.WidthUm/1000.0,standard.HeightUm/1000.0};
            double[] size=PhysicalMm(page);return IsoB5(page,size)?new[] {176.0,250.0}:size;
        }
        public string[] Identity(PrintablePage page,bool legacy=false)
        {
            bool named=!string.IsNullOrEmpty(page.WindowsMediaSizeName);
            if(!legacy && named && page.Borderless) return Identity(page,true);
            if(!legacy && (page.WindowsMediaSizeName??"").StartsWith("Page_",StringComparison.Ordinal)) return new[] {PrivateNamespace,page.WindowsMediaSizeName};
            StandardPageOption standard;
            if(legacy) LegacyStandardPages.TryGetValue(page.Id,out standard);else standard=Standard(page);
            return standard!=null ? new[] {Keywords,standard.Id}:new[] {PrivateNamespace,"Page_"+Sanitize(page.Id)};
        }
        public static double[] PhysicalMm(PrintablePage page)=>page.PhysicalMediaSizeMm??new[] {page.WidthPoints*25.4/72,page.HeightPoints*25.4/72};
        public static string Sanitize(string text)=>Regex.Replace(text,@"[^A-Za-z0-9_.-]","_");
        public static string PaperOption(string kind,string id)=>kind+"_"+Sanitize(id);
        public static string DecodeLabel(string label)
        {
            if(!label.Any(c=>c>=0x80 && c<=0xff)) return label;
            try
            {
                var latin=Encoding.GetEncoding(28591,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
                return new UTF8Encoding(false,true).GetString(latin.GetBytes(label));
            }
            catch(EncoderFallbackException) {return label;}
            catch(DecoderFallbackException) {return label;}
        }
        public static string ReadableLabel(string label,double width,double height,string fallback=null)
        {
            string decoded=DecodeLabel(label);if(!BareId(decoded)) return decoded;
            if(fallback!=null) {string original=DecodeLabel(fallback);if(!BareId(original)) return original;}
            return Dimension(width)+" × "+Dimension(height)+" mm";
        }
        public string LocalizedPageLabel(ManagedPrinterDefinition model,PrintablePage page,string locale)
        {
            string label=Localized(model,locale,"PageSize",page.Id)??Fallback(page.DisplayName,locale);
            double[] size=PhysicalMm(page);return ReadableLabel(label,size[0],size[1],page.DisplayName);
        }
        public static string Localized(ManagedPrinterDefinition model,string locale,string option,string choice)
        {
            if(string.IsNullOrEmpty(locale)) return null;
            string normalized=locale.Replace('-','_').ToLowerInvariant();string language=normalized.Split('_')[0];
            foreach(string candidate in new[] {normalized,language})
            {
                var label=model.LocalizedLabels.FirstOrDefault(l=>string.Equals(l.Locale,candidate,StringComparison.OrdinalIgnoreCase) && l.Option==option && l.Choice==choice);
                if(label!=null) return label.Label;
            }
            return null;
        }
        private string Fallback(string label,string locale)
        {
            string language=(locale??"").Replace('-','_').Split('_')[0].ToLowerInvariant();var roll=Regex.Match(label,@"^(\d+) × (\d+) in \(roll\)$");string[] terms;
            if(roll.Success && RollTerms.TryGetValue(language,out terms)) return roll.Groups[1].Value+" × "+roll.Groups[2].Value+" "+terms[0]+" ("+terms[1]+")";
            if(!PaperTerms.TryGetValue(language,out terms)) return label;
            return Regex.Replace(label,@"\bBorderless\b",m=>terms[0],RegexOptions.IgnoreCase).Replace("Envelope",terms[1]).Replace("Post Card",terms[2]).Replace("wide size",terms[3]);
        }
        private static bool IsoB5(PrintablePage page,double[] size)=>page.Id=="B5" && Math.Abs(size[0]-176)<=1 && Math.Abs(size[1]-250)<=1;
        private static bool BareId(string label)=>Regex.IsMatch(label.Trim().Trim('"'),@"^w\d+h\d+$",RegexOptions.IgnoreCase);
        private static string Dimension(double value)=>Math.Round(value,1,MidpointRounding.ToEven).ToString("0.#",CultureInfo.InvariantCulture);
        internal static int Round(double value)=>checked((int)Math.Round(value,MidpointRounding.ToEven));
    }
}
