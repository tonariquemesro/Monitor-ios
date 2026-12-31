"""Finge ser o PC para testar o app do iPad no simulador: envia um video de teste e mede as confirmacoes."""
import json, socket, struct, subprocess, sys, threading, time

segundos = int(sys.argv[1]) if len(sys.argv) > 1 else 15
for _ in range(60):
    try:
        s = socket.create_connection(("127.0.0.1", 27500), 2)
        break
    except OSError:
        time.sleep(1)
else:
    raise SystemExit("o app nao abriu a porta 27500")
s.settimeout(30)
f = s.makefile("rb")


def receber():
    n, tipo = struct.unpack("<IB", f.read(5))
    return tipo, f.read(n - 1)


tipo, d = receber()
assert tipo == 0x10, tipo
print("iPad:", json.loads(d), flush=True)
confirmados, pedidos, saude = [0], [0], [0, 0, 0]  # saude: mostrados, falhas, recuperacoes


def ouvir():
    try:
        while True:
            t, d = receber()
            if t == 0x14:
                saude[:] = [a + b for a, b in zip(saude, struct.unpack("<HHH", d))]
            confirmados[0] += t == 0x11
            pedidos[0] += t == 0x13
    except (OSError, struct.error, ValueError):
        pass


threading.Thread(target=ouvir, daemon=True).start()
L, A, FPS = 1376, 1032, 60
p = subprocess.Popen(
    f"ffmpeg -loglevel error -re -f lavfi -i testsrc2=s={L}x{A}:r={FPS}:d={segundos} -pix_fmt yuv420p -c:v libx265 "
    "-preset ultrafast -tune zerolatency -x265-params log-level=error:keyint=600 -f flv -flvflags no_duration_filesize pipe:1".split(),
    stdout=subprocess.PIPE)
v = p.stdout
v.read(13)
seq, config, chave = 0, None, None


def enviar(m):
    s.sendall(struct.pack("<I", len(m)) + m)


while len(cab := v.read(11)) == 11:
    n = int.from_bytes(cab[1:4], "big")
    d = v.read(n + 4)[:n]
    if cab[0] != 9 or not d[0] & 0x80:
        continue
    pt = d[0] & 15
    if pt == 0:
        config = m = struct.pack("<BHHH", 1, L, A, FPS) + d[5:]
    elif pt in (1, 3):
        m = struct.pack("<BBI", 2, int((d[0] >> 4) & 7 == 1), seq) + d[8 if pt == 1 else 5:]
        chave = chave or m
        seq += 1
    else:
        continue
    enviar(m)
time.sleep(2)
print(f"enviados {seq}, confirmados {confirmados[0]}, pedidos de quadro completo {pedidos[0]}, mostrados {saude[0]}, falhas {saude[1]}, recuperacoes {saude[2]}")
if seq == 0 or confirmados[0] != seq or pedidos[0] or saude[1] or saude[2] or saude[0] < seq / 10:
    raise SystemExit("FALHOU")

# Quadros estragados: o app tem de confirmar todos, pedir um quadro completo e voltar a mostrar imagem.
for _ in range(20):
    enviar(struct.pack("<BBI", 2, 0, seq) + struct.pack(">I", 500) + b"\x02\x01" + b"\xa5" * 498)
    seq += 1
    time.sleep(.02)
time.sleep(2)
print(f"depois do estrago: confirmados {confirmados[0]} de {seq}, pedidos {pedidos[0]}, falhas {saude[1]}, recuperacoes {saude[2]}")
antes = saude[0]
enviar(config)
enviar(chave[:2] + struct.pack("<I", seq) + chave[6:])
seq += 1
time.sleep(2.5)
print(f"depois do quadro completo: confirmados {confirmados[0]} de {seq}, mostrados {saude[0] - antes}")
if confirmados[0] != seq or not pedidos[0] or saude[0] <= antes:
    raise SystemExit("FALHOU")
print("PASSOU")
