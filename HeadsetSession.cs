using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace EncoControl
{
    internal interface IHeadsetTransport : IDisposable
    {
        void Write(byte[] data);
        byte[] Read(int timeoutMilliseconds);
    }
    internal sealed class RfcommTransport : IHeadsetTransport
    {
        readonly Socket socket;
        RfcommTransport(Socket socket) { this.socket = socket; }
        public static RfcommTransport Open(Earbuds device, DeviceProfile profile, CancellationToken token, Action<string> log)
        {
            if (profile.Services.Length == 0) throw new NotSupportedException(profile.Note);
            var errors = new List<string>();
            foreach (string service in profile.Services)
            {
                token.ThrowIfCancellationRequested();
                Socket candidate = new Socket((System.Net.Sockets.AddressFamily)32, SocketType.Stream, (ProtocolType)3);
                try
                {
                    log("Opening control service " + service);
                    var pending = candidate.BeginConnect(new BluetoothEndpoint(device.Address, new Guid(service)), null, null);
                    using (var wait = pending.AsyncWaitHandle)
                    {
                        int result = WaitHandle.WaitAny(new[] { wait, token.WaitHandle }, 8000);
                        token.ThrowIfCancellationRequested();
                        if (result == WaitHandle.WaitTimeout) throw new TimeoutException("The control service did not respond within 8 seconds.");
                        candidate.EndConnect(pending);
                    }
                    candidate.SendTimeout = 2000; candidate.ReceiveTimeout = 1000;
                    return new RfcommTransport(candidate);
                }
                catch (Exception ex)
                {
                    candidate.Dispose();
                    if (ex is OperationCanceledException) throw;
                    errors.Add(ErrorText.Describe(ex)); log(ErrorText.Describe(ex));
                }
            }
            throw new IOException("Could not open this model's Bluetooth service. " + String.Join(" / ", errors));
        }
        public void Write(byte[] data)
        {
            int offset = 0;
            while (offset < data.Length)
            {
                int count = socket.Send(data, offset, data.Length - offset, SocketFlags.None);
                if (count == 0) throw new IOException("The headphones disconnected.");
                offset += count;
            }
        }
        public byte[] Read(int timeoutMilliseconds)
        {
            if (!socket.Poll(timeoutMilliseconds * 1000, SelectMode.SelectRead)) return null;
            byte[] data = new byte[4096]; int size = socket.Receive(data);
            if (size == 0) throw new IOException("The headphones disconnected.");
            return data.Take(size).ToArray();
        }
        public void Dispose() { socket.Dispose(); }
    }

    internal sealed class SessionSnapshot
    {
        public bool Ready;
        public NoiseMode? Mode;
        public string Error;
        public DateTime? ReadAt;
    }
    internal sealed class HeadsetSession : IDisposable
    {
        readonly IHeadsetTransport transport;
        readonly DeviceProfile profile;
        readonly Action<string> log;
        readonly object stateLock = new object(), writeLock = new object(), operationLock = new object();
        readonly Task reader;
        volatile bool disposed;
        bool ready, protocolSeen, batterySeen, ackPending;
        byte sequence, expectedAck, batterySequence;
        string error;
        NoiseMode? mode;
        byte[] lastParameters;
        long revision;
        DateTime? readAt;

        public HeadsetSession(DeviceProfile profile, IHeadsetTransport transport, Action<string> log)
        {
            if (profile.Services.Length == 0) throw new NotSupportedException(profile.Note);
            this.profile = profile; this.transport = transport; this.log = log;
            reader = Task.Factory.StartNew(Receive, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }
        public SessionSnapshot Snapshot()
        {
            lock (stateLock) return new SessionSnapshot { Ready = ready && !disposed && error == null, Mode = mode, ReadAt = readAt, Error = error };
        }
        void Check(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (disposed) throw new ObjectDisposedException("HeadsetSession");
            lock (stateLock) if (error != null) throw new IOException(error);
        }
        void WaitFor(Func<bool> condition, int milliseconds, CancellationToken token, string failure)
        {
            var timer = Stopwatch.StartNew();
            while (timer.ElapsedMilliseconds < milliseconds)
            {
                Check(token);
                lock (stateLock) if (condition()) return;
                if (token.WaitHandle.WaitOne(20)) token.ThrowIfCancellationRequested();
            }
            Check(token);
            lock (stateLock) if (condition()) return;
            throw new TimeoutException(failure);
        }
        void Send(byte[] packet)
        {
            lock (writeLock)
            {
                if (disposed) throw new ObjectDisposedException("HeadsetSession");
                transport.Write(packet);
            }
            log("TX " + BitConverter.ToString(packet));
        }
        void SonyRequest(byte[] payload, CancellationToken token)
        {
            byte seq;
            lock (stateLock) { seq = sequence; expectedAck = (byte)(1 - seq); ackPending = true; }
            Send(SonyCodec.Encode(0x0c, seq, payload));
            WaitFor(() => !ackPending, 3000, token, "Sony did not acknowledge the request. Reconnect before retrying.");
        }
        public void Initialize(CancellationToken token)
        {
            lock (operationLock)
            {
                if (profile == Profiles.Sony)
                {
                    SonyRequest(new byte[] { 0, 0 }, token);
                    WaitFor(() => protocolSeen, 3000, token, "No valid Sony MDR v1 handshake. This adapter only supports WH-1000XM4.");
                }
                else if (profile == Profiles.Soundcore)
                {
                    Send(SoundcoreCodec.Encode(1, 1));
                    if (token.WaitHandle.WaitOne(200)) token.ThrowIfCancellationRequested();
                }
                ReadCurrentCore(token);
                lock (stateLock) ready = true;
            }
        }
        public void ReadCurrent(CancellationToken token)
        {
            lock (operationLock) { Check(token); ReadCurrentCore(token); }
        }
        void ReadCurrentCore(CancellationToken token)
        {
            long before;
            lock (stateLock) before = revision;
            if (profile == Profiles.Sony)
                SonyRequest(new byte[] { 0x66, 2 }, token);
            else if (profile == Profiles.Soundcore)
                Send(SoundcoreCodec.Encode(6, 1));
            else
            {
                byte seq;
                lock (stateLock) { batterySeen = false; batterySequence = sequence++; seq = batterySequence; }
                Send(OppoCodec.Encode(0x0106, seq));
                WaitFor(() => batterySeen, 3000, token, "No valid OPPO battery response. Control commands remain disabled.");
                return;
            }
            WaitFor(() => revision > before, 3000, token, "No valid noise-mode response. The firmware may use a different protocol.");
        }
        public string SetMode(NoiseMode target, int ambientLevel, CancellationToken token)
        {
            lock (operationLock)
            {
                Check(token);
                if (!Snapshot().Ready) throw new InvalidOperationException("Connect and validate the device first.");
                if (profile == Profiles.Oppo)
                {
                    Send(OppoCodec.SetMode(target, sequence++));
                    return "Sent " + Profiles.Display(target) + ". OPPO mode readback is not implemented; verify by listening.";
                }
                // Refresh immediately before a write so model-specific parameters are preserved.
                ReadCurrentCore(token);
                byte[] parameters;
                lock (stateLock) parameters = (byte[])lastParameters.Clone();
                if (profile == Profiles.Sony) SonyRequest(SonyCodec.SetMode(target, parameters, ambientLevel), token);
                else Send(SoundcoreCodec.SetMode(target, parameters));
                if (token.WaitHandle.WaitOne(400)) token.ThrowIfCancellationRequested();
                ReadCurrentCore(token);
                if (Snapshot().Mode != target)
                {
                    if (token.WaitHandle.WaitOne(400)) token.ThrowIfCancellationRequested();
                    ReadCurrentCore(token);
                }
                NoiseMode? reported = Snapshot().Mode;
                return reported == target ? "Device reports " + Profiles.Display(target) + ". Confirm the effect by listening." :
                    "Requested " + Profiles.Display(target) + ", but the device reports " + Profiles.Display(reported) + ". Change not confirmed.";
            }
        }
        void Receive()
        {
            var buffer = new List<byte>();
            try
            {
                while (!disposed)
                {
                    byte[] data = transport.Read(200);
                    if (data == null) continue;
                    if (data.Length == 0) throw new IOException("The control channel closed.");
                    log("RX " + BitConverter.ToString(data)); buffer.AddRange(data);
                    var frames = profile == Profiles.Sony ? SonyCodec.Extract(buffer) :
                        profile == Profiles.Soundcore ? SoundcoreCodec.Extract(buffer) : OppoCodec.Extract(buffer);
                    foreach (var frame in frames) HandleFrame(frame);
                    if (buffer.Count > 16384) throw new IOException("Malformed response stream exceeded the buffer limit.");
                }
            }
            catch (Exception ex)
            {
                if (!disposed)
                {
                    lock (stateLock) { error = ErrorText.Describe(ex); ready = false; mode = null; readAt = null; }
                    log("Connection lost: " + ErrorText.Describe(ex));
                }
            }
        }
        void HandleFrame(WireFrame f)
        {
            if (profile == Profiles.Sony)
            {
                if (f.Type == 1)
                {
                    lock (stateLock)
                        if (f.Payload.Length == 0 && ackPending && f.Sequence == expectedAck)
                        { sequence = f.Sequence; ackPending = false; }
                    return;
                }
                if (f.Type != 0x0c && f.Type != 0x0e) return;
                Send(SonyCodec.Encode(1, (byte)(1 - f.Sequence)));
                lock (stateLock)
                {
                    if (f.Payload.Length == 4 && f.Payload[0] == 1 && f.Payload[1] == 0) protocolSeen = true;
                    UpdateMode(SonyCodec.ReadMode(f.Payload), f.Payload);
                }
            }
            else if (profile == Profiles.Soundcore)
            {
                // Never infer parameter offsets from full-state packets or another Soundcore model.
                if (f.Type == 6 && f.Sequence == 1)
                    lock (stateLock) UpdateMode(SoundcoreCodec.ReadMode(f.Payload), f.Payload);
            }
            else
            {
                lock (stateLock)
                {
                    if (f.Type == 6 && f.Sequence == batterySequence && f.Payload.Length >= 3 && f.Payload[0] == 0x81)
                        batterySeen = true;
                }
            }
        }
        void UpdateMode(NoiseMode? value, byte[] parameters)
        {
            if (!value.HasValue) return;
            mode = value; lastParameters = (byte[])parameters.Clone(); revision++; readAt = DateTime.UtcNow;
        }
        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            transport.Dispose();
            lock (stateLock) { ready = false; mode = null; readAt = null; }
            if (reader != null && Task.CurrentId != reader.Id) reader.Wait(1500);
        }
    }
}
