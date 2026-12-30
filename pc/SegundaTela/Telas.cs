using System.Runtime.InteropServices;

namespace SegundaTela;

enum Posicao { Direita, Esquerda, Acima, Abaixo }

/// Um monitor ativo, com os indices que o ffmpeg usa para captura-lo.
record Monitor(string Nome, int Adaptador, int Saida, uint Fabricante, int X, int Y, int Largura, int Altura)
{
    public bool Principal => X == 0 && Y == 0;
}

static class Telas
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DISPLAY_DEVICE
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public int dmFields, dmPositionX, dmPositionY, dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
        public int dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }

    [DllImport("user32", CharSet = CharSet.Unicode)] static extern bool EnumDisplayDevicesW(string? d, int i, ref DISPLAY_DEVICE dd, int f);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern bool EnumDisplaySettingsExW(string d, int modo, ref DEVMODE dm, int f);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int ChangeDisplaySettingsExW(string? d, ref DEVMODE dm, nint h, int f, nint l);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int ChangeDisplaySettingsExW(string? d, nint dm, nint h, int f, nint l);
    [DllImport("dxgi")] static extern int CreateDXGIFactory1(in Guid riid, out nint fabrica);

    const int DM_POSITION = 0x20, DM_BPP = 0x40000, DM_W = 0x80000, DM_H = 0x100000, DM_HZ = 0x400000;
    const int CDS_UPDATEREGISTRY = 1, CDS_NORESET = 0x10000000;

    static DEVMODE NovoModo() => new() { dmSize = (short)Marshal.SizeOf<DEVMODE>() };

    /// Quantos aparelhos podem ser tela ao mesmo tempo, cada um com o seu monitor virtual.
    public const int Vagas = 2;

    record Pedido(int Largura, int Altura, int Hz, int Escala, Posicao Posicao);

    static readonly SemaphoreSlim Vez = new(1);
    static readonly Pedido?[] Pedidos = new Pedido?[Vagas];
    /// Avisa que a tela desta vaga mudou de lugar ou de tamanho por causa de outra.
    public static event Action<int>? AoMover;

    public static bool VirtualInstalado
    {
        get
        {
            for (int i = 0; ; i++)
            {
                var d = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
                if (!EnumDisplayDevicesW(null, i, ref d, 0)) return false;
                if (d.DeviceID.Contains("MttVDD", StringComparison.OrdinalIgnoreCase)) return true;
            }
        }
    }

    public static int Frequencia(string nome)
    {
        var dm = NovoModo();
        return EnumDisplaySettingsExW(nome, -1, ref dm, 0) ? dm.dmDisplayFrequency : 0;
    }

    /// Liga o monitor virtual da vaga no modo mais proximo do pedido e devolve o monitor pronto para captura.
    public static async Task<Monitor?> LigarVirtualAsync(int vaga, int largura, int altura, int hz, int escala, Posicao pos, CancellationToken ct)
    {
        if (!VirtualInstalado) return null;
        await Vez.WaitAsync(ct);
        try
        {
            Pedidos[vaga] = new(largura, altura, hz, escala, pos);
            if (Ligacoes.Virtuais().Count <= vaga && DriverVirtual.CadastrarVagas(Vagas)) await EsperarVirtuaisAsync(vaga + 1, ct);
            if (!await AtivarAsync(ct) || NomeDe(vaga) is not { } nome) return null;
            if (!TemModo(nome, largura, altura, hz) && DriverVirtual.CadastrarModo(largura, altura))
            {
                // O driver recria os monitores, que podem voltar com outros nomes.
                await EsperarVirtuaisAsync(vaga + 1, ct);
                for (int i = 0; i < 20; i++)
                {
                    if (await AtivarAsync(ct) && NomeDe(vaga) is { } n && TemModo(n, largura, altura, hz)) break;
                    await Task.Delay(250, ct);
                }
            }
            await ArrumarAsync(vaga, ct);
            nome = NomeDe(vaga);
            if (nome is null) return null;
            AjustarEscala(nome, escala);
            return Listar().FirstOrDefault(m => m.Nome == nome);
        }
        finally { Vez.Release(); }
    }

    static string? NomeDe(int vaga) => Ligacoes.Virtuais() is var v && vaga < v.Count ? v[vaga].Nome : null;

    static async Task EsperarVirtuaisAsync(int quantos, CancellationToken ct)
    {
        await Task.Delay(1000, ct); // os antigos ainda aparecem por um instante
        for (int i = 0; i < 40 && Ligacoes.Virtuais().Count < quantos; i++) await Task.Delay(250, ct);
    }

    /// Deixa ligados so os monitores virtuais pedidos, sem mexer nos de verdade.
    static async Task<bool> AtivarAsync(CancellationToken ct)
    {
        bool Certo() => Ligacoes.Virtuais() is var v && !Ligacoes.Duplicando()
            && Enumerable.Range(0, Vagas).All(i => (i < v.Count && v[i].Nome != null) == (Pedidos[i] != null));
        for (int i = 0; i < 6; i++)
        {
            if (Certo()) return true;
            int r = Ligacoes.Aplicar(n => Pedidos[n] != null);
            if (r != 0) Registro.Escrever($"Ligar monitores virtuais: retorno {r}");
            for (int j = 0; j < 10 && !Certo(); j++) await Task.Delay(100, ct);
        }
        return Certo();
    }

    /// Poe os monitores virtuais em fila a partir das telas de verdade, na ordem das vagas.
    static async Task ArrumarAsync(int minha, CancellationToken ct)
    {
        var virtuais = Ligacoes.Virtuais();
        var nomes = virtuais.Select(v => v.Nome).ToHashSet();
        var ocupado = Listar().Where(m => !nomes.Contains(m.Nome)).ToList();
        var p = ocupado.FirstOrDefault(m => m.Principal) ?? ocupado.FirstOrDefault();
        var mudou = new List<int>();
        for (int i = 0; i < Vagas && i < virtuais.Count; i++)
        {
            if (Pedidos[i] is not { } ped || virtuais[i].Nome is not { } nome || EscolherModo(nome, ped.Largura, ped.Altura, ped.Hz) is not { } dm) continue;
            if (p != null)
                (dm.dmPositionX, dm.dmPositionY) = ped.Posicao switch
                {
                    Posicao.Esquerda => (ocupado.Min(m => m.X) - dm.dmPelsWidth, p.Y),
                    Posicao.Acima => (p.X, ocupado.Min(m => m.Y) - dm.dmPelsHeight),
                    Posicao.Abaixo => (p.X, ocupado.Max(m => m.Y + m.Altura)),
                    _ => (ocupado.Max(m => m.X + m.Largura), p.Y),
                };
            ocupado.Add(new(nome, 0, 0, 0, dm.dmPositionX, dm.dmPositionY, dm.dmPelsWidth, dm.dmPelsHeight));

            var agora = NovoModo();
            if (EnumDisplaySettingsExW(nome, -1, ref agora, 0) && agora.dmPelsWidth == dm.dmPelsWidth && agora.dmPelsHeight == dm.dmPelsHeight
                && agora.dmDisplayFrequency == dm.dmDisplayFrequency && agora.dmPositionX == dm.dmPositionX && agora.dmPositionY == dm.dmPositionY) continue;
            dm.dmFields = DM_POSITION | DM_BPP | DM_W | DM_H | DM_HZ;
            int r = ChangeDisplaySettingsExW(nome, ref dm, 0, CDS_UPDATEREGISTRY | CDS_NORESET, 0);
            Registro.Escrever($"Monitor virtual {i + 1} ({nome}): {dm.dmPelsWidth}x{dm.dmPelsHeight}@{dm.dmDisplayFrequency} em {dm.dmPositionX},{dm.dmPositionY} (retorno {r})");
            mudou.Add(i);
        }
        if (mudou.Count == 0) return;
        int r2 = ChangeDisplaySettingsExW(null, 0, 0, 0, 0);
        if (r2 != 0) Registro.Escrever($"Aplicar a posicao das telas: retorno {r2}");
        for (int i = 0; i < 30; i++)
        {
            await Task.Delay(150, ct);
            var l = Listar();
            if (mudou.All(v => l.Any(m => m.Nome == virtuais[v].Nome && ocupado.Any(o => o.Nome == m.Nome && o.Largura == m.Largura && o.Altura == m.Altura)))) break;
        }
        foreach (int v in mudou.Where(v => v != minha)) AoMover?.Invoke(v);
    }

    /// Desliga o monitor desta vaga e aproxima o que sobrar.
    public static void Liberar(int vaga)
    {
        Vez.Wait();
        try
        {
            if (Pedidos[vaga] is null) return;
            Pedidos[vaga] = null;
            AtivarAsync(default).GetAwaiter().GetResult();
            Registro.Escrever($"Monitor virtual {vaga + 1} desligado");
            if (Pedidos.Any(p => p != null)) ArrumarAsync(-1, default).GetAwaiter().GetResult();
        }
        finally { Vez.Release(); }
    }

    public static void DesligarTudo()
    {
        if (!Vez.Wait(3000)) return;
        try
        {
            Array.Clear(Pedidos);
            if (Ligacoes.Duplicando() || Ligacoes.Virtuais().Any(v => v.Nome != null)) AtivarAsync(default).GetAwaiter().GetResult();
        }
        finally { Vez.Release(); }
    }

    [DllImport("user32")] static extern int GetDisplayConfigBufferSizes(uint f, out uint np, out uint nm);
    [DllImport("user32")] static extern int QueryDisplayConfig(uint f, ref uint np, byte[] p, ref uint nm, byte[] m, nint t);
    [DllImport("user32")] static extern int DisplayConfigGetDeviceInfo(byte[] pedido);
    [DllImport("user32")] static extern int DisplayConfigSetDeviceInfo(byte[] pedido);

    static readonly int[] Escalas = [100, 125, 150, 175, 200, 225, 250, 300, 350, 400, 450, 500];

    /// Muda a escala (tamanho dos textos) de uma tela para a maior permitida que nao passe do pedido.
    /// Usa os pedidos -3 e -4, os mesmos das Configuracoes do Windows; nao sao documentados, entao falha aqui so mantem a escala.
    public static void AjustarEscala(string nome, int porcento)
    {
        const uint SoAtivas = 2;
        const int TamCaminho = 72, TamModo = 64;
        if (GetDisplayConfigBufferSizes(SoAtivas, out uint np, out uint nm) != 0) return;
        var caminhos = new byte[np * TamCaminho];
        if (QueryDisplayConfig(SoAtivas, ref np, caminhos, ref nm, new byte[nm * TamModo], 0) != 0) return;
        for (int i = 0; i < np; i++)
        {
            byte[] Pedido(int tipo, int tamanho)
            {
                var b = new byte[tamanho];
                BitConverter.TryWriteBytes(b, tipo);
                BitConverter.TryWriteBytes(b.AsSpan(4), tamanho);
                caminhos.AsSpan(i * TamCaminho, 12).CopyTo(b.AsSpan(8)); // adaptador e origem
                return b;
            }
            var n = Pedido(1, 84);
            if (DisplayConfigGetDeviceInfo(n) != 0 || System.Text.Encoding.Unicode.GetString(n, 20, 64).TrimEnd('\0') != nome) continue;
            var e = Pedido(-3, 32);
            if (DisplayConfigGetDeviceInfo(e) != 0) return;
            int min = BitConverter.ToInt32(e, 20), atual = BitConverter.ToInt32(e, 24), max = BitConverter.ToInt32(e, 28);
            int ultimo = Math.Min(max - min, Escalas.Length - 1);
            if (min > 0 || ultimo < 0) return;
            int alvo = Math.Max(0, Array.FindLastIndex(Escalas, ultimo, v => v <= porcento));
            int r = 0;
            if (alvo != atual - min)
            {
                var s = Pedido(-4, 24);
                BitConverter.TryWriteBytes(s.AsSpan(20), alvo + min);
                r = DisplayConfigSetDeviceInfo(s);
            }
            Registro.Escrever($"Escala de {nome}: {Escalas[alvo]}% (maximo {Escalas[ultimo]}%, retorno {r})");
            return;
        }
    }

    static bool TemModo(string nome, int largura, int altura, int hz) =>
        EscolherModo(nome, largura, altura, hz) is { } m && m.dmPelsWidth == largura && m.dmPelsHeight == altura && m.dmDisplayFrequency == hz;

    static DEVMODE? EscolherModo(string nome, int largura, int altura, int hz)
    {
        DEVMODE? melhor = null;
        double menor = double.MaxValue;
        for (int i = 0; ; i++)
        {
            var dm = NovoModo();
            if (!EnumDisplaySettingsExW(nome, i, ref dm, 0)) break;
            if (dm.dmBitsPerPel != 32 || dm.dmPelsHeight == 0) continue;
            double custo = Math.Abs(dm.dmPelsWidth - largura) + Math.Abs(dm.dmPelsHeight - altura)
                         + 20000 * Math.Abs((double)dm.dmPelsWidth / dm.dmPelsHeight - (double)largura / altura)
                         + 4 * Math.Abs(dm.dmDisplayFrequency - hz);
            if (custo < menor) { menor = custo; melhor = dm; }
        }
        return melhor;
    }

    /// Percorre os adaptadores na mesma ordem que o ffmpeg (IDXGIFactory::EnumAdapters).
    public static unsafe List<Monitor> Listar()
    {
        var lista = new List<Monitor>();
        var iid = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
        if (CreateDXGIFactory1(iid, out nint f) < 0) return lista;
        byte* descA = stackalloc byte[320];
        byte* descO = stackalloc byte[128];
        for (int a = 0; ; a++)
        {
            nint ad;
            if (((delegate* unmanaged<nint, uint, nint*, int>)Metodo(f, 7))(f, (uint)a, &ad) < 0) break;
            ((delegate* unmanaged<nint, byte*, int>)Metodo(ad, 8))(ad, descA);
            uint fabricante = *(uint*)(descA + 256);
            for (int o = 0; ; o++)
            {
                nint sa;
                if (((delegate* unmanaged<nint, uint, nint*, int>)Metodo(ad, 7))(ad, (uint)o, &sa) < 0) break;
                if (((delegate* unmanaged<nint, byte*, int>)Metodo(sa, 7))(sa, descO) >= 0)
                {
                    int* r = (int*)(descO + 64);
                    if (r[4] != 0)
                        lista.Add(new(new string((char*)descO), a, o, fabricante, r[0], r[1], r[2] - r[0], r[3] - r[1]));
                }
                Marshal.Release(sa);
            }
            Marshal.Release(ad);
        }
        Marshal.Release(f);
        return lista;
    }

    static unsafe nint Metodo(nint objeto, int indice) => (*(nint**)objeto)[indice];
}
