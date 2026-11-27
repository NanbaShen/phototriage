"""exif_rotate 的自检脚本。

用法：
    python tests/test_exif.py [某个 JPEG 路径]

不给路径时只验证方向映射表。
"""

import os
import shutil
import sys
import tempfile

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "src"))

from phototriage import exif_rotate as ex  # noqa: E402


def check_tables() -> bool:
    cw = [ex.compose(i, 90) for i in range(1, 9)]
    ccw = [ex.compose(i, 270) for i in range(1, 9)]
    r180 = [ex.compose(i, 180) for i in range(1, 9)]
    ok = True

    if cw != [6, 5, 8, 7, 4, 3, 2, 1]:
        print("右转映射错误:", cw)
        ok = False
    if ccw != [8, 7, 6, 5, 2, 1, 4, 3]:
        print("左转映射错误:", ccw)
        ok = False
    if r180 != [3, 4, 1, 2, 7, 8, 5, 6]:
        print("180 映射错误:", r180)
        ok = False

    for start in range(1, 9):
        value = start
        for _ in range(4):
            value = ex.compose(value, 90)
        if value != start:
            print("四连转未还原:", start, "->", value)
            ok = False

    print("方向映射表:", "OK" if ok else "FAIL")
    return ok


def check_file(path: str) -> bool:
    if not os.path.exists(path):
        print("文件不存在:", path)
        return False

    tmpdir = tempfile.mkdtemp(prefix="pt_exif_")
    dst = os.path.join(tmpdir, os.path.basename(path))
    shutil.copy2(path, dst)

    before_size = os.path.getsize(dst)
    before_orient = ex.read_orientation(dst)
    before_has = ex.has_exif(dst)

    new_value = ex.compose(before_orient, 90)
    result = ex.write_orientation(dst, new_value)
    after_orient = ex.read_orientation(dst)
    after_size = os.path.getsize(dst)

    from PIL import Image

    try:
        with Image.open(dst) as img:
            img.load()
            size = img.size
        decode_ok = True
    except Exception as exc:  # noqa: BLE001
        size = str(exc)
        decode_ok = False

    print("文件      :", os.path.basename(path))
    print("写入结果  :", result)
    print("方向      :", before_orient, "->", new_value, "(实际", after_orient, ")")
    print("原本有EXIF:", before_has)
    print("大小      :", before_size, "->", after_size, "差", after_size - before_size)
    print("解码      :", "OK" if decode_ok else "FAIL", size)
    shutil.rmtree(tmpdir, ignore_errors=True)

    return result in ("patched", "added") and after_orient == new_value and decode_ok


def main() -> int:
    ok = check_tables()
    if len(sys.argv) > 1:
        ok = check_file(sys.argv[1]) and ok
    print("总体:", "通过" if ok else "失败")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
