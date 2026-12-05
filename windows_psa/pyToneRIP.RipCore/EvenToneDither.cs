// Copyright (C) 2002-2003 Mark Tomlinson
// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
// Port of the Gutenprint EvenTone kernel used by VirageRIP, originally
// distributed under GPL-2.0-or-later. The algorithm is by Raph Levien.
using System;
using System.Threading;

namespace pyToneRIP.RipCore
{
    internal sealed class EvenToneDither
    {
        private const int Spread = 32;
        private readonly int width, canvasWidth, bitDepth, left, phaseX, firstY;
        private readonly int stepX, stepY, aspectWeight;
        private readonly ThresholdMatrix matrix;
        private readonly DropChoice[] choices = new DropChoice[65536];
        private readonly int[][] errors;
        private readonly Distance[][] previous;
        private readonly Distance[] horizontal;
        private readonly int[] residual;
        private readonly Distance initialDistance;
        private int emptyRows, row;

        private struct DropChoice { internal int Lower, Upper, Fraction; }
        private struct Distance { internal int Squared, Dx, Dy; }

        internal EvenToneDither(DropModel drops, int channels, int width, int canvasWidth, int left,
            int phaseX, int firstY, int dpiX, int dpiY, ThresholdMatrix matrix)
        {
            if (channels <= 0 || width <= 0 || canvasWidth % 8 != 0 || left < 0 ||
                left > canvasWidth - width || dpiX <= 0 || dpiY <= 0)
                throw new ArgumentException("Invalid EvenTone geometry.");
            this.width = width;
            this.canvasWidth = canvasWidth;
            this.left = left;
            this.phaseX = phaseX;
            this.firstY = firstY;
            this.matrix = matrix;
            bitDepth = drops.BitDepth;

            int aspectX = Math.Max(1, dpiY / dpiX);
            int aspectY = Math.Max(1, dpiX / dpiY);
            stepX = aspectX * aspectX;
            stepY = aspectY * aspectY;
            aspectWeight = (int)(256 * Math.Sqrt(3) / (2 * aspectX * aspectY));
            initialDistance = new Distance { Dx = stepX, Dy = stepY };

            errors = new int[channels][];
            previous = new Distance[channels][];
            horizontal = new Distance[channels];
            residual = new int[channels];
            for (int c = 0; c < channels; c++)
            {
                errors[c] = new int[((width + 7) & ~7) + 2 * Spread];
                previous[c] = new Distance[width];
                horizontal[c] = initialDistance;
                for (int x = 0; x < width; x++) previous[c][x] = initialDistance;
            }

            int upper = 1;
            for (int demand = 0; demand < choices.Length; demand++)
            {
                if (upper < drops.Values.Length - 1 && demand >= drops.Values[upper]) upper++;
                int low = drops.Values[upper - 1], high = drops.Values[upper];
                int fraction = (int)((long)(Math.Min(demand, high) - low) * 65535 / (high - low));
                choices[demand] = new DropChoice { Lower = drops.Codes[upper - 1], Upper = drops.Codes[upper], Fraction = fraction };
            }
        }

        internal byte[][][] ProcessRow(ushort[][] codes, ushort[][] luts, CancellationToken cancellation)
        {
            int channels = errors.Length;
            var packed = new byte[channels][][];
            bool blank = true;
            for (int c = 0; c < channels; c++)
            {
                packed[c] = new byte[bitDepth][];
                for (int b = 0; b < bitDepth; b++) packed[c][b] = new byte[canvasWidth / 8];
                if (blank)
                    for (int x = 0; x < width; x++)
                        if (luts[c][codes[c][x]] != 0) { blank = false; break; }
            }

            int absoluteY = firstY + row++;
            emptyRows = blank ? Math.Min(emptyRows + 1, 5) : 0;
            if (emptyRows >= 4)
            {
                // Preserve the original clear of the unpadded width.
                if (emptyRows == 4)
                    foreach (var channel in errors) Array.Clear(channel, 0, width);
                return packed;
            }

            Array.Clear(residual, 0, channels);
            int direction = (absoluteY & 1) == 1 ? 1 : -1;
            int start = direction == 1 ? 0 : width - 1;
            int end = direction == 1 ? width : -1;
            int matrixY = matrix == null ? 0 : Mod(absoluteY, matrix.Height);
            for (int x = start; x != end; x += direction)
            {
                if ((x & 1023) == 0) cancellation.ThrowIfCancellationRequested();
                int position = left + x, bit = 128 >> (position & 7), index = x + Spread;
                int threshold = 32768, commonError = 0;
                if (matrix != null) threshold += (matrix[Mod(phaseX + x, matrix.Width), matrixY] >> 4) - 2048;

                for (int c = 0; c < channels; c++)
                {
                    var near = horizontal[c];
                    var above = previous[c][x];
                    int nextHorizontal = near.Squared + near.Dx;
                    if (nextHorizontal <= above.Squared)
                    {
                        near.Squared = nextHorizontal;
                        near.Dx += 2 * stepX;
                    }
                    else near = above;

                    var choice = choices[luts[c][codes[c][x]]];
                    int fraction = choice.Fraction;
                    int carry = residual[c] + 2 * fraction + (errors[c][index] + 8) / 16;
                    int adjusted = carry - fraction;
                    if (adjusted >= 65535) adjusted = 65535;
                    else if (adjusted <= 0 || fraction == 0) adjusted = 0;
                    else adjusted = Math.Max(0, Math.Min(65535,
                        adjusted + near.Squared * aspectWeight - (256 * 65535) / fraction));

                    commonError += adjusted;
                    int code = choice.Lower;
                    if (commonError >= threshold)
                    {
                        commonError -= 65535;
                        carry -= 131070;
                        code = choice.Upper;
                        near = initialDistance;
                    }
                    for (int b = 0; b < bitDepth; b++)
                        if ((code & (1 << b)) != 0) packed[c][b][position >> 3] |= (byte)bit;

                    int vertical = above.Squared + above.Dy;
                    if (near.Squared + near.Dy < vertical)
                    {
                        vertical = near.Squared + near.Dy;
                        above.Dx = near.Dx;
                        above.Dy = near.Dy;
                    }
                    above.Dy += 2 * stepY;
                    above.Squared = Math.Min(vertical, 65535);
                    previous[c][x] = above;
                    horizontal[c] = near;

                    errors[c][index] = carry * 3;
                    errors[c][index - direction] += carry * 5;
                    errors[c][index - 2 * direction] += carry;
                    residual[c] = carry - carry * 9 / 16;
                }
            }
            return packed;
        }

        private static int Mod(int value, int modulus)
        {
            int remainder = value % modulus;
            return remainder < 0 ? remainder + modulus : remainder;
        }
    }
}
