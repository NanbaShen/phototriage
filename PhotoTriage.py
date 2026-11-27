#!/usr/bin/env python
"""PhotoTriage 启动入口（源码运行用）。"""

import os
import sys

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "src"))

from phototriage.app import main  # noqa: E402

if __name__ == "__main__":
    main()
