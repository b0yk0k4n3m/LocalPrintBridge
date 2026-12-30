using System;
using System.Runtime.InteropServices;

namespace LocalPrintBridge
{
    public static class RawPrinterHelper
    {
        // Cấu trúc dữ liệu Unicode yêu cầu của Windows API
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public class DOCINFOW
        {
            [MarshalAs(UnmanagedType.LPWStr)]
            public string? pDocName;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string? pOutputFile;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string? pDataType;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct PRINTER_INFO_6
        {
            public uint dwStatus;
        }

        // Nhúng các hàm C++ Unicode (*W) từ thư viện winspool.drv của Windows
        [DllImport("winspool.Drv", EntryPoint = "OpenPrinterW", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true, CallingConvention = CallingConvention.StdCall)]
        public static extern bool OpenPrinter([MarshalAs(UnmanagedType.LPWStr)] string szPrinter, out IntPtr hPrinter, IntPtr pd);

        [DllImport("winspool.Drv", EntryPoint = "GetPrinterW", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true, CallingConvention = CallingConvention.StdCall)]
        public static extern bool GetPrinter(IntPtr hPrinter, uint level, IntPtr pPrinter, uint cbBuf, out uint pcbNeeded);

        [DllImport("winspool.Drv", EntryPoint = "ClosePrinter", SetLastError = true, ExactSpelling = true, CallingConvention = CallingConvention.StdCall)]
        public static extern bool ClosePrinter(IntPtr hPrinter);

        [DllImport("winspool.Drv", EntryPoint = "StartDocPrinterW", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true, CallingConvention = CallingConvention.StdCall)]
        public static extern bool StartDocPrinter(IntPtr hPrinter, int level, [In, MarshalAs(UnmanagedType.LPStruct)] DOCINFOW di);

        [DllImport("winspool.Drv", EntryPoint = "EndDocPrinter", SetLastError = true, ExactSpelling = true, CallingConvention = CallingConvention.StdCall)]
        public static extern bool EndDocPrinter(IntPtr hPrinter);

        [DllImport("winspool.Drv", EntryPoint = "StartPagePrinter", SetLastError = true, ExactSpelling = true, CallingConvention = CallingConvention.StdCall)]
        public static extern bool StartPagePrinter(IntPtr hPrinter);

        [DllImport("winspool.Drv", EntryPoint = "EndPagePrinter", SetLastError = true, ExactSpelling = true, CallingConvention = CallingConvention.StdCall)]
        public static extern bool EndPagePrinter(IntPtr hPrinter);

        [DllImport("winspool.Drv", EntryPoint = "WritePrinter", SetLastError = true, ExactSpelling = true, CallingConvention = CallingConvention.StdCall)]
        public static extern bool WritePrinter(IntPtr hPrinter, IntPtr pBytes, int dwCount, out int dwWritten);

        /// <summary>
        /// Hàm lõi gửi pointer unmanaged data tới máy in
        /// </summary>
        private static bool SendBytesToPrinter(string szPrinterName, IntPtr pBytes, int dwCount)
        {
            int dwError = 0, dwWritten = 0;
            IntPtr hPrinter = IntPtr.Zero;
            DOCINFOW di = new DOCINFOW
            {
                pDocName = "Web POS Bill",
                pDataType = "RAW"
            };
            bool bSuccess = false;

            // Mở kết nối tới máy in
            if (OpenPrinter(szPrinterName, out hPrinter, IntPtr.Zero))
            {
                // Bắt đầu một Document
                if (StartDocPrinter(hPrinter, 1, di))
                {
                    // Bắt đầu một Page
                    if (StartPagePrinter(hPrinter))
                    {
                        // Ghi dữ liệu thô (Raw) ra máy in
                        bSuccess = WritePrinter(hPrinter, pBytes, dwCount, out dwWritten);
                        EndPagePrinter(hPrinter);
                    }
                    EndDocPrinter(hPrinter);
                }
                ClosePrinter(hPrinter);
            }

            if (bSuccess == false)
            {
                dwError = Marshal.GetLastWin32Error();
                throw new Exception($"Không thể in. Mã lỗi Windows: {dwError}");
            }
            return bSuccess;
        }

        /// <summary>
        /// Hàm bọc lại (Wrapper) để dễ dàng gọi bằng mảng byte[] trong C#
        /// </summary>
        public static bool Print(string printerName, byte[] data)
        {
            if (data == null || data.Length == 0) return false;

            // Cấp phát bộ nhớ Unmanaged (không được quản lý bởi C# Garbage Collector)
            IntPtr pUnmanagedBytes = Marshal.AllocCoTaskMem(data.Length);
            try
            {
                // Copy mảng byte của C# sang bộ nhớ Unmanaged
                Marshal.Copy(data, 0, pUnmanagedBytes, data.Length);

                // Gọi hàm in
                return SendBytesToPrinter(printerName, pUnmanagedBytes, data.Length);
            }
            finally
            {
                // LUÔN LUÔN giải phóng bộ nhớ sau khi in xong để tránh tràn RAM (Memory Leak)
                Marshal.FreeCoTaskMem(pUnmanagedBytes);
            }
        }

        public static (bool Opened, uint StatusFlags, int Win32Error) GetPrinterStatusFlags(string printerName)
        {
            if (string.IsNullOrWhiteSpace(printerName))
                return (false, 0, 87);

            IntPtr hPrinter = IntPtr.Zero;
            if (!OpenPrinter(printerName, out hPrinter, IntPtr.Zero))
                return (false, 0, Marshal.GetLastWin32Error());

            try
            {
                GetPrinter(hPrinter, 6, IntPtr.Zero, 0, out uint needed);
                if (needed == 0)
                    return (true, 0, Marshal.GetLastWin32Error());

                IntPtr buffer = Marshal.AllocHGlobal((int)needed);
                try
                {
                    if (!GetPrinter(hPrinter, 6, buffer, needed, out _))
                        return (true, 0, Marshal.GetLastWin32Error());

                    PRINTER_INFO_6 info = Marshal.PtrToStructure<PRINTER_INFO_6>(buffer);
                    return (true, info.dwStatus, 0);
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
            finally
            {
                ClosePrinter(hPrinter);
            }
        }
    }
}
