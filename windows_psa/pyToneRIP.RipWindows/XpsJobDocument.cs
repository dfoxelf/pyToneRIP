// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using pyToneRIP.RipCore;
namespace pyToneRIP.RipWindows
{
    public sealed class XpsJobDocument : IDisposable
    {
        private readonly XpsNativeDocument document;
        public IReadOnlyList<XpsPagePlan> Pages {get;}
        public XpsJobDocument(string path,byte[] printTicket,CancellationToken cancel)
        {
            var requested=TicketFeatures.Parse(printTicket);document=new XpsNativeDocument(path);
            try
            {
                var plans=new List<XpsPagePlan>();TicketFeatures sequenceDefaults=null;
                for(int i=0;i<document.PageCount;i++)
                {
                    cancel.ThrowIfCancellationRequested();var info=document.DescribePage(i);
                    var effective=TicketFeatures.Parse(info.SequenceTicket);
                    if(sequenceDefaults==null) sequenceDefaults=effective.Clone();
                    effective.Merge(requested);effective.Merge(TicketFeatures.Parse(info.DocumentTicket));effective.Merge(TicketFeatures.Parse(info.PageTicket));
                    plans.Add(XpsPagePlan.Calculate(i,info.Width,info.Height,effective));
                }
                sequenceDefaults.Merge(requested);string order=sequenceDefaults.Option("JobPageOrder","Standard");
                if(order=="Reverse") plans.Reverse();else if(order!="Standard") throw new NotSupportedException("Unsupported document page order: "+order);
                foreach(var plan in plans) if(!plan.SameMedia(plans[0])) throw new NotSupportedException("Mixed page media sizes require separate virtual print jobs.");
                string width=requested.Property("PageMediaSize","MediaSizeWidth",null),height=requested.Property("PageMediaSize","MediaSizeHeight",null);
                if(width!=null && height!=null)
                {
                    double w=Math.Round(double.Parse(width,NumberStyles.Float,CultureInfo.InvariantCulture),MidpointRounding.ToEven),h=Math.Round(double.Parse(height,NumberStyles.Float,CultureInfo.InvariantCulture),MidpointRounding.ToEven);
                    foreach(var plan in plans) if(Math.Abs(plan.PhysicalWidthUm-w)>2 || Math.Abs(plan.PhysicalHeightUm-h)>2) throw new InvalidDataException("Page media override differs from the virtual printer's selected sheet.");
                }
                Pages=plans.AsReadOnly();
            }
            catch {document.Dispose();throw;}
        }
        public IGrayRows OpenPage(int index,int cacheBytes=16*1024*1024)
        {
            document.EnsureOpen();
            if(index<0 || index>=Pages.Count) throw new ArgumentOutOfRangeException(nameof(index));
            var plan=Pages[index];
            return new XpsGrayRows(document,plan.SourcePage,plan.Width,plan.Height,plan.Rotation,(float)plan.DpiX,(float)plan.DpiY,cacheBytes);
        }
        public void Dispose()=>document.Dispose();
    }
}
