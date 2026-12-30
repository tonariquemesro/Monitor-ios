using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Automation;

namespace SegundaTela;

/// Instala ou renova o app nos aparelhos ligados no cabo, operando a janela do iloader pela acessibilidade do Windows.
/// O Apple ID fica guardado pelo iloader no cofre de senhas do Windows; este programa nunca le nem pede a senha.
sealed partial class Instalador(Action<string> avisar)
{
    static readonly string Iloader = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "iloader", "iloader.exe");
    static readonly string Ipa = Path.Combine(AppContext.BaseDirectory, "SegundaTela.ipa");
    public const string PaginaIloader = "https://github.com/nab138/iloader/releases/latest";

    public sealed class Falha(string texto) : Exception(texto);

    AutomationElement _janela = null!;
    int _processo;

    [LibraryImport("user32")] private static partial int SetForegroundWindow(nint h);
    [LibraryImport("user32")] private static partial int ShowWindow(nint h, int modo);
    [LibraryImport("user32")] private static partial int PostMessageW(nint h, uint m, nint w, nint l);

    /// Devolve quando o app vence em cada aparelho instalado, e os que falharam, com o motivo.
    public (Dictionary<string, DateTime> feitos, List<string> falhas) Rodar(CancellationToken ct)
    {
        if (!File.Exists(Ipa)) throw new Falha("Falta o arquivo SegundaTela.ipa na pasta do programa.");
        if (!File.Exists(Iloader)) throw new Falha("Falta o iloader, o programa que faz a instalação. Baixe em " + PaginaIloader);

        var p = Process.GetProcessesByName("iloader").FirstOrDefault();
        bool abri = p is null;
        if (abri) Dizer("Abrindo o iloader");
        p ??= Process.Start(new ProcessStartInfo(Iloader) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(Iloader)! })!;
        _processo = p.Id;
        _janela = Esperar(AcharJanela, 30, ct) ?? throw new Falha("O iloader não abriu.");
        // Uma tentativa interrompida pode ter deixado a janela de arquivos aberta.
        if (CampoArquivo() != null) Esperar(() => { BotaoDialogo("2"); return CampoArquivo() is null ? this : null; }, 10, ct);
        if (Esperar(() => Botao(n => n == "Import IPA"), 30, ct) is null) throw new Falha("Não reconheci a tela do iloader. Ele precisa estar em inglês.");
        Fechar();

        Entrar(ct);

        Dizer("Procurando aparelhos no cabo");
        var nomes = Esperar(() => Aparelhos() is { Count: > 0 } l ? l : null, 15, ct)
                    ?? throw new Falha("Nenhum aparelho no cabo. Ligue o iPhone ou o iPad, desbloqueie e tente de novo.");
        Dictionary<string, DateTime> feitos = [];
        List<string> falhas = [];
        foreach (var nome in nomes)
        {
            try { feitos[nome] = InstalarEm(nome, ct); }
            catch (Exception e) when (e is ElementNotAvailableException or COMException or InvalidOperationException)
            {
                Registro.Escrever(e.ToString());
                falhas.Add($"{nome}: a tela do iloader mudou no meio. Clique em Instalar de novo");
            }
            catch (Falha f) { Registro.Escrever($"Instalacao em {nome}: {f.Message}"); falhas.Add($"{nome}: {f.Message}"); }
        }
        if (abri && falhas.Count == 0) p.CloseMainWindow();
        return (feitos, falhas);
    }

    void Entrar(CancellationToken ct)
    {
        bool Dentro() => Botao(n => n == "Sign Out") != null;
        // A conta guardada demora um instante para aparecer.
        Esperar(() => Dentro() || Botao(n => n == "Sign in") != null ? this : null, 6, ct);
        Pausa(1000, ct);
        if (Dentro()) return;
        if (Botao(n => n == "Sign in") is { } entrar)
        {
            Dizer("Entrando com o Apple ID guardado");
            Apertar(entrar);
        }
        else
        {
            Dizer("Entre com o seu Apple ID no iloader e marque Save Credentials. Eu continuo sozinho depois.");
            Mostrar();
        }
        bool pediu = false;
        for (var t = Stopwatch.StartNew(); t.Elapsed < TimeSpan.FromMinutes(10); Pausa(700, ct))
        {
            if (Dentro()) return;
            if (!pediu && Texto(n => n == "Two-Factor Authentication") != null)
            {
                pediu = true;
                Dizer("Digite no iloader o código de 6 números que apareceu no seu aparelho.");
                Mostrar();
            }
            if (Texto(n => n.StartsWith("Login failed")) is { } erro)
            {
                Registro.Escrever("iloader: " + erro);
                throw new Falha("A Apple recusou o login. Espere uns 30 minutos antes de tentar de novo.");
            }
        }
        throw new Falha("O login no iloader não terminou.");
    }

    DateTime InstalarEm(string nome, CancellationToken ct)
    {
        Dizer($"Preparando {nome}. Deixe a tela desbloqueada.");
        AutomationElement? Cartao(bool escolhido) => Botao(n => NomeAparelho(n) == nome && (!escolhido || n.EndsWith("Selected")));
        if (Cartao(true) is null)
        {
            Apertar(Cartao(false) ?? throw new Falha("o aparelho foi desligado do cabo"));
            string? recusa = null;
            Esperar(() => Cartao(true) != null || (recusa = Texto(n => n.StartsWith("Failed to select"))) != null ? this : null, 90, ct);
            if (Cartao(true) is null) throw new Falha("não respondeu. Desbloqueie, toque em Confiar e tente de novo");
        }

        Apertar(Botao(n => n == "Import IPA") ?? throw new Falha("não achei o botão Import IPA"));
        if (Esperar(CampoArquivo, 15, ct) is null) throw new Falha("a janela de escolher o arquivo não abriu");
        // A janela aparece antes de estar pronta: repete ate ela aceitar o arquivo e fechar.
        if (Esperar(() => EscolherArquivo() ? this : null, 20, ct) is null) throw new Falha("a janela de escolher o arquivo não respondeu");

        Dizer($"Instalando no {nome}");
        string? fim = null;
        DateTime? vence = null;
        bool certificados = false;
        Esperar(() =>
        {
            vence ??= LerVencimento();
            if (!certificados && Texto(n => n == "Maximum certificates reached") != null)
            {
                certificados = true;
                Dizer("O iloader precisa da sua confirmação para trocar o certificado antigo.");
                Mostrar();
            }
            return fim = Texto(n => n is "Operation completed" or "Operation failed.");
        }, 360, ct);
        if (fim == "Operation completed") 
        {
            Registro.Escrever($"App instalado em {nome}, vence em {vence?.ToString("dd/MM HH:mm") ?? "data nao lida"}");
            Fechar();
            return vence ?? DateTime.Now.AddDays(7);
        }
        Registro.Escrever("iloader: " + string.Join(" | ", Textos().TakeLast(12)));
        Fechar();
        throw new Falha(fim is null ? "demorou demais" : "a instalação falhou. O motivo está no arquivo log.txt");
    }

    /// Preenche o caminho e aperta Abrir. Devolve verdadeiro quando a janela ja fechou.
    bool EscolherArquivo()
    {
        if (CampoArquivo() is not { } campo) return true;
        var valor = (ValuePattern)campo.GetCurrentPattern(ValuePattern.Pattern);
        if (valor.Current.Value != Ipa) { valor.SetValue(Ipa); return false; }
        BotaoDialogo("1");
        return false;
    }

    /// Aperta um botao padrao da janela de arquivos (1 = Abrir, 2 = Cancelar).
    void BotaoDialogo(string id)
    {
        foreach (var d in Dialogos())
            foreach (AutomationElement b in d.FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.AutomationIdProperty, id)))
                if (b.Current.NativeWindowHandle != 0 && b.Current.ClassName == "Button")
                {
                    PostMessageW(b.Current.NativeWindowHandle, 0xF5 /* BM_CLICK */, 0, 0);
                    return;
                }
    }

    /// A autorizacao da Apple traz a data exata. Ela so existe na pasta temporaria do iloader enquanto ele instala.
    static DateTime? LerVencimento()
    {
        try
        {
            var perfil = File.ReadAllText(Path.Combine(Path.GetTempPath(), "SegundaTela.ipa_extracted", "Payload", "SegundaTela.app", "embedded.mobileprovision"), System.Text.Encoding.Latin1);
            var m = Regex.Match(perfil, @"<key>ExpirationDate</key>\s*<date>([^<]+)</date>");
            return m.Success ? DateTime.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    // --- Leitura da janela ---

    static string? NomeAparelho(string botao) => Regex.Match(botao, @"^(.+?)\s*USB(\s*Selected)?$") is { Success: true } m ? m.Groups[1].Value : null;

    List<string> Aparelhos() => [.. Todos(ControlType.Button).Select(b => NomeAparelho(Nome(b))).OfType<string>().Distinct()];

    AutomationElement? AcharJanela() => AutomationElement.RootElement.FindFirst(TreeScope.Children, new AndCondition(
        new PropertyCondition(AutomationElement.ProcessIdProperty, _processo),
        new PropertyCondition(AutomationElement.NameProperty, "iloader"),
        new NotCondition(new PropertyCondition(AutomationElement.ClassNameProperty, "#32770"))));

    /// As caixas de dialogo podem aparecer soltas ou dentro da janela dona.
    IEnumerable<AutomationElement> Dialogos()
    {
        var c = new AndCondition(new PropertyCondition(AutomationElement.ProcessIdProperty, _processo),
            new PropertyCondition(AutomationElement.ClassNameProperty, "#32770"));
        return _janela.FindAll(TreeScope.Children, c).Cast<AutomationElement>()
            .Concat(AutomationElement.RootElement.FindAll(TreeScope.Children, c).Cast<AutomationElement>());
    }

    AutomationElement? CampoArquivo() => Dialogos().Select(d => d.FindFirst(TreeScope.Descendants, new AndCondition(
        new PropertyCondition(AutomationElement.AutomationIdProperty, "1148"),
        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit)))).FirstOrDefault(e => e != null);

    IEnumerable<AutomationElement> Todos(ControlType tipo) =>
        _janela.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, tipo)).Cast<AutomationElement>();

    AutomationElement? Botao(Func<string, bool> serve) => Todos(ControlType.Button).FirstOrDefault(b => serve(Nome(b)));
    IEnumerable<string> Textos() => Todos(ControlType.Text).Select(Nome).Where(n => n.Length > 0);
    string? Texto(Func<string, bool> serve) => Textos().FirstOrDefault(serve);

    static string Nome(AutomationElement e)
    {
        try { return e.Current.Name.Trim(); } catch (ElementNotAvailableException) { return ""; }
    }

    static void Apertar(AutomationElement e) => ((InvokePattern)e.GetCurrentPattern(InvokePattern.Pattern)).Invoke();

    /// Fecha o aviso do fim de uma instalacao, se houver.
    void Fechar()
    {
        if (Botao(n => n == "Dismiss") is { } b) Apertar(b);
    }

    void Mostrar()
    {
        nint h = _janela.Current.NativeWindowHandle;
        ShowWindow(h, 9);
        SetForegroundWindow(h);
    }

    // --- Espera ---

    T? Esperar<T>(Func<T?> achar, int segundos, CancellationToken ct) where T : class
    {
        for (var t = Stopwatch.StartNew(); ; Pausa(400, ct))
        {
            // A pagina muda enquanto e lida; o elemento que sumiu e procurado de novo.
            try
            {
                RecusarAtualizacao();
                if (achar() is { } r) return r;
            }
            catch (Exception e) when (e is ElementNotAvailableException or COMException or InvalidOperationException) { }
            if (t.Elapsed.TotalSeconds > segundos) return null;
        }
    }

    /// Ao abrir, o iloader pode perguntar se quer se atualizar, o que o reiniciaria no meio da instalacao.
    void RecusarAtualizacao()
    {
        if (_janela is null) return;
        // Na janela de arquivos, os proprios arquivos sao numerados; "7" so e o botao Nao fora dela.
        if (CampoArquivo() != null) return;
        foreach (var d in Dialogos())
            if (d.FindFirst(TreeScope.Descendants, new AndCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                    new OrCondition(new PropertyCondition(AutomationElement.AutomationIdProperty, "7"),
                        new PropertyCondition(AutomationElement.AutomationIdProperty, "CommandButton_7")))) is { } nao)
            {
                Registro.Escrever("O iloader tem uma versao nova");
                Apertar(nao);
            }
    }

    static void Pausa(int ms, CancellationToken ct) { if (ct.WaitHandle.WaitOne(ms)) ct.ThrowIfCancellationRequested(); }

    void Dizer(string texto) { Registro.Escrever("Instalador: " + texto); avisar(texto); }
}
