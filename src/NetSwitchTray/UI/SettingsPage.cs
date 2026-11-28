using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;
using NetSwitchTray.Models;
using NetSwitchTray.Services;

namespace NetSwitchTray.UI
{
    /// <summary>
    /// 嵌入主窗口的「设置」页面：统一收纳受管网卡配置、早晚双定时与全局热键原地录制（彻底零二级弹窗）。
    /// </summary>
    internal sealed class SettingsPage : Panel
    {
        private readonly SwitchCoordinator _coordinator;
        private readonly AppSettings _settings;
        private readonly DailyScheduleService _rule1Service;
        private readonly DailyScheduleService _rule2Service;
        private readonly float _dpiScale;

        // 卡片 1：受管网卡配置
        private readonly ComboBox _slot1Combo;
        private readonly ComboBox _slot2Combo;
        private readonly DarkSmallButton _refreshNicsBtn;
        private readonly DarkSmallButton _applyNicsBtn;

        // 卡片 2：早晚双时段定时
        private readonly DarkCheckBoxRow _row1;
        private readonly DarkSmallButton _targetBtn1;
        private readonly DarkTimePicker _timePicker1;
        private readonly DarkCheckBoxRow _row2;
        private readonly DarkSmallButton _targetBtn2;
        private readonly DarkTimePicker _timePicker2;
        private readonly ContextMenuStrip _targetMenu;

        // 卡片 3：全局热键原地录制
        private readonly Label _hotkeyValueLabel;
        private readonly DarkSmallButton _recordHotkeyBtn;
        private readonly DarkSmallButton _resetHotkeyBtn;
        private bool _isRecordingHotkey;
        private bool _nicsLoaded;

        public bool IsRecordingHotkey { get { return _isRecordingHotkey; } }

        public event Action<string, string> AdaptersApplied;
        public event Action SchedulesChanged;
        public event Action<bool> HotkeyRecordingStateChanged;
        public event Action<uint, Keys> HotkeyUpdated;
        public event Action<string, string, Color, Color> ToastRequested;

        public SettingsPage(
            SwitchCoordinator coordinator,
            AppSettings settings,
            DailyScheduleService rule1Service,
            DailyScheduleService rule2Service,
            float dpiScale,
            Size pageSize)
        {
            _coordinator = coordinator;
            _settings = settings;
            _rule1Service = rule1Service;
            _rule2Service = rule2Service;
            _dpiScale = dpiScale;

            Size = pageSize;
            BackColor = DarkTheme.WindowBg;
            DoubleBuffered = true;

            int gap = S(8);

            // === 卡片 1：受管网卡 ===
            int nicCardH = S(76);
            var nicCard = new DarkCardPanel
            {
                Location = new Point(0, 0),
                Size = new Size(Width, nicCardH),
                CornerRadius = 10f,
                FillColor = DarkTheme.CardBg,
                BorderColor = DarkTheme.BorderSubtle
            };

            var nicHeader = new Label
            {
                Text = "受管双网卡配置",
                Location = new Point(S(12), S(9)),
                Size = new Size(S(160), S(18)),
                Font = DarkTheme.CreateFont(8.5f, FontStyle.Bold),
                ForeColor = DarkTheme.TextPrimary,
                BackColor = Color.Transparent
            };

            _applyNicsBtn = new DarkSmallButton(
                "应用",
                Color.FromArgb(24, 52, 82),
                Color.FromArgb(32, 68, 108),
                Color.FromArgb(120, 210, 255),
                Color.FromArgb(120, DarkTheme.DualAccent))
            {
                Location = new Point(Width - S(12) - S(48), S(7)),
                Size = new Size(S(48), S(22))
            };
            _applyNicsBtn.Click += OnApplyAdaptersClicked;

            _refreshNicsBtn = new DarkSmallButton(
                "扫网卡",
                DarkTheme.CardElevatedBg,
                DarkTheme.ControlHoverBg,
                DarkTheme.TextSecondary,
                DarkTheme.BorderSubtle)
            {
                Location = new Point(_applyNicsBtn.Left - S(6) - S(54), S(7)),
                Size = new Size(S(54), S(22)),
                HoverFgColor = Color.White
            };
            _refreshNicsBtn.Click += async (s, e) => await LoadAdaptersAsync();

            int comboY = S(38);
            int comboW = (Width - S(24) - S(10) - S(84)) / 2;

            var l1Lbl = new Label
            {
                Text = "线路1",
                Location = new Point(S(12), comboY + S(3)),
                Size = new Size(S(38), S(20)),
                Font = DarkTheme.CreateFont(8.0f),
                ForeColor = DarkTheme.TextSecondary,
                BackColor = Color.Transparent
            };
            _slot1Combo = CreateDarkCombo(new Point(l1Lbl.Right + S(2), comboY), comboW);

            var l2Lbl = new Label
            {
                Text = "线路2",
                Location = new Point(_slot1Combo.Right + S(10), comboY + S(3)),
                Size = new Size(S(38), S(20)),
                Font = DarkTheme.CreateFont(8.0f),
                ForeColor = DarkTheme.TextSecondary,
                BackColor = Color.Transparent
            };
            _slot2Combo = CreateDarkCombo(new Point(l2Lbl.Right + S(2), comboY), Width - S(12) - (l2Lbl.Right + S(2)));

            nicCard.Controls.AddRange(new Control[] { nicHeader, _refreshNicsBtn, _applyNicsBtn, l1Lbl, _slot1Combo, l2Lbl, _slot2Combo });

            // === 卡片 2：早晚双时段定时 ===
            int pad = S(5);
            int rowH = S(56);
            int divGap = S(3);
            int schedCardH = rowH * 2 + pad * 2 + divGap;
            var schedCard = new DarkCardPanel
            {
                Location = new Point(0, nicCard.Bottom + gap),
                Size = new Size(Width, schedCardH),
                CornerRadius = 10f,
                FillColor = DarkTheme.CardBg,
                BorderColor = DarkTheme.BorderSubtle
            };

            int timeW = S(72);
            int targetW = S(100);
            int ctrlGap = S(5);
            int ctrlH = S(27);
            int reservedRight = timeW + targetW + ctrlGap + S(14);

            _row1 = new DarkCheckBoxRow(string.Empty, string.Empty)
            {
                Location = new Point(pad, pad),
                Size = new Size(Width - pad * 2, rowH),
                RightReservedWidth = reservedRight
            };
            _row1.CheckedChanged += (s, e) => OnRuleCheckedChanged(1);

            _timePicker1 = new DarkTimePicker(_settings.DailySwitchHour, _settings.DailySwitchMinute)
            {
                Location = new Point(Width - pad - S(6) - timeW, pad + (rowH - ctrlH) / 2),
                Size = new Size(timeW, ctrlH)
            };
            _timePicker1.TimeChanged += (s, e) => OnRuleTimeChanged(1);

            _targetBtn1 = new DarkSmallButton(string.Empty, DarkTheme.CardBg, DarkTheme.ControlHoverBg, DarkTheme.DualAccent, DarkTheme.BorderSubtle)
            {
                Location = new Point(_timePicker1.Left - ctrlGap - targetW, pad + (rowH - ctrlH) / 2),
                Size = new Size(targetW, ctrlH)
            };
            _targetBtn1.Click += (s, e) => ShowTargetMenu(1);

            var schedDivider = new Panel
            {
                Location = new Point(S(14), pad + rowH + S(1)),
                Size = new Size(Width - S(28), 1),
                BackColor = DarkTheme.Divider
            };

            int row2Top = pad + rowH + divGap;
            _row2 = new DarkCheckBoxRow(string.Empty, string.Empty)
            {
                Location = new Point(pad, row2Top),
                Size = new Size(Width - pad * 2, rowH),
                RightReservedWidth = reservedRight
            };
            _row2.CheckedChanged += (s, e) => OnRuleCheckedChanged(2);

            _timePicker2 = new DarkTimePicker(_settings.DailySwitch2Hour, _settings.DailySwitch2Minute)
            {
                Location = new Point(Width - pad - S(6) - timeW, row2Top + (rowH - ctrlH) / 2),
                Size = new Size(timeW, ctrlH)
            };
            _timePicker2.TimeChanged += (s, e) => OnRuleTimeChanged(2);

            _targetBtn2 = new DarkSmallButton(string.Empty, DarkTheme.CardBg, DarkTheme.ControlHoverBg, DarkTheme.DualAccent, DarkTheme.BorderSubtle)
            {
                Location = new Point(_timePicker2.Left - ctrlGap - targetW, row2Top + (rowH - ctrlH) / 2),
                Size = new Size(targetW, ctrlH)
            };
            _targetBtn2.Click += (s, e) => ShowTargetMenu(2);

            _targetMenu = new ContextMenuStrip
            {
                Renderer = new DarkMenuRenderer(),
                ShowImageMargin = false,
                ShowCheckMargin = false,
                AutoSize = true,
                Padding = new Padding(0, S(4), 0, S(4)),
                Font = DarkTheme.CreateFont(8.8f),
                BackColor = Color.FromArgb(34, 37, 44),
                ForeColor = DarkTheme.TextPrimary
            };

            schedCard.Controls.AddRange(new Control[]
            {
                _row1, _targetBtn1, _timePicker1,
                schedDivider,
                _row2, _targetBtn2, _timePicker2
            });
            _targetBtn1.BringToFront();
            _timePicker1.BringToFront();
            _targetBtn2.BringToFront();
            _timePicker2.BringToFront();

            // === 卡片 3：全局切线热键原地录制 ===
            int hkCardTop = schedCard.Bottom + gap;
            int hkCardH = Height - hkCardTop;
            var hkCard = new DarkCardPanel
            {
                Location = new Point(0, hkCardTop),
                Size = new Size(Width, hkCardH),
                CornerRadius = 10f,
                FillColor = DarkTheme.CardBg,
                BorderColor = DarkTheme.BorderSubtle
            };

            var hkTitle = new Label
            {
                Text = "全局切线热键",
                Location = new Point(S(12), S(11)),
                Size = new Size(S(100), S(18)),
                Font = DarkTheme.CreateFont(8.5f, FontStyle.Bold),
                ForeColor = DarkTheme.TextPrimary,
                BackColor = Color.Transparent
            };

            _hotkeyValueLabel = new Label
            {
                Location = new Point(S(12), S(32)),
                Size = new Size(S(240), S(20)),
                Font = DarkTheme.CreateFont(8.2f, FontStyle.Regular),
                ForeColor = DarkTheme.DualAccent,
                BackColor = Color.Transparent
            };

            int hkBtnH = S(27);
            int hkBtnY = (hkCardH - hkBtnH) / 2;
            _resetHotkeyBtn = new DarkSmallButton("恢复默认", DarkTheme.CardElevatedBg, DarkTheme.ControlHoverBg, DarkTheme.TextSecondary, DarkTheme.BorderSubtle)
            {
                Location = new Point(Width - S(12) - S(64), hkBtnY),
                Size = new Size(S(64), hkBtnH),
                HoverFgColor = Color.White
            };
            _resetHotkeyBtn.Click += (s, e) =>
            {
                StopHotkeyRecording();
                Action<uint, Keys> h = HotkeyUpdated;
                if (h != null) h(GlobalHotkeyManager.DefaultModifiers, GlobalHotkeyManager.DefaultKey);
                RefreshAllUi();
            };

            _recordHotkeyBtn = new DarkSmallButton(
                "修改热键",
                Color.FromArgb(24, 52, 82),
                Color.FromArgb(32, 68, 108),
                Color.FromArgb(120, 210, 255),
                Color.FromArgb(120, DarkTheme.DualAccent))
            {
                Location = new Point(_resetHotkeyBtn.Left - S(6) - S(82), hkBtnY),
                Size = new Size(S(82), hkBtnH)
            };
            _recordHotkeyBtn.Click += (s, e) =>
            {
                if (_isRecordingHotkey) StopHotkeyRecording();
                else StartHotkeyRecording();
            };

            hkCard.Controls.AddRange(new Control[] { hkTitle, _hotkeyValueLabel, _recordHotkeyBtn, _resetHotkeyBtn });

            Controls.AddRange(new Control[] { nicCard, schedCard, hkCard });

            PopulateFallbackAdapters();
            RefreshAllUi();
        }

        private int S(int px) { return DarkTheme.Scale(px, _dpiScale); }

        private ComboBox CreateDarkCombo(Point loc, int width)
        {
            return new ComboBox
            {
                Location = loc,
                Size = new Size(width, S(26)),
                DropDownStyle = ComboBoxStyle.DropDownList,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(24, 27, 34),
                ForeColor = DarkTheme.TextPrimary,
                Font = DarkTheme.CreateFont(8.4f)
            };
        }

        public void ActivatePage()
        {
            RefreshAllUi();
            if (!_nicsLoaded)
            {
                Task t = LoadAdaptersAsync();
            }
        }

        public void DeactivatePage()
        {
            StopHotkeyRecording();
        }

        public void RefreshAllUi()
        {
            _row1.SetCheckedSilent(_settings.DailySwitchToMobileEnabled);
            _row2.SetCheckedSilent(_settings.DailySwitch2Enabled);
            RefreshRuleUi(1);
            RefreshRuleUi(2);
            RefreshHotkeyDisplay();
        }

        public bool HandleHotkeyCaptureKey(Keys keyData)
        {
            if (!_isRecordingHotkey) return false;

            Keys keyCode = keyData & Keys.KeyCode;
            if (keyCode == Keys.Escape)
            {
                StopHotkeyRecording();
                RaiseToast("已取消热键录制", "i", DarkTheme.DualAccent, DarkTheme.BannerInfoBg);
                return true;
            }

            if (keyCode == Keys.ControlKey || keyCode == Keys.Menu || keyCode == Keys.ShiftKey ||
                keyCode == Keys.LWin || keyCode == Keys.RWin || keyCode == Keys.None)
            {
                return true;
            }

            uint mods = 0u;
            if ((keyData & Keys.Control) == Keys.Control) mods |= GlobalHotkeyManager.ModControl;
            if ((keyData & Keys.Alt) == Keys.Alt) mods |= GlobalHotkeyManager.ModAlt;
            if ((keyData & Keys.Shift) == Keys.Shift) mods |= GlobalHotkeyManager.ModShift;

            if (mods == 0u || !GlobalHotkeyManager.IsSupportedKey(keyCode))
            {
                _hotkeyValueLabel.ForeColor = DarkTheme.Warning;
                _hotkeyValueLabel.Text = "请按 Ctrl/Alt/Shift + 字母/数字/F1~F12";
                return true;
            }

            StopHotkeyRecording();
            Action<uint, Keys> h = HotkeyUpdated;
            if (h != null) h(mods, keyCode);
            RefreshHotkeyDisplay();
            return true;
        }

        private void StartHotkeyRecording()
        {
            _isRecordingHotkey = true;
            Action<bool> h = HotkeyRecordingStateChanged;
            if (h != null) h(true);

            _hotkeyValueLabel.ForeColor = DarkTheme.Warning;
            _hotkeyValueLabel.Text = "请直接按下新组合键...（Esc 取消）";
            _recordHotkeyBtn.SetStyleColors(
                "取消录制",
                Color.FromArgb(62, 44, 22),
                Color.FromArgb(84, 58, 28),
                DarkTheme.Warning,
                DarkTheme.Warning);
        }

        private void StopHotkeyRecording()
        {
            if (!_isRecordingHotkey) return;
            _isRecordingHotkey = false;
            Action<bool> h = HotkeyRecordingStateChanged;
            if (h != null) h(false);
            RefreshHotkeyDisplay();
        }

        private void RefreshHotkeyDisplay()
        {
            if (_isRecordingHotkey) return;
            string shortcut = GlobalHotkeyManager.FormatShortcut(_settings.GlobalHotkeyModifiers, (Keys)_settings.GlobalHotkeyKey);
            _hotkeyValueLabel.ForeColor = _settings.GlobalHotkeyEnabled ? DarkTheme.DualAccent : DarkTheme.TextSecondary;
            _hotkeyValueLabel.Text = string.Format("当前：{0}（{1}）", shortcut, _settings.GlobalHotkeyEnabled ? "已开启" : "未开启");
            _recordHotkeyBtn.SetStyleColors(
                "修改热键",
                Color.FromArgb(24, 52, 82),
                Color.FromArgb(32, 68, 108),
                Color.FromArgb(120, 210, 255),
                Color.FromArgb(120, DarkTheme.DualAccent));
        }

        private void PopulateFallbackAdapters()
        {
            SetComboItems(_slot1Combo, new[] { _settings.Slot1AdapterName, _settings.Slot2AdapterName }, _settings.Slot1AdapterName);
            SetComboItems(_slot2Combo, new[] { _settings.Slot1AdapterName, _settings.Slot2AdapterName }, _settings.Slot2AdapterName);
        }

        private async Task LoadAdaptersAsync()
        {
            _refreshNicsBtn.Enabled = false;
            try
            {
                IList<string> names = await _coordinator.ListAllAdapterNamesAsync();
                if (IsDisposed) return;

                var list = new List<string>(names);
                if (!list.Contains(_settings.Slot1AdapterName)) list.Insert(0, _settings.Slot1AdapterName);
                if (!list.Contains(_settings.Slot2AdapterName)) list.Add(_settings.Slot2AdapterName);

                SetComboItems(_slot1Combo, list, _settings.Slot1AdapterName);
                SetComboItems(_slot2Combo, list, _settings.Slot2AdapterName);
                _nicsLoaded = true;
            }
            catch { }
            finally
            {
                if (!IsDisposed) _refreshNicsBtn.Enabled = true;
            }
        }

        private static void SetComboItems(ComboBox combo, IEnumerable<string> items, string selected)
        {
            combo.BeginUpdate();
            combo.Items.Clear();
            foreach (string it in items)
            {
                if (!string.IsNullOrWhiteSpace(it) && !combo.Items.Contains(it))
                {
                    combo.Items.Add(it);
                }
            }
            int idx = combo.Items.IndexOf(selected);
            combo.SelectedIndex = idx >= 0 ? idx : (combo.Items.Count > 0 ? 0 : -1);
            combo.EndUpdate();
        }

        private void OnApplyAdaptersClicked(object sender, EventArgs e)
        {
            string s1 = _slot1Combo.SelectedItem as string;
            string s2 = _slot2Combo.SelectedItem as string;
            if (string.IsNullOrWhiteSpace(s1) || string.IsNullOrWhiteSpace(s2)) return;

            if (string.Equals(s1, s2, StringComparison.OrdinalIgnoreCase))
            {
                RaiseToast("线路 1 与线路 2 不能选择同一张网卡", "!", DarkTheme.Warning, DarkTheme.BannerWarningBg);
                return;
            }

            if (string.Equals(s1, _settings.Slot1AdapterName, StringComparison.Ordinal) &&
                string.Equals(s2, _settings.Slot2AdapterName, StringComparison.Ordinal))
            {
                RaiseToast("受管网卡未变化", "i", DarkTheme.DualAccent, DarkTheme.BannerInfoBg);
                return;
            }

            Action<string, string> h = AdaptersApplied;
            if (h != null) h(s1, s2);
            RefreshAllUi();
        }

        private int GetMode(int ruleIndex)
        {
            return ruleIndex == 2 ? _settings.DailySwitch2TargetSlot : _settings.DailySwitchTargetSlot;
        }

        private void SetMode(int ruleIndex, int mode)
        {
            int clamped = DailyTargetModes.Clamp(mode, ruleIndex == 2 ? DailyTargetModes.MetricSlot1 : DailyTargetModes.MetricSlot2);
            if (ruleIndex == 2) _settings.DailySwitch2TargetSlot = clamped;
            else _settings.DailySwitchTargetSlot = clamped;
        }

        private void RefreshRuleUi(int ruleIndex)
        {
            DarkCheckBoxRow row = ruleIndex == 2 ? _row2 : _row1;
            DarkSmallButton btn = ruleIndex == 2 ? _targetBtn2 : _targetBtn1;
            DailyScheduleService svc = ruleIndex == 2 ? _rule2Service : _rule1Service;
            int mode = GetMode(ruleIndex);
            string tag = ruleIndex == 2 ? "定时 ②" : "定时 ①";

            OperatorLogoKind l1 = TrayIconRenderer.ResolveOperatorLogo(_settings.Slot1AdapterName, OperatorLogoKind.Telecom);
            OperatorLogoKind l2 = TrayIconRenderer.ResolveOperatorLogo(_settings.Slot2AdapterName, OperatorLogoKind.Mobile);

            string title, disabledHint, shortLabel;
            Color accent;
            switch (mode)
            {
                case DailyTargetModes.MetricSlot1:
                    title = tag + " · 改跃点零断流";
                    disabledHint = "默认走" + _settings.Slot1AdapterName;
                    shortLabel = "默认" + _settings.Slot1AdapterName;
                    accent = TrayIconRenderer.ResolveAccentColor(l1);
                    break;
                case DailyTargetModes.MetricSlot2:
                    title = tag + " · 改跃点零断流";
                    disabledHint = "默认走" + _settings.Slot2AdapterName;
                    shortLabel = "默认" + _settings.Slot2AdapterName;
                    accent = TrayIconRenderer.ResolveAccentColor(l2);
                    break;
                case DailyTargetModes.Slot1Only:
                    title = string.Format("{0} · 仅{1}时硬切", tag, _settings.Slot2AdapterName);
                    disabledHint = "硬切" + _settings.Slot1AdapterName;
                    shortLabel = "仅" + _settings.Slot1AdapterName;
                    accent = TrayIconRenderer.ResolveAccentColor(l1);
                    break;
                case DailyTargetModes.Slot2Only:
                    title = string.Format("{0} · 仅{1}时硬切", tag, _settings.Slot1AdapterName);
                    disabledHint = "硬切" + _settings.Slot2AdapterName;
                    shortLabel = "仅" + _settings.Slot2AdapterName;
                    accent = TrayIconRenderer.ResolveAccentColor(l2);
                    break;
                default:
                    title = tag + " · 双线同时启用";
                    disabledHint = "同时启用双线";
                    shortLabel = "双线路";
                    accent = DarkTheme.DualAccent;
                    break;
            }

            row.Title = title;
            row.Subtitle = svc.GetCompactStatusDescription(disabledHint);
            btn.SetStyleColors("→ " + shortLabel + " ▾", Color.FromArgb(26, 29, 36), DarkTheme.ControlHoverBg, accent, Color.FromArgb(120, accent));
        }

        private void ShowTargetMenu(int ruleIndex)
        {
            _targetMenu.Items.Clear();
            string s1 = _settings.Slot1AdapterName;
            string s2 = _settings.Slot2AdapterName;
            int cur = GetMode(ruleIndex);

            AddMenuOption(ruleIndex, cur, string.Format("默认走 {0}（改跃点 · 零断流推荐）", s2), DailyTargetModes.MetricSlot2);
            AddMenuOption(ruleIndex, cur, string.Format("默认走 {0}（改跃点 · 零断流推荐）", s1), DailyTargetModes.MetricSlot1);
            _targetMenu.Items.Add(new ToolStripSeparator());
            AddMenuOption(ruleIndex, cur, string.Format("仅切到 {0}（停用 {1}）", s2, s1), DailyTargetModes.Slot2Only);
            AddMenuOption(ruleIndex, cur, string.Format("仅切到 {0}（停用 {1}）", s1, s2), DailyTargetModes.Slot1Only);
            AddMenuOption(ruleIndex, cur, "同时启用双线路", DailyTargetModes.EnableBoth);

            int maxW = S(236);
            foreach (ToolStripItem item in _targetMenu.Items)
            {
                if (item is ToolStripSeparator) continue;
                Size m = TextRenderer.MeasureText(item.Text ?? string.Empty, _targetMenu.Font, Size.Empty, TextFormatFlags.NoPadding);
                if (m.Width + S(36) > maxW) maxW = m.Width + S(36);
            }
            foreach (ToolStripItem item in _targetMenu.Items)
            {
                if (!(item is ToolStripSeparator)) item.Width = maxW;
            }

            DarkSmallButton anchor = ruleIndex == 2 ? _targetBtn2 : _targetBtn1;
            _targetMenu.Show(anchor, new Point(0, anchor.Height + S(4)));
        }

        private void AddMenuOption(int ruleIndex, int curMode, string text, int modeValue)
        {
            bool sel = curMode == modeValue;
            var item = new ToolStripMenuItem((sel ? "✓ " : "   ") + text)
            {
                AutoSize = false,
                Size = new Size(S(236), S(32)),
                Padding = Padding.Empty,
                Margin = Padding.Empty,
                Tag = "leftOption"
            };
            if (sel) item.Font = DarkTheme.CreateFont(8.8f, FontStyle.Bold);
            item.Click += (s, e) =>
            {
                SetMode(ruleIndex, modeValue);
                SettingsStore.Save(_settings);
                RefreshRuleUi(ruleIndex);
                Action h = SchedulesChanged;
                if (h != null) h();
                RaiseToast("定时动作已保存", "✓", DarkTheme.DualAccent, DarkTheme.BannerInfoBg);
            };
            _targetMenu.Items.Add(item);
        }

        private void OnRuleCheckedChanged(int ruleIndex)
        {
            if (ruleIndex == 2)
            {
                _settings.DailySwitch2Enabled = _row2.Checked;
                _rule2Service.SetEnabled(_row2.Checked);
            }
            else
            {
                _settings.DailySwitchToMobileEnabled = _row1.Checked;
                _rule1Service.SetEnabled(_row1.Checked);
            }
            SettingsStore.Save(_settings);
            RefreshRuleUi(ruleIndex);
            Action h = SchedulesChanged;
            if (h != null) h();
        }

        private void OnRuleTimeChanged(int ruleIndex)
        {
            if (ruleIndex == 2)
            {
                _settings.DailySwitch2Hour = _timePicker2.Hour;
                _settings.DailySwitch2Minute = _timePicker2.Minute;
                _rule2Service.SetTargetTime(_timePicker2.Hour, _timePicker2.Minute);
            }
            else
            {
                _settings.DailySwitchHour = _timePicker1.Hour;
                _settings.DailySwitchMinute = _timePicker1.Minute;
                _rule1Service.SetTargetTime(_timePicker1.Hour, _timePicker1.Minute);
            }
            SettingsStore.Save(_settings);
            RefreshRuleUi(ruleIndex);
            Action h = SchedulesChanged;
            if (h != null) h();
            RaiseToast("定时时间已更新", "✓", DarkTheme.DualAccent, DarkTheme.BannerInfoBg);
        }

        private void RaiseToast(string msg, string glyph, Color accent, Color fill)
        {
            Action<string, string, Color, Color> h = ToastRequested;
            if (h != null) h(msg, glyph, accent, fill);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _targetMenu != null)
            {
                _targetMenu.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
