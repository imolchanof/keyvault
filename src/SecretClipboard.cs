using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace KeyVault
{
    internal sealed class SecretClipboard
    {
        private const uint UnicodeText = 13;
        private const uint Moveable = 2;
        private readonly uint exclude = RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing");
        private uint sequence;
        private bool hasCopy;

        internal bool Copy(IntPtr window, string value)
        {
            if (exclude == 0 || !TryOpen(window))
                return false;
            try
            {
                if (!EmptyClipboard() || !Publish(exclude, new char[] { '\0' }))
                    return false;
                var chars = new char[value.Length + 1];
                value.CopyTo(0, chars, 0, value.Length);
                try
                {
                    if (!Publish(UnicodeText, chars))
                        return false;
                    sequence = GetClipboardSequenceNumber();
                    hasCopy = true;
                    return true;
                }
                finally { Array.Clear(chars, 0, chars.Length); }
            }
            finally { CloseClipboard(); }
        }

        internal bool Clear(IntPtr window)
        {
            if (!hasCopy)
                return true;
            if (!TryOpen(window))
                return false;
            try
            {
                if (GetClipboardSequenceNumber() == sequence && !EmptyClipboard())
                    return false;
                hasCopy = false;
                return true;
            }
            finally { CloseClipboard(); }
        }

        private static bool TryOpen(IntPtr window)
        {
            for (int attempt = 0; attempt < 4; attempt++)
            {
                if (OpenClipboard(window))
                    return true;
                Thread.Sleep(10);
            }
            return false;
        }

        private static bool Publish(uint format, char[] chars)
        {
            IntPtr memory = GlobalAlloc(Moveable, (UIntPtr)(chars.Length * sizeof(char)));
            if (memory == IntPtr.Zero)
                return false;
            try
            {
                IntPtr pointer = GlobalLock(memory);
                if (pointer == IntPtr.Zero)
                    return false;
                Marshal.Copy(chars, 0, pointer, chars.Length);
                GlobalUnlock(memory);
                if (SetClipboardData(format, memory) != IntPtr.Zero)
                {
                    memory = IntPtr.Zero;
                    return true;
                }
                return false;
            }
            finally { if (memory != IntPtr.Zero) GlobalFree(memory); }
        }

        [DllImport("user32.dll")] private static extern bool OpenClipboard(IntPtr owner);
        [DllImport("user32.dll")] private static extern bool CloseClipboard();
        [DllImport("user32.dll")] private static extern bool EmptyClipboard();
        [DllImport("user32.dll")] private static extern IntPtr SetClipboardData(uint format, IntPtr memory);
        [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterClipboardFormat(string format);
        [DllImport("kernel32.dll")] private static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);
        [DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr memory);
        [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(IntPtr memory);
        [DllImport("kernel32.dll")] private static extern IntPtr GlobalFree(IntPtr memory);
    }

    internal sealed class SecretInput : System.Windows.Forms.TextBox
    {
        internal SecretInput() { UseSystemPasswordChar = true; }

        protected override bool ProcessCmdKey(ref System.Windows.Forms.Message message, System.Windows.Forms.Keys keys)
        {
            const System.Windows.Forms.Keys control = System.Windows.Forms.Keys.Control;
            const System.Windows.Forms.Keys shift = System.Windows.Forms.Keys.Shift;
            if (keys == (control | System.Windows.Forms.Keys.C) || keys == (control | System.Windows.Forms.Keys.X) ||
                keys == (control | System.Windows.Forms.Keys.Insert) || keys == (shift | System.Windows.Forms.Keys.Delete))
                return true;
            return base.ProcessCmdKey(ref message, keys);
        }

        protected override void WndProc(ref System.Windows.Forms.Message message)
        {
            const int Cut = 0x300;
            const int Copy = 0x301;
            if (message.Msg != Cut && message.Msg != Copy)
                base.WndProc(ref message);
        }
    }
}
