using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace MochiCatPet
{
    public enum SoftnessPreset
    {
        Pudding = 0, // 融化布丁：超软超晃
        Mochi = 1,   // 软糯麻薯：默认平衡果冻
        Jelly = 2    // 弹力果冻：更有弹性更Q弹
    }

    public enum SizePreset
    {
        Mini = 0,
        Small = 1,
        Medium = 2,
        Large = 3,
        Giant = 4
    }

    public sealed class PetSettings
    {
        public int SoftnessPercent = 55; // 0 = 最Q弹紧实, 55 = 默认软糯麻薯, 85 = 融化布丁, 100 = 极限软史莱姆
        public SizePreset Size = SizePreset.Medium;
        public string DefaultSkinId = "default";
        public bool AutoHop = true;
        public bool WindowLedges = true;
        public bool HoverInteract = true;
        public bool ChaseCursor = false;
        public bool DynamicExpressions = true;
        public bool SoundEnabled = true;
        public bool AlwaysOnTop = true;
        public bool ClickThrough = false;

        // Floating juggle mini-game local best record
        public double BestJuggleSeconds = 0.0;
        public int BestJuggleCount = 0;

        public static int ClampSoftness(int pct)
        {
            if (pct < 0) return 0;
            if (pct > 100) return 100;
            return pct;
        }

        public static string DescribeSoftness(int pct)
        {
            pct = ClampSoftness(pct);
            if (pct <= 15) return "高弹硬果冻";
            if (pct <= 35) return "弹力果冻";
            if (pct <= 65) return "软糯麻薯";
            if (pct <= 88) return "融化布丁";
            return "极限史莱姆";
        }

        public float GetPetPixelSize(float dpiScale)
        {
            return GetPixelSizeForPreset(Size, dpiScale);
        }

        public static float GetPixelSizeForPreset(SizePreset preset, float dpiScale)
        {
            float baseLogical;
            switch (preset)
            {
                case SizePreset.Mini: baseLogical = 92f; break;
                case SizePreset.Small: baseLogical = 118f; break;
                case SizePreset.Large: baseLogical = 185f; break;
                case SizePreset.Giant: baseLogical = 235f; break;
                default: baseLogical = 148f; break;
            }
            float scale = Math.Max(1.0f, Math.Min(2.25f, dpiScale));
            return (float)Math.Round(baseLogical * scale);
        }

        public static string GetSettingsPath()
        {
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "settings.ini");
        }

        public void Save()
        {
            try
            {
                string path = GetSettingsPath();
                string[] lines = new string[]
                {
                    "SoftnessPercent=" + ClampSoftness(SoftnessPercent).ToString(CultureInfo.InvariantCulture),
                    "Size=" + ((int)Size).ToString(CultureInfo.InvariantCulture),
                    "DefaultSkinId=" + (DefaultSkinId ?? "default"),
                    "AutoHop=" + (AutoHop ? "1" : "0"),
                    "WindowLedges=" + (WindowLedges ? "1" : "0"),
                    "HoverInteract=" + (HoverInteract ? "1" : "0"),
                    "ChaseCursor=" + (ChaseCursor ? "1" : "0"),
                    "DynamicExpressions=" + (DynamicExpressions ? "1" : "0"),
                    "SoundEnabled=" + (SoundEnabled ? "1" : "0"),
                    "AlwaysOnTop=" + (AlwaysOnTop ? "1" : "0"),
                    "ClickThrough=" + (ClickThrough ? "1" : "0"),
                    "BestJuggleSeconds=" + BestJuggleSeconds.ToString("F3", CultureInfo.InvariantCulture),
                    "BestJuggleCount=" + BestJuggleCount.ToString(CultureInfo.InvariantCulture)
                };
                File.WriteAllLines(path, lines);
            }
            catch
            {
            }
        }

        public static PetSettings Load()
        {
            PetSettings s = new PetSettings();
            try
            {
                string path = GetSettingsPath();
                if (!File.Exists(path)) return s;
                string[] lines = File.ReadAllLines(path);
                Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i].Trim();
                    if (line.Length == 0 || line[0] == '#') continue;
                    int eq = line.IndexOf('=');
                    if (eq > 0)
                    {
                        map[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
                    }
                }

                int iv;
                double dv;
                string val;
                if (map.TryGetValue("SoftnessPercent", out val) && int.TryParse(val, out iv))
                    s.SoftnessPercent = ClampSoftness(iv);
                else if (map.TryGetValue("Softness", out val) && int.TryParse(val, out iv) && iv >= 0 && iv <= 2)
                {
                    // Migrate legacy 3-level preset cleanly
                    if (iv == 0) s.SoftnessPercent = 85;
                    else if (iv == 2) s.SoftnessPercent = 20;
                    else s.SoftnessPercent = 55;
                }
                if (map.TryGetValue("Size", out val) && int.TryParse(val, out iv) && iv >= 0 && iv <= 4)
                    s.Size = (SizePreset)iv;
                if (map.TryGetValue("DefaultSkinId", out val) && val.Length > 0)
                    s.DefaultSkinId = val;
                if (map.TryGetValue("AutoHop", out val)) s.AutoHop = val != "0";
                if (map.TryGetValue("WindowLedges", out val)) s.WindowLedges = val != "0";
                if (map.TryGetValue("HoverInteract", out val)) s.HoverInteract = val != "0";
                if (map.TryGetValue("ChaseCursor", out val)) s.ChaseCursor = val == "1";
                if (map.TryGetValue("DynamicExpressions", out val)) s.DynamicExpressions = val != "0";
                if (map.TryGetValue("SoundEnabled", out val)) s.SoundEnabled = val != "0";
                if (map.TryGetValue("AlwaysOnTop", out val)) s.AlwaysOnTop = val != "0";
                if (map.TryGetValue("ClickThrough", out val)) s.ClickThrough = val == "1";
                if (map.TryGetValue("BestJuggleSeconds", out val) &&
                    double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out dv) && dv >= 0.0)
                    s.BestJuggleSeconds = dv;
                if (map.TryGetValue("BestJuggleCount", out val) && int.TryParse(val, out iv) && iv >= 0)
                    s.BestJuggleCount = iv;
            }
            catch
            {
            }
            return s;
        }
    }
}
