// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using pyToneRIP.AssetCompiler;
using pyToneRIP.PrintSchema;
using pyToneRIP.RipCore;
namespace pyToneRIP.RipWindows.Checks
{
    internal static class StandardMediaChecks
    {
        internal static int Run()
        {
            string source;using(var stream=typeof(PrintSchemaData).Assembly.GetManifestResourceStream("pyToneRIP.AssetCompiler.Data.print-schema.json"))
                using(var reader=new StreamReader(stream,Encoding.UTF8)) source=reader.ReadToEnd();
            var reference=StandardMediaCatalog.Parse(source);var data=PrintSchemaData.Load();
            Dictionary<string,int> sdk;
            using(var stream=typeof(StandardMediaChecks).Assembly.GetManifestResourceStream("pyToneRIP.Tests.Assets.windows-media-sdk-26100.json"))
                using(var reader=new StreamReader(stream,Encoding.UTF8)) sdk=new JavaScriptSerializer().Deserialize<Dictionary<string,int>>(reader.ReadToEnd());
            Require(sdk.Count==173 && reference.StandardPages.Count==170,"Microsoft media reference is incomplete.");
            foreach(var entry in reference.StandardPages.Values)
            {
                Require(sdk.TryGetValue(entry.WinRtName,out int value) && value==entry.WinRtValue,"Media enum differs from Windows SDK: "+entry.Id);
                Require(string.Equals(entry.WinRtName,entry.Id,StringComparison.OrdinalIgnoreCase),"Incorrect Print Schema / WinRT name mapping.");
            }
            foreach(string control in new[] {"Default","NotAvailable","PrinterCustom"})
            {
                Require(reference.WinRtNonSizeValues[control]==sdk[control],"Incorrect non-size enum.");
                Require(reference.Resolve(control,210000,297000)==null,"Non-size enum acquired fabricated dimensions.");
            }
            Require(reference.StandardPages.Values.Count(item=>item.VariableLength)==11
                && reference.StandardPages.Values.Count(item=>!item.VariableLength && item.WidthUm>0 && item.HeightUm>0)==159,"Fixed/variable dimensions are wrong.");
            Check(reference,"A0","ISOA0",841000,1189000);
            Check(reference,"A1","ISOA1",594000,841000);
            Check(reference,"ISOA10","ISOA10",26000,37000);
            Check(reference,"A3+","OtherMetricA3Plus",329000,483000);
            Check(reference,"B5","JISB5",182000,257000);
            Require(reference.Resolve("B5",176000,250000)==null && reference.Resolve("ISOB5",176000,250000)==null,"ISO B5 sheet was mislabeled as JIS or an invented public keyword.");
            Check(reference,"ENV_B5","ISOB5Envelope",176000,250000);
            Check(reference,"ISOC65Envelope","ISOC6C5Envelope",114000,229000);
            Check(reference,"ISOA4Rotated","ISOA4Rotated",297000,210000);
            Require(reference.Resolve("A4",220000,297000)==null,"Alias ignored mismatched physical dimensions.");
            var roll=reference.Resolve("Roll24Inch",609600,1234567);
            Require(roll!=null && roll.HeightUm==1234567 && reference.StandardPages["Roll24Inch"].HeightUm==-1,"Roll length was replaced by a fictitious fixed value.");
            var page=new PrintablePage {Id="A0",WidthPoints=841*72/25.4,HeightPoints=1189*72/25.4,PhysicalMediaSizeMm=new[] {841.0,1189.0}};
            Require(data.FindStandard(page)?.Id=="ISOA0","Compiler cannot resolve the complete media reference.");
            Require(data.Identity(page)[0]==PrintSchemaData.PrivateNamespace && data.Identity(page)[1]=="Page_A0","Reference expansion renamed an existing queue option.");
            page.WindowsMediaSizeName="Page_ExistingOption";
            Require(data.Identity(page)[1]=="Page_ExistingOption","Explicit saved option changed.");
            page.Id="A4";page.WindowsMediaSizeName=null;page.PhysicalMediaSizeMm=new[] {210.0,297.0};
            Require(data.Identity(page)[1]=="ISOA4","Legacy standard identity changed.");
            Console.WriteLine("Microsoft media reference PASS: 170 sizes, 113 aliases, 173 SDK names; queue identities preserved.");
            return 8;
        }
        private static void Check(StandardMediaCatalog catalog,string alias,string expected,int width,int height)
        {var actual=catalog.Resolve(alias,width,height);Require(actual!=null && actual.Id==expected && actual.WidthUm==width && actual.HeightUm==height,"Incorrect media lookup: "+alias);}
        private static void Require(bool condition,string message) {if(!condition) throw new Exception(message);}
    }
}
