namespace SI5351Toolkit;

/// <summary>
/// One row of the Outputs grid: every setting of one CLK output. A change is sent to
/// the Nano at once (the frequency on Set or Enter).
/// </summary>
public sealed class ClockRow
{
    public static readonly string[] DriveNames = { "2 mA", "4 mA", "6 mA", "8 mA" };
    public static readonly string[] DisableNames = { "Low", "High", "Hi-Z", "Never" };
    public static readonly string[] SourceNames = { "XTAL", "CLKIN", "MS0/MS4", "Own MS" };

    /// <summary>Columns of the simple Frequencies grid.</summary>
    public static readonly string[] FreqHeaders = { "Output", "On", "Frequency", "Unit", "", "Now" };

    /// <summary>Columns of the Parameters grid.</summary>
    public static readonly string[] ParamHeaders =
    {
        "Output", "PLL", "Drive", "Invert", "Power", "Disabled =", "Source", "Integer", "Phase",
    };

    public int Index { get; }
    public readonly Label Name;
    public readonly Label ParamName;
    public readonly CheckBox Enabled;
    public readonly TextBox FreqBox;
    public readonly ComboBox Unit;
    public readonly Button SetButton;
    public readonly Label Actual;
    public readonly ComboBox Pll;
    public readonly ComboBox Drive;
    public readonly CheckBox Invert;
    public readonly CheckBox Power;
    public readonly ComboBox Disable;
    public readonly ComboBox Source;
    public readonly CheckBox IntegerMode;
    public readonly NumericUpDown Phase;

    private readonly Func<string, Task<bool>> send;
    private bool loading;
    private bool manual;

    public Control[] FreqControls => new Control[] { Name, Enabled, FreqBox, Unit, SetButton, Actual };

    public Control[] ParamControls => new Control[]
    {
        ParamName, Pll, Drive, Invert, Power, Disable, Source, IntegerMode, Phase,
    };

    public ClockRow(int index, Func<string, Task<bool>> send, ToolTip tip)
    {
        Index = index;
        this.send = send;

        var big = new Font("Segoe UI", 12f);
        Name = new Label { Text = "CLK" + index, AutoSize = true, Anchor = AnchorStyles.Left, Font = new Font("Segoe UI", 12f, FontStyle.Bold) };
        ParamName = new Label { Text = "CLK" + index, AutoSize = true, Anchor = AnchorStyles.Left, Font = new Font("Segoe UI", 9f, FontStyle.Bold) };
        Enabled = new CheckBox { AutoSize = true, Anchor = AnchorStyles.None };
        FreqBox = new TextBox { Width = 170, TextAlign = HorizontalAlignment.Right, Anchor = AnchorStyles.Left, Font = new Font("Consolas", 14f) };
        Unit = Combo(Freq.Units, 70);
        Unit.Font = big;
        Unit.SelectedIndex = 2;
        SetButton = new Button { Text = "Set", Width = 64, Height = 32, Anchor = AnchorStyles.Left, Font = big };
        Actual = new Label { AutoSize = false, Width = 220, Height = 28, Anchor = AnchorStyles.Left, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Color.DimGray, Font = big };
        Pll = Combo(new[] { "A", "B" }, 44);
        Drive = Combo(DriveNames, 62);
        Invert = new CheckBox { AutoSize = true, Anchor = AnchorStyles.None };
        Power = new CheckBox { AutoSize = true, Anchor = AnchorStyles.None, Checked = true };
        Disable = Combo(DisableNames, 66);
        Source = Combo(SourceNames, 80);
        IntegerMode = new CheckBox { AutoSize = true, Anchor = AnchorStyles.None };
        Phase = new NumericUpDown { Minimum = 0, Maximum = 127, Width = 56, Anchor = AnchorStyles.Left, Enabled = index < 6 };

        tip.SetToolTip(Enabled, "Output enable (register 3)");
        tip.SetToolTip(FreqBox, "Frequency - type e.g. 14.074, 10 MHz, 455k. Enter or Set sends it.\r\n" +
            "CLK0-5: 4 kHz .. 200 MHz, CLK6-7: integer dividers only, up to 150 MHz.");
        tip.SetToolTip(Pll, "Which PLL feeds this output's multisynth");
        tip.SetToolTip(Drive, "Output drive strength");
        tip.SetToolTip(Invert, "Invert the output");
        tip.SetToolTip(Power, "Power the output driver (off = CLK power down)");
        tip.SetToolTip(Disable, "Level of the output while it is disabled");
        tip.SetToolTip(Source, "Output source: XTAL / CLKIN pass through, MS0 (MS4 for CLK4-7) or its own multisynth");
        tip.SetToolTip(IntegerMode, "Multisynth integer mode (lower jitter; only for even integer dividers)");
        tip.SetToolTip(Phase, index < 6
            ? "Initial phase offset in quarter VCO periods (0..127). Needs a fixed PLL - see the Phase tab."
            : "CLK6 and CLK7 have no phase offset register");

        SetButton.Click += async (_, _) => await SendFrequency();
        FreqBox.KeyDown += async (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            await SendFrequency();
        };
        FreqBox.MouseWheel += async (_, e) => await Step(e.Delta > 0 ? 1 : -1);
        FreqBox.KeyDown += async (_, e) =>
        {
            if (e.KeyCode == Keys.Up || e.KeyCode == Keys.Down)
            {
                e.SuppressKeyPress = true;
                await Step(e.KeyCode == Keys.Up ? 1 : -1);
            }
        };
        Unit.SelectedIndexChanged += (_, _) =>
        {
            if (loading) return;
            if (Freq.TryParse(FreqBox.Text, lastUnit, out var f)) FreqBox.Text = Freq.Format(f, Unit.SelectedIndex);
            lastUnit = Unit.SelectedIndex;
        };

        Enabled.CheckedChanged += async (_, _) => await Change($"OE {Index} {B(Enabled.Checked)}");
        Pll.SelectedIndexChanged += async (_, _) =>
        {
            if (await Change($"MSSRC {Index} {(Pll.SelectedIndex == 1 ? "B" : "A")}"))
                if (Freq.TryParse(FreqBox.Text, Unit.SelectedIndex, out var f) && f > 0) await SendFrequency();
        };
        Drive.SelectedIndexChanged += async (_, _) => await Change($"DRV {Index} {Drive.SelectedIndex}");
        Invert.CheckedChanged += async (_, _) => await Change($"INV {Index} {B(Invert.Checked)}");
        Power.CheckedChanged += async (_, _) => await Change($"PWR {Index} {B(Power.Checked)}");
        Disable.SelectedIndexChanged += async (_, _) => await Change($"DIS {Index} {Disable.SelectedIndex}");
        Source.SelectedIndexChanged += async (_, _) => await Change($"SRC {Index} {Source.SelectedIndex}");
        IntegerMode.CheckedChanged += async (_, _) => await Change($"INT {Index} {B(IntegerMode.Checked)}");
        Phase.ValueChanged += async (_, _) =>
        {
            if (await Change($"PHASE {Index} {(int)Phase.Value}"))
                await Change($"PLLRST {(Pll.SelectedIndex == 1 ? "B" : "A")}");
        };
    }

    private int lastUnit = 2;

    /// <summary>Raised after a frequency was accepted by the Nano.</summary>
    public event Action<ClockRow, long>? FrequencySet;

    /// <summary>Step size for the mouse wheel / arrow keys, in 0.01 Hz.</summary>
    public Func<long> StepSize { get; set; } = () => 100_000; // 1 kHz

    private static string B(bool v) => v ? "1" : "0";

    private static ComboBox Combo(string[] items, int width)
    {
        var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = width, Anchor = AnchorStyles.Left };
        c.Items.AddRange(items);
        c.SelectedIndex = 0;
        return c;
    }

    private async Task<bool> Change(string cmd)
    {
        if (loading) return false;
        return await send(cmd);
    }

    private async Task Step(int dir)
    {
        if (!Freq.TryParse(FreqBox.Text, Unit.SelectedIndex, out var f)) return;
        f = Math.Max(0, f + dir * StepSize());
        FreqBox.Text = Freq.Format(f, Unit.SelectedIndex);
        await SendFrequency();
    }

    public async Task SendFrequency()
    {
        if (!Freq.TryParse(FreqBox.Text, Unit.SelectedIndex, out var f))
        {
            FreqBox.BackColor = Color.MistyRose;
            return;
        }
        FreqBox.BackColor = SystemColors.Window;
        if (f == 0)
        {
            // 0 Hz = switch the output off
            await send($"OE {Index} 0");
            loading = true; Enabled.Checked = false; loading = false;
            return;
        }
        manual = false;
        if (await send($"FREQ {Index} {f}"))
        {
            Actual.Text = Freq.Pretty(f);
            // the library switches an output on the first time it gets a frequency: follow the checkbox
            await send($"OE {Index} {B(Enabled.Checked)}");
            FrequencySet?.Invoke(this, f);
        }
    }

    public void Load(ClockSettings c)
    {
        loading = true;
        try
        {
            Enabled.Checked = c.Enabled;
            if (c.FreqCentiHz > 0)
            {
                Unit.SelectedIndex = Freq.BestUnit(c.FreqCentiHz);
                lastUnit = Unit.SelectedIndex;
                FreqBox.Text = Freq.Format(c.FreqCentiHz, Unit.SelectedIndex);
                Actual.Text = Freq.Pretty(c.FreqCentiHz) + (c.Manual ? "  (fixed PLL)" : "");
            }
            else
            {
                FreqBox.Text = "";
                Actual.Text = "";
            }
            Pll.SelectedIndex = c.PllB ? 1 : 0;
            Drive.SelectedIndex = Math.Clamp(c.Drive, 0, 3);
            Invert.Checked = c.Invert;
            Power.Checked = c.PowerOn;
            Disable.SelectedIndex = Math.Clamp(c.DisableState, 0, 3);
            Source.SelectedIndex = Math.Clamp(c.Source, 0, 3);
            IntegerMode.Checked = c.IntegerMode;
            Phase.Value = Index < 6 ? Math.Clamp(c.Phase, 0, 127) : 0;
            manual = c.Manual;
            FreqBox.BackColor = SystemColors.Window;
        }
        finally
        {
            loading = false;
        }
    }

    public ClockSettings Save()
    {
        Freq.TryParse(FreqBox.Text, Unit.SelectedIndex, out var f);
        return new ClockSettings
        {
            FreqCentiHz = f,
            Enabled = Enabled.Checked,
            Drive = Drive.SelectedIndex,
            Invert = Invert.Checked,
            PllB = Pll.SelectedIndex == 1,
            DisableState = Disable.SelectedIndex,
            Source = Source.SelectedIndex,
            IntegerMode = IntegerMode.Checked,
            PowerOn = Power.Checked,
            Phase = (int)Phase.Value,
            Manual = manual,
        };
    }

    public void SetVisible(bool visible)
    {
        foreach (var c in FreqControls) c.Visible = visible;
        foreach (var c in ParamControls) c.Visible = visible;
    }

    /// <summary>Shows a frequency set from outside (the sweep) without sending it again.</summary>
    public void ShowFrequency(long centiHz)
    {
        loading = true;
        try
        {
            FreqBox.Text = Freq.Format(centiHz, Unit.SelectedIndex);
            Actual.Text = Freq.Pretty(centiHz);
            manual = false;
        }
        finally
        {
            loading = false;
        }
    }
}
