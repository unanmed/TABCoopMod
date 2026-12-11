using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using DXVision;
using TABCoopMod.Commands;
using TABCoopMod.Core;
using TABCoopMod.Determinism;
using TABCoopMod.Sync;

namespace TABCoopMod.UI
{
    /// <summary>
    /// In-game co-op chat overlay:
    /// - Compact [聊天 (Key)] + [改键] strip positioned directly above the bottom-left SwarmInfoPanel button.
    /// - Chat history rendered via DXTextObject (AreaInPixels, auto-fades after 12s of inactivity).
    /// - Route 1 typing box: borderless WinForms TextBox owned by the game HWND so Chinese IME,
    ///   arrow-key cursor movement, and Ctrl+C/V/A work natively without DXEditBoxObject quirks.
    /// </summary>
    public static class InGameChatOverlay
    {
        private const int ZBase = 2147483582;
        private const int MaxStoredMessages = 30;
        private const int MaxVisibleMessages = 6;
        private const double AutoHideDelayMs = 12000.0;

        public sealed class ChatEntry
        {
            public byte SenderPid;
            public string SenderName;
            public string Text;
            public double ReceivedAtTicks;
        }

        private sealed class Win32WindowWrapper : IWin32Window
        {
            public IntPtr Handle { get; }
            public Win32WindowWrapper(IntPtr handle) => Handle = handle;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("user32.dll")]
        private static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);

        [DllImport("user32.dll")]
        private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        private static extern IntPtr SetFocus(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern IntPtr GetActiveWindow();

        private static readonly List<ChatEntry> _messages = new List<ChatEntry>(MaxStoredMessages + 2);
        private static double _lastMessageTicks = -100000.0;

        private static DXObject _attachedParent;
        private static float _lastUnit = -1f;
        private static float _lastScreenW;
        private static float _lastScreenH;
        private static double _lastRefreshTicks = -1000.0;

        private static NativeUiToolkit.NativeActionButton _btnChat;
        private static NativeUiToolkit.NativeActionButton _btnRebind;
        private static DXTextObject _rebindHintLabel;
        private static DXObject _msgBg;
        private static readonly DXTextObject[] _msgLines = new DXTextObject[MaxVisibleMessages];

        private static RectangleF _lastStripRect;
        private static string _lastBtnText = string.Empty;
        private static bool _isRebinding;

        // WinForms borderless input popup (created lazily on main UI thread)
        private static Form _inputForm;
        private static TextBox _inputBox;
        private static bool _isInputActive;
        private static double _ignoreDeactivateUntilTicks = -1000.0;

        public static bool IsInputActive => _isInputActive || _isRebinding;

        public static void AddMessage(byte senderPid, string senderName, string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            string cleanName = string.IsNullOrWhiteSpace(senderName) ? $"P{senderPid}" : senderName.Trim();
            string cleanText = text.Trim();
            if (cleanText.Length > 200) cleanText = cleanText.Substring(0, 200);

            _messages.Add(new ChatEntry
            {
                SenderPid = senderPid,
                SenderName = cleanName,
                Text = cleanText,
                ReceivedAtTicks = DXHelper_Environment.Ticks
            });
            while (_messages.Count > MaxStoredMessages)
                _messages.RemoveAt(0);

            _lastMessageTicks = DXHelper_Environment.Ticks;
            _lastRefreshTicks = -1000.0;
        }

        public static bool TryHandleKeyDown(DXKeys key)
        {
            if (!ShouldBeAvailable()) return false;

            if (_isRebinding)
            {
                if (key == DXKeys.Escape)
                {
                    _isRebinding = false;
                    _lastRefreshTicks = -1000.0;
                    return true;
                }
                if (IsModifierOnlyKey(key))
                    return true;

                LocalPreferencesStore.SetChatOpenKeyForActivePreset(key);
                _isRebinding = false;
                _lastRefreshTicks = -1000.0;
                return true;
            }

            if (_isInputActive)
            {
                // Swallow all game keys while WinForms input box is active.
                if (key == DXKeys.Escape)
                    CloseInput(returnFocus: true);
                return true;
            }

            if (key == LocalPreferencesStore.GetChatOpenKey())
            {
                OpenInput();
                return true;
            }

            return false;
        }

        private static bool IsModifierOnlyKey(DXKeys key)
        {
            return key == DXKeys.None
                || key == DXKeys.LShiftKey || key == DXKeys.RShiftKey || key == DXKeys.ShiftKey
                || key == DXKeys.LControlKey || key == DXKeys.RControlKey || key == DXKeys.ControlKey
                || key == DXKeys.LMenu || key == DXKeys.RMenu || key == DXKeys.Menu;
        }

        public static void Reset()
        {
            CloseInput(returnFocus: false);
            _isRebinding = false;
            _messages.Clear();
            _lastMessageTicks = -100000.0;
            _lastUnit = -1f;
            _lastScreenW = 0f;
            _lastScreenH = 0f;
            _lastRefreshTicks = -1000.0;
            _lastStripRect = RectangleF.Empty;
            _lastBtnText = string.Empty;
            DestroyUi();
        }

        private static bool ShouldBeAvailable()
        {
            return CoopSessionManager.IsSessionActive
                && CoopSessionManager.IsInSyncedLevel
                && !LockstepClock.LoadingLevel
                && !GameBridge.IsGameLoading()
                && !GameBridge.IsLevelEnded()
                && (DXGame.Current?.IAIterationInt ?? 0) > 0
                && GameBridge.CurrentLevelState != null;
        }

        public static void Tick()
        {
            if (!ShouldBeAvailable())
            {
                if (_isInputActive) CloseInput(returnFocus: false);
                _isRebinding = false;
                if (_attachedParent != null) DestroyUi();
                return;
            }

            double now = DXHelper_Environment.Ticks;
            if (now - _lastRefreshTicks < 120.0 && now >= _lastRefreshTicks)
                return;
            _lastRefreshTicks = now;

            RefreshUi(now);
        }

        private static void RefreshUi(double now)
        {
            var grid = DXIsometricGridObject.Current;
            if (grid == null)
            {
                DestroyUi();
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
                    DestroyUi();
                    _attachedParent = grid;
                    _lastUnit = u;
                    _lastScreenW = sw;
                    _lastScreenH = sh;
                    BuildUi(grid, u, sw, sh);
                }

                RectangleF anchor = ComputeStripAnchor(u, sw, sh);
                if (Math.Abs(anchor.X - _lastStripRect.X) > 0.5f || Math.Abs(anchor.Y - _lastStripRect.Y) > 0.5f)
                {
                    _lastStripRect = anchor;
                    RepositionUi(anchor, u);
                }

                string keyLabel = LocalPreferencesStore.FormatKeyLabel(LocalPreferencesStore.GetChatOpenKey());
                string desiredBtnText = $"聊天 ({keyLabel})";
                if (!string.Equals(_lastBtnText, desiredBtnText, StringComparison.Ordinal) && _btnChat != null)
                {
                    _lastBtnText = desiredBtnText;
                    _btnChat.UpdateState(desiredBtnText, NativeUiToolkit.IvoryText, 0f, Color.White);
                }

                if (_rebindHintLabel != null)
                {
                    _rebindHintLabel.Visible = _isRebinding;
                    if (_isRebinding)
                    {
                        string preset = LocalPreferencesStore.GetActiveChatPresetLabel();
                        NativeUiToolkit.SetLabelText(_rebindHintLabel, $"[{preset}] 请按新聊天键 (Esc取消)...", NativeUiToolkit.WarnText);
                    }
                }

                bool showHistory = _messages.Count > 0
                    && (_isInputActive || _isRebinding || (now - _lastMessageTicks <= AutoHideDelayMs && now >= _lastMessageTicks));

                if (_msgBg != null) _msgBg.Visible = showHistory;
                for (int i = 0; i < MaxVisibleMessages; i++)
                {
                    if (_msgLines[i] == null) continue;
                    if (!showHistory)
                    {
                        _msgLines[i].Visible = false;
                        continue;
                    }

                    int start = Math.Max(0, _messages.Count - MaxVisibleMessages);
                    int idx = start + i;
                    if (idx < _messages.Count)
                    {
                        var entry = _messages[idx];
                        _msgLines[i].Visible = true;
                        NativeUiToolkit.SetLabelText(
                            _msgLines[i],
                            $"[{entry.SenderName}]: {entry.Text}",
                            GetPlayerColor(entry.SenderPid));
                    }
                    else
                    {
                        _msgLines[i].Visible = false;
                    }
                }
            }
            catch (Exception ex)
            {
                ModLogger.Warn($"[InGameChatOverlay] Refresh failed: {ex.Message}");
            }
            finally
            {
                LockstepClock.ExitVisualVfxContext();
            }
        }

        private static RectangleF ComputeStripAnchor(float u, float sw, float sh)
        {
            float stripX = 10f * u;
            float stripY;

            if (SwarmInfoPanel.TryGetHudButtonRect(out RectangleF swarmRect))
            {
                stripY = swarmRect.Top - 30f * u;
            }
            else if (GameBridge.TryGetNativeBottomLeftHudRects(out RectangleF nextSwarmRect, out bool nextVis, out RectangleF miniMapRect))
            {
                if (nextVis && nextSwarmRect.Width > 1f)
                    stripY = nextSwarmRect.Top - 32f * u;
                else if (miniMapRect.Width > 1f)
                    stripY = miniMapRect.Top - 62f * u;
                else
                    stripY = sh - 286f * u;
            }
            else
            {
                stripY = sh - 286f * u;
            }

            stripY = Math.Max(150f * u, Math.Min(sh - 34f * u, stripY));
            return new RectangleF(stripX, stripY, 380f * u, 24f * u);
        }

        private static void BuildUi(DXObject grid, float u, float sw, float sh)
        {
            RectangleF anchor = ComputeStripAnchor(u, sw, sh);
            _lastStripRect = anchor;

            string keyLabel = LocalPreferencesStore.FormatKeyLabel(LocalPreferencesStore.GetChatOpenKey());
            _lastBtnText = $"聊天 ({keyLabel})";

            _btnChat = NativeUiToolkit.CreateButton(
                NativeButtonStyle.BarSmall,
                anchor.X, anchor.Y, 108f * u, 24f * u,
                Math.Max(8f, 8.8f * u), _lastBtnText, NativeUiToolkit.IvoryText,
                () => OpenInput(),
                ZBase + 2, areaInPixels: true);
            grid.AddObject(_btnChat);

            _btnRebind = NativeUiToolkit.CreateButton(
                NativeButtonStyle.BarSmall,
                anchor.X + 112f * u, anchor.Y, 54f * u, 24f * u,
                Math.Max(8f, 8.5f * u), "改键", NativeUiToolkit.GoldText,
                () =>
                {
                    if (_isInputActive) CloseInput(returnFocus: false);
                    _isRebinding = !_isRebinding;
                    _lastRefreshTicks = -1000.0;
                },
                ZBase + 2, areaInPixels: true);
            grid.AddObject(_btnRebind);

            _rebindHintLabel = NativeUiToolkit.CreateTransparentLabel(
                anchor.X + 172f * u, anchor.Y, 240f * u, 24f * u,
                Math.Max(8.5f, 9f * u), FontStyle.Bold, NativeUiToolkit.WarnText,
                ContentAlignment.MiddleLeft, ZBase + 3, areaInPixels: true);
            _rebindHintLabel.Visible = false;
            grid.AddObject(_rebindHintLabel);

            float lineH = 18f * u;
            float boxH = MaxVisibleMessages * lineH + 10f * u;
            float boxY = anchor.Y - boxH - 6f * u;

            _msgBg = NativeUiToolkit.CreateSprite(
                anchor.X, boxY, anchor.Width, boxH,
                null, null, ZBase, areaInPixels: true,
                fallbackBg: Color.FromArgb(185, 8, 18, 14),
                fallbackBorder: NativeUiToolkit.DimBrassBorder, fallbackBorderPx: 1);
            _msgBg.Visible = false;
            grid.AddObject(_msgBg);

            for (int i = 0; i < MaxVisibleMessages; i++)
            {
                var lbl = NativeUiToolkit.CreateTransparentLabel(
                    anchor.X + 8f * u, boxY + 5f * u + i * lineH, anchor.Width - 16f * u, lineH,
                    Math.Max(8.5f, 9.2f * u), FontStyle.Regular, NativeUiToolkit.IvoryText,
                    ContentAlignment.MiddleLeft, ZBase + 1, areaInPixels: true);
                lbl.Visible = false;
                grid.AddObject(lbl);
                _msgLines[i] = lbl;
            }
        }

        private static void RepositionUi(RectangleF anchor, float u)
        {
            if (_btnChat != null) _btnChat.State.Area = new RectangleF(anchor.X, anchor.Y, 108f * u, 24f * u);
            if (_btnRebind != null) _btnRebind.State.Area = new RectangleF(anchor.X + 112f * u, anchor.Y, 54f * u, 24f * u);
            if (_rebindHintLabel != null) _rebindHintLabel.State.Area = new RectangleF(anchor.X + 172f * u, anchor.Y, 240f * u, 24f * u);

            float lineH = 18f * u;
            float boxH = MaxVisibleMessages * lineH + 10f * u;
            float boxY = anchor.Y - boxH - 6f * u;
            if (_msgBg != null) _msgBg.State.Area = new RectangleF(anchor.X, boxY, anchor.Width, boxH);
            for (int i = 0; i < MaxVisibleMessages; i++)
            {
                if (_msgLines[i] != null)
                    _msgLines[i].State.Area = new RectangleF(anchor.X + 8f * u, boxY + 5f * u + i * lineH, anchor.Width - 16f * u, lineH);
            }
        }

        private static void OpenInput()
        {
            if (!ShouldBeAvailable()) return;
            _isRebinding = false;
            EnsureWinFormsInputCreated();
            if (_inputForm == null || _inputBox == null) return;

            IntPtr gameHwnd = ResolveGameWindowHandle();
            if (gameHwnd == IntPtr.Zero) return;

            float u = DXScene.Unit > 0f ? DXScene.Unit : 1f;
            float sw = DXScene.ScreenArea.Width > 0 ? DXScene.ScreenArea.Width : 1920f;
            float sh = DXScene.ScreenArea.Height > 0 ? DXScene.ScreenArea.Height : 1080f;
            RectangleF anchor = ComputeStripAnchor(u, sw, sh);

            if (GetClientRect(gameHwnd, out RECT clientRect))
            {
                int cw = Math.Max(1, clientRect.Right - clientRect.Left);
                int ch = Math.Max(1, clientRect.Bottom - clientRect.Top);
                float sx = cw / sw;
                float sy = ch / sh;

                var pt = new POINT
                {
                    X = (int)Math.Round(anchor.X * sx),
                    Y = (int)Math.Round(anchor.Y * sy)
                };
                ClientToScreen(gameHwnd, ref pt);

                int wPx = Math.Max(220, (int)Math.Round(anchor.Width * sx));
                int hPx = Math.Max(24, (int)Math.Round(26f * u * sy));
                _inputForm.Bounds = new Rectangle(pt.X, pt.Y, wPx, hPx);
            }

            _isInputActive = true;
            _ignoreDeactivateUntilTicks = DXHelper_Environment.Ticks + 150.0;
            _inputBox.Text = string.Empty;

            if (!_inputForm.Visible)
                _inputForm.Show(new Win32WindowWrapper(gameHwnd));
            _inputForm.BringToFront();
            _inputBox.Focus();
            _lastRefreshTicks = -1000.0;
        }

        private static void CloseInput(bool returnFocus)
        {
            _isInputActive = false;
            if (_inputForm != null && _inputForm.Visible)
            {
                try { _inputForm.Hide(); } catch { }
            }
            if (returnFocus)
            {
                IntPtr gameHwnd = ResolveGameWindowHandle();
                if (gameHwnd != IntPtr.Zero)
                {
                    try { SetFocus(gameHwnd); } catch { }
                }
            }
            _lastRefreshTicks = -1000.0;
        }

        private static void EnsureWinFormsInputCreated()
        {
            if (_inputForm != null && !_inputForm.IsDisposed) return;

            _inputForm = new Form
            {
                FormBorderStyle = FormBorderStyle.None,
                ShowInTaskbar = false,
                StartPosition = FormStartPosition.Manual,
                BackColor = Color.FromArgb(14, 28, 22),
                Padding = new Padding(4, 4, 4, 4),
                KeyPreview = true
            };
            _inputForm.Paint += (s, e) =>
            {
                using (var pen = new Pen(NativeUiToolkit.GoldBorder, 1f))
                {
                    e.Graphics.DrawRectangle(pen, 0, 0, _inputForm.Width - 1, _inputForm.Height - 1);
                }
            };
            _inputForm.Deactivate += (s, e) =>
            {
                if (DXHelper_Environment.Ticks >= _ignoreDeactivateUntilTicks && _isInputActive)
                    CloseInput(returnFocus: false);
            };

            _inputBox = new TextBox
            {
                Dock = DockStyle.Fill,
                BorderStyle = BorderStyle.None,
                BackColor = Color.FromArgb(14, 28, 22),
                ForeColor = NativeUiToolkit.GoldText,
                Font = new Font("Microsoft YaHei", 10f, FontStyle.Regular),
                MaxLength = 200
            };
            _inputBox.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter)
                {
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                    string msg = (_inputBox.Text ?? string.Empty).Trim();
                    CloseInput(returnFocus: true);
                    if (!string.IsNullOrEmpty(msg))
                        CoopSessionManager.SendChatMessage(msg);
                }
                else if (e.KeyCode == Keys.Escape)
                {
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                    CloseInput(returnFocus: true);
                }
            };

            _inputForm.Controls.Add(_inputBox);
        }

        private static IntPtr ResolveGameWindowHandle()
        {
            try
            {
                IntPtr h = Process.GetCurrentProcess().MainWindowHandle;
                if (h != IntPtr.Zero) return h;
                return GetActiveWindow();
            }
            catch
            {
                return IntPtr.Zero;
            }
        }

        private static Color GetPlayerColor(byte pid)
        {
            switch (pid)
            {
                case 1: return Color.DeepSkyBlue;
                case 2: return Color.LightGreen;
                case 3: return Color.Orange;
                case 4: return Color.Plum;
                case 5: return Color.Gold;
                case 6: return Color.Violet;
                default: return NativeUiToolkit.IvoryText;
            }
        }

        private static void DestroyUi()
        {
            LockstepClock.EnterVisualVfxContext();
            try
            {
                NativeUiToolkit.SafeRemove(ref _btnChat);
                NativeUiToolkit.SafeRemove(ref _btnRebind);
                NativeUiToolkit.SafeRemove(ref _rebindHintLabel);
                NativeUiToolkit.SafeRemove(ref _msgBg);
                for (int i = 0; i < _msgLines.Length; i++)
                    NativeUiToolkit.SafeRemove(ref _msgLines[i]);
                _attachedParent = null;
            }
            finally
            {
                LockstepClock.ExitVisualVfxContext();
            }
        }
    }
}
