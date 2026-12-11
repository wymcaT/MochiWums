using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace MochiCatPet
{
    public sealed class PetManager : ApplicationContext
    {
        private const int MaxWumCount = 8;

        // Per-wum commands (when right-clicking a specific wum)
        private const uint CMD_ONE_BOUNCE = 1001;
        private const uint CMD_ONE_SIZE_BASE = 1100;      // 1100..1104
        private const uint CMD_ONE_SOFT_SLIDER = 1200;    // Live 0-100% slider window
        private const uint CMD_ONE_SOFT_PCT_BASE = 1210;  // 1210..1216 quick percentages
        private const uint CMD_ONE_IMPORT_FILE = 1301;
        private const uint CMD_ONE_IMPORT_FOLDER = 1302;
        private const uint CMD_RECYCLE_ONE = 1401;
        private const uint CMD_ONE_SKIN_BASE = 2000;      // 2000..2499

        // Global / multi-wum commands
        private const uint CMD_ALL_BOUNCE = 101;
        private const uint CMD_MUTE = 102;
        private const uint CMD_SPAWN_MORE = 103;
        private const uint CMD_SPAWN_RANDOM_SKIN = 104;
        private const uint CMD_SOCIAL_DANCE = 105;
        private const uint CMD_TRIM_CATS = 106;
        private const uint CMD_OPEN_SKINS_FOLDER = 107;
        private const uint CMD_IMPORT_FILE_GLOBAL = 108;
        private const uint CMD_IMPORT_FOLDER_GLOBAL = 109;
        private const uint CMD_RESET_JUGGLE_RECORD = 110;

        private const uint CMD_ALL_SOFT_SLIDER = 200;     // Live 0-100% slider window (all wums)
        private const uint CMD_ALL_SOFT_PCT_BASE = 210;   // 210..216 quick percentages
        private const uint CMD_ALL_SIZE_BASE = 300;       // 300..304
        private const uint CMD_AUTO_HOP = 401;
        private const uint CMD_LEDGES = 402;
        private const uint CMD_HOVER = 403;
        private const uint CMD_CHASE = 404;
        private const uint CMD_EXPR = 405;
        private const uint CMD_CLICK_THROUGH = 601;
        private const uint CMD_TOPMOST = 602;
        private const uint CMD_RESET_FLOOR = 603;
        private const uint CMD_EXIT = 999;

        private const uint CMD_ALL_SKIN_BASE = 3000;   // 3000..3499
        private const uint CMD_SPAWN_SKIN_BASE = 4000; // 4000..4499

        private readonly SkinManager _skinManager;
        private readonly PetSettings _settings;
        private readonly SoundSynth _sound;
        private readonly WindowLedgeTracker _ledgeTracker;
        private readonly JuggleHudWindow _juggleHud;
        private readonly List<CatAgent> _cats = new List<CatAgent>();
        private readonly Random _rng = new Random();
        private readonly Stopwatch _clock = new Stopwatch();
        private readonly Timer _tickTimer;
        private readonly NotifyIcon _trayIcon;
        private readonly MenuHostForm _menuHost;
        private readonly float _dpiScale;

        private static readonly int[] SoftQuickPcts = new int[] { 10, 25, 40, 55, 70, 85, 100 };
        private static readonly string[] SoftQuickLabels = new string[]
        {
            "10%（高弹硬果冻）",
            "25%（弹力果冻）",
            "40%",
            "55%（默认 · 软糯麻薯）",
            "70%",
            "85%（融化布丁）",
            "100%（极限史莱姆）"
        };

        private double _lastTickSec;
        private double _lastLedgeRefreshSec = -10.0;
        private double _lastMonitorRefreshSec = -10.0;
        private Rectangle[] _workAreas;
        private Rectangle _primaryWorkArea;
        private SoftnessSliderForm _activeSlider;
        private Point _lastMenuPos;
        private bool _disposed;
        private bool _menuOpen;
        private bool _exiting;

        // Floating juggle challenge state ("wum数量 >= 2 且全员悬空 >= 5 秒开始计时")
        private double _juggleAirborneSec;
        private bool _juggleActive;
        private int _juggleActiveCount;
        private JuggleHudMode _juggleResultMode = JuggleHudMode.Hidden;
        private float _juggleResultTimer;
        private double _juggleLastScore;
        private float _juggleHudAlpha;

        // Hidden activatable owner window (no WS_EX_NOACTIVATE) dedicated to native TrackPopupMenuEx & dialogs
        private sealed class MenuHostForm : Form
        {
            public MenuHostForm()
            {
                FormBorderStyle = FormBorderStyle.None;
                ShowInTaskbar = false;
                StartPosition = FormStartPosition.Manual;
                Size = new Size(1, 1);
                Location = new Point(-32000, -32000);
                TopMost = true;
            }

            protected override CreateParams CreateParams
            {
                get
                {
                    CreateParams cp = base.CreateParams;
                    cp.ExStyle |= Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_TOPMOST;
                    return cp;
                }
            }
        }

        public PetManager(string assetsDir, string skinsDir)
        {
            _dpiScale = Win32.GetSystemScale();
            _settings = PetSettings.Load();
            _skinManager = new SkinManager(assetsDir, skinsDir);
            _sound = new SoundSynth();
            _ledgeTracker = new WindowLedgeTracker();
            _juggleHud = new JuggleHudWindow(_dpiScale);

            _menuHost = new MenuHostForm();
            IntPtr h = _menuHost.Handle;
            if (h == IntPtr.Zero) { }

            _trayIcon = new NotifyIcon();
            string icoPath = Path.Combine(assetsDir, "tray_icon.ico");
            if (File.Exists(icoPath))
            {
                _trayIcon.Icon = new Icon(icoPath);
            }
            else
            {
                _trayIcon.Icon = SystemIcons.Application;
            }
            _trayIcon.Text = "软软wum（左键拎起甩飞/戳戳 · 滑过摸摸揉揉 · 右键单只编辑/换皮肤）";
            _trayIcon.Visible = true;
            _trayIcon.MouseUp += delegate(object sender, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Right)
                {
                    Win32.POINT pt;
                    Win32.GetCursorPos(out pt);
                    ShowNativeContextMenu(pt.X, pt.Y, null);
                }
                else if (e.Button == MouseButtons.Left)
                {
                    if (_cats.Count > 0 && !_cats[0].IsDissolving)
                    {
                        _cats[0].TriggerPlayfulBounce(_clock.Elapsed.TotalSeconds);
                    }
                }
            };

            // Spawn the first 软软wum near bottom-right of primary screen with a cute entrance bounce!
            _workAreas = Win32.GetAllMonitorWorkAreas(out _primaryWorkArea);
            Rectangle wa = _primaryWorkArea;
            SkinEntry defaultSkin = _skinManager.GetByIdOrDefault(_settings.DefaultSkinId);
            float petW = _settings.GetPetPixelSize(_dpiScale);
            float startX = wa.Right - petW * 1.45f;
            float startY = wa.Bottom - petW * 1.15f;
            CatAgent first = SpawnCat(defaultSkin, _settings.Size, _settings.SoftnessPercent, startX, startY);
            first.Mesh.ApplySquishWave(120f * (petW / 160f));
            first.Particles.SpawnSparkle(first.Mesh.ComX, first.Mesh.MinY, petW / 160f, 3);

            Win32.timeBeginPeriod(1);
            _clock.Start();
            _lastTickSec = 0.0;

            _tickTimer = new Timer();
            _tickTimer.Interval = 15; // ~60fps smooth loop
            _tickTimer.Tick += OnTick;
            _tickTimer.Start();
        }

        private CatAgent SpawnCat(SkinEntry skin, SizePreset sizePreset, int softnessPercent, float x, float bottomY)
        {
            if (skin == null) skin = _skinManager.GetByIdOrDefault("default");
            CatTextureSet textures = _skinManager.LoadTextures(skin);
            CatAgent cat = new CatAgent(
                skin,
                textures,
                _settings,
                _sound,
                _rng,
                sizePreset,
                softnessPercent,
                _dpiScale,
                x,
                bottomY,
                OnCatRightClick);
            _cats.Add(cat);
            cat.Window.SuspendHitTest = _menuOpen;
            return cat;
        }

        private void OnCatRightClick(CatAgent cat, int sx, int sy)
        {
            if (_disposed || _exiting || _menuOpen || cat.IsDissolving) return;
            _menuHost.BeginInvoke((Action)delegate()
            {
                ShowNativeContextMenu(sx, sy, cat);
            });
        }

        private void ShowNativeContextMenu(int sx, int sy, CatAgent targetCat)
        {
            if (_disposed || _exiting || _menuOpen) return;

            // Refresh skins folder dynamically in case user dropped new files into skins\ manually!
            _skinManager.Refresh();

            IntPtr hMenu = Win32.CreatePopupMenu();
            if (hMenu == IntPtr.Zero) return;

            try
            {
                _lastMenuPos = new Point(sx, sy);
                int active = ActiveCatCount();
                string[] sizeLabels = new string[] { "迷你", "小号", "标准（默认）", "大号", "巨无霸" };

                // === SECTION 1: Individual Wum Editing (when right-clicking a specific wum!) ===
                if (targetCat != null && !targetCat.IsDissolving)
                {
                    string skinName = targetCat.CurrentSkin != null ? targetCat.CurrentSkin.DisplayName : "经典软软wum";
                    AppendItem(hMenu, 0, "【当前这只：" + skinName + "】", false, false);
                    AppendItem(hMenu, CMD_ONE_BOUNCE, "✨ 弹一下这只 wum", false, true);

                    // Individual skin submenu
                    IntPtr hOneSkin = Win32.CreatePopupMenu();
                    int skinLimit = Math.Min(_skinManager.Skins.Count, 480);
                    for (int i = 0; i < skinLimit; i++)
                    {
                        SkinEntry sk = _skinManager.Skins[i];
                        bool isCur = targetCat.CurrentSkin != null && string.Equals(targetCat.CurrentSkin.Id, sk.Id, StringComparison.OrdinalIgnoreCase);
                        AppendItem(hOneSkin, CMD_ONE_SKIN_BASE + (uint)i, sk.DisplayName, isCur, true);
                    }
                    Win32.AppendMenu(hOneSkin, Win32.MF_SEPARATOR, UIntPtr.Zero, null);
                    AppendItem(hOneSkin, CMD_ONE_IMPORT_FILE, "📁 导入单个皮肤图片...", false, true);
                    AppendItem(hOneSkin, CMD_ONE_IMPORT_FOLDER, "📂 选择文件夹批量导入皮肤...", false, true);
                    AppendItem(hOneSkin, CMD_OPEN_SKINS_FOLDER, "🗂️ 打开皮肤文件夹", false, true);
                    Win32.AppendMenu(hMenu, Win32.MF_POPUP, new UIntPtr((ulong)hOneSkin.ToInt64()), "🎨 更换这只的皮肤");

                    // Individual size submenu
                    IntPtr hOneSize = Win32.CreatePopupMenu();
                    for (int i = 0; i < sizeLabels.Length; i++)
                    {
                        AppendItem(hOneSize, CMD_ONE_SIZE_BASE + (uint)i, sizeLabels[i], ((int)targetCat.IndividualSize == i), true);
                    }
                    Win32.AppendMenu(hMenu, Win32.MF_POPUP, new UIntPtr((ulong)hOneSize.ToInt64()), "📏 调整这只的大小");

                    // Individual softness submenu (live 0-100% slider + quick percentage picks!)
                    IntPtr hOneSoft = Win32.CreatePopupMenu();
                    AppendItem(hOneSoft, CMD_ONE_SOFT_SLIDER, "🎚️ 打开实时滑条调节 (0%~100%)...", false, true);
                    Win32.AppendMenu(hOneSoft, Win32.MF_SEPARATOR, UIntPtr.Zero, null);
                    for (int i = 0; i < SoftQuickPcts.Length; i++)
                    {
                        AppendItem(hOneSoft, CMD_ONE_SOFT_PCT_BASE + (uint)i, SoftQuickLabels[i], targetCat.IndividualSoftnessPercent == SoftQuickPcts[i], true);
                    }
                    string oneSoftTitle = string.Format("🍮 调整这只的软度（{0}%）", targetCat.IndividualSoftnessPercent);
                    Win32.AppendMenu(hMenu, Win32.MF_POPUP, new UIntPtr((ulong)hOneSoft.ToInt64()), oneSoftTitle);

                    string recycleText = (active <= 1) ? "💨 回收这只软软wum（并退出）" : "💨 回收这只软软wum";
                    AppendItem(hMenu, CMD_RECYCLE_ONE, recycleText, false, true);

                    Win32.AppendMenu(hMenu, Win32.MF_SEPARATOR, UIntPtr.Zero, null);
                }
                else
                {
                    AppendItem(hMenu, CMD_ALL_BOUNCE, "✨ 逗所有 wum 弹一下", false, true);
                }

                // === SECTION 2: Common Actions & Summoning ===
                AppendItem(hMenu, CMD_MUTE, _settings.SoundEnabled ? "🔇 静音" : "🔇 静音（已静音）", !_settings.SoundEnabled, true);
                AppendItem(hMenu, CMD_SPAWN_MORE, string.Format("🐾 再召唤一只软软wum（{0}/{1}）", active, MaxWumCount), false, active < MaxWumCount);

                if (_skinManager.Skins.Count > 1)
                {
                    AppendItem(hMenu, CMD_SPAWN_RANDOM_SKIN, "🎲 召唤随机皮肤软软wum", false, active < MaxWumCount);

                    IntPtr hSpawnSkin = Win32.CreatePopupMenu();
                    int limit = Math.Min(_skinManager.Skins.Count, 480);
                    for (int i = 0; i < limit; i++)
                    {
                        AppendItem(hSpawnSkin, CMD_SPAWN_SKIN_BASE + (uint)i, _skinManager.Skins[i].DisplayName, false, active < MaxWumCount);
                    }
                    Win32.AppendMenu(hMenu, Win32.MF_POPUP, new UIntPtr((ulong)hSpawnSkin.ToInt64()), "🌟 按皮肤召唤一只 wum");
                }

                if (active > 1)
                {
                    AppendItem(hMenu, CMD_SOCIAL_DANCE, "💞 让 wum 们一起跳摇摆舞", false, true);
                    AppendItem(hMenu, CMD_TRIM_CATS, "🧹 收回多余 wum（只留一只）", false, true);
                }

                Win32.AppendMenu(hMenu, Win32.MF_SEPARATOR, UIntPtr.Zero, null);

                // === SECTION 3: Skins & Global Settings Submenu ===
                IntPtr hGlobal = Win32.CreatePopupMenu();
                AppendItem(hGlobal, CMD_ALL_BOUNCE, "✨ 全部弹一下", false, true);
                AppendItem(hGlobal, CMD_AUTO_HOP, "🤸 自己跳来跳去 & 待机卖萌", _settings.AutoHop, true);
                AppendItem(hGlobal, CMD_LEDGES, "🪟 可以跳上窗口顶部", _settings.WindowLedges, true);
                AppendItem(hGlobal, CMD_HOVER, "🖐️ 鼠标滑过可摸摸 / 揉揉", _settings.HoverInteract, true);
                AppendItem(hGlobal, CMD_CHASE, "🎯 追着鼠标跑", _settings.ChaseCursor, true);
                AppendItem(hGlobal, CMD_EXPR, "😊 动态小表情（眨眼 / 害羞 / 困）", _settings.DynamicExpressions, true);
                Win32.AppendMenu(hGlobal, Win32.MF_SEPARATOR, UIntPtr.Zero, null);

                // Unified skin / import submenu
                IntPtr hAllSkin = Win32.CreatePopupMenu();
                int allSkinLimit = Math.Min(_skinManager.Skins.Count, 480);
                for (int i = 0; i < allSkinLimit; i++)
                {
                    SkinEntry sk = _skinManager.Skins[i];
                    bool isDef = string.Equals(_settings.DefaultSkinId, sk.Id, StringComparison.OrdinalIgnoreCase);
                    AppendItem(hAllSkin, CMD_ALL_SKIN_BASE + (uint)i, sk.DisplayName, isDef, true);
                }
                Win32.AppendMenu(hAllSkin, Win32.MF_SEPARATOR, UIntPtr.Zero, null);
                AppendItem(hAllSkin, CMD_IMPORT_FILE_GLOBAL, "📁 导入单个皮肤图片...", false, true);
                AppendItem(hAllSkin, CMD_IMPORT_FOLDER_GLOBAL, "📂 选择文件夹批量导入皮肤...", false, true);
                AppendItem(hAllSkin, CMD_OPEN_SKINS_FOLDER, "🗂️ 打开皮肤文件夹", false, true);
                Win32.AppendMenu(hGlobal, Win32.MF_POPUP, new UIntPtr((ulong)hAllSkin.ToInt64()), "🎨 皮肤库 / 全部换肤");

                IntPtr hAllSize = Win32.CreatePopupMenu();
                for (int i = 0; i < sizeLabels.Length; i++)
                {
                    AppendItem(hAllSize, CMD_ALL_SIZE_BASE + (uint)i, sizeLabels[i], ((int)_settings.Size == i), true);
                }
                Win32.AppendMenu(hGlobal, Win32.MF_POPUP, new UIntPtr((ulong)hAllSize.ToInt64()), "📏 全部统一大小");

                IntPtr hAllSoft = Win32.CreatePopupMenu();
                AppendItem(hAllSoft, CMD_ALL_SOFT_SLIDER, "🎚️ 打开实时滑条调节（全部）...", false, true);
                Win32.AppendMenu(hAllSoft, Win32.MF_SEPARATOR, UIntPtr.Zero, null);
                for (int i = 0; i < SoftQuickPcts.Length; i++)
                {
                    AppendItem(hAllSoft, CMD_ALL_SOFT_PCT_BASE + (uint)i, SoftQuickLabels[i], _settings.SoftnessPercent == SoftQuickPcts[i], true);
                }
                string allSoftTitle = string.Format("🍮 全部统一软度（{0}%）", _settings.SoftnessPercent);
                Win32.AppendMenu(hGlobal, Win32.MF_POPUP, new UIntPtr((ulong)hAllSoft.ToInt64()), allSoftTitle);

                Win32.AppendMenu(hGlobal, Win32.MF_SEPARATOR, UIntPtr.Zero, null);
                AppendItem(hGlobal, CMD_CLICK_THROUGH, "👻 鼠标穿透（勿扰模式）", _settings.ClickThrough, true);
                AppendItem(hGlobal, CMD_TOPMOST, "📌 始终置顶", _settings.AlwaysOnTop, true);
                AppendItem(hGlobal, CMD_RESET_FLOOR, "🏠 全部回到桌面底部", false, true);
                if (_settings.BestJuggleSeconds > 0.001)
                {
                    Win32.AppendMenu(hGlobal, Win32.MF_SEPARATOR, UIntPtr.Zero, null);
                    AppendItem(hGlobal, CMD_RESET_JUGGLE_RECORD, "🗑️ 重置浮空挑战最佳纪录", false, true);
                }
                Win32.AppendMenu(hMenu, Win32.MF_POPUP, new UIntPtr((ulong)hGlobal.ToInt64()), "⚙️ 全局设置与皮肤管理");

                // Juggle challenge record info row (2+ wums!)
                string juggleInfo = (_settings.BestJuggleSeconds > 0.001)
                    ? string.Format("🏆 浮空挑战最佳：{0:F2} 秒（{1}只）", _settings.BestJuggleSeconds, Math.Max(2, _settings.BestJuggleCount))
                    : "🎮 浮空挑战：2只以上全抛悬空5秒触发";
                AppendItem(hMenu, 0, juggleInfo, false, false);

                Win32.AppendMenu(hMenu, Win32.MF_SEPARATOR, UIntPtr.Zero, null);
                AppendItem(hMenu, CMD_EXIT, "❌ 退出软软wum", false, true);

                // Suspend hit-testing on all wums so native TrackPopupMenuEx owns 100% of mouse interaction
                SetMenuOpenState(true);
                if (!_menuHost.Visible) _menuHost.Show();
                Win32.SetForegroundWindow(_menuHost.Handle);

                uint cmd = Win32.TrackPopupMenuEx(
                    hMenu,
                    Win32.TPM_LEFTALIGN | Win32.TPM_TOPALIGN | Win32.TPM_RIGHTBUTTON | Win32.TPM_RETURNCMD,
                    sx,
                    sy,
                    _menuHost.Handle,
                    IntPtr.Zero);

                Win32.PostMessage(_menuHost.Handle, Win32.WM_NULL, IntPtr.Zero, IntPtr.Zero);
                if (_menuHost.Visible) _menuHost.Hide();
                SetMenuOpenState(false);

                if (cmd != 0)
                {
                    ExecuteMenuCommand(cmd, targetCat);
                }
            }
            finally
            {
                SetMenuOpenState(false);
                Win32.DestroyMenu(hMenu);
            }
        }

        private static void AppendItem(IntPtr hMenu, uint cmdId, string text, bool isChecked, bool enabled)
        {
            uint flags = Win32.MF_STRING;
            if (isChecked) flags |= Win32.MF_CHECKED;
            if (!enabled) flags |= Win32.MF_GRAYED;
            Win32.AppendMenu(hMenu, flags, new UIntPtr(cmdId), text);
        }

        private void ExecuteMenuCommand(uint cmd, CatAgent targetCat)
        {
            double now = _clock.Elapsed.TotalSeconds;

            // 1. Per-wum skin switch
            if (cmd >= CMD_ONE_SKIN_BASE && cmd < CMD_ONE_SKIN_BASE + 500)
            {
                int idx = (int)(cmd - CMD_ONE_SKIN_BASE);
                if (targetCat != null && !targetCat.IsDissolving && idx >= 0 && idx < _skinManager.Skins.Count)
                {
                    SkinEntry sk = _skinManager.Skins[idx];
                    try
                    {
                        CatTextureSet tex = _skinManager.LoadTextures(sk);
                        targetCat.SetSkin(sk, tex, _dpiScale, now);
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show("加载皮肤失败：" + ex.Message, "软软wum", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                }
                return;
            }

            // 2. Global all-wum skin switch
            if (cmd >= CMD_ALL_SKIN_BASE && cmd < CMD_ALL_SKIN_BASE + 500)
            {
                int idx = (int)(cmd - CMD_ALL_SKIN_BASE);
                if (idx >= 0 && idx < _skinManager.Skins.Count)
                {
                    SkinEntry sk = _skinManager.Skins[idx];
                    try
                    {
                        CatTextureSet tex = _skinManager.LoadTextures(sk);
                        _settings.DefaultSkinId = sk.Id;
                        _settings.Save();
                        for (int i = 0; i < _cats.Count; i++)
                        {
                            if (!_cats[i].IsDissolving) _cats[i].SetSkin(sk, tex, _dpiScale, now);
                        }
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show("加载皮肤失败：" + ex.Message, "软软wum", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                }
                return;
            }

            // 3. Summon a new wum directly with a chosen skin
            if (cmd >= CMD_SPAWN_SKIN_BASE && cmd < CMD_SPAWN_SKIN_BASE + 500)
            {
                int idx = (int)(cmd - CMD_SPAWN_SKIN_BASE);
                if (ActiveCatCount() < MaxWumCount && idx >= 0 && idx < _skinManager.Skins.Count)
                {
                    SpawnWithSkin(_skinManager.Skins[idx], now);
                }
                return;
            }

            // 4. Per-wum size & softness (slider or quick percentage)
            if (cmd >= CMD_ONE_SIZE_BASE && cmd <= CMD_ONE_SIZE_BASE + 4)
            {
                if (targetCat != null && !targetCat.IsDissolving)
                {
                    targetCat.SetIndividualSize((SizePreset)(cmd - CMD_ONE_SIZE_BASE), _dpiScale);
                }
                return;
            }
            if (cmd == CMD_ONE_SOFT_SLIDER)
            {
                if (targetCat != null && !targetCat.IsDissolving)
                {
                    OpenSoftnessSlider(targetCat);
                }
                return;
            }
            if (cmd >= CMD_ONE_SOFT_PCT_BASE && cmd < CMD_ONE_SOFT_PCT_BASE + (uint)SoftQuickPcts.Length)
            {
                if (targetCat != null && !targetCat.IsDissolving)
                {
                    targetCat.SetIndividualSoftnessPercent(SoftQuickPcts[cmd - CMD_ONE_SOFT_PCT_BASE], true);
                }
                return;
            }

            // 5. Global unified size & softness (slider or quick percentage)
            if (cmd >= CMD_ALL_SIZE_BASE && cmd <= CMD_ALL_SIZE_BASE + 4)
            {
                _settings.Size = (SizePreset)(cmd - CMD_ALL_SIZE_BASE);
                _settings.Save();
                for (int i = 0; i < _cats.Count; i++)
                {
                    if (!_cats[i].IsDissolving) _cats[i].SetIndividualSize(_settings.Size, _dpiScale);
                }
                return;
            }
            if (cmd == CMD_ALL_SOFT_SLIDER)
            {
                OpenSoftnessSlider(null);
                return;
            }
            if (cmd >= CMD_ALL_SOFT_PCT_BASE && cmd < CMD_ALL_SOFT_PCT_BASE + (uint)SoftQuickPcts.Length)
            {
                int pct = SoftQuickPcts[cmd - CMD_ALL_SOFT_PCT_BASE];
                _settings.SoftnessPercent = pct;
                _settings.Save();
                for (int i = 0; i < _cats.Count; i++)
                {
                    if (!_cats[i].IsDissolving) _cats[i].SetIndividualSoftnessPercent(pct, true);
                }
                return;
            }

            switch (cmd)
            {
                case CMD_ONE_BOUNCE:
                    if (targetCat != null && !targetCat.IsDissolving)
                    {
                        targetCat.TriggerPlayfulBounce(now);
                    }
                    break;

                case CMD_ALL_BOUNCE:
                    for (int i = 0; i < _cats.Count; i++)
                    {
                        if (!_cats[i].IsDissolving) _cats[i].TriggerPlayfulBounce(now);
                    }
                    break;

                case CMD_MUTE:
                    _settings.SoundEnabled = !_settings.SoundEnabled;
                    if (!_settings.SoundEnabled) _sound.StopAll();
                    SaveAndApplyGlobalFlags();
                    break;

                case CMD_ONE_IMPORT_FILE:
                    RunImportSingleSkinDialog(targetCat, now);
                    break;

                case CMD_IMPORT_FILE_GLOBAL:
                    RunImportSingleSkinDialog(null, now);
                    break;

                case CMD_ONE_IMPORT_FOLDER:
                    RunImportFolderSkinsDialog(targetCat, now);
                    break;

                case CMD_IMPORT_FOLDER_GLOBAL:
                    RunImportFolderSkinsDialog(null, now);
                    break;

                case CMD_OPEN_SKINS_FOLDER:
                    try
                    {
                        if (!Directory.Exists(_skinManager.SkinsDir)) Directory.CreateDirectory(_skinManager.SkinsDir);
                        Process.Start("explorer.exe", _skinManager.SkinsDir);
                    }
                    catch { }
                    break;

                case CMD_AUTO_HOP:
                    _settings.AutoHop = !_settings.AutoHop;
                    SaveAndApplyGlobalFlags();
                    break;
                case CMD_LEDGES:
                    _settings.WindowLedges = !_settings.WindowLedges;
                    SaveAndApplyGlobalFlags();
                    break;
                case CMD_HOVER:
                    _settings.HoverInteract = !_settings.HoverInteract;
                    SaveAndApplyGlobalFlags();
                    break;
                case CMD_CHASE:
                    _settings.ChaseCursor = !_settings.ChaseCursor;
                    SaveAndApplyGlobalFlags();
                    break;
                case CMD_EXPR:
                    _settings.DynamicExpressions = !_settings.DynamicExpressions;
                    SaveAndApplyGlobalFlags();
                    break;

                case CMD_SPAWN_MORE:
                    if (ActiveCatCount() < MaxWumCount)
                    {
                        SkinEntry sk = (targetCat != null && targetCat.CurrentSkin != null)
                            ? targetCat.CurrentSkin
                            : _skinManager.GetByIdOrDefault(_settings.DefaultSkinId);
                        SpawnWithSkin(sk, now);
                    }
                    break;

                case CMD_SPAWN_RANDOM_SKIN:
                    if (ActiveCatCount() < MaxWumCount)
                    {
                        SpawnWithSkin(_skinManager.GetRandomSkin(_rng), now);
                    }
                    break;

                case CMD_SOCIAL_DANCE:
                    for (int i = 0; i < _cats.Count; i++)
                    {
                        if (!_cats[i].IsDissolving) _cats[i].TriggerSyncDance(3.0f);
                    }
                    _sound.Play(CatSoundKind.Purr, _settings.SoundEnabled, now);
                    break;

                case CMD_RECYCLE_ONE:
                    if (targetCat != null && !targetCat.IsDissolving)
                    {
                        if (ActiveCatCount() <= 1)
                        {
                            BeginExitWithDissolve();
                        }
                        else
                        {
                            targetCat.StartDissolve(now);
                        }
                    }
                    break;

                case CMD_TRIM_CATS:
                    {
                        bool keptFirst = false;
                        for (int i = 0; i < _cats.Count; i++)
                        {
                            if (_cats[i].IsDissolving) continue;
                            if (!keptFirst) { keptFirst = true; continue; }
                            _cats[i].StartDissolve(now);
                        }
                    }
                    break;

                case CMD_CLICK_THROUGH:
                    _settings.ClickThrough = !_settings.ClickThrough;
                    SaveAndApplyGlobalFlags();
                    break;
                case CMD_TOPMOST:
                    _settings.AlwaysOnTop = !_settings.AlwaysOnTop;
                    SaveAndApplyGlobalFlags();
                    break;
                case CMD_RESET_FLOOR:
                    {
                        for (int i = 0; i < _cats.Count; i++)
                        {
                            if (!_cats[i].IsDissolving) _cats[i].ResetToFloor(_primaryWorkArea);
                        }
                    }
                    break;

                case CMD_RESET_JUGGLE_RECORD:
                    _settings.BestJuggleSeconds = 0.0;
                    _settings.BestJuggleCount = 0;
                    _settings.Save();
                    break;

                case CMD_EXIT:
                    BeginExitWithDissolve();
                    break;
            }
        }

        private void OpenSoftnessSlider(CatAgent singleTarget)
        {
            if (_activeSlider != null && !_activeSlider.IsDisposed)
            {
                _activeSlider.Close();
                _activeSlider.Dispose();
                _activeSlider = null;
            }

            string title;
            int initPct;
            if (singleTarget != null && !singleTarget.IsDissolving)
            {
                string nm = singleTarget.CurrentSkin != null ? singleTarget.CurrentSkin.DisplayName : "软软wum";
                title = "软度滑条 · " + nm;
                initPct = singleTarget.IndividualSoftnessPercent;
            }
            else
            {
                title = "软度滑条 · 全部软软wum";
                initPct = _settings.SoftnessPercent;
            }

            Rectangle monWa = Win32.FindMonitorForPoint(_workAreas, _lastMenuPos.X, _lastMenuPos.Y);
            _activeSlider = new SoftnessSliderForm(
                title,
                initPct,
                delegate(int newPct)
                {
                    if (singleTarget != null)
                    {
                        if (!singleTarget.IsDissolving)
                        {
                            singleTarget.SetIndividualSoftnessPercent(newPct, false);
                            singleTarget.Mesh.ApplySquishWave(85f * (singleTarget.Mesh.PetWidth / 160f));
                        }
                    }
                    else
                    {
                        _settings.SoftnessPercent = newPct;
                        _settings.Save();
                        for (int i = 0; i < _cats.Count; i++)
                        {
                            if (!_cats[i].IsDissolving)
                            {
                                _cats[i].SetIndividualSoftnessPercent(newPct, false);
                                _cats[i].Mesh.ApplySquishWave(85f * (_cats[i].Mesh.PetWidth / 160f));
                            }
                        }
                    }
                },
                delegate()
                {
                    double now = _clock.Elapsed.TotalSeconds;
                    if (singleTarget != null && !singleTarget.IsDissolving)
                    {
                        singleTarget.TriggerPlayfulBounce(now);
                    }
                    else
                    {
                        for (int i = 0; i < _cats.Count; i++)
                        {
                            if (!_cats[i].IsDissolving) _cats[i].TriggerPlayfulBounce(now);
                        }
                    }
                },
                _lastMenuPos,
                monWa);

            _activeSlider.Show();
            Win32.SetForegroundWindow(_activeSlider.Handle);
            _activeSlider.Activate();
        }

        private void SpawnWithSkin(SkinEntry skin, double now)
        {
            try
            {
                Rectangle wa = _primaryWorkArea;
                float petW = _settings.GetPetPixelSize(_dpiScale);
                float x = wa.Left + wa.Width * (0.20f + (float)_rng.NextDouble() * 0.60f);
                CatAgent c = SpawnCat(skin, _settings.Size, _settings.SoftnessPercent, x, wa.Top + petW * 1.4f);
                c.Particles.SpawnHeart(c.Mesh.ComX, c.Mesh.MinY, petW / 160f);
                _sound.Play(CatSoundKind.Hop, _settings.SoundEnabled, now);
            }
            catch (Exception ex)
            {
                MessageBox.Show("召唤皮肤失败：" + ex.Message, "软软wum", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void RunImportSingleSkinDialog(CatAgent targetCat, double now)
        {
            using (OpenFileDialog dlg = new OpenFileDialog())
            {
                dlg.Title = "选择要导入的软软wum 皮肤图片";
                dlg.Filter = "图片文件 (*.png;*.jpg;*.jpeg;*.bmp;*.gif)|*.png;*.jpg;*.jpeg;*.bmp;*.gif|所有文件 (*.*)|*.*";
                dlg.Multiselect = true;
                if (dlg.ShowDialog() == DialogResult.OK && dlg.FileNames != null && dlg.FileNames.Length > 0)
                {
                    SkinEntry firstOk = null;
                    int okCount = 0;
                    string lastErr = null;
                    for (int i = 0; i < dlg.FileNames.Length; i++)
                    {
                        string err;
                        SkinEntry imported = _skinManager.ImportSingleFile(dlg.FileNames[i], out err);
                        if (imported != null)
                        {
                            okCount++;
                            if (firstOk == null) firstOk = imported;
                        }
                        else if (!string.IsNullOrEmpty(err))
                        {
                            lastErr = err;
                        }
                    }

                    if (firstOk != null)
                    {
                        if (targetCat != null && !targetCat.IsDissolving)
                        {
                            CatTextureSet tex = _skinManager.LoadTextures(firstOk);
                            targetCat.SetSkin(firstOk, tex, _dpiScale, now);
                        }
                        if (okCount > 1)
                        {
                            MessageBox.Show(
                                string.Format("成功导入 {0} 个皮肤！右键菜单即可随时切换。", okCount),
                                "软软wum",
                                MessageBoxButtons.OK,
                                MessageBoxIcon.Information);
                        }
                    }
                    else if (!string.IsNullOrEmpty(lastErr))
                    {
                        MessageBox.Show(lastErr, "软软wum", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                }
            }
        }

        private void RunImportFolderSkinsDialog(CatAgent targetCat, double now)
        {
            using (FolderBrowserDialog dlg = new FolderBrowserDialog())
            {
                dlg.Description = "选择一个包含皮肤图片的文件夹（将自动导入其中所有 PNG / JPG / BMP / GIF 皮肤）";
                dlg.ShowNewFolderButton = false;
                if (dlg.ShowDialog() == DialogResult.OK && !string.IsNullOrEmpty(dlg.SelectedPath))
                {
                    SkinEntry firstImported;
                    int skipped;
                    int count = _skinManager.ImportFolder(dlg.SelectedPath, out firstImported, out skipped);
                    if (firstImported != null && targetCat != null && !targetCat.IsDissolving)
                    {
                        try
                        {
                            CatTextureSet tex = _skinManager.LoadTextures(firstImported);
                            targetCat.SetSkin(firstImported, tex, _dpiScale, now);
                        }
                        catch { }
                    }
                    string msg = (count > 0)
                        ? string.Format("成功导入 {0} 个新皮肤（跳过 {1} 个已存在或非图片文件）！\n右键 wum → 更换这只的皮肤 即可切换使用。", count, skipped)
                        : (skipped > 0
                            ? string.Format("文件夹中的 {0} 个图片已全部在皮肤库中啦！", skipped)
                            : "所选文件夹中没有找到支持的皮肤图片（PNG / JPG / BMP / GIF）。");
                    MessageBox.Show(msg, "软软wum 皮肤导入", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }
        }

        private void SetMenuOpenState(bool open)
        {
            _menuOpen = open;
            for (int i = 0; i < _cats.Count; i++)
            {
                _cats[i].Window.SuspendHitTest = open || _cats[i].IsDissolving;
            }
        }

        private int ActiveCatCount()
        {
            int n = 0;
            for (int i = 0; i < _cats.Count; i++)
            {
                if (!_cats[i].IsDissolving) n++;
            }
            return n;
        }

        private void BeginExitWithDissolve()
        {
            if (_exiting)
            {
                ExitThread();
                return;
            }
            _exiting = true;
            try { _trayIcon.Visible = false; } catch { }
            try { _juggleHud.Hide(); } catch { }
            double now = _clock.Elapsed.TotalSeconds;
            bool any = false;
            for (int i = 0; i < _cats.Count; i++)
            {
                _cats[i].StartDissolve(now);
                any = true;
            }
            if (!any)
            {
                ExitThread();
            }
        }

        private void SaveAndApplyGlobalFlags()
        {
            _settings.Save();
            for (int i = 0; i < _cats.Count; i++)
            {
                _cats[i].ApplyGlobalWindowFlags();
            }
        }

        private void UpdateJuggleMiniGame(float dt, double nowSec, Rectangle primaryWa)
        {
            if (_exiting)
            {
                _juggleHud.UpdateHud(JuggleHudMode.Hidden, 0, _settings.BestJuggleSeconds, 0, false, 0f, primaryWa);
                return;
            }

            int activeCount = 0;
            bool allAirborne = true;

            for (int i = 0; i < _cats.Count; i++)
            {
                CatAgent c = _cats[i];
                if (c.IsDissolving) continue;
                activeCount++;

                Rectangle wa = Win32.FindMonitorForPoint(_workAreas, c.Mesh.ComX, c.Mesh.ComY);
                // Truly grounded = touching taskbar floor or window ledge (NOT mid-air wum-wum bounce!)
                bool touchedGround = (c.Mesh.GroundedNodes >= 2) || (c.Mesh.MaxY >= wa.Bottom - 4f);
                if (touchedGround)
                {
                    allAirborne = false;
                }
            }

            // Trigger condition: 2 or more wums (>= 2) AND all active wums airborne!
            if (activeCount >= 2 && allAirborne)
            {
                _juggleAirborneSec += dt;
                if (_juggleAirborneSec >= 5.0)
                {
                    if (!_juggleActive)
                    {
                        _juggleActive = true;
                        _juggleActiveCount = activeCount;
                        _juggleResultMode = JuggleHudMode.Hidden;
                        _juggleResultTimer = 0f;
                        _sound.Play(CatSoundKind.Purr, _settings.SoundEnabled, nowSec);
                    }
                    else if (activeCount > _juggleActiveCount)
                    {
                        _juggleActiveCount = activeCount;
                    }
                }
            }
            else
            {
                if (_juggleActive)
                {
                    // Challenge ended: a wum landed (or wum count dropped < 2)
                    double finalScore = _juggleAirborneSec;
                    _juggleLastScore = finalScore;
                    _juggleActive = false;

                    if (finalScore > _settings.BestJuggleSeconds)
                    {
                        _settings.BestJuggleSeconds = finalScore;
                        _settings.BestJuggleCount = Math.Max(2, _juggleActiveCount);
                        _settings.Save();
                        _juggleResultMode = JuggleHudMode.NewRecord;
                        _juggleResultTimer = 4.0f;
                        _sound.Play(CatSoundKind.Purr, _settings.SoundEnabled, nowSec);
                    }
                    else
                    {
                        _juggleResultMode = JuggleHudMode.Failed;
                        _juggleResultTimer = 3.5f;
                        _sound.Play(CatSoundKind.Land, _settings.SoundEnabled, nowSec);
                    }
                }
                _juggleAirborneSec = 0.0;
            }

            // Update floating Top-Right Timer HUD smoothly
            if (_juggleActive)
            {
                _juggleHudAlpha = Math.Min(1f, _juggleHudAlpha + dt * 5.0f);
                bool beating = (_settings.BestJuggleSeconds > 0.001 && _juggleAirborneSec > _settings.BestJuggleSeconds);
                double displayBest = Math.Max(_settings.BestJuggleSeconds, _juggleAirborneSec);
                _juggleHud.UpdateHud(JuggleHudMode.Running, _juggleAirborneSec, _settings.BestJuggleSeconds > 0.001 ? _settings.BestJuggleSeconds : displayBest, _juggleActiveCount, beating, _juggleHudAlpha, primaryWa);
            }
            else if (_juggleResultTimer > 0f && _juggleResultMode != JuggleHudMode.Hidden)
            {
                _juggleResultTimer -= dt;
                float targetA = (_juggleResultTimer < 0.45f) ? Math.Max(0f, _juggleResultTimer / 0.45f) : 1.0f;
                _juggleHudAlpha = targetA;
                _juggleHud.UpdateHud(_juggleResultMode, _juggleLastScore, _settings.BestJuggleSeconds, Math.Max(2, _juggleActiveCount), _juggleResultMode == JuggleHudMode.NewRecord, _juggleHudAlpha, primaryWa);
                if (_juggleResultTimer <= 0f)
                {
                    _juggleResultMode = JuggleHudMode.Hidden;
                    _juggleHudAlpha = 0f;
                    _juggleHud.UpdateHud(JuggleHudMode.Hidden, 0, _settings.BestJuggleSeconds, 0, false, 0f, primaryWa);
                }
            }
            else if (_juggleHudAlpha > 0f)
            {
                _juggleHudAlpha = Math.Max(0f, _juggleHudAlpha - dt * 4f);
                _juggleHud.UpdateHud(JuggleHudMode.Hidden, 0, _settings.BestJuggleSeconds, 0, false, _juggleHudAlpha, primaryWa);
            }
        }

        private void OnTick(object sender, EventArgs e)
        {
            if (_disposed) return;

            double nowSec = _clock.Elapsed.TotalSeconds;
            float dt = (float)(nowSec - _lastTickSec);
            _lastTickSec = nowSec;
            if (dt < 0.002f) dt = 0.002f;
            if (dt > 0.025f) dt = 0.025f;

            if ((nowSec - _lastMonitorRefreshSec) >= 1.0 || _workAreas == null || _workAreas.Length == 0)
            {
                _lastMonitorRefreshSec = nowSec;
                _workAreas = Win32.GetAllMonitorWorkAreas(out _primaryWorkArea);
            }

            Rectangle primaryWa = _primaryWorkArea;

            if (_settings.WindowLedges && (nowSec - _lastLedgeRefreshSec) >= 0.25)
            {
                _lastLedgeRefreshSec = nowSec;
                _ledgeTracker.Refresh(_workAreas);
            }

            // Inter-wum soft stacking, cuddly bumps & elastic bowling collisions (skip dissolving wums!)
            for (int i = 0; i < _cats.Count; i++)
            {
                if (_cats[i].IsDissolving) continue;
                for (int j = i + 1; j < _cats.Count; j++)
                {
                    if (_cats[j].IsDissolving) continue;
                    SoftBodyMesh.CatCollisionResult col = SoftBodyMesh.ResolveCatCollision(_cats[i].Mesh, _cats[j].Mesh);
                    if (col.Collided)
                    {
                        _cats[i].NotifyWumCollision(_cats[j], col, nowSec);
                        SoftBodyMesh.CatCollisionResult rev = col;
                        if (rev.TopCatIndex == 1) rev.TopCatIndex = 2;
                        else if (rev.TopCatIndex == 2) rev.TopCatIndex = 1;
                        _cats[j].NotifyWumCollision(_cats[i], rev, nowSec);
                    }
                }
            }

            for (int i = _cats.Count - 1; i >= 0; i--)
            {
                CatAgent c = _cats[i];
                c.Update(dt, nowSec, _workAreas, _settings.WindowLedges ? _ledgeTracker.Ledges : null, _cats);

                if (c.IsDissolveFinished)
                {
                    c.Dispose();
                    _cats.RemoveAt(i);
                }
            }

            UpdateJuggleMiniGame(dt, nowSec, primaryWa);

            if (_exiting && _cats.Count == 0)
            {
                ExitThread();
            }
        }

        protected override void ExitThreadCore()
        {
            DisposeAll();
            base.ExitThreadCore();
        }

        private void DisposeAll()
        {
            if (_disposed) return;
            _disposed = true;

            try
            {
                _tickTimer.Stop();
                _tickTimer.Dispose();
            }
            catch { }

            try { Win32.timeEndPeriod(1); } catch { }

            for (int i = 0; i < _cats.Count; i++)
            {
                try { _cats[i].Dispose(); } catch { }
            }
            _cats.Clear();

            try
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
            }
            catch { }

            try { if (_activeSlider != null && !_activeSlider.IsDisposed) _activeSlider.Dispose(); } catch { }
            try { if (_juggleHud != null && !_juggleHud.IsDisposed) _juggleHud.Dispose(); } catch { }
            try { if (_menuHost != null && !_menuHost.IsDisposed) _menuHost.Dispose(); } catch { }
            try { _sound.Dispose(); } catch { }
        }
    }
}
