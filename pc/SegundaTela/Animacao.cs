using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SegundaTela;

/// Janela de teste que se mexe a cada atualizacao da tela e informa a taxa que conseguiu.
/// Serve de referencia: a transmissao nao pode ter mais quadros do que a imagem original.
static class Animacao
{
    [System.Runtime.InteropServices.DllImport("user32")]
    static extern bool SetWindowPos(nint h, nint depois, int x, int y, int l, int a, uint flags);

    public static int Rodar(bool naVirtual, bool contarToque, int segundos)
    {
        var tela = new Canvas { Background = Brushes.White };
        var barra = new System.Windows.Shapes.Rectangle { Width = 60, Height = 400, Fill = Brushes.Crimson };
        var numero = new TextBlock { FontSize = 60, Margin = new Thickness(10) };
        tela.Children.Add(barra);
        tela.Children.Add(numero);
        var j = new Window
        {
            Content = tela, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
            Topmost = true, ShowActivated = false, Width = 700, Height = 400, Left = 40, Top = 40,
        };
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        var h = new System.Windows.Interop.WindowInteropHelper(j).EnsureHandle();
        if (naVirtual)
        {
            var m = Telas.Listar().FirstOrDefault(m => !m.Principal) ?? throw new InvalidOperationException("So ha uma tela ativa");
            SetWindowPos(h, 0, m.X + 40, m.Y + 40, 1400, 800, 0x14);
        }
        int desceu = 0, moveu = 0, subiu = 0;
        if (contarToque)
        {
            j.ShowActivated = true;
            j.WindowState = WindowState.Maximized;
            // Le as mensagens de ponteiro do Windows, porque o WPF nao percebe um dispositivo de toque criado depois dele.
            System.Windows.Interop.HwndSource.FromHwnd(h).AddHook((nint _, int msg, nint w, nint l, ref bool _) =>
            {
                if (msg is not (0x245 or 0x246 or 0x247)) return 0;
                if (msg == 0x245) moveu++; else if (msg == 0x246) desceu++; else subiu++;
                if (msg != 0x245) Registro.Escrever($"toque {(msg == 0x246 ? "desceu" : "subiu")} em {(short)l},{(short)(l >> 16)}");
                return 0;
            });
            j.Closed += (_, _) => Registro.Escrever($"toques: {desceu} desceu, {moveu} moveu, {subiu} subiu; janela {j.ActualWidth}x{j.ActualHeight}");
        }
        int n = 0, ultimo = 0;
        bool fechando = false;
        var t = Stopwatch.StartNew();
        TimeSpan anterior = default, segundo = default;
        CompositionTarget.Rendering += (_, e) =>
        {
            var agora = ((RenderingEventArgs)e).RenderingTime;
            if (agora == anterior) return;
            anterior = agora;
            Canvas.SetLeft(barra, ++n * 7 % 640);
            numero.Text = n.ToString();
            if (t.Elapsed - segundo >= TimeSpan.FromSeconds(1))
            {
                Registro.Escrever($"animacao: {(n - ultimo) / (t.Elapsed - segundo).TotalSeconds:F0} fps");
                (ultimo, segundo) = (n, t.Elapsed);
            }
            if (t.Elapsed.TotalSeconds > segundos && !fechando) { fechando = true; j.Close(); }
        };
        return app.Run(j);
    }
}
