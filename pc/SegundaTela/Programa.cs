namespace SegundaTela;

static class Programa
{
    [STAThread]
    static int Main(string[] args)
    {
        string? Valor(string nome) { int i = Array.IndexOf(args, nome); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }

        try
        {
            if (args.Contains("--instalar-driver")) return DriverVirtual.Instalar();
            if (args.Contains("--remover-driver")) return DriverVirtual.Remover();
        }
        catch (Exception e) { Registro.Escrever(e.ToString()); return 1; }

        if (args.Contains("--teste")) return Teste(Valor).GetAwaiter().GetResult();

        if (args.Contains("--animar"))
        {
            Registro.NoConsole = true;
            return Animacao.Rodar(args.Contains("--virtual"), args.Contains("--toque"), int.Parse(Valor("--segundos") ?? "10"));
        }

        // Para testar o instalador sem a janela.
        if (args.Contains("--instalar-app"))
        {
            Registro.NoConsole = true;
            try
            {
                var (feitos, falhas) = new Instalador(_ => { }).Rodar(CancellationToken.None);
                Registro.Escrever($"Feitos: {string.Join(", ", feitos.Keys)}. Falhas: {string.Join("; ", falhas)}");
                return falhas.Count;
            }
            catch (Instalador.Falha f) { Registro.Escrever(f.Message); return 1; }
        }

        using var unico = new Mutex(true, @"Local\SegundaTela", out bool primeiro);
        if (!primeiro) return 0;
        var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
        app.DispatcherUnhandledException += (_, e) => Registro.Escrever(e.Exception.ToString());
        var janela = new Janela(args.Contains("--minimizado"), Enderecos(Valor("--tcp")));
        app.SessionEnding += (_, _) => Telas.DesligarTudo();
        return app.Run();
    }

    /// Aparelhos simulados, em host:porta separados por virgula. Vale com e sem --teste.
    static (string, int)[] Enderecos(string? lista) =>
        [.. (lista ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(t => (t.Split(':')[0], int.Parse(t.Split(':')[1])))];

    /// Roda sem janela: --teste [--tcp host:porta,host:porta] [--segundos n] [--espelhar sim] [--fps n] [--mbps n] [--tamanho n]
    static async Task<int> Teste(Func<string, string?> valor)
    {
        Registro.NoConsole = true;
        var pref = new Preferencias
        {
            Espelhar = valor("--espelhar") == "sim",
            Fps = int.Parse(valor("--fps") ?? "120"),
            Mbps = int.Parse(valor("--mbps") ?? "80"),
            Tamanho = int.Parse(valor("--tamanho") ?? "200"),
        };
        foreach (var m in Telas.Listar()) Registro.Escrever($"Tela: {m} {Telas.Frequencia(m.Nome)} Hz");
        var s = new Central(pref) { Diretos = Enderecos(valor("--tcp")) };
        s.AoMedir += (a, m) => Registro.Escrever($"{a.Tipo}: {m.Fps} fps | {m.Mbps:F1} Mbps | {m.LatenciaMs:F1} ms");
        using var fim = new CancellationTokenSource(TimeSpan.FromSeconds(int.Parse(valor("--segundos") ?? "10")));
        await s.RodarAsync(fim.Token);
        return 0;
    }
}
