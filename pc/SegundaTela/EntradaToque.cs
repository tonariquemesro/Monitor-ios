using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace SegundaTela;

/// Transforma os dedos e o Apple Pencil do iPad em toque e caneta nativos do Windows.
sealed unsafe class EntradaToque : IDisposable
{
    [StructLayout(LayoutKind.Explicit, Size = 152)]
    struct PONTEIRO
    {
        [FieldOffset(0)] public uint tipo;
        // POINTER_INFO
        [FieldOffset(8)] public uint pointerType;
        [FieldOffset(12)] public uint pointerId;
        [FieldOffset(20)] public uint pointerFlags;
        [FieldOffset(40)] public int x;
        [FieldOffset(44)] public int y;
        // POINTER_TOUCH_INFO e POINTER_PEN_INFO comecam aqui
        [FieldOffset(104)] public uint flags;
        [FieldOffset(108)] public uint mascara;
        [FieldOffset(112)] public int areaEsq;      // na caneta: pressao
        [FieldOffset(116)] public int areaTopo;     // na caneta: rotacao
        [FieldOffset(120)] public int areaDir;      // na caneta: inclinacao X
        [FieldOffset(124)] public int areaBaixo;    // na caneta: inclinacao Y
        [FieldOffset(144)] public uint orientacao;
        [FieldOffset(148)] public uint pressao;
    }

    [DllImport("user32", SetLastError = true)] static extern nint CreateSyntheticPointerDevice(int tipo, uint max, int retorno);
    [DllImport("user32", SetLastError = true)] static extern bool InjectSyntheticPointerInput(nint d, PONTEIRO* p, uint n);
    [DllImport("user32")] static extern void DestroySyntheticPointerDevice(nint d);

    const uint TOQUE = 2, CANETA = 3;
    const uint ALCANCE = 2, CONTATO = 4, DESCEU = 0x10000, MOVEU = 0x20000, SUBIU = 0x40000;
    const int MaxDedos = 10;

    struct Contato { public int X, Y, Pressao, IncX, IncY; public uint Flags; public bool Caneta; }

    readonly nint _toque = CreateSyntheticPointerDevice(2, MaxDedos, 1), _caneta = CreateSyntheticPointerDevice(3, 1, 1);
    readonly Dictionary<byte, Contato> _ativos = [];
    readonly object _trava = new();
    readonly Timer _manter;
    bool _avisou;

    public Monitor? Alvo { get; set; }

    // O Windows cancela um contato parado que nao e reenviado, entao o temporizador o renova.
    public EntradaToque() => _manter = new Timer(_ => { lock (_trava) if (_ativos.Count > 0) Injetar(); }, null, 40, 40);

    public void Receber(ReadOnlySpan<byte> d)
    {
        if (Alvo is not { } m || d.Length < 1 || d.Length != 1 + d[0] * 12) return;
        lock (_trava)
        {
            for (int i = 0; i < d[0]; i++)
            {
                var t = d.Slice(1 + i * 12, 12);
                byte id = t[0], fase = t[1];
                bool existe = _ativos.TryGetValue(id, out var c);
                if (fase == 0 && !existe && _ativos.Count >= MaxDedos) continue;
                if (fase != 0 && !existe) continue;
                c.Caneta = t[2] == 1;
                c.X = m.X + Math.Min(m.Largura - 1, BinaryPrimitives.ReadUInt16LittleEndian(t[3..]) * m.Largura / 65536);
                c.Y = m.Y + Math.Min(m.Altura - 1, BinaryPrimitives.ReadUInt16LittleEndian(t[5..]) * m.Altura / 65536);
                c.Pressao = BinaryPrimitives.ReadUInt16LittleEndian(t[7..]);
                c.IncX = (sbyte)t[9];
                c.IncY = (sbyte)t[10];
                c.Flags = fase switch { 0 => ALCANCE | CONTATO | DESCEU, 1 => ALCANCE | CONTATO | MOVEU, _ => SUBIU };
                _ativos[id] = c;
            }
            Injetar();
        }
    }

    public void SoltarTudo()
    {
        lock (_trava)
        {
            if (_ativos.Count == 0) return;
            foreach (var id in _ativos.Keys.ToList()) _ativos[id] = _ativos[id] with { Flags = SUBIU };
            Injetar();
        }
    }

    void Injetar()
    {
        PONTEIRO* dedos = stackalloc PONTEIRO[MaxDedos];
        uint n = 0;
        foreach (var (id, c) in _ativos)
        {
            PONTEIRO p = default;
            p.pointerId = id;
            p.pointerFlags = c.Flags;
            p.x = c.X;
            p.y = c.Y;
            if (c.Caneta)
            {
                p.tipo = p.pointerType = CANETA;
                p.mascara = 1 | 4 | 8; // pressao, inclinacao X e Y
                p.areaEsq = Math.Clamp(c.Pressao, 0, 1024);
                p.areaDir = Math.Clamp(c.IncX, -90, 90);
                p.areaBaixo = Math.Clamp(c.IncY, -90, 90);
                Enviar(_caneta, &p, 1);
            }
            else if (n < MaxDedos)
            {
                p.tipo = p.pointerType = TOQUE;
                p.mascara = 1; // area de contato
                p.areaEsq = c.X - 4; p.areaTopo = c.Y - 4; p.areaDir = c.X + 4; p.areaBaixo = c.Y + 4;
                dedos[n++] = p;
            }
        }
        if (n > 0) Enviar(_toque, dedos, n);
        foreach (var id in _ativos.Keys.ToList())
        {
            if ((_ativos[id].Flags & SUBIU) != 0) _ativos.Remove(id);
            else _ativos[id] = _ativos[id] with { Flags = ALCANCE | CONTATO | MOVEU };
        }
    }

    void Enviar(nint dispositivo, PONTEIRO* p, uint n)
    {
        if (InjectSyntheticPointerInput(dispositivo, p, n) || _avisou) return;
        _avisou = true;
        Registro.Escrever($"O Windows recusou o toque (erro {Marshal.GetLastWin32Error()})");
    }

    public void Dispose()
    {
        _manter.Dispose();
        SoltarTudo();
        if (_toque != 0) DestroySyntheticPointerDevice(_toque);
        if (_caneta != 0) DestroySyntheticPointerDevice(_caneta);
    }
}
