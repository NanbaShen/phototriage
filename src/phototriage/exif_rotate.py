"""JPEG 无损旋转。

只改写 EXIF 的 Orientation 标签（2 字节），不重新编码图像数据，
因此画质零损失、文件大小几乎不变。底层用 piexif 完成 APP1 段的
解析与重建。
"""

from __future__ import annotations

import os

try:
    import piexif
except ImportError:  # pragma: no cover - 依赖缺失时降级
    piexif = None

# 在显示方向的基础上再做一次旋转，得到新的 Orientation 值
_CW90 = {1: 6, 2: 5, 3: 8, 4: 7, 5: 4, 6: 3, 7: 2, 8: 1}
_CCW90 = {1: 8, 2: 7, 3: 6, 4: 5, 5: 2, 6: 1, 7: 4, 8: 3}
_R180 = {1: 3, 2: 4, 3: 1, 4: 2, 5: 7, 6: 8, 7: 5, 8: 6}

ORIENTATION_TAG = 274  # EXIF Orientation


def compose(current: int, degrees: int) -> int:
    """把一次旋转叠加到现有方向上，返回新的 Orientation 值（1-8）。"""
    if current < 1 or current > 8:
        current = 1
    d = degrees % 360
    if d == 90:
        return _CW90[current]
    if d == 180:
        return _R180[current]
    if d == 270:
        return _CCW90[current]
    return current


def available() -> bool:
    return piexif is not None


def read_orientation(path: str) -> int:
    """读取方向标记；读不到或非法值时返回 1。"""
    if piexif is None:
        return 1
    try:
        exif = piexif.load(path)
        value = int(exif.get("0th", {}).get(ORIENTATION_TAG, 1))
        return value if 1 <= value <= 8 else 1
    except Exception:
        return 1


def has_exif(path: str) -> bool:
    if piexif is None:
        return False
    try:
        exif = piexif.load(path)
        return bool(exif.get("0th")) or bool(exif.get("Exif"))
    except Exception:
        return False


def write_orientation(path: str, value: int) -> str:
    """把方向写进文件，返回 patched / added / error:...。

    patched 表示原本就有该标签，added 表示新建了 EXIF 段。
    """
    if piexif is None:
        return "error: 未安装 piexif"
    if value < 1 or value > 8:
        return "error: 非法方向值"

    try:
        try:
            exif = piexif.load(path)
        except Exception:
            exif = {"0th": {}, "Exif": {}, "GPS": {}, "1st": {}, "thumbnail": None}

        zero = exif.setdefault("0th", {})
        existed = ORIENTATION_TAG in zero
        zero[ORIENTATION_TAG] = int(value)

        data = piexif.dump(exif)
        piexif.insert(data, path)
    except Exception as exc:  # noqa: BLE001
        return "error: %s" % exc

    if read_orientation(path) != value:
        return "error: 写入后校验失败"
    return "patched" if existed else "added"


def strip_orientation(path: str) -> str:
    """把方向重置为 1（用于已经物理旋转过的文件）。"""
    return write_orientation(path, 1)


def is_jpeg(path: str) -> bool:
    return os.path.splitext(path)[1].lower() in (".jpg", ".jpeg")
