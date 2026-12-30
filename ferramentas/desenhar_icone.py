"""Desenha o icone do app em ipad/Imagens.xcassets. Para usar outra imagem, troque icone.png por um PNG 1024x1024 sem transparencia."""
import json, pathlib
from PIL import Image, ImageDraw, ImageFilter

L, F = 1024, 4  # lado final e fator de suavizacao
n = L * F


def degrade(tam, a, b):
    # diagonal, do canto superior esquerdo ao inferior direito
    g = Image.linear_gradient("L").resize((tam * 2, tam * 2)).rotate(45, resample=Image.BICUBIC)
    m = tam // 2
    return Image.composite(Image.new("RGB", (tam, tam), b), Image.new("RGB", (tam, tam), a), g.crop((m, m, m + tam, m + tam)))


def ret(d, x, y, w, h, r, cor):
    d.rounded_rectangle([v * F for v in (x, y, x + w, y + h)], r * F, fill=cor)


img = degrade(n, (24, 34, 74), (8, 12, 30))
d = ImageDraw.Draw(img)

# Monitor do PC, atras
ret(d, 332, 640, 104, 120, 0, (150, 166, 206))
ret(d, 254, 736, 260, 44, 22, (150, 166, 206))
ret(d, 138, 226, 640, 436, 52, (226, 233, 250))
ret(d, 174, 262, 568, 364, 24, (36, 50, 98))

# Sombra do aparelho sobre o monitor
s = Image.new("L", (n, n), 0)
ret(ImageDraw.Draw(s), 452, 452, 446, 320, 60, 190)
img.paste((4, 7, 20), mask=s.filter(ImageFilter.GaussianBlur(26 * F)))
d = ImageDraw.Draw(img)

# Aparelho deitado, na frente, com a tela acesa
ret(d, 450, 430, 446, 320, 60, (255, 255, 255))
tela = degrade(n, (38, 208, 255), (72, 92, 255))
m = Image.new("L", (n, n), 0)
ret(ImageDraw.Draw(m), 482, 462, 382, 256, 32, 255)
# degrade concentrado na area da tela
area = degrade(400 * F, (46, 220, 255), (74, 84, 255))
tela.paste(area, (473 * F, 390 * F))
img.paste(tela, mask=m)

pasta = pathlib.Path(__file__).parent.parent / "ipad/Imagens.xcassets"
icone = pasta / "AppIcon.appiconset"
icone.mkdir(parents=True, exist_ok=True)
info = {"author": "xcode", "version": 1}
img.resize((L, L), Image.LANCZOS).save(icone / "icone.png", optimize=True)
(pasta / "Contents.json").write_text(json.dumps({"info": info}, indent=2) + "\n")
(icone / "Contents.json").write_text(json.dumps(
    {"images": [{"filename": "icone.png", "idiom": "universal", "platform": "ios", "size": "1024x1024"}], "info": info}, indent=2) + "\n")
