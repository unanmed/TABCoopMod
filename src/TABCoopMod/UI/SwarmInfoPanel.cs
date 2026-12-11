using System;
using System.Collections.Generic;
using System.Drawing;
using DXVision;
using TABCoopMod.Core;
using TABCoopMod.Determinism;
using TABCoopMod.Patches;
using TABCoopMod.Sync;

namespace TABCoopMod.UI
{
    /// <summary>
    /// Bottom-left HUD button (placed to the right of the native Next Swarm days indicator)
    /// and 3-tab Swarm Info Panel (偷家尸潮 / 大尸潮 / 最终尸潮) showing trigger time,
    /// possible/confirmed directions, total zombie count, and per-type breakdown.
    /// Completely read-only & RNG-free so it never perturbs lockstep determinism.
    /// </summary>
    public static class SwarmInfoPanel
    {
        private const int ZButton = 2147483585;
        private const int ZPanel = 2147483590;
        private const int CardsPerPage = 4;

        public static bool IsOpen { get; private set; }
        public static SwarmCategory ActiveCategory { get; private set; } = SwarmCategory.MajorSwarm;

        private static int _currentPage;
        private static bool _autoJumpToNextOnTabSwitch = true;

        private static DXObject _attachedParent;
        private static float _lastUnit = -1f;
        private static float _lastScreenW;
        private static float _lastScreenH;
        private static double _lastRefreshTicks = -1000.0;

        private static NativeUiToolkit.NativeActionButton _hudButton;
        private static RectangleF _lastBtnRect;

        private static readonly List<DXObject> _panelWidgets = new List<DXObject>();
        private static DXTextObject _headerTimeLabel;
        private static NativeUiToolkit.NativeActionButton _tabMiniBtn;
        private static NativeUiToolkit.NativeActionButton _tabMajorBtn;
        private static NativeUiToolkit.NativeActionButton _tabFinalBtn;
        private static DXTextObject _emptyStateLabel;
        private static DXTextObject _multiFactionNoteLabel;
        private static NativeUiToolkit.NativeActionButton _prevPageBtn;
        private static NativeUiToolkit.NativeActionButton _nextPageBtn;
        private static DXTextObject _pageLabel;

        private sealed class WaveCardWidgets
        {
            public DXObject Bg;
            public DXTextObject TitleLine;
            public DXTextObject StatusLine;
            public DXTextObject DirAndTotalLine;
            public DXTextObject UnitsLine;
        }

        private static readonly WaveCardWidgets[] _cards = new WaveCardWidgets[CardsPerPage];
        private static SwarmScheduleResult _cachedSchedule;

        public static void Toggle() => SetOpen(!IsOpen);

        public static bool TryGetHudButtonRect(out RectangleF rect)
        {
            if (_hudButton != null && _lastBtnRect.Width > 0f && _lastBtnRect.Height > 0f)
            {
                rect = _lastBtnRect;
                return true;
            }
            rect = RectangleF.Empty;
            return false;
        }

        public static void SetOpen(bool open)
        {
            bool canShow = ShouldBeAvailable();
            IsOpen = open && canShow;
            if (IsOpen)
                _autoJumpToNextOnTabSwitch = true;
            RefreshNow(forceData: IsOpen);
        }

        public static void Reset()
        {
            IsOpen = false;
            _currentPage = 0;
            _autoJumpToNextOnTabSwitch = true;
            _cachedSchedule = null;
            _lastUnit = -1f;
            _lastScreenW = 0f;
            _lastScreenH = 0f;
            _lastRefreshTicks = -1000.0;
            _lastBtnRect = RectangleF.Empty;
            DestroyAll();
        }

        private static bool ShouldBeAvailable()
        {
            bool inCoop = CoopSessionManager.IsSessionActive;
            return GameBridge.CurrentLevelState != null
                && !LockstepClock.LoadingLevel
                && !GameBridge.IsGameLoading()
                && !GameBridge.IsLevelEnded()
                && (DXGame.Current?.IAIterationInt ?? 0) > 0
                && (!inCoop || CoopSessionManager.IsInSyncedLevel);
        }

        public static void Tick()
        {
            if (!ShouldBeAvailable())
            {
                if (_attachedParent != null || _hudButton != null)
                    DestroyAll();
                IsOpen = false;
                return;
            }

            double now = DXHelper_Environment.Ticks;
            double interval = IsOpen ? 250.0 : 200.0;
            if (now - _lastRefreshTicks < interval && now >= _lastRefreshTicks)
                return;
            _lastRefreshTicks = now;

            RefreshNow(forceData: IsOpen);
        }

        private static void RefreshNow(bool forceData)
        {
            var grid = DXIsometricGridObject.Current;
            if (grid == null)
            {
                DestroyAll();
                return;
            }

            float u = DXScene.Unit > 0f ? DXScene.Unit : 1f;
            float sw = DXScene.ScreenArea.Width > 0 ? DXScene.ScreenArea.Width : 1920f;
            float sh = DXScene.ScreenArea.Height > 0 ? DXScene.ScreenArea.Height : 1080f;

            bool layoutChanged = !ReferenceEquals(_attachedParent, grid)
                || Math.Abs(_lastUnit - u) > 0.02f
                || Math.Abs(_lastScreenW - sw) > 2f
                || Math.Abs(_lastScreenH - sh) > 2f;

            LockstepClock.EnterVisualVfxContext();
            try
            {
                if (layoutChanged)
                {
                    DestroyAll();
                    _attachedParent = grid;
                    _lastUnit = u;
                    _lastScreenW = sw;
                    _lastScreenH = sh;
                    BuildHudButton(grid, u, sw, sh);
                    if (IsOpen)
                        BuildPanel(grid, u, sw, sh);
                }
                else
                {
                    if (_hudButton == null)
                        BuildHudButton(grid, u, sw, sh);
                    else
                        UpdateHudButtonRect(u, sw, sh);

                    if (IsOpen && _panelWidgets.Count == 0)
                        BuildPanel(grid, u, sw, sh);
                    else if (!IsOpen && _panelWidgets.Count > 0)
                        DestroyPanelOnly();
                }

                if (IsOpen && _panelWidgets.Count > 0)
                {
                    if (forceData || _cachedSchedule == null)
                    {
                        var rawEvents = GameBridge.GetRawLevelEventEntries(out int colonyHours);
                        _cachedSchedule = SwarmScheduleCalculator.BuildSchedule(rawEvents, colonyHours);
                    }
                    RenderSchedule(u);
                }
            }
            catch (Exception ex)
            {
                ModLogger.Warn($"[SwarmInfoPanel] Refresh failed: {ex.Message}");
            }
            finally
            {
                LockstepClock.ExitVisualVfxContext();
            }
        }

        private static RectangleF ComputeHudButtonRect(float u, float sw, float sh)
        {
            float btnW = 94f * u;
            float btnH = 26f * u;
            float btnX;
            float btnY;

            if (GameBridge.TryGetNativeBottomLeftHudRects(out RectangleF nextSwarmRect, out bool nextSwarmVisible, out RectangleF miniMapRect))
            {
                if (nextSwarmVisible && nextSwarmRect.Width > 1f)
                {
                    if (miniMapRect.Width <= 1f || nextSwarmRect.Bottom <= miniMapRect.Top + 10f * u)
                    {
                        // Standard aspect ratio: Next Swarm sits above the minimap; place button to its right.
                        btnX = nextSwarmRect.Right + 8f * u;
                        btnY = nextSwarmRect.Top + (nextSwarmRect.Height - btnH) * 0.5f;
                    }
                    else
                    {
                        // Ultrawide (>18:9): Next Swarm sits to the left of the minimap; place button above it.
                        btnX = nextSwarmRect.Left;
                        btnY = nextSwarmRect.Top - btnH - 6f * u;
                    }
                }
                else if (miniMapRect.Width > 1f)
                {
                    btnX = miniMapRect.Left + 8f * u;
                    btnY = miniMapRect.Top - btnH - 8f * u;
                }
                else
                {
                    btnX = 112f * u;
                    btnY = sh - 256f * u;
                }
            }
            else
            {
                btnX = 112f * u;
                btnY = sh - 256f * u;
            }

            btnX = Math.Max(4f * u, Math.Min(sw - btnW - 4f * u, btnX));
            btnY = Math.Max(4f * u, Math.Min(sh - btnH - 4f * u, btnY));
            return new RectangleF(btnX, btnY, btnW, btnH);
        }

        private static void BuildHudButton(DXObject grid, float u, float sw, float sh)
        {
            RectangleF rect = ComputeHudButtonRect(u, sw, sh);
            _lastBtnRect = rect;
            _hudButton = NativeUiToolkit.CreateButton(
                NativeButtonStyle.BarSmall,
                rect.X, rect.Y, rect.Width, rect.Height,
                Math.Max(8f, 8.8f * u),
                "尸潮情报",
                NativeUiToolkit.GoldText,
                () => Toggle(),
                ZButton,
                areaInPixels: true,
                hueRotation: -12f,
                iconCategory: "Icons",
                iconName: "EventWarning",
                iconTint: NativeUiToolkit.WarnText,
                iconSizePx: 12f * u);
            grid.AddObject(_hudButton);
        }

        private static void UpdateHudButtonRect(float u, float sw, float sh)
        {
            if (_hudButton == null) return;
            RectangleF rect = ComputeHudButtonRect(u, sw, sh);
            if (Math.Abs(rect.X - _lastBtnRect.X) > 0.5f
                || Math.Abs(rect.Y - _lastBtnRect.Y) > 0.5f
                || Math.Abs(rect.Width - _lastBtnRect.Width) > 0.5f
                || Math.Abs(rect.Height - _lastBtnRect.Height) > 0.5f)
            {
                _lastBtnRect = rect;
                _hudButton.State.Area = rect;
            }
        }

        private static void BuildPanel(DXObject grid, float u, float sw, float sh)
        {
            float pw = Math.Min(780f * u, sw - 32f * u);
            float ph = Math.Min(600f * u, sh - 32f * u);
            float px = (sw - pw) * 0.5f;
            float py = (sh - ph) * 0.5f;

            void AddW(DXObject w)
            {
                _panelWidgets.Add(w);
                grid.AddObject(w);
            }

            // Outer dark crystal backdrop + brass/gold frame
            AddW(NativeUiToolkit.CreateSprite(
                px, py, pw, ph, null, null, ZPanel, areaInPixels: true,
                fallbackBg: NativeUiToolkit.CrystalDarkBg,
                fallbackBorder: NativeUiToolkit.GoldBorder, fallbackBorderPx: 2));

            AddW(NativeUiToolkit.CreateCrystalBackdrop(
                px + 2f * u, py + 2f * u, pw - 4f * u, ph - 4f * u,
                ZPanel + 1, areaInPixels: true, tint: NativeUiToolkit.CrystalPanelTint, borderColor: null, borderPx: 0));

            // Header bar (WindowBigBar has top ornament padding, so offset it up slightly to center the glass bar)
            float headerH = 46f * u;
            AddW(NativeUiToolkit.CreateSprite(
                px + 12f * u, py - 2f * u, pw - 24f * u, headerH,
                "Interface", "WindowBigBar", ZPanel + 3, areaInPixels: true,
                fallbackBg: Color.FromArgb(245, 22, 36, 30),
                fallbackBorder: NativeUiToolkit.BrassBorder, fallbackBorderPx: 1));

            AddW(NativeUiToolkit.CreateTransparentLabel(
                px + 46f * u, py + 12f * u, pw - 92f * u, 26f * u,
                Math.Max(10f, 12f * u), FontStyle.Bold, NativeUiToolkit.GoldText,
                ContentAlignment.MiddleCenter, ZPanel + 5, areaInPixels: true,
                initialText: "地图尸潮情报"));

            _headerTimeLabel = NativeUiToolkit.CreateTransparentLabel(
                px + 54f * u, py + 12f * u, 210f * u, 26f * u,
                Math.Max(9f, 9.6f * u), FontStyle.Regular, NativeUiToolkit.IvoryText,
                ContentAlignment.MiddleLeft, ZPanel + 5, areaInPixels: true,
                initialText: "");
            AddW(_headerTimeLabel);

            var closeBtn = NativeUiToolkit.CreateButton(
                NativeButtonStyle.BarSmall,
                px + pw - 116f * u, py + 9f * u, 76f * u, 26f * u,
                Math.Max(8f, 9f * u), "关闭", NativeUiToolkit.IvoryText,
                () => SetOpen(false), ZPanel + 6, areaInPixels: true, hueRotation: -32f);
            AddW(closeBtn);

            // 3 Category Tabs: 偷家尸潮 / 大尸潮 / 最终尸潮
            float tabY = py + 48f * u;
            float tabW = (pw - 48f * u) / 3f;
            float tabH = 30f * u;

            _tabMiniBtn = NativeUiToolkit.CreateButton(
                NativeButtonStyle.BarSmall,
                px + 14f * u, tabY, tabW, tabH,
                Math.Max(9f, 9.8f * u), "偷家尸潮", NativeUiToolkit.IvoryText,
                () => SelectCategory(SwarmCategory.MiniRaid),
                ZPanel + 6, areaInPixels: true);
            AddW(_tabMiniBtn);

            _tabMajorBtn = NativeUiToolkit.CreateButton(
                NativeButtonStyle.BarSmall,
                px + 24f * u + tabW, tabY, tabW, tabH,
                Math.Max(9f, 9.8f * u), "大尸潮", NativeUiToolkit.GoldText,
                () => SelectCategory(SwarmCategory.MajorSwarm),
                ZPanel + 6, areaInPixels: true);
            AddW(_tabMajorBtn);

            _tabFinalBtn = NativeUiToolkit.CreateButton(
                NativeButtonStyle.BarSmall,
                px + 34f * u + tabW * 2f, tabY, tabW, tabH,
                Math.Max(9f, 9.8f * u), "最终尸潮", NativeUiToolkit.IvoryText,
                () => SelectCategory(SwarmCategory.FinalSwarm),
                ZPanel + 6, areaInPixels: true);
            AddW(_tabFinalBtn);

            // Wave cards area
            float listTop = tabY + tabH + 12f * u;
            float footerH = 38f * u;
            float listH = ph - (listTop - py) - footerH - 8f * u;
            float cardGap = 8f * u;
            float cardH = (listH - cardGap * (CardsPerPage - 1)) / CardsPerPage;
            float cardW = pw - 28f * u;
            float cardX = px + 14f * u;

            for (int i = 0; i < CardsPerPage; i++)
            {
                float cy = listTop + i * (cardH + cardGap);
                var card = new WaveCardWidgets();

                card.Bg = NativeUiToolkit.CreateCrystalBackdrop(
                    cardX, cy, cardW, cardH, ZPanel + 4, areaInPixels: true,
                    tint: NativeUiToolkit.CrystalRowTint,
                    borderColor: NativeUiToolkit.DimBrassBorder, borderPx: 1);
                AddW(card.Bg);

                float padX = 12f * u;
                float row1H = 22f * u;
                float row2H = 22f * u;
                float row3H = Math.Max(48f * u, cardH - row1H - row2H - 10f * u);

                card.TitleLine = NativeUiToolkit.CreateTransparentLabel(
                    cardX + padX, cy + 4f * u, cardW - 130f * u, row1H,
                    Math.Max(9f, 10f * u), FontStyle.Bold, NativeUiToolkit.GoldText,
                    ContentAlignment.MiddleLeft, ZPanel + 6, areaInPixels: true);
                AddW(card.TitleLine);

                card.StatusLine = NativeUiToolkit.CreateTransparentLabel(
                    cardX + cardW - 118f * u, cy + 4f * u, 106f * u, row1H,
                    Math.Max(8.5f, 9.5f * u), FontStyle.Bold, NativeUiToolkit.MintText,
                    ContentAlignment.MiddleRight, ZPanel + 6, areaInPixels: true);
                AddW(card.StatusLine);

                card.DirAndTotalLine = NativeUiToolkit.CreateTransparentLabel(
                    cardX + padX, cy + 4f * u + row1H, cardW - padX * 2f, row2H,
                    Math.Max(8.5f, 9.2f * u), FontStyle.Regular, NativeUiToolkit.IvoryText,
                    ContentAlignment.MiddleLeft, ZPanel + 6, areaInPixels: true);
                AddW(card.DirAndTotalLine);

                card.UnitsLine = NativeUiToolkit.CreateTransparentLabel(
                    cardX + padX, cy + 6f * u + row1H + row2H, cardW - padX * 2f, row3H,
                    Math.Max(8.5f, 9f * u), FontStyle.Regular, NativeUiToolkit.MintText,
                    ContentAlignment.TopLeft, ZPanel + 6, areaInPixels: true);
                AddW(card.UnitsLine);

                _cards[i] = card;
            }

            _emptyStateLabel = NativeUiToolkit.CreateTransparentLabel(
                px + 20f * u, listTop + listH * 0.35f, pw - 40f * u, 40f * u,
                Math.Max(10f, 11.5f * u), FontStyle.Bold, NativeUiToolkit.MutedText,
                ContentAlignment.MiddleCenter, ZPanel + 8, areaInPixels: true);
            AddW(_emptyStateLabel);

            // Footer: pagination + optional multi-faction note
            float footY = py + ph - footerH;
            _multiFactionNoteLabel = NativeUiToolkit.CreateTransparentLabel(
                px + 14f * u, footY + 4f * u, pw - 270f * u, 28f * u,
                Math.Max(8f, 8.6f * u), FontStyle.Regular, NativeUiToolkit.WarnText,
                ContentAlignment.MiddleLeft, ZPanel + 6, areaInPixels: true);
            AddW(_multiFactionNoteLabel);

            _prevPageBtn = NativeUiToolkit.CreateButton(
                NativeButtonStyle.BarSmall,
                px + pw - 246f * u, footY + 4f * u, 70f * u, 26f * u,
                Math.Max(8f, 8.8f * u), "上一页", NativeUiToolkit.IvoryText,
                () => ChangePage(-1), ZPanel + 6, areaInPixels: true);
            AddW(_prevPageBtn);

            _pageLabel = NativeUiToolkit.CreateTransparentLabel(
                px + pw - 172f * u, footY + 4f * u, 82f * u, 26f * u,
                Math.Max(8.5f, 9.2f * u), FontStyle.Regular, NativeUiToolkit.IvoryText,
                ContentAlignment.MiddleCenter, ZPanel + 6, areaInPixels: true);
            AddW(_pageLabel);

            _nextPageBtn = NativeUiToolkit.CreateButton(
                NativeButtonStyle.BarSmall,
                px + pw - 86f * u, footY + 4f * u, 70f * u, 26f * u,
                Math.Max(8f, 8.8f * u), "下一页", NativeUiToolkit.IvoryText,
                () => ChangePage(1), ZPanel + 6, areaInPixels: true);
            AddW(_nextPageBtn);
        }

        private static void SelectCategory(SwarmCategory category)
        {
            if (ActiveCategory != category)
            {
                ActiveCategory = category;
                _currentPage = 0;
                _autoJumpToNextOnTabSwitch = true;
            }
            RefreshNow(forceData: true);
        }

        private static void ChangePage(int delta)
        {
            _autoJumpToNextOnTabSwitch = false;
            _currentPage += delta;
            RefreshNow(forceData: false);
        }

        private static void RenderSchedule(float u)
        {
            if (_cachedSchedule == null) return;

            NativeUiToolkit.SetLabelText(_headerTimeLabel, $"当前时间: {SwarmScheduleCalculator.FormatGameHour(_cachedSchedule.ColonyHours)}");

            UpdateTabButton(_tabMiniBtn, $"偷家尸潮 ({_cachedSchedule.MiniRaids.Count})", ActiveCategory == SwarmCategory.MiniRaid);
            UpdateTabButton(_tabMajorBtn, $"大尸潮 ({_cachedSchedule.MajorSwarms.Count})", ActiveCategory == SwarmCategory.MajorSwarm);
            UpdateTabButton(_tabFinalBtn, $"最终尸潮 ({_cachedSchedule.FinalSwarms.Count})", ActiveCategory == SwarmCategory.FinalSwarm);

            List<SwarmWaveItem> items;
            string emptyMsg;
            switch (ActiveCategory)
            {
                case SwarmCategory.FinalSwarm:
                    items = _cachedSchedule.FinalSwarms;
                    emptyMsg = "当前地图没有设置最终尸潮。";
                    break;
                case SwarmCategory.MajorSwarm:
                    items = _cachedSchedule.MajorSwarms;
                    emptyMsg = "当前地图没有设置大尸潮。";
                    break;
                default:
                    items = _cachedSchedule.MiniRaids;
                    emptyMsg = "当前地图没有设置偷家尸潮。";
                    break;
            }

            if (items.Count == 0)
            {
                for (int i = 0; i < CardsPerPage; i++)
                    SetCardVisible(_cards[i], false);
                _emptyStateLabel.Visible = true;
                NativeUiToolkit.SetLabelText(_emptyStateLabel, emptyMsg);
                _prevPageBtn.Visible = false;
                _nextPageBtn.Visible = false;
                _pageLabel.Visible = false;
            }
            else
            {
                _emptyStateLabel.Visible = false;
                int totalPages = Math.Max(1, (items.Count + CardsPerPage - 1) / CardsPerPage);

                if (_autoJumpToNextOnTabSwitch)
                {
                    _autoJumpToNextOnTabSwitch = false;
                    int nextIdx = items.FindIndex(w => !w.IsTriggered);
                    _currentPage = nextIdx >= 0 ? nextIdx / CardsPerPage : 0;
                }

                if (_currentPage < 0) _currentPage = 0;
                if (_currentPage >= totalPages) _currentPage = totalPages - 1;

                int start = _currentPage * CardsPerPage;
                for (int i = 0; i < CardsPerPage; i++)
                {
                    int idx = start + i;
                    var card = _cards[i];
                    if (idx < items.Count)
                    {
                        SetCardVisible(card, true);
                        RenderWaveCard(card, items[idx]);
                    }
                    else
                    {
                        SetCardVisible(card, false);
                    }
                }

                bool multiPage = totalPages > 1;
                _prevPageBtn.Visible = multiPage;
                _nextPageBtn.Visible = multiPage;
                _pageLabel.Visible = multiPage;
                if (multiPage)
                {
                    NativeUiToolkit.SetLabelText(_pageLabel, $"第 {_currentPage + 1} / {totalPages} 页");
                }
            }

            if (MultiWaveSwarmContext.IsActive)
            {
                _multiFactionNoteLabel.Visible = true;
                NativeUiToolkit.SetLabelText(_multiFactionNoteLabel, "提示: 多人多阵营模式下，每名存活玩家将各自独立刷出对应波次。");
            }
            else
            {
                _multiFactionNoteLabel.Visible = false;
            }
        }

        private static void UpdateTabButton(NativeUiToolkit.NativeActionButton btn, string text, bool active)
        {
            if (btn == null) return;
            Color fg = active ? NativeUiToolkit.GoldText : NativeUiToolkit.MutedText;
            Color tint = active ? Color.FromArgb(255, 250, 234, 200) : Color.FromArgb(255, 195, 205, 200);
            float hue = active ? -18f : 0f;
            btn.UpdateState(text, fg, hue, tint);
        }

        private static void SetCardVisible(WaveCardWidgets card, bool visible)
        {
            if (card == null) return;
            if (card.Bg != null) card.Bg.Visible = visible;
            if (card.TitleLine != null) card.TitleLine.Visible = visible;
            if (card.StatusLine != null) card.StatusLine.Visible = visible;
            if (card.DirAndTotalLine != null) card.DirAndTotalLine.Visible = visible;
            if (card.UnitsLine != null) card.UnitsLine.Visible = visible;
        }

        private static void RenderWaveCard(WaveCardWidgets card, SwarmWaveItem item)
        {
            if (card == null || item == null) return;

            string timeStr = SwarmScheduleCalculator.FormatGameHour(item.TriggerHour);
            string repInfo = string.Empty;
            if (item.IsRepeating)
            {
                repInfo = item.TotalOccurrences > 0
                    ? $" (第{item.OccurrenceIndex}/{item.TotalOccurrences}波, 每{item.RepeatPeriodH}h)"
                    : $" (第{item.OccurrenceIndex}波, 每{item.RepeatPeriodH}h)";
            }
            string warnInfo = item.NotifyAdvanceHours > 0 ? $" [提前{item.NotifyAdvanceHours}h预警]" : string.Empty;
            string condInfo = item.HasCondition ? " [条件触发]" : string.Empty;

            Color titleColor = item.IsTriggered
                ? NativeUiToolkit.MutedText
                : (item.Category == SwarmCategory.FinalSwarm || item.IsNotifying ? NativeUiToolkit.WarnText : NativeUiToolkit.GoldText);

            NativeUiToolkit.SetLabelText(card.TitleLine, $"{timeStr}  ·  {item.EventName}{repInfo}{warnInfo}{condInfo}", titleColor);

            string statusText = item.IsTriggered ? "已触发" : (item.IsNotifying ? "预警中!" : "未触发");
            Color statusColor = item.IsTriggered ? NativeUiToolkit.MutedText : (item.IsNotifying ? NativeUiToolkit.WarnText : NativeUiToolkit.MintText);
            NativeUiToolkit.SetLabelText(card.StatusLine, statusText, statusColor);

            string totalText = SwarmScheduleCalculator.FormatCountRange(item.TotalMin, item.TotalMax);
            NativeUiToolkit.SetLabelText(
                card.DirAndTotalLine,
                $"{item.DirectionsText}    |    总计: {totalText} 只",
                item.IsTriggered ? NativeUiToolkit.MutedText : NativeUiToolkit.IvoryText);

            string breakdown = SwarmScheduleCalculator.FormatUnitBreakdownLine(item.UnitBreakdown);
            NativeUiToolkit.SetLabelText(
                card.UnitsLine,
                $"兵种构成: {breakdown}",
                item.IsTriggered ? NativeUiToolkit.MutedText : NativeUiToolkit.MintText);
        }

        private static void DestroyPanelOnly()
        {
            LockstepClock.EnterVisualVfxContext();
            try
            {
                for (int i = 0; i < _panelWidgets.Count; i++)
                {
                    var w = _panelWidgets[i];
                    NativeUiToolkit.SafeRemove(ref w);
                }
                _panelWidgets.Clear();
                for (int i = 0; i < _cards.Length; i++) _cards[i] = null;
                _headerTimeLabel = null;
                _tabMiniBtn = null;
                _tabMajorBtn = null;
                _tabFinalBtn = null;
                _emptyStateLabel = null;
                _multiFactionNoteLabel = null;
                _prevPageBtn = null;
                _nextPageBtn = null;
                _pageLabel = null;
            }
            finally
            {
                LockstepClock.ExitVisualVfxContext();
            }
        }

        private static void DestroyAll()
        {
            DestroyPanelOnly();
            LockstepClock.EnterVisualVfxContext();
            try
            {
                NativeUiToolkit.SafeRemove(ref _hudButton);
                _attachedParent = null;
            }
            finally
            {
                LockstepClock.ExitVisualVfxContext();
            }
        }
    }
}
