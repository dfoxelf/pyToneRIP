// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;

namespace pyToneRIP.RipCore
{
    public static class PackBits
    {
        public static byte[] Encode(byte[] data)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            using (var output = new MemoryStream())
            {
                int index = 0;
                while (index < data.Length)
                {
                    int literalStart = index;
                    while (index < data.Length)
                    {
                        int run = Run(data, index);
                        if (run >= 3) break;
                        index += run;
                        if (index - literalStart >= 128) break;
                    }
                    for (int pos = literalStart; pos < index;)
                    {
                        int count = Math.Min(128, index - pos);
                        output.WriteByte((byte)(count - 1));
                        output.Write(data, pos, count);
                        pos += count;
                    }
                    if (index == data.Length) break;
                    int length = Run(data, index);
                    output.WriteByte(unchecked((byte)(1 - length)));
                    output.WriteByte(data[index]);
                    index += length;
                }
                return output.ToArray();
            }
        }

        private static int Run(byte[] data, int index)
        {
            int length = 1;
            while (length < 128 && index + length < data.Length && data[index + length] == data[index]) length++;
            return length;
        }

        public static byte[] DecodeRow(byte[] data, int expectedLength, ref int offset)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            if (offset < 0 || offset > data.Length || expectedLength < 0) throw new ArgumentOutOfRangeException();
            var output = new byte[expectedLength];
            int pos = 0;
            while (pos < expectedLength)
            {
                if (offset >= data.Length) throw new InvalidDataException("Truncated PackBits row.");
                int control = data[offset++];
                if (control == 128) continue;
                int count = control <= 127 ? control + 1 : 257 - control;
                if (count > expectedLength - pos) throw new InvalidDataException("PackBits row exceeds its declared width.");
                if (control <= 127)
                {
                    if (count > data.Length - offset) throw new InvalidDataException("Truncated PackBits literal.");
                    Buffer.BlockCopy(data, offset, output, pos, count);
                    offset += count;
                }
                else
                {
                    if (offset >= data.Length) throw new InvalidDataException("Truncated PackBits run.");
                    byte value = data[offset++];
                    for (int i = 0; i < count; i++) output[pos + i] = value;
                }
                pos += count;
            }
            return output;
        }
    }
}
