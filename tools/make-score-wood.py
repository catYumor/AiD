"""从 neo 安装版的局内比分皮肤里裁出「只有木板 + 钉子」的 300x105 背景。

来源（neo 3.0.5，D:\\neo-bpsys-wpf\\Resources\\bpui）：
  scoreSur.png 300x105：左侧粉色色带 x=0..109，木纹 x=110..299（撕边 + 钉子在最右）
  scoreHun.png 300x105：木纹 x=0..191（撕边 + 钉子在最左），右侧蓝色色带 x=192..299

左侧得分牌用 scoreSur 的木纹（钉子朝右 = 内侧），
右侧得分牌用 scoreHun 的木纹（钉子朝左 = 内侧），两块牌子镜像对称。
输出直接覆盖 D:\\workspace\\esports-director\\Resources\\overlay\\bpui\\scoreSur.png / scoreHun.png，
尺寸仍是自检要求的 300x105。
"""
from PIL import Image

NEO = r"D:\neo-bpsys-wpf\Resources\bpui"
OUT = r"D:\workspace\esports-director\Resources\overlay\bpui"
PREVIEW = r"D:\workspace\esports-director\artifacts\score-wood-default"

sur = Image.open(f"{NEO}\\scoreSur.png").convert("RGBA")
hun = Image.open(f"{NEO}\\scoreHun.png").convert("RGBA")
print("neo sur", sur.size, "hun", hun.size)

# 左侧牌：取木纹段（去掉粉色带），保持钉子在右
sur_wood = sur.crop((110, 0, 300, 105)).resize((300, 105), Image.LANCZOS)
# 右侧牌：取木纹段（去掉蓝色带），保持钉子在左
hun_wood = hun.crop((0, 0, 192, 105)).resize((300, 105), Image.LANCZOS)

sur_wood.save(f"{OUT}\\scoreSur.png")
hun_wood.save(f"{OUT}\\scoreHun.png")
print("saved 300x105 wood-only backgrounds")

import os
os.makedirs(PREVIEW, exist_ok=True)
sur_wood.save(f"{PREVIEW}\\scoreSur-wood-300x105.png")
hun_wood.save(f"{PREVIEW}\\scoreHun-wood-300x105.png")

# 3x 并排预览
scale = 3
pad = 14
w, h = 300 * scale, 105 * scale
out = Image.new("RGBA", (w + pad * 2, h * 2 + pad * 3), (32, 34, 40, 255))
out.paste(sur_wood.resize((w, h), Image.LANCZOS), (pad, pad))
out.paste(hun_wood.resize((w, h), Image.LANCZOS), (pad, pad * 2 + h))
out.save(f"{PREVIEW}\\score-wood-pair-3x.png")
print("preview", f"{PREVIEW}\\score-wood-pair-3x.png")
