using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace EncoControl
{
    internal enum NoiseMode { Off, Anc, Transparency, WindReduction }
    internal sealed class DeviceProfile
    {
        public readonly string Id, Name, Note;
        public readonly string[] Services;
        public DeviceProfile(string id, string name, string note, params string[] services)
        { Id = id; Name = name; Note = note; Services = services; }
        public override string ToString() { return Name; }
    }
    internal static class Profiles
    {
        public static readonly DeviceProfile Oppo = new DeviceProfile("oppo", "OPPO Enco Air4 Pro", "Experimental. Transport was tested in the previous version; mode changes still need listening verification.",
            "0000079a-d102-11e1-9b23-00025b00a5a5", "00001107-d102-11e1-9b23-00025b00a5a5");
        public static readonly DeviceProfile Sony = new DeviceProfile("sony-xm4", "Sony WH-1000XM4", "Experimental MDR v1 adapter. Requires a valid handshake and noise-mode readback.",
            "96cc203e-5068-46ad-b32d-e316f5e069ba");
        public static readonly DeviceProfile Soundcore = new DeviceProfile("soundcore-a3062", "Soundcore Space One Pro (A3062)", "Experimental adapter. Reads settings before writing and preserves the other five mode parameters.",
            "0cf12d31-fac3-4553-bd80-d6832e7b3062");
        public static readonly DeviceProfile Apple = new DeviceProfile("apple", "AirPods — separate integration required", "ANC control requires an Apple L2CAP bridge/driver on Windows. This build does not include that integration.");
        public static readonly DeviceProfile Unsupported = new DeviceProfile("unsupported", "Unsupported device", "No matching adapter. Bluetooth audio can still work; noise controls are unavailable in this app.");
        public static readonly DeviceProfile[] Writable = { Oppo, Sony, Soundcore };
        static string Normalize(string name) { return Regex.Replace((name ?? "").ToLowerInvariant(), "[^a-z0-9]", ""); }
        public static DeviceProfile Match(string name)
        {
            string n = Normalize(name);
            if (n == "wh1000xm4" || n == "sonywh1000xm4") return Sony;
            if (n == "soundcorespaceonepro" || n == "spaceonepro" || n == "ankersoundcorespaceonepro") return Soundcore;
            if (n == "oppoencoair4pro" || n == "encoair4pro") return Oppo;
            if (n.Contains("airpods")) return Apple;
            return Unsupported;
        }
        public static string Display(NoiseMode? mode)
        {
            if (!mode.HasValue) return "Unknown";
            switch (mode.Value) { case NoiseMode.Anc: return "ANC"; case NoiseMode.Transparency: return "Transparency"; case NoiseMode.WindReduction: return "Wind reduction"; default: return "Off"; }
        }
    }

    internal sealed class WireFrame
    {
        public byte Type, Sequence;
        public byte[] Payload;
        public WireFrame(byte type, byte sequence, byte[] payload) { Type = type; Sequence = sequence; Payload = payload; }
    }
    internal static class SonyCodec
    {
        public static byte[] Encode(byte type, byte sequence, params byte[] payload)
        {
            if (payload.Length > 4096 || sequence > 1) throw new ArgumentOutOfRangeException();
            var raw = new List<byte> { type, sequence, 0, 0, (byte)(payload.Length >> 8), (byte)payload.Length };
            raw.AddRange(payload); raw.Add((byte)(raw.Sum(b => (int)b) & 255));
            var wire = new List<byte> { 0x3e };
            foreach (byte b in raw)
            {
                if (b >= 0x3c && b <= 0x3e) { wire.Add(0x3d); wire.Add((byte)(b & 0xef)); }
                else wire.Add(b);
            }
            wire.Add(0x3c); return wire.ToArray();
        }
        public static List<WireFrame> Extract(List<byte> buffer)
        {
            var result = new List<WireFrame>();
            while (buffer.Count > 0)
            {
                int start = buffer.IndexOf(0x3e);
                if (start < 0) { buffer.Clear(); break; }
                if (start > 0) buffer.RemoveRange(0, start);
                int end = buffer.IndexOf(0x3c, 1);
                int next = buffer.IndexOf(0x3e, 1);
                if (next > 0 && (end < 0 || next < end)) { buffer.RemoveRange(0, next); continue; }
                if (end < 0) { if (buffer.Count > 8220) buffer.Clear(); break; }
                byte[] encoded = buffer.GetRange(1, end - 1).ToArray(); buffer.RemoveRange(0, end + 1);
                var raw = new List<byte>(); bool bad = false;
                for (int i = 0; i < encoded.Length; i++)
                {
                    byte b = encoded[i];
                    if (b == 0x3d)
                    {
                        if (++i >= encoded.Length || encoded[i] < 0x2c || encoded[i] > 0x2e) { bad = true; break; }
                        b = (byte)(encoded[i] | 0x10);
                    }
                    raw.Add(b);
                }
                if (bad || raw.Count < 7 || raw[1] > 1) continue;
                uint size = ((uint)raw[2] << 24) | ((uint)raw[3] << 16) | ((uint)raw[4] << 8) | raw[5];
                if (size > 4096 || raw.Count != size + 7) continue;
                if ((raw.Take(raw.Count - 1).Sum(b => (int)b) & 255) != raw[raw.Count - 1]) continue;
                result.Add(new WireFrame(raw[0], raw[1], raw.Skip(6).Take((int)size).ToArray()));
            }
            return result;
        }
        public static NoiseMode? ReadMode(byte[] p)
        {
            if (p.Length != 8 || (p[0] != 0x67 && p[0] != 0x69) || p[1] != 2 || p[3] != 2 || p[5] != 1 || p[6] > 1 || p[7] > 20) return null;
            if (p[2] == 0) return NoiseMode.Off;
            if (p[2] != 1 && p[2] != 0x11) return null;
            if (p[4] == 2) return NoiseMode.Anc;
            if (p[4] == 1) return NoiseMode.WindReduction;
            if (p[4] == 0) return NoiseMode.Transparency;
            return null;
        }
        public static byte[] SetMode(NoiseMode mode, byte[] previous, int ambientLevel)
        {
            if (!ReadMode(previous).HasValue) throw new InvalidOperationException("A valid Sony mode readback is required before writing.");
            if (ambientLevel < 1 || ambientLevel > 20) throw new ArgumentOutOfRangeException("ambientLevel");
            if (mode == NoiseMode.WindReduction) throw new NotSupportedException();
            return new byte[] { 0x68, 2, (byte)(mode == NoiseMode.Off ? 0 : 0x11), 1,
                (byte)(mode == NoiseMode.Anc ? 2 : 0), previous[5], previous[6], (byte)(mode == NoiseMode.Transparency ? ambientLevel : 0) };
        }
    }

    internal static class SoundcoreCodec
    {
        public static byte[] Encode(byte command, byte subcommand, params byte[] body)
        {
            if (body.Length > 4086) throw new ArgumentOutOfRangeException("body");
            int size = 10 + body.Length;
            byte[] packet = new byte[size];
            packet[0] = 8; packet[1] = 0xee; packet[5] = command; packet[6] = subcommand;
            packet[7] = (byte)size; packet[8] = (byte)(size >> 8);
            Buffer.BlockCopy(body, 0, packet, 9, body.Length);
            packet[size - 1] = (byte)(packet.Sum(b => (int)b) & 255);
            return packet;
        }
        public static List<WireFrame> Extract(List<byte> buffer)
        {
            var frames = new List<WireFrame>();
            while (buffer.Count >= 10)
            {
                bool inbound = buffer[0] == 9 && buffer[1] == 0xff && buffer[4] == 1;
                bool alternate = buffer[0] == 8 && buffer[1] == 0xee && buffer[4] == 0;
                if ((!inbound && !alternate) || buffer[2] != 0 || buffer[3] != 0) { buffer.RemoveAt(0); continue; }
                int size = buffer[7] | (buffer[8] << 8);
                if (size < 10 || size > 4096) { buffer.RemoveAt(0); continue; }
                if (buffer.Count < size) break;
                if ((buffer.Take(size - 1).Sum(b => (int)b) & 255) != buffer[size - 1]) { buffer.RemoveAt(0); continue; }
                frames.Add(new WireFrame(buffer[5], buffer[6], buffer.Skip(9).Take(size - 10).ToArray()));
                buffer.RemoveRange(0, size);
            }
            if (buffer.Count > 8192) buffer.Clear();
            return frames;
        }
        public static NoiseMode? ReadMode(byte[] body)
        {
            if (body.Length != 6) return null;
            switch (body[0]) { case 0: return NoiseMode.Anc; case 1: return NoiseMode.Transparency; case 2: return NoiseMode.Off; default: return null; }
        }
        public static byte[] SetMode(NoiseMode mode, byte[] previous)
        {
            if (!ReadMode(previous).HasValue) throw new InvalidOperationException("A six-byte Space One Pro mode response is required before writing.");
            byte[] body = (byte[])previous.Clone();
            switch (mode) { case NoiseMode.Anc: body[0] = 0; break; case NoiseMode.Transparency: body[0] = 1; break; case NoiseMode.Off: body[0] = 2; break; default: throw new NotSupportedException(); }
            return Encode(6, 0x81, body);
        }
    }

    internal static class OppoCodec
    {
        public static byte[] Encode(ushort command, byte sequence, params byte[] body)
        {
            // Restrict short-form packets to the range used by the implemented commands.
            if (body.Length > 120) throw new ArgumentOutOfRangeException("body");
            byte[] packet = new byte[9 + body.Length];
            packet[0] = 0xaa; packet[1] = (byte)(7 + body.Length); packet[4] = (byte)command;
            packet[5] = (byte)(command >> 8); packet[6] = sequence; packet[7] = (byte)body.Length;
            Buffer.BlockCopy(body, 0, packet, 9, body.Length); return packet;
        }
        public static byte[] SetMode(NoiseMode mode, byte sequence)
        {
            byte value;
            switch (mode) { case NoiseMode.Anc: value = 2; break; case NoiseMode.Transparency: value = 4; break; case NoiseMode.Off: value = 1; break; default: throw new NotSupportedException(); }
            return Encode(0x0404, sequence, 1, 1, value);
        }
        public static List<WireFrame> Extract(List<byte> buffer)
        {
            var frames = new List<WireFrame>();
            while (buffer.Count >= 9)
            {
                if (buffer[0] != 0xaa || buffer[1] >= 128 || buffer[2] != 0 || buffer[3] != 0) { buffer.RemoveAt(0); continue; }
                int size = buffer[1] + 2, payload = buffer[7] | (buffer[8] << 8);
                if (size < 9 || payload != size - 9) { buffer.RemoveAt(0); continue; }
                if (buffer.Count < size) break;
                byte[] body = buffer.Skip(9).Take(payload).ToArray();
                // Include the command low/high bytes in the decoded payload for correlation.
                frames.Add(new WireFrame(buffer[4], buffer[6], new[] { buffer[5] }.Concat(body).ToArray()));
                buffer.RemoveRange(0, size);
            }
            return frames;
        }
    }
}
