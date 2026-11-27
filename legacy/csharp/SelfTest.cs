using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Windows.Media.Imaging;

namespace PhotoTriage
{
    internal static class SelfTest
    {
        private static string Dims(byte[] buf)
        {
            using (var ms = new MemoryStream(buf, false))
            {
                var d = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.None);
                return d.Frames[0].PixelWidth + "x" + d.Frames[0].PixelHeight;
            }
        }

        private static string DimsOfFile(string path)
        {
            return Dims(File.ReadAllBytes(path));
        }

        public static void Run(string src)
        {
            var log = new List<string>();
            try
            {
                log.Add("源文件: " + src);
                string tmp = Path.Combine(Path.GetTempPath(), "pt_selftest" + Path.GetExtension(src));
                File.Copy(src, tmp, true);

                byte[] b0 = File.ReadAllBytes(tmp);
                var i0 = Exif.GetInfo(b0);
                string d0 = Dims(b0);
                int len0 = b0.Length;

                int cur = (i0.HasExif && i0.HasTag) ? i0.Value : 1;
                if (cur < 1 || cur > 8) cur = 1;
                int nv = Exif.Compose(cur, 90);
                string r = Exif.SetOrientation(tmp, nv);

                byte[] b1 = File.ReadAllBytes(tmp);
                var i1 = Exif.GetInfo(b1);
                string d1;
                bool decodeOk = true;
                try { d1 = Dims(b1); }
                catch { d1 = "解码失败"; decodeOk = false; }

                log.Add("写入结果: " + r);
                log.Add("方向: " + cur + " -> " + nv + "   (实际 " + i1.Value + ")");
                log.Add("尺寸: " + d0 + " -> " + d1 + "   一致=" + (d0 == d1));
                log.Add("大小: " + len0 + " -> " + b1.Length + "   差=" + (b1.Length - len0));
                log.Add("解码: " + (decodeOk ? "OK" : "FAIL"));

                File.Delete(tmp);
            }
            catch (Exception ex)
            {
                log.Add("异常: " + ex.Message);
            }

            var cw = new List<string>();
            for (int i = 1; i <= 8; i++) cw.Add(Exif.Compose(i, 90).ToString());
            log.Add("右转映射: " + string.Join(",", cw.ToArray()) + "  (应为 6,5,8,7,4,3,2,1)");

            string outFile = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "selftest.txt");
            File.WriteAllText(outFile, string.Join("\r\n", log.ToArray()), new UTF8Encoding(true));
        }
    }
}
