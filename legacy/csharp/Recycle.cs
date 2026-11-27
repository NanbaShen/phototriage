using System;
using System.Runtime.InteropServices;

namespace PhotoTriage
{
    internal static class Recycle
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SHFILEOPSTRUCT
        {
            public IntPtr hwnd;
            public uint wFunc;
            public string pFrom;
            public string pTo;
            public ushort fFlags;
            public bool fAnyOperationsAborted;
            public IntPtr hNameMappings;
            public string lpszProgressTitle;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHFileOperation(ref SHFILEOPSTRUCT lpFileOp);

        public static void Delete(string path)
        {
            var op = new SHFILEOPSTRUCT();
            op.wFunc = 3;                       // FO_DELETE
            op.pFrom = path + "\0";             // 双空字符结尾
            op.fFlags = 0x0040 | 0x0010 | 0x0004; // NOCONFIRM | NOCONFIRMMKDIR | SILENT
            int r = SHFileOperation(ref op);
            if (r != 0) throw new Exception("回收站操作失败，错误码 " + r);
        }
    }
}
