using System.Runtime.InteropServices;

namespace WinZap;

/// <summary>
/// Windows' data protection for this user (DPAPI), as the engine seals its
/// database key with: what is sealed here opens only for this Windows
/// account on this PC. Settings are kept this way, since they hold drafts
/// (messages not sent yet) and the GIPHY key.
/// </summary>
internal static partial class Sealed
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Blob
    {
        public int Size;
        public IntPtr Data;
    }

    private const int UiForbidden = 0x1;

    /// <summary>Ties what is sealed here to WinZap's settings.</summary>
    private static readonly byte[] Entropy = "WinZap settings"u8.ToArray();

    [LibraryImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptProtectData(in Blob input, IntPtr description, in Blob entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob output);

    [LibraryImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptUnprotectData(in Blob input, IntPtr description, in Blob entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob output);

    [LibraryImport("kernel32.dll")]
    private static partial IntPtr LocalFree(IntPtr memory);

    /// <summary>Sealed for this user; null when Windows couldn't.</summary>
    public static byte[]? Seal(byte[] data) => Run(data, protect: true);

    /// <summary>Opened again; null when it isn't this user's (another PC or
    /// account) or was damaged.</summary>
    public static byte[]? Open(byte[] data) => Run(data, protect: false);

    private static unsafe byte[]? Run(byte[] data, bool protect)
    {
        fixed (byte* input = data)
        fixed (byte* entropy = Entropy)
        {
            var inBlob = new Blob { Size = data.Length, Data = (IntPtr)input };
            var entropyBlob = new Blob { Size = Entropy.Length, Data = (IntPtr)entropy };
            bool done = protect
                ? CryptProtectData(in inBlob, IntPtr.Zero, in entropyBlob, IntPtr.Zero, IntPtr.Zero, UiForbidden, out Blob output)
                : CryptUnprotectData(in inBlob, IntPtr.Zero, in entropyBlob, IntPtr.Zero, IntPtr.Zero, UiForbidden, out output);
            if (!done || output.Data == IntPtr.Zero)
            {
                return null;
            }
            try
            {
                var result = new byte[output.Size];
                Marshal.Copy(output.Data, result, 0, output.Size);
                return result;
            }
            finally
            {
                // What was unsealed isn't left lying in memory.
                NativeMemory.Clear((void*)output.Data, (nuint)output.Size);
                LocalFree(output.Data);
            }
        }
    }
}
