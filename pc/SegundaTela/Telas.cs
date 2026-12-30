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
    [DllImport("user32")] static extern int SetDisplayConfig(int np, nint p, int nm, nint m, int flags);
    [DllImport("dxgi")] static extern int CreateDXGIFactory1(in Guid riid, out nint fabrica);

    const int DM_POSITION = 0x20, DM_BPP = 0x40000, DM_W = 0x80000, DM_H = 0x100000, DM_HZ = 0x400000;
    const int CDS_UPDATEREGISTRY = 1, CDS_NORESET = 0x10000000;
    const int SDC_APPLY = 0x80, SDC_TOPOLOGY_EXTEND = 4;
    const int ATIVO = 1;

    static DEVMODE NovoModo() => new() { dmSize = (short)Marshal.SizeOf<DEVMODE>() };

    static DISPLAY_DEVICE? AcharVirtual()
    {
        for (int i = 0; ; i++)
        {
            var d = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
            if (!EnumDisplayDevicesW(null, i, ref d, 0)) return null;
            if (d.DeviceID.Contains("MttVDD", StringComparison.OrdinalIgnoreCase)) return d;
        }
    }

    public static bool VirtualInstalado => AcharVirtual() != null;

    public static int Frequencia(string nome)
    {
        var dm = NovoModo();
        return EnumDisplaySettingsExW(nome, -1, ref dm, 0) ? dm.dmDisplayFrequency : 0;
    }

    /// Liga o monitor virtual no modo mais proximo do pedido e devolve o monitor pronto para captura.
    public static async Task<Monitor?> LigarVirtualAsync(int largura, int altura, int hz, Posicao pos, CancellationToken ct)
    {
        if (AcharVirtual() is not { } v) return null;
        if (!TemModo(v.DeviceName, largura, altura, hz) && DriverVirtual.CadastrarModo(largura, altura))
        {
            // O driver recria o monitor, que pode voltar com outro nome.
            for (int i = 0; i < 40; i++)
            {
                await Task.Delay(250, ct);
                if (AcharVirtual() is { } novo && TemModo(novo.DeviceName, largura, altura, hz)) break;
            }
            if (AcharVirtual() is not { } recriado) return null;
            v = recriado;
        }

        if (Listar().All(m => m.Nome != v.DeviceName))
        {
            // O Windows recusa ligar um monitor desligado com ChangeDisplaySettingsEx; estender a area de trabalho funciona.
            int e = SetDisplayConfig(0, 0, 0, 0, SDC_APPLY | SDC_TOPOLOGY_EXTEND);
            for (int i = 0; i < 20 && Listar().All(m => m.Nome != v.DeviceName); i++) await Task.Delay(150, ct);
            Registro.Escrever($"Area de trabalho estendida (retorno {e})");
        }
        var modo = EscolherModo(v.DeviceName, largura, altura, hz);
        if (modo is null) return null;

        var dm = modo.Value;
        var outros = Listar().Where(m => m.Nome != v.DeviceName).ToList();
        if (outros.Count > 0)
        {
            var p = outros.FirstOrDefault(m => m.Principal) ?? outros[0];
            (dm.dmPositionX, dm.dmPositionY) = pos switch
            {
                Posicao.Esquerda => (outros.Min(m => m.X) - dm.dmPelsWidth, p.Y),
                Posicao.Acima => (p.X, outros.Min(m => m.Y) - dm.dmPelsHeight),
                Posicao.Abaixo => (p.X, outros.Max(m => m.Y + m.Altura)),
                _ => (outros.Max(m => m.X + m.Largura), p.Y),
            };
        }
        dm.dmFields = DM_POSITION | DM_BPP | DM_W | DM_H | DM_HZ;
        int r = ChangeDisplaySettingsExW(v.DeviceName, ref dm, 0, CDS_UPDATEREGISTRY | CDS_NORESET, 0);
        int r2 = ChangeDisplaySettingsExW(null, 0, 0, 0, 0);
        Registro.Escrever($"Monitor virtual {v.DeviceName}: {dm.dmPelsWidth}x{dm.dmPelsHeight}@{dm.dmDisplayFrequency} (retorno {r}/{r2})");

        for (int i = 0; i < 30; i++)
        {
            await Task.Delay(150, ct);
            if (Listar().FirstOrDefault(m => m.Nome == v.DeviceName) is { } pronto && pronto.Largura == dm.dmPelsWidth) return pronto;
        }
        return Listar().FirstOrDefault(m => m.Nome == v.DeviceName);
    }

    public static void DesligarVirtual()
    {
        if (AcharVirtual() is not { } v || (v.StateFlags & ATIVO) == 0) return;
        if (Listar().All(m => m.Nome == v.DeviceName)) return; // nunca apaga a unica tela
        var dm = NovoModo();
        dm.dmFields = DM_POSITION | DM_W | DM_H;
        ChangeDisplaySettingsExW(v.DeviceName, ref dm, 0, CDS_UPDATEREGISTRY | CDS_NORESET, 0);
        ChangeDisplaySettingsExW(null, 0, 0, 0, 0);
        Registro.Escrever("Monitor virtual desligado");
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
