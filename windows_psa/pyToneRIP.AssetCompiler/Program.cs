// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using pyToneRIP.RipWindows;
namespace pyToneRIP.AssetCompiler
{
    internal static class Program
    {
        private static int Main(string[] args)
        {
            try
            {
                string output=null,version=null;
                for(int i=0;i<args.Length;i++)
                {
                    if(i+1>=args.Length) throw new ArgumentException("An option value is missing.");
                    string option=args[i],value=args[++i];
                    if(option=="--output-dir") output=value;else if(option=="--version") version=value;else throw new ArgumentException("Unknown asset compiler option: "+option);
                }
                if(string.IsNullOrWhiteSpace(output) || string.IsNullOrWhiteSpace(version) || !Regex.IsMatch(version,@"^\d+\.\d+\.\d+\.\d+$")) throw new ArgumentException("Usage: pyToneRIP.AssetCompiler --output-dir <folder> --version <a.b.c.d>");
                Generate(Path.GetFullPath(output),version);return 0;
            }
            catch(Exception error) {Console.Error.WriteLine(error);return 1;}
        }
        internal static void Generate(string output,string version)
        {
            var catalog=new ManagedPrinterCatalog();var models=catalog.ModelIds.Select(catalog.Get).ToArray();var schema=PrintSchemaData.Load();var xml=new PrintDeviceXml(schema);var exporter=new CapabilityExporter(schema);
            var capabilities=exporter.Export(models);var printers=(Dictionary<string,object>[])capabilities["printers"];
            string assets=Path.Combine(output,"Assets");Directory.CreateDirectory(assets);
            Json(Path.Combine(assets,"capabilities.generated.json"),capabilities);
            var common=new Dictionary<string,object>(capabilities,StringComparer.Ordinal);common["printers"]=new object[0];Json(Path.Combine(assets,"capabilities.common.json"),common);
            var index=new Dictionary<string,object>(capabilities,StringComparer.Ordinal);index["printers"]=printers.Select(p=>CapabilityExporter.D("id",p["id"],"display_name",p["display_name"])).ToArray();Json(Path.Combine(assets,"capabilities.index.json"),index);
            string capabilityModels=Path.Combine(assets,"CapabilityModels"),pdcModels=Path.Combine(assets,"PdcModels"),pdrModels=Path.Combine(assets,"PdrModels");
            Directory.CreateDirectory(capabilityModels);Directory.CreateDirectory(pdcModels);Directory.CreateDirectory(pdrModels);
            foreach(var printer in printers) Json(Path.Combine(capabilityModels,"model."+Token((string)printer["id"])+".json"),printer);
            var modules=new List<object>();var pdcIndex=new Dictionary<string,string>(StringComparer.Ordinal);var pdrIndex=new Dictionary<string,object>(StringComparer.Ordinal);var uris=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var model in models)
            {
                string token=Token(model.Id),uri="pytone-rip:"+token.ToLowerInvariant();if(!uris.Add(uri)) throw new InvalidDataException("Windows printer URI collision for "+model.Id);
                string pdcName="model."+token+".pdc.xml",pdcPath=Path.Combine(pdcModels,pdcName);Text(pdcPath,xml.Pdc(new[] {model}));pdcIndex.Add(model.Id,pdcName);
                var localized=new Dictionary<string,string>(StringComparer.Ordinal);
                var resources=new Dictionary<string,string>(StringComparer.Ordinal);
                foreach(string locale in schema.Locales)
                {
                    string name="model."+token+"."+locale+".pdr.xml";Text(Path.Combine(pdrModels,name),xml.Pdr(model,locale));localized.Add(locale,name);resources.Add(locale,"Assets\\PdrModels\\"+name);
                }
                pdrIndex.Add(model.Id,localized);string hash;using(var sha=SHA256.Create()) using(var input=File.OpenRead(pdcPath)) hash=BitConverter.ToString(sha.ComputeHash(input)).Replace("-","");
                modules.Add(CapabilityExporter.D("schema","pytone-rip.windows-printer-model","version",2,"core_contract",2,"model_id",model.Id,"display_name",model.DisplayName,"printer_uri_root",uri,"pdc_file","Assets\\PdcModels\\"+pdcName,"pdr_files",resources,"pdc_sha256",hash));
            }
            Json(Path.Combine(pdcModels,"index.json"),CapabilityExporter.D("schema","pytone-rip.model-pdc-index","version",1,"models",pdcIndex));
            Json(Path.Combine(pdrModels,"index.json"),CapabilityExporter.D("schema","pytone-rip.model-pdr-index","version",1,"models",pdrIndex));
            Json(Path.Combine(output,"catalog.json"),CapabilityExporter.D("schema","pytone-rip.windows-printer-catalog","version",2,"core_contract",2,"package_version",version,
                "core",CapabilityExporter.D("package_identity","pyToneRIP.Manager","app_service","pytone-rip.core.v1","shared_folder","pyToneRIP.Shared"),"modules",modules.ToArray()));
            Console.WriteLine("Managed package assets generated: "+models.Length+" models; "+schema.Locales.Length+" PDR locales; "+output);
        }
        internal static string Token(string id)
        {
            string token=Regex.Replace(id,@"[^A-Za-z0-9]","");if(token.Length==0 || !char.IsLetter(token[0])) token="Model"+token;
            if(token.Length>48) throw new ArgumentException("Model ID is too long for a Windows package token: "+id);return token;
        }
        private static void Json(string path,object value)=>Text(path,new JavaScriptSerializer {MaxJsonLength=64*1024*1024,RecursionLimit=64}.Serialize(value)+"\n");
        private static void Text(string path,string value)=>File.WriteAllText(path,value,new UTF8Encoding(false));
    }
}
