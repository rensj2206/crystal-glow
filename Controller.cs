using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Forms;

partial class MainForm
{
    static readonly Color Ink = Color.FromArgb(239, 243, 250);
    static readonly Color Muted = Color.FromArgb(166, 179, 199);
    static readonly Color Surface = Color.FromArgb(19, 24, 34);
    static readonly Color Field = Color.FromArgb(34, 43, 59);
    static readonly Color Primary = Color.FromArgb(49, 92, 196);
    static readonly Color ErrorText = Color.FromArgb(255, 143, 149);
    static readonly Color Canvas = Color.FromArgb(11, 15, 23);
    static readonly Color Accent = Color.FromArgb(145, 179, 255);
    static readonly Color Edge = Color.FromArgb(58, 72, 95);
    static readonly Color Hover = Color.FromArgb(43, 55, 76);
    static readonly Color PrimaryHover = Color.FromArgb(60, 106, 217);
    static readonly Color DangerHover = Color.FromArgb(153, 58, 77);
    static readonly Color Danger = Color.FromArgb(119, 42, 61);
    static readonly (string Name, Color First, Color Second)[] PartyPalettes =
    {
        ("Neon", Color.DeepSkyBlue, Color.HotPink),
        ("Sunset", Color.OrangeRed, Color.MediumVioletRed),
        ("Ice", Color.Cyan, Color.RoyalBlue),
        ("Lime", Color.Chartreuse, Color.DarkTurquoise),
        ("Warm", Color.Gold, Color.OrangeRed)
    };

    static readonly Color CardSurface = Color.FromArgb(25, 32, 45);
    static readonly Color SelectedTab = Color.FromArgb(32, 45, 70);
    readonly Panel workspace = new();
    readonly Panel navigation = new();
    readonly List<(Panel Page, RadioButton Tab)> pages = new();
    readonly List<Fixture> fixtures = new();
    readonly List<Cue> cues = new();
    readonly ListBox fixtureList = new();
    readonly CheckedListBox cueTargets = new() { CheckOnClick = true };
    readonly CheckedListBox musicTargets = new() { CheckOnClick = true };
    readonly DataGridView cueList = new();
    readonly TextBox fixtureName = new();
    readonly NumericUpDown[] patch = new NumericUpDown[4];
    Button liveControlButton;
    readonly Button cueColorButton = new ThemeButton();
    readonly CheckBox loopShow = new() { Text = "Loop show", Checked = true };
    readonly ComboBox musicStyle = new ThemeComboBox() { DropDownStyle = ComboBoxStyle.DropDownList };
    readonly Button[] musicColors = { new ThemeButton(), new ThemeButton() };
    readonly Color[] partyColors = { PartyPalettes[0].First, PartyPalettes[0].Second };
    readonly Label effectHint = new();
    readonly ContextMenuStrip paletteMenu = new();
    double travel;
    readonly ProgressBar musicMeter = new ThemeMeter { Maximum = 100, AccessibleName = "Windows playback level" };
    readonly Label activity = new();
    readonly Label audioStatus = new();
    readonly FlowLayoutPanel monitor = new() { AutoScroll = true, WrapContents = false };
    readonly Timer automationTimer = new() { Interval = 30 };
    readonly byte[] automationFrame = new byte[513];
    readonly Dictionary<Guid, Label> fixtureMonitors = new();
    NumericUpDown cueLevel, cueFade, cueHold, cueCooldown, sensitivity, ceiling, beatCooldown;
    Button blackoutButton;
    Color cueColor = Color.FromArgb(119, 89, 241);
    ShowPlayback show;
    MusicInput music;
    Guid[] activeMusicTargets = Array.Empty<Guid>();
    OutputMode outputMode = OutputMode.Live;
    long showStarted, lastBeat;
    double averageBass, envelope;
    int paletteIndex;
    bool blackout;
    string showPath;
    bool documentChanged;

    enum OutputMode { Live, Idle, Show, Music }

    void BuildController()
    {
        Text = "DMX Studio";
        ClientSize = new Size(920, 660);
        BackColor = Canvas;
        ForeColor = Ink;
        KeyPreview = true;
        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.F12) { ToggleBlackout(); e.SuppressKeyPress = true; }
        };

        // Move the existing live controls into their workspace. Keep serial controls shared.
        Control[] existing = Controls.Cast<Control>().ToArray();
        Place(navigation, this, 23, 82, 874, 36);
        Place(workspace, this, 23, 118, 874, 500);
        Panel live = Page("Live");
        foreach (Control control in existing)
        {
            if (control == cmbPort || control == btnConnect || control == btnRefresh ||
                control == cmbMethod || control == lblStatus) continue;

            live.Controls.Add(control);
        }

        Title(this, "DMX Studio", 23, 15, 225, 21);
        PlaceLabel(this, "COM port", 276, 11, 104);
        PlaceLabel(this, "DMX break", 576, 11, 160);
        cmbPort.AccessibleName = "COM port";
        cmbMethod.AccessibleName = "DMX break";
        Place(cmbPort, this, 276, 37, 96, 28);
        Place(btnRefresh, this, 380, 33, 75, 34);
        Place(btnConnect, this, 463, 33, 105, 34);
        Style(btnRefresh);
        Style(btnConnect, true);
        Place(cmbMethod, this, 576, 37, 158, 28);
        blackoutButton = Action(this, "Blackout  ·  F12", 750, 33, 147, ToggleBlackout, danger: true);

        Card(live, 12, 10, 528, 306);
        Card(live, 12, 326, 528, 162);
        Card(live, 552, 10, 310, 478);
        Title(live, "Manual control", 24, 17, 200, 15);
        Title(live, "Channel map", 570, 17, 150, 15);
        liveControlButton = Action(live, "Take live control", 369, 17, 159, () =>
        {
            ExitDiagnostics();
            StopAutomation(OutputMode.Live);
            UpdateFrame();
        }, true);
        Action(live, "Copy map to patch", 570, 272, 259, CopyLivePatch);

        Divider(live, 570, 362, 259, 1);
        Title(live, "Diagnostics", 24, 337, 180, 13);
        PlaceLabel(live, "Patched fixtures", 570, 374, 259);
        Place(monitor, live, 567, 401, 265, 77);
        monitor.WrapContents = true;

        foreach (Panel card in live.Controls.OfType<Panel>().Where(panel => panel is ThemeCard).ToArray())
            GroupLiveControls(live, card);

        BuildShow(Page("Show"));
        BuildMusic(Page("Music"));
        BuildPatch(Page("Fixtures"));
        pages[0].Tab.Checked = true;

        Place(lblStatus, this, 21, 627, 235, 27);
        lblStatus.ForeColor = Muted;
        Divider(this, 23, 618, 874, 1);
        lblStatus.AutoEllipsis = true;
        Place(activity, this, 262, 627, 358, 27);
        activity.AutoEllipsis = true;
        activity.TextAlign = ContentAlignment.MiddleLeft;
        activity.ForeColor = Accent;
        Action(this, "Stop output", 781, 624, 119, () =>
        {
            StopAutomation(OutputMode.Idle);
            if (finding) ToggleFind();
            if (probeMode)
                OwnedForms.OfType<ProbeForm>().FirstOrDefault()?.Close();
            chkFlash.Checked = false;
            UpdateFrame();
        });
        ApplyDarkTheme(this);
        fixtures.Add(new Fixture(Guid.NewGuid(), "Light 1", 1, 2, 3, 0));
        RefreshPatch();
        SetCueColor(cueColor);
        automationTimer.Tick += (_, _) => TickAutomation();
        FormClosed += (_, _) => { automationTimer.Dispose(); paletteMenu.Dispose(); };
        loopShow.CheckedChanged += (_, _) => documentChanged = true;
    }

    static void GroupLiveControls(Panel page, Panel card)
    {
        foreach (Control control in page.Controls.Cast<Control>().ToArray())
        {
            if (control is ThemeCard || !card.Bounds.Contains(control.Bounds)) continue;
            Point location = control.Location - (Size)card.Location;
            card.Controls.Add(control);
            control.Location = location;
        }
    }

    Panel Page(string name)
    {
        var page = new Panel { BackColor = Surface, ForeColor = Ink, Dock = DockStyle.Fill, Visible = false };
        workspace.Controls.Add(page);

        var tab = new RadioButton
        {
            Appearance = Appearance.Button,
            FlatStyle = FlatStyle.Flat,
            Text = name,
            TextAlign = ContentAlignment.MiddleCenter,
            Font = new Font("Segoe UI Semibold", 10),
            ForeColor = Muted,
            BackColor = Canvas
        };
        tab.FlatAppearance.BorderSize = 0;
        tab.FlatAppearance.CheckedBackColor = SelectedTab;
        tab.FlatAppearance.MouseOverBackColor = Field;
        tab.CheckedChanged += (_, _) =>
        {
            tab.ForeColor = tab.Checked ? Accent : Muted;
            page.Visible = tab.Checked;
            tab.Invalidate();
        };
        tab.Paint += (_, e) =>
        {
            if (!tab.Checked) return;
            using var brush = new SolidBrush(Accent);
            e.Graphics.FillRectangle(brush, 0, tab.ClientSize.Height - 2, tab.ClientSize.Width, 2);
        };
        Place(tab, navigation, pages.Count * 118, 0, 110, 34);
        pages.Add((page, tab));
        return page;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.Tab) || keyData == (Keys.Control | Keys.Shift | Keys.Tab))
        {
            int active = pages.FindIndex(entry => entry.Tab.Checked);
            int step = (keyData & Keys.Shift) == 0 ? 1 : -1;
            var tab = pages[(active + step + pages.Count) % pages.Count].Tab;
            tab.Checked = true;
            tab.Focus();
            return true;
        }

        return base.ProcessCmdKey(ref msg, keyData);
    }

    static void Place(Control control, Control parent, int x, int y, int width, int height)
    {
        control.SetBounds(x, y, width, height);
        parent.Controls.Add(control);
    }

    static Label PlaceLabel(Control parent, string text, int x, int y, int width, int height = 22)
    {
        var label = new Label { Text = text, ForeColor = Muted };
        Place(label, parent, x, y, width, height);
        return label;
    }

    static void Title(Control parent, string text, int x, int y, int width = 250, int size = 21)
    {
        var label = new Label { Text = text, ForeColor = Ink, Font = new Font("Segoe UI Semibold", size) };
        Place(label, parent, x, y, width, 39);
    }

    static Panel Card(Control parent, int x, int y, int width, int height)
    {
        var panel = new ThemeCard();
        Place(panel, parent, x, y, width, height);
        return panel;
    }

    sealed class ThemeCard : Panel
    {
        public ThemeCard()
        {
            BackColor = CardSurface;
            DoubleBuffered = true;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using var border = new Pen(Field);
            e.Graphics.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
        }
    }

    static void Divider(Control parent, int x, int y, int width, int height)
    {
        Place(new Panel { BackColor = Edge }, parent, x, y, width, height);
    }

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    static extern int SetWindowTheme(IntPtr window, string appName, string subIdList);

    internal static void ApplyDarkTheme(Form form)
    {
        form.BackColor = Canvas;
        form.ForeColor = Ink;
        form.HandleCreated += (_, _) =>
        {
            int enabled = 1;
            DwmSetWindowAttribute(form.Handle, 20, ref enabled, sizeof(int));
            int caption = ColorTranslator.ToWin32(Canvas);
            DwmSetWindowAttribute(form.Handle, 35, ref caption, sizeof(int));
        };
        ThemeInputs(form);
    }

    static void ThemeInputs(Control parent)
    {
        foreach (Control child in parent.Controls)
        {
            if (child is ComboBox or NumericUpDown or TextBox or ListBox)
            {
                child.BackColor = Field;
                child.ForeColor = Ink;
                child.HandleCreated += (_, _) => SetWindowTheme(child.Handle, "DarkMode_Explorer", null);
            }

            if (child is ComboBox combo)
            {
                combo.FlatStyle = FlatStyle.Flat;
                combo.DrawMode = DrawMode.OwnerDrawFixed;
                combo.ItemHeight = 19;
                combo.DrawItem += DrawComboItem;
            }

            if (child is ListBox list)
                list.BorderStyle = BorderStyle.None;

            if (child is NumericUpDown number)
                number.BorderStyle = BorderStyle.None;

            if (child is TextBox text)
                text.BorderStyle = BorderStyle.FixedSingle;

            ThemeInputs(child);
        }
    }

    static void DrawComboItem(object sender, DrawItemEventArgs e)
    {
        var combo = (ComboBox)sender;
        bool selected = (e.State & DrawItemState.Selected) != 0;
        using var fill = new SolidBrush(selected ? Primary : Field);
        e.Graphics.FillRectangle(fill, e.Bounds);
        if (e.Index >= 0)
        {
            Rectangle text = e.Bounds;
            text.X += 3;
            text.Width -= 3;
            TextRenderer.DrawText(e.Graphics, combo.GetItemText(combo.Items[e.Index]), combo.Font, text,
                combo.Enabled ? Ink : Muted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }
        e.DrawFocusRectangle();
    }

    sealed class ThemeMeter : ProgressBar
    {
        public ThemeMeter()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer, true);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Field);
            using var fill = new SolidBrush(Accent);
            int width = (int)Math.Round(ClientSize.Width * ((double)Value / Maximum));
            e.Graphics.FillRectangle(fill, 0, 0, width, ClientSize.Height);
        }
    }
    internal sealed class ThemeComboBox : ComboBox
    {
        const int WmPaint = 0x000F;
        const int WmPrintClient = 0x0318;
        protected override void WndProc(ref Message message)
        {
            base.WndProc(ref message);
            if (DropDownStyle != ComboBoxStyle.DropDownList || !IsHandleCreated ||
                (message.Msg != WmPaint && message.Msg != WmPrintClient)) return;
            if (message.Msg == WmPrintClient && message.WParam == IntPtr.Zero) return;
            using var graphics = message.Msg == WmPrintClient
                ? Graphics.FromHdc(message.WParam) : Graphics.FromHwnd(Handle);
            int arrowWidth = SystemInformation.VerticalScrollBarWidth + 2;
            int buttonX = Width - arrowWidth;
            int x = buttonX + arrowWidth / 2;
            int y = Height / 2;
            using var fill = new SolidBrush(Field);
            using var border = new Pen(Focused ? Accent : Edge);
            using var arrow = new Pen(Enabled ? Ink : Muted, 1.4f);
            graphics.FillRectangle(fill, buttonX, 0, arrowWidth, Height);
            graphics.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.DrawLines(arrow, new Point[] { new(x - 4, y - 2), new(x, y + 2), new(x + 4, y - 2) });
        }
    }
    internal static void Style(Button button, bool primary = false, bool danger = false)
    {
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderColor = Edge;
        button.FlatAppearance.MouseOverBackColor = danger ? DangerHover : primary ? PrimaryHover : Hover;
        button.FlatAppearance.MouseDownBackColor = Canvas;
        button.FlatAppearance.BorderSize = primary || danger ? 0 : 1;
        button.BackColor = danger ? Danger : primary ? Primary : Field;
        button.ForeColor = primary || danger ? Color.White : Ink;
        button.Font = new Font("Segoe UI Semibold", 9);
        button.Cursor = Cursors.Hand;
    }

    internal sealed class ThemeButton : Button
    {
        Color? swatch;
        bool hovered, pressed;

        internal ThemeButton()
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        internal Color? Swatch
        {
            get => swatch;
            set { swatch = value; Invalidate(); }
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            hovered = true;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            hovered = false;
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            pressed = e.Button == MouseButtons.Left;
            Invalidate();
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture) pressed = false;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Color background = !Enabled ? CardSurface
                : pressed && hovered ? ControlPaint.Dark(BackColor, 0.13f)
                : hovered ? FlatAppearance.MouseOverBackColor : BackColor;
            Color border = Enabled && Focused && ShowFocusCues ? Accent
                : Enabled && FlatAppearance.BorderSize == 0 ? background : Edge;
            const int diameter = 11;
            int right = Width - diameter - 1;
            int bottom = Height - diameter - 1;
            using var shape = new GraphicsPath();
            shape.AddArc(0, 0, diameter, diameter, 180, 90);
            shape.AddArc(right, 0, diameter, diameter, 270, 90);
            shape.AddArc(right, bottom, diameter, diameter, 0, 90);
            shape.AddArc(0, bottom, diameter, diameter, 90, 90);
            shape.CloseFigure();
            e.Graphics.Clear(Parent?.BackColor ?? Canvas);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var fill = new SolidBrush(background);
            using var outline = new Pen(border);
            e.Graphics.FillPath(fill, shape);
            e.Graphics.DrawPath(outline, shape);
            Rectangle text = Rectangle.Inflate(ClientRectangle, -8, 0);
            if (swatch is Color color)
            {
                using var brush = new SolidBrush(Enabled ? color : Muted);
                e.Graphics.FillEllipse(brush, 11, (Height - 10) / 2, 10, 10);
                text.X += 17;
                text.Width -= 17;
            }

            TextRenderer.DrawText(e.Graphics, Text, Font, text, Enabled ? ForeColor : Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
    }

    static Button Action(Control parent, string text, int x, int y, int width, Action handler,
        bool primary = false, bool danger = false)
    {
        var button = new ThemeButton { Text = text };
        Style(button, primary, danger);
        Place(button, parent, x, y, width, 34);
        button.Click += (_, _) => handler();
        return button;
    }

    static NumericUpDown Number(Control parent, string label, int x, int y, int width,
        int min, int max, int value, int increment = 1)
    {
        PlaceLabel(parent, label, x, y, width);
        var number = new NumericUpDown { Minimum = min, Maximum = max, Value = value, Increment = increment,
            AccessibleName = label, ThousandsSeparator = max >= 1000 };
        Place(number, parent, x, y + 23, width, 27);
        return number;
    }

    void BuildShow(Panel page)
    {
        Title(page, "Show editor", 20, 12);
        Action(page, "Open show", 655, 26, 95, OpenShow);
        Action(page, "Save show", 758, 26, 101, () => SaveShow());

        cueList.ReadOnly = true;
        cueList.AllowUserToAddRows = false;
        cueList.AllowUserToDeleteRows = false;
        cueList.AllowUserToResizeRows = false;
        cueList.MultiSelect = false;
        cueList.RowHeadersVisible = false;
        cueList.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        cueList.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        cueList.BackgroundColor = Surface;
        cueList.BorderStyle = BorderStyle.None;
        cueList.GridColor = Edge;
        cueList.EnableHeadersVisualStyles = false;
        cueList.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
        cueList.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        cueList.AlternatingRowsDefaultCellStyle.BackColor = CardSurface;
        cueList.ColumnHeadersDefaultCellStyle.Font = new Font("Segoe UI Semibold", 9);
        cueList.DefaultCellStyle.Padding = new Padding(3, 0, 3, 0);
        cueList.ColumnHeadersDefaultCellStyle.BackColor = Field;
        cueList.ColumnHeadersHeight = 32;
        cueList.RowTemplate.Height = 30;
        cueList.DefaultCellStyle.BackColor = Surface;
        cueList.DefaultCellStyle.ForeColor = Ink;
        cueList.ColumnHeadersDefaultCellStyle.ForeColor = Ink;
        cueList.DefaultCellStyle.SelectionBackColor = Primary;
        cueList.DefaultCellStyle.SelectionForeColor = Ink;
        foreach (string column in new[] { "Cue", "Fixtures", "Color", "Level", "Fade", "Hold", "Cool" })
        {
            int index = cueList.Columns.Add(column, column);
            cueList.Columns[index].SortMode = DataGridViewColumnSortMode.NotSortable;
        }
        cueList.Columns[0].FillWeight = 46;
        cueList.Columns[1].FillWeight = 220;
        cueList.Columns[2].FillWeight = 108;
        cueList.Columns[6].HeaderCell.ToolTipText = "Dark cooldown in milliseconds";
        cueList.ColumnHeadersDefaultCellStyle.SelectionBackColor = Field;
        cueList.ColumnHeadersDefaultCellStyle.SelectionForeColor = Ink;
        cueList.SelectionChanged += (_, _) =>
        {
            int index = SelectedCue;
            if (index >= 0 && index < cues.Count) LoadCue(cues[index]);
        };
        Place(cueList, page, 22, 88, 521, 299);
        Action(page, "Move up", 22, 400, 86, () => MoveCue(-1));
        Action(page, "Move down", 116, 400, 96, () => MoveCue(1));
        Action(page, "Remove cue", 220, 400, 104, RemoveCue);
        Place(loopShow, page, 22, 451, 110, 30);
        Action(page, "Play show", 414, 449, 129, StartShow, true);
        loopShow.AccessibleName = "Loop playback when starting the show";

        Panel card = Card(page, 559, 88, 300, 393);
        Title(card, "Cue settings", 14, 8, 255, 14);
        PlaceLabel(card, "Target fixtures", 15, 47, 269);
        Place(cueTargets, card, 15, 69, 269, 110);
        Style(cueColorButton);
        Place(cueColorButton, card, 15, 195, 141, 30);
        cueColorButton.Click += (_, _) =>
        {
            using var dialog = new ColorDialog { Color = cueColor, FullOpen = true };
            if (dialog.ShowDialog(this) == DialogResult.OK) SetCueColor(dialog.Color);
        };
        cueLevel = Number(card, "Intensity (%)", 171, 179, 113, 0, 100, 80);
        cueFade = Number(card, "Fade (ms)", 15, 239, 82, 0, 60000, 300, 50);
        cueHold = Number(card, "Hold (ms)", 108, 239, 82, 50, 600000, 900, 50);
        cueCooldown = Number(card, "Cool (ms)", 200, 239, 84, 0, 600000, 0, 50);
        Action(card, "Add cue", 15, 320, 126, () => StoreCue(false), true);
        Action(card, "Update selected", 149, 320, 135, () => StoreCue(true));
    }

    void BuildMusic(Panel page)
    {
        Title(page, "Music reactive", 20, 12);
        PlaceLabel(page, "Follow audio playing through your default Windows output.", 22, 53, 630);
        Panel targets = Card(page, 22, 88, 332, 342);
        Title(targets, "Target fixtures", 15, 10, 300, 14);
        Place(musicTargets, targets, 15, 58, 302, 257);

        Panel settings = Card(page, 370, 88, 489, 342);
        Title(settings, "Response", 15, 10, 300, 14);
        PlaceLabel(settings, "Lighting style", 17, 57, 175);
        musicStyle.Items.AddRange(new object[] { "Bass pulse", "Beat swap", "Audio wash", "Color drift",
            "Beat chase", "Bass split", "Rainbow flow" });
        musicStyle.SelectedIndex = 0;
        Place(musicStyle, settings, 17, 81, 220, 26);
        sensitivity = Number(settings, "Sensitivity (%)", 17, 125, 135, 25, 300, 100, 5);
        ceiling = Number(settings, "Max intensity (%)", 168, 125, 137, 0, 100, 70, 5);
        beatCooldown = Number(settings, "Beat cooldown (ms)", 321, 125, 151, 200, 3000, 400, 25);
        for (int i = 0; i < musicColors.Length; i++)
        {
            int index = i;
            Button button = musicColors[i];
            Style(button);
            Place(button, settings, 17 + 151 * i, 190, 135, 32);
            button.Click += (_, _) =>
            {
                using var dialog = new ColorDialog { Color = partyColors[index], FullOpen = true };
                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    partyColors[index] = dialog.Color;
                    RefreshMusicColors();
                }
            };
        }
        paletteMenu.BackColor = Field;
        paletteMenu.ForeColor = Ink;
        foreach (var palette in PartyPalettes)
            paletteMenu.Items.Add(palette.Name, null, (_, _) =>
            {
                partyColors[0] = palette.First;
                partyColors[1] = palette.Second;
                RefreshMusicColors();
            }).ForeColor = Ink;
        Button presets = null;
        presets = Action(settings, "Color presets", 321, 190, 151,
            () => paletteMenu.Show(presets, new Point(0, presets.Height)));
        RefreshMusicColors();
        Place(effectHint, settings, 17, 231, 455, 25);
        effectHint.ForeColor = Muted;
        musicStyle.SelectedIndexChanged += (_, _) => DescribeMusicEffect();
        DescribeMusicEffect();
        PlaceLabel(settings, "Windows playback level", 17, 262, 350);
        Place(musicMeter, settings, 17, 284, 455, 12);
        Place(audioStatus, settings, 17, 305, 455, 35);
        audioStatus.ForeColor = Muted;
        audioStatus.Text = "Start listening, then play music on your laptop. Fixture selection applies when you start.";
        Action(page, "Start listening", 593, 449, 134, StartMusic, true);
        Action(page, "Stop listening", 735, 449, 124, () =>
        {
            if (outputMode == OutputMode.Music) { StopAutomation(OutputMode.Idle); UpdateFrame(); }
        });
    }

    void RefreshMusicColors()
    {
        for (int i = 0; i < musicColors.Length; i++)
        {
            var color = partyColors[i];
            musicColors[i].Text = $"Color {(i == 0 ? "A" : "B")}   #{color.ToArgb() & 0xFFFFFF:X6}";
            ((ThemeButton)musicColors[i]).Swatch = color;
        }
    }

    void DescribeMusicEffect()
    {
        beatCooldown.Enabled = musicStyle.SelectedIndex is 1 or 4;
        musicColors[0].Enabled = musicStyle.SelectedIndex != 6;
        musicColors[1].Enabled = musicStyle.SelectedIndex is 1 or 3 or 4 or 5 or 6;
        effectHint.Text = musicStyle.SelectedIndex switch
        {
            1 => "Switches between A and B on bass hits.",
            2 => "Color A follows the overall music level.",
            3 => "Blends A and B, moving faster with louder music.",
            4 => "Moves color B through the selected lights on bass hits.",
            5 => "Blends A into B as the bass gets louder.",
            6 => "Sweeps the color wheel from color B across your fixtures.",
            _ => "Color A follows the low end of the music."
        };
    }

    void BuildPatch(Panel page)
    {
        Title(page, "Fixture patch", 20, 12);
        PlaceLabel(page, "Assign each RGB fixture its own channels on the connected DMX universe.", 22, 53, 750);
        Place(fixtureList, page, 22, 88, 480, 340);
        fixtureList.SelectedIndexChanged += (_, _) =>
        {
            if (fixtureList.SelectedItem is Fixture fixture) EditPatch(fixture);
        };
        Panel editor = Card(page, 519, 88, 340, 340);
        Title(editor, "Channel assignments", 15, 11, 307, 14);
        PlaceLabel(editor, "Fixture name", 16, 60, 307);
        fixtureName.MaxLength = 48;
        fixtureName.AccessibleName = "Fixture name";
        Place(fixtureName, editor, 16, 84, 308, 26);
        fixtureName.Text = "Light 1";
        for (int i = 0; i < patch.Length; i++)
            patch[i] = Number(editor, new[] { "Red", "Green", "Blue", "Dimmer" }[i],
                16 + i * 79, 134, 70, i == 3 ? 0 : 1, 512, i == 3 ? 0 : i + 1);
        PlaceLabel(editor, "Set Dimmer to 0 for fixtures that dim through RGB.", 16, 197, 308, 42);
        Action(editor, "Add fixture", 16, 269, 142, () => StoreFixture(false), true);
        Action(editor, "Update selected", 170, 269, 154, () => StoreFixture(true));
        Action(page, "Remove fixture", 22, 449, 125, RemoveFixture);
    }

    void CopyLivePatch()
    {
        pages[3].Tab.Checked = true;
        fixtureList.ClearSelected();
        fixtureName.Text = $"Light {fixtures.Count + 1}";
        patch[0].Value = numR.Value;
        patch[1].Value = numG.Value;
        patch[2].Value = numB.Value;
        patch[3].Value = numDim.Value;
        fixtureName.Focus();
    }

    void EditPatch(Fixture fixture)
    {
        fixtureName.Text = fixture.Name;
        patch[0].Value = fixture.Red;
        patch[1].Value = fixture.Green;
        patch[2].Value = fixture.Blue;
        patch[3].Value = fixture.Dimmer;
    }

    void StoreFixture(bool update)
    {
        int index = fixtureList.SelectedIndex;
        if (update && index < 0) { Notice("Select a fixture to update."); return; }
        Guid id = update ? fixtures[index].Id : Guid.NewGuid();
        var fixture = new Fixture(id, fixtureName.Text.Trim(), (int)patch[0].Value, (int)patch[1].Value,
            (int)patch[2].Value, (int)patch[3].Value);
        List<Fixture> candidate = fixtures.Where(item => item.Id != id).Append(fixture).ToList();
        if (!ValidPatch(candidate)) { Notice("Enter a fixture name and unique channels. Channels cannot overlap."); return; }
        if (outputMode is OutputMode.Music or OutputMode.Show) StopAutomation(OutputMode.Idle);
        if (update) fixtures[index] = fixture;
        else fixtures.Add(fixture);
        documentChanged = true;
        RefreshPatch();
        fixtureList.SelectedIndex = update ? index : fixtures.Count - 1;
        RefreshCues(SelectedCue);
        UpdateFrame();
    }

    void RemoveFixture()
    {
        if (fixtureList.SelectedItem is not Fixture fixture) return;
        if (cues.Any(cue => cue.Targets.Contains(fixture.Id)))
        {
            Notice("Remove this fixture from the cues that use it, then remove it from the patch.");
            return;
        }
        if (outputMode is OutputMode.Music or OutputMode.Show) StopAutomation(OutputMode.Idle);
        fixtures.Remove(fixture);
        documentChanged = true;
        RefreshPatch();
        UpdateFrame();
    }

    static bool ValidPatch(List<Fixture> patch)
    {
        if (patch == null || patch.Any(fixture => fixture == null || fixture.Id == Guid.Empty ||
            string.IsNullOrWhiteSpace(fixture.Name) || fixture.Name.Length > 48 ||
            fixture.Red is < 1 or > 512 || fixture.Green is < 1 or > 512 || fixture.Blue is < 1 or > 512 ||
            fixture.Dimmer is < 0 or > 512)) return false;
        var channels = new HashSet<int>();
        var ids = new HashSet<Guid>();
        return patch.All(fixture => ids.Add(fixture.Id) && fixture.Channels.All(channels.Add));
    }

    void RefreshPatch()
    {
        HashSet<Guid> cueSelection = Checked(cueTargets).ToHashSet();
        HashSet<Guid> audioSelection = Checked(musicTargets).ToHashSet();
        fixtureList.Items.Clear();
        cueTargets.Items.Clear();
        musicTargets.Items.Clear();
        foreach (Control control in monitor.Controls.Cast<Control>().ToArray()) control.Dispose();
        fixtureMonitors.Clear();
        foreach (Fixture fixture in fixtures)
        {
            fixtureList.Items.Add(fixture);
            cueTargets.Items.Add(fixture, cueSelection.Contains(fixture.Id) || fixtures.Count == 1);
            musicTargets.Items.Add(fixture, audioSelection.Contains(fixture.Id) || fixtures.Count == 1);
            var swatch = new Label { Text = fixture.Name, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleCenter,
                Size = new Size(76, 33), Margin = new Padding(3), BorderStyle = BorderStyle.FixedSingle };
            monitor.Controls.Add(swatch);
            fixtureMonitors.Add(fixture.Id, swatch);
        }
    }

    int SelectedCue => cueList.CurrentRow?.Index ?? -1;

    static Guid[] Checked(CheckedListBox list) => list.CheckedItems.Cast<Fixture>().Select(f => f.Id).ToArray();

    void LoadCue(Cue cue)
    {
        for (int i = 0; i < cueTargets.Items.Count; i++)
            cueTargets.SetItemChecked(i, cue.Targets.Contains(((Fixture)cueTargets.Items[i]).Id));
        SetCueColor(cue.Color);
        cueLevel.Value = cue.Level;
        cueFade.Value = cue.Fade;
        cueHold.Value = cue.Hold;
        cueCooldown.Value = cue.Cooldown;
    }

    void SetCueColor(Color color)
    {
        cueColor = color;
        cueColorButton.Text = $"Color  #{color.ToArgb() & 0xFFFFFF:X6}";
        ((ThemeButton)cueColorButton).Swatch = color;
    }

    static Color ReadableOn(Color color)
    {
        static double Linear(double value) => value <= .04045 ? value / 12.92 : Math.Pow((value + .055) / 1.055, 2.4);
        double luminance = .2126 * Linear(color.R / 255.0) + .7152 * Linear(color.G / 255.0) +
            .0722 * Linear(color.B / 255.0);
        return luminance > .179 ? Color.Black : Color.White;
    }

    void StoreCue(bool update)
    {
        int index = SelectedCue;
        if (update && index < 0) { Notice("Select a cue to update."); return; }
        Guid[] targets = Checked(cueTargets);
        if (targets.Length == 0) { Notice("Select at least one target fixture."); return; }
        var cue = new Cue(targets, cueColor.ToArgb(), (int)cueLevel.Value, (int)cueFade.Value,
            (int)cueHold.Value, (int)cueCooldown.Value);
        if (update) cues[index] = cue;
        else cues.Add(cue);
        documentChanged = true;
        RefreshCues(update ? index : cues.Count - 1);
    }

    void MoveCue(int direction)
    {
        int index = SelectedCue, target = index + direction;
        if (index < 0 || target < 0 || target >= cues.Count) return;
        (cues[index], cues[target]) = (cues[target], cues[index]);
        documentChanged = true;
        RefreshCues(target);
    }

    void RemoveCue()
    {
        int index = SelectedCue;
        if (index < 0) return;
        cues.RemoveAt(index);
        documentChanged = true;
        RefreshCues(Math.Min(index, cues.Count - 1));
    }

    void RefreshCues(int selected)
    {
        cueList.Rows.Clear();
        var names = fixtures.ToDictionary(fixture => fixture.Id, fixture => fixture.Name);
        for (int i = 0; i < cues.Count; i++)
        {
            Cue cue = cues[i];
            int row = cueList.Rows.Add(i + 1, string.Join(", ", cue.Targets.Select(id => names[id])),
                $"#{cue.Rgb & 0xFFFFFF:X6}", $"{cue.Level}%", $"{cue.Fade}", $"{cue.Hold}", $"{cue.Cooldown}");
            cueList.Rows[row].Cells[2].Style.BackColor = cue.Color;
            cueList.Rows[row].Cells[2].Style.ForeColor = ReadableOn(cue.Color);
        }
        if (selected >= 0)
        {
            cueList.CurrentCell = cueList.Rows[selected].Cells[0];
            LoadCue(cues[selected]);
        }
    }

    bool SaveShow()
    {
        using var dialog = new SaveFileDialog { Filter = "DMX Studio show (*.dmxshow)|*.dmxshow",
            FileName = Path.GetFileName(showPath) ?? "My show.dmxshow", AddExtension = true };
        if (dialog.ShowDialog(this) != DialogResult.OK) return false;
        try
        {
            string target = dialog.FileName;
            string temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                var document = new ShowDocument(fixtures, cues, loopShow.Checked);
                File.WriteAllText(temporary, JsonSerializer.Serialize(document, new JsonSerializerOptions { WriteIndented = true }));
                File.Move(temporary, target, true);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
            showPath = target;
            documentChanged = false;
            return true;
        }
        catch (Exception ex) { Notice("Couldn't save the show. " + ex.Message); return false; }
    }

    void OpenShow()
    {
        using var dialog = new OpenFileDialog { Filter = "DMX Studio show (*.dmxshow)|*.dmxshow", CheckFileExists = true };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        ShowDocument document;
        try
        {
            document = JsonSerializer.Deserialize<ShowDocument>(File.ReadAllText(dialog.FileName));
            if (document == null || !ValidPatch(document.Fixtures) || !ValidCues(document))
                throw new InvalidDataException("This file has invalid fixture or cue settings.");
        }
        catch (Exception ex) { Notice("Couldn't open the show. " + ex.Message); return; }

        if (!ConfirmShowChanges()) return;
        ExitDiagnostics();
        StopAutomation(OutputMode.Idle);
        fixtures.Clear();
        fixtures.AddRange(document.Fixtures);
        cues.Clear();
        cues.AddRange(document.Cues);
        loopShow.Checked = document.Loop;
        showPath = dialog.FileName;
        RefreshPatch();
        RefreshCues(cues.Count > 0 ? 0 : -1);
        UpdateFrame();
        documentChanged = false;
    }

    bool ConfirmShowChanges()
    {
        if (!documentChanged) return true;
        DialogResult choice = MessageBox.Show(this, "Save changes to the fixture patch and cue list?", "DMX Studio",
            MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
        return choice == DialogResult.No || (choice == DialogResult.Yes && SaveShow());
    }

    static bool ValidCues(ShowDocument document)
    {
        if (document.Cues == null) return false;
        var ids = document.Fixtures.Select(fixture => fixture.Id).ToHashSet();
        return document.Cues.All(cue => cue != null && cue.Targets?.Length > 0 &&
            cue.Targets.All(ids.Contains) && cue.Level is >= 0 and <= 100 && cue.Fade is >= 0 and <= 60000 &&
            cue.Hold is >= 50 and <= 600000 && cue.Cooldown is >= 0 and <= 600000 &&
            (uint)cue.Rgb >> 24 == 255);
    }

    void Notice(string message) => MessageBox.Show(this, message, "DMX Studio");

    void StartShow()
    {
        if (cues.Count == 0) { Notice("Add at least one cue to play the show."); return; }
        ExitDiagnostics();
        StopAutomation(OutputMode.Show);
        show = new ShowPlayback(cues, fixtures.ToDictionary(fixture => fixture.Id), loopShow.Checked);
        showStarted = Environment.TickCount64;
        automationTimer.Start();
        TickAutomation();
    }

    void StartMusic()
    {
        Guid[] targets = Checked(musicTargets);
        if (targets.Length == 0) { Notice("Select at least one fixture to follow the music."); return; }
        StopAutomation(OutputMode.Idle);
        ExitDiagnostics();
        try { music = new MusicInput(); }
        catch (Exception ex)
        {
            audioStatus.Text = "Couldn't start Windows playback capture. " + ex.Message;
            UpdateFrame();
            return;
        }
        outputMode = OutputMode.Music;
        activeMusicTargets = targets;
        averageBass = envelope = 0;
        paletteIndex = 0;
        travel = 0;
        lastBeat = Environment.TickCount64 - (long)beatCooldown.Value;
        audioStatus.Text = "Listening to the default Windows output.";
        automationTimer.Start();
        TickAutomation();
    }

    void ExitDiagnostics()
    {
        if (finding) ToggleFind();
        if (probeMode)
            OwnedForms.OfType<ProbeForm>().FirstOrDefault()?.Close();
        chkFlash.Checked = false;
    }

    void StopAutomation(OutputMode next)
    {
        automationTimer.Stop();
        show = null;
        if (music != null)
        {
            music.Dispose();
            music = null;
            musicMeter.Value = 0;
            musicMeter.Invalidate();
            audioStatus.Text = "Listening stopped. Fixture selection applies when you start.";
        }
        Array.Clear(automationFrame);
        outputMode = next;
    }

    void TickAutomation()
    {
        Array.Clear(automationFrame);
        long now = Environment.TickCount64;
        if (show != null)
        {
            if (show.Render(now - showStarted, automationFrame, out int index, out string phase))
                ShowStatus = $"Show  ·  Cue {index + 1}  ·  {phase}";
            else StopAutomation(OutputMode.Idle);
        }
        if (music != null)
        {
            if (music.Error is string error)
            {
                StopAutomation(OutputMode.Idle);
                audioStatus.Text = error;
            }
            else RenderMusic(now);
        }
        UpdateFrame();
    }

    void RenderMusic(long now)
    {
        var (level, bass) = music.GetLevels();
        double gain = (double)sensitivity.Value / 100;
        musicMeter.Value = (int)Math.Clamp(level * 280, 0, 100);
        musicMeter.Invalidate();
        averageBass += (bass - averageBass) * 0.045;
        if (bass * gain > Math.Max(.018, averageBass * 1.42) && now - lastBeat >= (long)beatCooldown.Value)
        {
            lastBeat = now;
            paletteIndex = (paletteIndex + 1) % (2 * activeMusicTargets.Length);
            envelope = Math.Clamp(bass * gain * 10, .45, 1);
        }
        envelope *= .90;
        int style = musicStyle.SelectedIndex;
        double audio = Math.Clamp(level * gain * 5, 0, 1);
        double low = Math.Clamp(bass * gain * 7, 0, 1);
        double intensity = style switch
        {
            1 or 4 => Math.Max(audio * .45, envelope),
            2 or 3 or 6 => audio,
            _ => low
        };
        travel = (travel + audio * .025) % 1;
        double limit = (double)ceiling.Value / 100;
        int targetIndex = 0;
        foreach (Fixture fixture in fixtures)
        {
            if (!activeMusicTargets.Contains(fixture.Id)) continue;
            bool chaseLight = targetIndex == paletteIndex % activeMusicTargets.Length;
            Color color = style switch
            {
                1 => partyColors[paletteIndex % 2],
                3 => Blend(partyColors[0], partyColors[1], (1 - Math.Cos(travel * 2 * Math.PI)) / 2),
                4 => activeMusicTargets.Length == 1 ? partyColors[paletteIndex % 2] : partyColors[chaseLight ? 1 : 0],
                5 => Blend(partyColors[0], partyColors[1], low),
                6 => Rainbow(travel + partyColors[1].GetHue() / 360.0 + targetIndex / (double)activeMusicTargets.Length),
                _ => partyColors[0]
            };
            double fill = style == 4 && !chaseLight ? .24 : 1;
            fixture.Write(automationFrame, color, intensity * limit * fill);
            targetIndex++;
        }
    }

    static Color Blend(Color from, Color to, double mix)
    {
        return Color.FromArgb((int)Math.Round(from.R + (to.R - from.R) * mix),
            (int)Math.Round(from.G + (to.G - from.G) * mix),
            (int)Math.Round(from.B + (to.B - from.B) * mix));
    }

    static readonly Color[] RainbowStops = { Color.Red, Color.Yellow, Color.Lime, Color.Cyan, Color.Blue, Color.Magenta };

    static Color Rainbow(double rotation)
    {
        double position = rotation % 1 * RainbowStops.Length;
        int index = (int)position;
        return Blend(RainbowStops[index], RainbowStops[(index + 1) % RainbowStops.Length], position - index);
    }

    void ToggleBlackout()
    {
        blackout = !blackout;
        blackoutButton.Text = blackout ? "Release blackout" : "Blackout  ·  F12";
        UpdateFrame();
    }

    void UpdateMonitor()
    {
        string mode = outputMode switch
        {
            OutputMode.Music => "Music  ·  Listening",
            OutputMode.Show => ShowStatus,
            OutputMode.Live => "Live  ·  Manual control",
            _ => "Output stopped"
        };
        string status = blackout ? "BLACKOUT  ·  " + mode :
            finding || probeMode ? "Live  ·  Channel diagnostics" : mode;
        bool manual = outputMode == OutputMode.Live && !finding && !probeMode;
        liveControlButton.Enabled = !manual;
        liveControlButton.Text = manual ? "Manual control active" : "Take live control";
        activity.ForeColor = blackout ? ErrorText : outputMode == OutputMode.Idle ? Muted : Accent;
        if (activity.Text != status) activity.Text = status;
        foreach (Fixture fixture in fixtures)
        {
            double scale = fixture.Dimmer == 0 ? 1 : frame[fixture.Dimmer] / 255.0;
            var color = Color.FromArgb((int)Math.Round(frame[fixture.Red] * scale),
                (int)Math.Round(frame[fixture.Green] * scale), (int)Math.Round(frame[fixture.Blue] * scale));
            Label swatch = fixtureMonitors[fixture.Id];
            if (swatch.BackColor == color) continue;
            swatch.BackColor = color;
            swatch.ForeColor = ReadableOn(color);
        }
    }

    string ShowStatus { get; set; }
}
