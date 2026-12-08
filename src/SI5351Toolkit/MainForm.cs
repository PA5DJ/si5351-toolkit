using System.Globalization;

namespace SI5351Toolkit;

/// <summary>
/// The main window: connection bar, tabs for every function of the Si5351, a status bar.
/// The layout is built here in code (no designer file); the tab pages are in MainForm.Pages.cs.
/// </summary>
public sealed partial class MainForm : Form
{
    public const string Version = "1.0.0";
    public const string AppName = "SI5351 Toolkit";

    private readonly SerialLink link = new();
    private readonly AppSettings settings = AppSettings.Load();
    private readonly ToolTip tip = new() { AutoPopDelay = 15000 };
    private readonly System.Windows.Forms.Timer pollTimer = new() { Interval = 1000 };
    private readonly System.Windows.Forms.Timer saveTimer = new() { Interval = 2000 };

    private ComboBox cbPort;
    private Button btnConnect;
    private Label lblFirmware;
    private TabControl tabs;
    private StatusStrip status;
    private ToolStripStatusLabel stConn;
    private ToolStripStatusLabel stMsg;

    private bool loadingUi;
    private bool polling;

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public MainForm()
    {
        Text = $"{AppName} v{Version}";
        Icon = Program.AppIcon();
        Font = new Font("Segoe UI", 9f);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(1000, 640);
        Size = new Size(settings.Width > 0 ? settings.Width : 1220, settings.Height > 0 ? settings.Height : 760);

        // Docking goes from the last control added to the first: the tabs (Fill) first in the list
        BuildTabs();
        BuildConnectionBar();
        BuildMenu();
        BuildStatusBar();

        link.Traffic += (dir, text) => BeginUi(() => LogLine(dir, text));
        link.Unsolicited += line => BeginUi(() => OnUnsolicited(line));
        link.Lost += () => BeginUi(() => { if (link.IsOpen) return; SetConnected(false, "Connection lost"); });
        pollTimer.Tick += async (_, _) => await PollStatus();
        saveTimer.Tick += async (_, _) =>
        {
            saveTimer.Stop();
            if (sweepCts != null) return;
            if (await Send("SAVE")) Msg("Settings stored in the Nano (it starts with them on its own)");
        };

        RefreshPorts();
        SetConnected(false, "Not connected");
        LoadProfileToUi(new Profile { Variant = settings.Variant, Outputs = settings.Outputs });
    }

    // ------------------------------------------------------------------------------------
    //  Window frame
    // ------------------------------------------------------------------------------------

    private void BuildMenu()
    {
        var menu = new MenuStrip();
        var file = new ToolStripMenuItem("&File");
        file.DropDownItems.Add("&Open profile...", null, async (_, _) => await OpenProfile());
        file.DropDownItems.Add("&Save profile...", null, (_, _) => SaveProfile());
        file.DropDownItems.Add(new ToolStripSeparator());
        file.DropDownItems.Add("E&xit", null, (_, _) => Close());

        var dev = new ToolStripMenuItem("&Device");
        dev.DropDownItems.Add("&Read settings from Nano", null, async (_, _) => await ReadBack());
        dev.DropDownItems.Add("&Write all settings to Nano", null, async (_, _) => await WriteAll());
        dev.DropDownItems.Add(new ToolStripSeparator());
        dev.DropDownItems.Add("&Save to EEPROM (power-up settings)", null, async (_, _) => await Send("SAVE"));
        dev.DropDownItems.Add("&Load from EEPROM", null, async (_, _) => { if (await Send("LOAD")) await ReadBack(); });
        dev.DropDownItems.Add(new ToolStripSeparator());
        dev.DropDownItems.Add("&Firmware command list", null, async (_, _) => await ShowFirmwareHelp());

        var help = new ToolStripMenuItem("&Help");
        help.DropDownItems.Add("&About", null, (_, _) => ShowAbout());

        menu.Items.AddRange(new ToolStripItem[] { file, dev, help });
        MainMenuStrip = menu;
        Controls.Add(menu);
    }

    private void BuildConnectionBar()
    {
        var bar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            Padding = new Padding(6, 4, 6, 2),
            WrapContents = false,
        };
        bar.Controls.Add(Lbl("Port:"));
        cbPort = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110 };
        bar.Controls.Add(cbPort);
        var refresh = new Button { Text = "Refresh", AutoSize = true };
        refresh.Click += (_, _) => RefreshPorts();
        bar.Controls.Add(refresh);
        btnConnect = new Button { Text = "Connect", Width = 100 };
        btnConnect.Click += async (_, _) => await ToggleConnection();
        bar.Controls.Add(btnConnect);
        bar.Controls.Add(Lbl($"{SerialLink.Baud} baud"));
        lblFirmware = new Label { AutoSize = true, Anchor = AnchorStyles.Left, Padding = new Padding(16, 6, 0, 0), ForeColor = Color.DimGray };
        bar.Controls.Add(lblFirmware);
        Controls.Add(bar);
    }

    private void BuildStatusBar()
    {
        status = new StatusStrip();
        stConn = new ToolStripStatusLabel { Width = 220, AutoSize = false, TextAlign = ContentAlignment.MiddleLeft };
        stMsg = new ToolStripStatusLabel { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
        status.Items.AddRange(new ToolStripItem[] { stConn, stMsg });
        Controls.Add(status);
    }

    private void BuildTabs()
    {
        tabs = new TabControl { Dock = DockStyle.Fill, Padding = new Point(12, 4) };
        tabs.TabPages.Add(BuildFrequenciesPage());
        tabs.TabPages.Add(BuildParametersPage());
        tabs.TabPages.Add(BuildPllPage());
        tabs.TabPages.Add(BuildPhasePage());
        tabs.TabPages.Add(BuildStatusPage());
        tabs.TabPages.Add(BuildRegistersPage());
        tabs.TabPages.Add(BuildMemoryPage());
        tabs.TabPages.Add(BuildTerminalPage());
        Controls.Add(tabs);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        pollTimer.Stop();
        saveTimer.Stop();
        settings.Port = cbPort.SelectedItem as string ?? settings.Port;
        if (WindowState == FormWindowState.Normal)
        {
            settings.Width = Width;
            settings.Height = Height;
        }
        settings.Save();
        link.Dispose();
        base.OnFormClosing(e);
    }

    // ------------------------------------------------------------------------------------
    //  Connection
    // ------------------------------------------------------------------------------------

    private void RefreshPorts()
    {
        var current = cbPort.SelectedItem as string ?? settings.Port;
        cbPort.Items.Clear();
        cbPort.Items.AddRange(SerialLink.Ports());
        if (cbPort.Items.Contains(current)) cbPort.SelectedItem = current;
        else if (cbPort.Items.Count > 0) cbPort.SelectedIndex = cbPort.Items.Count - 1;
    }

    private async Task ToggleConnection()
    {
        if (link.IsOpen)
        {
            pollTimer.Stop();
            link.Close();
            SetConnected(false, "Disconnected");
            return;
        }
        if (cbPort.SelectedItem is not string port)
        {
            Msg("Choose a COM port first", true);
            return;
        }
        btnConnect.Enabled = false;
        Msg($"Opening {port} - the Nano restarts, one moment...");
        try
        {
            await link.OpenAsync(port);
        }
        catch (Exception ex)
        {
            btnConnect.Enabled = true;
            Msg($"Cannot open {port}: {ex.Message}", true);
            return;
        }
        btnConnect.Enabled = true;

        var id = await link.SendAsync("ID?");
        var idLine = id.Data.FirstOrDefault(l => l.StartsWith("ID ", StringComparison.Ordinal));
        if (!id.Ok || idLine == null)
        {
            link.Close();
            SetConnected(false, "No SI5351 Toolkit firmware on " + port);
            Msg($"{port} does not answer as SI5351 Toolkit firmware ({id.Final})", true);
            return;
        }
        settings.Port = port;
        settings.Save();

        var t = idLine.Split(' ');
        bool found = t.Length >= 4 && t[3] == "1";
        lblFirmware.Text = $"Firmware: {(t.Length > 2 ? t[1] + " v" + t[2] : idLine)}   Si5351: {(found ? "found" : "NOT FOUND on I2C 0x60")}";
        lblFirmware.ForeColor = found ? Color.DarkGreen : Color.Firebrick;
        SetConnected(true, $"Connected to {port}");
        await ReadBack();
        if (chkPoll.Checked) pollTimer.Start();
        await PollStatus();
    }

    private void SetConnected(bool on, string text)
    {
        btnConnect.Text = on ? "Disconnect" : "Connect";
        cbPort.Enabled = !on;
        stConn.Text = text;
        stConn.ForeColor = on ? Color.DarkGreen : Color.DimGray;
        if (!on)
        {
            lblFirmware.Text = "";
            pollTimer.Stop();
        }
    }

    private void OnUnsolicited(string line)
    {
        if (line.StartsWith("READY", StringComparison.Ordinal))
            Msg("The Nano restarted (" + line + ")");
    }

    // ------------------------------------------------------------------------------------
    //  Sending
    // ------------------------------------------------------------------------------------

    /// <summary>Sends one command; shows an error in the status bar. True when the Nano said OK.</summary>
    private async Task<bool> Send(string cmd)
    {
        var r = await SendRaw(cmd);
        if (r.Ok && ChangesChip(cmd) && chkAutoSave.Checked && sweepCts == null)
        {
            // one SAVE after a quiet moment, not one per click: the EEPROM lasts ~100,000 writes
            saveTimer.Stop();
            saveTimer.Start();
        }
        return r.Ok;
    }

    /// <summary>Commands that change the settings the Nano keeps (and so are worth storing).</summary>
    private static bool ChangesChip(string cmd)
    {
        var word = cmd.Split(' ')[0].ToUpperInvariant();
        return word is "INIT" or "RESET" or "FREQ" or "FREQM" or "PLL" or "PLLIN" or "MSSRC" or "OE" or "DRV" or "INV"
            or "PWR" or "DIS" or "SRC" or "INT" or "PHASE" or "FANOUT" or "CORR" or "REF" or "VCXO" or "SS";
    }

    private async Task<Response> SendRaw(string cmd, int timeoutMs = 3000)
    {
        if (!link.IsOpen)
        {
            Msg("Not connected", true);
            return Response.Fail("NOT CONNECTED");
        }
        var r = await link.SendAsync(cmd, timeoutMs);
        if (r.Ok) Msg(cmd + "  -  OK");
        else Msg($"{cmd}  -  {Explain(r.Error)}", true);
        return r;
    }

    private static string Explain(string err) => err switch
    {
        "NODEV" => "no Si5351 found on the I2C bus (check wiring, then Initialise)",
        "FREQ" => "frequency out of range for this output / PLL",
        "ARGS" => "missing value",
        "VALUE" => "value out of range",
        "CLK" => "this output does not support it",
        "NOCFG" => "no valid configuration in EEPROM",
        "SS" => "spread spectrum cannot be set (reference frequency too low)",
        "VCXO" => "VCXO cannot be set (reference not usable)",
        "TIMEOUT" => "no answer from the Nano",
        _ => err,
    };

    private void Msg(string text, bool error = false)
    {
        stMsg.Text = text;
        stMsg.ForeColor = error ? Color.Firebrick : SystemColors.ControlText;
    }

    private void BeginUi(Action a)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(a); } catch (ObjectDisposedException) { } catch (InvalidOperationException) { }
    }

    // ------------------------------------------------------------------------------------
    //  Whole configuration: read back, write all, profiles
    // ------------------------------------------------------------------------------------

    private async Task ReadBack()
    {
        var r = await SendRaw("CFG?");
        if (!r.Ok) return;
        var p = CollectProfile();
        p.ReadFirmwareConfig(r);
        LoadProfileToUi(p);
        var pllf = r.Data.FirstOrDefault(l => l.StartsWith("PLLF ", StringComparison.Ordinal));
        if (pllf != null)
        {
            var t = pllf.Split(' ');
            if (t.Length >= 3 && long.TryParse(t[1], out var a) && long.TryParse(t[2], out var b))
            {
                lblPllActual[0].Text = "Now: " + Freq.Pretty(a);
                lblPllActual[1].Text = "Now: " + Freq.Pretty(b);
            }
        }
        Msg("Settings read from the Nano");
    }

    private async Task WriteAll()
    {
        if (!link.IsOpen) { Msg("Not connected", true); return; }
        var p = CollectProfile();
        var cmds = p.ToCommands();
        int fails = 0;
        UseWaitCursor = true;
        try
        {
            foreach (var c in cmds)
            {
                var r = await link.SendAsync(c);
                if (!r.Ok)
                {
                    fails++;
                    LogLine("!", $"{c}: {Explain(r.Error)}");
                }
            }
        }
        finally
        {
            UseWaitCursor = false;
        }
        await ReadBack();
        if (fails == 0) Msg($"All settings written ({cmds.Count} commands)");
        else Msg($"Written, but {fails} of {cmds.Count} commands failed - see the Terminal tab", true);
    }

    private async Task OpenProfile()
    {
        using var dlg = new OpenFileDialog
        {
            Filter = "SI5351 profile (*.si5351.json)|*.si5351.json|JSON (*.json)|*.json|All files (*.*)|*.*",
            InitialDirectory = ProfileFolder(),
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            var p = Profile.FromJson(File.ReadAllText(dlg.FileName));
            settings.LastProfileFolder = Path.GetDirectoryName(dlg.FileName) ?? "";
            LoadProfileToUi(p);
            Msg("Profile opened: " + Path.GetFileName(dlg.FileName));
            if (link.IsOpen &&
                MessageBox.Show(this, "Write this profile to the Nano now?", AppName,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                await WriteAll();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Cannot read the profile: " + ex.Message, AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void SaveProfile()
    {
        using var dlg = new SaveFileDialog
        {
            Filter = "SI5351 profile (*.si5351.json)|*.si5351.json",
            InitialDirectory = ProfileFolder(),
            FileName = "profile.si5351.json",
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            File.WriteAllText(dlg.FileName, CollectProfile().ToJson());
            settings.LastProfileFolder = Path.GetDirectoryName(dlg.FileName) ?? "";
            Msg("Profile saved: " + Path.GetFileName(dlg.FileName));
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Cannot save the profile: " + ex.Message, AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private string ProfileFolder()
    {
        if (Directory.Exists(settings.LastProfileFolder)) return settings.LastProfileFolder;
        return Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
    }

    private async Task ShowFirmwareHelp()
    {
        var r = await SendRaw("HELP");
        if (!r.Ok) return;
        MessageBox.Show(this, string.Join(Environment.NewLine, r.Data.Select(l => l.TrimStart('#', ' '))),
            "Firmware commands", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private void ShowAbout()
    {
        using var about = new AboutForm();
        about.ShowDialog(this);
    }

    // ------------------------------------------------------------------------------------
    //  Small layout helpers
    // ------------------------------------------------------------------------------------

    private static Label Lbl(string text) =>
        new() { Text = text, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 7, 3, 3) };

    private static GroupBox Group(string title, out TableLayoutPanel grid, int columns = 2)
    {
        var g = new GroupBox
        {
            Text = title,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(8, 6, 8, 8),
            Margin = new Padding(6),
        };
        grid = new TableLayoutPanel
        {
            ColumnCount = columns,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
        };
        g.Controls.Add(grid);
        return g;
    }

    private static void Row(TableLayoutPanel grid, string label, params Control[] controls)
    {
        var flow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        foreach (var c in controls) flow.Controls.Add(c);
        grid.Controls.Add(Lbl(label));
        grid.Controls.Add(flow);
    }

    private static Button Btn(string text, EventHandler click)
    {
        var b = new Button { Text = text, AutoSize = true, MinimumSize = new Size(80, 0) };
        b.Click += click;
        return b;
    }

    private static NumericUpDown Num(decimal min, decimal max, decimal value, int decimals = 0, int width = 90) =>
        new()
        {
            Minimum = min,
            Maximum = max,
            Value = value,
            DecimalPlaces = decimals,
            Width = width,
            TextAlign = HorizontalAlignment.Right,
            ThousandsSeparator = false,
            Increment = decimals == 0 ? 1 : (decimal)Math.Pow(10, -decimals),
        };

    private static ComboBox Combo(int width, params string[] items)
    {
        var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = width };
        c.Items.AddRange(items);
        if (items.Length > 0) c.SelectedIndex = 0;
        return c;
    }
}
