using System.Text.Json;

namespace SegundaTela;

static class Registro
{
    static readonly object Trava = new();
    public static readonly string Pasta = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SegundaTela");
    public static readonly string Arquivo = Path.Combine(Pasta, "log.txt");
    public static bool NoConsole;

    public static void Escrever(string texto)
    {
        lock (Trava)
        {
            var linha = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {texto}";
            if (NoConsole) Console.WriteLine(linha);
            try
            {
                Directory.CreateDirectory(Pasta);
                if (File.Exists(Arquivo) && new FileInfo(Arquivo).Length > 1_000_000) File.Move(Arquivo, Arquivo + ".antigo", true);
                File.AppendAllText(Arquivo, linha + Environment.NewLine);
            }
            catch (IOException) { /* o log nunca pode derrubar a transmissao */ }
        }
    }
}

sealed class Preferencias
{
    public bool Espelhar { get; set; }
    public Posicao Posicao { get; set; } = Posicao.Direita;
    public int Fps { get; set; } = 120;
    public int Mbps { get; set; } = 80;
    /// Tamanho dos textos no aparelho, em %.
    public int Tamanho { get; set; } = 200;
    public bool AceitarToque { get; set; } = true;
    /// Quando o app vence em cada aparelho.
    public Dictionary<string, DateTime> Vencimentos { get; set; } = [];

    static string Caminho => Path.Combine(Registro.Pasta, "config.json");

    public static Preferencias Carregar()
    {
        try { return JsonSerializer.Deserialize<Preferencias>(File.ReadAllText(Caminho)) ?? new(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    public void Salvar()
    {
        Directory.CreateDirectory(Registro.Pasta);
        File.WriteAllText(Caminho, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }
}
