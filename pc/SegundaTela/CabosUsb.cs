using System.Runtime.InteropServices;

namespace SegundaTela;

/// O que ha entre os aparelhos e o PC. Seriais sem hifen, como o Windows os guarda.
record Cabos(bool TemHub, bool FalhaNoHub, IReadOnlySet<string> NoHub)
{
    public static readonly Cabos Nenhum = new(false, false, new HashSet<string>());
    public bool PeloHub(Aparelho a) => NoHub.Contains(a.Serial.Replace("-", "").ToUpperInvariant());
}

/// Le a arvore USB do Windows para saber se ha um hub e quais aparelhos passam por ele.
static class CabosUsb
{
    const uint PorEnumerador = 1, SoPresentes = 0x100, Servico = 5;

    [DllImport("cfgmgr32", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_ID_List_SizeW(out int n, string filtro, uint f);
    [DllImport("cfgmgr32", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_ID_ListW(string filtro, char[] b, int n, uint f);
    [DllImport("cfgmgr32", CharSet = CharSet.Unicode)] static extern int CM_Locate_DevNodeW(out uint no, string id, uint f);
    [DllImport("cfgmgr32")] static extern int CM_Get_Parent(out uint pai, uint no, uint f);
    [DllImport("cfgmgr32", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_IDW(uint no, char[] b, int n, uint f);
    [DllImport("cfgmgr32", CharSet = CharSet.Unicode)] static extern int CM_Get_DevNode_Registry_PropertyW(uint no, uint p, out uint tipo, char[] b, ref int bytes, uint f);

    static string Texto(char[] b) => new string(b).Split('\0')[0];

    static string Pai(string id)
    {
        var b = new char[400];
        return CM_Locate_DevNodeW(out uint no, id, 0) == 0 && CM_Get_Parent(out uint pai, no, 0) == 0 && CM_Get_Device_IDW(pai, b, b.Length, 0) == 0
            ? Texto(b) : "";
    }

    static bool EhHub(string id)
    {
        if (id.StartsWith(@"USB\ROOT_HUB", StringComparison.OrdinalIgnoreCase) || CM_Locate_DevNodeW(out uint no, id, 0) != 0) return false;
        var b = new char[128];
        int n = b.Length * 2;
        return CM_Get_DevNode_Registry_PropertyW(no, Servico, out _, b, ref n, 0) == 0
            && Texto(b).StartsWith("usbhub", StringComparison.OrdinalIgnoreCase);
    }

    public static Cabos Ver()
    {
        if (CM_Get_Device_ID_List_SizeW(out int n, "USB", PorEnumerador | SoPresentes) != 0) return Cabos.Nenhum;
        var b = new char[n];
        if (CM_Get_Device_ID_ListW("USB", b, n, PorEnumerador | SoPresentes) != 0) return Cabos.Nenhum;
        var ids = new string(b).Split('\0', StringSplitOptions.RemoveEmptyEntries);
        var hubs = ids.Where(EhHub).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (hubs.Count == 0) return Cabos.Nenhum;
        var apple = ids.Where(i => i.StartsWith(@"USB\VID_05AC&PID_12A", StringComparison.OrdinalIgnoreCase) && !i.Contains("&MI_") && hubs.Contains(Pai(i)))
                       .Select(i => i[(i.LastIndexOf('\\') + 1)..].ToUpperInvariant()).ToHashSet();
        // O Windows da este nome a um aparelho que foi ligado mas nao conseguiu se apresentar.
        bool falha = ids.Any(i => i.StartsWith(@"USB\VID_0000&PID_000", StringComparison.OrdinalIgnoreCase) && hubs.Contains(Pai(i)));
        return new(true, falha, apple);
    }
}
