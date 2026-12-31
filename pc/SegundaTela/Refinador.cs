using System.Diagnostics;
using Forms = System.Windows.Forms;

namespace SegundaTela;

/// A captura so entrega quadros quando a tela muda, entao a ultima imagem de um movimento ficaria borrada.
/// Um ponto quase invisivel no canto muda de cor para gerar quadros extras ate a imagem ficar nitida.
sealed class Refinador : IDisposable
{
    const int QuadroNitido = 12_000;  // bytes: abaixo disto o codificador ja nao tem o que melhorar
    const int Iguais = 3;             // no p1 nem uma tela parada fica abaixo do limite; ai basta o tamanho parar de cair
    const int MaxExtras = 40;

    sealed class Ponto : Forms.Form
    {
        protected override bool ShowWithoutActivation => true;
        protected override Forms.CreateParams CreateParams
        {
            get
            {
                var p = base.CreateParams;
                p.ExStyle |= 0x08000000 | 0x80 | 0x20 | 0x8; // sem foco, fora do Alt+Tab, ignora cliques, sempre visivel
                return p;
            }
        }
    }

    readonly Ponto _ponto;
    readonly ManualResetEventSlim _pronto = new();
    long _ultimoQuadro;
    int _ultimoTamanho, _extras, _iguais;
    volatile bool _comecou;

    public Refinador(Monitor m)
    {
        Ponto? p = null;
        var t = new Thread(() =>
        {
            p = new Ponto
            {
                FormBorderStyle = Forms.FormBorderStyle.None, StartPosition = Forms.FormStartPosition.Manual, ShowInTaskbar = false,
                MinimumSize = new(1, 1), Bounds = new(m.X + m.Largura - 1, m.Y + m.Altura - 1, 1, 1), BackColor = System.Drawing.Color.Black,
            };
            var relogio = new Forms.Timer { Interval = 10 };
            relogio.Tick += (_, _) => Verificar();
            p.Shown += (_, _) => { relogio.Start(); _pronto.Set(); };
            Forms.Application.Run(p);
            relogio.Dispose();
        }) { IsBackground = true, Name = "Refinador" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        _pronto.Wait(3000);
        _ponto = p!;
    }

    public void Anotar(int tamanho)
    {
        _comecou = true;
        int antes = Interlocked.Exchange(ref _ultimoTamanho, tamanho);
        Volatile.Write(ref _iguais, Math.Abs(tamanho - antes) <= antes / 50 ? _iguais + 1 : 0);
        // Um quadro que chega logo apos outro e movimento de verdade, e renova a cota de extras.
        if (Stopwatch.GetElapsedTime(Interlocked.Exchange(ref _ultimoQuadro, Stopwatch.GetTimestamp())).TotalMilliseconds < 10)
            Volatile.Write(ref _extras, 0);
    }

    void Verificar()
    {
        // Ate o primeiro quadro, muda sempre: a captura de uma tela parada so comeca quando algo se mexe nela.
        if (_comecou)
        {
            if (Volatile.Read(ref _ultimoTamanho) <= QuadroNitido || Volatile.Read(ref _iguais) >= Iguais || Volatile.Read(ref _extras) >= MaxExtras) return;
            if (Stopwatch.GetElapsedTime(Interlocked.Read(ref _ultimoQuadro)).TotalMilliseconds < 12) return;
        }
        Interlocked.Increment(ref _extras);
        _ponto.BackColor = _ponto.BackColor.R == 0 ? System.Drawing.Color.FromArgb(2, 2, 2) : System.Drawing.Color.Black;
        _ponto.Update();
    }

    public void Dispose()
    {
        try { if (_ponto.IsHandleCreated) _ponto.BeginInvoke(_ponto.Close); }
        catch (InvalidOperationException) { /* a janela ja fechou */ }
        _pronto.Dispose();
    }
}
