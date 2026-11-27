using System;
using System.IO;
using System.Windows.Media.Imaging;

namespace PhotoTriage
{
    internal sealed class App1Info
    {
        public int MarkerPos;
        public int LenPos;
        public int Len;
        public int TiffBase;
    }

    internal sealed class ExifInfo
    {
        public bool HasExif;
        public bool HasTag;
        public int Value = 1;
        public int ValueFilePos = -1;
        public int TiffBase;
        public bool LittleEndian = true;
        public int Ifd0Abs;
        public int Ifd0Count;
        public App1Info App1;
    }

    internal sealed class IfdEntry
    {
        public int Abs;
        public int Tag;
        public int Type;
        public int Count;
        public int Size;
    }

    internal sealed class IfdDir
    {
        public int Rel;
        public int Abs;
        public int Count;
        public System.Collections.Generic.List<IfdEntry> Entries = new System.Collections.Generic.List<IfdEntry>();
    }

    internal static class Exif
    {
        private static readonly int[] TypeSize = { 0, 1, 1, 2, 4, 8, 1, 1, 2, 4, 8, 4, 8 };
        private static readonly int[] PointerTags = { 0x8769, 0x8825, 0xA005, 0x0201, 0x0111, 0x0117 };

        private static int U16(byte[] b, int o, bool le)
        {
            if (le) return b[o] | (b[o + 1] << 8);
            return (b[o] << 8) | b[o + 1];
        }

        private static int U32(byte[] b, int o, bool le)
        {
            if (le) return b[o] | (b[o + 1] << 8) | (b[o + 2] << 16) | (b[o + 3] << 24);
            return (b[o] << 24) | (b[o + 1] << 16) | (b[o + 2] << 8) | b[o + 3];
        }

        private static void W16(byte[] b, int o, int v, bool le)
        {
            if (le) { b[o] = (byte)(v & 0xFF); b[o + 1] = (byte)((v >> 8) & 0xFF); }
            else { b[o] = (byte)((v >> 8) & 0xFF); b[o + 1] = (byte)(v & 0xFF); }
        }

        private static void W32(byte[] b, int o, int v, bool le)
        {
            if (le)
            {
                b[o] = (byte)(v & 0xFF); b[o + 1] = (byte)((v >> 8) & 0xFF);
                b[o + 2] = (byte)((v >> 16) & 0xFF); b[o + 3] = (byte)((v >> 24) & 0xFF);
            }
            else
            {
                b[o] = (byte)((v >> 24) & 0xFF); b[o + 1] = (byte)((v >> 16) & 0xFF);
                b[o + 2] = (byte)((v >> 8) & 0xFF); b[o + 3] = (byte)(v & 0xFF);
            }
        }

        public static App1Info FindApp1(byte[] buf)
        {
            if (buf.Length < 8 || buf[0] != 0xFF || buf[1] != 0xD8) return null;
            int pos = 2;
            while (pos + 4 <= buf.Length)
            {
                if (buf[pos] != 0xFF) return null;
                int m = buf[pos + 1];
                if (m == 0xDA) return null;
                if (m == 0xD8 || m == 0x01 || (m >= 0xD0 && m <= 0xD7)) { pos += 2; continue; }
                int len = (buf[pos + 2] << 8) | buf[pos + 3];
                if (len < 2) return null;
                if (m == 0xE1 && pos + 10 <= buf.Length &&
                    buf[pos + 4] == 0x45 && buf[pos + 5] == 0x78 &&
                    buf[pos + 6] == 0x69 && buf[pos + 7] == 0x66)
                {
                    var a = new App1Info();
                    a.MarkerPos = pos;
                    a.LenPos = pos + 2;
                    a.Len = len;
                    a.TiffBase = pos + 4 + 6;
                    return a;
                }
                pos += 2 + len;
            }
            return null;
        }

        public static ExifInfo GetInfo(byte[] buf)
        {
            var info = new ExifInfo();
            var app1 = FindApp1(buf);
            if (app1 == null) { info.HasExif = false; return info; }
            info.HasExif = true;
            info.App1 = app1;

            int tiff = app1.TiffBase;
            if (tiff + 8 > buf.Length) return info;

            bool le = buf[tiff] == 0x49 && buf[tiff + 1] == 0x49;
            info.LittleEndian = le;
            int ifd0Rel = U32(buf, tiff + 4, le);
            int ifd0 = tiff + ifd0Rel;
            if (ifd0 + 2 > buf.Length) return info;

            info.TiffBase = tiff;
            info.Ifd0Abs = ifd0;
            info.Ifd0Count = U16(buf, ifd0, le);

            for (int i = 0; i < info.Ifd0Count; i++)
            {
                int e = ifd0 + 2 + i * 12;
                if (e + 12 > buf.Length) break;
                if (U16(buf, e, le) == 0x0112)
                {
                    info.HasTag = true;
                    info.Value = U16(buf, e + 8, le);
                    info.ValueFilePos = e + 8;
                    break;
                }
            }
            return info;
        }

        public static int GetOrientation(string path)
        {
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    int n = (int)Math.Min(131072, fs.Length);
                    var buf = new byte[n];
                    int read = 0;
                    while (read < n)
                    {
                        int k = fs.Read(buf, read, n - read);
                        if (k <= 0) break;
                        read += k;
                    }
                    if (read < 4 || buf[0] != 0xFF || buf[1] != 0xD8) return 1;
                    var info = GetInfo(buf);
                    if (!info.HasExif || !info.HasTag) return 1;
                    if (info.Value < 1 || info.Value > 8) return 1;
                    return info.Value;
                }
            }
            catch { return 1; }
        }

        public static int Compose(int cur, int deg)
        {
            if (cur < 1 || cur > 8) cur = 1;
            int d = ((deg % 360) + 360) % 360;
            int[] cw = { 0, 6, 5, 8, 7, 4, 3, 2, 1 };
            int[] ccw = { 0, 8, 7, 6, 5, 2, 1, 4, 3 };
            int[] r180 = { 0, 3, 4, 1, 2, 7, 8, 5, 6 };
            if (d == 90) return cw[cur];
            if (d == 180) return r180[cur];
            if (d == 270) return ccw[cur];
            return cur;
        }

        public static System.Drawing.RotateFlipType OrientationFlip(int o)
        {
            switch (o)
            {
                case 2: return System.Drawing.RotateFlipType.RotateNoneFlipX;
                case 3: return System.Drawing.RotateFlipType.Rotate180FlipNone;
                case 4: return System.Drawing.RotateFlipType.RotateNoneFlipY;
                case 5: return System.Drawing.RotateFlipType.Rotate90FlipX;
                case 6: return System.Drawing.RotateFlipType.Rotate90FlipNone;
                case 7: return System.Drawing.RotateFlipType.Rotate270FlipX;
                case 8: return System.Drawing.RotateFlipType.Rotate270FlipNone;
                default: return System.Drawing.RotateFlipType.RotateNoneFlipNone;
            }
        }

        private static System.Collections.Generic.List<IfdDir> GetDirs(byte[] buf, int tiff, bool le, int ifd0Rel)
        {
            var dirs = new System.Collections.Generic.List<IfdDir>();
            var stack = new System.Collections.Generic.Stack<int>();
            var seen = new System.Collections.Generic.HashSet<int>();
            stack.Push(ifd0Rel);

            while (stack.Count > 0)
            {
                int rel = stack.Pop();
                if (rel <= 0 || seen.Contains(rel)) continue;
                seen.Add(rel);

                int abs = tiff + rel;
                if (abs + 2 > buf.Length) continue;
                int cnt = U16(buf, abs, le);
                if (cnt > 512) continue;

                var d = new IfdDir();
                d.Rel = rel; d.Abs = abs; d.Count = cnt;

                for (int i = 0; i < cnt; i++)
                {
                    int e = abs + 2 + i * 12;
                    if (e + 12 > buf.Length) break;
                    var en = new IfdEntry();
                    en.Abs = e;
                    en.Tag = U16(buf, e, le);
                    en.Type = U16(buf, e + 2, le);
                    en.Count = U32(buf, e + 4, le);
                    en.Size = (en.Type > 0 && en.Type < TypeSize.Length) ? TypeSize[en.Type] * en.Count : 0;
                    d.Entries.Add(en);

                    if (Array.IndexOf(PointerTags, en.Tag) >= 0 && en.Size == 4)
                    {
                        int ptr = U32(buf, e + 8, le);
                        if (ptr > 0 && ptr < buf.Length) stack.Push(ptr);
                    }
                }
                dirs.Add(d);

                int npos = abs + 2 + cnt * 12;
                if (npos + 4 <= buf.Length)
                {
                    int nxt = U32(buf, npos, le);
                    if (nxt > 0) stack.Push(nxt);
                }
            }
            return dirs;
        }

        public static string SetOrientation(string path, int value)
        {
            byte[] bytes = File.ReadAllBytes(path);
            var info = GetInfo(bytes);
            if (info == null) return "error: 不是有效的 JPEG";

            if (info.HasTag)
            {
                var outp = (byte[])bytes.Clone();
                W16(outp, info.ValueFilePos, value, info.LittleEndian);
                if (!TestWritable(outp, value)) return "error: 改写后校验失败";
                File.WriteAllBytes(path, outp);
                return "patched";
            }

            if (info.HasExif)
            {
                int tiff = info.TiffBase;
                bool le = info.LittleEndian;
                int ifd0 = info.Ifd0Abs;
                int count = info.Ifd0Count;

                int insertIdx = count;
                for (int i = 0; i < count; i++)
                {
                    int e = ifd0 + 2 + i * 12;
                    if (e + 12 > bytes.Length) break;
                    if (U16(bytes, e, le) > 0x0112) { insertIdx = i; break; }
                }
                int insertPos = ifd0 + 2 + insertIdx * 12;
                int insertRel = insertPos - tiff;

                var outp = (byte[])bytes.Clone();

                int ifd0Rel = U32(bytes, tiff + 4, le);
                var dirs = GetDirs(bytes, tiff, le, ifd0Rel);
                foreach (var d in dirs)
                {
                    foreach (var en in d.Entries)
                    {
                        bool isPointer = Array.IndexOf(PointerTags, en.Tag) >= 0 && en.Size == 4;
                        bool outOfLine = en.Size > 4;
                        if (isPointer || outOfLine)
                        {
                            int v = U32(bytes, en.Abs + 8, le);
                            if (v >= insertRel) W32(outp, en.Abs + 8, v + 12, le);
                        }
                    }
                    int npos = d.Abs + 2 + d.Count * 12;
                    if (npos + 4 <= bytes.Length)
                    {
                        int nxt = U32(bytes, npos, le);
                        if (nxt >= insertRel && nxt > 0) W32(outp, npos, nxt + 12, le);
                    }
                }

                W16(outp, ifd0, count + 1, le);

                var app1 = info.App1;
                int newLen = app1.Len + 12;
                if (newLen > 0xFFFF) return "error: EXIF 段过大";
                outp[app1.LenPos] = (byte)((newLen >> 8) & 0xFF);
                outp[app1.LenPos + 1] = (byte)(newLen & 0xFF);

                var entry = new byte[12];
                W16(entry, 0, 0x0112, le);
                W16(entry, 2, 3, le);
                W32(entry, 4, 1, le);
                W16(entry, 8, value, le);

                var final = new byte[outp.Length + 12];
                Array.Copy(outp, 0, final, 0, insertPos);
                Array.Copy(entry, 0, final, insertPos, 12);
                Array.Copy(outp, insertPos, final, insertPos + 12, outp.Length - insertPos);

                if (!TestWritable(final, value)) return "error: 插入后校验失败";
                File.WriteAllBytes(path, final);
                return "added";
            }

            // 没有任何 EXIF：插入一个最小 APP1
            var payload = new byte[32];
            payload[0] = 0x45; payload[1] = 0x78; payload[2] = 0x69; payload[3] = 0x66;
            payload[6] = 0x49; payload[7] = 0x49; payload[8] = 0x2A; payload[9] = 0x00;
            payload[10] = 0x08;
            payload[14] = 0x01;
            payload[16] = 0x12; payload[17] = 0x01;
            payload[18] = 0x03; payload[19] = 0x00;
            payload[20] = 0x01;
            payload[24] = (byte)(value & 0xFF);

            var seg = new byte[36];
            seg[0] = 0xFF; seg[1] = 0xE1;
            seg[2] = (byte)((34 >> 8) & 0xFF);
            seg[3] = (byte)(34 & 0xFF);
            Array.Copy(payload, 0, seg, 4, 32);

            int insertAt = 2;
            if (bytes.Length > 5 && bytes[2] == 0xFF && bytes[3] == 0xE0)
            {
                int l0 = (bytes[4] << 8) | bytes[5];
                insertAt = 2 + 2 + l0;
            }

            var f2 = new byte[bytes.Length + seg.Length];
            Array.Copy(bytes, 0, f2, 0, insertAt);
            Array.Copy(seg, 0, f2, insertAt, seg.Length);
            Array.Copy(bytes, insertAt, f2, insertAt + seg.Length, bytes.Length - insertAt);

            if (!TestWritable(f2, value)) return "error: 新增 EXIF 后校验失败";
            File.WriteAllBytes(path, f2);
            return "new";
        }

        private static bool TestWritable(byte[] buf, int expect)
        {
            var info = GetInfo(buf);
            if (info == null || !info.HasExif || !info.HasTag) return false;
            if (info.Value != expect) return false;
            try
            {
                using (var ms = new MemoryStream(buf, false))
                {
                    var dec = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.None);
                    if (dec.Frames.Count < 1) return false;
                    if (dec.Frames[0].PixelWidth < 1) return false;
                }
                return true;
            }
            catch { return false; }
        }
    }
}
