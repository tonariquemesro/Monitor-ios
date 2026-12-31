using System.Buffers.Binary;
using System.Diagnostics;

namespace SegundaTela;

/// Captura e codifica com o ffmpeg direto na placa de video (sem copiar a imagem para a RAM).
/// A saida e FLV porque cada quadro sai inteiro, com o tamanho na frente, sem esperar o quadro seguinte.
sealed class Codificador : IDisposable
{
    // Bem acima de qualquer tela: o ffmpeg espera com pouca precisao e perderia quadros com um limite proximo da taxa real.
    const int LimiteLivre = 600;

    readonly Process _p;
    readonly Stream _s;
    public string UltimoErro { get; private set; } = "";

    public static string? AcharFfmpeg()
    {
        var pastas = new[] { AppContext.BaseDirectory }.Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'));
        return pastas.Where(d => d.Length > 0).Select(d => Path.Combine(d.Trim('"'), "ffmpeg.exe")).FirstOrDefault(File.Exists);
    }

    public Codificador(Monitor m, int fps, int mbps)
    {
        var exe = AcharFfmpeg() ?? throw new FileNotFoundException("ffmpeg.exe nao encontrado");
        // Um limite de 120 numa tela de 165 Hz perde um quadro sim, outro nao (82 fps). Por isso a captura segue
        // cada atualizacao da tela, e o limite so entra quando a tela e muito mais rapida que o pedido.
        bool seguirTela = Telas.Frequencia(m.Nome) <= fps * 1.5;
        int limite = seguirTela ? LimiteLivre : fps;
        string captura = $"ddagrab=output_idx={m.Saida}:framerate={limite}:dup_frames=0:draw_mouse=1";
        // O codificador divide a taxa pelo limite de captura, nao pelos quadros reais; a conta abaixo compensa.
        int nominal = Math.Min(800, mbps * limite / fps); // a NVENC recusa mais que 800 Mbps
        // Folga de 30 quadros: uma tela que muda por inteiro chega nitida de uma vez, em vez de borrada por varios quadros.
        string comum = $"-maxrate {nominal}M -bufsize {mbps * 1000 * 30 / fps}k -g 36000 -bf 0";
        string taxa = $"-b:v {nominal}M {comum}";
        // NVENC: em 2732x2048 o p3 para perto de 100 quadros por segundo e o p1 passa de 120, com a mesma nitidez (SSIM igual com texto rolando).
        (string filtro, string codec) = m.Fabricante switch
        {
            0x10DE => (captura, $"-c:v hevc_nvenc -preset p1 -tune ull -rc vbr -cq 20 -b:v 0 -zerolatency 1 -delay 0 -spatial-aq 1 {comum}"),
            0x1002 => (captura, $"-c:v hevc_amf -usage ultralowlatency -rc cbr {taxa}"),
            _ => (captura + ",hwmap=derive_device=qsv,format=qsv", $"-c:v hevc_qsv -preset veryfast -async_depth 1 -low_delay_brc 1 {taxa}"),
        };
        // O nivel sai como 6.1 por causa do limite de captura; o real (ate 2752x2064 a 120) e 5.2, que o iPad decodifica.
        var psi = new ProcessStartInfo(exe,
            $"-hide_banner -loglevel warning -nostats -init_hw_device d3d11va=dx:{m.Adaptador} -filter_hw_device dx " +
            $"-filter_complex \"{filtro}\" -fps_mode passthrough {codec} -bsf:v hevc_metadata=level=5.2 " +
            // Com a fila padrao, um aparelho atrasado receberia 13 quadros velhos antes do atual; assim sao 6.
            "-thread_queue_size 1 -an -f flv -flvflags no_duration_filesize -flush_packets 1 pipe:1")
        {
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            UseShellExecute = false, CreateNoWindow = true,
        };
        _p = Process.Start(psi)!;
        try { _p.PriorityClass = ProcessPriorityClass.High; } catch (Exception) { /* ja encerrou */ }
        _p.ErrorDataReceived += (_, e) =>
        {
            if (string.IsNullOrWhiteSpace(e.Data)) return;
            UltimoErro = e.Data;
            Registro.Escrever("ffmpeg: " + e.Data);
        };
        _p.BeginErrorReadLine();
        _s = new BufferedStream(_p.StandardOutput.BaseStream, 64 * 1024);
        var cab = new byte[13];
        using var vigia = new Timer(_ => Encerrar(), null, 1800, Timeout.Infinite); // logo apos ligar o monitor a captura pode travar; refazer resolve
        try
        {
            _s.ReadExactly(cab);
            if (cab[0] != 'F' || cab[1] != 'L' || cab[2] != 'V') throw new InvalidDataException("Saida inesperada do ffmpeg");
        }
        catch { Dispose(); throw; }
    }

    public readonly record struct Pacote(bool EhConfig, bool Chave, ReadOnlyMemory<byte> Dados);

    /// Bloqueia ate o proximo pacote; lanca EndOfStreamException quando o ffmpeg termina.
    public Pacote Ler()
    {
        Span<byte> cab = stackalloc byte[11];
        while (true)
        {
            _s.ReadExactly(cab);
            int n = (cab[1] << 16) | (cab[2] << 8) | cab[3];
            var d = new byte[n + 4];
            _s.ReadExactly(d);
            if (cab[0] != 9 || n < 5 || (d[0] & 0x80) == 0) continue; // so video no formato estendido (HEVC)
            bool chave = ((d[0] >> 4) & 7) == 1;
            switch (d[0] & 0x0F)
            {
                case 0: return new(true, false, d.AsMemory(5, n - 5));
                case 1: return new(false, chave, d.AsMemory(8, n - 8));
                case 3: return new(false, chave, d.AsMemory(5, n - 5));
            }
        }
    }

    public void Dispose()
    {
        Encerrar();
        _p.Dispose();
    }

    void Encerrar()
    {
        try { if (!_p.HasExited) _p.Kill(); } catch (Exception) { /* ja encerrou */ }
    }
}
