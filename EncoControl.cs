using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyVersion("0.2.0.0")]
[assembly: System.Reflection.AssemblyFileVersion("0.2.0.0")]
[assembly: System.Reflection.AssemblyTitle("Enco Control Multi-brand Preview")]

namespace EncoControl
{
    internal sealed class MainWindow : Form
    {
        readonly ComboBox devices = new ComboBox(), profiles = new ComboBox();
        readonly CheckBox showAll = new CheckBox(), confirmModel = new CheckBox();
        readonly Button scan = new Button(), connect = new Button(), read = new Button(), cancel = new Button(), export = new Button();
        readonly List<Button> modes = new List<Button>();
        readonly Label compatibility = new Label(), reported = new Label(), status = new Label(), levelLabel = new Label();
        readonly NumericUpDown ambient = new NumericUpDown();
        readonly TextBox log = new TextBox();
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        readonly Color ink = Color.FromArgb(230, 237, 243), panel = Color.FromArgb(30, 42, 52);
        List<Earbuds> known = new List<Earbuds>();
        HeadsetSession session;
        CancellationTokenSource operation;
        bool busy, closing, closeAfterOperation;
        public MainWindow(bool preview)
        {
            Text = "Enco Control • Multi-brand Preview 0.2.0";
            ClientSize = new Size(800, 720); FormBorderStyle = FormBorderStyle.FixedSingle; MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen; AutoScaleMode = AutoScaleMode.Dpi;
            Font = new Font("Segoe UI", 10); BackColor = Color.FromArgb(15, 23, 32); ForeColor = ink;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            AddLabel("Enco Control", 26, 20, 740, 44, 26);
            AddLabel("MULTI-BRAND PREVIEW   /   Model-specific noise control", 29, 68, 740, 28, 10);
            devices.SetBounds(28, 110, 590, 32); devices.DropDownStyle = ComboBoxStyle.DropDownList; Controls.Add(devices);
            Configure(scan, "Refresh devices", 632, 108, 140, 36);
            showAll.Text = "Show all paired Bluetooth devices"; showAll.SetBounds(28, 151, 410, 28); Controls.Add(showAll);
            AddLabel("Device profile", 28, 188, 140, 28, 10);
            profiles.SetBounds(168, 184, 604, 32); profiles.DropDownStyle = ComboBoxStyle.DropDownList;
            profiles.Items.Add("Automatic detection"); foreach (var p in Profiles.Writable) profiles.Items.Add(p);
            profiles.SelectedIndex = 0; Controls.Add(profiles);
            confirmModel.Text = "I confirm the selected device is exactly the model above (renamed device).";
            confirmModel.SetBounds(28, 224, 744, 28); Controls.Add(confirmModel);
            compatibility.SetBounds(28, 261, 744, 64); compatibility.ForeColor = Color.FromArgb(195, 207, 220); Controls.Add(compatibility);
            Configure(connect, "Connect", 28, 334, 242, 40); Configure(read, "Read device state", 280, 334, 242, 40);
            Configure(cancel, "Cancel", 532, 334, 240, 40);
            var labels = new[] { "ANC\nNoise cancellation", "Transparency\nHear your surroundings", "Off\nNo noise cancellation" };
            var values = new[] { NoiseMode.Anc, NoiseMode.Transparency, NoiseMode.Off };
            for (int i = 0; i < 3; i++)
            {
                Button b = new Button(); Configure(b, labels[i], 28 + i * 252, 391, 240, 66);
                var mode = values[i]; b.Click += async delegate { await ChangeMode(mode); }; modes.Add(b);
            }
            levelLabel.Text = "Sony transparency level"; levelLabel.SetBounds(28, 471, 210, 26); Controls.Add(levelLabel);
            ambient.SetBounds(245, 467, 70, 30); ambient.Minimum = 1; ambient.Maximum = 20; ambient.Value = 10; Controls.Add(ambient);
            reported.SetBounds(335, 471, 437, 28); reported.ForeColor = Color.FromArgb(141, 221, 195); Controls.Add(reported);
            status.SetBounds(28, 510, 744, 57); Controls.Add(status);
            AddLabel("Diagnostics", 28, 577, 300, 28, 10); Configure(export, "Export report", 632, 570, 140, 34);
            log.SetBounds(28, 612, 744, 84); log.Multiline = true; log.ReadOnly = true; log.ScrollBars = ScrollBars.Vertical;
            log.BackColor = panel; log.ForeColor = ink; log.Font = new Font("Consolas", 8); Controls.Add(log);
            devices.SelectedIndexChanged += delegate { confirmModel.Checked = false; UpdateControls(); };
            profiles.SelectedIndexChanged += delegate { confirmModel.Checked = false; UpdateControls(); };
            confirmModel.CheckedChanged += delegate { UpdateControls(); };
            showAll.CheckedChanged += delegate { PopulateDevices(); };
            scan.Click += async delegate { await Scan(); };
            connect.Click += async delegate { await Connect(); };
            read.Click += async delegate { await Run(async token => { await Task.Run(() => session.ReadCurrent(token)); status.Text = "Device state refreshed."; }); };
            cancel.Click += delegate { if (operation != null) operation.Cancel(); };
            export.Click += delegate { Export(); };
            timer.Interval = 500; timer.Tick += delegate { UpdateControls(); }; timer.Start();
            FormClosing += delegate(object sender, FormClosingEventArgs e)
            {
                if (busy) { closeAfterOperation = true; if (operation != null) operation.Cancel(); e.Cancel = true; return; }
                closing = true; timer.Stop(); timer.Dispose(); DropSession();
            };
            status.Text = "Pair your headphones in Windows, then choose a device and connect.";
            if (!preview) Shown += async delegate { await Scan(); };
            else
            {
                known = new List<Earbuds> { new Earbuds { Name = "WH-1000XM4" }, new Earbuds { Name = "soundcore Space One Pro" }, new Earbuds { Name = "AirPods 4 ANC" }, new Earbuds { Name = "OPPO Enco Air4 Pro" } };
                PopulateDevices();
            }
            UpdateControls();
        }
        public void PreviewSelect(int index) { devices.SelectedIndex = index; }
        void Configure(Button b, string text, int x, int y, int width, int height)
        {
            b.Text = text; b.SetBounds(x, y, width, height); b.BackColor = panel; b.ForeColor = ink;
            b.FlatStyle = FlatStyle.Flat; b.FlatAppearance.BorderColor = Color.FromArgb(66, 91, 106); b.Cursor = Cursors.Hand;
            b.Paint += delegate(object sender, PaintEventArgs e)
            {
                if (b.Enabled) return;
                Rectangle area = new Rectangle(2, 2, b.Width - 4, b.Height - 4);
                using (var brush = new SolidBrush(panel)) e.Graphics.FillRectangle(brush, area);
                TextRenderer.DrawText(e.Graphics, b.Text, b.Font, area, Color.FromArgb(145, 160, 170), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
            };
            Controls.Add(b);
        }
        void AddLabel(string text, int x, int y, int w, int h, float size)
        {
            var label = new Label { Text = text, ForeColor = ink, Font = new Font("Segoe UI", size) };
            label.SetBounds(x, y, w, h); Controls.Add(label);
        }
        DeviceProfile SelectedProfile()
        {
            if (profiles.SelectedIndex > 0) return (DeviceProfile)profiles.SelectedItem;
            var device = devices.SelectedItem as Earbuds;
            return device == null ? Profiles.Unsupported : Profiles.Match(device.Name);
        }
        void UpdateControls()
        {
            if (closing) return;
            DeviceProfile profile = SelectedProfile();
            bool selected = devices.SelectedItem != null;
            bool explicitProfile = profiles.SelectedIndex > 0;
            bool permitted = selected && profile.Services.Length > 0 && (!explicitProfile || confirmModel.Checked);
            var snapshot = session == null ? null : session.Snapshot();
            bool usable = snapshot != null && snapshot.Ready;
            devices.Enabled = !busy && session == null; profiles.Enabled = !busy && session == null;
            confirmModel.Enabled = !busy && session == null && explicitProfile;
            confirmModel.Visible = explicitProfile;
            showAll.Enabled = !busy && session == null; scan.Enabled = !busy;
            connect.Enabled = !busy && (session != null || permitted); connect.Text = session == null ? "Connect" : "Disconnect";
            read.Enabled = !busy && usable; cancel.Enabled = busy; export.Enabled = !busy;
            foreach (Button b in modes) b.Enabled = !busy && usable;
            ambient.Enabled = !busy && profile == Profiles.Sony;
            ambient.Visible = profile == Profiles.Sony; levelLabel.Visible = profile == Profiles.Sony;
            compatibility.Text = selected ? profile.Name + "\n" + profile.Note : "Choose a paired audio device. Unknown models remain visible without noise-control buttons.";
            reported.Text = snapshot == null ? "Device mode: not connected" : snapshot.Error != null ? "Device mode: disconnected" :
                "Device mode: " + Profiles.Display(snapshot.Mode) + (snapshot.ReadAt.HasValue ? " • read " + snapshot.ReadAt.Value.ToLocalTime().ToString("HH:mm:ss") : "");
            if (!busy && snapshot != null && snapshot.Error != null) status.Text = "Connection lost: " + snapshot.Error + " Disconnect and reconnect.";
        }
        void PopulateDevices()
        {
            if (busy || session != null) return;
            devices.Items.Clear();
            foreach (var d in known)
                if (showAll.Checked || ((d.DeviceClass >> 8) & 31) == 4 || Profiles.Match(d.Name) != Profiles.Unsupported)
                    devices.Items.Add(d);
            if (devices.Items.Count > 0) devices.SelectedIndex = 0;
            UpdateControls();
        }
        async Task Run(Func<CancellationToken, Task> action)
        {
            if (busy) return;
            busy = true; operation = new CancellationTokenSource(); UpdateControls();
            try { await action(operation.Token); }
            catch (OperationCanceledException) { DropSession(); status.Text = "Operation cancelled. Control channel closed."; }
            catch (Exception ex) { DropSession(); status.Text = ErrorText.Describe(ex); Log("Error: " + ErrorText.Describe(ex)); }
            finally
            {
                operation.Dispose(); operation = null; busy = false; UpdateControls();
                if (closeAfterOperation) Close();
            }
        }
        async Task Scan()
        {
            await Run(async token =>
            {
                DropSession(); status.Text = "Reading paired Bluetooth devices…";
                known = await Task.Run(() => Discovery.Scan()); token.ThrowIfCancellationRequested();
                status.Text = "Scan complete. Select your headphones. Use Show all if they are missing.";
                Log("Paired / remembered devices: " + known.Count);
            });
            if (!closing) PopulateDevices();
        }
        async Task Connect()
        {
            if (session != null) { DropSession(); status.Text = "Control channel disconnected."; UpdateControls(); return; }
            Earbuds device = devices.SelectedItem as Earbuds; if (device == null) return;
            DeviceProfile profile = SelectedProfile();
            if (profile.Services.Length == 0 || (profiles.SelectedIndex > 0 && !confirmModel.Checked)) return;
            await Run(async token =>
            {
                status.Text = "Connecting and validating " + profile.Name + "…";
                session = await Task.Run(() =>
                {
                    var transport = RfcommTransport.Open(device, profile, token, Log);
                    HeadsetSession candidate = null;
                    try { candidate = new HeadsetSession(profile, transport, Log); candidate.Initialize(token); return candidate; }
                    catch { if (candidate != null) candidate.Dispose(); else transport.Dispose(); throw; }
                });
                status.Text = "Control channel validated. This adapter is experimental; verify mode changes by listening.";
            });
        }
        async Task ChangeMode(NoiseMode target)
        {
            int level = (int)ambient.Value;
            await Run(async token =>
            {
                status.Text = "Requesting " + Profiles.Display(target) + "…";
                status.Text = await Task.Run(() => session.SetMode(target, level, token));
            });
        }
        void DropSession() { var old = session; session = null; if (old != null) old.Dispose(); }
        void Log(string message)
        {
            if (closing || IsDisposed || !IsHandleCreated) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(new Action<string>(Log), message); } catch (InvalidOperationException) { }
                return;
            }
            if (log.TextLength > 60000) log.Text = log.Text.Substring(log.TextLength - 40000);
            log.AppendText(DateTime.Now.ToString("HH:mm:ss") + " " + message + Environment.NewLine);
        }
        void Export()
        {
            using (var dialog = new SaveFileDialog { Filter = "Text report (*.txt)|*.txt", FileName = "enco-control-report.txt" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    File.WriteAllText(dialog.FileName, "Enco Control 0.2.0 preview\r\nProfile: " + SelectedProfile().Name + "\r\n" +
                        reported.Text + "\r\nNote: raw device replies may contain identifying information. Review before sharing.\r\n\r\n" + log.Text);
                    status.Text = "Report saved. Review raw device replies before sharing publicly.";
                }
                catch (Exception ex) { status.Text = "Could not save report: " + ErrorText.Describe(ex); }
            }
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
            string directory = AppDomain.CurrentDomain.BaseDirectory;
            if (args.Length > 0 && args[0] == "--self-test") return SelfTests.Run(Path.Combine(directory, "test-results.txt"));
            if (args.Length > 0 && (args[0] == "--diagnose" || args[0] == "--probe"))
            {
                var lines = new List<string> { "Enco Control 0.2.0 — " + DateTime.UtcNow.ToString("u") };
                int code = 0;
                try
                {
                    var found = Discovery.Scan();
                    lines.AddRange(found.Select(d => d.ToString() + " | " + Profiles.Match(d.Name).Name));
                    if (args[0] == "--probe")
                    {
                        if (args.Length != 2) throw new ArgumentException("Use --probe \"exact paired device name\". This command only reads state.");
                        var matches = found.Where(d => String.Equals(d.Name, args[1], StringComparison.OrdinalIgnoreCase)).ToList();
                        if (matches.Count != 1) throw new IOException("The exact device name must match one paired device.");
                        var device = matches[0]; var profile = Profiles.Match(device.Name);
                        using (var timeout = new CancellationTokenSource(25000))
                        using (var transport = RfcommTransport.Open(device, profile, timeout.Token, lines.Add))
                        using (var session = new HeadsetSession(profile, transport, message => { lock (lines) lines.Add(message); }))
                        {
                            session.Initialize(timeout.Token);
                            lock (lines) lines.Add("Validated control channel; reported mode: " + Profiles.Display(session.Snapshot().Mode));
                        }
                    }
                }
                catch (Exception ex) { lines.Add(ErrorText.Describe(ex)); code = 1; }
                File.WriteAllLines(Path.Combine(directory, args[0] == "--probe" ? "probe-results.txt" : "diagnostics.txt"), lines);
                return code;
            }
            Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
            if (args.Length > 0 && args[0] == "--render")
            {
                using (var form = new MainWindow(true))
                {
                    if (args.Length > 1 && args[1] == "airpods") form.PreviewSelect(2);
                    form.StartPosition = FormStartPosition.Manual; form.Location = new Point(-10000, -10000); form.ShowInTaskbar = false;
                    form.Show(); Application.DoEvents();
                    using (var bitmap = new Bitmap(form.Width, form.Height))
                    {
                        form.DrawToBitmap(bitmap, new Rectangle(0, 0, form.Width, form.Height));
                        bitmap.Save(Path.Combine(directory, args.Length > 1 ? "preview-airpods.png" : "preview.png"));
                    }
                }
                return 0;
            }
            Application.Run(new MainWindow(false)); return 0;
        }
    }
}
