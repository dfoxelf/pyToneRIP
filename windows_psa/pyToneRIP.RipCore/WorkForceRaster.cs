// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;

namespace pyToneRIP.RipCore
{
    public sealed class WorkForceBank
    {
        public int PrimarySelector { get; set; }
        public int Selector { get; set; }
        public int Offset { get; set; }
        public int RowGroup { get; set; }
        public int Phase { get; set; }
        public int BankCount { get; set; }
    }

    public sealed class WorkForceRaster
    {
        internal const string PhotoFineMode = "pyToneRIP_PhotoFine_2400x1200";

        public byte[] Units { get; set; }
        public byte[] Resolution { get; set; }
        public int Origin { get; set; }
        public int ReferenceTopMarginMils { get; set; }
        public Dictionary<string, int> ChannelOffsets { get; set; }
        public Dictionary<string, int> ChannelNozzleCounts { get; set; }
        public int? BlackOnlyNozzleCount { get; set; }
        public int? BlackOnlyOffset { get; set; }
        public WorkForceBank[] Banks { get; set; }

        private int UnitScale => Units[3] | Units[4] << 8;
        private int HeadScale => Resolution[0] | Resolution[1] << 8;
        internal int PageUnits => UnitScale / Units[0];
        internal int VerticalUnits => UnitScale / Units[1];
        private int HorizontalUnits => UnitScale / Units[2];

        internal void Validate()
        {
            if (Units == null || Units.Length != 5 || Resolution == null || Resolution.Length != 4 ||
                UnitScale == 0 || Units.Take(3).Any(divisor => divisor == 0 || UnitScale % divisor != 0) ||
                HeadScale == 0 || Resolution[2] == 0 || Resolution[3] == 0 ||
                (VerticalUnits * Resolution[2]) % HeadScale != 0)
                throw new InvalidDataException("Invalid WorkForce command or nozzle grid.");

            if (ChannelOffsets == null || ChannelNozzleCounts == null || Banks == null ||
                ChannelOffsets.Keys.Concat(ChannelNozzleCounts.Keys).Any(key =>
                    !byte.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out _)) ||
                ChannelNozzleCounts.Values.Any(count => count < 1 || count > ushort.MaxValue) ||
                BlackOnlyNozzleCount.HasValue && (BlackOnlyNozzleCount < 1 || BlackOnlyNozzleCount > ushort.MaxValue))
                throw new InvalidDataException("Invalid WorkForce channel geometry.");

            if (Banks.Any(bank => bank == null || bank.Selector < 0 || bank.Selector > 255 ||
                !ChannelOffsets.ContainsKey(Key(bank.PrimarySelector)) || bank.RowGroup <= 0 ||
                bank.Phase < 0 || bank.Phase >= bank.BankCount) ||
                Banks.Select(bank => bank.Selector).Distinct().Count() != Banks.Length)
                throw new InvalidDataException("Invalid WorkForce bank address or row partition.");
            foreach (var group in Banks.GroupBy(bank => bank.PrimarySelector))
            {
                var first = group.First();
                if (group.Count() != first.BankCount || group.Select(bank => bank.Phase).Distinct().Count() != group.Count() ||
                    group.Any(bank => bank.BankCount != first.BankCount || bank.RowGroup != first.RowGroup))
                    throw new InvalidDataException("WorkForce banks must partition each channel exactly once.");
            }
        }

        internal Escp2ModeParameters Compile(PrintMode mode)
        {
            return new Escp2ModeParameters {
                Id = mode.Id, PhysicalHorizontalDpi = HorizontalUnits, PhysicalVerticalDpi = mode.PhysicalVerticalDpi,
                PrintedHorizontalDpi = mode.HorizontalDpi, PrintedVerticalDpi = mode.VerticalDpi,
                BaseResolutionDpi = mode.BaseResolutionDpi, VerticalPasses = mode.VerticalPasses, Density = mode.Density,
                InkType = mode.DotSize, BitDepth = mode.BitDepth, DropSizes = (double[])mode.DropSizes.Clone(),
                OrderedMatrixId = mode.OrderedMatrixId, NozzleCount = mode.NozzleCount,
                RawNozzleSeparation = VerticalUnits * Resolution[2] / HeadScale, BaseSeparationDpi = VerticalUnits,
                ResolutionScale = HeadScale, UnitScale = UnitScale, CommandVerticalUnits = VerticalUnits,
                CommandHorizontalUnits = HorizontalUnits, WeaveVerticalDpi = mode.VerticalDpi, WorkForce = this
            };
        }

        internal int PageOrigin(PrintablePage page) => Origin + checked((int)Math.Round(
            ((page.HeightPoints - page.ImageableTop) * 1000 / 72 - ReferenceTopMarginMils) * VerticalUnits / 1000));

        internal int Offset(int selector, bool blackOnly) =>
            blackOnly && selector == 0 && BlackOnlyOffset.HasValue ? BlackOnlyOffset.Value : ChannelOffsets[Key(selector)];

        internal int NozzleCount(int selector, int fallback) =>
            ChannelNozzleCounts.TryGetValue(Key(selector), out int count) ? count : fallback;

        internal bool IsBlackOnly(PhysicalPath[] paths) =>
            BlackOnlyNozzleCount.HasValue && paths.Length == 1 && paths[0].Selectors[0] == 0;

        internal int MaximumNozzles(int defaultCount, PhysicalPath[] paths)
        {
            int jets = IsBlackOnly(paths) ? BlackOnlyNozzleCount.Value : defaultCount;
            return Banks.Length == 0 ? jets : Math.Max(jets,
                paths.Max(path => NozzleCount(path.Selectors[0], jets)));
        }

        internal int Write(Stream output, IEnumerable<PhysicalRow> rows, PhysicalPath[] paths,
            WeaveGeometry geometry, bool blackOnly, CancellationToken cancellation)
        {
            var routes = new List<BankRoute>();
            for (int i = 0; i < paths.Length; i++)
            {
                var path = paths[i];
                int selector = path.Selectors[0];
                int offset = Offset(selector, blackOnly);
                if (Banks.Length == 0)
                    routes.Add(new BankRoute { Input = i, Path = path, Offset = offset });
                else
                {
                    var banks = Banks.Where(bank => bank.PrimarySelector == selector).ToArray();
                    if (banks.Length == 0) throw new InvalidDataException("A WorkForce ink path has no native banks.");
                    foreach (var bank in banks)
                    {
                        routes.Add(new BankRoute {
                            Input = i, Offset = checked(offset + bank.Offset), Bank = bank,
                            Path = new PhysicalPath { Id = path.Id, Selectors = new[] { bank.Selector },
                                AllocationIndex = checked(path.AllocationIndex * 2 + bank.Phase),
                                NozzleCount = ChannelNozzleCounts.Count == 0 ? (int?)null : NozzleCount(selector, geometry.Nozzles) }
                        });
                    }
                }
            }

            int scale = 1;
            if (Banks.Length != 0)
            {
                foreach (int offset in Banks.Select(bank => bank.Offset).Concat(paths.Select(path => Offset(path.Selectors[0], blackOnly))))
                {
                    int denominator = VerticalUnits / Gcd(VerticalUnits, Math.Abs(checked(offset * geometry.PrintedVerticalDpi)));
                    scale = checked(scale / Gcd(scale, denominator) * denominator);
                }
            }

            geometry.WorkForceGeometry = true;
            geometry.Height = checked(geometry.Height * scale);
            geometry.FirstLine = checked(geometry.FirstLine * scale);
            geometry.PageHeightRows = checked(geometry.PageHeightRows * scale);
            geometry.InitialFeedRows = checked(geometry.InitialFeedRows * scale);
            geometry.PrintedVerticalDpi = checked(geometry.PrintedVerticalDpi * scale);
            geometry.NozzlePitchRows = checked(geometry.NozzlePitchRows * scale);
            foreach (var route in routes)
            {
                long numerator = (long)route.Offset * geometry.PrintedVerticalDpi;
                int offsetRows = checked((int)(numerator / VerticalUnits - (numerator % VerticalUnits < 0 ? 1 : 0)));
                var path = route.Path;
                route.Path = new PhysicalPath { Id = path.Id, Selectors = path.Selectors,
                    AllocationIndex = path.AllocationIndex, NozzleCount = path.NozzleCount, HeadOffsetRows = offsetRows };
            }

            return StreamingWeave.Write(output, RouteRows(rows, routes, paths.Length, geometry.Width, geometry.BitDepth, scale),
                routes.Select(route => route.Path).ToArray(), geometry, cancellation);
        }

        private sealed class BankRoute
        {
            internal int Input, Offset;
            internal PhysicalPath Path;
            internal WorkForceBank Bank;
        }

        private static IEnumerable<PhysicalRow> RouteRows(IEnumerable<PhysicalRow> rows, List<BankRoute> routes,
            int pathCount, int width, int bitDepth, int scale)
        {
            var blank = Enumerable.Range(0, bitDepth).Select(_ => new byte[(width + 7) / 8]).ToArray();
            var blankRow = new PhysicalRow(routes.Select(_ => blank).ToArray());
            int y = 0;
            foreach (var row in rows)
            {
                if (row.Planes.Length != pathCount) throw new InvalidDataException("WorkForce raster path count mismatch.");
                var output = new byte[routes.Count][][];
                for (int i = 0; i < routes.Count; i++)
                {
                    var route = routes[i];
                    var bank = route.Bank;
                    output[i] = bank == null || y / bank.RowGroup % bank.BankCount == bank.Phase
                        ? row.Planes[route.Input] : blank;
                }
                yield return new PhysicalRow(output);
                for (int remainder = 1; remainder < scale; remainder++) yield return blankRow;
                y++;
            }
        }

        private static int Gcd(int a, int b)
        {
            while (b != 0) { int remainder = a % b; a = b; b = remainder; }
            return a;
        }

        private static string Key(int selector) => selector.ToString(CultureInfo.InvariantCulture);
    }
}
