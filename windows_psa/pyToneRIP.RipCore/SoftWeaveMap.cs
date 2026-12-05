// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
// Row/pass mathematics ported from the existing Gutenprint-derived planner.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace pyToneRIP.RipCore
{
    public struct WeaveAssignment
    {
        public int Pass, Nozzle, LogicalStart, PhysicalStart, PhysicalEnd, MissingRows;
    }

    /// <summary>Raw zigzag weave and cooked leading/trailing pass maps. No raster pixels are retained.</summary>
    public sealed class SoftWeaveMap
    {
        private sealed class Mapping {internal int Pass,Stagger;}
        private struct Entry {internal int Raw,Start,Index;}
        private readonly int separation,jets,oversampling,advance,subblocks,passesPerSubblock;
        private readonly int firstRow,lastRow,firstPremapped,firstNormal,firstPostmapped;
        private readonly Dictionary<int,Mapping> pre,post;

        public SoftWeaveMap(int separation,int jets,int oversampling,int firstRow,int lastRow,int pageHeight,
                            CancellationToken cancellation=default(CancellationToken))
        {
            if (separation<=0 || jets<=1 || oversampling<=0 || oversampling>jets || lastRow<firstRow) throw new ArgumentException("Invalid host-weave geometry.");
            this.separation=separation;this.jets=jets;this.oversampling=oversampling;
            this.firstRow=firstRow;this.lastRow=lastRow;
            advance=Math.Max(1,jets/oversampling);subblocks=Gcd(separation,advance);passesPerSubblock=separation/subblocks;
            if (pageHeight<=lastRow) pageHeight=checked(lastRow+1);
            int pass=-1,start;
            do {pass++;start=PassStart(pass);if ((pass&255)==0) cancellation.ThrowIfCancellationRequested();} while (start-separation<firstRow);
            firstPremapped=pass;
            while (start<separation*jets && start-separation<pageHeight && start<=lastRow+separation*jets)
            {pass++;start=PassStart(pass);if ((pass&255)==0) cancellation.ThrowIfCancellationRequested();}
            int normal=pass;
            while (start-separation<pageHeight && start<=lastRow+separation*jets)
            {pass++;start=PassStart(pass);if ((pass&255)==0) cancellation.ThrowIfCancellationRequested();}
            int postmapped=pass;
            while (start<=lastRow+separation*jets)
            {pass++;start=PassStart(pass);if ((pass&255)==0) cancellation.ThrowIfCancellationRequested();}
            int unused=pass;
            if (normal>firstPremapped)
            {
                int distribute=Div(firstRow,separation),spread=(distribute+1)*separation;
                int normalCount=Div(spread+advance-1,advance);
                normal+=normalCount;
                pre=MakeMap(firstPremapped,firstPremapped,normal,firstPremapped,normal-normalCount,-1,distribute);
            }
            if (unused>=postmapped)
            {
                int distribute=Div(pageHeight-lastRow-1,separation),spread=(distribute+1)*separation;
                int normalCount=Div(spread+advance,advance);
                postmapped-=normalCount;
                post=MakeMap(firstPremapped,postmapped,unused,postmapped+normalCount,unused,
                             pageHeight-1-separation*(jets-1),distribute);
            }
            firstNormal=normal;firstPostmapped=postmapped;
        }

        public WeaveAssignment GetRow(int row,int subpass) => GetRow(row,subpass,false);

        internal WeaveAssignment GetRow(int row,int subpass,bool allowLeadingHeadOffset)
        {
            if (subpass<0 || subpass>=oversampling || !allowLeadingHeadOffset && row<firstRow || row>lastRow)
                throw new ArgumentOutOfRangeException();
            int adjusted=checked(row+separation*jets);
            int subblockOffset=Mod(adjusted,subblocks);
            int subpassBlock=(subblockOffset&1)==0 ? subblockOffset/2 : subblocks-(subblockOffset+1)/2;
            int band=Div(adjusted,separation*jets);
            int baseRow=adjusted-subblockOffset-band*separation*jets;
            int passInBand=Div(baseRow,advance),offset=Mod(baseRow,advance);
            int passDiv=Div(passInBand,separation),passMod=Mod(passInBand,separation),offMod=Mod(offset,separation);
            while (offMod!=0 || passDiv!=subpass || passMod/passesPerSubblock!=subpassBlock)
            {
                offset+=advance;passInBand--;
                if (passInBand>=0)
                {
                    passMod--;
                    if (passMod<0) {passMod+=separation;passDiv--;}
                    if (advance<separation) {offMod+=advance;if (offMod>=separation) offMod-=separation;}
                    else if (advance>separation) offMod=Mod(offset,separation);
                }
                else
                {
                    int roundedJets=Mod(advance*oversampling,jets);
                    band--;passInBand+=separation*oversampling;offset+=separation*(jets-roundedJets);
                    passDiv=Div(passInBand,separation);passMod=Mod(passInBand,separation);offMod=Mod(offset,separation);
                }
            }
            int rawPass=band*oversampling*separation+passInBand;
            int nozzle=Mod(Div(offset,separation),jets);
            int start=adjusted-nozzle*separation-separation*jets;
            int stagger=0,pass;
            if (rawPass<firstNormal)
            {
                Mapping mapped;
                if (pre==null || !pre.TryGetValue(rawPass,out mapped)) throw new InvalidOperationException("Leading weave map does not contain row.");
                pass=mapped.Pass;stagger=mapped.Stagger;
            }
            else if (rawPass>=firstPostmapped)
            {
                Mapping mapped;
                if (post==null || !post.TryGetValue(rawPass,out mapped)) throw new InvalidOperationException("Trailing weave map does not contain row.");
                pass=mapped.Pass;stagger=mapped.Stagger;
            }
            else pass=rawPass-firstPremapped;
            start+=stagger*separation;nozzle-=stagger;
            int missing=0,used=jets;
            if (stagger<0) {missing=-stagger;used+=stagger;}
            int extra=firstRow-(start+separation*missing);
            if (extra>0) {extra=Div(extra+separation-1,separation);used-=extra;missing+=extra;}
            extra=start+separation*(missing+used-1)-lastRow;
            if (extra>0) used-=Div(extra+separation-1,separation);
            int physical=start+separation*missing;
            return new WeaveAssignment {Pass=pass,Nozzle=nozzle,LogicalStart=start,PhysicalStart=physical,
                PhysicalEnd=physical+separation*(used-1),MissingRows=missing};
        }

        private int PassStart(int pass)
        {
            int band=Div(pass,separation*oversampling),inBand=Mod(pass,separation*oversampling);
            int block=Mod(pass,separation)*subblocks/separation;
            int subpassOffset=block*2<subblocks ? 2*block : 2*(subblocks-block)-1;
            return separation*jets*band+advance*inBand+subpassOffset;
        }

        private Dictionary<int,Mapping> MakeMap(int firstPass,int first,int after,int staggerFirst,int staggerAfter,int maximalStart,int distribute)
        {
            var entries=new List<Entry>();
            for (int pass=first;pass<after;pass++)
            {
                int start=PassStart(pass);
                start=maximalStart>=0 ? maximalStart-start+separation*jets : start-separation*jets;
                while (start<0) start+=separation;
                entries.Add(new Entry {Raw=pass,Start=start,Index=entries.Count});
            }
            entries=entries.OrderBy(e=>e.Start).ThenBy(e=>e.Index).ToList();
            distribute++;
            if (distribute<=0 && staggerAfter>staggerFirst) throw new ArgumentException("Invalid leading weave distribution.");
            int offset=staggerFirst-first;
            for (int i=0;i<staggerAfter-staggerFirst;i++)
            {
                int target=i+offset;Entry entry=entries[target];
                if (Div(entry.Start,separation)<Mod(i,distribute)) entry.Start=Mod(entry.Start,separation)+separation*Mod(i,distribute);
                entries[target]=entry;
            }
            for (int i=0;i<entries.Count;i++)
            {
                Entry entry=entries[i];if (maximalStart>=0) entry.Start=maximalStart-entry.Start;entry.Index=i;entries[i]=entry;
            }
            entries=entries.OrderBy(e=>e.Start).ThenBy(e=>e.Index).ToList();
            var result=new Dictionary<int,Mapping>();
            for (int i=0;i<entries.Count;i++)
            {
                Entry entry=entries[i];int rawStart=PassStart(entry.Raw)-separation*jets;
                result.Add(entry.Raw,new Mapping {Pass=i+first-firstPass,Stagger=Div(entry.Start-rawStart,separation)});
            }
            return result;
        }
        private static int Gcd(int a,int b) {while (b!=0) {int remainder=a%b;a=b;b=remainder;}return a;}
        private static int Mod(int value,int divisor) {int result=value%divisor;return result<0 ? result+divisor : result;}
        private static int Div(int value,int divisor) {int result=value/divisor;return value%divisor<0 ? result-1 : result;}
    }
}
