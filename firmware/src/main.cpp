// ============================================================================
//  SI5351 Toolkit - firmware for an Arduino Nano (ATmega328P)
//
//  Drives a Si5351A / B / C clock generator over I2C (A4 = SDA, A5 = SCL) and
//  takes line based ASCII commands on the USB serial port (38400 baud, 8N1;
//  115200 is 2.1 % off on a 16 MHz Nano and CH340 adapters drop characters).
//  The PC program "SI5351 Toolkit" speaks this protocol; it can also be used
//  from any serial terminal. See PROTOCOL.md for the full command list.
//
//  Every command is answered with zero or more data lines and then exactly one
//  final line that starts with "OK" or "ERR". Frequencies are in units of
//  0.01 Hz (Hz * 100), as the Etherkit library uses them.
// ============================================================================

#include <Arduino.h>
#include <Wire.h>
#include <EEPROM.h>
#include <si5351.h>

#define FW_NAME    "SI5351-NANO"
#define FW_VERSION "1.0.1"

#define LED_PIN    13
#define LINE_MAX   80
#define CFG_MAGIC  0x5351
#define CFG_LAYOUT 1
#define CFG_ADDR   0

Si5351 si5351;

// ---------------------------------------------------------------------------
//  Shadow of everything that was set through the commands, so it can be read
//  back by the PC (CFG?) and stored in EEPROM (SAVE) to come back at power-up.
// ---------------------------------------------------------------------------

// flags per clock output
#define CF_ENABLE  (1 << 0)
#define CF_INVERT  (1 << 1)
#define CF_PLLB    (1 << 2)
#define CF_PWRDOWN (1 << 3)
#define CF_INT     (1 << 4)
#define CF_MANUAL  (1 << 5)   // frequency set with FREQM (fixed PLL frequency)

struct ClkCfg
{
  uint64_t freq;      // 0.01 Hz, 0 = never set
  uint8_t  flags;
  uint8_t  drive;     // 0..3 = 2/4/6/8 mA
  uint8_t  disable;   // 0..3 = low / high / hi-z / never
  uint8_t  source;    // 0..3 = XTAL / CLKIN / MS0 / MSn
  uint8_t  phase;     // 0..127
};

struct Config
{
  uint16_t magic;
  uint8_t  layout;
  uint8_t  autoload;  // apply this configuration at power-up
  uint8_t  load;      // crystal load: 1 = 6 pF, 2 = 8 pF, 3 = 10 pF
  uint32_t xtal;      // Hz
  int32_t  corr;      // ppb, crystal
  int32_t  corrClkin; // ppb, CLKIN
  uint32_t clkin;     // Hz, 0 = not used
  uint8_t  pllInput;  // bit0 = PLLA from CLKIN, bit1 = PLLB from CLKIN
  uint8_t  fanout;    // bit0 = CLKIN, bit1 = XO, bit2 = MS
  uint64_t pllFreq[2];// 0.01 Hz, 0 = automatic
  uint8_t  ssMode;    // 0 = off, 1 = down, 2 = center
  uint16_t ssAmount;  // 0.01 % units (e.g. 150 = 1.50 %)
  uint8_t  vcxoPpm;   // 0 = off
  ClkCfg   clk[8];
  uint8_t  crc;
};

Config cfg;
bool deviceFound = false;

char line[LINE_MAX + 1];
uint8_t lineLen = 0;

// ---------------------------------------------------------------------------
//  Small helpers: 64 bit numbers (AVR printf/strtoull do not do them)
// ---------------------------------------------------------------------------

void printU64(uint64_t v)
{
  char buf[21];
  uint8_t i = sizeof(buf) - 1;
  buf[i] = 0;
  do
  {
    buf[--i] = '0' + (uint8_t)(v % 10);
    v /= 10;
  } while (v && i);
  Serial.print(&buf[i]);
}

bool parseU64(const char *s, uint64_t *out)
{
  if (!s || !*s) return false;
  uint64_t v = 0;
  for (; *s; s++)
  {
    if (*s < '0' || *s > '9') return false;
    v = v * 10 + (uint8_t)(*s - '0');
  }
  *out = v;
  return true;
}

bool parseI32(const char *s, int32_t *out)
{
  if (!s || !*s) return false;
  bool neg = false;
  if (*s == '-' || *s == '+') { neg = (*s == '-'); s++; }
  uint64_t v;
  if (!parseU64(s, &v) || v > 2147483647ULL) return false;
  *out = neg ? -(int32_t)v : (int32_t)v;
  return true;
}

// Unsigned number with an upper bound; also takes 0x.. hex (handy for registers).
bool parseUInt(const char *s, uint32_t maxVal, uint32_t *out)
{
  if (!s || !*s) return false;
  uint32_t v = 0;
  if (s[0] == '0' && (s[1] == 'x' || s[1] == 'X'))
  {
    s += 2;
    if (!*s) return false;
    for (; *s; s++)
    {
      char c = *s;
      uint8_t d;
      if (c >= '0' && c <= '9') d = c - '0';
      else if (c >= 'a' && c <= 'f') d = c - 'a' + 10;
      else if (c >= 'A' && c <= 'F') d = c - 'A' + 10;
      else return false;
      v = (v << 4) | d;
      if (v > maxVal) return false;
    }
  }
  else
  {
    uint64_t w;
    if (!parseU64(s, &w) || w > maxVal) return false;
    v = (uint32_t)w;
  }
  *out = v;
  return true;
}

void printHex2(uint8_t v)
{
  if (v < 0x10) Serial.print('0');
  Serial.print(v, HEX);
}

void ok()            { Serial.println(F("OK")); }
void err(const __FlashStringHelper *why)
{
  Serial.print(F("ERR "));
  Serial.println(why);
}

// After a library call: report an I2C failure instead of a silent OK.
void okOrI2c()
{
  uint8_t e = si5351.get_i2c_error();
  if (e)
  {
    Serial.print(F("ERR I2C "));
    Serial.println(e);
  }
  else ok();
}

// ---------------------------------------------------------------------------
//  Configuration: defaults, CRC, EEPROM
// ---------------------------------------------------------------------------

uint8_t crc8(const uint8_t *p, uint16_t n)
{
  uint8_t crc = 0;
  while (n--)
  {
    crc ^= *p++;
    for (uint8_t i = 0; i < 8; i++)
      crc = (crc & 0x80) ? (uint8_t)((crc << 1) ^ 0x07) : (uint8_t)(crc << 1);
  }
  return crc;
}

void cfgDefaults()
{
  memset(&cfg, 0, sizeof(cfg));
  cfg.magic = CFG_MAGIC;
  cfg.layout = CFG_LAYOUT;
  cfg.autoload = 1;
  cfg.load = 2;            // 8 pF, the usual Si5351 module crystal
  cfg.xtal = 25000000UL;
  cfg.fanout = 0x07;       // the library enables all three fanouts in reset()
  for (uint8_t i = 0; i < 8; i++)
  {
    cfg.clk[i].source = 3; // own multisynth
    if (i >= 6) cfg.clk[i].flags |= CF_PLLB;
  }
}

bool cfgLoad(Config *c)
{
  EEPROM.get(CFG_ADDR, *c);
  if (c->magic != CFG_MAGIC || c->layout != CFG_LAYOUT) return false;
  return crc8((const uint8_t *)c, sizeof(Config) - 1) == c->crc;
}

void cfgSave()
{
  cfg.crc = crc8((const uint8_t *)&cfg, sizeof(Config) - 1);
  EEPROM.put(CFG_ADDR, cfg);
}

uint8_t loadBits(uint8_t load)
{
  switch (load)
  {
    case 1: return SI5351_CRYSTAL_LOAD_6PF;
    case 3: return SI5351_CRYSTAL_LOAD_10PF;
    default: return SI5351_CRYSTAL_LOAD_8PF;
  }
}

// Output enable as the chip has it (register 3, 0 = enabled).
void syncEnableFromChip()
{
  uint8_t r = si5351.si5351_read(SI5351_OUTPUT_ENABLE_CTRL);
  for (uint8_t i = 0; i < 8; i++)
  {
    if (r & (1 << i)) cfg.clk[i].flags &= ~CF_ENABLE;
    else cfg.clk[i].flags |= CF_ENABLE;
  }
}

// ---------------------------------------------------------------------------
//  Spread spectrum (PLLA only, AN619 registers 149..161). Not in the library.
// ---------------------------------------------------------------------------

// PLLA feedback multiplier a + b/c, read back from registers 26..33.
float pllaMultiplier()
{
  uint8_t r[8];
  for (uint8_t i = 0; i < 8; i++) r[i] = si5351.si5351_read(SI5351_PLLA_PARAMETERS + i);
  uint32_t p3 = ((uint32_t)(r[5] >> 4) << 16) | ((uint32_t)r[0] << 8) | r[1];
  uint32_t p1 = ((uint32_t)(r[2] & 0x03) << 16) | ((uint32_t)r[3] << 8) | r[4];
  uint32_t p2 = ((uint32_t)(r[5] & 0x0F) << 16) | ((uint32_t)r[6] << 8) | r[7];
  if (p3 == 0) p3 = 1;
  return ((float)p1 + 512.0f + (float)p2 / (float)p3) / 128.0f;
}

// mode 0 = off, 1 = down spread, 2 = center spread; amount in 0.01 %.
uint8_t applySpread(uint8_t mode, uint16_t amount)
{
  uint8_t r149 = si5351.si5351_read(SI5351_SSC_PARAM0);
  if (mode == 0)
  {
    si5351.si5351_write(SI5351_SSC_PARAM0, r149 & ~SI5351_SSC_EN);
    return 0;
  }

  // PFD frequency of PLLA: the crystal, or CLKIN after its divider.
  uint32_t fpfd = si5351.xtal_freq[(uint8_t)si5351.plla_ref_osc];
  uint32_t ssudp = fpfd / (4UL * 31500UL);       // 31.5 kHz modulation rate
  if (ssudp == 0) return 1;

  float amp = amount / 10000.0f;                  // 1.50 % -> 0.015
  float mult = pllaMultiplier();

  float ssdn, ssup;
  if (mode == 1)
  {
    ssdn = 64.0f * mult * amp / ((1.0f + amp) * ssudp);
    ssup = 0;
  }
  else
  {
    ssup = 128.0f * mult * amp / ((1.0f - amp) * ssudp);
    ssdn = 128.0f * mult * amp / ((1.0f + amp) * ssudp);
  }

  uint16_t dnP1 = (uint16_t)ssdn;
  uint16_t dnP2 = (uint16_t)((ssdn - dnP1) * 32767.0f + 0.5f);
  uint16_t dnP3 = 32767;
  uint16_t upP1, upP2, upP3;
  if (mode == 1)
  {
    upP1 = 0; upP2 = 0; upP3 = 1;
  }
  else
  {
    upP1 = (uint16_t)ssup;
    upP2 = (uint16_t)((ssup - upP1) * 32767.0f + 0.5f);
    upP3 = 32767;
  }

  uint8_t regs[13];
  regs[0]  = SI5351_SSC_EN | ((dnP2 >> 8) & 0x7F);              // 149
  regs[1]  = dnP2 & 0xFF;                                         // 150
  regs[2]  = (mode == 2 ? 0x80 : 0x00) | ((dnP3 >> 8) & 0x7F);    // 151 SSC_MODE
  regs[3]  = dnP3 & 0xFF;                                         // 152
  regs[4]  = dnP1 & 0xFF;                                         // 153
  regs[5]  = ((ssudp & 0x0F) << 4) | ((dnP1 >> 8) & 0x0F);        // 154
  regs[6]  = (ssudp >> 4) & 0xFF;                                 // 155
  regs[7]  = (upP2 >> 8) & 0x7F;                                  // 156
  regs[8]  = upP2 & 0xFF;                                         // 157
  regs[9]  = (upP3 >> 8) & 0x7F;                                  // 158
  regs[10] = upP3 & 0xFF;                                         // 159
  regs[11] = upP1 & 0xFF;                                         // 160
  regs[12] = (upP1 >> 8) & 0x0F;                                  // 161, SS_NCLK = 0
  for (uint8_t i = 0; i < 13; i++) si5351.si5351_write(SI5351_SSC_PARAM0 + i, regs[i]);
  si5351.pll_reset(SI5351_PLLA);
  return 0;
}

// ---------------------------------------------------------------------------
//  Apply a whole configuration to the chip (power-up and LOAD)
// ---------------------------------------------------------------------------

bool applyConfig()
{
  deviceFound = si5351.init(loadBits(cfg.load), cfg.xtal, cfg.corr);
  if (!deviceFound) return false;

  if (cfg.clkin)
  {
    si5351.set_ref_freq(cfg.clkin, SI5351_PLL_INPUT_CLKIN);
    si5351.set_correction(cfg.corrClkin, SI5351_PLL_INPUT_CLKIN);
  }
  si5351.set_pll_input(SI5351_PLLA, (cfg.pllInput & 1) ? SI5351_PLL_INPUT_CLKIN : SI5351_PLL_INPUT_XO);
  si5351.set_pll_input(SI5351_PLLB, (cfg.pllInput & 2) ? SI5351_PLL_INPUT_CLKIN : SI5351_PLL_INPUT_XO);
  for (uint8_t f = 0; f < 3; f++)
    si5351.set_clock_fanout((enum si5351_clock_fanout)f, (cfg.fanout >> f) & 1);

  if (cfg.vcxoPpm) si5351.set_vcxo(cfg.pllFreq[1] ? cfg.pllFreq[1] : SI5351_PLL_FIXED, cfg.vcxoPpm);
  for (uint8_t p = 0; p < 2; p++)
    if (cfg.pllFreq[p]) si5351.set_pll(cfg.pllFreq[p], (enum si5351_pll)p);

  bool anyPhase = false;
  for (uint8_t i = 0; i < 8; i++)
  {
    ClkCfg &c = cfg.clk[i];
    enum si5351_clock clk = (enum si5351_clock)i;
    enum si5351_pll pll = (c.flags & CF_PLLB) ? SI5351_PLLB : SI5351_PLLA;
    si5351.set_ms_source(clk, pll);
    if (c.freq)
    {
      if ((c.flags & CF_MANUAL) && cfg.pllFreq[pll]) si5351.set_freq_manual(c.freq, cfg.pllFreq[pll], clk);
      else si5351.set_freq(c.freq, clk);
    }
    si5351.set_int(clk, (c.flags & CF_INT) ? 1 : 0);
    si5351.drive_strength(clk, (enum si5351_drive)(c.drive & 3));
    si5351.set_clock_invert(clk, (c.flags & CF_INVERT) ? 1 : 0);
    si5351.set_clock_disable(clk, (enum si5351_clock_disable)(c.disable & 3));
    si5351.set_clock_source(clk, (enum si5351_clock_source)(c.source & 3));
    if (i < 6 && c.phase) { si5351.set_phase(clk, c.phase); anyPhase = true; }
    si5351.set_clock_pwr(clk, (c.flags & CF_PWRDOWN) ? 0 : 1);
    si5351.output_enable(clk, (c.flags & CF_ENABLE) ? 1 : 0);
  }
  if (anyPhase)
  {
    si5351.pll_reset(SI5351_PLLA);
    si5351.pll_reset(SI5351_PLLB);
  }
  if (cfg.ssMode) applySpread(cfg.ssMode, cfg.ssAmount);
  return true;
}

// ---------------------------------------------------------------------------
//  Command handling
// ---------------------------------------------------------------------------

#define MAX_TOK 6
char *tok[MAX_TOK];
uint8_t ntok;

void upcase(char *s) { for (; *s; s++) if (*s >= 'a' && *s <= 'z') *s -= 32; }

bool needArgs(uint8_t n)
{
  if (ntok < n + 1) { err(F("ARGS")); return false; }
  return true;
}

bool needDevice()
{
  if (!deviceFound) { err(F("NODEV")); return false; }
  return true;
}

// clock number 0..7
bool argClk(uint8_t idx, uint8_t *clk)
{
  uint32_t v;
  if (!parseUInt(tok[idx], 7, &v)) { err(F("CLK")); return false; }
  *clk = (uint8_t)v;
  return true;
}

// PLL: A / B or 0 / 1
bool argPll(uint8_t idx, uint8_t *pll)
{
  char c = tok[idx][0];
  if (c == 'A' || c == '0') { *pll = 0; return true; }
  if (c == 'B' || c == '1') { *pll = 1; return true; }
  err(F("PLL"));
  return false;
}

bool argNum(uint8_t idx, uint32_t maxVal, uint32_t *v)
{
  if (!parseUInt(tok[idx], maxVal, v)) { err(F("VALUE")); return false; }
  return true;
}

void printClkLine(uint8_t i)
{
  ClkCfg &c = cfg.clk[i];
  Serial.print(F("CLK "));
  Serial.print(i);                        Serial.print(' ');
  printU64(c.freq);                       Serial.print(' ');
  Serial.print((c.flags & CF_ENABLE) ? 1 : 0);  Serial.print(' ');
  Serial.print(c.drive);                  Serial.print(' ');
  Serial.print((c.flags & CF_INVERT) ? 1 : 0);  Serial.print(' ');
  Serial.print((c.flags & CF_PLLB) ? 1 : 0);    Serial.print(' ');
  Serial.print(c.disable);                Serial.print(' ');
  Serial.print(c.source);                 Serial.print(' ');
  Serial.print((c.flags & CF_INT) ? 1 : 0);     Serial.print(' ');
  Serial.print((c.flags & CF_PWRDOWN) ? 0 : 1); Serial.print(' ');
  Serial.print(c.phase);                  Serial.print(' ');
  Serial.println((c.flags & CF_MANUAL) ? 1 : 0);
}

void printConfig()
{
  Serial.print(F("CFG "));
  Serial.print(cfg.xtal);          Serial.print(' ');
  Serial.print(cfg.load);          Serial.print(' ');
  Serial.print(cfg.corr);          Serial.print(' ');
  Serial.print(cfg.clkin);         Serial.print(' ');
  Serial.print(cfg.corrClkin);     Serial.print(' ');
  Serial.print(cfg.pllInput);      Serial.print(' ');
  Serial.print(cfg.fanout);        Serial.print(' ');
  printU64(cfg.pllFreq[0]);        Serial.print(' ');
  printU64(cfg.pllFreq[1]);        Serial.print(' ');
  Serial.print(cfg.ssMode);        Serial.print(' ');
  Serial.print(cfg.ssAmount);      Serial.print(' ');
  Serial.print(cfg.vcxoPpm);       Serial.print(' ');
  Serial.println(cfg.autoload);
  for (uint8_t i = 0; i < 8; i++) printClkLine(i);
  Serial.print(F("PLLF "));
  printU64(si5351.plla_freq); Serial.print(' ');
  printU64(si5351.pllb_freq); Serial.println();
}

void printStatus()
{
  si5351.update_status();
  Serial.print(F("STATUS "));
  Serial.print(si5351.dev_status.SYS_INIT);  Serial.print(' ');
  Serial.print(si5351.dev_status.LOL_A);     Serial.print(' ');
  Serial.print(si5351.dev_status.LOL_B);     Serial.print(' ');
  Serial.print(si5351.dev_status.LOS_XTAL);  Serial.print(' ');
  Serial.print(si5351.dev_status.LOS_CLKIN); Serial.print(' ');
  Serial.print(si5351.dev_status.REVID);     Serial.print(' ');
  Serial.print(si5351.dev_int_status.SYS_INIT_STKY);  Serial.print(' ');
  Serial.print(si5351.dev_int_status.LOL_A_STKY);     Serial.print(' ');
  Serial.print(si5351.dev_int_status.LOL_B_STKY);     Serial.print(' ');
  Serial.print(si5351.dev_int_status.LOS_XTAL_STKY);  Serial.print(' ');
  Serial.println(si5351.dev_int_status.LOS_CLKIN_STKY);
}

void handleLine(char *s)
{
  ntok = 0;
  char *p = strtok(s, " \t,");
  while (p && ntok < MAX_TOK) { tok[ntok++] = p; p = strtok(NULL, " \t,"); }
  if (ntok == 0) return;
  for (uint8_t i = 0; i < ntok; i++) upcase(tok[i]);
  const char *cmd = tok[0];
  uint8_t clk, pll;
  uint32_t v, w;

  digitalWrite(LED_PIN, HIGH);

  // --- identification / general ------------------------------------------
  if (!strcmp(cmd, "ID?") || !strcmp(cmd, "ID"))
  {
    Serial.print(F("ID " FW_NAME " " FW_VERSION " "));
    Serial.println(deviceFound ? 1 : 0);
    ok();
  }
  else if (!strcmp(cmd, "PING")) ok();
  else if (!strcmp(cmd, "HELP") || !strcmp(cmd, "?"))
  {
    Serial.println(F("# ID? PING STATUS? CLRSTKY CFG? SCAN"));
    Serial.println(F("# INIT load(1=6pF,2=8pF,3=10pF) xtalHz corrPpb | RESET"));
    Serial.println(F("# FREQ clk f | FREQM clk f pllF | PLL a|b f | PLLRST a|b   (f in 0.01 Hz)"));
    Serial.println(F("# PLLIN a|b 0=XO,1=CLKIN | MSSRC clk a|b | OE clk 0|1 | DRV clk 0..3"));
    Serial.println(F("# INV clk 0|1 | PWR clk 0|1 | DIS clk 0..3 | SRC clk 0..3 | INT clk 0|1"));
    Serial.println(F("# PHASE clk 0..127 | FANOUT 0=CLKIN,1=XO,2=MS 0|1"));
    Serial.println(F("# CORR ppb 0=XO,1=CLKIN | REF 0|1 hz | VCXO pllF ppm | SS 0..2 amount(0.01%)"));
    Serial.println(F("# RD reg | WR reg val | DUMP | SAVE | LOAD | ERASE | AUTOLOAD 0|1"));
    ok();
  }
  else if (!strcmp(cmd, "SCAN"))
  {
    for (uint8_t a = 1; a < 127; a++)
    {
      Wire.beginTransmission(a);
      if (Wire.endTransmission() == 0)
      {
        Serial.print(F("I2C 0x"));
        printHex2(a);
        Serial.println();
      }
    }
    ok();
  }
  else if (!strcmp(cmd, "INIT"))
  {
    if (!needArgs(3)) goto done;
    int32_t corr;
    if (!argNum(1, 3, &v)) goto done;
    if (v < 1) { err(F("VALUE")); goto done; }
    if (!argNum(2, 100000000UL, &w)) goto done;
    if (!parseI32(tok[3], &corr)) { err(F("VALUE")); goto done; }
    Config keep = cfg;
    cfgDefaults();
    cfg.autoload = keep.autoload;
    cfg.load = (uint8_t)v;
    cfg.xtal = w;
    cfg.corr = corr;
    deviceFound = si5351.init(loadBits(cfg.load), cfg.xtal, cfg.corr);
    if (deviceFound) ok(); else err(F("NODEV"));
  }
  else if (!strcmp(cmd, "RESET"))
  {
    if (!needDevice()) goto done;
    si5351.reset();
    Config keep = cfg;
    cfgDefaults();
    cfg.autoload = keep.autoload;
    cfg.load = keep.load; cfg.xtal = keep.xtal; cfg.corr = keep.corr;
    cfg.clkin = keep.clkin; cfg.corrClkin = keep.corrClkin; cfg.pllInput = keep.pllInput;
    okOrI2c();
  }
  else if (!strcmp(cmd, "STATUS?") || !strcmp(cmd, "STATUS"))
  {
    if (!needDevice()) goto done;
    printStatus();
    okOrI2c();
  }
  else if (!strcmp(cmd, "CLRSTKY"))
  {
    if (!needDevice()) goto done;
    si5351.si5351_write(SI5351_INTERRUPT_STATUS, 0);
    okOrI2c();
  }
  else if (!strcmp(cmd, "CFG?") || !strcmp(cmd, "CFG"))
  {
    if (deviceFound) syncEnableFromChip();
    printConfig();
    ok();
  }

  // --- frequencies and PLLs --------------------------------------------------
  else if (!strcmp(cmd, "FREQ"))
  {
    uint64_t f;
    if (!needArgs(2) || !needDevice() || !argClk(1, &clk)) goto done;
    if (!parseU64(tok[2], &f)) { err(F("VALUE")); goto done; }
    if (si5351.set_freq(f, (enum si5351_clock)clk)) { err(F("FREQ")); goto done; }
    cfg.clk[clk].freq = f;
    cfg.clk[clk].flags &= ~CF_MANUAL;
    syncEnableFromChip();
    okOrI2c();
  }
  else if (!strcmp(cmd, "FREQM"))
  {
    uint64_t f, pf;
    if (!needArgs(3) || !needDevice() || !argClk(1, &clk)) goto done;
    if (!parseU64(tok[2], &f) || !parseU64(tok[3], &pf)) { err(F("VALUE")); goto done; }
    if (si5351.set_freq_manual(f, pf, (enum si5351_clock)clk)) { err(F("FREQ")); goto done; }
    cfg.clk[clk].freq = f;
    cfg.clk[clk].flags |= CF_MANUAL;
    cfg.pllFreq[(cfg.clk[clk].flags & CF_PLLB) ? 1 : 0] = pf;
    syncEnableFromChip();
    okOrI2c();
  }
  else if (!strcmp(cmd, "PLL"))
  {
    uint64_t f;
    if (!needArgs(2) || !needDevice() || !argPll(1, &pll)) goto done;
    if (!parseU64(tok[2], &f)) { err(F("VALUE")); goto done; }
    si5351.set_pll(f, (enum si5351_pll)pll);
    cfg.pllFreq[pll] = f;
    okOrI2c();
  }
  else if (!strcmp(cmd, "PLLRST"))
  {
    if (!needArgs(1) || !needDevice() || !argPll(1, &pll)) goto done;
    si5351.pll_reset((enum si5351_pll)pll);
    okOrI2c();
  }
  else if (!strcmp(cmd, "PLLIN"))
  {
    if (!needArgs(2) || !needDevice() || !argPll(1, &pll) || !argNum(2, 1, &v)) goto done;
    si5351.set_pll_input((enum si5351_pll)pll, (enum si5351_pll_input)v);
    if (v) cfg.pllInput |= (1 << pll); else cfg.pllInput &= ~(1 << pll);
    okOrI2c();
  }
  else if (!strcmp(cmd, "MSSRC"))
  {
    if (!needArgs(2) || !needDevice() || !argClk(1, &clk) || !argPll(2, &pll)) goto done;
    si5351.set_ms_source((enum si5351_clock)clk, (enum si5351_pll)pll);
    if (pll) cfg.clk[clk].flags |= CF_PLLB; else cfg.clk[clk].flags &= ~CF_PLLB;
    okOrI2c();
  }

  // --- per output settings ---------------------------------------------------
  else if (!strcmp(cmd, "OE"))
  {
    if (!needArgs(2) || !needDevice() || !argClk(1, &clk) || !argNum(2, 1, &v)) goto done;
    si5351.output_enable((enum si5351_clock)clk, (uint8_t)v);
    if (v) cfg.clk[clk].flags |= CF_ENABLE; else cfg.clk[clk].flags &= ~CF_ENABLE;
    okOrI2c();
  }
  else if (!strcmp(cmd, "DRV"))
  {
    if (!needArgs(2) || !needDevice() || !argClk(1, &clk) || !argNum(2, 3, &v)) goto done;
    si5351.drive_strength((enum si5351_clock)clk, (enum si5351_drive)v);
    cfg.clk[clk].drive = (uint8_t)v;
    okOrI2c();
  }
  else if (!strcmp(cmd, "INV"))
  {
    if (!needArgs(2) || !needDevice() || !argClk(1, &clk) || !argNum(2, 1, &v)) goto done;
    si5351.set_clock_invert((enum si5351_clock)clk, (uint8_t)v);
    if (v) cfg.clk[clk].flags |= CF_INVERT; else cfg.clk[clk].flags &= ~CF_INVERT;
    okOrI2c();
  }
  else if (!strcmp(cmd, "PWR"))
  {
    if (!needArgs(2) || !needDevice() || !argClk(1, &clk) || !argNum(2, 1, &v)) goto done;
    si5351.set_clock_pwr((enum si5351_clock)clk, (uint8_t)v);
    if (v) cfg.clk[clk].flags &= ~CF_PWRDOWN; else cfg.clk[clk].flags |= CF_PWRDOWN;
    okOrI2c();
  }
  else if (!strcmp(cmd, "DIS"))
  {
    if (!needArgs(2) || !needDevice() || !argClk(1, &clk) || !argNum(2, 3, &v)) goto done;
    si5351.set_clock_disable((enum si5351_clock)clk, (enum si5351_clock_disable)v);
    cfg.clk[clk].disable = (uint8_t)v;
    okOrI2c();
  }
  else if (!strcmp(cmd, "SRC"))
  {
    if (!needArgs(2) || !needDevice() || !argClk(1, &clk) || !argNum(2, 3, &v)) goto done;
    si5351.set_clock_source((enum si5351_clock)clk, (enum si5351_clock_source)v);
    cfg.clk[clk].source = (uint8_t)v;
    okOrI2c();
  }
  else if (!strcmp(cmd, "INT"))
  {
    if (!needArgs(2) || !needDevice() || !argClk(1, &clk) || !argNum(2, 1, &v)) goto done;
    si5351.set_int((enum si5351_clock)clk, (uint8_t)v);
    if (v) cfg.clk[clk].flags |= CF_INT; else cfg.clk[clk].flags &= ~CF_INT;
    okOrI2c();
  }
  else if (!strcmp(cmd, "PHASE"))
  {
    if (!needArgs(2) || !needDevice() || !argClk(1, &clk) || !argNum(2, 127, &v)) goto done;
    if (clk > 5) { err(F("CLK")); goto done; }
    si5351.set_phase((enum si5351_clock)clk, (uint8_t)v);
    cfg.clk[clk].phase = (uint8_t)v;
    okOrI2c();
  }
  else if (!strcmp(cmd, "FANOUT"))
  {
    if (!needArgs(2) || !needDevice() || !argNum(1, 2, &w) || !argNum(2, 1, &v)) goto done;
    si5351.set_clock_fanout((enum si5351_clock_fanout)w, (uint8_t)v);
    if (v) cfg.fanout |= (1 << w); else cfg.fanout &= ~(1 << w);
    okOrI2c();
  }

  // --- references, calibration, VCXO, spread spectrum ------------------------
  else if (!strcmp(cmd, "CORR"))
  {
    int32_t corr;
    if (!needArgs(2) || !needDevice()) goto done;
    if (!parseI32(tok[1], &corr)) { err(F("VALUE")); goto done; }
    if (!argNum(2, 1, &v)) goto done;
    si5351.set_correction(corr, (enum si5351_pll_input)v);
    if (v) cfg.corrClkin = corr; else cfg.corr = corr;
    okOrI2c();
  }
  else if (!strcmp(cmd, "REF"))
  {
    if (!needArgs(2) || !needDevice() || !argNum(1, 1, &w) || !argNum(2, 100000000UL, &v)) goto done;
    si5351.set_ref_freq(v, (enum si5351_pll_input)w);
    // set_ref_freq() only stores the value: replan both PLLs with it
    si5351.set_pll(si5351.plla_freq, SI5351_PLLA);
    si5351.set_pll(si5351.pllb_freq, SI5351_PLLB);
    if (w) cfg.clkin = v; else cfg.xtal = v;
    okOrI2c();
  }
  else if (!strcmp(cmd, "VCXO"))
  {
    uint64_t pf;
    if (!needArgs(2) || !needDevice()) goto done;
    if (!parseU64(tok[1], &pf)) { err(F("VALUE")); goto done; }
    if (!argNum(2, 240, &v)) goto done;
    if (si5351.set_vcxo(pf, (uint8_t)v)) { err(F("VCXO")); goto done; }
    cfg.vcxoPpm = (uint8_t)v;
    cfg.pllFreq[1] = pf;
    okOrI2c();
  }
  else if (!strcmp(cmd, "SS"))
  {
    if (!needDevice() || !needArgs(1) || !argNum(1, 2, &w)) goto done;
    v = 0;
    if (w && (!needArgs(2) || !argNum(2, 500, &v))) goto done;   // up to 5.00 %
    if (applySpread((uint8_t)w, (uint16_t)v)) { err(F("SS")); goto done; }
    cfg.ssMode = (uint8_t)w;
    cfg.ssAmount = (uint16_t)v;
    okOrI2c();
  }

  // --- raw registers -----------------------------------------------------------
  else if (!strcmp(cmd, "RD"))
  {
    if (!needArgs(1) || !needDevice() || !argNum(1, 255, &w)) goto done;
    uint8_t val = si5351.si5351_read((uint8_t)w);
    Serial.print(F("REG "));
    Serial.print(w);
    Serial.print(' ');
    Serial.println(val);
    okOrI2c();
  }
  else if (!strcmp(cmd, "WR"))
  {
    if (!needArgs(2) || !needDevice() || !argNum(1, 255, &w) || !argNum(2, 255, &v)) goto done;
    si5351.si5351_write((uint8_t)w, (uint8_t)v);
    okOrI2c();
  }
  else if (!strcmp(cmd, "DUMP"))
  {
    if (!needDevice()) goto done;
    // 16 registers per line: "DUMP <first> hh hh ..."
    for (uint16_t base = 0; base < 188; base += 16)
    {
      Serial.print(F("DUMP "));
      Serial.print(base);
      for (uint16_t r = base; r < base + 16 && r < 188; r++)
      {
        Serial.print(' ');
        printHex2(si5351.si5351_read((uint8_t)r));
      }
      Serial.println();
    }
    okOrI2c();
  }

  // --- EEPROM --------------------------------------------------------------------
  else if (!strcmp(cmd, "SAVE"))
  {
    if (deviceFound) syncEnableFromChip();
    cfgSave();
    ok();
  }
  else if (!strcmp(cmd, "LOAD"))
  {
    Config c;
    if (!cfgLoad(&c)) { err(F("NOCFG")); goto done; }
    cfg = c;
    if (applyConfig()) ok(); else err(F("NODEV"));
  }
  else if (!strcmp(cmd, "ERASE"))
  {
    for (uint16_t i = 0; i < sizeof(Config); i++) EEPROM.update(CFG_ADDR + i, 0xFF);
    ok();
  }
  else if (!strcmp(cmd, "AUTOLOAD"))
  {
    if (!needArgs(1) || !argNum(1, 1, &v)) goto done;
    cfg.autoload = (uint8_t)v;
    // Store only the flag when a valid configuration is already in EEPROM
    Config c;
    if (cfgLoad(&c))
    {
      c.autoload = cfg.autoload;
      c.crc = crc8((const uint8_t *)&c, sizeof(Config) - 1);
      EEPROM.put(CFG_ADDR, c);
    }
    ok();
  }
  else
  {
    err(F("UNKNOWN"));
  }

done:
  digitalWrite(LED_PIN, LOW);
}

// ---------------------------------------------------------------------------

void setup()
{
  pinMode(LED_PIN, OUTPUT);
  Serial.begin(38400);

  Config c;
  bool stored = cfgLoad(&c);
  if (stored && c.autoload)
  {
    cfg = c;
    applyConfig();
  }
  else
  {
    cfgDefaults();
    if (stored) cfg.autoload = 0;
    deviceFound = si5351.init(loadBits(cfg.load), cfg.xtal, cfg.corr);
  }

  Serial.print(F("READY " FW_NAME " " FW_VERSION " "));
  Serial.println(deviceFound ? 1 : 0);
}

void loop()
{
  while (Serial.available())
  {
    char ch = (char)Serial.read();
    if (ch == '\r' || ch == '\n')
    {
      if (lineLen)
      {
        line[lineLen] = 0;
        handleLine(line);
        lineLen = 0;
      }
    }
    else if (lineLen < LINE_MAX)
    {
      line[lineLen++] = ch;
    }
  }
}
