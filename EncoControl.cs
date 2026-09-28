using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace EncoControl
{
    internal static class ErrorText
    {
        public static string Describe(Exception error)
        {
            var socketError = error as SocketException;
            if (socketError != null)
                return "Bluetooth socket error: " + socketError.SocketErrorCode + " (" + socketError.NativeErrorCode + ").";
            var windowsError = error as Win32Exception;
            if (windowsError != null)
                return "Windows Bluetooth error (" + windowsError.NativeErrorCode + ").";
            return error.Message;
        }
    }
    internal sealed class Earbuds
    {
        public string Name;
        public ulong Address;
        public bool Connected;
        public override string ToString() { return Name + (Connected ? " • connected to Windows" : " • paired"); }
    }

    internal static class Discovery
    {
        [StructLayout(LayoutKind.Sequential)]
        internal struct Search
        {
            public uint Size;
            public int Authenticated, Remembered, Unknown, Connected, Inquiry;
            public byte Timeout;
            public IntPtr Radio;
        }
        [StructLayout(LayoutKind.Sequential)]
        internal struct SystemTime
        {
            public ushort Year, Month, Weekday, Day, Hour, Minute, Second, Milliseconds;
        }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        internal struct Info
        {
            public uint Size;
            public ulong Address;
            public uint DeviceClass;
            public int Connected, Remembered, Authenticated;
            public SystemTime LastSeen, LastUsed;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 248)] public string Name;
        }
        [DllImport("bthprops.cpl", SetLastError = true)]
        static extern IntPtr BluetoothFindFirstDevice(ref Search search, ref Info info);
        [DllImport("bthprops.cpl", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool BluetoothFindNextDevice(IntPtr handle, ref Info info);
        [DllImport("bthprops.cpl")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool BluetoothFindDeviceClose(IntPtr handle);

        public static List<Earbuds> Scan()
        {
            var result = new List<Earbuds>();
            var search = new Search { Size = (uint)Marshal.SizeOf(typeof(Search)), Authenticated = 1, Remembered = 1 };
            var info = new Info { Size = (uint)Marshal.SizeOf(typeof(Info)) };
            IntPtr handle = BluetoothFindFirstDevice(ref search, ref info);
            if (handle == IntPtr.Zero)
            {
                int error = Marshal.GetLastWin32Error();
                if (error != 259 && error != 0) throw new Win32Exception(error, "Windows Bluetooth error (" + error + ").");
                return result;
            }
            try
            {
                do
                {
                    string name = info.Name ?? "";
                    if (name.IndexOf("enco", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        name.IndexOf("oppo", StringComparison.OrdinalIgnoreCase) >= 0)
                        result.Add(new Earbuds { Name = name, Address = info.Address, Connected = info.Connected != 0 });
                    info.Size = (uint)Marshal.SizeOf(typeof(Info));
                } while (BluetoothFindNextDevice(handle, ref info));
                int error = Marshal.GetLastWin32Error();
                if (error != 259 && error != 0) throw new Win32Exception(error, "Windows Bluetooth error (" + error + ").");
            }
            finally { BluetoothFindDeviceClose(handle); }
            return result.OrderByDescending(d => d.Connected).ToList();
        }
    }

    internal sealed class BluetoothEndpoint : EndPoint
    {
        readonly ulong address;
        readonly Guid service;
        public BluetoothEndpoint(ulong address, Guid service) { this.address = address; this.service = service; }
        public override AddressFamily AddressFamily { get { return (AddressFamily)32; } }
        public override SocketAddress Serialize()
        {
            // SOCKADDR_BTH is packed to one byte; the channel is resolved by Windows from the service UUID.
            var value = new SocketAddress(AddressFamily, 30);
            byte[] addressBytes = BitConverter.GetBytes(address);
            byte[] guidBytes = service.ToByteArray();
            for (int i = 0; i < 8; i++) value[2 + i] = addressBytes[i];
            for (int i = 0; i < 16; i++) value[10 + i] = guidBytes[i];
            return value;
        }
        public override EndPoint Create(SocketAddress value) { return this; }
    }

    internal static class Protocol
    {
        public static byte[] Packet(ushort command, byte sequence, params byte[] payload)
        {
            if (payload.Length > 248) throw new ArgumentOutOfRangeException("payload");
            var packet = new byte[9 + payload.Length];
            packet[0] = 0xAA;
            packet[1] = (byte)(packet.Length - 2);
            packet[4] = (byte)command;
            packet[5] = (byte)(command >> 8);
            packet[6] = sequence;
            packet[7] = (byte)payload.Length;
            Buffer.BlockCopy(payload, 0, packet, 9, payload.Length);
            return packet;
        }
        public static byte[] Mode(byte mode, byte sequence)
        {
            if (mode != 1 && mode != 2 && mode != 4) throw new ArgumentOutOfRangeException("mode");
            return Packet(0x0404, sequence, 1, 1, mode);
        }
        public static List<byte[]> Extract(List<byte> buffer)
        {
            var frames = new List<byte[]>();
            while (buffer.Count >= 9)
            {
                if (buffer[0] != 0xAA) { buffer.RemoveAt(0); continue; }
                int length = buffer[1] + (buffer[2] << 8) + 2;
                int payload = buffer[7] + (buffer[8] << 8);
                if (length < 9 || length > 4096 || payload != length - 9)
                { buffer.RemoveAt(0); continue; }
                if (buffer.Count < length) break;
                frames.Add(buffer.GetRange(0, length).ToArray());
                buffer.RemoveRange(0, length);
            }
            return frames;
        }
    }

    internal sealed class Controller : IDisposable
    {
        Socket socket;
        byte sequence;
        readonly List<byte> incoming = new List<byte>();
        public Action<string> Log = delegate { };
        public bool Connected { get { return socket != null && socket.Connected; } }
        public void Connect(Earbuds device)
        {
            Dispose();
            var errors = new List<string>();
            foreach (string id in new[] { "0000079a-d102-11e1-9b23-00025b00a5a5", "00001107-d102-11e1-9b23-00025b00a5a5" })
            {
                Socket candidate = null;
                try
                {
                    Log("Connecting to service: " + id);
                    candidate = new Socket((AddressFamily)32, SocketType.Stream, (ProtocolType)3);
                    IAsyncResult pending = candidate.BeginConnect(new BluetoothEndpoint(device.Address, new Guid(id)), null, null);
                    using (var wait = pending.AsyncWaitHandle)
                    {
                        if (!wait.WaitOne(8000)) throw new TimeoutException("The earbuds did not respond within 8 seconds.");
                        candidate.EndConnect(pending);
                    }
                    candidate.SendTimeout = 3000;
                    candidate.ReceiveTimeout = 3000;
                    socket = candidate;
                    incoming.Clear();
                    Log("Connected to the control channel.");
                    return;
                }
                catch (Exception ex)
                {
                    if (candidate != null) candidate.Dispose();
                    errors.Add(ErrorText.Describe(ex));
                    Log("Connection attempt failed: " + ErrorText.Describe(ex));
                }
            }
            throw new IOException("Could not open the Bluetooth control channel. " + String.Join(" / ", errors));
        }
        public int ChangeMode(byte mode)
        {
            return Exchange(Protocol.Mode(mode, sequence++));
        }
        public int QueryBattery()
        {
            return Exchange(Protocol.Packet(0x0106, sequence++));
        }
        int Exchange(byte[] data)
        {
            if (!Connected) throw new IOException("Connect your earbuds first.");
            int offset = 0;
            while (offset < data.Length)
            {
                int sent = socket.Send(data, offset, data.Length - offset, SocketFlags.None);
                if (sent == 0) throw new IOException("The connection was closed.");
                offset += sent;
            }
            Log("TX " + BitConverter.ToString(data));
            // A received frame is diagnostic evidence, not proof that the requested mode is active.
            var until = DateTime.UtcNow.AddSeconds(2);
            int frames = 0;
            var chunk = new byte[2048];
            while (DateTime.UtcNow < until)
            {
                if (!socket.Poll(150000, SelectMode.SelectRead)) continue;
                int count = socket.Receive(chunk);
                if (count == 0) throw new IOException("The earbuds closed the connection.");
                incoming.AddRange(chunk.Take(count));
                foreach (byte[] frame in Protocol.Extract(incoming))
                {
                    Log("RX " + BitConverter.ToString(frame));
                    frames++;
                }
            }
            return frames;
        }
        public void Dispose()
        {
            Socket old = socket;
            socket = null;
            if (old != null) old.Dispose();
            incoming.Clear();
        }
    }

    internal sealed class MainWindow : Form
    {
        readonly Controller controller = new Controller();
        readonly ComboBox devices = new ComboBox();
        readonly Button scan = new Button(), connect = new Button();
        readonly List<Button> modes = new List<Button>();
        readonly Label status = new Label();
        readonly TextBox log = new TextBox();
        bool busy;
        bool closing;
        readonly Color ink = Color.FromArgb(230, 237, 243);
        readonly Color panel = Color.FromArgb(30, 42, 52);
        public MainWindow(bool preview = false)
        {
            Text = "Enco Control • Preview";
            ClientSize = new Size(660, 550);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.Dpi;
            BackColor = Color.FromArgb(15, 23, 32);
            ForeColor = ink;
            Font = new Font("Segoe UI", 10);
            AddLabel("Enco Control", 26, 22, 590, 43, 25);
            AddLabel("OPPO Enco Air4 Pro  /  Noise control", 28, 71, 600, 28, 11);
            devices.SetBounds(28, 118, 410, 32);
            devices.DropDownStyle = ComboBoxStyle.DropDownList;
            Controls.Add(devices);
            Configure(scan, "Refresh", 450, 115, 180, 36);
            Configure(connect, "Connect", 28, 165, 602, 39);
            string[] names = { "ANC\nNoise cancellation", "Transparency\nHear your surroundings", "Off\nNo noise cancellation" };
            byte[] values = { 2, 4, 1 };
            for (int i = 0; i < 3; i++)
            {
                var button = new Button();
                Configure(button, names[i], 28 + i * 204, 225, 194, 80);
                byte mode = values[i];
                string name = names[i].Split('\n')[0];
                button.Click += async delegate { await SetMode(mode, name); };
                modes.Add(button);
            }
            status.SetBounds(28, 322, 600, 64);
            status.ForeColor = Color.FromArgb(141, 221, 195);
            status.Text = "Connect your earbuds to Windows, then select them above.";
            Controls.Add(status);
            AddLabel("Preview: mode switching still needs to be verified with your earbuds.", 28, 390, 604, 38, 9);
            log.SetBounds(28, 430, 602, 94);
            log.Multiline = true;
            log.ReadOnly = true;
            log.ScrollBars = ScrollBars.Vertical;
            log.BackColor = panel;
            log.ForeColor = ink;
            log.Font = new Font("Consolas", 8);
            Controls.Add(log);
            controller.Log = Log;
            scan.Click += async delegate { await RefreshDevices(); };
            connect.Click += async delegate { await ConnectDevice(); };
            if (!preview) Shown += async delegate { await RefreshDevices(); };
            FormClosing += delegate(object sender, FormClosingEventArgs e)
            {
                if (busy) { e.Cancel = true; status.Text = "Please wait for the current operation to finish before closing."; return; }
                closing = true;
                controller.Dispose();
            };
            UpdateButtons();
        }
        void Configure(Button b, string title, int x, int y, int w, int h)
        {
            b.Text = title; b.SetBounds(x, y, w, h);
            b.BackColor = panel; b.ForeColor = ink; b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderColor = Color.FromArgb(66, 91, 106);
            b.Cursor = Cursors.Hand;
            b.Paint += delegate(object sender, PaintEventArgs e)
            {
                if (b.Enabled) return;
                var area = new Rectangle(2, 2, b.Width - 4, b.Height - 4);
                using (var brush = new SolidBrush(panel)) e.Graphics.FillRectangle(brush, area);
                TextRenderer.DrawText(e.Graphics, b.Text, b.Font, area, Color.FromArgb(145, 160, 170),
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
            };
            Controls.Add(b);
        }
        void AddLabel(string title, int x, int y, int w, int h, float size)
        {
            var label = new Label { Text = title, Font = new Font("Segoe UI", size), ForeColor = ink };
            label.SetBounds(x, y, w, h); Controls.Add(label);
        }
        void UpdateButtons()
        {
            scan.Enabled = !busy;
            devices.Enabled = !busy && !controller.Connected;
            connect.Enabled = !busy && devices.SelectedItem != null;
            connect.Text = controller.Connected ? "Disconnect" : "Connect";
            foreach (var b in modes) b.Enabled = !busy && controller.Connected;
        }
        void Log(string line)
        {
            if (closing || IsDisposed) return;
            if (InvokeRequired) { BeginInvoke(new Action<string>(Log), line); return; }
            if (log.TextLength > 24000) log.Clear();
            log.AppendText(DateTime.Now.ToString("HH:mm:ss") + "  " + line + Environment.NewLine);
        }
        async Task RefreshDevices()
        {
            busy = true; UpdateButtons();
            controller.Dispose();
            status.Text = "Looking for paired OPPO earbuds…";
            try
            {
                var found = await Task.Run(() => Discovery.Scan());
                devices.Items.Clear();
                foreach (var d in found) devices.Items.Add(d);
                if (found.Count > 0) devices.SelectedIndex = 0;
                status.Text = found.Count > 0 ? "Select your earbuds and click Connect." :
                    "No OPPO earbuds found. Pair them in Windows Bluetooth settings, take them out of the case and click Refresh.";
                Log("OPPO devices found: " + found.Count);
            }
            catch (Exception ex) { status.Text = "Unable to list Bluetooth devices. See the details below."; Log(ErrorText.Describe(ex)); }
            finally { busy = false; UpdateButtons(); }
        }
        async Task ConnectDevice()
        {
            if (controller.Connected) { controller.Dispose(); status.Text = "Control channel disconnected."; UpdateButtons(); return; }
            var device = devices.SelectedItem as Earbuds;
            if (device == null) return;
            busy = true; UpdateButtons(); status.Text = "Connecting to your earbuds…";
            try
            {
                await Task.Run(() => controller.Connect(device));
                status.Text = "Control channel connected. Choose a mode and listen for the change.";
            }
            catch (Exception ex)
            {
                controller.Dispose();
                status.Text = "Connection failed. Take the earbuds out of the case, close HeyMelody on your phone and try again.";
                Log(ErrorText.Describe(ex));
            }
            finally { busy = false; UpdateButtons(); }
        }
        async Task SetMode(byte mode, string name)
        {
            busy = true; UpdateButtons(); status.Text = "Sending command: " + name + "…";
            try
            {
                int replies = await Task.Run(() => controller.ChangeMode(mode));
                status.Text = "Sent: " + name + ". Listen for the change in your earbuds.\n" +
                    (replies == 0 ? "No response — the mode change has not been confirmed." : "Data received; the active mode has not yet been verified.");
            }
            catch (Exception ex) { controller.Dispose(); status.Text = "Could not send the command. Please reconnect."; Log(ErrorText.Describe(ex)); }
            finally { busy = false; UpdateButtons(); }
        }
    }

    internal static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            CultureInfo.DefaultThreadCurrentCulture = CultureInfo.GetCultureInfo("en-US");
            CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.GetCultureInfo("en-US");
            Thread.CurrentThread.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            Thread.CurrentThread.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
            if (args.Length > 0 && args[0] == "--self-test")
            {
                try
                {
                    Action<bool> check = ok => { if (!ok) throw new Exception("Test failed"); };
                    check(Marshal.SizeOf(typeof(Discovery.Info)) == 560);
                    check(Marshal.SizeOf(typeof(Discovery.Search)) == (IntPtr.Size == 8 ? 40 : 32));
                    byte[] frame = Protocol.Mode(2, 0);
                    check(BitConverter.ToString(frame) == "AA-0A-00-00-04-04-00-03-00-01-01-02");
                    var buffer = new List<byte>(frame.Take(8));
                    check(Protocol.Extract(buffer).Count == 0);
                    buffer.AddRange(frame.Skip(8)); buffer.AddRange(Protocol.Mode(4, 1));
                    check(Protocol.Extract(buffer).Count == 2 && buffer.Count == 0);
                    buffer.AddRange(new byte[] { 0, 1, 0xAA, 0, 0, 0, 0, 0, 0 }); buffer.AddRange(frame);
                    check(Protocol.Extract(buffer).Count == 1 && buffer.Count == 0);
                    bool rejected = false;
                    try { Protocol.Mode(7, 0); } catch (ArgumentOutOfRangeException) { rejected = true; }
                    check(rejected);
                    var ep = new BluetoothEndpoint(0x112233445566, new Guid("0000079a-d102-11e1-9b23-00025b00a5a5")).Serialize();
                    check(ep.Size == 30 && ep[0] == 32 && ep[2] == 0x66 && ep[7] == 0x11 && ep[10] == 0x9a && ep[26] == 0);
                    File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "test-results.txt"), "PASS: native layouts, packet encoding, fragmented/coalesced frames, resynchronization, mode validation, Bluetooth endpoint.");
                    return 0;
                }
                catch (Exception ex) { File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "test-results.txt"), ex.ToString()); return 1; }
            }
            if (args.Length > 0 && args[0] == "--diagnose")
            {
                try
                {
                    var found = Discovery.Scan();
                    File.WriteAllLines(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "diagnostics.txt"), new[] { "OPPO devices: " + found.Count }.Concat(found.Select(d => d.ToString())));
                    return 0;
                }
                catch (Exception ex) { File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "diagnostics.txt"), ex.ToString()); return 1; }
            }
            if (args.Length > 0 && args[0] == "--probe")
            {
                var lines = new List<string>();
                int result = 0;
                try
                {
                    var device = Discovery.Scan().FirstOrDefault(d => d.Name.IndexOf("Air4 Pro", StringComparison.OrdinalIgnoreCase) >= 0);
                    if (device == null) throw new IOException("No Enco Air4 Pro earbuds found.");
                    using (var controller = new Controller())
                    {
                        controller.Log = lines.Add;
                        controller.Connect(device);
                        lines.Add("Frames received after battery query: " + controller.QueryBattery());
                    }
                }
                catch (Exception ex) { lines.Add(ex.ToString()); result = 1; }
                File.WriteAllLines(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "probe-results.txt"), lines);
                return result;
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            if (args.Length > 0 && args[0] == "--render")
            {
                using (var form = new MainWindow(true))
                using (var bitmap = new Bitmap(form.Width, form.Height))
                {
                    form.StartPosition = FormStartPosition.Manual;
                    form.Location = new Point(-10000, -10000);
                    form.ShowInTaskbar = false;
                    form.Show();
                    Application.DoEvents();
                    form.DrawToBitmap(bitmap, new Rectangle(0, 0, form.Width, form.Height));
                    bitmap.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "preview.png"));
                }
                return 0;
            }
            Application.Run(new MainWindow());
            return 0;
        }
    }
}


