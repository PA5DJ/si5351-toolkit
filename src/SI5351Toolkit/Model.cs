using System.Globalization;
using System.Text.Json;

namespace SI5351Toolkit;

public enum ChipVariant { A = 0, B = 1, C = 2 }

/// <summary>Settings of one clock output, as the firmware keeps them.</summary>
public sealed class ClockSettings
{
    public long FreqCentiHz { get; set; }      // 0.01 Hz, 0 = not set
    public bool Enabled { get; set; }
    public int Drive { get; set; }             // 0..3 = 2/4/6/8 mA
    public bool Invert { get; set; }
    public bool PllB { get; set; }
    public int DisableState { get; set; }      // 0..3 = low / high / hi-Z / never
    public int Source { get; set; } = 3;       // 0..3 = XTAL / CLKIN / MS0 / MSn
    public bool IntegerMode { get; set; }
    public bool PowerOn { get; set; } = true;
    public int Phase { get; set; }             // 0..127, CLK0-5
    public bool Manual { get; set; }           // set with a fixed PLL frequency (FREQM)

    public ClockSettings Clone() => (ClockSettings)MemberwiseClone();
}

/// <summary>
/// Everything the program can set on the chip. Read from the Nano (CFG?), shown in the
/// window, written to the Nano, and saved / opened as a profile (.json).
/// </summary>
public sealed class Profile
{
    public ChipVariant Variant { get; set; } = ChipVariant.A;
    public int Outputs { get; set; } = 3;
    public long XtalHz { get; set; } = 25_000_000;
    public int Load { get; set; } = 2;               // 1 = 6 pF, 2 = 8 pF, 3 = 10 pF
    public int CorrectionPpb { get; set; }
    public long ClkinHz { get; set; }
    public int ClkinCorrectionPpb { get; set; }
    public bool PllAFromClkin { get; set; }
    public bool PllBFromClkin { get; set; }
    public bool FanoutClkin { get; set; } = true;
    public bool FanoutXo { get; set; } = true;
    public bool FanoutMs { get; set; } = true;
    public long PllACentiHz { get; set; }            // 0 = automatic (library chooses)
    public long PllBCentiHz { get; set; }
    public int SpreadMode { get; set; }              // 0 = off, 1 = down, 2 = center
    public int SpreadAmount { get; set; } = 50;      // 0.01 %
    public int VcxoPpm { get; set; }                 // 0 = off
    public bool AutoLoad { get; set; } = true;
    public ClockSettings[] Clocks { get; set; } = Enumerable.Range(0, 8)
        .Select(i => new ClockSettings { PllB = i >= 6 }).ToArray();

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static Profile FromJson(string json)
    {
        var p = JsonSerializer.Deserialize<Profile>(json) ?? new Profile();
        if (p.Clocks == null || p.Clocks.Length != 8)
        {
            var c = Enumerable.Range(0, 8).Select(i => new ClockSettings { PllB = i >= 6 }).ToArray();
            if (p.Clocks != null) for (int i = 0; i < Math.Min(8, p.Clocks.Length); i++) c[i] = p.Clocks[i];
            p.Clocks = c;
        }
        return p;
    }

    /// <summary>Fills the device part from the answer to CFG? (the CFG and CLK lines).</summary>
    public void ReadFirmwareConfig(Response r)
    {
        foreach (var line in r.Data)
        {
            var t = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (t.Length == 0) continue;
            if (t[0] == "CFG" && t.Length >= 14)
            {
                XtalHz = L(t[1]);
                Load = (int)L(t[2]);
                CorrectionPpb = (int)L(t[3]);
                ClkinHz = L(t[4]);
                ClkinCorrectionPpb = (int)L(t[5]);
                int pin = (int)L(t[6]);
                PllAFromClkin = (pin & 1) != 0;
                PllBFromClkin = (pin & 2) != 0;
                int fo = (int)L(t[7]);
                FanoutClkin = (fo & 1) != 0;
                FanoutXo = (fo & 2) != 0;
                FanoutMs = (fo & 4) != 0;
                PllACentiHz = L(t[8]);
                PllBCentiHz = L(t[9]);
                SpreadMode = (int)L(t[10]);
                SpreadAmount = (int)L(t[11]);
                VcxoPpm = (int)L(t[12]);
                AutoLoad = L(t[13]) != 0;
            }
            else if (t[0] == "CLK" && t.Length >= 13)
            {
                int i = (int)L(t[1]);
                if (i < 0 || i > 7) continue;
                Clocks[i] = new ClockSettings
                {
                    FreqCentiHz = L(t[2]),
                    Enabled = t[3] == "1",
                    Drive = (int)L(t[4]),
                    Invert = t[5] == "1",
                    PllB = t[6] == "1",
                    DisableState = (int)L(t[7]),
                    Source = (int)L(t[8]),
                    IntegerMode = t[9] == "1",
                    PowerOn = t[10] == "1",
                    Phase = (int)L(t[11]),
                    Manual = t[12] == "1",
                };
            }
        }
    }

    private static long L(string s) => long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0;

    /// <summary>The commands that put this whole profile on the chip, in a safe order.</summary>
    public List<string> ToCommands()
    {
        var c = new List<string>
        {
            $"INIT {Load} {XtalHz} {CorrectionPpb}",
        };
        if (ClkinHz > 0)
        {
            c.Add($"REF 1 {ClkinHz}");
            c.Add($"CORR {ClkinCorrectionPpb} 1");
        }
        c.Add($"PLLIN A {(PllAFromClkin ? 1 : 0)}");
        c.Add($"PLLIN B {(PllBFromClkin ? 1 : 0)}");
        c.Add($"FANOUT 0 {(FanoutClkin ? 1 : 0)}");
        c.Add($"FANOUT 1 {(FanoutXo ? 1 : 0)}");
        c.Add($"FANOUT 2 {(FanoutMs ? 1 : 0)}");
        if (VcxoPpm > 0 && Variant == ChipVariant.B)
            c.Add($"VCXO {(PllBCentiHz > 0 ? PllBCentiHz : 80_000_000_000L)} {VcxoPpm}");
        else if (PllBCentiHz > 0) c.Add($"PLL B {PllBCentiHz}");
        if (PllACentiHz > 0) c.Add($"PLL A {PllACentiHz}");

        bool phase = false;
        for (int i = 0; i < 8; i++)
        {
            var k = Clocks[i];
            c.Add($"MSSRC {i} {(k.PllB ? "B" : "A")}");
            if (k.FreqCentiHz > 0)
            {
                long pll = k.PllB ? PllBCentiHz : PllACentiHz;
                c.Add(k.Manual && pll > 0 ? $"FREQM {i} {k.FreqCentiHz} {pll}" : $"FREQ {i} {k.FreqCentiHz}");
            }
            c.Add($"INT {i} {(k.IntegerMode ? 1 : 0)}");
            c.Add($"DRV {i} {k.Drive}");
            c.Add($"INV {i} {(k.Invert ? 1 : 0)}");
            c.Add($"DIS {i} {k.DisableState}");
            c.Add($"SRC {i} {k.Source}");
            if (i < 6)
            {
                c.Add($"PHASE {i} {k.Phase}");
                if (k.Phase > 0) phase = true;
            }
            c.Add($"PWR {i} {(k.PowerOn ? 1 : 0)}");
            c.Add($"OE {i} {(k.Enabled ? 1 : 0)}");
        }
        if (phase)
        {
            c.Add("PLLRST A");
            c.Add("PLLRST B");
        }
        c.Add(SpreadMode == 0 ? "SS 0" : $"SS {SpreadMode} {SpreadAmount}");
        return c;
    }
}

/// <summary>Frequency text in and out (Hz / kHz / MHz, "." or "," as decimal sign).</summary>
public static class Freq
{
    public static readonly string[] Units = { "Hz", "kHz", "MHz" };
    private static readonly decimal[] Mult = { 1m, 1_000m, 1_000_000m };

    public static bool TryParse(string text, int unit, out long centiHz)
    {
        centiHz = 0;
        text = text.Trim().Replace(" ", "").Replace("_", "");
        if (text.Length == 0) return false;
        // allow a unit typed into the box itself
        var lower = text.ToLowerInvariant();
        if (lower.EndsWith("mhz")) { unit = 2; text = text[..^3]; }
        else if (lower.EndsWith("khz")) { unit = 1; text = text[..^3]; }
        else if (lower.EndsWith("hz")) { unit = 0; text = text[..^2]; }
        else if (lower.EndsWith("m")) { unit = 2; text = text[..^1]; }
        else if (lower.EndsWith("k")) { unit = 1; text = text[..^1]; }
        text = text.Replace(',', '.');
        if (!decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || v < 0) return false;
        try
        {
            centiHz = (long)Math.Round(v * Mult[Math.Clamp(unit, 0, 2)] * 100m, MidpointRounding.AwayFromZero);
        }
        catch (OverflowException) { return false; }
        return true;
    }

    /// <summary>The best unit for a frequency (MHz from 1 MHz, kHz from 1 kHz).</summary>
    public static int BestUnit(long centiHz) => centiHz >= 100_000_000 ? 2 : centiHz >= 100_000 ? 1 : 0;

    public static string Format(long centiHz, int unit)
    {
        decimal hz = centiHz / 100m;
        decimal v = hz / Mult[Math.Clamp(unit, 0, 2)];
        return v.ToString("0.########", CultureInfo.InvariantCulture);
    }

    public static string Pretty(long centiHz)
    {
        int u = BestUnit(centiHz);
        return Format(centiHz, u) + " " + Units[u];
    }
}

/// <summary>Names of the Si5351 registers (AN619).</summary>
public static class Registers
{
    public const int Count = 188;

    public static string Name(int r)
    {
        switch (r)
        {
            case 0: return "Device Status";
            case 1: return "Interrupt Status Sticky";
            case 2: return "Interrupt Status Mask";
            case 3: return "Output Enable Control";
            case 9: return "OEB Pin Enable Control";
            case 15: return "PLL Input Source";
            case 24: return "CLK3-0 Disable State";
            case 25: return "CLK7-4 Disable State";
            case 90: return "MS6 P1";
            case 91: return "MS7 P1";
            case 92: return "R6 / R7 Output Divider";
            case 162: return "VCXO Parameter [7:0]";
            case 163: return "VCXO Parameter [15:8]";
            case 164: return "VCXO Parameter [21:16]";
            case 177: return "PLL Reset";
            case 183: return "Crystal Internal Load Capacitance";
            case 187: return "Fanout Enable";
        }
        if (r >= 16 && r <= 23) return $"CLK{r - 16} Control";
        if (r >= 26 && r <= 33) return $"Multisynth NA Parameters {r - 25}";
        if (r >= 34 && r <= 41) return $"Multisynth NB Parameters {r - 33}";
        if (r >= 42 && r <= 89) return $"Multisynth{(r - 42) / 8} Parameters {(r - 42) % 8 + 1}";
        if (r >= 149 && r <= 161) return $"Spread Spectrum Parameters {r - 148}";
        if (r >= 165 && r <= 170) return $"CLK{r - 165} Initial Phase Offset";
        return "";
    }
}
