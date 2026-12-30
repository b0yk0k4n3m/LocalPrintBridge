using System;
using System.Runtime.InteropServices;

namespace LocalPrintBridge
{
    public static class RawPrinterHelper
    {
        // Cấu trúc dữ liệu yêu cầu của Windows API
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
        public class DOCINFOA
        {
            [MarshalAs(UnmanagedType.LPStr)]
            public string pDocName;
            [MarshalAs(UnmanagedType.LPStr)]
            public string pOutputFile;
            [MarshalAs(UnmanagedType.LPStr)]
            public string pDataType;
        }

        // Nhúng các hàm C++ từ thư viện winspool.drv của Windows
        [DllImport("winspool.Drv", EntryPoint = "OpenPrinterA", SetLastError = true, CharSet = CharSet.Ansi, ExactSpelling = true, CallingConvention = CallingConvention.StdCall)]
        public static extern bool OpenPrinter([MarshalAs(UnmanagedType.LPStr)] string szPrinter, out IntPtr hPrinter, IntPtr pd);

        [DllImport("winspool.Drv", EntryPoint = "ClosePrinter", SetLastError = true, ExactSpelling = true, CallingConvention = CallingConvention.StdCall)]
        public static extern bool ClosePrinter(IntPtr hPrinter);

        [DllImport("winspool.Drv", EntryPoint = "StartDocPrinterA", SetLastError = true, CharSet = CharSet.Ansi, ExactSpelling = true, CallingConvention = CallingConvention.StdCall)]
        public static extern bool StartDocPrinter(IntPtr hPrinter, int level, [In, MarshalAs(UnmanagedType.LPStruct)] DOCINFOA di);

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
            IntPtr hPrinter = new IntPtr(0);
            DOCINFOA di = new DOCINFOA();
            bool bSuccess = false;

            di.pDocName = "Web POS Bill";
            di.pDataType = "RAW";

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
    }
}