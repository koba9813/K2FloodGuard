using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace K2FloodGuard
{
    /// <summary>
    /// WH_KEYBOARD_LL フック。KeyDown ハンドラが true を返した key-down だけを抑止する。
    /// key-up は常に通し、抑止によってキーが押しっぱなしになることを防ぐ。
    /// </summary>
    public sealed class KeyboardHook : IDisposable
    {
        public const uint LLKHF_LOWER_IL_INJECTED = 0x02;
        public const uint LLKHF_INJECTED = 0x10;

        private const int WH_KEYBOARD_LL = 13;
        private const int HC_ACTION = 0;
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_SYSKEYDOWN = 0x0104;

        private readonly HookProc callback;
        private IntPtr hookHandle = IntPtr.Zero;
        private bool disposed;

        public KeyboardHook()
        {
            callback = HookCallback;
            Enabled = true;
        }

        public bool Enabled { get; set; }

        /// <summary>scanCode と flags を受け取り、抑止する場合は true を返す。</summary>
        public event Func<uint, uint, bool> KeyDown;

        /// <summary>フック内で例外が出た場合に通知する。キー内容は含まない。</summary>
        public event Action<Exception> Error;

        public void Start()
        {
            ThrowIfDisposed();
            if (hookHandle != IntPtr.Zero)
                return;

            string moduleName;
            using (Process process = Process.GetCurrentProcess())
                moduleName = process.MainModule.ModuleName;

            IntPtr moduleHandle = GetModuleHandleW(moduleName);
            if (moduleHandle == IntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastWin32Error());

            hookHandle = SetWindowsHookEx(WH_KEYBOARD_LL, callback, moduleHandle, 0);
            if (hookHandle == IntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        public void Stop()
        {
            if (hookHandle == IntPtr.Zero)
                return;

            IntPtr handle = hookHandle;
            hookHandle = IntPtr.Zero;
            if (!UnhookWindowsHookEx(handle))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        public void Dispose()
        {
            if (disposed)
                return;

            Stop();
            disposed = true;
            GC.SuppressFinalize(this);
        }

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode == HC_ACTION && Enabled)
            {
                try
                {
                    int message = wParam.ToInt32();
                    if (message == WM_KEYDOWN || message == WM_SYSKEYDOWN)
                    {
                        KBDLLHOOKSTRUCT data = (KBDLLHOOKSTRUCT)Marshal.PtrToStructure(
                            lParam, typeof(KBDLLHOOKSTRUCT));
                        Func<uint, uint, bool> handler = KeyDown;
                        if (handler != null && handler(data.scanCode, data.flags))
                            return new IntPtr(1);
                    }
                }
                catch (Exception ex)
                {
                    // ネイティブのコールバックへ例外を戻さない。失敗時は入力を通す。
                    Enabled = false;
                    Action<Exception> handler = Error;
                    if (handler != null)
                    {
                        try { handler(ex); }
                        catch { }
                    }
                }
            }

            return CallNextHookEx(hookHandle, nCode, wParam, lParam);
        }

        private void ThrowIfDisposed()
        {
            if (disposed)
                throw new ObjectDisposedException("KeyboardHook");
        }

        private delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct KBDLLHOOKSTRUCT
        {
            public uint vkCode;
            public uint scanCode;
            public uint flags;
            public uint time;
            public UIntPtr dwExtraInfo;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        private static extern IntPtr GetModuleHandleW(string moduleName);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(
            int idHook, HookProc callback, IntPtr moduleHandle, uint threadId);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnhookWindowsHookEx(IntPtr hookHandle);

        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(
            IntPtr hookHandle, int nCode, IntPtr wParam, IntPtr lParam);
    }
}
