using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using AvaTrack.Core.Avatars;
using AvaTrack.Core.Profiles;
using UnityEngine;

namespace AvaTrack.UI.Studio
{
    /// <summary>
    /// Global expression hotkeys (work while AvaTrack is in the background): each binding toggles one avatar
    /// expression. Keys are read with the Win32 key state each frame, so nothing is intercepted and other apps
    /// still receive the key. Bindings are saved per avatar in the profile's hotkeys list.
    /// </summary>
    public sealed class ExpressionHotkeys
    {
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);

        private const int VkShift = 0x10, VkCtrl = 0x11, VkAlt = 0x12;
        private readonly HashSet<string> _down = new HashSet<string>();
        private readonly List<string> _pressedBuffer = new List<string>(8);
        private readonly Dictionary<string, bool> _active = new Dictionary<string, bool>();
        private static readonly int[] BindableKeyCodes = BuildBindableKeys();
        private static bool _apiOk = true;

        /// <summary>Set while the UI waits for a key to assign to this expression id.</summary>
        public string Listening { get; private set; }
        public event Action Changed;

        public static bool IsDown(int vk)
        {
            if (!_apiOk) return false;
            try { return (GetAsyncKeyState(vk) & 0x8000) != 0; }
            catch (Exception) { _apiOk = false; return false; }
        }

        /// <summary>"Ctrl+Shift+F1", "Alt+Numpad3", "K".</summary>
        public static string KeyName(int vk)
        {
            if (vk >= 0x70 && vk <= 0x87) return "F" + (vk - 0x6F);
            if (vk >= 0x30 && vk <= 0x39) return ((char)vk).ToString();
            if (vk >= 0x41 && vk <= 0x5A) return ((char)vk).ToString();
            if (vk >= 0x60 && vk <= 0x69) return "Numpad" + (vk - 0x60);
            switch (vk)
            {
                case 0x1B: return "Escape";
                case 0x6A: return "Numpad*"; case 0x6B: return "Numpad+"; case 0x6D: return "Numpad-"; case 0x6F: return "Numpad/";
                case 0x20: return "Space"; case 0x2D: return "Insert"; case 0x2E: return "Delete"; case 0x24: return "Home"; case 0x23: return "End";
                case 0x21: return "PageUp"; case 0x22: return "PageDown";
            }
            return "Key" + vk;
        }

        public static string Combo(bool ctrl, bool alt, bool shift, int vk) =>
            (ctrl ? "Ctrl+" : "") + (alt ? "Alt+" : "") + (shift ? "Shift+" : "") + KeyName(vk);

        private static int[] BuildBindableKeys()
        {
            var list = new List<int>(64);
            for (int vk = 0x30; vk <= 0x39; vk++) list.Add(vk);
            for (int vk = 0x41; vk <= 0x5A; vk++) list.Add(vk);
            for (int vk = 0x60; vk <= 0x6F; vk++) list.Add(vk);
            for (int vk = 0x70; vk <= 0x87; vk++) list.Add(vk);
            foreach (int vk in new[] { 0x1B, 0x20, 0x21, 0x22, 0x23, 0x24, 0x2D, 0x2E }) list.Add(vk);
            return list.ToArray();
        }

        /// <summary>Combo strings pressed this frame (newly down). Reuses internal buffer to stay allocation-free.</summary>
        private List<string> NewlyPressed()
        {
            _pressedBuffer.Clear();
            bool ctrl = IsDown(VkCtrl), alt = IsDown(VkAlt), shift = IsDown(VkShift);
            for (int i = 0; i < BindableKeyCodes.Length; i++)
            {
                int vk = BindableKeyCodes[i];
                string key = KeyName(vk);
                if (IsDown(vk)) { if (_down.Add(key)) _pressedBuffer.Add(Combo(ctrl, alt, shift, vk)); }
                else _down.Remove(key);
            }
            return _pressedBuffer;
        }

        public void Listen(string expressionId) { Listening = expressionId; Changed?.Invoke(); }
        public void StopListening() { Listening = null; Changed?.Invoke(); }

        public static string BindingFor(AvatarProfileData profile, string expressionId)
        {
            if (profile?.hotkeys == null) return null;
            foreach (HotkeyBindingDto h in profile.hotkeys)
                if (h.actionType == "Expression" && h.targetName == expressionId) return h.keyBinding;
            return null;
        }

        public static void SetBinding(AvatarProfileData profile, string expressionId, string combo)
        {
            if (profile == null) return;
            profile.hotkeys ??= new List<HotkeyBindingDto>();
            profile.hotkeys.RemoveAll(h => h.actionType == "Expression" && (h.targetName == expressionId || (combo != null && h.keyBinding == combo)));
            if (!string.IsNullOrEmpty(combo))
                profile.hotkeys.Add(new HotkeyBindingDto { actionType = "Expression", targetName = expressionId, keyBinding = combo, value = 1f });
        }

        public bool IsActive(string expressionId) => _active.TryGetValue(expressionId, out bool a) && a;

        public void SyncActive(string expressionId, bool active)
        {
            if (string.IsNullOrEmpty(expressionId)) return;
            _active[expressionId] = active;
            Changed?.Invoke();
        }

        // ---- App-wide actions (not per avatar) ----
        public const string Recenter = "@recenter", ClearExpressions = "@clear", RecordMotion = "@record", ToggleOverlayClickThrough = "@overlay-clickthrough";
        public static readonly string[] ActionIds = { Recenter, ClearExpressions, RecordMotion, ToggleOverlayClickThrough };
        public static string ActionLabel(string id) => id == Recenter ? "Re-center head"
            : id == ClearExpressions ? "Clear expressions"
            : id == RecordMotion ? "Start / stop recording"
            : "Toggle overlay click-through";

        /// <summary>Action id → combo (empty = none). Defaults: Ctrl+Shift+R, Ctrl+Shift+E, Ctrl+Shift+F9, Alt+O.</summary>
        public Dictionary<string, string> Global { get; } = new Dictionary<string, string>
        {
            { Recenter, "Ctrl+Shift+R" },
            { ClearExpressions, "Ctrl+Shift+E" },
            { RecordMotion, "Ctrl+Shift+F9" },
            { ToggleOverlayClickThrough, "Alt+O" },
        };

        /// <summary>Raised with an action id when its hotkey is pressed, and after a global binding changes (id null).</summary>
        public event Action<string> GlobalAction;

        /// <summary>Turns off every expression switched on by a hotkey.</summary>
        public void ClearAll(Action<string, bool> setExpression)
        {
            foreach (string id in new List<string>(_active.Keys))
            {
                if (_active[id]) setExpression(id, false);
            }
            _active.Clear();
            Changed?.Invoke();
        }

        /// <summary>Applies pressed combos: assigns while listening, otherwise runs app actions and toggles bound expressions.</summary>
        public void Handle(IList<string> pressed, AvatarProfileData profile, Action<string, bool> setExpression)
        {
            foreach (string combo in pressed)
            {
                if (Listening != null)
                {
                    if (combo.EndsWith("Escape", StringComparison.Ordinal)) { StopListening(); continue; }
                    if (Listening.StartsWith("@", StringComparison.Ordinal))
                    {
                        foreach (string k in new List<string>(Global.Keys)) if (Global[k] == combo) Global[k] = string.Empty;
                        Global[Listening] = combo;
                        Listening = null;
                        GlobalAction?.Invoke(null);
                        Changed?.Invoke();
                        continue;
                    }
                    foreach (string k in new List<string>(Global.Keys)) if (Global[k] == combo) Global[k] = string.Empty;
                    SetBinding(profile, Listening, combo);
                    Listening = null;
                    Changed?.Invoke();
                    continue;
                }
                bool ranAction = false;
                foreach (var kv in Global)
                {
                    if (string.IsNullOrEmpty(kv.Value) || kv.Value != combo) continue;
                    ranAction = true;
                    if (kv.Key == ClearExpressions) ClearAll(setExpression);
                    GlobalAction?.Invoke(kv.Key);
                }
                if (ranAction || profile?.hotkeys == null || combo.EndsWith("Escape", StringComparison.Ordinal)) continue;
                foreach (HotkeyBindingDto h in profile.hotkeys)
                {
                    if (h.actionType != "Expression" || h.keyBinding != combo) continue;
                    bool on = !IsActive(h.targetName);
                    _active[h.targetName] = on;
                    setExpression(h.targetName, on);
                    Changed?.Invoke();
                }
            }
        }

        public void Tick(StudioSession session)
        {
            if (session == null) return;
            List<string> pressed = NewlyPressed();
            if (pressed.Count == 0) return;
            if (!session.HasAvatar)
            {
                Handle(pressed, null, (id, on) => { });
                return;
            }
            AvatarProfileData profile = session.Host.Profile;
            bool hadListen = Listening != null;
            Handle(pressed, profile, (id, on) => session.Host.SetExpression(id, 1f, on));
            if (hadListen && Listening == null && !session.HasAvatar) return;
            if (hadListen && Listening == null) session.Host.SaveProfile();
        }

        public void ResetState() => _active.Clear();
    }
}
