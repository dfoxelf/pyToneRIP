// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using pyToneRIP.RipCore;
namespace pyToneRIP.RipWindows
{
    public sealed class ManagedCatalogEntry {public string Id {get;set;} public string Resource {get;set;}}
    public sealed class ManagedCatalogIndex
    {
        public string Schema {get;set;}
        public int Version {get;set;}
        public ManagedCatalogEntry[] Models {get;set;}
        public Dictionary<string,string> Aliases {get;set;}
    }
    public sealed class ManagedPrinterCatalog
    {
        private readonly Func<string,Stream> open;
        private readonly Dictionary<string,ManagedCatalogEntry> entries;
        private readonly Dictionary<string,string> aliases;
        public IReadOnlyList<string> ModelIds {get;}
        public ManagedPrinterCatalog(Func<string,Stream> openResource=null)
        {
            open=openResource??(name=>typeof(ManagedPrinterCatalog).Assembly.GetManifestResourceStream("pyToneRIP.RipWindows.Catalog."+name)??throw new FileNotFoundException("Managed printer catalog resource is missing.",name));
            var index=Read<ManagedCatalogIndex>("catalog.index.json");
            if(index==null || index.Schema!="pytone-rip.managed-catalog" || index.Version!=1 || index.Models==null || index.Models.Length==0) throw new InvalidDataException("Unsupported managed printer catalog.");
            entries=index.Models.ToDictionary(entry=>entry.Id,StringComparer.OrdinalIgnoreCase);
            aliases=new Dictionary<string,string>(index.Aliases??new Dictionary<string,string>(),StringComparer.OrdinalIgnoreCase);
            foreach(var alias in aliases) if(entries.ContainsKey(alias.Key) || !entries.ContainsKey(alias.Value)) throw new InvalidDataException("Invalid printer model alias.");
            foreach(var entry in entries.Values)
                if(string.IsNullOrWhiteSpace(entry.Id) || string.IsNullOrWhiteSpace(entry.Resource) || Path.GetFileName(entry.Resource)!=entry.Resource || !entry.Resource.EndsWith(".json",StringComparison.Ordinal)) throw new InvalidDataException("Invalid printer catalog resource name.");
            ModelIds=Array.AsReadOnly(index.Models.Select(entry=>entry.Id).ToArray());
        }
        public ManagedPrinterDefinition Get(string id)
        {
            if(id==null) throw new ArgumentNullException(nameof(id));string alias;if(aliases.TryGetValue(id,out alias)) id=alias;
            ManagedCatalogEntry entry;if(!entries.TryGetValue(id,out entry)) throw new ArgumentException("Unknown printer model: "+id);
            var model=Read<ManagedPrinterDefinition>(entry.Resource);
            if(model==null || !string.Equals(model.Protocol?.Id,entry.Id,StringComparison.Ordinal)) throw new InvalidDataException("Printer definition does not match its catalog identity.");
            model.Validate();return model;
        }
        private T Read<T>(string name)
        {
            using(var stream=open(name)) using(var reader=new StreamReader(stream,new UTF8Encoding(false,true),true))
            {
                const int limit=4*1024*1024;var json=new StringBuilder();char[] buffer=new char[8192];int count;
                while((count=reader.Read(buffer,0,buffer.Length))>0) {if(json.Length>limit-count) throw new InvalidDataException("Printer definition exceeds the size limit.");json.Append(buffer,0,count);}
                return new JavaScriptSerializer {MaxJsonLength=limit,RecursionLimit=64}.Deserialize<T>(json.ToString());
            }
        }
    }
}
