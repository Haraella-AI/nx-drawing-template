using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace DC2612HotkeyGuard
{
    internal static class Program
    {
        private const string MutexName = @"Local\DC2612HotkeyGuard.SingleInstance";
        private const string DefaultTargetPath = @"C:\Program Files\Siemens\Designcenter2612\NXBIN\ugraf.exe";

        private const int WH_KEYBOARD_LL = 13;
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_KEYUP = 0x0101;
        private const int WM_SYSKEYDOWN = 0x0104;
        private const int WM_SYSKEYUP = 0x0105;
        private const int WM_IME_CONTROL = 0x0283;
        private const int IMC_GETOPENSTATUS = 0x0005;
        private const int IMC_SETOPENSTATUS = 0x0006;
        private const uint SMTO_BLOCK = 0x0001;
        private const uint SMTO_ABORTIFHUNG = 0x0002;
        private const uint IME_MESSAGE_TIMEOUT_MS = 500;

        private const int VK_SPACE = 0x20;
        private const int VK_CONTROL = 0x11;
        private const int VK_LCONTROL = 0xA2;
        private const int VK_RCONTROL = 0xA3;
        private const int VK_SHIFT = 0x10;
        private const int VK_LSHIFT = 0xA0;
        private const int VK_RSHIFT = 0xA1;
        private const int VK_MENU = 0x12;
        private const int VK_LMENU = 0xA4;
        private const int VK_RMENU = 0xA5;
        private const int VK_LWIN = 0x5B;
        private const int VK_RWIN = 0x5C;

        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

        private static readonly object LogLock = new object();
        private static string logPath;
        private static string targetPath = DefaultTargetPath;
        private static HookProc hookProc;
        private static IntPtr hookHandle = IntPtr.Zero;
        private static DateTime lastBlockLogUtc = DateTime.MinValue;
        private static long blockedCount = 0;

        // The Space event sequence (down/repeat/up) belonging to a blocked
        // Ctrl+Space press is swallowed completely so Designcenter never sees a
        // half-completed shortcut.
        private static bool swallowSpaceEvents = false;
        private static DateTime swallowLatchUtc = DateTime.MinValue;

        private delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct KBDLLHOOKSTRUCT
        {
            public uint vkCode;
            public uint scanCode;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSG
        {
            public IntPtr hwnd;
            public uint message;
            public IntPtr wParam;
            public IntPtr lParam;
            public uint time;
            public int ptX;
            public int ptY;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetModuleHandle(string lpModuleName);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool QueryFullProcessImageName(IntPtr hProcess, uint dwFlags, StringBuilder lpExeName, ref int lpdwSize);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("user32.dll")]
        private static extern int GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

        [DllImport("user32.dll")]
        private static extern bool TranslateMessage(ref MSG lpMsg);

        [DllImport("user32.dll")]
        private static extern IntPtr DispatchMessage(ref MSG lpMsg);

        [DllImport("imm32.dll")]
        private static extern IntPtr ImmGetDefaultIMEWnd(IntPtr hWnd);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SendMessageTimeout(
            IntPtr hWnd,
            uint msg,
            IntPtr wParam,
            IntPtr lParam,
            uint flags,
            uint timeout,
            out IntPtr result);

        [STAThread]
        private static int Main(string[] args)
        {
            try
            {
                InitializePaths();
            }
            catch (Exception ex)
            {
                try
                {
                    Log("FATAL initialize " + ex);
                }
                catch
                {
                }
                return 1;
            }

            if (args.Length > 0 && string.Equals(args[0], "--ime-probe", StringComparison.OrdinalIgnoreCase))
            {
                return RunImeProbe(args);
            }

            bool createdNew;
            using (Mutex mutex = new Mutex(true, MutexName, out createdNew))
            {
                if (!createdNew)
                {
                    return 0;
                }

                try
                {
                    Log("start version=1.1.0 pid=" + Process.GetCurrentProcess().Id +
                        " target=\"" + targetPath + "\" target_exists=" + File.Exists(targetPath));

                    hookProc = HookCallback;
                    hookHandle = SetWindowsHookEx(WH_KEYBOARD_LL, hookProc, GetModuleHandle(null), 0);
                    if (hookHandle == IntPtr.Zero)
                    {
                        int error = Marshal.GetLastWin32Error();
                        Log("ERROR SetWindowsHookEx failed win32=" + error);
                        return 2;
                    }

                    Log("hook installed");

                    MSG msg;
                    while (GetMessage(out msg, IntPtr.Zero, 0, 0) > 0)
                    {
                        TranslateMessage(ref msg);
                        DispatchMessage(ref msg);
                    }

                    UnhookWindowsHookEx(hookHandle);
                    hookHandle = IntPtr.Zero;
                    Log("stopped");
                    return 0;
                }
                catch (Exception ex)
                {
                    try
                    {
                        Log("FATAL " + ex);
                    }
                    catch
                    {
                    }
                    return 1;
                }
            }
        }

        private static void InitializePaths()
        {
            string overridePath = Environment.GetEnvironmentVariable("DC2612_HOTKEY_GUARD_TARGET");
            if (!string.IsNullOrWhiteSpace(overridePath))
            {
                targetPath = overridePath.Trim().Trim('"');
            }
            try
            {
                targetPath = Path.GetFullPath(targetPath);
            }
            catch
            {
                // Keep the supplied string; a mismatch simply means no key is blocked.
            }

            logPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "DC2612HotkeyGuard",
                "guard.log");
            Directory.CreateDirectory(Path.GetDirectoryName(logPath));
        }

        private static int RunImeProbe(string[] args)
        {
            try
            {
                if (args.Length < 2)
                {
                    Log("ime-probe ERROR missing window handle");
                    return 2;
                }

                long raw;
                string text = args[1].Trim();
                bool parsed;
                if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                {
                    parsed = long.TryParse(text.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out raw);
                }
                else
                {
                    parsed = long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out raw);
                }
                if (!parsed || raw <= 0)
                {
                    Log("ime-probe ERROR invalid window handle");
                    return 2;
                }

                IntPtr hwnd = new IntPtr(raw);
                if (!IsTargetWindow(hwnd))
                {
                    Log("ime-probe ERROR window is not the configured target, hwnd=" + hwnd);
                    return 3;
                }

                IntPtr imeWnd = ImmGetDefaultIMEWnd(hwnd);
                IntPtr status;
                bool getOk = TryGetImeOpenStatus(imeWnd, out status);
                if (!getOk)
                {
                    Log("ime-probe ERROR get failed, hwnd=" + hwnd + " imeWnd=" + imeWnd +
                        " win32=" + Marshal.GetLastWin32Error());
                    return 4;
                }

                int original = NormalizeImeStatus(status);
                int toggled = original == 0 ? 1 : 0;
                Log("ime-probe start hwnd=" + hwnd + " imeWnd=" + imeWnd + " open=" + original);

                bool setOk = TrySetImeOpenStatus(imeWnd, toggled);
                IntPtr after;
                bool readOk = TryGetImeOpenStatus(imeWnd, out after);
                int afterValue = readOk ? NormalizeImeStatus(after) : -1;
                Log("ime-probe set " + toggled + " setOk=" + setOk + " readOk=" + readOk +
                    " open=" + afterValue + " win32=" + Marshal.GetLastWin32Error());

                bool restoreOk = TrySetImeOpenStatus(imeWnd, original);
                IntPtr restored;
                bool restoreReadOk = TryGetImeOpenStatus(imeWnd, out restored);
                int restoredValue = restoreReadOk ? NormalizeImeStatus(restored) : -1;
                Log("ime-probe restore " + original + " setOk=" + restoreOk + " readOk=" + restoreReadOk +
                    " open=" + restoredValue + " win32=" + Marshal.GetLastWin32Error());

                bool passed = setOk && readOk && afterValue == toggled &&
                              restoreOk && restoreReadOk && restoredValue == original;
                Log("ime-probe " + (passed ? "PASS" : "FAIL"));
                return passed ? 0 : 5;
            }
            catch (Exception ex)
            {
                Log("ime-probe FATAL " + ex);
                return 1;
            }
        }

        private static IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                if (nCode >= 0)
                {
                    int message = wParam.ToInt32();
                    bool keyDown = message == WM_KEYDOWN || message == WM_SYSKEYDOWN;
                    bool keyUp = message == WM_KEYUP || message == WM_SYSKEYUP;
                    if (keyDown || keyUp)
                    {
                        KBDLLHOOKSTRUCT data = (KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(KBDLLHOOKSTRUCT));
                        if ((int)data.vkCode == VK_SPACE)
                        {
                            if (swallowSpaceEvents && (DateTime.UtcNow - swallowLatchUtc).TotalMilliseconds > 2000)
                            {
                                swallowSpaceEvents = false;
                            }

                            if (swallowSpaceEvents)
                            {
                                if (keyUp)
                                {
                                    swallowSpaceEvents = false;
                                }
                                return new IntPtr(1);
                            }

                            if (keyDown &&
                                ShouldBlockCombo((int)data.vkCode, IsCtrlDown(), IsShiftDown(), IsAltDown(), IsWinDown()) &&
                                IsTargetForeground())
                            {
                                swallowSpaceEvents = true;
                                swallowLatchUtc = DateTime.UtcNow;
                                blockedCount++;

                                IntPtr foreground = GetForegroundWindow();
                                QueueImeToggle(foreground);

                                DateTime now = DateTime.UtcNow;
                                if ((now - lastBlockLogUtc).TotalMilliseconds >= 1000)
                                {
                                    lastBlockLogUtc = now;
                                    Log("blocked Ctrl+Space in Designcenter; toggling IME (count=" + blockedCount + ")");
                                }
                                return new IntPtr(1);
                            }
                        }
                    }
                }
            }
            catch
            {
                // Never let an exception cross the native hook boundary.
            }

            return CallNextHookEx(hookHandle, nCode, wParam, lParam);
        }

        internal static bool ShouldBlockCombo(int vkCode, bool ctrlDown, bool shiftDown, bool altDown, bool winDown)
        {
            return vkCode == VK_SPACE && ctrlDown && !shiftDown && !altDown && !winDown;
        }

        private static bool IsKeyDown(int vk)
        {
            return (GetAsyncKeyState(vk) & 0x8000) != 0;
        }

        private static bool IsCtrlDown()
        {
            return IsKeyDown(VK_CONTROL) || IsKeyDown(VK_LCONTROL) || IsKeyDown(VK_RCONTROL);
        }

        private static bool IsShiftDown()
        {
            return IsKeyDown(VK_SHIFT) || IsKeyDown(VK_LSHIFT) || IsKeyDown(VK_RSHIFT);
        }

        private static bool IsAltDown()
        {
            return IsKeyDown(VK_MENU) || IsKeyDown(VK_LMENU) || IsKeyDown(VK_RMENU);
        }

        private static bool IsWinDown()
        {
            return IsKeyDown(VK_LWIN) || IsKeyDown(VK_RWIN);
        }

        private static bool IsTargetForeground()
        {
            return IsTargetWindow(GetForegroundWindow());
        }

        private static bool IsTargetWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero)
            {
                return false;
            }

            uint pid;
            GetWindowThreadProcessId(hwnd, out pid);
            if (pid == 0)
            {
                return false;
            }

            IntPtr process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (process == IntPtr.Zero)
            {
                return false;
            }

            try
            {
                StringBuilder path = new StringBuilder(1024);
                int size = path.Capacity;
                if (!QueryFullProcessImageName(process, 0, path, ref size))
                {
                    return false;
                }

                string foregroundPath = path.ToString();
                if (foregroundPath.StartsWith(@"\\?\", StringComparison.Ordinal))
                {
                    foregroundPath = foregroundPath.Substring(4);
                }

                return string.Equals(foregroundPath, targetPath, StringComparison.OrdinalIgnoreCase);
            }
            finally
            {
                CloseHandle(process);
            }
        }

        private static void QueueImeToggle(IntPtr foregroundWindow)
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                ToggleImeForWindow(foregroundWindow);
            });
        }

        private static void ToggleImeForWindow(IntPtr hwnd)
        {
            try
            {
                IntPtr imeWnd = ImmGetDefaultIMEWnd(hwnd);
                IntPtr status;
                if (!TryGetImeOpenStatus(imeWnd, out status))
                {
                    Log("IME toggle ERROR get failed hwnd=" + hwnd + " imeWnd=" + imeWnd +
                        " win32=" + Marshal.GetLastWin32Error());
                    return;
                }

                int before = NormalizeImeStatus(status);
                int target = before == 0 ? 1 : 0;
                if (!TrySetImeOpenStatus(imeWnd, target))
                {
                    Log("IME toggle ERROR set failed hwnd=" + hwnd + " imeWnd=" + imeWnd +
                        " target=" + target + " win32=" + Marshal.GetLastWin32Error());
                    return;
                }

                IntPtr after;
                if (!TryGetImeOpenStatus(imeWnd, out after))
                {
                    Log("IME toggle ERROR verify failed hwnd=" + hwnd + " imeWnd=" + imeWnd +
                        " win32=" + Marshal.GetLastWin32Error());
                    return;
                }

                int afterValue = NormalizeImeStatus(after);
                if (afterValue == target)
                {
                    Log("IME toggled " + before + "->" + afterValue + " hwnd=" + hwnd + " imeWnd=" + imeWnd);
                }
                else
                {
                    Log("IME toggle MISMATCH before=" + before + " target=" + target +
                        " after=" + afterValue + " hwnd=" + hwnd + " imeWnd=" + imeWnd);
                }
            }
            catch (Exception ex)
            {
                Log("IME toggle EXCEPTION " + ex);
            }
        }

        private static int NormalizeImeStatus(IntPtr value)
        {
            return value == IntPtr.Zero ? 0 : 1;
        }

        private static bool TryGetImeOpenStatus(IntPtr imeWnd, out IntPtr status)
        {
            status = IntPtr.Zero;
            if (imeWnd == IntPtr.Zero)
            {
                return false;
            }

            IntPtr result;
            IntPtr ok = SendMessageTimeout(
                imeWnd,
                WM_IME_CONTROL,
                new IntPtr(IMC_GETOPENSTATUS),
                IntPtr.Zero,
                SMTO_ABORTIFHUNG | SMTO_BLOCK,
                IME_MESSAGE_TIMEOUT_MS,
                out result);
            if (ok == IntPtr.Zero)
            {
                return false;
            }

            status = result;
            return true;
        }

        private static bool TrySetImeOpenStatus(IntPtr imeWnd, int value)
        {
            if (imeWnd == IntPtr.Zero)
            {
                return false;
            }

            IntPtr result;
            IntPtr ok = SendMessageTimeout(
                imeWnd,
                WM_IME_CONTROL,
                new IntPtr(IMC_SETOPENSTATUS),
                new IntPtr(value == 0 ? 0 : 1),
                SMTO_ABORTIFHUNG | SMTO_BLOCK,
                IME_MESSAGE_TIMEOUT_MS,
                out result);
            return ok != IntPtr.Zero;
        }

        private static void Log(string message)
        {
            if (logPath == null)
            {
                return;
            }

            lock (LogLock)
            {
                try
                {
                    FileInfo info = new FileInfo(logPath);
                    if (info.Exists && info.Length > 1024 * 1024)
                    {
                        string old = logPath + ".old";
                        if (File.Exists(old))
                        {
                            File.Delete(old);
                        }
                        File.Move(logPath, old);
                    }

                    File.AppendAllText(
                        logPath,
                        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " + message + Environment.NewLine,
                        new UTF8Encoding(false));
                }
                catch
                {
                }
            }
        }
    }
}
