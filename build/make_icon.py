"""生成应用图标 assets/icon.ico（开发时运行一次即可）。"""

import os
from PIL import Image, ImageDraw

SIZE = 256
img = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0))
d = ImageDraw.Draw(img)

# 圆角底板
d.rounded_rectangle([8, 8, SIZE - 8, SIZE - 8], radius=48, fill=(52, 120, 200, 255))

# 相框
d.rounded_rectangle([48, 68, SIZE - 48, SIZE - 68], radius=12, outline=(255, 255, 255, 255), width=10)

# 太阳
d.ellipse([72, 92, 116, 136], fill=(255, 214, 102, 255))

# 山
d.polygon([(66, 196), (126, 128), (176, 196)], fill=(255, 255, 255, 255))
d.polygon([(140, 196), (186, 148), (226, 196)], fill=(214, 228, 245, 255))

out = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "assets", "icon.ico")
out = os.path.abspath(out)
os.makedirs(os.path.dirname(out), exist_ok=True)
img.save(out, sizes=[(256, 256), (128, 128), (64, 64), (48, 48), (32, 32), (16, 16)])
print("已生成", out)
