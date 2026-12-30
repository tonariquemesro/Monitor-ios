using System.Net.Sockets;

namespace SegundaTela;

record Linha(Aparelho Aparelho, Estado Estado, Medidas? Medidas, bool PeloHub);
record Quadro(bool SemServico, IReadOnlyList<Linha> Linhas, Cabos Cabos);

/// Vigia o cabo e mantem uma sessao para cada aparelho ligado.
sealed class Central(Preferencias pref)
{
    sealed class Item
    {
        public required Aparelho Aparelho;
        public required Sessao Sessao;
        public required CancellationTokenSource Fim;
        public Estado Estado = new(Fase.AppFechado, "Procurando o app.");
        public Medidas? Medidas;
        public Task Tarefa = Task.CompletedTask;
    }

    public event Action<Quadro>? AoMudar;
    public event Action<Aparelho, Medidas>? AoMedir;
    /// So para testes: conecta direto em host:porta, sem passar pelo servico da Apple.
    public (string host, int porta)[] Diretos { get; init; } = [];

    readonly Dictionary<int, Item> _itens = [];
    readonly bool[] _vagas = new bool[Telas.Vagas];
    Cabos _cabos = Cabos.Nenhum;
    bool _semServico;

    /// Derruba as conexoes atuais para aplicar preferencias novas; cada sessao reconecta sozinha.
    public void Reiniciar() { lock (_itens) foreach (var i in _itens.Values) i.Sessao.Reiniciar(); }

    void Avisar()
    {
        Quadro q;
        lock (_itens)
            q = new(_semServico, [.. _itens.Values.Where(i => !i.Fim.IsCancellationRequested).OrderByDescending(i => i.Aparelho.EhIpad)
                .Select(i => new Linha(i.Aparelho, i.Estado, i.Medidas, _cabos.PeloHub(i.Aparelho)))], _cabos);
        AoMudar?.Invoke(q);
    }

    /// Reserva um monitor virtual, de preferencia o mesmo da ultima vez. Devolve -1 se todos estao em uso.
    int Pegar(int preferida)
    {
        lock (_vagas)
        {
            int v = preferida >= 0 && !_vagas[preferida] ? preferida : Array.IndexOf(_vagas, false);
            if (v >= 0) _vagas[v] = true;
            return v;
        }
    }

    void Devolver(int vaga) { lock (_vagas) _vagas[vaga] = false; }

    public async Task RodarAsync(CancellationToken ct)
    {
        Telas.DesligarTudo(); // pode ter sobrado ligado se o programa foi encerrado a forca
        Cabos? anterior = null;
        while (!ct.IsCancellationRequested)
        {
            List<Aparelho> lista = [];
            _semServico = false;
            try
            {
                lista = Diretos.Length > 0 ? [.. Diretos.Select((_, i) => new Aparelho(i, $"teste{i}", i == 0 ? 0x12AB : 0x12A8))] : await Usbmux.ListarAsync(ct);
            }
            catch (SocketException) { _semServico = true; }
            catch (OperationCanceledException) { break; }
            catch (Exception e) when (e is IOException or System.Xml.XmlException) { Registro.Escrever("Servico da Apple: " + e.Message); }

            _cabos = CabosUsb.Ver();
            if (anterior is null || anterior.TemHub != _cabos.TemHub || anterior.FalhaNoHub != _cabos.FalhaNoHub || !anterior.NoHub.SetEquals(_cabos.NoHub))
                Registro.Escrever($"Hub: {(_cabos.TemHub ? "ligado" : "nao")}, aparelhos nele: {_cabos.NoHub.Count}{(_cabos.FalhaNoHub ? ", algo nao foi reconhecido" : "")}");
            anterior = _cabos;

            lock (_itens)
            {
                foreach (var i in _itens.Values.Where(i => lista.All(a => a.Id != i.Aparelho.Id))) i.Fim.Cancel();
                foreach (var id in _itens.Where(p => p.Value.Fim.IsCancellationRequested && p.Value.Tarefa.IsCompleted).Select(p => p.Key).ToList())
                {
                    Registro.Escrever($"{_itens[id].Aparelho.Tipo} saiu do cabo");
                    _itens.Remove(id);
                }
                foreach (var a in lista.Where(a => !_itens.ContainsKey(a.Id))) Comecar(a, ct);
            }
            Avisar();
            try { await Task.Delay(1000, ct); } catch (OperationCanceledException) { }
        }
        Task[] resto;
        lock (_itens) resto = [.. _itens.Values.Select(i => i.Tarefa)];
        await Task.WhenAll(resto);
    }

    void Comecar(Aparelho a, CancellationToken ct)
    {
        var s = new Sessao(pref, a, Pegar, Devolver) { Direto = Diretos.Length > 0 ? Diretos[a.Id] : null };
        var item = new Item { Aparelho = a, Sessao = s, Fim = CancellationTokenSource.CreateLinkedTokenSource(ct) };
        s.AoMudar += e => { lock (_itens) { item.Estado = e; item.Medidas = null; } Avisar(); };
        s.AoMedir += m => { lock (_itens) item.Medidas = m; AoMedir?.Invoke(a, m); Avisar(); };
        _itens[a.Id] = item;
        Registro.Escrever($"{a.Tipo} apareceu no cabo");
        item.Tarefa = Task.Run(() => s.RodarAsync(item.Fim.Token), CancellationToken.None);
    }
}
