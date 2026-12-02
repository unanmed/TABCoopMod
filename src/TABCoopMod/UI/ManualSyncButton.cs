using System;
using System.Drawing;
using DXVision;
using TABCoopMod.Core;
using TABCoopMod.Determinism;
using TABCoopMod.Sync;

namespace TABCoopMod.UI
{
    /// <summary>
    /// Small in-game HUD buttons:
    /// - "手动同步 (F9)": Host click -> export/broadcast a fresh snapshot; Client click -> ask Host.
    /// - "延迟: Nt": test-only, cycles the local InputDelayTicks (freezes adaptive delay) so a
    ///   loopback session can check whether changing the input delay alone causes desync.
    /// </summary>
    public static class ManualSyncButton
    {
        private const int Z = 2147483600;
        private static DXTextObject _button;
        private static DXTextObject _delayButton;
        private static DXObject _parent;
        private static float _lastUnit = -1f;
        private static double _lastRefreshTicks = -1000.0;

        public static void Tick()
        {
            bool visible = CoopSessionManager.IsSessionActive
                && CoopSessionManager.IsInSyncedLevel
                && !LockstepClock.LoadingLevel
                && !GameBridge.IsGameLoading()
                && !GameBridge.IsLevelEnded()
                && (DXGame.Current?.IAIterationInt ?? 0) > 0
                && GameBridge.CurrentLevelState != null;

            if (!visible)
            {
                Destroy();
                return;
            }

            var grid = DXIsometricGridObject.Current;
            if (grid == null)
            {
                Destroy();
                return;
            }

            float u = DXScene.Unit > 0f ? DXScene.Unit : 1f;
            bool unitChanged = Math.Abs(_lastUnit - u) > 0.02f;

            double now = DXHelper_Environment.Ticks;
            if (!unitChanged && _button != null && ReferenceEquals(_parent, grid)
                && now - _lastRefreshTicks < 200.0 && now >= _lastRefreshTicks)
                return;
            _lastRefreshTicks = now;

            if (_button == null || !ReferenceEquals(_parent, grid) || unitChanged)
            {
                Destroy();
                Build(grid);
            }

            if (_button != null)
            {
                _button.Visible = true;
                UpdateArea();
            }
            if (_delayButton != null)
            {
                _delayButton.Visible = true;
            }
        }

        public static void Reset()
        {
            Destroy();
            _lastUnit = -1f;
            _lastRefreshTicks = -1000.0;
        }

        private static DXTextObject CreateTextButton()
        {
            var b = new DXTextObject
            {
                Z = Z,
                InheritImageAttributes = false
            };
            b.State.AreaStyle = DXObjectState.TAreaStyle.AreaInPixels;
            float u = DXScene.Unit > 0f ? DXScene.Unit : 1f;
            b.TextRenderer.Font = new Font("Microsoft YaHei", Math.Max(8f, 9f * u), FontStyle.Bold);
            b.TextRenderer.TextAlign = ContentAlignment.MiddleCenter;
            b.TextRenderer.ColorText = Color.White;
            b.TextRenderer.ColorBackground = Color.FromArgb(235, 24, 44, 66);
            b.TextRenderer.ColorAreaBorder = Color.Cyan;
            b.TextRenderer.AreaBorderWidth = 1.5f;
            b.TextRenderer.MakeTransparent = false;
            b.MouseClickInteractionEnabled = true;
            return b;
        }

        private static void Build(DXObject grid)
        {
            LockstepClock.EnterVisualVfxContext();
            try
            {
                _parent = grid;
                float u = DXScene.Unit > 0f ? DXScene.Unit : 1f;
                _lastUnit = u;

                _button = CreateTextButton();
                _button.MouseLeftUp += _ =>
                {
                    try
                    {
                        CoopSessionManager.RequestManualResync();
                    }
                    catch (Exception ex)
                    {
                        ModLogger.Warn($"[ManualSyncButton] Click failed: {ex.Message}");
                    }
                };
                _button.Text = "手动同步 (F9)";
                grid.AddObject(_button);

                _delayButton = CreateTextButton();
                _delayButton.MouseLeftUp += _ =>
                {
                    try
                    {
                        int cur = CoopSessionManager.InputDelayTicks;
                        int next = cur >= CoopSessionManager.MaxInputDelayTicks
                            ? CoopSessionManager.MinInputDelayTicks
                            : cur + 1;
                        CoopSessionManager.SetInputDelayTicksForTest(next);
                        UpdateArea();
                    }
                    catch (Exception ex)
                    {
                        ModLogger.Warn($"[ManualSyncButton] Delay click failed: {ex.Message}");
                    }
                };
                grid.AddObject(_delayButton);

                UpdateArea();
            }
            catch (Exception ex)
            {
                ModLogger.Warn($"[ManualSyncButton] Build failed: {ex.Message}");
                Destroy();
                _parent = null;
            }
            finally
            {
                LockstepClock.ExitVisualVfxContext();
            }
        }

        private static void UpdateArea()
        {
            float u = DXScene.Unit > 0f ? DXScene.Unit : 1f;
            if (_button != null)
            {
                _button.State.Area = new RectangleF(10f * u, 38f * u, 180f * u, 24f * u);
            }
            if (_delayButton != null)
            {
                _delayButton.State.Area = new RectangleF(10f * u, 66f * u, 180f * u, 24f * u);
                _delayButton.Text = $"延迟: {CoopSessionManager.InputDelayTicks}t (点击)";
            }
        }

        private static void Destroy()
        {
            if (_button != null)
            {
                try { _button.RemoveFromParent(); } catch { }
                _button = null;
            }
            if (_delayButton != null)
            {
                try { _delayButton.RemoveFromParent(); } catch { }
                _delayButton = null;
            }
            _parent = null;
        }
    }
}
