using System.Text;

namespace SI5351Toolkit;

/// <summary>The tab pages of the main window.</summary>
public sealed partial class MainForm
{
    // Outputs page
    private ComboBox cbVariant, cbOutputs, cbLoad, cbStep;
    private TextBox tbXtal;
    private NumericUpDown nudCorr;
    private readonly ClockRow[] rows = new ClockRow[8];

    // PLL / reference page
    private readonly TextBox[] tbPll = new TextBox[2];
    private readonly ComboBox[] cbPllIn = new ComboBox[2];
    private readonly Label[] lblPllActual = new Label[2];
    private TextBox tbClkin;
    private NumericUpDown nudClkinCorr;
    private CheckBox chkFanClkin, chkFanXo, chkFanMs;
    private GroupBox grpVcxo, grpClkin;
    private TextBox tbVcxoPll;
    private NumericUpDown nudVcxoPpm;
    private ComboBox cbSsMode;
    private NumericUpDown nudSsAmount;
    private TextBox tbCalTarget, tbCalMeasured;
    private Label lblCalResult;

    // Phase page
    private ComboBox cbPhA, cbPhB, cbPhPll;
    private TextBox tbPhFreq;
    private NumericUpDown nudPhDeg;
    private Label lblPhPlan;

    // Status page
    private readonly Dictionary<string, Label> flagLabels = new();
    private CheckBox chkPoll;
    private ListBox lbScan;

    // Registers page
    private DataGridView gridRegs;
    private NumericUpDown nudReg, nudRegVal;

    // Memory page
    private CheckBox chkAutoload;
    private CheckBox chkAutoSave;

    // Terminal page
    private TextBox tbLog, tbCmd;
    private CheckBox chkLogTraffic;

    private static readonly long[] Steps = { 1, 1_000, 10_000, 100_000, 1_000_000, 10_000_000, 100_000_000, 1_000_000_000 };
    private static readonly string[] StepNames = { "0.01 Hz", "10 Hz", "100 Hz", "1 kHz", "10 kHz", "100 kHz", "1 MHz", "10 MHz" };

    // ====================================================================================
    //  Frequencies (simple) and Parameters (the rest per output)
    // ====================================================================================

    private TabPage BuildFrequenciesPage()
    {
        var page = new TabPage("Frequencies") { Padding = new Padding(8) };

        // create the rows here: both the Frequencies and the Parameters grid take their controls
        for (int i = 0; i < 8; i++)
            rows[i] = new ClockRow(i, Send, tip) { StepSize = () => Steps[cbStep.SelectedIndex] };

        var grid = new TableLayoutPanel
        {
            ColumnCount = ClockRow.FreqHeaders.Length,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(4),
            Dock = DockStyle.Fill,
        };
        foreach (var h in ClockRow.FreqHeaders)
            grid.Controls.Add(new Label { Text = h, AutoSize = true, Font = new Font(Font, FontStyle.Bold), Anchor = AnchorStyles.Left, Margin = new Padding(3, 3, 3, 6) });
        foreach (var r in rows)
            foreach (var c in r.FreqControls)
            {
                c.Margin = new Padding(4, 5, 4, 5);
                grid.Controls.Add(c);
            }
        var gOut = new GroupBox { Text = "Outputs", AutoSize = true, Padding = new Padding(8), Margin = new Padding(6) };
        gOut.Controls.Add(grid);

        var gTune = Group("Tuning", out var g, 2);
        cbStep = Combo(90, StepNames);
        cbStep.SelectedIndex = Math.Clamp(settings.StepIndex, 0, StepNames.Length - 1);
        cbStep.SelectedIndexChanged += (_, _) => settings.StepIndex = cbStep.SelectedIndex;
        tip.SetToolTip(cbStep, "Step for the mouse wheel and the Up / Down keys in a frequency box");
        Row(g, "Step:", cbStep);
        Row(g, "", Btn("All on", async (_, _) => await AllOutputs(true)), Btn("All off", async (_, _) => await AllOutputs(false)));
        Row(g, "", Btn("Read from Nano", async (_, _) => await ReadBack()), Btn("Write all", async (_, _) => await WriteAll()));
        var save = Btn("Save to Nano", async (_, _) =>
        {
            saveTimer.Stop();
            if (await Send("SAVE")) Msg("Settings stored in the Nano (it starts with them on its own)");
        });
        save.Font = new Font(Font, FontStyle.Bold);
        tip.SetToolTip(save, "Store every setting in the Nano's EEPROM: at power-up it sets the Si5351 up again by itself, without a PC");
        chkAutoSave = new CheckBox { Text = "Save every change", AutoSize = true, Checked = settings.AutoSave, Margin = new Padding(8, 7, 3, 3) };
        chkAutoSave.CheckedChanged += (_, _) => settings.AutoSave = chkAutoSave.Checked;
        tip.SetToolTip(chkAutoSave, "Store the settings in the Nano 2 seconds after the last change (not during a sweep)");
        Row(g, "Stand-alone:", save, chkAutoSave);
        var hint = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(330, 0),
            ForeColor = Color.DimGray,
            Margin = new Padding(3, 8, 3, 3),
            Text = "Type a frequency (14.074, 455k, 10 MHz) and press Enter or Set. Mouse wheel / Up / Down tune by the step. " +
                   "CLK0-5: 4 kHz .. 200 MHz, CLK6-7: up to 150 MHz.",
        };
        g.Controls.Add(hint);
        g.SetColumnSpan(hint, 2);

        var left = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        left.Controls.Add(gOut);
        var right = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        right.Controls.Add(gTune);
        right.Controls.Add(BuildSweepGroup());

        var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true };
        flow.Controls.Add(left);
        flow.Controls.Add(right);
        page.Controls.Add(flow);
        return page;
    }

    private TabPage BuildParametersPage()
    {
        var page = new TabPage("Parameters") { Padding = new Padding(6) };
        var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true };

        var gDev = Group("Chip", out var g, 2);
        cbVariant = Combo(260, "Si5351A - crystal", "Si5351B - crystal + VCXO", "Si5351C - crystal + CLKIN");
        cbOutputs = Combo(60, "3", "4", "6", "8");
        cbVariant.SelectedIndexChanged += (_, _) => { if (!loadingUi) { settings.Variant = (ChipVariant)cbVariant.SelectedIndex; ApplyVariant(); } };
        cbOutputs.SelectedIndexChanged += (_, _) => { if (!loadingUi) { settings.Outputs = OutputsShown(); ApplyVariant(); } };
        Row(g, "Chip:", cbVariant, Lbl("Outputs:"), cbOutputs);
        tbXtal = new TextBox { Width = 90, Text = "25", TextAlign = HorizontalAlignment.Right };
        cbLoad = Combo(70, "6 pF", "8 pF", "10 pF");
        cbLoad.SelectedIndex = 1;
        Row(g, "Crystal / XO:", tbXtal, Lbl("MHz    Load:"), cbLoad);
        nudCorr = Num(-10_000_000, 10_000_000, 0, 0, 100);
        Row(g, "Correction:", nudCorr, Lbl("ppb"),
            Btn("Initialise", async (_, _) => await InitChip()),
            Btn("Reset chip", async (_, _) => { if (await Send("RESET")) await ReadBack(); }));
        tip.SetToolTip(tbXtal, "Frequency of the crystal or reference oscillator on XA/XB (usually 25 or 27 MHz)");
        tip.SetToolTip(nudCorr, "Crystal correction in parts per billion (see Calibration on the PLL tab)");
        top.Controls.Add(gDev);

        var grid = new TableLayoutPanel
        {
            ColumnCount = ClockRow.ParamHeaders.Length,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(4),
            Dock = DockStyle.Fill,
        };
        foreach (var h in ClockRow.ParamHeaders)
            grid.Controls.Add(new Label { Text = h, AutoSize = true, Font = new Font(Font, FontStyle.Bold), Anchor = AnchorStyles.Left, Margin = new Padding(3, 3, 3, 6) });
        foreach (var r in rows)
            foreach (var c in r.ParamControls) grid.Controls.Add(c);
        var gOut = new GroupBox { Text = "Per output", Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(6) };
        gOut.Controls.Add(grid);

        var hint = new Label
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ForeColor = Color.DimGray,
            Padding = new Padding(6, 6, 6, 0),
            Text = "Every change is sent at once. Outputs on one PLL share its VCO frequency: above 100 MHz an output takes a PLL " +
                   "of its own. Phase needs a fixed PLL - use the Phase tab.",
        };

        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        scroll.Controls.Add(hint);
        scroll.Controls.Add(gOut);
        scroll.Controls.Add(top);
        page.Controls.Add(scroll);
        return page;
    }

    // ------------------------------------------------------------------------------------
    //  Sweep (done by the PC: one FREQ command per step)
    // ------------------------------------------------------------------------------------

    private ComboBox cbSwClk, cbSwMode;
    private TextBox tbSwStart, tbSwStop, tbSwStep;
    private NumericUpDown nudSwDwell;
    private Button btnSweep;
    private Label lblSwNow;
    private ProgressBar pbSweep;
    private CancellationTokenSource? sweepCts;

    private GroupBox BuildSweepGroup()
    {
        var gs = Group("Sweep", out var g, 2);
        cbSwClk = Combo(80, Enumerable.Range(0, 8).Select(i => "CLK" + i).ToArray());
        Row(g, "Output:", cbSwClk);
        tbSwStart = new TextBox { Width = 110, TextAlign = HorizontalAlignment.Right, Text = "7.000" };
        tbSwStop = new TextBox { Width = 110, TextAlign = HorizontalAlignment.Right, Text = "7.200" };
        tbSwStep = new TextBox { Width = 110, TextAlign = HorizontalAlignment.Right, Text = "1" };
        Row(g, "Start:", tbSwStart, Lbl("MHz"));
        Row(g, "Stop:", tbSwStop, Lbl("MHz"));
        Row(g, "Step:", tbSwStep, Lbl("kHz"));
        nudSwDwell = Num(5, 600_000, 50, 0, 90);
        Row(g, "Dwell:", nudSwDwell, Lbl("ms per step"));
        cbSwMode = Combo(170, "Once (start -> stop)", "Repeat (saw tooth)", "Up and down (triangle)");
        Row(g, "Mode:", cbSwMode);
        btnSweep = new Button { Text = "Start sweep", AutoSize = true, MinimumSize = new Size(120, 32) };
        btnSweep.Click += async (_, _) => await ToggleSweep();
        lblSwNow = new Label { AutoSize = true, Font = new Font("Consolas", 12f), Margin = new Padding(10, 6, 3, 3) };
        Row(g, "", btnSweep, lblSwNow);
        pbSweep = new ProgressBar { Width = 300, Height = 14, Maximum = 1000 };
        Row(g, "", pbSweep);
        tip.SetToolTip(tbSwStep, "Step in kHz (units allowed: 100 Hz, 0.5k, 1 MHz). Stop may be lower than start: then it sweeps down.");
        tip.SetToolTip(nudSwDwell, "Time on each frequency. One step takes a few ms over USB, so below ~10 ms the steps get uneven.");
        return gs;
    }

    private async Task ToggleSweep()
    {
        if (sweepCts != null)
        {
            sweepCts.Cancel();
            return;
        }
        if (!link.IsOpen) { Msg("Not connected", true); return; }
        if (!TryMHz(tbSwStart.Text, out var start) || !TryMHz(tbSwStop.Text, out var stop) ||
            !Freq.TryParse(tbSwStep.Text, 1, out var step) || step <= 0 || start <= 0 || stop <= 0 || start == stop)
        {
            Msg("Sweep: type a start, a stop (different) and a step above 0", true);
            return;
        }
        int clk = cbSwClk.SelectedIndex;
        long span = Math.Abs(stop - start);
        long count = span / step;
        if (count > 10_000_000) { Msg("Sweep: too many steps - make the step larger", true); return; }
        int dir = stop > start ? 1 : -1;
        int mode = cbSwMode.SelectedIndex;
        int dwell = (int)nudSwDwell.Value;

        sweepCts = new CancellationTokenSource();
        var ct = sweepCts.Token;
        btnSweep.Text = "Stop sweep";
        if (!await Send($"OE {clk} 1")) { EndSweep(); return; }
        rows[clk].Enabled.Checked = true;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        long nextAt = 0;
        int lastUi = -1000;
        try
        {
            bool up = true;
            do
            {
                for (long k = 0; k <= count && !ct.IsCancellationRequested; k++)
                {
                    long idx = up ? k : count - k;
                    if (mode == 2 && !up && k == 0) continue;           // do not repeat the turning point
                    long f = start + dir * Math.Min(idx * step, span);
                    var r = await link.SendAsync($"FREQ {clk} {f}", 2000);
                    if (!r.Ok)
                    {
                        Msg($"Sweep stopped at {Freq.Pretty(f)}: {Explain(r.Error)}", true);
                        return;
                    }
                    if (sw.ElapsedMilliseconds - lastUi > 60 || k == count)
                    {
                        lastUi = (int)sw.ElapsedMilliseconds;
                        lblSwNow.Text = Freq.Pretty(f);
                        pbSweep.Value = (int)(count == 0 ? 1000 : idx * 1000 / count);
                        rows[clk].ShowFrequency(f);
                    }
                    nextAt += dwell;
                    var wait = nextAt - sw.ElapsedMilliseconds;
                    if (wait > 0) await Task.Delay((int)wait, ct).ContinueWith(_ => { });
                    else if (wait < -500) nextAt = sw.ElapsedMilliseconds;   // fell behind: do not rush to catch up
                }
                if (mode == 2) up = !up;
            } while (mode != 0 && !ct.IsCancellationRequested);
            Msg(ct.IsCancellationRequested ? "Sweep stopped" : "Sweep done");
        }
        finally
        {
            EndSweep();
        }
    }

    private void EndSweep()
    {
        sweepCts?.Dispose();
        sweepCts = null;
        btnSweep.Text = "Start sweep";
    }

    private int OutputsShown() => cbOutputs.SelectedIndex switch { 0 => 3, 1 => 4, 2 => 6, _ => 8 };

    private void ApplyVariant()
    {
        int n = OutputsShown();
        for (int i = 0; i < 8; i++) rows[i].SetVisible(i < n);
        var v = (ChipVariant)Math.Max(0, cbVariant.SelectedIndex);
        grpVcxo.Enabled = v == ChipVariant.B;
        grpClkin.Enabled = v == ChipVariant.C;
        cbPllIn[0].Enabled = cbPllIn[1].Enabled = v == ChipVariant.C;
        chkFanClkin.Enabled = v == ChipVariant.C;
        var phaseClocks = Enumerable.Range(0, Math.Min(n, 6)).Select(i => "CLK" + i).ToArray();
        FillCombo(cbPhA, phaseClocks, 0);
        FillCombo(cbPhB, phaseClocks, Math.Min(1, phaseClocks.Length - 1));
        if (cbPhB.SelectedIndex == cbPhA.SelectedIndex && phaseClocks.Length > 1)
            cbPhB.SelectedIndex = (cbPhA.SelectedIndex + 1) % phaseClocks.Length;
    }

    private static void FillCombo(ComboBox c, string[] items, int defaultIndex)
    {
        int keep = c.SelectedIndex;
        c.Items.Clear();
        c.Items.AddRange(items);
        c.SelectedIndex = keep >= 0 && keep < items.Length ? keep : defaultIndex;
    }

    private async Task InitChip()
    {
        if (!TryMHz(tbXtal.Text, out var xtalCenti) || xtalCenti < 1_000_000_00 || xtalCenti > 100_000_000_00)
        {
            Msg("Crystal frequency: 10 .. 100 MHz (8 .. 30 MHz crystal, up to 100 MHz with an oscillator)", true);
            return;
        }
        if (await Send($"INIT {cbLoad.SelectedIndex + 1} {xtalCenti / 100} {(int)nudCorr.Value}"))
            await ReadBack();
    }

    private async Task AllOutputs(bool on)
    {
        for (int i = 0; i < OutputsShown(); i++)
        {
            rows[i].Enabled.Checked = on;   // sends OE through the row
        }
        await Task.CompletedTask;
    }

    /// <summary>A frequency typed in MHz (units in the text are allowed).</summary>
    private static bool TryMHz(string text, out long centiHz) => Freq.TryParse(text, 2, out centiHz);

    // ====================================================================================
    //  PLL / reference
    // ====================================================================================

    private TabPage BuildPllPage()
    {
        var page = new TabPage("PLL / Reference") { Padding = new Padding(6), AutoScroll = true };
        var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, FlowDirection = FlowDirection.LeftToRight };

        for (int p = 0; p < 2; p++)
        {
            int pll = p;
            string name = p == 0 ? "A" : "B";
            var gp = Group($"PLL {name}", out var g);
            tbPll[p] = new TextBox { Width = 110, TextAlign = HorizontalAlignment.Right, Text = "800" };
            Row(g, "VCO frequency:", tbPll[p], Lbl("MHz  (600 .. 900)"));
            Row(g, "",
                Btn("Set PLL", async (_, _) =>
                {
                    if (!TryMHz(tbPll[pll].Text, out var f) || f < 600_000_000_00 || f > 900_000_000_00)
                    {
                        Msg("PLL frequency: 600 .. 900 MHz", true);
                        return;
                    }
                    if (await Send($"PLL {name} {f}")) await ReadBack();
                }),
                Btn("Reset PLL", async (_, _) => await Send($"PLLRST {name}")));
            cbPllIn[p] = Combo(150, "Crystal (XTAL)", "CLKIN (Si5351C)");
            cbPllIn[p].SelectedIndexChanged += async (_, _) =>
            {
                if (!loadingUi) await Send($"PLLIN {name} {cbPllIn[pll].SelectedIndex}");
            };
            Row(g, "Reference:", cbPllIn[p]);
            lblPllActual[p] = new Label { AutoSize = true, ForeColor = Color.DimGray, Margin = new Padding(3, 6, 3, 3) };
            Row(g, "", lblPllActual[p]);
            tip.SetToolTip(tbPll[p], "Fix the PLL frequency. Outputs on this PLL keep their frequency (their dividers are recalculated).\r\n" +
                                     "A fixed PLL is needed for phase offsets and gives integer dividers (Phase tab).");
            flow.Controls.Add(gp);
        }

        grpClkin = Group("CLKIN input (Si5351C)", out var gc);
        tbClkin = new TextBox { Width = 110, TextAlign = HorizontalAlignment.Right, Text = "10" };
        Row(gc, "CLKIN frequency:", tbClkin, Lbl("MHz  (up to 100, divided down automatically)"));
        nudClkinCorr = Num(-10_000_000, 10_000_000, 0, 0, 100);
        Row(gc, "Correction:", nudClkinCorr, Lbl("ppb"));
        Row(gc, "", Btn("Apply", async (_, _) =>
        {
            if (!TryMHz(tbClkin.Text, out var f) || f <= 0 || f > 100_000_000_00) { Msg("CLKIN: 0 .. 100 MHz", true); return; }
            if (await Send($"REF 1 {f / 100}") && await Send($"CORR {(int)nudClkinCorr.Value} 1")) await ReadBack();
        }));
        flow.Controls.Add(grpClkin);

        var gf = Group("Fanout", out var gfo);
        chkFanClkin = new CheckBox { Text = "CLKIN fanout", AutoSize = true, Checked = true };
        chkFanXo = new CheckBox { Text = "XO fanout", AutoSize = true, Checked = true };
        chkFanMs = new CheckBox { Text = "Multisynth fanout", AutoSize = true, Checked = true };
        chkFanClkin.CheckedChanged += async (_, _) => { if (!loadingUi) await Send($"FANOUT 0 {(chkFanClkin.Checked ? 1 : 0)}"); };
        chkFanXo.CheckedChanged += async (_, _) => { if (!loadingUi) await Send($"FANOUT 1 {(chkFanXo.Checked ? 1 : 0)}"); };
        chkFanMs.CheckedChanged += async (_, _) => { if (!loadingUi) await Send($"FANOUT 2 {(chkFanMs.Checked ? 1 : 0)}"); };
        Row(gfo, "", chkFanClkin);
        Row(gfo, "", chkFanXo);
        Row(gfo, "", chkFanMs);
        tip.SetToolTip(chkFanXo, "Needed when an output takes XTAL as its source");
        tip.SetToolTip(chkFanClkin, "Needed when an output takes CLKIN as its source");
        tip.SetToolTip(chkFanMs, "Needed when an output takes MS0 / MS4 as its source");
        flow.Controls.Add(gf);

        grpVcxo = Group("VCXO (Si5351B, PLL B)", out var gv);
        tbVcxoPll = new TextBox { Width = 110, TextAlign = HorizontalAlignment.Right, Text = "800" };
        Row(gv, "PLL B frequency:", tbVcxoPll, Lbl("MHz"));
        nudVcxoPpm = Num(30, 240, 100, 0, 70);
        Row(gv, "Pull range:", nudVcxoPpm, Lbl("ppm  (30 .. 240)"));
        Row(gv, "", Btn("Apply VCXO", async (_, _) =>
        {
            if (!TryMHz(tbVcxoPll.Text, out var f) || f < 600_000_000_00 || f > 900_000_000_00) { Msg("PLL frequency: 600 .. 900 MHz", true); return; }
            if (await Send($"VCXO {f} {(int)nudVcxoPpm.Value}")) await ReadBack();
        }));
        var vNote = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(360, 0),
            ForeColor = Color.DimGray,
            Text = "The control voltage goes to the VC pin. Put the outputs that must follow it on PLL B. " +
                   "Initialise the chip to switch the VCXO off again.",
        };
        Row(gv, "", vNote);
        flow.Controls.Add(grpVcxo);

        var gs = Group("Spread spectrum (PLL A)", out var gss);
        cbSsMode = Combo(150, "Off", "Down spread", "Center spread");
        Row(gss, "Mode:", cbSsMode);
        nudSsAmount = Num(0.1m, 5.0m, 0.5m, 2, 70);
        Row(gss, "Amount:", nudSsAmount, Lbl("%  (down 0.1 .. 2.5, center +/- 0.1 .. 1.5)"));
        Row(gss, "", Btn("Apply", async (_, _) =>
        {
            int amt = (int)Math.Round(nudSsAmount.Value * 100);
            await Send(cbSsMode.SelectedIndex == 0 ? "SS 0" : $"SS {cbSsMode.SelectedIndex} {amt}");
        }));
        var sNote = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(360, 0),
            ForeColor = Color.DimGray,
            Text = "31.5 kHz modulation, for EMI reduction - not for radio use. " +
                   "Works on outputs fed by PLL A. Apply again after PLL A changes.",
        };
        Row(gss, "", sNote);
        flow.Controls.Add(gs);

        var gcal = Group("Calibration helper", out var gk);
        tbCalTarget = new TextBox { Width = 120, TextAlign = HorizontalAlignment.Right, Text = "10" };
        tbCalMeasured = new TextBox { Width = 120, TextAlign = HorizontalAlignment.Right };
        Row(gk, "Set frequency:", tbCalTarget, Lbl("MHz"));
        Row(gk, "Measured:", tbCalMeasured, Lbl("MHz"));
        lblCalResult = new Label { AutoSize = true, Margin = new Padding(3, 6, 3, 3) };
        Row(gk, "", Btn("Calculate", (_, _) => CalcCalibration()), lblCalResult);
        Row(gk, "", Btn("Use it (crystal correction)", async (_, _) => await ApplyCalibration()));
        var cNote = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(360, 0),
            ForeColor = Color.DimGray,
            Text = "Set an output to a known frequency, measure it with a counter, type both here. " +
                   "The new correction includes the one in use now.",
        };
        Row(gk, "", cNote);
        flow.Controls.Add(gcal);

        page.Controls.Add(flow);
        return page;
    }

    private long calNewPpb;

    private bool CalcCalibration()
    {
        if (!TryMHz(tbCalTarget.Text, out var t) || !TryMHz(tbCalMeasured.Text, out var m) || t <= 0 || m <= 0)
        {
            lblCalResult.Text = "Type both frequencies";
            return false;
        }
        // measured higher than set = the crystal runs fast = positive correction
        double delta = (double)(m - t) / t * 1e9;
        calNewPpb = (long)Math.Round((double)nudCorr.Value + delta);
        lblCalResult.Text = $"error {delta:+0;-0} ppb  ->  correction {calNewPpb} ppb";
        return true;
    }

    private async Task ApplyCalibration()
    {
        if (!CalcCalibration()) return;
        calNewPpb = Math.Clamp(calNewPpb, (long)nudCorr.Minimum, (long)nudCorr.Maximum);
        if (await Send($"CORR {calNewPpb} 0"))
        {
            nudCorr.Value = calNewPpb;
            tbCalMeasured.Text = "";
            await ReadBack();
        }
    }

    // ====================================================================================
    //  Phase / quadrature
    // ====================================================================================

    private TabPage BuildPhasePage()
    {
        var page = new TabPage("Phase / Quadrature") { Padding = new Padding(6) };
        var gp = Group("Two outputs with a phase offset (e.g. I/Q at 90 degrees for an SDR)", out var g);
        cbPhA = Combo(80, "CLK0");
        cbPhB = Combo(80, "CLK1");
        Row(g, "Reference output:", cbPhA, Lbl("Shifted output:"), cbPhB);
        cbPhPll = Combo(60, "A", "B");
        Row(g, "On PLL:", cbPhPll);
        tbPhFreq = new TextBox { Width = 110, TextAlign = HorizontalAlignment.Right, Text = "7.074" };
        Row(g, "Frequency:", tbPhFreq, Lbl("MHz"));
        nudPhDeg = Num(0, 359, 90, 0, 70);
        Row(g, "Phase:", nudPhDeg, Lbl("degrees"));
        lblPhPlan = new Label { AutoSize = true, MaximumSize = new Size(560, 0), Margin = new Padding(3, 8, 3, 8) };
        Row(g, "", Btn("Calculate", (_, _) => PlanPhase(out _)), Btn("Apply to the chip", async (_, _) => await ApplyPhase()));
        Row(g, "", lblPhPlan);
        tbPhFreq.TextChanged += (_, _) => PlanPhase(out _);
        nudPhDeg.ValueChanged += (_, _) => PlanPhase(out _);

        var note = new Label
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ForeColor = Color.DimGray,
            Padding = new Padding(6, 6, 6, 6),
            Text = "The phase register counts quarter periods of the VCO (0..127). Both outputs get the same even integer\r\n" +
                   "divider N on a fixed PLL of N x f, the shifted one a phase word of degrees x N / 90. At 90 degrees N may be\r\n" +
                   "at most 127, so the lowest frequency is about 600 MHz / 127 = 4.7 MHz. Other outputs on the same PLL\r\n" +
                   "keep working, but their dividers become fractional.",
        };
        var holder = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        holder.Controls.Add(note);
        var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
        top.Controls.Add(gp);
        holder.Controls.Add(top);
        page.Controls.Add(holder);
        return page;
    }

    private sealed record PhasePlan(long FreqCentiHz, int Divider, long PllCentiHz, int PhaseWord, double ActualDeg);

    private bool PlanPhase(out PhasePlan? plan)
    {
        plan = null;
        if (!TryMHz(tbPhFreq.Text, out var f) || f <= 0)
        {
            lblPhPlan.Text = "Type a frequency";
            return false;
        }
        double fHz = f / 100.0;
        double deg = (double)nudPhDeg.Value;
        int lo = (int)Math.Ceiling(600e6 / fHz);
        int hi = (int)Math.Floor(900e6 / fHz);
        lo = Math.Max(lo, 6);
        if (lo % 2 == 1) lo++;
        double bestErr = double.MaxValue;
        for (int n = lo; n <= hi && n <= 1800; n += 2)
        {
            int word = (int)Math.Round(deg * n / 90.0);
            if (word > 127) break;
            double actual = word * 90.0 / n;
            double e = Math.Abs(actual - deg);
            if (e < bestErr - 1e-9)
            {
                bestErr = e;
                plan = new PhasePlan(f, n, f * n, word, actual);
            }
        }
        if (plan == null)
        {
            double minF = 600e6 * Math.Max(deg, 1) / 90.0 / 127.0;
            lblPhPlan.Text = fHz * 6 > 900e6
                ? "Frequency too high: the divider must be at least 6 (max. 150 MHz)."
                : $"Not possible at this frequency: for {deg:0} degrees the frequency must be at least {minF / 1e6:0.###} MHz.";
            lblPhPlan.ForeColor = Color.Firebrick;
            return false;
        }
        lblPhPlan.ForeColor = SystemColors.ControlText;
        lblPhPlan.Text = $"Divider N = {plan.Divider},  PLL = {Freq.Pretty(plan.PllCentiHz)},  phase word = {plan.PhaseWord}" +
                         $"  ->  {plan.ActualDeg:0.###} degrees";
        return true;
    }

    private async Task ApplyPhase()
    {
        if (!PlanPhase(out var plan) || plan == null) return;
        if (cbPhA.SelectedItem is not string sa || cbPhB.SelectedItem is not string sb) return;
        int a = int.Parse(sa[3..]), b = int.Parse(sb[3..]);
        if (a == b) { Msg("Choose two different outputs", true); return; }
        string pll = cbPhPll.SelectedIndex == 1 ? "B" : "A";
        var cmds = new[]
        {
            $"MSSRC {a} {pll}", $"MSSRC {b} {pll}",
            $"PLL {pll} {plan.PllCentiHz}",
            $"FREQM {a} {plan.FreqCentiHz} {plan.PllCentiHz}",
            $"FREQM {b} {plan.FreqCentiHz} {plan.PllCentiHz}",
            $"INT {a} 1", $"INT {b} 1",
            $"PHASE {a} 0", $"PHASE {b} {plan.PhaseWord}",
            $"OE {a} 1", $"OE {b} 1",
            $"PLLRST {pll}",
        };
        foreach (var c in cmds)
            if (!await Send(c)) return;
        await ReadBack();
        Msg($"CLK{b} runs {plan.ActualDeg:0.###} degrees behind CLK{a} at {Freq.Pretty(plan.FreqCentiHz)}");
    }

    // ====================================================================================
    //  Status
    // ====================================================================================

    private TabPage BuildStatusPage()
    {
        var page = new TabPage("Status") { Padding = new Padding(6) };
        var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true };

        var gs = Group("Device status (register 0) and sticky flags (register 1)", out var g, 3);
        g.Controls.Add(Lbl(""));
        g.Controls.Add(new Label { Text = "Now", AutoSize = true, Font = new Font(Font, FontStyle.Bold) });
        g.Controls.Add(new Label { Text = "Since cleared", AutoSize = true, Font = new Font(Font, FontStyle.Bold) });
        foreach (var (key, text) in new[]
                 {
                     ("SYS_INIT", "System initialising"), ("LOL_A", "PLL A loss of lock"), ("LOL_B", "PLL B loss of lock"),
                     ("LOS_XTAL", "Crystal loss of signal"), ("LOS_CLKIN", "CLKIN loss of signal"),
                 })
        {
            g.Controls.Add(Lbl(text + ":"));
            var now = Flag(); var stk = Flag();
            flagLabels[key] = now;
            flagLabels[key + "_STKY"] = stk;
            g.Controls.Add(now);
            g.Controls.Add(stk);
        }
        g.Controls.Add(Lbl("Revision ID:"));
        var rev = new Label { AutoSize = true, Margin = new Padding(3, 7, 3, 3), Text = "-" };
        flagLabels["REVID"] = rev;
        g.Controls.Add(rev);
        g.Controls.Add(new Label());
        chkPoll = new CheckBox { Text = "Refresh every second", AutoSize = true, Checked = settings.PollStatus };
        chkPoll.CheckedChanged += (_, _) =>
        {
            settings.PollStatus = chkPoll.Checked;
            if (chkPoll.Checked && link.IsOpen) pollTimer.Start(); else pollTimer.Stop();
        };
        var bar = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 8, 0, 0) };
        bar.Controls.Add(Btn("Refresh", async (_, _) => await PollStatus(true)));
        bar.Controls.Add(Btn("Clear sticky flags", async (_, _) => { if (await Send("CLRSTKY")) await PollStatus(true); }));
        bar.Controls.Add(chkPoll);
        g.Controls.Add(bar);
        g.SetColumnSpan(bar, 3);
        flow.Controls.Add(gs);

        var gi = Group("I2C bus", out var gb, 1);
        lbScan = new ListBox { Width = 220, Height = 140 };
        gb.Controls.Add(Btn("Scan the I2C bus", async (_, _) => await ScanBus()));
        gb.Controls.Add(lbScan);
        gb.Controls.Add(new Label
        {
            AutoSize = true,
            MaximumSize = new Size(260, 0),
            ForeColor = Color.DimGray,
            Text = "The Si5351 answers on 0x60 (some boards 0x61). Nano: SDA = A4, SCL = A5.",
        });
        flow.Controls.Add(gi);

        page.Controls.Add(flow);
        return page;
    }

    private static Label Flag() => new()
    {
        Text = "-",
        AutoSize = false,
        Width = 90,
        Height = 22,
        TextAlign = ContentAlignment.MiddleCenter,
        BackColor = Color.Gainsboro,
        Margin = new Padding(3),
    };

    private async Task PollStatus(bool manual = false)
    {
        if (!link.IsOpen || polling) return;
        polling = true;
        try
        {
            var r = manual ? await SendRaw("STATUS?") : await link.SendAsync("STATUS?", 1500);
            var line = r.Data.FirstOrDefault(l => l.StartsWith("STATUS ", StringComparison.Ordinal));
            if (!r.Ok || line == null) return;
            var t = line.Split(' ');
            if (t.Length < 12) return;
            // STATUS sysinit lola lolb losx losc revid | sticky: sysinit lola lolb losx losc
            string[] keys = { "SYS_INIT", "LOL_A", "LOL_B", "LOS_XTAL", "LOS_CLKIN" };
            for (int i = 0; i < 5; i++)
            {
                SetFlag(flagLabels[keys[i]], t[1 + i] == "1");
                SetFlag(flagLabels[keys[i] + "_STKY"], t[7 + i] == "1");
            }
            flagLabels["REVID"].Text = t[6];
            var lol = t[2] == "1" || t[3] == "1";
            stConn.Text = $"Connected to {link.PortName}" + (lol ? "  -  PLL NOT LOCKED" : "");
            stConn.ForeColor = lol ? Color.Firebrick : Color.DarkGreen;
        }
        finally
        {
            polling = false;
        }
    }

    private static void SetFlag(Label l, bool alarm)
    {
        l.Text = alarm ? "YES" : "no";
        l.BackColor = alarm ? Color.FromArgb(240, 120, 110) : Color.FromArgb(150, 215, 150);
    }

    private async Task ScanBus()
    {
        lbScan.Items.Clear();
        var r = await SendRaw("SCAN", 5000);
        if (!r.Ok) return;
        foreach (var l in r.Data.Where(l => l.StartsWith("I2C ", StringComparison.Ordinal)))
        {
            var addr = l[4..];
            lbScan.Items.Add(addr + (addr is "0x60" or "0x61" ? "  Si5351" : ""));
        }
        if (lbScan.Items.Count == 0) lbScan.Items.Add("nothing found");
    }

    // ====================================================================================
    //  Registers
    // ====================================================================================

    private TabPage BuildRegistersPage()
    {
        var page = new TabPage("Registers") { Padding = new Padding(6) };
        gridRegs = new DataGridView
        {
            Dock = DockStyle.Fill,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false,
            RowHeadersVisible = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None,
            BackgroundColor = SystemColors.Window,
            Font = new Font("Consolas", 9.5f),
        };
        gridRegs.Columns.Add(new DataGridViewTextBoxColumn { Name = "Reg", HeaderText = "Reg", Width = 50, ReadOnly = true });
        gridRegs.Columns.Add(new DataGridViewTextBoxColumn { Name = "Hex", HeaderText = "Hex", Width = 50, ReadOnly = true });
        gridRegs.Columns.Add(new DataGridViewTextBoxColumn { Name = "Value", HeaderText = "Value (hex)", Width = 90 });
        gridRegs.Columns.Add(new DataGridViewTextBoxColumn { Name = "Bits", HeaderText = "Bits 7..0", Width = 100, ReadOnly = true });
        gridRegs.Columns.Add(new DataGridViewTextBoxColumn { Name = "Name", HeaderText = "Name (AN619)", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, ReadOnly = true });
        for (int r = 0; r < Registers.Count; r++)
            gridRegs.Rows.Add(r.ToString(), $"0x{r:X2}", "", "", Registers.Name(r));
        gridRegs.CellEndEdit += (_, e) =>
        {
            if (e.ColumnIndex != 2) return;
            var row = gridRegs.Rows[e.RowIndex];
            if (TryHexByte(row.Cells[2].Value as string, out var v))
            {
                row.Cells[2].Value = v.ToString("X2");
                row.Cells[3].Value = Bits(v);
                row.Cells[2].Style.BackColor = Color.LightYellow;   // changed, not written yet
                row.Tag = "dirty";
            }
            else row.Cells[2].Style.BackColor = Color.MistyRose;
        };

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
        bar.Controls.Add(Btn("Read all", async (_, _) => await ReadAllRegisters()));
        bar.Controls.Add(Btn("Write changed", async (_, _) => await WriteChangedRegisters()));
        bar.Controls.Add(Btn("Copy as text", (_, _) => CopyRegisters()));
        bar.Controls.Add(Lbl("     Register:"));
        nudReg = Num(0, 255, 0, 0, 60);
        nudReg.Hexadecimal = false;
        bar.Controls.Add(nudReg);
        bar.Controls.Add(Lbl("Value:"));
        nudRegVal = Num(0, 255, 0, 0, 60);
        nudRegVal.Hexadecimal = true;
        bar.Controls.Add(nudRegVal);
        bar.Controls.Add(Lbl("(hex)"));
        bar.Controls.Add(Btn("Read", async (_, _) =>
        {
            var r = await SendRaw($"RD {(int)nudReg.Value}");
            var l = r.Data.FirstOrDefault(x => x.StartsWith("REG ", StringComparison.Ordinal));
            if (r.Ok && l != null && byte.TryParse(l.Split(' ')[2], out var v))
            {
                nudRegVal.Value = v;
                ShowRegister((int)nudReg.Value, v);
            }
        }));
        bar.Controls.Add(Btn("Write", async (_, _) =>
        {
            if (await Send($"WR {(int)nudReg.Value} {(int)nudRegVal.Value}"))
                ShowRegister((int)nudReg.Value, (byte)nudRegVal.Value);
        }));
        var warn = new Label
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ForeColor = Color.Firebrick,
            Padding = new Padding(4, 2, 4, 6),
            Text = "Raw access to the chip. The Read / Write buttons and the edited cells (yellow) go straight to the Si5351 - " +
                   "the other tabs do not know about it until you write their settings again.",
        };
        page.Controls.Add(gridRegs);
        page.Controls.Add(warn);
        page.Controls.Add(bar);
        return page;
    }

    private static string Bits(byte v) => Convert.ToString(v, 2).PadLeft(8, '0').Insert(4, " ");

    private static bool TryHexByte(string? s, out byte v)
    {
        v = 0;
        if (string.IsNullOrWhiteSpace(s)) return false;
        s = s.Trim();
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) s = s[2..];
        return byte.TryParse(s, System.Globalization.NumberStyles.HexNumber, null, out v);
    }

    private void ShowRegister(int reg, byte v)
    {
        if (reg >= Registers.Count) return;
        var row = gridRegs.Rows[reg];
        row.Cells[2].Value = v.ToString("X2");
        row.Cells[3].Value = Bits(v);
        row.Cells[2].Style.BackColor = SystemColors.Window;
        row.Tag = null;
    }

    private async Task ReadAllRegisters()
    {
        var r = await SendRaw("DUMP", 5000);
        if (!r.Ok) return;
        foreach (var l in r.Data.Where(l => l.StartsWith("DUMP ", StringComparison.Ordinal)))
        {
            var t = l.Split(' ');
            if (!int.TryParse(t[1], out var b)) continue;
            for (int i = 2; i < t.Length; i++)
                if (TryHexByte(t[i], out var v)) ShowRegister(b + i - 2, v);
        }
        Msg("All registers read");
    }

    private async Task WriteChangedRegisters()
    {
        int n = 0;
        foreach (DataGridViewRow row in gridRegs.Rows)
        {
            if (row.Tag as string != "dirty") continue;
            if (!TryHexByte(row.Cells[2].Value as string, out var v)) continue;
            if (!await Send($"WR {row.Index} {v}")) return;
            ShowRegister(row.Index, v);
            n++;
        }
        Msg(n == 0 ? "No changed registers" : $"{n} register(s) written");
    }

    private void CopyRegisters()
    {
        var sb = new StringBuilder();
        foreach (DataGridViewRow row in gridRegs.Rows)
        {
            var v = row.Cells[2].Value as string;
            if (string.IsNullOrEmpty(v)) continue;
            sb.AppendLine($"{row.Index,3}  0x{row.Index:X2}  0x{v}  {row.Cells[3].Value}  {row.Cells[4].Value}");
        }
        if (sb.Length == 0) { Msg("Read the registers first", true); return; }
        Clipboard.SetText(sb.ToString());
        Msg("Register list copied to the clipboard");
    }

    // ====================================================================================
    //  Memory (EEPROM) and profiles
    // ====================================================================================

    private TabPage BuildMemoryPage()
    {
        var page = new TabPage("Memory / Profiles") { Padding = new Padding(6) };
        var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true };

        var ge = Group("EEPROM of the Nano (stand-alone use)", out var g, 1);
        g.Controls.Add(new Label
        {
            AutoSize = true,
            MaximumSize = new Size(420, 0),
            Text = "Save the current settings in the Nano. At power-up it sets the Si5351 up by itself - " +
                   "no PC needed (reference oscillator, test generator, VFO with a fixed frequency).",
        });
        var b1 = new FlowLayoutPanel { AutoSize = true };
        b1.Controls.Add(Btn("Save to EEPROM", async (_, _) => await Send("SAVE")));
        b1.Controls.Add(Btn("Load from EEPROM", async (_, _) => { if (await Send("LOAD")) await ReadBack(); }));
        b1.Controls.Add(Btn("Erase EEPROM", async (_, _) =>
        {
            if (MessageBox.Show(this, "Erase the stored settings in the Nano?", AppName, MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question) == DialogResult.Yes)
                await Send("ERASE");
        }));
        g.Controls.Add(b1);
        chkAutoload = new CheckBox { Text = "Apply the stored settings at power-up", AutoSize = true, Checked = true };
        chkAutoload.CheckedChanged += async (_, _) => { if (!loadingUi) await Send($"AUTOLOAD {(chkAutoload.Checked ? 1 : 0)}"); };
        g.Controls.Add(chkAutoload);
        flow.Controls.Add(ge);

        var gp = Group("Profiles on this PC", out var gq, 1);
        gq.Controls.Add(new Label
        {
            AutoSize = true,
            MaximumSize = new Size(420, 0),
            Text = "A profile holds every setting of the window (chip, crystal, outputs, PLLs, spread spectrum, VCXO) in a .si5351.json file.",
        });
        var b2 = new FlowLayoutPanel { AutoSize = true };
        b2.Controls.Add(Btn("Save profile...", (_, _) => SaveProfile()));
        b2.Controls.Add(Btn("Open profile...", async (_, _) => await OpenProfile()));
        b2.Controls.Add(Btn("Write all to Nano", async (_, _) => await WriteAll()));
        gq.Controls.Add(b2);
        flow.Controls.Add(gp);

        page.Controls.Add(flow);
        return page;
    }

    // ====================================================================================
    //  Terminal
    // ====================================================================================

    private TabPage BuildTerminalPage()
    {
        var page = new TabPage("Terminal") { Padding = new Padding(6) };
        tbLog = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            Font = new Font("Consolas", 9.5f),
            BackColor = Color.FromArgb(30, 30, 30),
            ForeColor = Color.Gainsboro,
            WordWrap = false,
        };
        var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true };
        bar.Controls.Add(Lbl("Command:"));
        tbCmd = new TextBox { Width = 420, Font = new Font("Consolas", 9.5f) };
        tbCmd.KeyDown += async (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            await SendTerminal();
        };
        bar.Controls.Add(tbCmd);
        bar.Controls.Add(Btn("Send", async (_, _) => await SendTerminal()));
        bar.Controls.Add(Btn("HELP", async (_, _) => { tbCmd.Text = "HELP"; await SendTerminal(); }));
        bar.Controls.Add(Btn("Clear", (_, _) => tbLog.Clear()));
        chkLogTraffic = new CheckBox { Text = "Show all traffic", AutoSize = true, Checked = true, Margin = new Padding(12, 7, 3, 3) };
        bar.Controls.Add(chkLogTraffic);
        page.Controls.Add(tbLog);
        page.Controls.Add(bar);
        return page;
    }

    private bool terminalCommand;

    private async Task SendTerminal()
    {
        var cmd = tbCmd.Text.Trim();
        if (cmd.Length == 0) return;
        tbCmd.Clear();
        terminalCommand = true;
        try
        {
            await SendRaw(cmd, 5000);
        }
        finally
        {
            terminalCommand = false;
        }
    }

    private void LogLine(string dir, string text)
    {
        if (!chkLogTraffic.Checked && !terminalCommand && dir != "!") return;
        if (tbLog.TextLength > 200_000) tbLog.Text = tbLog.Text[^100_000..];
        tbLog.AppendText($"{DateTime.Now:HH:mm:ss.fff} {dir} {text}{Environment.NewLine}");
    }

    // ====================================================================================
    //  Window <-> profile
    // ====================================================================================

    private Profile CollectProfile()
    {
        var p = new Profile
        {
            Variant = (ChipVariant)Math.Max(0, cbVariant.SelectedIndex),
            Outputs = OutputsShown(),
            Load = cbLoad.SelectedIndex + 1,
            CorrectionPpb = (int)nudCorr.Value,
            ClkinCorrectionPpb = (int)nudClkinCorr.Value,
            PllAFromClkin = cbPllIn[0].SelectedIndex == 1,
            PllBFromClkin = cbPllIn[1].SelectedIndex == 1,
            FanoutClkin = chkFanClkin.Checked,
            FanoutXo = chkFanXo.Checked,
            FanoutMs = chkFanMs.Checked,
            SpreadMode = cbSsMode.SelectedIndex,
            SpreadAmount = (int)Math.Round(nudSsAmount.Value * 100),
            VcxoPpm = currentVcxoPpm,
            AutoLoad = chkAutoload.Checked,
        };
        if (TryMHz(tbXtal.Text, out var x)) p.XtalHz = x / 100;
        if (TryMHz(tbClkin.Text, out var ci) && p.Variant == ChipVariant.C) p.ClkinHz = ci / 100;
        p.PllACentiHz = currentPll[0];
        p.PllBCentiHz = currentPll[1];
        for (int i = 0; i < 8; i++) p.Clocks[i] = rows[i].Save();
        return p;
    }

    // PLL frequencies as fixed by the user (0 = automatic), kept from the last read-back / profile
    private readonly long[] currentPll = new long[2];
    private int currentVcxoPpm;

    private void LoadProfileToUi(Profile p)
    {
        loadingUi = true;
        try
        {
            cbVariant.SelectedIndex = (int)p.Variant;
            cbOutputs.SelectedIndex = p.Outputs switch { <= 3 => 0, 4 => 1, <= 6 => 2, _ => 3 };
            tbXtal.Text = Freq.Format(p.XtalHz * 100, 2);
            cbLoad.SelectedIndex = Math.Clamp(p.Load, 1, 3) - 1;
            nudCorr.Value = Math.Clamp(p.CorrectionPpb, (int)nudCorr.Minimum, (int)nudCorr.Maximum);
            if (p.ClkinHz > 0) tbClkin.Text = Freq.Format(p.ClkinHz * 100, 2);
            nudClkinCorr.Value = Math.Clamp(p.ClkinCorrectionPpb, (int)nudClkinCorr.Minimum, (int)nudClkinCorr.Maximum);
            cbPllIn[0].SelectedIndex = p.PllAFromClkin ? 1 : 0;
            cbPllIn[1].SelectedIndex = p.PllBFromClkin ? 1 : 0;
            chkFanClkin.Checked = p.FanoutClkin;
            chkFanXo.Checked = p.FanoutXo;
            chkFanMs.Checked = p.FanoutMs;
            currentPll[0] = p.PllACentiHz;
            currentPll[1] = p.PllBCentiHz;
            for (int i = 0; i < 2; i++)
            {
                if (currentPll[i] > 0) tbPll[i].Text = Freq.Format(currentPll[i], 2);
                lblPllActual[i].Text = currentPll[i] > 0 ? "Fixed by you" : "Automatic (the library chooses)";
            }
            cbSsMode.SelectedIndex = Math.Clamp(p.SpreadMode, 0, 2);
            nudSsAmount.Value = Math.Clamp(p.SpreadAmount / 100m, nudSsAmount.Minimum, nudSsAmount.Maximum);
            currentVcxoPpm = p.VcxoPpm;
            if (p.VcxoPpm > 0)
            {
                nudVcxoPpm.Value = Math.Clamp(p.VcxoPpm, 30, 240);
                if (p.PllBCentiHz > 0) tbVcxoPll.Text = Freq.Format(p.PllBCentiHz, 2);
            }
            chkAutoload.Checked = p.AutoLoad;
            for (int i = 0; i < 8; i++) rows[i].Load(p.Clocks[i]);
            ApplyVariant();
        }
        finally
        {
            loadingUi = false;
        }
        PlanPhase(out _);
    }
}
