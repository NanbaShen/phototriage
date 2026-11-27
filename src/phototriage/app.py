"""照片审阅的主界面。"""

from __future__ import annotations

import json
import os
import sys
import tkinter as tk
from tkinter import filedialog, messagebox

from PIL import Image, ImageOps, ImageTk

from . import exif_rotate
from .recycle import send_to_recycle_bin
from .state import ReviewState

try:  # HEIC / HEIF 支持是可选的
    from pillow_heif import register_heif_opener

    register_heif_opener()
    HEIF_AVAILABLE = True
except Exception:  # pragma: no cover
    HEIF_AVAILABLE = False


IMAGE_EXTS = {
    ".jpg", ".jpeg", ".png", ".gif", ".webp",
    ".heic", ".heif", ".bmp", ".tif", ".tiff",
}

# 这些格式用 Pillow 物理旋转即可，压缩本身无损
LOSSLESS_REWRITE = {".png", ".bmp", ".tif", ".tiff"}

BG = "#16181d"
PANEL = "#1c1f25"
CANVAS_BG = "#0e0f12"
FG = "#e6e8ec"
MUTED = "#8b93a1"
BLUE = "#3478c8"
GREEN = "#388e60"
RED = "#be4848"
GRAY = "#3c424e"
DARK = "#32363e"


def _data_dir() -> str:
    """state.json 放在程序所在目录，绿色免安装。"""
    if getattr(sys, "frozen", False):
        return os.path.dirname(sys.executable)
    return os.path.abspath(os.getcwd())


def _make_button(parent, text, command, color, width=None):
    btn = tk.Button(
        parent,
        text=text,
        command=command,
        bg=color,
        fg="white",
        activebackground=color,
        activeforeground="white",
        relief="flat",
        bd=0,
        padx=14,
        pady=6,
        font=("Microsoft YaHei UI", 10, "bold"),
        cursor="hand2",
    )
    if width:
        btn.configure(width=width)
    return btn


class PhotoTriageApp(tk.Tk):
    def __init__(self, root_dir: str | None = None):
        super().__init__()
        self.title("照片审阅")
        self.geometry("1240x880")
        self.minsize(920, 640)
        self.configure(bg=BG)

        self.root_dir = root_dir or ""
        self.files: list[str] = []
        self.index = 0
        self.current_image: Image.Image | None = None
        self._photo = None
        self._render_job = None

        self.state = ReviewState(os.path.join(_data_dir(), "state.json"))
        self.log_path = os.path.join(_data_dir(), "decisions.csv")
        self._cache: dict[str, Image.Image] = {}
        self._cache_order: list[str] = []
        self._undo: list[dict] = []

        self._build_ui()
        self._bind_keys()

        if self.root_dir and os.path.isdir(self.root_dir):
            self.reload()
            self.show_current()
        else:
            self.after(120, self.open_folder)

    # ------------------------------------------------------------------ UI
    def _build_ui(self) -> None:
        top = tk.Frame(self, bg=PANEL, height=48)
        top.pack(side="top", fill="x")
        top.pack_propagate(False)

        _make_button(top, "打开文件夹…", self.open_folder, BLUE).pack(side="left", padx=(10, 6), pady=9)
        _make_button(top, "清理暂存", self.clean_trash, GRAY).pack(side="left", padx=6, pady=9)

        self.lbl_root = tk.Label(top, text="", bg=PANEL, fg=MUTED,
                                 font=("Microsoft YaHei UI", 9), anchor="w")
        self.lbl_root.pack(side="left", fill="x", expand=True, padx=(12, 12))

        self.canvas = tk.Canvas(self, bg=CANVAS_BG, highlightthickness=0, bd=0)
        self.canvas.pack(side="top", fill="both", expand=True)
        self.canvas.bind("<Configure>", self._on_canvas_resize)

        self.lbl_empty = tk.Label(self.canvas, text="", bg=CANVAS_BG, fg="#78808c",
                                  font=("Microsoft YaHei UI", 12))
        self._empty_window = None

        info = tk.Frame(self, bg=PANEL, height=76)
        info.pack(side="top", fill="x")
        info.pack_propagate(False)

        self.lbl_name = tk.Label(info, text="", bg=PANEL, fg=FG, anchor="w",
                                 font=("Microsoft YaHei UI", 11, "bold"))
        self.lbl_name.pack(side="top", fill="x", padx=14, pady=(8, 0))
        self.lbl_meta = tk.Label(info, text="", bg=PANEL, fg=MUTED, anchor="w",
                                 font=("Microsoft YaHei UI", 9))
        self.lbl_meta.pack(side="top", fill="x", padx=14)
        self.lbl_stats = tk.Label(info, text="", bg=PANEL, fg="#b4becd", anchor="e",
                                  justify="right", font=("Microsoft YaHei UI", 9))
        self.lbl_stats.place(relx=1.0, rely=0.5, x=-14, anchor="e")

        bottom = tk.Frame(self, bg="#181b20", height=62)
        bottom.pack(side="bottom", fill="x")
        bottom.pack_propagate(False)

        _make_button(bottom, "← 上一张", self.move_prev, GRAY).pack(side="left", padx=(14, 4), pady=10)
        _make_button(bottom, "下一张 →", self.move_next, GRAY).pack(side="left", padx=4, pady=10)
        _make_button(bottom, "保留  (空格)", self.keep, GREEN).pack(side="left", padx=4, pady=10)
        _make_button(bottom, "删除  (Del)", self.delete, RED).pack(side="left", padx=4, pady=10)
        _make_button(bottom, "撤销  (Ctrl+Z)", self.undo, "#5a5a6e").pack(side="left", padx=4, pady=10)
        _make_button(bottom, "⟲ 左转 (Q)", lambda: self.rotate(-90), "#46608c").pack(side="left", padx=(16, 4), pady=10)
        _make_button(bottom, "⟳ 右转 (E)", lambda: self.rotate(90), "#46608c").pack(side="left", padx=4, pady=10)
        _make_button(bottom, "退出", self.destroy, DARK).pack(side="right", padx=(4, 14), pady=10)

    def _bind_keys(self) -> None:
        self.bind("<Left>", lambda e: self.move_prev())
        self.bind("<Right>", lambda e: self.move_next())
        self.bind("<Prior>", lambda e: self.move_prev())
        self.bind("<Next>", lambda e: self.move_next())
        self.bind("<space>", lambda e: self.keep())
        self.bind("<Delete>", lambda e: self.delete())
        self.bind("<Control-z>", lambda e: self.undo())
        self.bind("<Escape>", lambda e: self.destroy())
        self.bind("q", lambda e: self.rotate(-90))
        self.bind("Q", lambda e: self.rotate(-90))
        self.bind("e", lambda e: self.rotate(90))
        self.bind("E", lambda e: self.rotate(90))
        self.bind("d", lambda e: self.delete())
        self.bind("D", lambda e: self.delete())

    # ------------------------------------------------------------- 文件列表
    def open_folder(self) -> None:
        initial = self.root_dir if os.path.isdir(self.root_dir) else None
        path = filedialog.askdirectory(title="选择要审阅的图片文件夹", initialdir=initial)
        if not path:
            return
        self.root_dir = path
        self.state.decisions.clear()
        self.state.rotations.clear()
        self._cache.clear()
        self._cache_order.clear()
        self._undo.clear()
        self.reload()
        self.show_current()

    def reload(self) -> None:
        self.files = []
        if self.root_dir and os.path.isdir(self.root_dir):
            for dirpath, dirnames, filenames in os.walk(self.root_dir):
                dirnames[:] = [d for d in dirnames if d not in ("_已删除", "._已删除")]
                for name in filenames:
                    if os.path.splitext(name)[1].lower() in IMAGE_EXTS:
                        self.files.append(os.path.join(dirpath, name))
        self.files.sort(key=str.lower)
        self.state.load(self.root_dir)

        self.index = 0
        for i, path in enumerate(self.files):
            if path not in self.state.decisions:
                self.index = i
                break

        self.lbl_root.configure(text="根目录：" + (self.root_dir or "未选择"))
        self._update_stats()

    def _update_stats(self) -> None:
        keep = sum(1 for v in self.state.decisions.values() if v == "keep")
        delete = sum(1 for v in self.state.decisions.values() if v == "delete")
        self.lbl_stats.configure(
            text="共 %d 张\n已保留 %d    已删除 %d" % (len(self.files), keep, delete)
        )

    # --------------------------------------------------------------- 显示
    def show_current(self) -> None:
        if not self.files:
            self.lbl_name.configure(text="没有可审阅的图片")
            self.lbl_meta.configure(text="点左上角「打开文件夹…」换一个目录")
            self._show_empty("空")
            return

        self.index = max(0, min(self.index, len(self.files) - 1))
        path = self.files[self.index]
        rel = os.path.relpath(path, self.root_dir) if self.root_dir else path
        title = "[%d/%d]  %s" % (self.index + 1, len(self.files), rel)

        if not os.path.exists(path):
            self.current_image = None
            self._show_empty("这张已经删除（在 _已删除 文件夹里可以找回）")
            self.lbl_name.configure(text=title)
            self.lbl_meta.configure(text=path)
            return

        self._show_empty("载入中…")
        self.update_idletasks()

        img = self._load_image(path)
        ext = os.path.splitext(path)[1].lower()
        if img is None:
            self.current_image = None
            if ext in (".heic", ".heif") and not HEIF_AVAILABLE:
                self._show_empty("此版本不含 HEIC 解码器（32 位版不支持 HEIC），请改用 64 位版查看")
            else:
                self._show_empty("无法预览此格式（缺少解码器），仍可选择保留或删除")
        else:
            self.current_image = img
            self._show_empty("")
            self._render()

        size = os.path.getsize(path)
        mtime = os.path.getmtime(path)
        import datetime

        meta = "%s   |   %.1f MB   |   %s   |   %s" % (
            "%dx%d" % img.size if img else "尺寸未知",
            size / 1048576.0,
            datetime.datetime.fromtimestamp(mtime).strftime("%Y-%m-%d %H:%M"),
            os.path.splitext(path)[1].lower(),
        )
        if not HEIF_AVAILABLE and os.path.splitext(path)[1].lower() in (".heic", ".heif"):
            meta += "   |   未安装 pillow-heif"

        mark = ""
        if path in self.state.decisions:
            mark = "   ← 已标记：保留" if self.state.decisions[path] == "keep" else "   ← 已标记：删除"
        if path in self.state.rotations:
            mark += "   ⟳ 待应用 %d°（仅本程序内）" % self.state.rotations[path]

        self.lbl_name.configure(text=title + mark)
        self.lbl_meta.configure(text=meta)
        self._update_stats()

    def _show_empty(self, text: str) -> None:
        self.canvas.delete("all")
        if not text:
            if self._empty_window is not None:
                self.canvas.delete(self._empty_window)
                self._empty_window = None
            return
        self._empty_window = self.canvas.create_text(
            max(10, self.canvas.winfo_width() // 2),
            max(10, self.canvas.winfo_height() // 2),
            text=text, fill="#78808c", font=("Microsoft YaHei UI", 12),
        )

    def _on_canvas_resize(self, event) -> None:
        if self._render_job:
            self.after_cancel(self._render_job)
        self._render_job = self.after(120, self._render)

    def _render(self) -> None:
        self._render_job = None
        cw = self.canvas.winfo_width()
        ch = self.canvas.winfo_height()
        if cw < 20 or ch < 20:
            return
        self.canvas.delete("all")
        self._empty_window = None
        if self.current_image is None:
            return
        img = self.current_image.copy()
        img.thumbnail((cw - 8, ch - 8), Image.LANCZOS)
        self._photo = ImageTk.PhotoImage(img)
        self.canvas.create_image(cw // 2, ch // 2, image=self._photo, anchor="center")

    def _load_image(self, path: str) -> Image.Image | None:
        if path in self._cache:
            self._cache_order.remove(path)
            self._cache_order.append(path)
            return self._cache[path]

        try:
            with Image.open(path) as raw:
                raw.load()
                img = ImageOps.exif_transpose(raw)
                if img.mode not in ("RGB", "RGBA"):
                    img = img.convert("RGB")
                rotation = self.state.rotations.get(path, 0)
                if rotation:
                    img = img.rotate(-rotation, expand=True)
        except Exception:
            return None

        self._cache[path] = img
        self._cache_order.append(path)
        while len(self._cache_order) > 6:
            old = self._cache_order.pop(0)
            self._cache.pop(old, None)
        return img

    def _drop_cache(self, path: str) -> None:
        self._cache.pop(path, None)
        if path in self._cache_order:
            self._cache_order.remove(path)

    # --------------------------------------------------------------- 操作
    def move_next(self) -> None:
        if self.index < len(self.files) - 1:
            self.index += 1
            self.show_current()
        else:
            messagebox.showinfo("提示", "已经是最后一张了。")

    def move_prev(self) -> None:
        if self.index > 0:
            self.index -= 1
            self.show_current()

    def keep(self) -> None:
        if not self.files:
            return
        path = self.files[self.index]
        self.state.decisions[path] = "keep"
        self._undo.append({"path": path, "action": "keep", "trash": None})
        self._log("keep", path)
        self.state.save(self.root_dir)
        self.move_next()

    def delete(self) -> None:
        if not self.files:
            return
        path = self.files[self.index]
        if not os.path.exists(path):
            self.move_next()
            return

        trash = os.path.join(self.root_dir, "_已删除")
        try:
            os.makedirs(trash, exist_ok=True)
            target = os.path.join(trash, os.path.basename(path))
            n = 1
            stem, ext = os.path.splitext(os.path.basename(path))
            while os.path.exists(target):
                target = os.path.join(trash, "%s_%d%s" % (stem, n, ext))
                n += 1
            os.replace(path, target)

            self.state.decisions[path] = "delete"
            self._undo.append({"path": path, "action": "delete", "trash": target})
            self._log("delete", path)
            self.state.save(self.root_dir)
            self.move_next()
        except Exception as exc:
            messagebox.showerror("错误", "删除失败：\n%s" % exc)

    def undo(self) -> None:
        if not self._undo:
            messagebox.showinfo("提示", "没有可撤销的操作。")
            return
        item = self._undo.pop()
        if item["action"] == "delete" and item["trash"] and os.path.exists(item["trash"]):
            try:
                os.replace(item["trash"], item["path"])
            except Exception as exc:
                messagebox.showerror("错误", "恢复失败：\n%s" % exc)
        self.state.decisions.pop(item["path"], None)
        self.state.save(self.root_dir)
        for i, path in enumerate(self.files):
            if path == item["path"]:
                self.index = i
                break
        self.show_current()

    def rotate(self, degrees: int) -> None:
        if not self.files:
            return
        path = self.files[self.index]
        if not os.path.exists(path):
            return

        ext = os.path.splitext(path)[1].lower()
        if ext in (".jpg", ".jpeg"):
            note = self._rotate_jpeg(path, degrees)
        elif ext in LOSSLESS_REWRITE:
            note = self._rotate_physical(path, degrees)
        else:
            self._add_virtual(path, degrees)
            note = "⚠ 已记录旋转（%s 无法写入，仅本程序内生效）" % ext

        self._drop_cache(path)
        self.show_current()
        self.lbl_meta.configure(text=self.lbl_meta.cget("text") + "   |   " + note)

    def _rotate_jpeg(self, path: str, degrees: int) -> str:
        if not exif_rotate.available():
            self._add_virtual(path, degrees)
            return "⚠ 未安装 piexif，改为记录式旋转"

        current = exif_rotate.read_orientation(path)
        new_value = exif_rotate.compose(current, degrees)
        result = exif_rotate.write_orientation(path, new_value)
        if result in ("patched", "added"):
            if path in self.state.rotations:
                self.state.rotations.pop(path, None)
                self.state.save(self.root_dir)
            self._log("rotate-lossless", path)
            return "✔ 无损旋转（EXIF 方向标记，未重编码）"
        self._add_virtual(path, degrees)
        return "⚠ EXIF 写入失败，改为记录式旋转"

    def _rotate_physical(self, path: str, degrees: int) -> str:
        try:
            with Image.open(path) as raw:
                raw.load()
                img = ImageOps.exif_transpose(raw)
                img = img.rotate(-degrees, expand=True)
                fmt = Image.registered_extensions()[os.path.splitext(path)[1].lower()]
                tmp = path + ".rotating.tmp"
                img.save(tmp, format=fmt)
            os.replace(tmp, path)
            if path in self.state.rotations:
                self.state.rotations.pop(path, None)
                self.state.save(self.root_dir)
            self._log("rotate-physical", path)
            return "✔ 已旋转保存（无损格式，无画质损失）"
        except Exception as exc:
            tmp = path + ".rotating.tmp"
            if os.path.exists(tmp):
                try:
                    os.remove(tmp)
                except OSError:
                    pass
            self._add_virtual(path, degrees)
            return "⚠ 保存失败（%s），改为记录式旋转" % exc

    def _add_virtual(self, path: str, degrees: int) -> None:
        value = (self.state.rotations.get(path, 0) + degrees) % 360
        if value:
            self.state.rotations[path] = value
        else:
            self.state.rotations.pop(path, None)
        self.state.save(self.root_dir)

    def clean_trash(self) -> None:
        trash = os.path.join(self.root_dir, "_已删除") if self.root_dir else ""
        if not trash or not os.path.isdir(trash):
            messagebox.showinfo("提示", "暂存区是空的。")
            return
        items = [os.path.join(trash, n) for n in os.listdir(trash)]
        items = [p for p in items if os.path.isfile(p)]
        if not items:
            messagebox.showinfo("提示", "暂存区是空的。")
            return

        total = sum(os.path.getsize(p) for p in items) / 1048576.0
        if not messagebox.askyesno(
            "清理暂存区",
            "暂存区有 %d 个文件，共 %.1f MB。\n\n全部送进回收站吗？" % (len(items), total),
        ):
            return

        ok = 0
        for path in items:
            try:
                send_to_recycle_bin(path)
                ok += 1
            except OSError:
                pass
        messagebox.showinfo("完成", "已处理 %d 个文件。" % ok)

    def _log(self, action: str, path: str) -> None:
        import datetime

        try:
            with open(self.log_path, "a", encoding="utf-8-sig") as fh:
                fh.write('%s,"%s","%s"\r\n' % (
                    datetime.datetime.now().strftime("%Y-%m-%d %H:%M:%S"), action, path))
        except Exception:
            pass


def _selftest(argv: list[str]) -> None:
    """把运行环境与依赖情况写进 selftest.txt，便于排查打包问题。"""
    import platform

    lines = []
    lines.append("PhotoTriage self-test")
    lines.append("time      : %s" % __import__("datetime").datetime.now().isoformat(" ", "seconds"))
    lines.append("python    : %s (%s)" % (platform.python_version(), platform.architecture()[0]))
    lines.append("executable: %s" % sys.executable)
    lines.append("frozen    : %s" % getattr(sys, "frozen", False))
    lines.append("Pillow    : %s" % Image.__version__)
    lines.append("HEIF      : %s" % HEIF_AVAILABLE)
    try:
        import piexif

        lines.append("piexif    : %s" % piexif.VERSION)
    except Exception as exc:  # noqa: BLE001
        lines.append("piexif    : 不可用 (%s)" % exc)

    target = argv[1] if len(argv) > 1 else None
    if target and os.path.exists(target):
        try:
            with Image.open(target) as img:
                img.load()
                lines.append("sample    : %s -> %s %s" % (os.path.basename(target), img.size, img.mode))
        except Exception as exc:  # noqa: BLE001
            lines.append("sample    : 打开失败 (%s)" % exc)

    out = os.path.join(os.path.dirname(sys.executable), "selftest.txt")
    try:
        with open(out, "w", encoding="utf-8-sig") as fh:
            fh.write("\r\n".join(lines))
    except Exception:
        pass


def _last_root() -> str | None:
    """读取上次审阅的根目录，实现"打开即用"。"""
    path = os.path.join(_data_dir(), "state.json")
    try:
        with open(path, "r", encoding="utf-8") as fh:
            root = json.load(fh).get("root")
        if root and os.path.isdir(root):
            return root
    except Exception:
        pass
    return None


def main(argv: list[str] | None = None) -> None:
    argv = list(sys.argv[1:] if argv is None else argv)

    if argv and argv[0] == "--selftest":
        _selftest(argv)
        return

    if os.name == "nt":
        try:
            import ctypes

            ctypes.windll.shcore.SetProcessDpiAwareness(1)
        except Exception:
            pass

    root = argv[0] if argv else os.environ.get("PHOTOTRIAGE_ROOT")
    if not root:
        root = _last_root()
    PhotoTriageApp(root).mainloop()
