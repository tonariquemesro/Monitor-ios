using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Xml.Linq;
using Microsoft.Win32;

namespace SegundaTela;

/// Instala o Virtual Display Driver (codigo aberto, assinado). Precisa de administrador.
static class DriverVirtual
{
    const string IdHardware = @"Root\MttVDD";
    const string PastaConfig = @"C:\VirtualDisplayDriver";
    const string ChaveRegistro = @"SOFTWARE\MikeTheTech\VirtualDisplayDriver";
    static readonly Guid ClasseVideo = new("4d36e968-e325-11ce-bfc1-08002be10318");

    // Resolucao nativa dos iPad Pro com USB-C, em paisagem.
    static readonly (int l, int a)[] Ipads = [(2752, 2064), (2732, 2048), (2420, 1668), (2388, 1668)];

    [StructLayout(LayoutKind.Sequential)]
    struct SP_DEVINFO_DATA { public int cbSize; public Guid ClassGuid; public int DevInst; public nint Reserved; }

    [DllImport("setupapi", SetLastError = true)] static extern nint SetupDiCreateDeviceInfoList(in Guid classe, nint h);
    [DllImport("setupapi", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool SetupDiCreateDeviceInfoW(nint set, string nome, in Guid classe, string? desc, nint h, int flags, ref SP_DEVINFO_DATA d);
    [DllImport("setupapi", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool SetupDiSetDeviceRegistryPropertyW(nint set, ref SP_DEVINFO_DATA d, int prop, byte[] b, int n);
    [DllImport("setupapi", SetLastError = true)] static extern bool SetupDiCallClassInstaller(int f, nint set, ref SP_DEVINFO_DATA d);
    [DllImport("setupapi")] static extern bool SetupDiDestroyDeviceInfoList(nint set);
    [DllImport("newdev", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool UpdateDriverForPlugAndPlayDevicesW(nint h, string id, string inf, int flags, out bool reiniciar);

    static bool EhAdmin => new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    /// Chamado pela janela: abre este mesmo programa como administrador e espera terminar.
    public static async Task<(bool ok, string texto)> PedirAsync(string argumento)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, argumento) { UseShellExecute = true, Verb = "runas" })!;
            await p.WaitForExitAsync();
            return p.ExitCode == 0 ? (true, "Pronto.") : (false, "Não deu certo. Veja o motivo no arquivo de log.");
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223) { return (false, "Você cancelou a permissão de administrador."); }
    }

    public static int Instalar()
    {
        if (!EhAdmin) { Registro.Escrever("A instalacao do driver precisa de administrador"); return 5; }
        var origem = Path.Combine(AppContext.BaseDirectory, "driver");
        GravarConfiguracao(Path.Combine(origem, "vdd_settings.xml"));

        if (!Telas.VirtualInstalado) CriarDispositivo();
        if (!UpdateDriverForPlugAndPlayDevicesW(0, IdHardware, Path.Combine(origem, "MttVDD.inf"), 1, out bool reiniciar))
            throw new Win32Exception();
        Registro.Escrever("Driver de monitor virtual instalado" + (reiniciar ? "; o Windows pediu para reiniciar" : ""));
        return 0;
    }

    public static int Remover()
    {
        if (!EhAdmin) { Registro.Escrever("A remocao do driver precisa de administrador"); return 5; }
        using var p = Process.Start(new ProcessStartInfo("pnputil.exe", $"/remove-device /deviceid \"{IdHardware}\"")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
        Registro.Escrever("pnputil: " + p.StandardOutput.ReadToEnd().Trim());
        p.WaitForExit();
        return p.ExitCode is 3010 ? 0 : p.ExitCode;
    }

    static void GravarConfiguracao(string modelo)
    {
        var x = XDocument.Load(modelo);
        var r = x.Root!;
        r.Element("monitors")!.SetElementValue("count", Telas.Vagas);
        r.Element("global")!.ReplaceNodes(new[] { 60, 120 }.Select(h => new XElement("g_refresh_rate", h)));
        r.Element("resolutions")!.ReplaceNodes(
            Ipads.Concat(Ipads.Select(i => (l: i.l / 2, a: i.a / 2))).Append((l: 1920, a: 1080))
                 .Select(i => new XElement("resolution", new XElement("width", i.l), new XElement("height", i.a), new XElement("refresh_rate", 120))));
        // Sem isto o monitor virtual pode ser desenhado pela placa integrada, que codifica mais devagar.
        var nvidia = NomePlacaDedicada();
        if (nvidia != null) r.Element("gpu")!.Element("friendlyname")!.Value = nvidia;

        Directory.CreateDirectory(PastaConfig);
        var destino = Path.Combine(PastaConfig, "vdd_settings.xml");
        if (File.Exists(destino)) File.Copy(destino, destino + ".antigo", true);
        x.Save(destino);
        using var k = Registry.LocalMachine.CreateSubKey(ChaveRegistro);
        k.SetValue("VDDPATH", PastaConfig);
    }

    /// Acrescenta uma resolucao ao driver ja instalado e manda recarregar. Nao precisa de administrador.
    public static bool CadastrarModo(int largura, int altura) => Recarregar($"Resolucao {largura}x{altura}", r =>
    {
        var lista = r.Element("resolutions")!;
        if (lista.Elements("resolution").Any(e => (int?)e.Element("width") == largura && (int?)e.Element("height") == altura)) return;
        lista.Add(new XElement("resolution", new XElement("width", largura), new XElement("height", altura), new XElement("refresh_rate", 120)));
    });

    /// Instalacoes antigas criavam um monitor virtual so.
    public static bool CadastrarVagas(int n) => Recarregar($"{n} monitores", r => r.Element("monitors")!.SetElementValue("count", n));

    static bool Recarregar(string oque, Action<XElement> mudar)
    {
        try
        {
            var arquivo = Path.Combine(PastaConfig, "vdd_settings.xml");
            var x = XDocument.Load(arquivo);
            mudar(x.Root!);
            x.Save(arquivo);
            using var cano = new System.IO.Pipes.NamedPipeClientStream(".", "MTTVirtualDisplayPipe", System.IO.Pipes.PipeDirection.InOut);
            cano.Connect(2000);
            cano.Write(Encoding.Unicode.GetBytes("RELOAD_DRIVER"));
            Registro.Escrever($"{oque}: driver de monitor virtual recarregado");
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or TimeoutException or System.Xml.XmlException)
        {
            Registro.Escrever($"{oque}: nao consegui configurar o driver. {e.Message}");
            return false;
        }
    }

    static string? NomePlacaDedicada()
    {
        using var classe = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Control\Class\{ClasseVideo:B}");
        foreach (var n in classe?.GetSubKeyNames().Where(n => n.Length == 4) ?? [])
        {
            using var k = classe!.OpenSubKey(n);
            if (k?.GetValue("DriverDesc") is string nome && nome.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)) return nome;
        }
        return null;
    }

    static void CriarDispositivo()
    {
        nint set = SetupDiCreateDeviceInfoList(ClasseVideo, 0);
        if (set == -1) throw new Win32Exception();
        try
        {
            var d = new SP_DEVINFO_DATA { cbSize = Marshal.SizeOf<SP_DEVINFO_DATA>() };
            if (!SetupDiCreateDeviceInfoW(set, "Display", ClasseVideo, null, 0, 1, ref d)) throw new Win32Exception();
            var id = Encoding.Unicode.GetBytes(IdHardware + "\0\0");
            if (!SetupDiSetDeviceRegistryPropertyW(set, ref d, 1, id, id.Length)) throw new Win32Exception();
            if (!SetupDiCallClassInstaller(0x19, set, ref d)) throw new Win32Exception();
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
    }
}
