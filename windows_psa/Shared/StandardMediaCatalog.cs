// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Web.Script.Serialization;

namespace pyToneRIP.PrintSchema
{
    internal sealed class StandardMediaRecord
    {
        public StandardMediaRecord() {}
        public string Id {get;set;}
        public int WidthUm {get;set;}
        public int HeightUm {get;set;}
        public bool VariableLength {get;set;}
        public string WinRtName {get;set;}
        public int WinRtValue {get;set;}
    }
    // One source resource is linked into the compiler and queue helper.
    // This is a pure name/dimension lookup; it never enumerates or changes queues.
    internal sealed class StandardMediaCatalog
    {
        public StandardMediaCatalog() {}
        public Dictionary<string,StandardMediaRecord> StandardPages {get;set;}
        public Dictionary<string,string[]> StandardAliases {get;set;}
        public Dictionary<string,StandardMediaRecord> LegacyStandardPages {get;set;}
        public Dictionary<string,int> WinRtNonSizeValues {get;set;}
        public static StandardMediaCatalog Parse(string json)
        {
            var result=new JavaScriptSerializer {MaxJsonLength=1024*1024}.Deserialize<StandardMediaCatalog>(json);
            if(result?.StandardPages==null || result.StandardAliases==null || result.LegacyStandardPages==null)
                throw new ArgumentException("Windows media reference is incomplete.");
            var values=new HashSet<int>();
            foreach(var pair in result.StandardPages)
            {
                var entry=pair.Value;
                if(entry==null || pair.Key!=entry.Id || string.IsNullOrWhiteSpace(entry.WinRtName) || entry.WidthUm<=0
                    || entry.VariableLength!=(entry.HeightUm==-1) || !entry.VariableLength && entry.HeightUm<=0
                    || entry.WinRtValue<3 || !values.Add(entry.WinRtValue))
                    throw new ArgumentException("Invalid Windows standard media entry: "+pair.Key);
            }
            foreach(var pair in result.StandardAliases)
                if(pair.Value==null || pair.Value.Length==0 || pair.Value.Any(id=>!result.StandardPages.ContainsKey(id)))
                    throw new ArgumentException("Invalid Windows media alias: "+pair.Key);
            result.StandardPages=new Dictionary<string,StandardMediaRecord>(result.StandardPages,StringComparer.OrdinalIgnoreCase);
            result.StandardAliases=new Dictionary<string,string[]>(result.StandardAliases,StringComparer.OrdinalIgnoreCase);
            return result;
        }
        public StandardMediaRecord Resolve(string id,int widthUm,int heightUm)
        {
            if(string.IsNullOrEmpty(id) || widthUm<=0 || heightUm<=0) return null;
            StandardMediaRecord direct;
            if(StandardPages.TryGetValue(id,out direct)) return Match(direct,widthUm,heightUm);
            string[] candidates;
            if(!StandardAliases.TryGetValue(id,out candidates)) return null;
            foreach(string candidate in candidates)
            {
                var match=Match(StandardPages[candidate],widthUm,heightUm);
                if(match!=null) return match;
            }
            return null;
        }
        public StandardMediaRecord Legacy(string id)
        {
            StandardMediaRecord entry;
            return id!=null && LegacyStandardPages.TryGetValue(id,out entry)?entry:null;
        }
        private static StandardMediaRecord Match(StandardMediaRecord entry,int width,int height)
        {
            // PPD dimensions are often rounded to integer PostScript points.
            const int pointToleranceUm=354;
            if(Math.Abs((long)entry.WidthUm-width)>pointToleranceUm || !entry.VariableLength && Math.Abs((long)entry.HeightUm-height)>pointToleranceUm)
                return null;
            return new StandardMediaRecord {Id=entry.Id,WidthUm=entry.WidthUm,HeightUm=entry.VariableLength?height:entry.HeightUm,
                VariableLength=entry.VariableLength,WinRtName=entry.WinRtName,WinRtValue=entry.WinRtValue};
        }
    }
}
