using System.Runtime.InteropServices;
using System.Text;

namespace SegundaTela;

/// Escolhe quais monitores o Windows usa. Serve para ligar um monitor virtual sem ligar o outro nem mexer nos de verdade.
static class Ligacoes
{
    [DllImport("user32")] static extern int GetDisplayConfigBufferSizes(uint f, out uint np, out uint nm);
    [DllImport("user32")] static extern int QueryDisplayConfig(uint f, ref uint np, [Out] Caminho[] p, ref uint nm, [Out] byte[] m, nint t);
    [DllImport("user32")] static extern int SetDisplayConfig(int np, Caminho[] p, int nm, byte[] m, uint f);
    [DllImport("user32")] static extern int DisplayConfigGetDeviceInfo(byte[] pedido);

    // DISPLAYCONFIG_PATH_INFO, 72 bytes
    [StructLayout(LayoutKind.Explicit, Size = 72, Pack = 4)]
    struct Caminho
    {
        [FieldOffset(0)] public uint OrigemAdBaixo;
        [FieldOffset(4)] public int OrigemAdAlto;
        [FieldOffset(8)] public uint OrigemId;
        [FieldOffset(12)] public uint OrigemModo;
        [FieldOffset(20)] public uint AlvoAdBaixo;
        [FieldOffset(24)] public int AlvoAdAlto;
        [FieldOffset(28)] public uint AlvoId;
        [FieldOffset(32)] public uint AlvoModo;
        [FieldOffset(60)] public int AlvoDisponivel;
        [FieldOffset(68)] public uint Marcas;

        public readonly bool Ativo => (Marcas & 1) != 0;
        public readonly (uint, int, uint) Origem => (OrigemAdBaixo, OrigemAdAlto, OrigemId);
    }

    const uint Todos = 1, SemModo = 0xFFFFFFFF;
    const uint Aplica = 0x80, UsaEstes = 0x20, PermiteAjustes = 0x400, Salva = 0x200;

    static string Perguntar(int tipo, int tamanho, uint adBaixo, int adAlto, uint id, int inicio, int bytes)
    {
        var b = new byte[tamanho];
        BitConverter.TryWriteBytes(b, tipo);
        BitConverter.TryWriteBytes(b.AsSpan(4), tamanho);
        BitConverter.TryWriteBytes(b.AsSpan(8), adBaixo);
        BitConverter.TryWriteBytes(b.AsSpan(12), adAlto);
        BitConverter.TryWriteBytes(b.AsSpan(16), id);
        return DisplayConfigGetDeviceInfo(b) == 0 ? Encoding.Unicode.GetString(b, inicio, bytes).Split('\0')[0] : "";
    }

    static bool EhVirtual(in Caminho c) =>
        Perguntar(2, 420, c.AlvoAdBaixo, c.AlvoAdAlto, c.AlvoId, 164, 256).Contains("#MTT1337#", StringComparison.OrdinalIgnoreCase);

    static (List<Caminho> reais, List<Caminho> virtuais, byte[] modos, int nm) Ler()
    {
        for (int i = 0; i < 5; i++)
        {
            if (GetDisplayConfigBufferSizes(Todos, out uint np, out uint nm) != 0) break;
            var p = new Caminho[np];
            var m = new byte[nm * 64];
            if (QueryDisplayConfig(Todos, ref np, p, ref nm, m, 0) != 0) continue; // mudou entre as duas chamadas
            var validos = p.Take((int)np).Where(c => c.AlvoDisponivel != 0).ToList();
            var virtuais = validos.Where(c => EhVirtual(c)).ToList();
            return (validos.Where(c => c.Ativo && !EhVirtual(c)).ToList(), virtuais, m, (int)nm);
        }
        return ([], [], [], 0);
    }

    /// Os monitores virtuais existentes, sempre na mesma ordem; Nome e nulo quando esta desligado.
    public static List<(uint Alvo, string? Nome)> Virtuais() =>
        [.. Ler().virtuais.GroupBy(c => c.AlvoId & 0xFFFF).OrderBy(g => g.Key).Select(g =>
        {
            var a = g.FirstOrDefault(c => c.Ativo);
            return (g.Key, a.Ativo ? Perguntar(1, 84, a.OrigemAdBaixo, a.OrigemAdAlto, a.OrigemId, 20, 64) : null);
        })];

    static bool Duplicando(List<Caminho> reais, List<Caminho> virtuais)
    {
        var ativos = reais.Concat(virtuais.Where(v => v.Ativo)).ToList();
        return virtuais.Any(v => v.Ativo && ativos.Count(a => a.Origem == v.Origem) > 1);
    }

    /// O Windows costuma ligar um monitor recem-criado repetindo a imagem da tela principal.
    public static bool Duplicando() { var l = Ler(); return Duplicando(l.reais, l.virtuais); }

    public static int Aplicar(Func<int, bool> ligar)
    {
        var (reais, virtuais, modos, nm) = Ler();
        if (reais.Count == 0) return -1; // nunca mexe quando a virtual e a unica tela
        var lista = new List<Caminho>(reais);
        // Enquanto duplica, o monitor so aparece ligado a placa de video; desligar primeiro devolve os caminhos normais.
        if (!Duplicando(reais, virtuais))
        {
            var usados = new HashSet<(uint, int, uint)>();
            int n = 0;
            foreach (var g in virtuais.GroupBy(c => c.AlvoId & 0xFFFF).OrderBy(g => g.Key))
            {
                if (n >= Telas.Vagas) break;
                if (!ligar(n++)) continue;
                var c = g.FirstOrDefault(c => c.Ativo);
                if (!c.Ativo)
                {
                    var ocupados = virtuais.Where(v => v.Ativo).Select(v => v.Origem).ToHashSet();
                    c = g.FirstOrDefault(c => !usados.Contains(c.Origem) && !ocupados.Contains(c.Origem));
                    if (c.AlvoDisponivel == 0) continue;
                    c.OrigemModo = c.AlvoModo = SemModo;
                    c.Marcas |= 1;
                }
                usados.Add(c.Origem);
                lista.Add(c);
            }
        }
        return SetDisplayConfig(lista.Count, [.. lista], nm, modos, Aplica | UsaEstes | PermiteAjustes | Salva);
    }
}
