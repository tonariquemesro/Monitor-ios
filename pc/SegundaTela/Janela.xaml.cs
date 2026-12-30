using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace SegundaTela;

public partial class Janela : Window
{
    const string ChaveInicio = @"Software\Microsoft\Windows\CurrentVersion\Run";

    readonly Preferencias _pref = Preferencias.Carregar();
    readonly Central _central;
    readonly CancellationTokenSource _fim = new();
    readonly Forms.NotifyIcon _bandeja;
    readonly Task _tarefa;
    readonly bool _pronta;
    readonly System.Windows.Threading.DispatcherTimer _lembrete = new() { Interval = TimeSpan.FromMinutes(10) };
    DateTime _lembrado;
    bool _saindo;

    internal Janela(bool minimizado, (string, int)[] diretos)
    {
        InitializeComponent();
        // A janela cresce com o status; nunca passa da altura da tela nem fica escondida atras da barra de tarefas.
        MaxHeight = SystemParameters.WorkArea.Height;
        SizeChanged += (_, _) => { if (Top + ActualHeight > SystemParameters.WorkArea.Bottom && Top < SystemParameters.WorkArea.Bottom) Top = Math.Max(SystemParameters.WorkArea.Top, SystemParameters.WorkArea.Bottom - ActualHeight); };
        CModo.SelectedIndex = _pref.Espelhar ? 1 : 0;
        CPosicao.SelectedIndex = (int)_pref.Posicao;
        Selecionar(CFps, _pref.Fps);
        Selecionar(CQualidade, _pref.Mbps);
        Selecionar(CTamanho, _pref.Tamanho);
        KToque.IsChecked = _pref.AceitarToque;
        using (var k = Registry.CurrentUser.OpenSubKey(ChaveInicio)) KIniciar.IsChecked = k?.GetValue("SegundaTela") != null;
        CPosicao.IsEnabled = CTamanho.IsEnabled = !_pref.Espelhar;
        AtualizarPainelDriver();
        MostrarValidade();
        _pronta = true;

        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Abrir", null, (_, _) => Mostrar());
        menu.Items.Add("Sair", null, (_, _) => Sair());
        _bandeja = new Forms.NotifyIcon
        {
            Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!), Text = "SegundaTela", Visible = true, ContextMenuStrip = menu,
        };
        _bandeja.DoubleClick += (_, _) => Mostrar();
        _bandeja.BalloonTipClicked += (_, _) => Mostrar();
        _lembrete.Tick += (_, _) => Lembrar();
        _lembrete.Start();

        _central = new Central(_pref) { Diretos = diretos };
        _central.AoMudar += q => Dispatcher.BeginInvoke(() => MostrarSituacao(q));
        MostrarSituacao(new(false, [], Cabos.Nenhum));
        bool temFfmpeg = Codificador.AcharFfmpeg() != null;
        if (!temFfmpeg) MostrarErro("Algo deu errado", "Não encontrei o ffmpeg.exe. Coloque-o na pasta do SegundaTela e abra de novo.");
        _tarefa = temFfmpeg ? Task.Run(() => _central.RodarAsync(_fim.Token)) : Task.CompletedTask;
        if (!minimizado) Show();
    }

    static void Selecionar(ComboBox c, int valor) =>
        c.SelectedItem = c.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == valor.ToString()) ?? c.Items[0];

    static int Escolhido(ComboBox c) => int.Parse((string)((ComboBoxItem)c.SelectedItem).Tag);

    record LinhaTela(Brush Cor, string Nome, string Texto, string Detalhe)
    {
        public Visibility VerDetalhe => Detalhe == "" ? Visibility.Collapsed : Visibility.Visible;
    }

    static readonly Brush Verde = Brushes.LimeGreen, Amarelo = Brushes.Orange, Cinza = Brushes.Gray;

    void MostrarErro(string titulo, string texto)
    {
        Titulo.Text = titulo;
        Detalhe.Text = texto;
        Detalhe.Visibility = Visibility.Visible;
    }

    LinhaTela Descrever(Linha l)
    {
        var e = l.Estado;
        var partes = new List<string> { l.PeloHub ? "Pelo hub" : "Direto no PC" };
        if (e.Tela is { } t) partes.Add($"{t.Largura} × {t.Altura}");
        if (l.Medidas is { } m) partes.Add($"{m.Fps} quadros/s, {m.LatenciaMs:F0} ms");
        return new(e.Fase == Fase.Transmitindo ? Verde : Amarelo, l.Aparelho.Tipo, "Conectado. " + e.Texto, string.Join("  ·  ", partes));
    }

    static LinhaTela DescreverHub(Quadro q)
    {
        if (!q.Cabos.TemHub) return new(Cinza, "Hub", "Não conectado", "");
        var nele = q.Linhas.Where(l => l.PeloHub).Select(l => l.Aparelho.Tipo).ToList();
        if (nele.Count > 0) return new(Verde, "Hub", "Conectado, com " + string.Join(" e ", nele) + ".", "");
        return q.Cabos.FalhaNoHub
            ? new(Amarelo, "Hub", "Conectado, mas o Windows não reconheceu o que foi ligado nele.", "Tente outro cabo ou outra entrada do hub.")
            : new(Amarelo, "Hub", "Conectado, mas nenhum iPhone ou iPad aparece nele.",
                "Use uma entrada USB de dados do hub. A entrada tipo C marcada PD costuma ser só para o carregador.");
    }

    void MostrarSituacao(Quadro q)
    {
        var linhas = new List<LinhaTela>();
        foreach (bool ipad in new[] { false, true })
        {
            var destes = q.Linhas.Where(l => l.Aparelho.EhIpad == ipad).ToList();
            if (destes.Count == 0) linhas.Add(new(Cinza, ipad ? "iPad" : "iPhone", "Não conectado", ""));
            else linhas.AddRange(destes.Select(Descrever));
        }
        linhas.Add(DescreverHub(q));
        if (Situacao.ItemsSource is not List<LinhaTela> antes || !antes.SequenceEqual(linhas)) Situacao.ItemsSource = linhas;

        if (q.SemServico)
        {
            MostrarErro("Falta o suporte da Apple", "Instale o app Dispositivos Apple pela Microsoft Store.");
            return;
        }
        Detalhe.Visibility = Visibility.Collapsed;
        var tipos = q.Linhas.Select(l => l.Aparelho.Tipo).Reverse().ToList();
        string titulo = tipos.Count switch
        {
            0 => "Nenhum aparelho conectado",
            1 => tipos[0] + " conectado",
            _ => string.Join(" e ", tipos) + " conectados",
        };
        if (Titulo.Text != titulo) Titulo.Text = titulo;
        AtualizarPainelDriver();
    }

    void AtualizarPainelDriver() =>
        PainelDriver.Visibility = !_pref.Espelhar && !Telas.VirtualInstalado ? Visibility.Visible : Visibility.Collapsed;

    void Mudou(object sender, RoutedEventArgs e)
    {
        if (!_pronta) return;
        _pref.Espelhar = CModo.SelectedIndex == 1;
        _pref.Posicao = (Posicao)CPosicao.SelectedIndex;
        _pref.Fps = Escolhido(CFps);
        _pref.Mbps = Escolhido(CQualidade);
        _pref.Tamanho = Escolhido(CTamanho);
        _pref.AceitarToque = KToque.IsChecked == true;
        _pref.Salvar();
        CPosicao.IsEnabled = CTamanho.IsEnabled = !_pref.Espelhar;
        AtualizarPainelDriver();
        if (sender != KToque) _central.Reiniciar();
    }

    void MudouInicio(object sender, RoutedEventArgs e)
    {
        using var k = Registry.CurrentUser.CreateSubKey(ChaveInicio);
        if (KIniciar.IsChecked == true) k.SetValue("SegundaTela", $"\"{Environment.ProcessPath}\" --minimizado");
        else k.DeleteValue("SegundaTela", false);
    }

    async void InstalarDriver(object sender, RoutedEventArgs e)
    {
        BotaoDriver.IsEnabled = false;
        BotaoDriver.Content = "Instalando";
        var (ok, texto) = await DriverVirtual.PedirAsync("--instalar-driver");
        BotaoDriver.IsEnabled = true;
        BotaoDriver.Content = "Instalar o driver";
        AtualizarPainelDriver();
        if (ok) _central.Reiniciar();
        else MessageBox.Show(this, texto, "Driver de monitor virtual", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    void MostrarValidade() => Validade.Text = _pref.Vencimentos.Count == 0
        ? "Ligue o iPhone, o iPad ou os dois no cabo, desbloqueie e clique em Instalar."
        : string.Join("\n", _pref.Vencimentos.OrderBy(i => i.Value).Select(i => i.Value < DateTime.Now
            ? $"{i.Key}: venceu em {i.Value:dd/MM}. Ligue no cabo e clique em Instalar."
            : $"{i.Key}: funciona até {i.Value:dd/MM 'às' HH:mm}."));

    /// Avisa uma vez por dia quando faltar menos de um dia e meio para o app vencer.
    void Lembrar()
    {
        if (BotaoInstalar.IsEnabled) MostrarValidade();
        if (_lembrado.Date == DateTime.Today) return;
        var perto = _pref.Vencimentos.Where(i => i.Value < DateTime.Now.AddHours(36)).Select(i => i.Key).ToList();
        if (perto.Count == 0) return;
        _lembrado = DateTime.Now;
        _bandeja.ShowBalloonTip(8000, "Hora de renovar o app", $"Ligue no cabo: {string.Join(" e ", perto)}. Depois clique em Instalar no SegundaTela.", Forms.ToolTipIcon.Info);
    }

    async void InstalarApp(object sender, RoutedEventArgs e)
    {
        BotaoInstalar.IsEnabled = false;
        BotaoInstalar.Content = "Instalando";
        string fim;
        try
        {
            var robo = new Instalador(t => Dispatcher.BeginInvoke(() => Validade.Text = t));
            var (feitos, falhas) = await Task.Run(() => robo.Rodar(_fim.Token));
            foreach (var (nome, vence) in feitos) _pref.Vencimentos[nome] = vence;
            if (feitos.Count > 0) _pref.Salvar();
            fim = falhas.Count == 0 ? "" : "Não consegui instalar em " + string.Join(". ", falhas) + ".";
        }
        catch (Instalador.Falha f) { fim = f.Message; }
        catch (OperationCanceledException) { return; }
        catch (Exception x) { Registro.Escrever(x.ToString()); fim = "Algo deu errado: " + x.Message; }
        BotaoInstalar.IsEnabled = true;
        BotaoInstalar.Content = "Instalar";
        MostrarValidade();
        if (fim != "") Validade.Text = fim;
        Mostrar();
    }

    void Mostrar() { Show(); WindowState = WindowState.Normal; Activate(); }

    async void Sair()
    {
        if (_saindo) return;
        _saindo = true;
        _bandeja.Visible = false;
        Hide();
        _fim.Cancel();
        await Task.WhenAny(_tarefa, Task.Delay(4000));
        Telas.DesligarTudo();
        _bandeja.Dispose();
        Application.Current.Shutdown();
    }

    /// Fechar a janela so a esconde: a transmissao continua, e "Sair" fica no icone perto do relogio.
    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_saindo)
        {
            e.Cancel = true;
            Hide();
            _bandeja.ShowBalloonTip(3000, "SegundaTela continua aberto", "Para encerrar, use o ícone perto do relógio.", Forms.ToolTipIcon.None);
        }
        base.OnClosing(e);
    }
}
