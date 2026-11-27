"""审阅进度的持久化。"""

from __future__ import annotations

import json
import os


class ReviewState:
    """保存已处理清单和记录式旋转，支持断点续审。"""

    def __init__(self, path: str):
        self.path = path
        self.decisions: dict[str, str] = {}
        self.rotations: dict[str, int] = {}

    def load(self, root: str) -> None:
        self.decisions = {}
        self.rotations = {}
        if not os.path.exists(self.path):
            return
        try:
            with open(self.path, "r", encoding="utf-8") as fh:
                data = json.load(fh)
        except Exception:
            return
        if os.path.normcase(data.get("root", "")) != os.path.normcase(root):
            return
        self.decisions = dict(data.get("decisions", {}))
        self.rotations = {k: int(v) for k, v in data.get("rotations", {}).items()}

    def save(self, root: str) -> None:
        payload = {
            "root": root,
            "decisions": self.decisions,
            "rotations": self.rotations,
        }
        try:
            tmp = self.path + ".tmp"
            with open(tmp, "w", encoding="utf-8") as fh:
                json.dump(payload, fh, ensure_ascii=False, indent=2)
            os.replace(tmp, self.path)
        except Exception:
            pass
