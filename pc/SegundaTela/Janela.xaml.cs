using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace SegundaTela;

public partial class Janela : Window
{
    const string ChaveInicio = @"Software\Microsoft\Windows\CurrentVersion\Run";

    readonly Preferencias _pref = Preferencias.Carregar();
    readonly Sessao _sessao;
    readonly CancellationTokenSource _fim = new();
    readonly Forms.NotifyIcon _bandeja;
    readonly Task _tarefa;
    readonly bool _pronta;
    readonly System.Windows.Threading.DispatcherTimer _lembrete = new() { Interval = TimeSpan.FromMinutes(10) };
    DateTime _lembrado;
    bool _saindo;

    public Janela(bool minimizado)
    {
        InitializeComponent();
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

        _sessao = new Sessao(_pref);
        _sessao.AoMudar += e => Dispatcher.BeginInvoke(() => MostrarEstado(e));
        _sessao.AoMedir += m => Dispatcher.BeginInvoke(() =>
        {
            NFps.Text = m.Fps.ToString();
            NLat.Text = $"{m.LatenciaMs:F0} ms";
            NMbps.Text = $"{m.Mbps:F0}";
        });
        if (Codificador.AcharFfmpeg() is null)
            MostrarEstado(new(Fase.Erro, "Não encontrei o ffmpeg.exe. Coloque-o na pasta do SegundaTela e abra de novo."));
        _tarefa = Codificador.AcharFfmpeg() is null ? Task.CompletedTask : Task.Run(() => _sessao.RodarAsync(_fim.Token));
        if (!minimizado) Show();
    }

    static void Selecionar(ComboBox c, int valor) =>
        c.SelectedItem = c.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == valor.ToString()) ?? c.Items[0];

    static int Escolhido(ComboBox c) => int.Parse((string)((ComboBoxItem)c.SelectedItem).Tag);

    void MostrarEstado(Estado e)
    {
        Titulo.Text = e.Fase switch
        {
            Fase.SemServico => "Falta o suporte da Apple",
            Fase.SemCabo => "Conecte o iPad ou iPhone",
            Fase.AppFechado => "Abra o app no aparelho",
            Fase.Conectando => "Conectando",
            Fase.Transmitindo => e.Ipad!.nome,
            _ => "Algo deu errado",
        };
        Detalhe.Text = e.Fase == Fase.Transmitindo
            ? $"{e.Texto} {e.Tela!.Largura} × {e.Tela.Altura}, até {Math.Min(_pref.Fps, e.Ipad!.hz)} Hz."
            : e.Texto;
        Numeros.Visibility = e.Fase == Fase.Transmitindo ? Visibility.Visible : Visibility.Collapsed;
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
        if (sender != KToque) _sessao.Reiniciar();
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
        if (ok) _sessao.Reiniciar();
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
        Telas.DesligarVirtual();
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
