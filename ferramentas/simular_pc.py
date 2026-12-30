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
confirmados, pedidos = [0], [0]


def ouvir():
    try:
        while True:
            t, _ = receber()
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
seq = 0
while len(cab := v.read(11)) == 11:
    n = int.from_bytes(cab[1:4], "big")
    d = v.read(n + 4)[:n]
    if cab[0] != 9 or not d[0] & 0x80:
        continue
    pt = d[0] & 15
    if pt == 0:
        m = struct.pack("<BHHH", 1, L, A, FPS) + d[5:]
    elif pt in (1, 3):
        m = struct.pack("<BBI", 2, int((d[0] >> 4) & 7 == 1), seq) + d[8 if pt == 1 else 5:]
        seq += 1
    else:
        continue
    s.sendall(struct.pack("<I", len(m)) + m)
time.sleep(1)
print(f"enviados {seq}, confirmados {confirmados[0]}, pedidos de quadro completo {pedidos[0]}")
if seq == 0 or confirmados[0] != seq or pedidos[0]:
    raise SystemExit("FALHOU")
