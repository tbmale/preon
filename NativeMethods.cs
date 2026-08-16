using System;
using System.Runtime.InteropServices;

namespace Preon
{
    /// <summary>
    /// P/Invoke declarations for native Win32 PE resource manipulation.
    /// Used by <see cref="AssemblyIconInjector"/> to inject RT_ICON and RT_GROUP_ICON
    /// resources into a PE executable's .rsrc section (Windows only).
    /// </summary>
    internal static class NativeMethods
    {
        public const int RT_ICON = 3;
        public const int RT_GROUP_ICON = 14;
        public const ushort LANG_NEUTRAL = 0;

        public static IntPtr MAKEINTRESOURCE(int id)
        {
            return (IntPtr)(short)id;
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern IntPtr BeginUpdateResource(
            string pFileName,
            bool bDeleteExistingResources);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool UpdateResource(
            IntPtr hUpdate,
            IntPtr lpType,
            IntPtr lpName,
            ushort wLanguage,
            IntPtr lpData,
            uint cbData);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool EndUpdateResource(
            IntPtr hUpdate,
            bool fDiscard);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool EnumResourceTypes(
            IntPtr hModule,
            EnumResTypeProc lpEnumFunc,
            IntPtr lParam);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool EnumResourceNames(
            IntPtr hModule,
            IntPtr lpszType,
            EnumResNameProc lpEnumFunc,
            IntPtr lParam);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern IntPtr LoadLibraryEx(
            string lpFileName,
            IntPtr hFile,
            uint dwFlags);

        public const uint LOAD_LIBRARY_AS_DATAFILE = 0x00000002;

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool FreeLibrary(IntPtr hModule);

        public delegate bool EnumResTypeProc(IntPtr hModule, IntPtr lpType, IntPtr lParam);
        public delegate bool EnumResNameProc(IntPtr hModule, IntPtr lpType, IntPtr lpName, IntPtr lParam);

        [DllImport("kernel32.dll")]
        public static extern uint GetLastError();

        public static string GetWin32ErrorMessage(int errorCode)
        {
            return $"Win32 error {errorCode}: {new System.ComponentModel.Win32Exception(errorCode).Message}";
        }
    }
}
