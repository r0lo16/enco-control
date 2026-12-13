using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace EncoControl
{
    internal static class SelfTests
    {
        static byte[] Hex(string text) { return text.Split(new[] { ' ', '-' }, StringSplitOptions.RemoveEmptyEntries).Select(s => Convert.ToByte(s, 16)).ToArray(); }
        static void Assert(bool condition, string description) { if (!condition) throw new Exception(description); }
        static void Equal(byte[] actual, string expected) { Assert(actual.SequenceEqual(Hex(expected)), "Unexpected packet: " + BitConverter.ToString(actual)); }
        public static int Run(string resultPath)
        {
            var results = new List<string>();
            Action<string, Action> test = (name, action) => { action(); results.Add("PASS " + name); };
            try
            {
                test("Strict model matching and unsupported-device routing", () =>
                {
                    Assert(Profiles.Match("WH-1000XM4") == Profiles.Sony, "XM4");
                    Assert(Profiles.Match("WH-1000XM5") == Profiles.Unsupported, "Do not route XM5 to v1");
                    Assert(Profiles.Match("WF-1000XM4") == Profiles.Unsupported, "Do not confuse earbuds with headphones");
                    Assert(Profiles.Match("soundcore Space One Pro") == Profiles.Soundcore, "Space One Pro");
                    Assert(Profiles.Match("soundcore Space One") == Profiles.Unsupported, "Do not reuse another model's parameters");
                    Assert(Profiles.Match("AirPods 4 ANC") == Profiles.Apple && Profiles.Apple.Services.Length == 0, "AirPods must not receive RFCOMM commands");
                    Assert(Profiles.Match("My keyboard") == Profiles.Unsupported, "Unknown device");
                });
                test("Sony captured handshake, ACK and escaping vectors", () =>
                {
                    Equal(SonyCodec.Encode(0x0c, 0, 0, 0), "3e 0c 00 00 00 00 02 00 00 0e 3c");
                    Equal(SonyCodec.Encode(1, 1), "3e 01 01 00 00 00 00 02 3c");
                    Equal(SonyCodec.Encode(0x0c, 0, 0x3e, 0x3c, 0x3d), "3e 0c 00 00 00 00 03 3d 2e 3d 2c 3d 2d c6 3c");
                    var raw = Hex("3e 0c 00 00 00 00 03 3d 2e 3d 2c 3d 2d c6 3c");
                    for (int split = 0; split < raw.Length; split++)
                    {
                        var input = new List<byte>(raw.Take(split));
                        Assert(SonyCodec.Extract(input).Count == 0, "Partial Sony frame");
                        input.AddRange(raw.Skip(split)); var frames = SonyCodec.Extract(input);
                        Assert(frames.Count == 1 && frames[0].Payload.SequenceEqual(new byte[] { 0x3e, 0x3c, 0x3d }), "Escaped frame reconstruction");
                    }
                    var corrupt = Hex("3e 01 01 00 00 00 00 03 3c 3e 01 01 00 00 00 00 02 3c");
                    Assert(SonyCodec.Extract(corrupt.ToList()).Count == 1, "Reject bad checksum and recover");
                    Assert(SonyCodec.Extract(Hex("3e 01 00 00 00 00 00 3d 3c").ToList()).Count == 0, "Reject trailing escape");
                });
                test("Sony wind reduction is not transparency; correct mode payloads", () =>
                {
                    var anc = Hex("67 02 01 02 02 01 00 00");
                    Assert(SonyCodec.ReadMode(anc) == NoiseMode.Anc, "ANC response");
                    Assert(SonyCodec.ReadMode(Hex("69 02 01 02 01 01 00 00")) == NoiseMode.WindReduction, "Wind reduction response");
                    Assert(SonyCodec.ReadMode(Hex("69 02 01 02 00 01 00 14")) == NoiseMode.Transparency, "Transparency response");
                    Equal(SonyCodec.SetMode(NoiseMode.Off, anc, 20), "68 02 00 01 00 01 00 00");
                    Equal(SonyCodec.SetMode(NoiseMode.Anc, anc, 20), "68 02 11 01 02 01 00 00");
                    Equal(SonyCodec.SetMode(NoiseMode.Transparency, anc, 20), "68 02 11 01 00 01 00 14");
                    Assert(SonyCodec.ReadMode(Hex("67 17 01 01 00 00 14")) == null, "Reject v2 layout");
                });
                test("Soundcore query fixture, checksum, stream splits and settings preservation", () =>
                {
                    Equal(SoundcoreCodec.Encode(6, 1), "08 ee 00 00 00 06 01 0a 00 07");
                    var fixture = Hex("09 ff 00 00 01 06 01 10 00 02 50 01 01 00 05 79");
                    for (int split = 0; split < fixture.Length; split++)
                    {
                        var input = fixture.Take(split).ToList(); Assert(SoundcoreCodec.Extract(input).Count == 0, "Partial Soundcore frame");
                        input.AddRange(fixture.Skip(split)); var frames = SoundcoreCodec.Extract(input);
                        Assert(frames.Count == 1 && SoundcoreCodec.ReadMode(frames[0].Payload) == NoiseMode.Off, "Mode fixture");
                    }
                    var tail = Hex("02 50 01 01 00 05");
                    Equal(SoundcoreCodec.SetMode(NoiseMode.Anc, tail), "08 ee 00 00 00 06 81 10 00 00 50 01 01 00 05 e4");
                    Assert(tail[0] == 2, "Do not mutate cached input");
                    Assert(SoundcoreCodec.ReadMode(new byte[] { 0, 1, 0, 0 }) == null, "Reject Q30 width");
                    var damaged = (byte[])fixture.Clone(); damaged[15] ^= 1;
                    Assert(SoundcoreCodec.Extract(damaged.Concat(fixture).ToList()).Count == 1, "Checksum and resync");
                });
                test("OPPO legacy packet compatibility and fragmented response", () =>
                {
                    Equal(OppoCodec.SetMode(NoiseMode.Anc, 0), "aa 0a 00 00 04 04 00 03 00 01 01 02");
                    Equal(OppoCodec.Encode(0x0106, 0), "aa 07 00 00 06 01 00 00 00");
                    var response = Hex("aa 0f 00 00 06 81 00 08 00 00 03 01 64 02 64 03 00");
                    var buffer = response.Take(10).ToList(); Assert(OppoCodec.Extract(buffer).Count == 0, "Partial OPPO frame");
                    buffer.AddRange(response.Skip(10)); var frames = OppoCodec.Extract(buffer);
                    Assert(frames.Count == 1 && frames[0].Payload[0] == 0x81, "Battery response");
                });
                test("Sony session initialization, ACK sequencing and mode readback", () =>
                {
                    using (var wire = new SimulatedHeadset(true))
                    using (var session = new HeadsetSession(Profiles.Sony, wire, s => { }))
                    {
                        session.Initialize(CancellationToken.None);
                        Assert(session.Snapshot().Ready && session.Snapshot().Mode == NoiseMode.Anc, "Validated Sony connection");
                        foreach (NoiseMode mode in new[] { NoiseMode.Transparency, NoiseMode.Off, NoiseMode.Anc })
                        {
                            Assert(session.SetMode(mode, 20, CancellationToken.None).StartsWith("Device reports"), "Readback confirmation");
                            Assert(session.Snapshot().Mode == mode, "Reported state");
                        }
                        Assert(!wire.BadSequence && wire.ModeWrites == 3 && wire.HostAcks > 0, "Sequence and device ACK handling");
                        wire.Disconnect();
                        SpinWait.SpinUntil(() => session.Snapshot().Error != null, 1500);
                        Assert(!session.Snapshot().Ready && session.Snapshot().Mode == null, "Clear stale mode on disconnect");
                    }
                });
                test("Soundcore session preserves five unrelated parameters on every write", () =>
                {
                    using (var wire = new SimulatedHeadset(false))
                    using (var session = new HeadsetSession(Profiles.Soundcore, wire, s => { }))
                    {
                        session.Initialize(CancellationToken.None);
                        foreach (NoiseMode mode in new[] { NoiseMode.Anc, NoiseMode.Transparency, NoiseMode.Off })
                            Assert(session.SetMode(mode, 10, CancellationToken.None).StartsWith("Device reports"), "Soundcore readback");
                        Assert(wire.ModeWrites == 3 && wire.Parameters.Skip(1).SequenceEqual(Hex("50 01 01 00 05")), "Other settings changed");
                    }
                });
                test("Cancellation and incompatible replies keep controls disabled", () =>
                {
                    using (var wire = new SimulatedHeadset(false) { WrongWidth = true })
                    using (var session = new HeadsetSession(Profiles.Soundcore, wire, s => { }))
                    using (var cts = new CancellationTokenSource(350))
                    {
                        bool cancelled = false;
                        try { session.Initialize(cts.Token); } catch (OperationCanceledException) { cancelled = true; }
                        Assert(cancelled && !session.Snapshot().Ready && wire.ModeWrites == 0, "Invalid firmware must not enable writes");
                    }
                });
                test("An ignored mode write is not reported as confirmed", () =>
                {
                    using (var wire = new SimulatedHeadset(false) { IgnoreModeWrites = true })
                    using (var session = new HeadsetSession(Profiles.Soundcore, wire, s => { }))
                    {
                        session.Initialize(CancellationToken.None);
                        string result = session.SetMode(NoiseMode.Anc, 10, CancellationToken.None);
                        Assert(result.Contains("Change not confirmed") && session.Snapshot().Mode == NoiseMode.Off, "False positive mode confirmation");
                    }
                });
                test("Windows ABI and Bluetooth address layout", () =>
                {
                    Assert(Marshal.SizeOf(typeof(Discovery.Info)) == 560 && Marshal.SizeOf(typeof(Discovery.Search)) == 40, "Native ABI");
                    var ep = new BluetoothEndpoint(0x112233445566, new Guid(Profiles.Sony.Services[0])).Serialize();
                    Assert(ep.Size == 30 && ep[0] == 32 && ep[2] == 0x66 && ep[7] == 0x11 && ep[26] == 0, "Packed endpoint");
                });
                results.Add("All tests passed. These are protocol and simulated-device tests, not hardware certification.");
                File.WriteAllLines(resultPath, results); return 0;
            }
            catch (Exception ex) { results.Add("FAIL " + ex.ToString()); File.WriteAllLines(resultPath, results); return 1; }
        }

        sealed class SimulatedHeadset : IHeadsetTransport
        {
            readonly bool sony;
            readonly BlockingCollection<byte[]> input = new BlockingCollection<byte[]>();
            volatile bool closed;
            byte expectedSequence, outgoingSequence;
            public bool BadSequence, WrongWidth, IgnoreModeWrites;
            public int ModeWrites, HostAcks;
            public byte[] Parameters = Hex("02 50 01 01 00 05");
            byte[] sonyState = Hex("67 02 01 02 02 01 00 00");
            public SimulatedHeadset(bool sony) { this.sony = sony; }
            void Reply(byte[] data)
            {
                // Deliberately split every response across transport reads.
                input.Add(data.Take(3).ToArray()); input.Add(data.Skip(3).ToArray());
            }
            public void Write(byte[] data)
            {
                if (closed) throw new IOException("Simulated disconnect");
                if (sony)
                {
                    WireFrame f = SonyCodec.Extract(data.ToList()).Single();
                    if (f.Type == 1) { HostAcks++; return; }
                    if (f.Sequence != expectedSequence) BadSequence = true;
                    expectedSequence = (byte)(1 - f.Sequence); Reply(SonyCodec.Encode(1, expectedSequence));
                    byte[] answer = null;
                    if (f.Payload.SequenceEqual(new byte[] { 0, 0 })) answer = Hex("01 00 70 00");
                    else if (f.Payload.SequenceEqual(new byte[] { 0x66, 2 })) answer = (byte[])sonyState.Clone();
                    else if (f.Payload[0] == 0x68)
                    {
                        ModeWrites++; sonyState = (byte[])f.Payload.Clone(); sonyState[0] = 0x67; sonyState[3] = 2;
                        sonyState[2] = (byte)(sonyState[2] == 0 ? 0 : 1);
                    }
                    if (answer != null) { Reply(SonyCodec.Encode(0x0c, outgoingSequence, answer)); outgoingSequence ^= 1; }
                }
                else
                {
                    WireFrame f = SoundcoreCodec.Extract(data.ToList()).Single();
                    if (f.Type == 6 && f.Sequence == 0x81) { ModeWrites++; if (!IgnoreModeWrites) Parameters = (byte[])f.Payload.Clone(); }
                    else if (f.Type == 6 && f.Sequence == 1)
                    {
                        var packet = SoundcoreCodec.Encode(6, 1, WrongWidth ? new byte[4] : Parameters);
                        packet[0] = 9; packet[1] = 0xff; packet[4] = 1;
                        packet[packet.Length - 1] = (byte)(packet.Take(packet.Length - 1).Sum(b => (int)b) & 255);
                        Reply(packet);
                    }
                }
            }
            public byte[] Read(int timeoutMilliseconds)
            {
                if (closed) throw new IOException("Simulated disconnect");
                byte[] result;
                return input.TryTake(out result, timeoutMilliseconds) ? result : null;
            }
            public void Disconnect() { closed = true; }
            public void Dispose() { closed = true; }
        }
    }
}
