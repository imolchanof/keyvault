using System;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace KeyVault
{
    internal static class WindowsCrypto
    {
        internal const int TagLength = 16;
        internal const int NonceLength = 12;

        internal static byte[] RandomBytes(int length)
        {
            var bytes = new byte[length];
            using (var rng = RandomNumberGenerator.Create())
                rng.GetBytes(bytes);
            return bytes;
        }

        internal static byte[] DeriveKey(string password, byte[] salt)
        {
            const int Hmac = 0x8;
            AlgorithmHandle algorithm;
            Check(BCryptOpenAlgorithmProvider(out algorithm, "SHA256", null, Hmac));
            using (algorithm)
            {
                var bytes = Encoding.UTF8.GetBytes(password);
                var key = new byte[32];
                try
                {
                    int status = BCryptDeriveKeyPBKDF2(algorithm, bytes, bytes.Length, salt, salt.Length, 600000, key, key.Length, 0);
                    if (status != 0)
                    {
                        Array.Clear(key, 0, key.Length);
                        Check(status);
                    }
                    return key;
                }
                finally { Array.Clear(bytes, 0, bytes.Length); }
            }
        }

        internal static byte[] Transform(bool encrypt, byte[] key, byte[] nonce, byte[] header, byte[] input, byte[] tag)
        {
            AlgorithmHandle algorithm;
            Check(BCryptOpenAlgorithmProvider(out algorithm, "AES", null, 0));
            using (algorithm)
            {
                var mode = Encoding.Unicode.GetBytes("ChainingModeGCM\0");
                Check(BCryptSetProperty(algorithm, "ChainingMode", mode, mode.Length, 0));
                KeyHandle nativeKey;
                Check(BCryptGenerateSymmetricKey(algorithm, out nativeKey, IntPtr.Zero, 0, key, key.Length, 0));
                using (nativeKey)
                using (var pinnedNonce = new PinnedBytes(nonce))
                using (var pinnedHeader = new PinnedBytes(header))
                using (var pinnedTag = new PinnedBytes(tag))
                {
                    var auth = new AuthInfo
                    {
                        Size = Marshal.SizeOf(typeof(AuthInfo)),
                        Version = 1,
                        Nonce = pinnedNonce.Address,
                        NonceLength = nonce.Length,
                        AuthData = pinnedHeader.Address,
                        AuthDataLength = header.Length,
                        Tag = pinnedTag.Address,
                        TagLength = tag.Length
                    };
                    var output = new byte[input.Length];
                    int written;
                    int status = encrypt
                        ? BCryptEncrypt(nativeKey, input, input.Length, ref auth, IntPtr.Zero, 0, output, output.Length, out written, 0)
                        : BCryptDecrypt(nativeKey, input, input.Length, ref auth, IntPtr.Zero, 0, output, output.Length, out written, 0);
                    if (status != 0 || written != output.Length)
                    {
                        Array.Clear(output, 0, output.Length);
                        Check(status);
                        throw new CryptographicException("Unexpected AES-GCM output length.");
                    }
                    return output;
                }
            }
        }

        private static void Check(int status)
        {
            if (status != 0)
                throw new CryptographicException(status);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct AuthInfo
        {
            public int Size, Version;
            public IntPtr Nonce;
            public int NonceLength;
            public IntPtr AuthData;
            public int AuthDataLength;
            public IntPtr Tag;
            public int TagLength;
            public IntPtr MacContext;
            public int MacContextLength, AadLength;
            public ulong DataLength;
            public int Flags;
        }

        private sealed class PinnedBytes : IDisposable
        {
            private GCHandle handle;
            internal PinnedBytes(byte[] bytes) { handle = GCHandle.Alloc(bytes, GCHandleType.Pinned); }
            internal IntPtr Address { get { return handle.AddrOfPinnedObject(); } }
            public void Dispose() { handle.Free(); }
        }

        private sealed class AlgorithmHandle : SafeHandleZeroOrMinusOneIsInvalid
        {
            public AlgorithmHandle() : base(true) { }
            protected override bool ReleaseHandle() { return BCryptCloseAlgorithmProvider(handle, 0) == 0; }
        }

        private sealed class KeyHandle : SafeHandleZeroOrMinusOneIsInvalid
        {
            public KeyHandle() : base(true) { }
            protected override bool ReleaseHandle() { return BCryptDestroyKey(handle) == 0; }
        }

        [DllImport("bcrypt.dll", CharSet = CharSet.Unicode)]
        private static extern int BCryptOpenAlgorithmProvider(out AlgorithmHandle algorithm, string name, string implementation, int flags);
        [DllImport("bcrypt.dll")]
        private static extern int BCryptCloseAlgorithmProvider(IntPtr algorithm, int flags);
        [DllImport("bcrypt.dll")]
        private static extern int BCryptDeriveKeyPBKDF2(AlgorithmHandle hash, byte[] password, int passwordLength,
            byte[] salt, int saltLength, ulong iterations, [Out] byte[] key, int keyLength, int flags);
        [DllImport("bcrypt.dll", CharSet = CharSet.Unicode)]
        private static extern int BCryptSetProperty(AlgorithmHandle handle, string property, byte[] input, int length, int flags);
        [DllImport("bcrypt.dll")]
        private static extern int BCryptGenerateSymmetricKey(AlgorithmHandle algorithm, out KeyHandle key, IntPtr keyObject, int keyObjectLength, byte[] secret, int secretLength, int flags);
        [DllImport("bcrypt.dll")]
        private static extern int BCryptDestroyKey(IntPtr key);
        [DllImport("bcrypt.dll")]
        private static extern int BCryptEncrypt(KeyHandle key, byte[] input, int inputLength, ref AuthInfo auth,
            IntPtr iv, int ivLength, [Out] byte[] output, int outputLength, out int written, int flags);
        [DllImport("bcrypt.dll")]
        private static extern int BCryptDecrypt(KeyHandle key, byte[] input, int inputLength, ref AuthInfo auth,
            IntPtr iv, int ivLength, [Out] byte[] output, int outputLength, out int written, int flags);
    }
}
