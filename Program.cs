using System;
using System.Drawing;
using System.IO.Ports;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

// These aliases stop Visual Studio's auto-added usings (System.Reflection.Emit, System.Net.Mime)
// from causing "ambiguous reference" errors.
using Application = System.Windows.Forms.Application;
using Label = System.Windows.Forms.Label;
using Button = System.Windows.Forms.Button;
using Control = System.Windows.Forms.Control;
using Timer = System.Windows.Forms.Timer;

static class Program
{
    [STAThread]
    static void Main()
    {
        Application.EnableVisualStyles();
        Application.Run(new MainForm());
    }
}

partial class MainForm : Form
{
    // ---- controls ----
    ComboBox cmbPort = new ThemeComboBox();
    Button btnRefresh = new ThemeButton();
    Button btnConnect = new ThemeButton();
    NumericUpDown numChannel = new NumericUpDown();
    TrackBar[] bars = new TrackBar[4];
    Label[] valLabels = new Label[4];
    Button btnFind = new ThemeButton();
    Button btnYes = new ThemeButton();
    Button btnNo = new ThemeButton();
    Label lblFind = new Label();
    Label lblStatus = new Label();
    ComboBox cmbMethod = new ThemeComboBox();
    volatile int breakMethod;   // 0 = baud-switch break, 1 = BreakState
    internal byte[] probe = new byte[17];   // channel probe values, index 1..16
    internal bool probeMode;
    Button btnProbe = new ThemeButton();
    NumericUpDown numR = new NumericUpDown();
    NumericUpDown numG = new NumericUpDown();
    NumericUpDown numB = new NumericUpDown();
    NumericUpDown numDim = new NumericUpDown();
    Label mapNote = new Label();
    bool updatingControls;
    readonly CheckBox chkFlash = new CheckBox();
    readonly NumericUpDown numFlashSpeed = new NumericUpDown();
    readonly ComboBox cmbEffect = new ThemeComboBox();
    readonly Panel colorPreview = new Panel();
    readonly Timer flashTimer = new Timer();
    static readonly Color[] flashColors = { Color.Red, Color.Lime, Color.Blue, Color.Yellow, Color.Cyan, Color.Magenta };
    int flashColorIndex;
    bool flashLit;
    long effectStarted;

    // ---- DMX state ----
    readonly object sync = new object();
    readonly byte[] frame = new byte[513];   // frame[0] = start code, frame[1..512] = channels
    volatile SerialPort port;
    Thread sender;
    volatile bool running;

    // ---- find mode (binary search) ----
    bool finding;
    int fLo, fHi, fEnd, fPhase;

    public MainForm()
    {
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 9);

        // Port row
        cmbPort.DropDownStyle = ComboBoxStyle.DropDownList;
        cmbPort.SetBounds(90, 15, 110, 25);
        btnRefresh.Text = "Rescan";
        btnRefresh.SetBounds(210, 14, 70, 27);
        btnRefresh.Click += delegate { LoadPorts(); };
        btnConnect.Text = "Connect";
        btnConnect.SetBounds(290, 14, 90, 27);
        btnConnect.Click += delegate { ToggleConnect(); };
        Controls.AddRange(new Control[] { cmbPort, btnRefresh, btnConnect });

        // Channel row
        AddLabel("RGB start", 570, 63, 135);
        numChannel.Minimum = 1;
        numChannel.Maximum = 510;
        numChannel.Value = 1;
        numChannel.AccessibleName = "RGB start channel";
        numChannel.SetBounds(715, 59, 114, 25);
        numChannel.ValueChanged += delegate
        {
            int c = (int)numChannel.Value;
            updatingControls = true;
            numR.Value = c;
            numG.Value = c + 1;
            numB.Value = c + 2;
            updatingControls = false;
            UpdateFrame();
        };
        Controls.Add(numChannel);

        cmbMethod.DropDownStyle = ComboBoxStyle.DropDownList;
        cmbMethod.Items.Add("Baud-switch break");
        cmbMethod.Items.Add("BreakState break");
        cmbMethod.SelectedIndex = 0;
        cmbMethod.SetBounds(240, 50, 140, 25);
        cmbMethod.SelectedIndexChanged += delegate { breakMethod = cmbMethod.SelectedIndex; };
        Controls.Add(cmbMethod);

        // Sliders
        string[] names = { "Red", "Green", "Blue", "Brightness" };
        Color[] faderColors =
        {
            Color.FromArgb(237, 117, 127),
            Color.FromArgb(116, 199, 157),
            Color.FromArgb(120, 166, 248),
            Accent
        };
        for (int i = 0; i < 4; i++)
        {
            int y = 56 + i * 43;
            AddLabel(names[i], 24, y + 6, 87).ForeColor = faderColors[i];
            bars[i] = new ColorFader(faderColors[i], Edge);
            bars[i].Minimum = 0;
            bars[i].Maximum = 255;
            bars[i].Value = 255;
            bars[i].TickStyle = TickStyle.None;
            bars[i].AccessibleName = names[i];
            bars[i].SetBounds(115, y, 364, 33);
            bars[i].ValueChanged += OnSliderChanged;
            valLabels[i] = AddLabel("255", 486, y + 6, 42);
            valLabels[i].ForeColor = Muted;
            Controls.Add(bars[i]);
        }

        // Quick colors
        AddQuick("Red", 24, 255, 0, 0);
        AddQuick("Green", 126, 0, 255, 0);
        AddQuick("Blue", 228, 0, 0, 255);
        AddQuick("White", 330, 255, 255, 255);
        AddQuick("Off", 432, 0, 0, 0, 0);

        chkFlash.Text = "Effect";
        chkFlash.SetBounds(24, 279, 87, 25);
        chkFlash.CheckedChanged += delegate
        {
            flashTimer.Enabled = chkFlash.Checked;
            RestartEffect();
        };
        Controls.Add(chkFlash);

        cmbEffect.DropDownStyle = ComboBoxStyle.DropDownList;
        cmbEffect.Items.AddRange(new object[] { "Color flash", "Rainbow fade", "Color pulse" });
        cmbEffect.SelectedIndex = 0;
        cmbEffect.SetBounds(115, 279, 166, 25);
        cmbEffect.SelectedIndexChanged += delegate { RestartEffect(); };
        Controls.Add(cmbEffect);

        Label flashSpeedLabel = AddLabel("Interval (ms)", 318, 282, 110);
        // Allow 30 ms per phase for a full DMX frame and break overhead.
        numFlashSpeed.Minimum = 60;
        numFlashSpeed.Maximum = 1000;
        numFlashSpeed.Increment = 10;
        numFlashSpeed.Value = 500;
        numFlashSpeed.SetBounds(432, 279, 96, 25);
        numFlashSpeed.ValueChanged += delegate { flashTimer.Interval = FlashHalfInterval; };
        Controls.Add(numFlashSpeed);
        cmbEffect.SelectedIndexChanged += delegate
        {
            flashSpeedLabel.Enabled = numFlashSpeed.Enabled = cmbEffect.SelectedIndex == 0;
        };
        flashTimer.Interval = FlashHalfInterval;
        flashTimer.Tick += delegate
        {
            if (cmbEffect.SelectedIndex == 0)
            {
                flashLit = !flashLit;
                if (flashLit) flashColorIndex = (flashColorIndex + 1) % flashColors.Length;
            }
            UpdateFrame();
        };

        // Channel map: which DMX channel each slider controls
        Panel map = new Panel();
        map.SetBounds(570, 93, 259, 171);
        Controls.Add(map);
        AddMapRow(map, "Red", numR, 1, 0);
        AddMapRow(map, "Green", numG, 2, 34);
        AddMapRow(map, "Blue", numB, 3, 68);
        AddMapRow(map, "Dimmer", numDim, 0, 102);
        mapNote.SetBounds(0, 134, 259, 35);
        map.Controls.Add(mapNote);

        AddLabel("Output preview", 570, 329, 125);
        colorPreview.SetBounds(704, 324, 125, 29);
        colorPreview.BorderStyle = BorderStyle.FixedSingle;
        Controls.Add(colorPreview);

        // Find section
        Panel grp = new Panel();
        grp.SetBounds(24, 376, 504, 104);
        Controls.Add(grp);

        btnFind.Text = "Find channel";
        btnFind.SetBounds(0, 0, 120, 31);
        Style(btnFind);
        Style(btnYes);
        Style(btnNo);
        Style(btnProbe);
        btnFind.Click += delegate { ToggleFind(); };
        btnYes.Text = "Light is on";
        btnYes.SetBounds(128, 0, 114, 31);
        btnYes.Enabled = false;
        btnYes.Click += delegate { Answer(true); };
        btnNo.Text = "Light is off";
        btnNo.SetBounds(250, 0, 114, 31);
        btnNo.Enabled = false;
        btnNo.Click += delegate { Answer(false); };
        lblFind.Text = "Find the channel that makes the fixture respond.";
        lblFind.SetBounds(0, 43, 504, 50);
        lblFind.ForeColor = Muted;
        grp.Controls.AddRange(new Control[] { btnFind, btnYes, btnNo, lblFind });

        lblStatus.Text = "Not connected";
        lblStatus.SetBounds(15, 470, 310, 25);
        Controls.Add(lblStatus);

        btnProbe.Text = "Channel probe";
        btnProbe.SetBounds(374, 0, 130, 31);
        btnProbe.Click += delegate
        {
            if (port == null) { MessageBox.Show("Connect to the COM port first."); return; }
            if (probeMode) { foreach (Form owned in OwnedForms) if (owned is ProbeForm) owned.Activate(); return; }
            StopAutomation(OutputMode.Live);
            if (finding) ToggleFind();
            Array.Clear(probe, 0, probe.Length);
            probeMode = true;
            UpdateFrame();
            ProbeForm f = new ProbeForm(this);
            f.FormClosed += delegate { probeMode = false; UpdateFrame(); };
            f.Show(this);
        };
        grp.Controls.Add(btnProbe);

        BuildController();
        LoadPorts();
        UpdateFrame();
        FormClosing += (_, e) =>
        {
            if (e.CloseReason == CloseReason.UserClosing && !ConfirmShowChanges()) { e.Cancel = true; return; }
            Disconnect();
        };
        FormClosed += delegate { flashTimer.Dispose(); };
    }

    Label AddLabel(string text, int x, int y, int w)
    {
        Label l = new Label();
        l.Text = text;
        l.SetBounds(x, y, w, 20);
        Controls.Add(l);
        return l;
    }

    void AddMapRow(Panel g, string text, NumericUpDown n, int value, int y)
    {
        Label l = new Label();
        l.Text = text;
        l.SetBounds(0, y + 3, 130, 20);
        g.Controls.Add(l);
        n.Minimum = value == 0 ? 0 : 1;
        n.Maximum = 512;
        n.Value = value;
        n.AccessibleName = text + " channel";
        n.SetBounds(145, y, 114, 25);
        n.ValueChanged += delegate { UpdateFrame(); };
        g.Controls.Add(n);
    }

    void AddQuick(string text, int x, int r, int g, int b, int brightness = 255)
    {
        var btn = new ThemeButton();
        btn.Text = text;
        btn.SetBounds(x, 227, 96, 32);
        Style(btn);
        if (brightness != 0)
        {
            btn.Swatch = Color.FromArgb(r, g, b);
        }
        btn.Click += delegate
        {
            updatingControls = true;
            bars[0].Value = r;
            bars[1].Value = g;
            bars[2].Value = b;
            bars[3].Value = brightness;
            if (brightness == 0) chkFlash.Checked = false;
            updatingControls = false;
            OnSliderChanged(btn, EventArgs.Empty);
        };
        Controls.Add(btn);
    }

    void OnSliderChanged(object sender, EventArgs e)
    {
        if (updatingControls) return;
        for (int i = 0; i < 4; i++) valLabels[i].Text = bars[i].Value.ToString();
        UpdateFrame();
    }

    void LoadPorts()
    {
        string selected = cmbPort.SelectedItem as string;
        string[] ports = SerialPort.GetPortNames();
        Array.Sort(ports);
        cmbPort.Items.Clear();
        cmbPort.Items.AddRange(ports);
        if (selected != null && cmbPort.Items.Contains(selected)) cmbPort.SelectedItem = selected;
        else if (cmbPort.Items.Contains("COM5")) cmbPort.SelectedItem = "COM5";
        else if (cmbPort.Items.Count > 0) cmbPort.SelectedIndex = 0;
        btnConnect.Enabled = cmbPort.SelectedIndex >= 0;
        if (cmbPort.Items.Count == 0) SetStatus("No COM ports found");
    }

    // ---- connection ----
    void ToggleConnect()
    {
        if (port != null) { Disconnect(); return; }

        string name = cmbPort.SelectedItem as string;
        if (name == null) { MessageBox.Show("Pick a COM port first."); return; }

        try
        {
            port = new SerialPort(name, 250000, Parity.None, 8, StopBits.Two);
            port.WriteTimeout = 1000;
            port.Open();
        }
        catch (Exception ex)
        {
            port?.Dispose();
            port = null;
            MessageBox.Show("Could not open " + name + ":\n" + ex.Message);
            return;
        }

        running = true;
        SerialPort connection = port;
        sender = new Thread(() => SendLoop(connection));
        sender.IsBackground = true;
        sender.Start();

        btnConnect.Text = "Disconnect";
        cmbPort.Enabled = false;
        btnRefresh.Enabled = false;
        SetStatus("Sending on " + name);
    }

    void Disconnect()
    {
        running = false;
        StopAutomation(OutputMode.Idle);
        if (finding) ToggleFind();
        foreach (Form owned in OwnedForms) if (owned is ProbeForm) owned.Close();
        chkFlash.Checked = false;
        if (sender != null) { sender.Join(1300); sender = null; }
        if (port != null)
        {
            try { port.Dispose(); } catch { }
            port = null;
        }
        UpdateFrame();
        btnConnect.Text = "Connect";
        cmbPort.Enabled = true;
        btnRefresh.Enabled = true;
        SetStatus(btnConnect.Enabled ? "Not connected" : "No COM ports found");
    }

    // Continuously sends DMX frames: BREAK, mark after break, start code + 512 channels.
    void SendLoop(SerialPort connection)
    {
        string lastError = "";
        byte[] zero = new byte[] { 0x00 };
        while (running && ReferenceEquals(port, connection))
        {
            byte[] copy;
            lock (sync) { copy = (byte[])frame.Clone(); }

            try
            {
                if (breakMethod == 0)
                {
                    // At 90000 baud a 0x00 byte is ~100 us of low = a valid DMX BREAK,
                    // and its stop bits are the mark-after-break. Then back to 250000 for the data.
                    connection.BaudRate = 90000;
                    connection.Write(zero, 0, 1);
                    if (!Drain(connection)) return;
                    Thread.Sleep(2);
                    connection.BaudRate = 250000;
                    connection.Write(copy, 0, copy.Length);
                }
                else
                {
                    if (connection.BaudRate != 250000) connection.BaudRate = 250000;
                    connection.BreakState = true;
                    Thread.Sleep(1);
                    connection.BreakState = false;
                    connection.Write(copy, 0, copy.Length);
                }
                if (!Drain(connection)) return;
                Thread.Sleep(2);

                if (lastError != "") { lastError = ""; SetStatus("Sending on " + connection.PortName, connection); }
            }
            catch (Exception ex)
            {
                if (ex.Message != lastError) { lastError = ex.Message; SetStatus("Error: " + ex.Message, connection); }
                Thread.Sleep(200);
            }
        }
    }

    bool Drain(SerialPort connection)
    {
        long deadline = Environment.TickCount64 + connection.WriteTimeout;
        while (running && connection.BytesToWrite > 0)
        {
            if (Environment.TickCount64 >= deadline) throw new TimeoutException("DMX serial write stalled.");
            Thread.Sleep(1);
        }
        return running;
    }

    void SetStatus(string text, SerialPort connection = null)
    {
        if (IsDisposed || !IsHandleCreated) return;
        if (!InvokeRequired) { lblStatus.Text = text; return; }
        try { BeginInvoke((Action)delegate { if (port == connection) lblStatus.Text = text; }); } catch (InvalidOperationException) { }
    }

    internal void RefreshFrame() { UpdateFrame(); }

    int FlashHalfInterval => (int)Math.Round(numFlashSpeed.Value / 2);

    void RestartEffect()
    {
        flashColorIndex = 0;
        flashLit = chkFlash.Checked;
        effectStarted = Environment.TickCount64;
        flashTimer.Interval = cmbEffect.SelectedIndex == 0 ? FlashHalfInterval : 40;
        UpdateFrame();
    }

    Color GetOutputColor(out double level)
    {
        level = 1;
        Color selected = Color.FromArgb(bars[0].Value, bars[1].Value, bars[2].Value);
        if (!chkFlash.Checked) return selected;

        double seconds = (Environment.TickCount64 - effectStarted) / 1000.0;
        switch (cmbEffect.SelectedIndex)
        {
            case 1:
                double position = seconds % 9 / 9 * flashColors.Length;
                int index = (int)position;
                double mix = position - index;
                Color from = flashColors[index];
                Color to = flashColors[(index + 1) % flashColors.Length];
                return Color.FromArgb(
                    (int)Math.Round(from.R + (to.R - from.R) * mix),
                    (int)Math.Round(from.G + (to.G - from.G) * mix),
                    (int)Math.Round(from.B + (to.B - from.B) * mix));
            case 2:
                level = 0.2 + 0.8 * (1 + Math.Cos(seconds * 2 * Math.PI / 3)) / 2;
                return selected;
            default:
                return flashColors[flashColorIndex];
        }
    }

    // ---- build the DMX frame from the current UI state ----
    void UpdateFrame()
    {
        if (updatingControls) return;

        int rc = (int)numR.Value, gc = (int)numG.Value, bc = (int)numB.Value, dc = (int)numDim.Value;
        bool duplicate = rc == gc || rc == bc || gc == bc || dc == rc || dc == gc || dc == bc;
        mapNote.ForeColor = duplicate ? ErrorText : Muted;
        mapNote.Text = duplicate
            ? "Color output paused. Assign a different channel to each control."
            : "Dimmer 0 scales the RGB channels directly.";

        Color preview = Color.Black;
        lock (sync)
        {
            Array.Clear(frame, 1, 512);
            if (!blackout && probeMode)
            {
                for (int c = 1; c <= 16; c++) frame[c] = probe[c];
            }
            else if (!blackout && finding)
            {
                for (int c = 1; c <= fEnd; c++) frame[c] = 255;
            }
            else if (!blackout && outputMode is OutputMode.Show or OutputMode.Music)
            {
                Array.Copy(automationFrame, frame, frame.Length);
            }
            else if (!blackout && outputMode == OutputMode.Live && !duplicate && (!chkFlash.Checked || cmbEffect.SelectedIndex != 0 || flashLit))
            {
                Color color = GetOutputColor(out double effectLevel);
                int brightness = (int)Math.Round(bars[3].Value * effectLevel);
                double m = brightness / 255.0;
                preview = Color.FromArgb((int)Math.Round(color.R * m),
                    (int)Math.Round(color.G * m), (int)Math.Round(color.B * m));
                if (dc > 0)
                {
                    frame[dc] = (byte)brightness;      // brightness goes to the lamp's dimmer channel
                    m = 1.0;                           // colors are sent unscaled
                }
                frame[rc] = (byte)Math.Round(color.R * m);
                frame[gc] = (byte)Math.Round(color.G * m);
                frame[bc] = (byte)Math.Round(color.B * m);
            }
        }
        colorPreview.BackColor = preview;
        UpdateMonitor();
    }

    // ---- find mode ----
    void ToggleFind()
    {
        if (!finding)
        {
            if (port == null) { MessageBox.Show("Connect to the COM port first."); return; }
            if (probeMode) { MessageBox.Show("Close the channel probe before starting the finder."); return; }
            StopAutomation(OutputMode.Live);
            finding = true;
            fLo = 1; fHi = 512; fEnd = 512; fPhase = 0;
            btnFind.Text = "Stop finder";
            btnYes.Enabled = true;
            btnNo.Enabled = true;
            lblFind.Text = "All channels 1-512 are at full. Is the light ON?";
        }
        else
        {
            finding = false;
            btnFind.Text = "Find channel";
            lblFind.Text = "Find the channel that makes the fixture respond.";
            btnYes.Enabled = false;
            btnNo.Enabled = false;
        }
        UpdateFrame();
    }

    void Answer(bool on)
    {
        if (!finding) return;

        if (fPhase == 0)
        {
            if (on)
            {
                fPhase = 1;
                fEnd = (fLo + fHi) / 2;
                lblFind.Text = "Channels 1-" + fEnd + " are at full. Is the light ON?";
            }
            else
            {
                lblFind.Text = "No reaction on any channel. Check the A/B wires, the fixture's DMX mode, and the COM port.";
            }
        }
        else
        {
            if (on) fHi = fEnd; else fLo = fEnd + 1;

            if (fLo >= fHi)
            {
                int found = fLo;
                lblFind.Text = "The light responded with channels 1-" + found + " at full. Press Stop finder to return to the color map.";
                btnYes.Enabled = false;
                btnNo.Enabled = false;
                fEnd = found;
            }
            else
            {
                fEnd = (fLo + fHi) / 2;
                lblFind.Text = "Channels 1-" + fEnd + " are at full. Is the light ON?";
            }
        }
        UpdateFrame();
    }
}


// Keep TrackBar's native input and accessibility, and draw its channel and thumb in the app palette.
sealed class ColorFader : TrackBar
{
    const int GetChannelRectangle = 0x041A;
    const int GetThumbRectangle = 0x0419;
    readonly Color fill;
    readonly Color rail;

    [StructLayout(LayoutKind.Sequential)]
    struct NativeRectangle
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    static extern IntPtr SendMessage(IntPtr handle, int message, IntPtr wParam, out NativeRectangle rectangle);

    internal ColorFader(Color fill, Color rail)
    {
        this.fill = fill;
        this.rail = rail;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    protected override void OnValueChanged(EventArgs e)
    {
        base.OnValueChanged(e);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        SendMessage(Handle, GetChannelRectangle, IntPtr.Zero, out NativeRectangle channel);
        SendMessage(Handle, GetThumbRectangle, IntPtr.Zero, out NativeRectangle thumb);
        int y = (channel.Top + channel.Bottom) / 2;
        int x = (thumb.Left + thumb.Right) / 2;

        using var railBrush = new SolidBrush(rail);
        using var fillBrush = new SolidBrush(fill);
        using var thumbBrush = new SolidBrush(Color.FromArgb(232, 237, 244));
        e.Graphics.FillRectangle(railBrush, channel.Left, y - 2, channel.Right - channel.Left, 4);
        e.Graphics.FillRectangle(fillBrush, channel.Left, y - 2, Math.Max(0, x - channel.Left), 4);
        e.Graphics.FillRectangle(thumbBrush, x - 4, y - 7, 8, 14);
        if (Focused && ShowFocusCues)
            ControlPaint.DrawFocusRectangle(e.Graphics, ClientRectangle, fill, BackColor);
    }
}

// Channel probe: 16 faders for channels 1-16, plus automatic ramp and step-through,
// to find which channel (and which value) makes the lamp react.
class ProbeForm : Form
{
    MainForm main;
    TrackBar[] faders = new TrackBar[17];
    Label[] vals = new Label[17];
    Timer timer = new Timer();
    Label lblInfo = new Label();
    int mode;            // 0 = manual, 1 = ramp all, 2 = step through
    int rampValue;
    int stepChannel = 1;
    bool updating;

    public ProbeForm(MainForm m)
    {
        main = m;
        Text = "Channel probe (channels 1-16)";
        ClientSize = new Size(16 * 44 + 20, 370);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterParent;

        for (int c = 1; c <= 16; c++)
        {
            int ch = c;
            int x = 10 + (c - 1) * 44;

            TrackBar tb = new TrackBar();
            tb.Orientation = Orientation.Vertical;
            tb.Minimum = 0;
            tb.Maximum = 255;
            tb.TickFrequency = 51;
            tb.Value = 255;   // vertical bars run top = Minimum, so value = 255 - level
            tb.SetBounds(x, 10, 40, 200);
            tb.ValueChanged += delegate
            {
                if (updating) return;
                mode = 0;
                timer.Stop();
                int level = 255 - faders[ch].Value;
                main.probe[ch] = (byte)level;
                vals[ch].Text = level.ToString();
                main.RefreshFrame();
            };
            faders[c] = tb;
            Controls.Add(tb);

            Label n = new Label();
            n.Text = "CH" + c;
            n.SetBounds(x, 215, 42, 18);
            Controls.Add(n);

            vals[c] = new Label();
            vals[c].Text = "0";
            vals[c].SetBounds(x, 233, 42, 18);
            Controls.Add(vals[c]);
        }

        AddButton("All 255", 10, delegate { Stop(); SetAll(255); });
        AddButton("All 0", 105, delegate { Stop(); SetAll(0); });
        AddButton("Ramp all 0-255", 200, delegate
        {
            mode = 1; rampValue = 0; timer.Interval = 80; timer.Start();
            lblInfo.Text = "Ramping every channel together from 0 to 255. Watch the lamp.";
        });
        AddButton("Step channels", 335, delegate
        {
            mode = 2; stepChannel = 1; timer.Interval = 1500; timer.Start();
            lblInfo.Text = "Setting one channel at a time to 255.";
        });
        AddButton("Stop", 470, delegate { Stop(); });

        lblInfo.SetBounds(10, 310, 690, 50);
        lblInfo.Text = "These faders send raw DMX values. All 255 and Ramp all can activate strobe or automatic modes.";
        Controls.Add(lblInfo);

        MainForm.ApplyDarkTheme(this);
        timer.Tick += OnTick;
        FormClosing += delegate { timer.Stop(); timer.Dispose(); };
    }

    void AddButton(string text, int x, EventHandler click)
    {
        Button b = new MainForm.ThemeButton();
        b.Text = text;
        b.SetBounds(x, 265, 90 + (text.Length > 12 ? 30 : 0), 30);
        MainForm.Style(b);
        b.Click += click;
        Controls.Add(b);
    }

    void Stop()
    {
        mode = 0;
        timer.Stop();
        lblInfo.Text = "Stopped.";
    }

    void SetValue(int c, int level)
    {
        faders[c].Value = 255 - level;
        vals[c].Text = level.ToString();
        main.probe[c] = (byte)level;
    }

    void SetAll(int level)
    {
        updating = true;
        for (int c = 1; c <= 16; c++) SetValue(c, level);
        updating = false;
        main.RefreshFrame();
    }

    void OnTick(object sender, EventArgs e)
    {
        if (mode == 1)
        {
            rampValue += 4;
            if (rampValue > 255) rampValue = 0;
            SetAll(rampValue);
            lblInfo.Text = "Ramping every channel together: " + rampValue + " / 255. Note the value when the lamp reacts.";
        }
        else if (mode == 2)
        {
            updating = true;
            for (int c = 1; c <= 16; c++) SetValue(c, c == stepChannel ? 255 : 0);
            updating = false;
            main.RefreshFrame();
            lblInfo.Text = "Channel " + stepChannel + " is at 255, all others 0. Does the lamp react? Press Stop when it does.";
            stepChannel++;
            if (stepChannel > 16) stepChannel = 1;
        }
    }
}
