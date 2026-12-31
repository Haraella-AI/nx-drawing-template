using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using Microsoft.Win32;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace DC2612HotkeyGuard
{
    internal static class Program
    {
        private const string MutexName = @"Local\DC2612HotkeyGuard.SingleInstance";

        private const int WH_KEYBOARD_LL = 13;
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_KEYUP = 0x0101;
        private const int WM_SYSKEYDOWN = 0x0104;
        private const int WM_SYSKEYUP = 0x0105;
        private const int WM_IME_CONTROL = 0x0283;
        private const int IMC_GETCONVERSIONMODE = 0x0001;
        private const int IMC_SETCONVERSIONMODE = 0x0002;
        private const int IMC_GETOPENSTATUS = 0x0005;
        private const int IMC_SETOPENSTATUS = 0x0006;
        private const int IME_CMODE_NATIVE = 0x0001;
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
        private static string targetPath;
        private static string targetSource = "unresolved";
        private static bool targetFromOverride = false;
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
                    Log("start version=1.4.0 pid=" + Process.GetCurrentProcess().Id +
                        " target=\"" + (targetPath ?? "(unresolved)") + "\" target_exists=" +
                        (!string.IsNullOrEmpty(targetPath) && File.Exists(targetPath)) +
                        " source=\"" + targetSource + "\"");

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
            logPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "DC2612HotkeyGuard",
                "guard.log");
            Directory.CreateDirectory(Path.GetDirectoryName(logPath));

            string overridePath = Environment.GetEnvironmentVariable("DC2612_HOTKEY_GUARD_TARGET");
            targetFromOverride = !string.IsNullOrWhiteSpace(overridePath);

            string source;
            targetPath = ResolveTargetPath(out source);
            targetSource = source ?? "unresolved";
        }

        private static string ResolveTargetPath(out string source)
        {
            source = null;

            string overridePath = Environment.GetEnvironmentVariable("DC2612_HOTKEY_GUARD_TARGET");
            if (!string.IsNullOrWhiteSpace(overridePath))
            {
                source = "env DC2612_HOTKEY_GUARD_TARGET";
                return NormalizeTargetPath(overridePath);
            }

            string running = FindRunningUgrafPath();
            if (running != null)
            {
                source = "running ugraf.exe process";
                return running;
            }

            string envRoot = Environment.GetEnvironmentVariable("UGII_BASE_DIR");
            string candidate = GetUgrafFromRoot(envRoot);
            if (candidate != null)
            {
                source = "env UGII_BASE_DIR";
                return candidate;
            }

            string registrySource;
            candidate = FindRegistryUgrafPath(out registrySource);
            if (candidate != null)
            {
                source = registrySource;
                return candidate;
            }

            string scanSource;
            candidate = FindProgramFilesUgrafPath(out scanSource);
            if (candidate != null)
            {
                source = scanSource;
                return candidate;
            }

            source = "unresolved (will adopt foreground ugraf.exe)";
            return null;
        }

        private static string NormalizeTargetPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return null;
            }
            try
            {
                return Path.GetFullPath(path.Trim().Trim('"'));
            }
            catch
            {
                return path.Trim().Trim('"');
            }
        }

        private static string GetUgrafFromRoot(string root)
        {
            if (string.IsNullOrWhiteSpace(root))
            {
                return null;
            }
            try
            {
                string normalized = NormalizeTargetPath(root);
                if (string.IsNullOrEmpty(normalized))
                {
                    return null;
                }
                string candidate = Path.Combine(Path.Combine(normalized, "NXBIN"), "ugraf.exe");
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
            catch
            {
            }
            return null;
        }

        private static string FindRunningUgrafPath()
        {
            Process[] processes;
            try
            {
                processes = Process.GetProcessesByName("ugraf");
            }
            catch
            {
                return null;
            }

            string fallback = null;
            try
            {
                foreach (Process process in processes)
                {
                    string candidate = null;
                    try
                    {
                        candidate = GetProcessImagePath((uint)process.Id);
                    }
                    catch
                    {
                    }
                    if (string.IsNullOrEmpty(candidate) || !File.Exists(candidate))
                    {
                        continue;
                    }
                    if (!string.Equals(Path.GetFileName(candidate), "ugraf.exe", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    if (candidate.IndexOf("Designcenter2612", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return candidate;
                    }
                    if (fallback == null)
                    {
                        fallback = candidate;
                    }
                }
            }
            finally
            {
                foreach (Process process in processes)
                {
                    try
                    {
                        process.Dispose();
                    }
                    catch
                    {
                    }
                }
            }
            return fallback;
        }

        private static string FindRegistryUgrafPath(out string source)
        {
            source = null;
            RegistryKey[] hives = new RegistryKey[] { Registry.LocalMachine, Registry.CurrentUser };
            string[] hiveNames = new string[] { "HKLM", "HKCU" };
            string[] keyPaths = new string[]
            {
                @"SOFTWARE\Siemens\Designcenter 2612",
                @"SOFTWARE\WOW6432Node\Siemens\Designcenter 2612"
            };
            string[] valueNames = new string[] { "UGII_BASE_DIR", "INSTALLDIR", "" };

            for (int hiveIndex = 0; hiveIndex < hives.Length; hiveIndex++)
            {
                for (int keyIndex = 0; keyIndex < keyPaths.Length; keyIndex++)
                {
                    RegistryKey key = null;
                    try
                    {
                        key = hives[hiveIndex].OpenSubKey(keyPaths[keyIndex]);
                        if (key == null)
                        {
                            continue;
                        }

                        for (int valueIndex = 0; valueIndex < valueNames.Length; valueIndex++)
                        {
                            string valueName = valueNames[valueIndex];
                            object rawValue = key.GetValue(valueName);
                            string root = rawValue as string;
                            string candidate = GetUgrafFromRoot(root);
                            if (candidate != null)
                            {
                                string label = valueName.Length == 0 ? "(default)" : valueName;
                                source = "registry " + hiveNames[hiveIndex] + "\\" +
                                    keyPaths[keyIndex] + " [" + label + "]";
                                return candidate;
                            }
                        }
                    }
                    catch
                    {
                    }
                    finally
                    {
                        if (key != null)
                        {
                            try
                            {
                                key.Dispose();
                            }
                            catch
                            {
                            }
                        }
                    }
                }
            }
            return null;
        }

        private static string FindProgramFilesUgrafPath(out string source)
        {
            source = null;
            string[] roots = new string[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
            };

            foreach (string root in roots)
            {
                if (string.IsNullOrWhiteSpace(root))
                {
                    continue;
                }

                string siemensDir;
                try
                {
                    siemensDir = Path.Combine(root, "Siemens");
                    if (!Directory.Exists(siemensDir))
                    {
                        continue;
                    }
                }
                catch
                {
                    continue;
                }

                string preferredDir = null;
                try
                {
                    preferredDir = Path.Combine(siemensDir, "Designcenter2612");
                }
                catch
                {
                }
                string candidate = GetUgrafFromRoot(preferredDir);
                if (candidate != null)
                {
                    source = "scan " + preferredDir;
                    return candidate;
                }

                string[] dirs = null;
                try
                {
                    dirs = Directory.GetDirectories(siemensDir, "Designcenter*");
                }
                catch
                {
                }
                if (dirs == null)
                {
                    continue;
                }
                Array.Sort(dirs, StringComparer.OrdinalIgnoreCase);
                foreach (string dir in dirs)
                {
                    candidate = GetUgrafFromRoot(dir);
                    if (candidate != null)
                    {
                        source = "scan " + dir;
                        return candidate;
                    }
                }
            }
            return null;
        }

        private static string GetProcessImagePath(uint pid)
        {
            if (pid == 0)
            {
                return null;
            }
            IntPtr process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (process == IntPtr.Zero)
            {
                return null;
            }
            try
            {
                StringBuilder path = new StringBuilder(1024);
                int size = path.Capacity;
                if (!QueryFullProcessImageName(process, 0, path, ref size))
                {
                    return null;
                }
                string result = path.ToString();
                if (result.StartsWith(@"\\?\", StringComparison.Ordinal))
                {
                    result = result.Substring(4);
                }
                return NormalizeTargetPath(result);
            }
            finally
            {
                CloseHandle(process);
            }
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
                int originalMode;
                if (!TryGetImeConversionMode(imeWnd, out originalMode))
                {
                    Log("ime-probe ERROR get conversion failed, hwnd=" + hwnd + " imeWnd=" + imeWnd +
                        " win32=" + Marshal.GetLastWin32Error());
                    return 4;
                }

                int originalOpen = 1;
                TryGetImeOpenStatus(imeWnd, out originalOpen);
                int originalNative = IsNative(originalMode);
                Log("ime-probe start hwnd=" + hwnd + " imeWnd=" + imeWnd +
                    " conversion=0x" + originalMode.ToString("X") + " native=" + originalNative +
                    " open=" + originalOpen);

                int firstBefore;
                int firstAfter;
                string firstError;
                bool firstOk = TryToggleImeMode(hwnd, out firstBefore, out firstAfter, out firstError);
                int firstStable;
                int firstLate;
                Thread.Sleep(350);
                bool firstStableRead = TryGetImeConversionMode(imeWnd, out firstStable);
                Thread.Sleep(900);
                bool firstLateRead = TryGetImeConversionMode(imeWnd, out firstLate);
                int expectedFirstNative = originalNative == 1 ? 0 : 1;
                bool firstPersisted = firstOk && firstStableRead && firstLateRead &&
                                      IsNative(firstStable) == expectedFirstNative &&
                                      IsNative(firstLate) == expectedFirstNative;
                Log("ime-probe toggle " + (originalNative == 1 ? "en" : "zh") +
                    " ok=" + firstOk + " stableRead=" + firstStableRead + " lateRead=" + firstLateRead +
                    " stable=0x" + firstStable.ToString("X") + " late=0x" + firstLate.ToString("X") +
                    " native=" + IsNative(firstLate) + " expected=" + expectedFirstNative +
                    (firstError == null ? "" : " error=" + firstError));

                int secondBefore;
                int secondAfter;
                string secondError;
                bool secondOk = TryToggleImeMode(hwnd, out secondBefore, out secondAfter, out secondError);
                int secondStable;
                int secondLate;
                Thread.Sleep(350);
                bool secondStableRead = TryGetImeConversionMode(imeWnd, out secondStable);
                Thread.Sleep(900);
                bool secondLateRead = TryGetImeConversionMode(imeWnd, out secondLate);
                bool secondPersisted = secondOk && secondStableRead && secondLateRead &&
                                       IsNative(secondStable) == originalNative &&
                                       IsNative(secondLate) == originalNative;
                Log("ime-probe toggle " + (originalNative == 1 ? "zh" : "en") +
                    " ok=" + secondOk + " stableRead=" + secondStableRead + " lateRead=" + secondLateRead +
                    " stable=0x" + secondStable.ToString("X") + " late=0x" + secondLate.ToString("X") +
                    " native=" + IsNative(secondLate) + " expected=" + originalNative +
                    (secondError == null ? "" : " error=" + secondError));

                bool restoreModeOk = TrySetImeConversionMode(imeWnd, originalMode);
                bool restoreOpenOk = TrySetImeOpenStatus(imeWnd, originalOpen);
                Thread.Sleep(200);
                int restoredMode;
                bool restoreReadOk = TryGetImeConversionMode(imeWnd, out restoredMode);
                bool restoreOk = restoreModeOk && restoreOpenOk && restoreReadOk &&
                                 IsNative(restoredMode) == originalNative;
                Log("ime-probe restore modeOk=" + restoreModeOk + " openOk=" + restoreOpenOk +
                    " readOk=" + restoreReadOk + " conversion=0x" + restoredMode.ToString("X") +
                    " native=" + IsNative(restoredMode) + " expected=" + originalNative);

                bool passed = firstPersisted && secondPersisted && restoreOk;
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

            string foregroundPath = GetProcessImagePath(pid);
            if (string.IsNullOrEmpty(foregroundPath))
            {
                return false;
            }

            if (!targetFromOverride &&
                (string.IsNullOrEmpty(targetPath) || !File.Exists(targetPath)))
            {
                if (!string.Equals(Path.GetFileName(foregroundPath), "ugraf.exe", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
                if (!string.Equals(targetPath, foregroundPath, StringComparison.OrdinalIgnoreCase))
                {
                    targetPath = foregroundPath;
                    targetSource = "foreground ugraf.exe process (dynamic)";
                    Log("target auto-detected from foreground process: \"" + targetPath + "\"");
                }
                return true;
            }

            if (string.IsNullOrEmpty(targetPath))
            {
                return false;
            }
            return string.Equals(foregroundPath, targetPath, StringComparison.OrdinalIgnoreCase);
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
                int beforeMode;
                int afterMode;
                string error;
                if (!TryToggleImeMode(hwnd, out beforeMode, out afterMode, out error))
                {
                    Log("IME toggle ERROR " + error + " hwnd=" + hwnd + " imeWnd=" + imeWnd);
                    return;
                }

                Log("IME conversion toggled 0x" + beforeMode.ToString("X") + "->0x" +
                    afterMode.ToString("X") + " native=" + IsNative(beforeMode) + "->" +
                    IsNative(afterMode) + " hwnd=" + hwnd + " imeWnd=" + imeWnd);
            }
            catch (Exception ex)
            {
                Log("IME toggle EXCEPTION " + ex);
            }
        }

        private static bool TryToggleImeMode(IntPtr hwnd, out int beforeMode, out int afterMode, out string error)
        {
            beforeMode = 0;
            afterMode = 0;
            error = null;

            IntPtr imeWnd = ImmGetDefaultIMEWnd(hwnd);
            if (imeWnd == IntPtr.Zero)
            {
                error = "default IME window unavailable";
                return false;
            }
            if (!TryGetImeConversionMode(imeWnd, out beforeMode))
            {
                error = "get conversion failed imeWnd=" + imeWnd +
                    " win32=" + Marshal.GetLastWin32Error();
                return false;
            }

            bool toChinese = IsNative(beforeMode) == 0;
            if (toChinese)
            {
                // Microsoft Pinyin needs open=1 together with NATIVE to return to Chinese.
                if (!TrySetImeOpenStatus(imeWnd, 1))
                {
                    error = "set open=1 failed imeWnd=" + imeWnd +
                        " win32=" + Marshal.GetLastWin32Error();
                    return false;
                }

                int chineseMode = beforeMode | IME_CMODE_NATIVE;
                if (!TrySetImeConversionMode(imeWnd, chineseMode))
                {
                    error = "set conversion zh failed imeWnd=" + imeWnd +
                        " target=0x" + chineseMode.ToString("X") +
                        " win32=" + Marshal.GetLastWin32Error();
                    return false;
                }
            }
            else
            {
                // Clearing NATIVE alone is volatile on Microsoft Pinyin. Clear it
                // first and then close the IME so English mode sticks.
                int englishMode = beforeMode & ~IME_CMODE_NATIVE;
                if (!TrySetImeConversionMode(imeWnd, englishMode))
                {
                    error = "set conversion en failed imeWnd=" + imeWnd +
                        " target=0x" + englishMode.ToString("X") +
                        " win32=" + Marshal.GetLastWin32Error();
                    return false;
                }
                if (!TrySetImeOpenStatus(imeWnd, 0))
                {
                    error = "set open=0 failed imeWnd=" + imeWnd +
                        " win32=" + Marshal.GetLastWin32Error();
                    return false;
                }
            }

            if (!TryGetImeConversionMode(imeWnd, out afterMode))
            {
                error = "verify conversion failed imeWnd=" + imeWnd +
                    " win32=" + Marshal.GetLastWin32Error();
                return false;
            }

            bool afterChinese = IsNative(afterMode) != 0;
            if (afterChinese != toChinese)
            {
                error = "conversion mismatch before=0x" + beforeMode.ToString("X") +
                    " after=0x" + afterMode.ToString("X") +
                    " expected=" + (toChinese ? "zh" : "en");
                return false;
            }
            return true;
        }

        private static int IsNative(int conversionMode)
        {
            return (conversionMode & IME_CMODE_NATIVE) != 0 ? 1 : 0;
        }

        private static bool TryGetImeConversionMode(IntPtr imeWnd, out int mode)
        {
            mode = 0;
            if (imeWnd == IntPtr.Zero)
            {
                return false;
            }

            IntPtr result;
            IntPtr ok = SendMessageTimeout(
                imeWnd,
                WM_IME_CONTROL,
                new IntPtr(IMC_GETCONVERSIONMODE),
                IntPtr.Zero,
                SMTO_ABORTIFHUNG | SMTO_BLOCK,
                IME_MESSAGE_TIMEOUT_MS,
                out result);
            if (ok == IntPtr.Zero)
            {
                return false;
            }

            mode = result.ToInt32();
            return true;
        }

        private static bool TrySetImeConversionMode(IntPtr imeWnd, int mode)
        {
            if (imeWnd == IntPtr.Zero)
            {
                return false;
            }

            IntPtr result;
            IntPtr ok = SendMessageTimeout(
                imeWnd,
                WM_IME_CONTROL,
                new IntPtr(IMC_SETCONVERSIONMODE),
                new IntPtr(mode),
                SMTO_ABORTIFHUNG | SMTO_BLOCK,
                IME_MESSAGE_TIMEOUT_MS,
                out result);
            return ok != IntPtr.Zero;
        }

        private static bool TryGetImeOpenStatus(IntPtr imeWnd, out int status)
        {
            status = 0;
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

            status = result == IntPtr.Zero ? 0 : 1;
            return true;
        }

        private static bool TrySetImeOpenStatus(IntPtr imeWnd, int open)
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
                new IntPtr(open == 0 ? 0 : 1),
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
