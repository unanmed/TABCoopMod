using System;
using System.Drawing;
using DXVision;
using DXVision.GUI;
using TABCoopMod.Core;
using TABCoopMod.Determinism;
using TABCoopMod.Sync;

namespace TABCoopMod.UI
{
    /// <summary>
    /// Non-blocking HUD prompt displayed on both Host and Client independently when entering a new
    /// map or loading a save in ReplayRecordMode.Ask. Never opens DXModalScreen or mutates DXGame.Paused,
    /// keeping lockstep simulation 100% unaffected while MatchRecordingManager buffers Tick 0+ in staging.
    /// </summary>
    public static class RecordingPromptOverlay
    {
        private const int ZBase = 2147483610;

        private static DXObject _attachedParent;
        private static DXObject _panelBg;
        private static DXObject _topBorder;
        private static DXObject _bottomBorder;
        private static DXTextObject _lblTitle;
        private static DXTextObject _lblBody;
        private static NativeUiToolkit.NativeActionButton _btnRecord;
        private static NativeUiToolkit.NativeActionButton _btnSkip;
        private static NativeUiToolkit.NativeActionButton _btnAlways;
        private static NativeUiToolkit.NativeActionButton _btnNever;
        private static float _lastUnit = -1f;
        private static float _lastScreenW = -1f;
        private static double _lastRefreshTicks = -1000.0;

        public static bool IsVisible => _panelBg != null && _panelBg.Visible;

        public static void Reset()
        {
            Destroy();
            _lastUnit = -1f;
            _lastScreenW = -1f;
            _lastRefreshTicks = -1000.0;
        }

        public static void Tick()
        {
            bool shouldShow = CoopSessionManager.IsSessionActive
                && CoopSessionManager.IsInSyncedLevel
                && MatchRecordingManager.IsPromptVisible
                && !LockstepClock.LoadingLevel
                && !GameBridge.IsGameLoading()
                && !GameBridge.IsLevelEnded()
                && GameBridge.CurrentLevelState != null;

            if (!shouldShow)
            {
                if (_panelBg != null) Destroy();
                return;
            }

            var grid = DXIsometricGridObject.Current;
            if (grid == null)
            {
                if (_panelBg != null) Destroy();
                return;
            }

            float u = DXScene.Unit > 0f ? DXScene.Unit : 1f;
            float screenW = DXScene.ScreenArea.Width > 100f
                ? DXScene.ScreenArea.Width
                : 1280f * u;

            bool needRebuild = _panelBg == null
                || !ReferenceEquals(_attachedParent, grid)
                || Math.Abs(_lastUnit - u) > 0.02f
                || Math.Abs(_lastScreenW - screenW) > 4f;

            double now = DXHelper_Environment.Ticks;
            if (!needRebuild && now - _lastRefreshTicks < 200.0 && now >= _lastRefreshTicks)
                return;
            _lastRefreshTicks = now;

            if (needRebuild)
            {
                Destroy();
                Build(grid, u, screenW);
            }
        }

        private static void Build(DXObject grid, float u, float screenW)
        {
            LockstepClock.EnterVisualVfxContext();
            try
            {
                _attachedParent = grid;
                _lastUnit = u;
                _lastScreenW = screenW;

                float w = 436f * u;
                float h = 158f * u;
                float x = Math.Max(12f * u, (screenW - w) * 0.5f);
                float y = 78f * u;

                _panelBg = NativeUiToolkit.CreateCrystalBackdrop(
                    x, y, w, h, ZBase, areaInPixels: true,
                    tint: NativeUiToolkit.CrystalPanelTint,
                    borderColor: NativeUiToolkit.BrassBorder,
                    borderPx: 2);
                grid.AddObject(_panelBg);

                _topBorder = NativeUiToolkit.CreateSprite(
                    x - 2f * u, y - 4f * u, w + 4f * u, 11f * u,
                    "Interface", "WindowSmallBorderTop", ZBase + 1, areaInPixels: true);
                grid.AddObject(_topBorder);

                _bottomBorder = NativeUiToolkit.CreateSprite(
                    x - 2f * u, y + h - 7f * u, w + 4f * u, 11f * u,
                    "Interface", "WindowSmallBorderBottom", ZBase + 1, areaInPixels: true);
                grid.AddObject(_bottomBorder);

                bool isHost = CoopSessionManager.Transport != null && CoopSessionManager.Transport.IsHost;
                string roleLabel = isHost ? "房主" : $"客机 P{CoopSessionManager.Transport?.LocalPlayerId ?? 2}";

                _lblTitle = NativeUiToolkit.CreateTransparentLabel(
                    x + 14f * u, y + 10f * u, w - 28f * u, 24f * u,
                    Math.Max(9.5f, 10.5f * u), FontStyle.Bold,
                    NativeUiToolkit.GoldText, ContentAlignment.MiddleCenter,
                    ZBase + 2, areaInPixels: true,
                    initialText: $"是否录制本局联机录像？（{roleLabel}）");
                grid.AddObject(_lblTitle);

                _lblBody = NativeUiToolkit.CreateTransparentLabel(
                    x + 16f * u, y + 36f * u, w - 32f * u, 42f * u,
                    Math.Max(8f, 8.6f * u), FontStyle.Regular,
                    NativeUiToolkit.IvoryText, ContentAlignment.MiddleCenter,
                    ZBase + 2, areaInPixels: true,
                    initialText: "录像将保存开局存档、重同步快照与全部操作记录，用于回放与问题排查。\n中途重同步自动沿用本局选择；进入新地图或读档时重新询问。");
                grid.AddObject(_lblBody);

                float padX = 16f * u;
                float gapX = 12f * u;
                float btnW = (w - padX * 2f - gapX) * 0.5f;
                float row1Y = y + 84f * u;
                float row1H = 32f * u;
                float row2Y = y + 122f * u;
                float row2H = 26f * u;

                _btnRecord = NativeUiToolkit.CreateButton(
                    NativeButtonStyle.BarSmall,
                    x + padX, row1Y, btnW, row1H,
                    Math.Max(8.5f, 9.5f * u), "是，录制本局", NativeUiToolkit.MintText,
                    () =>
                    {
                        MatchRecordingManager.AcceptCurrentMatch(alwaysFromNowOn: false);
                        Destroy();
                    },
                    ZBase + 3, areaInPixels: true,
                    hueRotation: 0f,
                    iconCategory: "Interface", iconName: "IconPlay", iconTint: NativeUiToolkit.MintText, iconSizePx: 11f * u);
                grid.AddObject(_btnRecord);

                _btnSkip = NativeUiToolkit.CreateButton(
                    NativeButtonStyle.BarSmall,
                    x + padX + btnW + gapX, row1Y, btnW, row1H,
                    Math.Max(8.5f, 9.5f * u), "否，不录制", Color.FromArgb(255, 245, 222, 210),
                    () =>
                    {
                        MatchRecordingManager.DeclineCurrentMatch(neverAskAgain: false);
                        Destroy();
                    },
                    ZBase + 3, areaInPixels: true,
                    hueRotation: -120f, colorHue: Color.FromArgb(255, 235, 210, 210));
                grid.AddObject(_btnSkip);

                _btnAlways = NativeUiToolkit.CreateButton(
                    NativeButtonStyle.RectangularSmall,
                    x + padX, row2Y, btnW, row2H,
                    Math.Max(7.8f, 8.2f * u), "以后总是自动录制", NativeUiToolkit.GoldText,
                    () =>
                    {
                        MatchRecordingManager.AcceptCurrentMatch(alwaysFromNowOn: true);
                        Destroy();
                    },
                    ZBase + 3, areaInPixels: true);
                grid.AddObject(_btnAlways);

                _btnNever = NativeUiToolkit.CreateButton(
                    NativeButtonStyle.RectangularSmall,
                    x + padX + btnW + gapX, row2Y, btnW, row2H,
                    Math.Max(7.8f, 8.2f * u), "以后不再提示", Color.LightGray,
                    () =>
                    {
                        MatchRecordingManager.DeclineCurrentMatch(neverAskAgain: true);
                        Destroy();
                    },
                    ZBase + 3, areaInPixels: true);
                grid.AddObject(_btnNever);
            }
            catch (Exception ex)
            {
                ModLogger.Warn($"[RecordingPromptOverlay] Build failed: {ex.Message}");
                Destroy();
            }
            finally
            {
                LockstepClock.ExitVisualVfxContext();
            }
        }

        private static void Destroy()
        {
            LockstepClock.EnterVisualVfxContext();
            try
            {
                NativeUiToolkit.SafeRemove(ref _btnRecord);
                NativeUiToolkit.SafeRemove(ref _btnSkip);
                NativeUiToolkit.SafeRemove(ref _btnAlways);
                NativeUiToolkit.SafeRemove(ref _btnNever);
                NativeUiToolkit.SafeRemove(ref _lblBody);
                NativeUiToolkit.SafeRemove(ref _lblTitle);
                NativeUiToolkit.SafeRemove(ref _topBorder);
                NativeUiToolkit.SafeRemove(ref _bottomBorder);
                NativeUiToolkit.SafeRemove(ref _panelBg);
                _attachedParent = null;
            }
            finally
            {
                LockstepClock.ExitVisualVfxContext();
            }
        }
    }
}
