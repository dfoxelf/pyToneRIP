// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using pyToneRIP.RipCore;
namespace pyToneRIP.RipWindows
{
    public sealed class QuadSnapshot
    {
        public string Path {get;private set;}
        public QuadProfile Profile {get;private set;}
        public string Sha256 {get;private set;}
        public long SizeBytes {get;private set;}
        public DateTime ModifiedUtc {get;private set;}
        public static QuadSnapshot Read(string path)
        {
            string full=System.IO.Path.GetFullPath(path);
            if(!string.Equals(System.IO.Path.GetExtension(full),".quad",StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("A compiled .quad curve file is required.");
            byte[] bytes;DateTime modified;
            using(var input=new FileStream(full,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                long size=input.Length;modified=File.GetLastWriteTimeUtc(full);
                using(var memory=new MemoryStream()) {input.CopyTo(memory);bytes=memory.ToArray();}
                if(bytes.LongLength!=size || input.Length!=size || File.GetLastWriteTimeUtc(full)!=modified) throw new IOException("QUAD changed while it was being read.");
            }
            int bom=bytes.Length>=3 && bytes[0]==0xef && bytes[1]==0xbb && bytes[2]==0xbf?3:0;
            string text=new UTF8Encoding(false,true).GetString(bytes,bom,bytes.Length-bom).Replace("\r\n","\n").Replace("\r","\n");
            string digest;using(var sha=SHA256.Create()) digest=BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();
            return new QuadSnapshot {Path=full,Profile=QuadProfile.Parse(text),Sha256=digest,SizeBytes=bytes.LongLength,ModifiedUtc=modified};
        }
    }
}
