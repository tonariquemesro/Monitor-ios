"""Desenha o icone do app (ipad/Imagens.xcassets) e do programa do PC (pc/SegundaTela/icone.ico).

Para usar outra imagem no app, troque icone.png por um PNG 1024x1024 sem transparencia."""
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

raiz = pathlib.Path(__file__).parent.parent
pasta = raiz / "ipad/Imagens.xcassets"
icone = pasta / "AppIcon.appiconset"
icone.mkdir(parents=True, exist_ok=True)
info = {"author": "xcode", "version": 1}
final = img.resize((L, L), Image.LANCZOS)
final.save(icone / "icone.png", optimize=True)

# O iPhone arredonda os cantos sozinho; no Windows eles precisam vir arredondados.
# O desenho e aproximado porque o icone do Windows chega a 16 pixels.
m = Image.new("L", (n, n), 0)
ImageDraw.Draw(m).rounded_rectangle([0, 0, n - 1, n - 1], 190 * F, fill=255)
z = 76  # corta a borda vazia
pc = final.crop((z, z, L - z, L - z)).resize((L, L), Image.LANCZOS).convert("RGBA")
pc.putalpha(m.resize((L, L), Image.LANCZOS))
tamanhos = (16, 20, 24, 32, 40, 48, 64, 128, 256)
pc.save(raiz / "pc/SegundaTela/icone.ico", sizes=[(t, t) for t in tamanhos])
(pasta / "Contents.json").write_text(json.dumps({"info": info}, indent=2) + "\n")
(icone / "Contents.json").write_text(json.dumps(
    {"images": [{"filename": "icone.png", "idiom": "universal", "platform": "ios", "size": "1024x1024"}], "info": info}, indent=2) + "\n")
