// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace pyToneRIP.RipCore
{
    /// <summary>A compiled calibration profile. Logical ink names are case sensitive.</summary>
    public sealed class QuadProfile
    {
        private static readonly Regex Header = new Regex(@"^##\s*\S*RIP\s+(.+?)\s*$", RegexOptions.IgnoreCase);
        private static readonly Regex Version = new Regex(@"^#\s*QuadProfile\s+Version\s+(.+?)\s*$", RegexOptions.IgnoreCase);
        private static readonly Regex Marker = new Regex(@"^#\s*([^#\s]+)\s+curve\s*$", RegexOptions.IgnoreCase);
        private static readonly Regex Integer = new Regex(@"^[0-9]+$");
        private readonly Dictionary<string, ushort[]> curves;
        public string SourceText { get; }
        public string ProfileVersion { get; }
        public IReadOnlyList<string> InkNames { get; }

        private QuadProfile(string source, string version, List<string> inks, Dictionary<string, ushort[]> tables)
        {
            SourceText = source;
            ProfileVersion = version;
            InkNames = new ReadOnlyCollection<string>(inks);
            curves = tables;
        }

        public ushort Sample(string ink, int code)
        {
            if (code < 0 || code > 255) throw new ArgumentOutOfRangeException(nameof(code));
            return curves[ink][code];
        }

        public static QuadProfile Parse(string text)
        {
            if (text == null) throw new ArgumentNullException(nameof(text));
            var tables = new Dictionary<string, ushort[]>(StringComparer.Ordinal);
            var inks = new List<string>();
            string[] declared = null;
            string version = null, current = null;
            bool compact = false;
            var samples = new List<ushort>();
            Action finish = () =>
            {
                if (current == null) return;
                if (samples.Count != 256) throw new InvalidDataException("QUAD curve must contain exactly 256 samples: " + current);
                if (tables.ContainsKey(current)) throw new InvalidDataException("Duplicate QUAD curve: " + current);
                tables.Add(current, samples.ToArray());
                inks.Add(current);
                current = null;
                samples.Clear();
            };
            using (var reader = new StringReader(text))
            {
                int lineNumber = 0;
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    if (++lineNumber == 1) line = line.TrimStart('\uFEFF');
                    line = line.Trim();
                    Match marker = Marker.Match(line), header = Header.Match(line), ver = Version.Match(line);
                    if (marker.Success)
                    {
                        finish();
                        current = marker.Groups[1].Value;
                    }
                    else if (header.Success)
                    {
                        if (declared != null) throw new InvalidDataException("Duplicate QUAD header.");
                        string value = header.Groups[1].Value.Trim();
                        compact = value.IndexOf(',') < 0;
                        if (compact)
                        {
                            if (!Regex.IsMatch(value, "^[A-Za-z0-9]+$")) throw new InvalidDataException("Malformed compact QUAD header.");
                            declared = value.Select(c => c.ToString()).ToArray();
                        }
                        else declared = value.Split(',').Select(s => s.Trim()).ToArray();
                        if (declared.Length == 0 || declared.Any(string.IsNullOrEmpty)) throw new InvalidDataException("Empty QUAD ink name.");
                    }
                    else if (ver.Success)
                    {
                        if (version != null) throw new InvalidDataException("Duplicate QUAD version.");
                        version = ver.Groups[1].Value;
                    }
                    else if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal) || line.StartsWith("\"#", StringComparison.Ordinal)) { }
                    else
                    {
                        if (!Integer.IsMatch(line)) throw new InvalidDataException("Malformed QUAD sample at line " + lineNumber);
                        if (current == null)
                        {
                            if (!compact || declared == null || inks.Count >= declared.Length) throw new InvalidDataException("QUAD sample outside a curve.");
                            current = declared[inks.Count];
                        }
                        ushort value;
                        if (!ushort.TryParse(line, NumberStyles.None, CultureInfo.InvariantCulture, out value)) throw new InvalidDataException("QUAD sample exceeds uint16.");
                        samples.Add(value);
                        if (samples.Count > 256) throw new InvalidDataException("Too many QUAD samples.");
                        if (compact && samples.Count == 256) finish();
                    }
                }
            }
            finish();
            if (inks.Count == 0) throw new InvalidDataException("QUAD contains no curves.");
            if (declared != null && !declared.SequenceEqual(inks, StringComparer.Ordinal)) throw new InvalidDataException("QUAD header and curve order disagree.");
            return new QuadProfile(text, version, inks, tables);
        }
    }
}
