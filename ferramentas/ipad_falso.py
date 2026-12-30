"""Finge ser o app do iPad para testar o programa do PC sem o aparelho.

Uso: python ipad_falso.py [--segundos 10] [--salvar video.hevc] [--largura 2752 --altura 2064 --hz 120] [--toque]
Depois, em outro terminal: SegundaTela.exe --teste --tcp 127.0.0.1:27500
"""
import argparse, json, socket, struct, time

a = argparse.ArgumentParser()
a.add_argument("--porta", type=int, default=27500)
a.add_argument("--segundos", type=float, default=10)
a.add_argument("--salvar")
a.add_argument("--largura", type=int, default=2752)
a.add_argument("--altura", type=int, default=2064)
a.add_argument("--hz", type=int, default=120)
a.add_argument("--toque", action="store_true", help="arrasta um dedo pela tela")
o = a.parse_args()


def montar(tipo, dados=b""):
    return struct.pack("<IB", len(dados) + 1, tipo) + dados


def ler(s, n):
    b = bytearray(n)
    v = memoryview(b)
    while n:
        r = s.recv_into(v, n)
        if not r:
            raise EOFError
        v, n = v[r:], n - r
    return bytes(b)


def nals_config(h):
    saida, i = b"", 23
    for _ in range(h[22]):
        n, i = struct.unpack(">H", h[i + 1:i + 3])[0], i + 3
        for _ in range(n):
            t = struct.unpack(">H", h[i:i + 2])[0]
            saida += b"\0\0\0\1" + h[i + 2:i + 2 + t]
            i += 2 + t
    return saida


def anexo_b(d):
    saida, i = [], 0
    while i < len(d):
        t = struct.unpack(">I", d[i:i + 4])[0]
        assert 0 < t <= len(d) - i - 4, "NAL com tamanho invalido"
        saida.append(b"\0\0\0\1" + d[i + 4:i + 4 + t])
        i += 4 + t
    return b"".join(saida)


srv = socket.create_server(("127.0.0.1", o.porta))
srv.settimeout(40)
s, _ = srv.accept()
s.settimeout(15)
s.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
s.sendall(montar(0x10, json.dumps(dict(nome="iPad falso", largura=o.largura, altura=o.altura, hz=o.hz, versao="teste")).encode()))
arq = open(o.salvar, "wb") if o.salvar else None
chegadas, tamanhos, bytes_, configs, chaves, esperado, inicio = [], [], 0, 0, 0, 0, None
try:
    while inicio is None or time.perf_counter() - inicio < o.segundos:
        n, tipo = struct.unpack("<IB", ler(s, 5))
        d = ler(s, n - 1)
        if tipo == 1:
            configs += 1
            print("config: %dx%d @ %d" % struct.unpack("<HHH", d[:6]), flush=True)
            if arq:
                arq.write(nals_config(d[6:]))
        elif tipo == 2:
            agora = time.perf_counter()
            if inicio is None:
                inicio = agora
                s.settimeout(3)
            seq = struct.unpack("<I", d[1:5])[0]
            assert seq == esperado, f"quadro fora de ordem: {seq}, esperava {esperado}"
            esperado += 1
            chaves += d[0]
            chegadas.append(agora)
            tamanhos.append(n)
            bytes_ += n
            if arq:
                arq.write(anexo_b(d[5:]))
            s.sendall(montar(0x11, d[1:5]))
            if o.toque and 60 <= seq <= 180:
                fase = 0 if seq == 60 else 2 if seq == 180 else 1
                x = int(20000 + (seq - 60) * 150)
                s.sendall(montar(0x12, struct.pack("<BBBBHHHbbB", 1, 0, fase, 0, x, 30000, 512, 0, 0, 0)))
except EOFError:
    print("o PC encerrou a conexao")
except TimeoutError:
    print("a tela parou de mudar")
if len(chegadas) > 2:
    dur = chegadas[-1] - chegadas[0]
    difs = sorted((b - a) * 1000 for a, b in zip(chegadas, chegadas[1:]))
    print(f"{len(chegadas)} quadros em {dur:.2f} s = {(len(chegadas) - 1) / dur:.1f} fps | {bytes_ * 8 / dur / 1e6:.1f} Mbps")
    print(f"intervalo entre quadros: mediana {difs[len(difs) // 2]:.2f} ms, p99 {difs[int(len(difs) * .99)]:.2f} ms, maior {difs[-1]:.2f} ms")
    print("maior quadro", max(tamanhos), "bytes | ultimos quadros:", tamanhos[-12:])
    print(f"configs {configs}, quadros completos {chaves}")
else:
    raise SystemExit("nenhum video recebido")
