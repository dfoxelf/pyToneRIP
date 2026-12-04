// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Text;

namespace pyToneRIP.RipCore
{
    /// <summary>Byte-exact ESC/P2 framing. Unit conversion belongs to the selected printer model.</summary>
    public static class Escp2Commands
    {
        public static byte[] Extended(string command, byte[] payload) => Frame(command, payload, true);
        public static byte[] Remote(string command, byte[] payload) => Frame(command, payload, false);

        private static byte[] Frame(string command, byte[] payload, bool extended)
        {
            byte[] code = Ascii(command);
            if (code.Length != (extended ? 1 : 2)) throw new ArgumentException("Invalid ESC/P2 command length.");
            if (payload == null || payload.Length > ushort.MaxValue) throw new ArgumentException("Invalid ESC/P2 payload.");
            int prefix = extended ? 3 : 2;
            var result = new byte[prefix + 2 + payload.Length];
            if (extended) { result[0] = 27; result[1] = 40; result[2] = code[0]; }
            else { result[0] = code[0]; result[1] = code[1]; }
            Put16(result, prefix, payload.Length);
            Buffer.BlockCopy(payload, 0, result, prefix + 2, payload.Length);
            return result;
        }

        public static byte[] JobStart(string label)
        {
            byte[] text = Ascii(label);
            if (Array.IndexOf(text, (byte)0) >= 0) throw new ArgumentException("Job label contains NUL.");
            var data = new byte[text.Length + 2];
            Buffer.BlockCopy(text, 0, data, 1, text.Length);
            return Remote("JS", data);
        }

        public static byte[] Reset() => new byte[] { 27, 64 };
        public static byte[] EnterRemote() => Extended("R", new byte[] { 0, 82, 69, 77, 79, 84, 69, 49 });
        public static byte[] ExitRemote() => new byte[] { 27, 0, 0, 0 };
        public static byte[] EjlExit(string protocol = "1284.4") => Ascii("\0\0\0\u001b\u0001@EJL " + protocol + "\n@EJL     \n");
        public static byte[] PaperPath(int type, int number) => Remote("PP", new[] { (byte)0, U8(type), U8(number) });
        public static byte[] MediaInfo(int format, int type, int size) => Remote("MI", new[] { (byte)0, U8(format), U8(type), U8(size) });

        public static byte[] Units(int page, int vertical, int horizontal, int scale)
        {
            if (page <= 0 || vertical <= 0 || horizontal <= 0 || scale <= 0 || scale > 65535) throw new ArgumentOutOfRangeException();
            if (scale%page!=0 || scale%vertical!=0 || scale%horizontal!=0) throw new ArgumentException("Unit scale must be divisible by every command resolution.");
            var data = new[] { U8(scale/page), U8(scale/vertical), U8(scale/horizontal), (byte)0, (byte)0 };
            Put16(data, 3, scale);
            return Extended("U", data);
        }

        public static byte[] Resolution(int scale, int vertical, int horizontal)
        {
            if (scale <= 0 || scale > 65535) throw new ArgumentOutOfRangeException(nameof(scale));
            var data = new[] { (byte)0, (byte)0, U8(vertical), U8(horizontal) };
            Put16(data, 0, scale);
            return Extended("D", data);
        }

        public static byte[] PageLength(uint length) => Extended("C", UInt32Pair(length, null));
        public static byte[] Dimensions(uint width, uint height) => Extended("S", UInt32Pair(width, height));
        public static byte[] PageFormat(int top, int bottom) => Extended("c", UInt32Pair(unchecked((uint)top), unchecked((uint)bottom)));
        public static byte[] RelativeVertical(uint value) => Extended("v", UInt32Pair(value, null));
        public static byte[] AbsoluteVertical(uint value) => Extended("V", UInt32Pair(value, null));
        public static byte[] AbsoluteHorizontal(uint value) => Extended("$", UInt32Pair(value, null));
        public static byte[] DotSize(int value) => Extended("e", new[] { (byte)0, U8(value) });
        public static byte[] Microweave(int mode, int? variant = null) => Extended("i", variant.HasValue
            ? new[] { U8(mode), U8(variant.Value), (byte)0 } : new[] { U8(mode) });
        public static byte[] Direction(bool unidirectional) => new[] { (byte)27, (byte)85, (byte)(unidirectional ? 1 : 0) };

        public static byte[] PrintMethod(int method, int payloadLength = 1)
        {
            if (payloadLength == 1) return Extended("m", new[] { U8(method) });
            if (payloadLength != 4 || method < 0 || method > 65535) throw new ArgumentOutOfRangeException();
            var data = new byte[4]; Put16(data, 0, method);
            return Extended("m", data);
        }

        public static byte[] RasterHeader(int selector, int compression, int bitDepth, int bytesPerRow, int rows)
        {
            if (bytesPerRow <= 0 || bytesPerRow > 65535 || rows <= 0 || rows > 65535) throw new ArgumentOutOfRangeException();
            var data = new[] { (byte)27, (byte)105, U8(selector), U8(compression), U8(bitDepth), (byte)0, (byte)0, (byte)0, (byte)0 };
            Put16(data, 5, bytesPerRow); Put16(data, 7, rows);
            return data;
        }

        public static void Write(Stream output, byte[] command)
        {
            if (output == null || !output.CanWrite) throw new ArgumentException("Writable output stream required.");
            output.Write(command, 0, command.Length);
        }

        private static byte[] Ascii(string value)
        {
            if (value == null) throw new ArgumentNullException(nameof(value));
            foreach (char c in value) if (c > 127) throw new ArgumentException("ASCII protocol value required.");
            return Encoding.ASCII.GetBytes(value);
        }
        private static byte U8(int value)
        {
            if (value < 0 || value > 255) throw new ArgumentOutOfRangeException(nameof(value));
            return (byte)value;
        }
        private static void Put16(byte[] data, int offset, int value)
        {
            data[offset] = (byte)value; data[offset + 1] = (byte)(value >> 8);
        }
        private static byte[] UInt32Pair(uint first, uint? second)
        {
            var data = new byte[second.HasValue ? 8 : 4];
            for (int i = 0; i < 4; i++) data[i] = (byte)(first >> (8 * i));
            if (second.HasValue) for (int i = 0; i < 4; i++) data[i + 4] = (byte)(second.Value >> (8 * i));
            return data;
        }
    }
}
