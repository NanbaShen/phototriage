using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Windows.Forms;
using System.Windows.Media.Imaging;

namespace PhotoTriage
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            if (args.Length >= 2 && args[0] == "--selftest")
            {
                SelfTest.Run(args[1]);
                return;
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            string root = args.Length >= 1 ? args[0] : null;
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
            {
                if (Directory.Exists(@"D:\相片\按日期整理"))
                {
                    root = @"D:\相片\按日期整理";
                }
                else
                {
                    using (var dlg = new FolderBrowserDialog())
                    {
                        dlg.Description = "选择要审阅的图片文件夹";
                        if (dlg.ShowDialog() != DialogResult.OK) return;
                        root = dlg.SelectedPath;
                    }
                }
            }

            Application.Run(new MainForm(root));
        }
    }

    internal sealed class UndoItem
    {
        public string Path;
        public string Action;   // keep / delete
        public string Trash;
    }

    internal sealed class MainForm : Form
    {
        private static readonly string[] ImageExts =
            { ".jpg", ".jpeg", ".png", ".gif", ".webp", ".heic", ".heif", ".bmp", ".tif", ".tiff" };

        private readonly string appDir;
        private readonly string stateFile;
        private readonly string logFile;
        private readonly string errFile;

        private string root;
        private List<string> files = new List<string>();
        private int idx;
        private readonly Dictionary<string, string> decided = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, int> virtualRot = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private readonly List<UndoItem> undo = new List<UndoItem>();

        private readonly PictureBox pic = new PictureBox();
        private readonly Label lblEmpty = new Label();
        private readonly Label lblName = new Label();
        private readonly Label lblMeta = new Label();
        private readonly Label lblStats = new Label();
        private readonly Label lblRoot = new Label();

        private Bitmap currentBitmap;
        private readonly List<string> cacheOrder = new List<string>();
        private readonly Dictionary<string, Bitmap> cache = new Dictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);

        public MainForm(string rootPath)
        {
            root = rootPath;
            appDir = AppDomain.CurrentDomain.BaseDirectory;
            stateFile = Path.Combine(appDir, "state.txt");
            logFile = Path.Combine(appDir, "decisions.csv");
            errFile = Path.Combine(appDir, "error.log");

            BuildUi();
            LoadState();
            ReloadList();
            ShowCurrent();
        }

        // ---------------- UI ----------------
        private void BuildUi()
        {
            Text = "照片审阅";
            ClientSize = new Size(1240, 880);
            MinimumSize = new Size(900, 640);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(22, 24, 29);
            Font = new Font("Microsoft YaHei UI", 10f);
            KeyPreview = true;

            var top = new Panel();
            top.SetBounds(0, 0, 1240, 48);
            top.BackColor = Color.FromArgb(28, 31, 37);
            top.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            Controls.Add(top);

            var btnOpen = MakeButton("打开文件夹…", 10, 9, 120, 30, Color.FromArgb(52, 120, 200), 9f);
            btnOpen.Click += delegate { OpenFolder(); };
            top.Controls.Add(btnOpen);

            var btnClean = MakeButton("清理暂存", 140, 9, 100, 30, Color.FromArgb(60, 66, 78), 9f);
            btnClean.Click += delegate { CleanTrash(); };
            top.Controls.Add(btnClean);

            lblRoot.SetBounds(252, 14, 960, 22);
            lblRoot.ForeColor = Color.FromArgb(150, 158, 170);
            lblRoot.Font = new Font("Microsoft YaHei UI", 9f);
            lblRoot.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            top.Controls.Add(lblRoot);

            pic.SetBounds(0, 48, 1240, 656);
            pic.SizeMode = PictureBoxSizeMode.Zoom;
            pic.BackColor = Color.FromArgb(14, 15, 18);
            pic.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            Controls.Add(pic);

            lblEmpty.SetBounds(0, 48, 1240, 656);
            lblEmpty.TextAlign = ContentAlignment.MiddleCenter;
            lblEmpty.ForeColor = Color.FromArgb(120, 128, 140);
            lblEmpty.Font = new Font("Microsoft YaHei UI", 12f);
            lblEmpty.BackColor = Color.FromArgb(14, 15, 18);
            lblEmpty.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            Controls.Add(lblEmpty);
            lblEmpty.BringToFront();

            var info = new Panel();
            info.SetBounds(0, 704, 1240, 76);
            info.BackColor = Color.FromArgb(28, 31, 37);
            info.Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            Controls.Add(info);

            lblName.SetBounds(14, 8, 900, 26);
            lblName.Font = new Font("Microsoft YaHei UI", 11f, FontStyle.Bold);
            lblName.ForeColor = Color.FromArgb(232, 236, 244);
            lblName.AutoEllipsis = true;
            info.Controls.Add(lblName);

            lblMeta.SetBounds(14, 38, 900, 24);
            lblMeta.Font = new Font("Microsoft YaHei UI", 9f);
            lblMeta.ForeColor = Color.FromArgb(140, 148, 160);
            info.Controls.Add(lblMeta);

            lblStats.SetBounds(920, 10, 306, 56);
            lblStats.Font = new Font("Microsoft YaHei UI", 9f);
            lblStats.TextAlign = ContentAlignment.MiddleRight;
            lblStats.ForeColor = Color.FromArgb(180, 190, 205);
            lblStats.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            info.Controls.Add(lblStats);

            var bottom = new Panel();
            bottom.SetBounds(0, 780, 1240, 62);
            bottom.BackColor = Color.FromArgb(24, 27, 32);
            bottom.Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            Controls.Add(bottom);

            var btnPrev = MakeButton("← 上一张", 14, 10, 110, 42, Color.FromArgb(60, 66, 78), 10f);
            btnPrev.Click += delegate { MovePrev(); };

            var btnKeep = MakeButton("保留  (空格)", 134, 10, 180, 42, Color.FromArgb(56, 142, 96), 10f);
            btnKeep.Click += delegate { DoKeep(); };

            var btnDel = MakeButton("删除  (Del)", 324, 10, 180, 42, Color.FromArgb(190, 72, 72), 10f);
            btnDel.Click += delegate { DoDelete(); };

            var btnUndo = MakeButton("撤销  (Ctrl+Z)", 514, 10, 160, 42, Color.FromArgb(90, 90, 110), 10f);
            btnUndo.Click += delegate { DoUndo(); };

            var btnRotL = MakeButton("⟲ 左转 (Q)", 684, 10, 110, 42, Color.FromArgb(70, 96, 140), 10f);
            btnRotL.Click += delegate { DoRotate(-90); };

            var btnRotR = MakeButton("⟳ 右转 (E)", 804, 10, 110, 42, Color.FromArgb(70, 96, 140), 10f);
            btnRotR.Click += delegate { DoRotate(90); };

            var btnQuit = MakeButton("退出", 1090, 10, 136, 42, Color.FromArgb(50, 54, 62), 10f);
            btnQuit.Click += delegate { Close(); };

            bottom.Controls.Add(btnPrev);
            bottom.Controls.Add(btnKeep);
            bottom.Controls.Add(btnDel);
            bottom.Controls.Add(btnUndo);
            bottom.Controls.Add(btnRotL);
            bottom.Controls.Add(btnRotR);
            bottom.Controls.Add(btnQuit);

            KeyDown += OnKeyDown;
            FormClosing += delegate { SaveState(); DisposeCache(); };
        }

        private static Button MakeButton(string text, int x, int y, int w, int h, Color back, float fontPt)
        {
            var b = new Button();
            b.SetBounds(x, y, w, h);
            b.Text = text;
            b.FlatStyle = FlatStyle.Flat;
            b.BackColor = back;
            b.ForeColor = Color.White;
            b.FlatAppearance.BorderSize = 0;
            b.Font = new Font("Microsoft YaHei UI", fontPt, FontStyle.Bold);
            b.TabStop = false;
            b.Cursor = Cursors.Hand;
            return b;
        }

        private void OnKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Control && e.KeyCode == Keys.Z) { DoUndo(); e.Handled = true; return; }
            switch (e.KeyCode)
            {
                case Keys.Left:
                case Keys.PageUp: MovePrev(); break;
                case Keys.Right:
                case Keys.PageDown: MoveNext(); break;
                case Keys.Space: DoKeep(); break;
                case Keys.Delete:
                case Keys.D: DoDelete(); break;
                case Keys.Q: DoRotate(-90); break;
                case Keys.E: DoRotate(90); break;
                case Keys.Escape: Close(); break;
            }
            e.Handled = true;
        }

        // ---------------- 列表 ----------------
        private void OpenFolder()
        {
            using (var dlg = new FolderBrowserDialog())
            {
                dlg.Description = "选择要审阅的图片文件夹";
                if (Directory.Exists(root)) dlg.SelectedPath = root;
                if (dlg.ShowDialog() != DialogResult.OK) return;
                root = dlg.SelectedPath;
                decided.Clear();
                virtualRot.Clear();
                undo.Clear();
                DisposeCache();
                ReloadList();
                ShowCurrent();
            }
        }

        private void ReloadList()
        {
            files = new List<string>();
            try
            {
                if (Directory.Exists(root))
                {
                    var all = new List<string>(Directory.GetFiles(root, "*.*", SearchOption.AllDirectories));
                    all.Sort(StringComparer.OrdinalIgnoreCase);
                    foreach (var f in all)
                    {
                        string ext = Path.GetExtension(f).ToLowerInvariant();
                        if (Array.IndexOf(ImageExts, ext) < 0) continue;
                        if (f.IndexOf("\\_已删除\\", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                        if (f.IndexOf("\\_异常\\", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                        files.Add(f);
                    }
                }
            }
            catch (Exception ex) { LogErr("scan :: " + ex.Message); }

            idx = 0;
            for (int i = 0; i < files.Count; i++)
            {
                if (!decided.ContainsKey(files[i])) { idx = i; break; }
            }
            lblRoot.Text = "根目录：" + root;
            UpdateStats();
        }

        private void UpdateStats()
        {
            int k = 0, d = 0;
            foreach (var v in decided.Values)
            {
                if (v == "keep") k++;
                else if (v == "delete") d++;
            }
            lblStats.Text = string.Format("共 {0} 张\r\n已保留 {1}    已删除 {2}", files.Count, k, d);
        }

        private void ShowCurrent()
        {
            int total = files.Count;
            if (total == 0)
            {
                lblName.Text = "没有可审阅的图片";
                lblMeta.Text = "点左上角「打开文件夹…」换一个目录";
                SetImage(null, true, "空");
                return;
            }
            if (idx < 0) idx = 0;
            if (idx >= total) idx = total - 1;

            string p = files[idx];
            lblName.Text = string.Format("[{0}/{1}]  {2}", idx + 1, total, Relative(p));

            if (!File.Exists(p))
            {
                SetImage(null, true, "这张已经删除（在 _已删除 文件夹里可以找回）");
                lblMeta.Text = p;
                return;
            }

            Application.DoEvents();
            SetImage(null, true, "载入中…");
            Application.DoEvents();

            var bi = GetPreview(p);
            if (bi != null)
            {
                SetImage(bi, false, "");
                var fi = new FileInfo(p);
                lblMeta.Text = string.Format("{0:N1} MB   |   {1:yyyy-MM-dd HH:mm}   |   {2}",
                    fi.Length / 1048576.0, fi.LastWriteTime, Path.GetExtension(p).ToLowerInvariant());
            }
            else
            {
                var fi = new FileInfo(p);
                SetImage(null, true, "无法预览此格式（缺少解码器），仍可选择保留或删除");
                lblMeta.Text = string.Format("{0:N1} MB   |   {1:yyyy-MM-dd HH:mm}   |   {2}",
                    fi.Length / 1048576.0, fi.LastWriteTime, Path.GetExtension(p).ToLowerInvariant());
            }

            string mark = "";
            if (decided.ContainsKey(p))
                mark = decided[p] == "keep" ? "   ← 已标记：保留" : "   ← 已标记：删除";
            if (virtualRot.ContainsKey(p))
                mark += string.Format("   ⟳ 待应用 {0}°（仅本程序内）", virtualRot[p]);
            lblName.Text = lblName.Text + mark;

            UpdateStats();
        }

        private void SetImage(Bitmap bmp, bool showEmpty, string emptyText)
        {
            if (!ReferenceEquals(currentBitmap, bmp))
            {
                pic.Image = null;
            }
            currentBitmap = bmp;
            pic.Image = bmp;
            lblEmpty.Visible = showEmpty;
            lblEmpty.Text = emptyText;
            if (showEmpty) lblEmpty.BringToFront();
        }

        private string Relative(string p)
        {
            if (p.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                return p.Substring(root.Length).TrimStart('\\');
            return p;
        }

        private void MoveNext()
        {
            if (idx < files.Count - 1) { idx++; ShowCurrent(); }
            else MessageBox.Show("已经是最后一张了。", "提示");
        }

        private void MovePrev()
        {
            if (idx > 0) { idx--; ShowCurrent(); }
        }

        // ---------------- 决策 ----------------
        private void DoKeep()
        {
            if (files.Count == 0) return;
            string p = files[idx];
            decided[p] = "keep";
            undo.Add(new UndoItem { Path = p, Action = "keep" });
            AppendLog("keep", p);
            SaveState();
            MoveNext();
        }

        private void DoDelete()
        {
            if (files.Count == 0) return;
            string p = files[idx];
            if (!File.Exists(p)) { MoveNext(); return; }

            string trash = Path.Combine(root, "_已删除");
            try
            {
                Directory.CreateDirectory(trash);
                string target = Path.Combine(trash, Path.GetFileName(p));
                int n = 1;
                while (File.Exists(target))
                {
                    target = Path.Combine(trash,
                        Path.GetFileNameWithoutExtension(p) + "_" + n + Path.GetExtension(p));
                    n++;
                }
                File.Move(p, target);
                decided[p] = "delete";
                undo.Add(new UndoItem { Path = p, Action = "delete", Trash = target });
                AppendLog("delete", p);
                SaveState();
                MoveNext();
            }
            catch (Exception ex)
            {
                LogErr("delete " + p + " :: " + ex.Message);
                MessageBox.Show("删除失败：\r\n" + ex.Message, "错误");
            }
        }

        private void DoUndo()
        {
            if (undo.Count == 0) { MessageBox.Show("没有可撤销的操作。", "提示"); return; }
            var u = undo[undo.Count - 1];
            undo.RemoveAt(undo.Count - 1);

            if (u.Action == "delete" && u.Trash != null && File.Exists(u.Trash))
            {
                try { File.Move(u.Trash, u.Path); }
                catch (Exception ex) { MessageBox.Show("恢复失败：\r\n" + ex.Message, "错误"); }
            }
            decided.Remove(u.Path);
            SaveState();

            for (int i = 0; i < files.Count; i++)
            {
                if (string.Equals(files[i], u.Path, StringComparison.OrdinalIgnoreCase)) { idx = i; break; }
            }
            ShowCurrent();
        }

        private void CleanTrash()
        {
            string trash = Path.Combine(root, "_已删除");
            if (!Directory.Exists(trash)) { MessageBox.Show("暂存区是空的。", "提示"); return; }
            var items = Directory.GetFiles(trash);
            if (items.Length == 0) { MessageBox.Show("暂存区是空的。", "提示"); return; }

            long total = 0;
            foreach (var f in items) { try { total += new FileInfo(f).Length; } catch { } }

            var r = MessageBox.Show(
                string.Format("暂存区有 {0} 个文件，共 {1:N1} MB。\r\n\r\n要把它们全部删掉吗？（会移入回收站）",
                    items.Length, total / 1048576.0),
                "清理暂存区", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (r != DialogResult.Yes) return;

            int ok = 0;
            foreach (var f in items)
            {
                try { Recycle.Delete(f); ok++; }
                catch (Exception ex) { LogErr("trash " + f + " :: " + ex.Message); }
            }
            MessageBox.Show(string.Format("已处理 {0} 个文件。", ok), "完成");
        }

        // ---------------- 旋转 ----------------
        private void DoRotate(int deg)
        {
            if (files.Count == 0) return;
            string p = files[idx];
            if (!File.Exists(p)) return;

            string ext = Path.GetExtension(p).ToLowerInvariant();
            string note;

            if (ext == ".jpg" || ext == ".jpeg")
            {
                int cur = Exif.GetOrientation(p);
                int nv = Exif.Compose(cur, deg);
                string r = Exif.SetOrientation(p, nv);

                if (r == "patched" || r == "added" || r == "new")
                {
                    note = "✔ 无损旋转（写入 EXIF 方向标记，未重编码）";
                }
                else
                {
                    AddVirtual(p, deg);
                    note = "⚠ EXIF 写入失败，改为记录式旋转（仅本程序内生效）";
                    LogErr("exif " + p + " :: " + r);
                }
            }
            else if (ext == ".png" || ext == ".bmp" || ext == ".tif" || ext == ".tiff")
            {
                if (PhysicalRotate(p, deg))
                {
                    if (virtualRot.ContainsKey(p)) { virtualRot.Remove(p); SaveState(); }
                    note = "✔ 已旋转保存（无损格式，无画质损失）";
                }
                else
                {
                    AddVirtual(p, deg);
                    note = "⚠ 保存失败，改为记录式旋转（仅本程序内生效）";
                }
            }
            else
            {
                AddVirtual(p, deg);
                note = "⚠ 已记录旋转（" + ext + " 无法写入，仅本程序内生效）";
            }

            DropCache(p);
            ShowCurrent();
            lblMeta.Text = lblMeta.Text + "   |   " + note;
        }

        private void AddVirtual(string p, int deg)
        {
            int v = virtualRot.ContainsKey(p) ? virtualRot[p] : 0;
            int nv = ((v + deg) % 360 + 360) % 360;
            if (nv == 0) virtualRot.Remove(p); else virtualRot[p] = nv;
            SaveState();
        }

        private static bool PhysicalRotate(string path, int deg)
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            string tmp = path + ".rotating.tmp";
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
                {
                    var dec = BitmapDecoder.Create(fs, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                    var tb = new TransformedBitmap(dec.Frames[0], new System.Windows.Media.RotateTransform(deg));
                    tb.Freeze();

                    BitmapEncoder enc;
                    if (ext == ".png") enc = new PngBitmapEncoder();
                    else if (ext == ".bmp") enc = new BmpBitmapEncoder();
                    else enc = new TiffBitmapEncoder();

                    bool saved = false;
                    for (int attempt = 0; attempt < 2 && !saved; attempt++)
                    {
                        enc.Frames.Clear();
                        try { enc.Frames.Add(BitmapFrame.Create(tb)); }
                        catch { enc.Frames.Add(BitmapFrame.Create(tb, null, null, null)); }
                        using (var ofs = new FileStream(tmp, FileMode.Create, FileAccess.Write))
                        {
                            try { enc.Save(ofs); saved = true; }
                            catch { saved = false; }
                        }
                    }
                    if (!saved) throw new Exception("编码失败");
                }
                File.Copy(tmp, path, true);
                File.Delete(tmp);
                return true;
            }
            catch
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                return false;
            }
        }

        // ---------------- 预览 ----------------
        private Bitmap GetPreview(string path)
        {
            if (cache.ContainsKey(path)) return cache[path];

            Bitmap bmp = null;
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    var bi = new BitmapImage();
                    bi.BeginInit();
                    bi.StreamSource = fs;
                    bi.CacheOption = BitmapCacheOption.OnLoad;
                    bi.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                    try { bi.DecodePixelWidth = 1600; }
                    catch { }
                    bi.EndInit();
                    bi.Freeze();
                    bmp = ToGdi(bi);
                }
            }
            catch
            {
                try
                {
                    using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    {
                        var bi = new BitmapImage();
                        bi.BeginInit();
                        bi.StreamSource = fs;
                        bi.CacheOption = BitmapCacheOption.OnLoad;
                        bi.EndInit();
                        bmp = ToGdi(bi);
                    }
                }
                catch { return null; }
            }

            if (bmp == null) return null;

            try
            {
                string ext = Path.GetExtension(path).ToLowerInvariant();
                int o = 1;
                if (ext == ".jpg" || ext == ".jpeg") o = Exif.GetOrientation(path);
                if (o > 1) bmp.RotateFlip(Exif.OrientationFlip(o));

                if (virtualRot.ContainsKey(path))
                {
                    int vr = ((virtualRot[path] % 360) + 360) % 360;
                    if (vr == 90) bmp.RotateFlip(RotateFlipType.Rotate90FlipNone);
                    else if (vr == 180) bmp.RotateFlip(RotateFlipType.Rotate180FlipNone);
                    else if (vr == 270) bmp.RotateFlip(RotateFlipType.Rotate270FlipNone);
                }
            }
            catch { }

            cache[path] = bmp;
            cacheOrder.Add(path);
            while (cacheOrder.Count > 6)
            {
                string old = cacheOrder[0];
                cacheOrder.RemoveAt(0);
                if (cache.ContainsKey(old) && !ReferenceEquals(cache[old], currentBitmap))
                {
                    try { cache[old].Dispose(); } catch { }
                    cache.Remove(old);
                }
            }
            return bmp;
        }

        private static Bitmap ToGdi(BitmapSource src)
        {
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(src));
            using (var ms = new MemoryStream())
            {
                enc.Save(ms);
                ms.Position = 0;
                using (var tmp = Image.FromStream(ms))
                {
                    return new Bitmap(tmp);
                }
            }
        }

        private void DropCache(string p)
        {
            if (cache.ContainsKey(p))
            {
                try { cache[p].Dispose(); } catch { }
                cache.Remove(p);
                cacheOrder.Remove(p);
            }
        }

        private void DisposeCache()
        {
            foreach (var b in cache.Values) { try { b.Dispose(); } catch { } }
            cache.Clear();
            cacheOrder.Clear();
        }

        // ---------------- 持久化 ----------------
        private void SaveState()
        {
            try
            {
                var sb = new StringBuilder();
                sb.AppendLine("root=" + root);
                foreach (var kv in decided) sb.AppendLine("d\t" + kv.Value + "\t" + kv.Key);
                foreach (var kv in virtualRot) sb.AppendLine("r\t" + kv.Value + "\t" + kv.Key);
                File.WriteAllText(stateFile, sb.ToString(), Encoding.UTF8);
            }
            catch (Exception ex) { LogErr("save-state :: " + ex.Message); }
        }

        private void LoadState()
        {
            decided.Clear();
            virtualRot.Clear();
            if (!File.Exists(stateFile)) return;
            try
            {
                foreach (var line in File.ReadAllLines(stateFile, Encoding.UTF8))
                {
                    if (line.StartsWith("root="))
                    {
                        string r = line.Substring(5);
                        if (!string.Equals(r, root, StringComparison.OrdinalIgnoreCase)) return;
                        continue;
                    }
                    var parts = line.Split('\t');
                    if (parts.Length == 3 && parts[0] == "d") decided[parts[2]] = parts[1];
                    else if (parts.Length == 3 && parts[0] == "r")
                    {
                        int v;
                        if (int.TryParse(parts[1], out v)) virtualRot[parts[2]] = v;
                    }
                }
            }
            catch (Exception ex) { LogErr("load-state :: " + ex.Message); }
        }

        private void AppendLog(string action, string path)
        {
            try
            {
                File.AppendAllText(logFile,
                    string.Format("{0:yyyy-MM-dd HH:mm:ss},\"{1}\",\"{2}\"\r\n", DateTime.Now, action, path),
                    new UTF8Encoding(true));
            }
            catch { }
        }

        private void LogErr(string msg)
        {
            try
            {
                File.AppendAllText(errFile,
                    string.Format("[{0:yyyy-MM-dd HH:mm:ss}] {1}\r\n", DateTime.Now, msg),
                    new UTF8Encoding(true));
            }
            catch { }
        }
    }
}
