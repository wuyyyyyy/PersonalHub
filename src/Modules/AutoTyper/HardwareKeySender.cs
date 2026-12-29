using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace PersonalHub.Modules.AutoTyper {
    /// <summary>
    /// 基于 Win32 SendInput 的硬件扫描码模拟键入引擎：
    /// - 优先使用硬件扫描码（KEYEVENTF_SCANCODE）以兼容 Linux 虚拟机、远程桌面、SSH 与各类禁贴输入框；
    /// - 自动等待物理修饰键松开、自动补偿 CapsLock 大小写状态、对本地窗口尝试临时关闭中文 IME 防止吃字；
    /// - 非 ASCII 字符（如中文/全角符号）自动回退 KEYEVENTF_UNICODE。
    /// </summary>
    internal static class HardwareKeySender {
        private const uint INPUT_KEYBOARD = 1;
        private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
        private const uint KEYEVENTF_KEYUP = 0x0002;
        private const uint KEYEVENTF_UNICODE = 0x0004;
        private const uint KEYEVENTF_SCANCODE = 0x0008;
        private const uint MAPVK_VK_TO_VSC = 0;

        private const int VK_TAB = 0x09;
        private const int VK_RETURN = 0x0D;
        private const int VK_SHIFT = 0x10;
        private const int VK_CONTROL = 0x11;
        private const int VK_MENU = 0x12;
        private const int VK_CAPITAL = 0x14;
        private const int VK_LWIN = 0x5B;
        private const int VK_RWIN = 0x5C;
        private const int VK_LSHIFT = 0xA0;
        private const int VK_RSHIFT = 0xA1;
        private const int VK_LCONTROL = 0xA2;
        private const int VK_RCONTROL = 0xA3;
        private const int VK_LMENU = 0xA4;
        private const int VK_RMENU = 0xA5;

        private const ushort SCAN_LSHIFT = 0x2A;
        private const ushort SCAN_LCONTROL = 0x1D;
        private const ushort SCAN_LMENU = 0x38;

        private const uint WM_IME_CONTROL = 0x0283;
        private const int IMC_GETOPENSTATUS = 0x0005;
        private const int IMC_SETOPENSTATUS = 0x0006;

        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public UIntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public UIntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct HARDWAREINPUT {
            public uint uMsg;
            public ushort wParamL;
            public ushort wParamH;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct InputUnion {
            [FieldOffset(0)] public MOUSEINPUT mi;
            [FieldOffset(0)] public KEYBDINPUT ki;
            [FieldOffset(0)] public HARDWAREINPUT hi;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT {
            public uint type;
            public InputUnion U;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct GUITHREADINFO {
            public int cbSize;
            public uint flags;
            public IntPtr hwndActive;
            public IntPtr hwndFocus;
            public IntPtr hwndCapture;
            public IntPtr hwndMenuOwner;
            public IntPtr hwndMoveSize;
            public IntPtr hwndCaret;
            public RECT rcCaret;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll")]
        private static extern short GetKeyState(int vKey);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        private static extern IntPtr GetKeyboardLayout(uint idThread);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern short VkKeyScanEx(char ch, IntPtr dwhkl);

        [DllImport("user32.dll")]
        private static extern uint MapVirtualKeyEx(uint uCode, uint uMapType, IntPtr dwhkl);

        [DllImport("user32.dll")]
        private static extern bool GetGUIThreadInfo(uint idThread, ref GUITHREADINFO lpgui);

        [DllImport("imm32.dll")]
        private static extern IntPtr ImmGetDefaultIMEWnd(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessageTimeout(
            IntPtr hWnd,
            uint msg,
            IntPtr wParam,
            IntPtr lParam,
            uint fuFlags,
            uint uTimeout,
            out IntPtr lpdwResult
        );

        internal static int GetInputStructSize() {
            return Marshal.SizeOf(typeof(INPUT));
        }

        /// <summary>
        /// 计算单个可打印 ASCII 字符所需的虚拟键、硬件扫描码与修饰键（自动补偿 CapsLock）。
        /// </summary>
        internal static bool TryResolveAsciiStroke(
            char ch,
            IntPtr keyboardLayout,
            bool capsLockOn,
            out ushort scanCode,
            out bool needShift,
            out bool needCtrl,
            out bool needAlt
        ) {
            scanCode = 0;
            needShift = false;
            needCtrl = false;
            needAlt = false;

            if (ch < 0x20 || ch > 0x7E) return false;

            short vkScan = VkKeyScanEx(ch, keyboardLayout);
            if (vkScan == -1) return false;

            byte vk = (byte)(vkScan & 0xFF);
            byte state = (byte)((vkScan >> 8) & 0xFF);

            needShift = (state & 1) != 0;
            needCtrl = (state & 2) != 0;
            needAlt = (state & 4) != 0;

            // 字母键受 CapsLock 影响：开启大写锁定时反转 Shift，保证输出大小写与原文 100% 一致
            if (capsLockOn && vk >= 'A' && vk <= 'Z') {
                needShift = !needShift;
            }

            uint mapped = MapVirtualKeyEx(vk, MAPVK_VK_TO_VSC, keyboardLayout);
            if (mapped == 0 || mapped > 0xFF) return false;

            scanCode = (ushort)mapped;
            return true;
        }

        public static bool WaitForModifiersReleased(int timeoutMs, Func<bool> shouldCancel) {
            int[] mods = new[] {
                VK_CONTROL, VK_LCONTROL, VK_RCONTROL,
                VK_MENU, VK_LMENU, VK_RMENU,
                VK_SHIFT, VK_LSHIFT, VK_RSHIFT,
                VK_LWIN, VK_RWIN
            };

            DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < deadline) {
                if (shouldCancel != null && shouldCancel()) return false;

                bool anyDown = false;
                for (int i = 0; i < mods.Length; i++) {
                    if ((GetAsyncKeyState(mods[i]) & 0x8000) != 0) {
                        anyDown = true;
                        break;
                    }
                }
                if (!anyDown) {
                    SleepInterruptible(40, shouldCancel);
                    return shouldCancel == null || !shouldCancel();
                }
                Thread.Sleep(15);
            }
            return shouldCancel == null || !shouldCancel();
        }

        public static bool TypeText(string rawText, int charDelayMs, Func<bool> shouldCancel) {
            if (string.IsNullOrEmpty(rawText)) return true;

            string normalized = rawText.Replace("\r\n", "\n").Replace('\r', '\n');
            IntPtr fgHwnd = GetForegroundWindow();
            uint unusedPid;
            uint fgThread = fgHwnd != IntPtr.Zero ? GetWindowThreadProcessId(fgHwnd, out unusedPid) : 0;
            IntPtr layout = GetKeyboardLayout(fgThread);
            if (layout == IntPtr.Zero) {
                layout = GetKeyboardLayout(0);
            }

            // 若目标为本地 Windows 窗口且中文 IME 打开，临时关闭 IME 防止密码字母被输入法吞进候选框
            IntPtr imeWnd;
            bool imeWasOpen;
            bool imeModified = TryTemporarilyDisableIme(fgHwnd, fgThread, out imeWnd, out imeWasOpen);

            try {
                for (int i = 0; i < normalized.Length; i++) {
                    if (shouldCancel != null && shouldCancel()) {
                        return false;
                    }

                    char ch = normalized[i];
                    if (ch == '\n') {
                        SendVirtualKeyAsScanCode(VK_RETURN, layout);
                    } else if (ch == '\t') {
                        SendVirtualKeyAsScanCode(VK_TAB, layout);
                    } else if (ch >= 0x20 && ch <= 0x7E) {
                        bool capsLockOn = (GetKeyState(VK_CAPITAL) & 0x0001) != 0;
                        ushort scan;
                        bool needShift, needCtrl, needAlt;
                        if (TryResolveAsciiStroke(ch, layout, capsLockOn, out scan, out needShift, out needCtrl, out needAlt)) {
                            SendScanCodeWithModifiers(scan, needShift, needCtrl, needAlt);
                        } else {
                            SendUnicodeChar(ch);
                        }
                    } else if (char.IsHighSurrogate(ch) && i + 1 < normalized.Length && char.IsLowSurrogate(normalized[i + 1])) {
                        SendUnicodeSurrogatePair(ch, normalized[i + 1]);
                        i++;
                    } else {
                        SendUnicodeChar(ch);
                    }

                    if (charDelayMs > 0 && i + 1 < normalized.Length) {
                        if (!SleepInterruptible(charDelayMs, shouldCancel)) {
                            return false;
                        }
                    }
                }
                return true;
            } finally {
                if (imeModified && imeWnd != IntPtr.Zero && imeWasOpen) {
                    TryRestoreImeOpenStatus(imeWnd, true);
                }
            }
        }

        private static bool SleepInterruptible(int totalMs, Func<bool> shouldCancel) {
            if (totalMs <= 0) return shouldCancel == null || !shouldCancel();
            int remaining = totalMs;
            while (remaining > 0) {
                if (shouldCancel != null && shouldCancel()) return false;
                int step = remaining > 10 ? 10 : remaining;
                Thread.Sleep(step);
                remaining -= step;
            }
            return shouldCancel == null || !shouldCancel();
        }

        private static bool TryTemporarilyDisableIme(IntPtr fgHwnd, uint fgThread, out IntPtr imeWnd, out bool wasOpen) {
            imeWnd = IntPtr.Zero;
            wasOpen = false;
            if (fgHwnd == IntPtr.Zero) return false;

            try {
                IntPtr targetHwnd = fgHwnd;
                if (fgThread != 0) {
                    var gti = new GUITHREADINFO { cbSize = Marshal.SizeOf(typeof(GUITHREADINFO)) };
                    if (GetGUIThreadInfo(fgThread, ref gti) && gti.hwndFocus != IntPtr.Zero) {
                        targetHwnd = gti.hwndFocus;
                    }
                }

                imeWnd = ImmGetDefaultIMEWnd(targetHwnd);
                if (imeWnd == IntPtr.Zero) {
                    imeWnd = ImmGetDefaultIMEWnd(fgHwnd);
                }
                if (imeWnd == IntPtr.Zero) return false;

                IntPtr status;
                IntPtr r1 = SendMessageTimeout(
                    imeWnd,
                    WM_IME_CONTROL,
                    new IntPtr(IMC_GETOPENSTATUS),
                    IntPtr.Zero,
                    0x0002, // SMTO_ABORTIFHUNG
                    120,
                    out status
                );
                if (r1 == IntPtr.Zero || status == IntPtr.Zero) {
                    return false;
                }

                wasOpen = true;
                IntPtr unused;
                SendMessageTimeout(
                    imeWnd,
                    WM_IME_CONTROL,
                    new IntPtr(IMC_SETOPENSTATUS),
                    IntPtr.Zero,
                    0x0002,
                    120,
                    out unused
                );
                return true;
            } catch {
                return false;
            }
        }

        private static void TryRestoreImeOpenStatus(IntPtr imeWnd, bool open) {
            try {
                IntPtr unused;
                SendMessageTimeout(
                    imeWnd,
                    WM_IME_CONTROL,
                    new IntPtr(IMC_SETOPENSTATUS),
                    open ? new IntPtr(1) : IntPtr.Zero,
                    0x0002,
                    120,
                    out unused
                );
            } catch {
            }
        }

        private static void SendVirtualKeyAsScanCode(int vk, IntPtr layout) {
            uint scan = MapVirtualKeyEx((uint)vk, MAPVK_VK_TO_VSC, layout);
            if (scan != 0 && scan <= 0xFF) {
                SendScanCodeWithModifiers((ushort)scan, false, false, false);
                return;
            }

            INPUT[] inputs = new INPUT[2];
            inputs[0] = MakeVkInput((ushort)vk, 0);
            inputs[1] = MakeVkInput((ushort)vk, KEYEVENTF_KEYUP);
            SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(INPUT)));
        }

        private static void SendScanCodeWithModifiers(ushort scan, bool needShift, bool needCtrl, bool needAlt) {
            int cbSize = Marshal.SizeOf(typeof(INPUT));
            bool hasMod = needShift || needCtrl || needAlt;

            if (needCtrl) SendSingleScan(SCAN_LCONTROL, false, cbSize);
            if (needAlt) SendSingleScan(SCAN_LMENU, false, cbSize);
            if (needShift) SendSingleScan(SCAN_LSHIFT, false, cbSize);

            if (hasMod) {
                // 留 2ms 缓冲确保虚拟机/远控按序处理修饰键与主键，避免吞掉 Shift
                Thread.Sleep(2);
            }

            INPUT[] keyTap = new INPUT[2];
            keyTap[0] = MakeScanInput(scan, KEYEVENTF_SCANCODE);
            keyTap[1] = MakeScanInput(scan, KEYEVENTF_SCANCODE | KEYEVENTF_KEYUP);
            SendInput(2, keyTap, cbSize);

            if (hasMod) {
                Thread.Sleep(2);
            }

            if (needShift) SendSingleScan(SCAN_LSHIFT, true, cbSize);
            if (needAlt) SendSingleScan(SCAN_LMENU, true, cbSize);
            if (needCtrl) SendSingleScan(SCAN_LCONTROL, true, cbSize);
        }

        private static void SendSingleScan(ushort scan, bool keyUp, int cbSize) {
            uint flags = KEYEVENTF_SCANCODE | (keyUp ? KEYEVENTF_KEYUP : 0u);
            INPUT[] arr = new[] { MakeScanInput(scan, flags) };
            SendInput(1, arr, cbSize);
        }

        private static void SendUnicodeChar(char ch) {
            INPUT[] inputs = new INPUT[2];
            inputs[0] = MakeUnicodeInput(ch, KEYEVENTF_UNICODE);
            inputs[1] = MakeUnicodeInput(ch, KEYEVENTF_UNICODE | KEYEVENTF_KEYUP);
            SendInput(2, inputs, Marshal.SizeOf(typeof(INPUT)));
        }

        private static void SendUnicodeSurrogatePair(char high, char low) {
            INPUT[] inputs = new INPUT[4];
            inputs[0] = MakeUnicodeInput(high, KEYEVENTF_UNICODE);
            inputs[1] = MakeUnicodeInput(low, KEYEVENTF_UNICODE);
            inputs[2] = MakeUnicodeInput(low, KEYEVENTF_UNICODE | KEYEVENTF_KEYUP);
            inputs[3] = MakeUnicodeInput(high, KEYEVENTF_UNICODE | KEYEVENTF_KEYUP);
            SendInput(4, inputs, Marshal.SizeOf(typeof(INPUT)));
        }

        private static INPUT MakeScanInput(ushort scan, uint flags) {
            var input = new INPUT();
            input.type = INPUT_KEYBOARD;
            input.U.ki.wVk = 0;
            input.U.ki.wScan = scan;
            input.U.ki.dwFlags = flags;
            return input;
        }

        private static INPUT MakeVkInput(ushort vk, uint flags) {
            var input = new INPUT();
            input.type = INPUT_KEYBOARD;
            input.U.ki.wVk = vk;
            input.U.ki.wScan = 0;
            input.U.ki.dwFlags = flags;
            return input;
        }

        private static INPUT MakeUnicodeInput(char ch, uint flags) {
            var input = new INPUT();
            input.type = INPUT_KEYBOARD;
            input.U.ki.wVk = 0;
            input.U.ki.wScan = ch;
            input.U.ki.dwFlags = flags;
            return input;
        }
    }
}
