using System.Buffers.Binary;
using System.Diagnostics;
using System.Net.Sockets;

namespace SegundaTela;

enum Fase { SemServico, SemCabo, AppFechado, Conectando, Transmitindo, Erro }

record Estado(Fase Fase, string Texto, InfoIpad? Ipad = null, Monitor? Tela = null, bool SemDriver = false);
record Medidas(int Fps, double Mbps, double LatenciaMs);

/// Procura o iPad no cabo, conecta, liga o monitor virtual e transmite ate o cabo sair.
sealed class Sessao(Preferencias pref)
{
    const int MaxQuadrosPendentes = 6;

    public event Action<Estado>? AoMudar;
    public event Action<Medidas>? AoMedir;
    /// So para testes: conecta direto em host:porta, sem passar pelo servico da Apple.
    public (string host, int porta)? Direto { get; init; }

    CancellationTokenSource _reinicio = new();
    Estado? _ultimo;

    /// Derruba a conexao atual para aplicar preferencias novas; o laco reconecta sozinho.
    public void Reiniciar() => _reinicio.Cancel();

    void Avisar(Estado e)
    {
        if (e == _ultimo) return;
        _ultimo = e;
        Registro.Escrever($"[{e.Fase}] {e.Texto}");
        AoMudar?.Invoke(e);
    }

    public async Task RodarAsync(CancellationToken ct)
    {
        Telas.DesligarVirtual(); // pode ter sobrado ligado se o programa foi encerrado a forca
        while (!ct.IsCancellationRequested)
        {
            _reinicio = new CancellationTokenSource();
            using var vinculo = CancellationTokenSource.CreateLinkedTokenSource(ct, _reinicio.Token);
            try
            {
                using var c = await ConectarAsync(vinculo.Token);
                if (c != null) await TransmitirAsync(c, vinculo.Token);
            }
            catch (OperationCanceledException) { }
            catch (Exception e) when (e is IOException or SocketException)
            {
                Registro.Escrever("Conexao encerrada: " + e.Message);
            }
            catch (Exception e)
            {
                Registro.Escrever(e.ToString());
                Avisar(new(Fase.Erro, e.Message));
                try { await Task.Delay(3000, ct); } catch (OperationCanceledException) { }
            }
            try { await Task.Delay(700, ct); } catch (OperationCanceledException) { }
        }
    }

    async Task<TcpClient?> ConectarAsync(CancellationToken ct)
    {
        if (Direto is { } d)
        {
            var t = new TcpClient { NoDelay = true, SendBufferSize = 256 * 1024 };
            try { await t.ConnectAsync(d.host, d.porta, ct); return t; } catch { t.Dispose(); throw; }
        }

        List<Aparelho> lista;
        try { lista = await Usbmux.ListarAsync(ct); }
        catch (SocketException)
        {
            Avisar(new(Fase.SemServico, "O serviço da Apple não está rodando. Instale o app Dispositivos Apple pela Microsoft Store."));
            return null;
        }
        if (lista.Count == 0)
        {
            Avisar(new(Fase.SemCabo, "Conecte o iPad ou iPhone ao PC com o cabo."));
            return null;
        }
        foreach (var a in lista)
            if (await Usbmux.ConectarAsync(a, Protocolo.Porta, ct) is { } c) return c;
        Avisar(new(Fase.AppFechado, $"{(lista[0].EhIpad ? "iPad" : "iPhone")} encontrado no cabo. Abra o app SegundaTela nele."));
        return null;
    }

    async Task TransmitirAsync(TcpClient c, CancellationToken externo)
    {
        using var fim = CancellationTokenSource.CreateLinkedTokenSource(externo);
        var ct = fim.Token;
        var s = c.GetStream();

        InfoIpad ipad;
        using (var prazo = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            prazo.CancelAfter(5000);
            try
            {
                var (tipo, dados) = await Protocolo.LerAsync(s, prazo.Token);
                if (tipo != Protocolo.Ola) throw new IOException("O iPad nao se apresentou");
                ipad = InfoIpad.Ler(dados);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                Avisar(new(Fase.AppFechado, "O aparelho não respondeu. Deixe o app SegundaTela aberto na tela dele."));
                return;
            }
        }
        Avisar(new(Fase.Conectando, $"Conectado a {ipad.nome}. Preparando a tela.", ipad));

        int fps = Math.Min(pref.Fps, ipad.hz);
        using var toque = new EntradaToque();
        using var vagas = new SemaphoreSlim(MaxQuadrosPendentes);
        var envio = new long[1024];
        int confirmados = 0;
        double somaLat = 0;
        long bytes = 0;
        Codificador? atual = null;
        bool semDriver = false;

        async Task ReceberAsync()
        {
            while (true)
            {
                var (tipo, dados) = await Protocolo.LerAsync(s, ct);
                switch (tipo)
                {
                    case Protocolo.Confirmacao when dados.Length == 4:
                        uint seq = BinaryPrimitives.ReadUInt32LittleEndian(dados);
                        long t = Interlocked.Exchange(ref envio[seq % 1024], 0);
                        if (t == 0) break;
                        lock (envio) { confirmados++; somaLat += Stopwatch.GetElapsedTime(t).TotalMilliseconds; }
                        vagas.Release();
                        break;
                    case Protocolo.Toque when pref.AceitarToque:
                        toque.Receber(dados);
                        break;
                    case Protocolo.PedirChave:
                        Registro.Escrever("O iPad pediu um quadro completo");
                        Volatile.Read(ref atual)?.Dispose(); // reiniciar o codificador gera um quadro completo
                        break;
                }
            }
        }

        async Task MedirAsync()
        {
            while (true)
            {
                long inicio = Stopwatch.GetTimestamp();
                await Task.Delay(1000, ct);
                double seg = Stopwatch.GetElapsedTime(inicio).TotalSeconds;
                int n; double lat;
                lock (envio) { n = confirmados; lat = somaLat; confirmados = 0; somaLat = 0; }
                AoMedir?.Invoke(new((int)Math.Round(n / seg), Interlocked.Exchange(ref bytes, 0) * 8 / seg / 1e6, n > 0 ? lat / n : 0));
            }
        }

        void Enviar(ReadOnlyMemory<byte> m) { s.Write(m.Span); Interlocked.Add(ref bytes, m.Length); }

        async Task EnviarAsync()
        {
            uint seq = 0;
            int falhas = 0;
            while (!ct.IsCancellationRequested)
            {
                Monitor? alvo = null;
                if (!pref.Espelhar)
                {
                    // O Windows recusa escalas que deixem menos de uns 600 pontos de altura. Nesse caso o mesmo tamanho
                    // vem de uma resolucao menor a 100%, com dimensoes pares porque o HEVC nao aceita impares.
                    bool reduzir = ipad.altura * 100 / pref.Tamanho < 600;
                    int Medida(int v) => reduzir ? v * 100 / pref.Tamanho / 2 * 2 : v;
                    alvo = await Telas.LigarVirtualAsync(Medida(ipad.largura), Medida(ipad.altura), fps, pref.Posicao, ct);
                    if (alvo != null) Telas.AjustarEscala(alvo.Nome, reduzir ? 100 : pref.Tamanho);
                    semDriver = alvo is null && !Telas.VirtualInstalado;
                }
                var telas = Telas.Listar();
                alvo ??= telas.FirstOrDefault(m => m.Principal) ?? telas.FirstOrDefault()
                         ?? throw new InvalidOperationException("Nenhum monitor ativo para transmitir");
                toque.Alvo = alvo;

                long inicio = Stopwatch.GetTimestamp();
                Codificador? cod = null;
                using var refinador = new Refinador(alvo);
                try
                {
                    cod = new Codificador(alvo, fps, pref.Mbps);
                    Volatile.Write(ref atual, cod);
                    bool anunciou = false;
                    while (true)
                    {
                        var p = cod.Ler();
                        ct.ThrowIfCancellationRequested();
                        if (p.EhConfig)
                        {
                            var cab = new byte[6];
                            BinaryPrimitives.WriteUInt16LittleEndian(cab, (ushort)alvo.Largura);
                            BinaryPrimitives.WriteUInt16LittleEndian(cab.AsSpan(2), (ushort)alvo.Altura);
                            BinaryPrimitives.WriteUInt16LittleEndian(cab.AsSpan(4), (ushort)fps);
                            Enviar(Protocolo.Montar(Protocolo.Config, cab, p.Dados.Span));
                            continue;
                        }
                        // Sem vaga o ffmpeg para de ser lido e pula capturas, em vez de acumular atraso.
                        if (!await vagas.WaitAsync(5000, ct)) throw new IOException("O iPad parou de responder");
                        var cq = new byte[5];
                        cq[0] = p.Chave ? (byte)1 : (byte)0;
                        BinaryPrimitives.WriteUInt32LittleEndian(cq.AsSpan(1), seq);
                        Interlocked.Exchange(ref envio[seq % 1024], Stopwatch.GetTimestamp());
                        seq++;
                        Enviar(Protocolo.Montar(Protocolo.Quadro, cq, p.Dados.Span));
                        refinador.Anotar(p.Dados.Length);
                        if (anunciou) continue;
                        anunciou = true;
                        Avisar(new(Fase.Transmitindo, alvo.Principal ? "Repetindo a tela principal." : "Funcionando como segunda tela.",
                            ipad, alvo, semDriver));
                    }
                }
                catch (Exception e) when (e is EndOfStreamException or ObjectDisposedException or InvalidOperationException && !ct.IsCancellationRequested)
                {
                    // Troca de resolucao, tela de bloqueio ou UAC encerram a captura; basta abrir de novo.
                    falhas = Stopwatch.GetElapsedTime(inicio).TotalSeconds > 5 ? 0 : falhas + 1;
                    Registro.Escrever($"Captura interrompida (tentativa {falhas}): {cod?.UltimoErro}");
                    if (falhas >= 20) throw new InvalidOperationException("Não consegui capturar a tela. " + cod?.UltimoErro);
                    await Task.Delay(Math.Min(2000, 150 * falhas), ct);
                }
                finally { Volatile.Write(ref atual, null); cod?.Dispose(); }
            }
        }

        // Fechar o socket e o codificador solta as leituras e escritas que estiverem bloqueadas.
        using var _ = ct.Register(() => { c.Dispose(); Volatile.Read(ref atual)?.Dispose(); });
        Task[] tarefas = [ReceberAsync(), Task.Run(EnviarAsync, CancellationToken.None), MedirAsync()];
        try { await await Task.WhenAny(tarefas); }
        finally
        {
            fim.Cancel();
            try { await Task.WhenAll(tarefas); } catch (Exception) { /* a primeira falha ja foi propagada */ }
            if (!pref.Espelhar || externo.IsCancellationRequested) Telas.DesligarVirtual();
        }
    }
}
