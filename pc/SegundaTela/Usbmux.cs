using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;
using System.Xml.Linq;

namespace SegundaTela;

record Aparelho(int Id, string Serial, int Produto)
{
    public bool EhIpad => Produto == 0x12AB;
    public string Tipo => EhIpad ? "iPad" : "iPhone";
}

/// Fala com o "Apple Mobile Device Service", que abre um tunel TCP ate o iPad por dentro do cabo USB.
static class Usbmux
{
    const int PortaServico = 27015;

    static async Task<TcpClient> AbrirAsync(CancellationToken ct)
    {
        var c = new TcpClient { NoDelay = true, SendBufferSize = 256 * 1024, ReceiveBufferSize = 64 * 1024 };
        try { await c.ConnectAsync("127.0.0.1", PortaServico, ct); return c; }
        catch { c.Dispose(); throw; }
    }

    static async Task<XElement> PedirAsync(Stream s, string tipo, string extra, CancellationToken ct)
    {
        var xml = Encoding.UTF8.GetBytes(
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?><plist version=\"1.0\"><dict>" +
            $"<key>MessageType</key><string>{tipo}</string>" +
            "<key>ClientVersionString</key><string>SegundaTela</string>" +
            "<key>ProgName</key><string>SegundaTela</string>" +
            "<key>kLibUSBMuxVersion</key><integer>3</integer>" + extra + "</dict></plist>");
        var m = new byte[16 + xml.Length];
        BinaryPrimitives.WriteInt32LittleEndian(m, m.Length);
        BinaryPrimitives.WriteInt32LittleEndian(m.AsSpan(4), 1);
        BinaryPrimitives.WriteInt32LittleEndian(m.AsSpan(8), 8);
        BinaryPrimitives.WriteInt32LittleEndian(m.AsSpan(12), 1);
        xml.CopyTo(m, 16);
        await s.WriteAsync(m, ct);

        var cab = new byte[16];
        await s.ReadExactlyAsync(cab, ct);
        int n = BinaryPrimitives.ReadInt32LittleEndian(cab) - 16;
        if (n is < 0 or > 4 * 1024 * 1024) throw new InvalidDataException("Resposta invalida do servico da Apple");
        var corpo = new byte[n];
        await s.ReadExactlyAsync(corpo, ct);
        // XElement.Parse rejeita o DOCTYPE do plist; o leitor abaixo o ignora sem buscar a DTD.
        using var leitor = System.Xml.XmlReader.Create(new MemoryStream(corpo),
            new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Ignore, XmlResolver = null });
        return XDocument.Load(leitor).Root!.Element("dict")!;
    }

    static XElement? Valor(XElement dict, string chave) =>
        dict.Elements("key").FirstOrDefault(k => k.Value == chave)?.ElementsAfterSelf().FirstOrDefault();

    /// So devolve aparelhos ligados por cabo; os que aparecem por Wi-Fi ficam de fora.
    public static async Task<List<Aparelho>> ListarAsync(CancellationToken ct)
    {
        using var c = await AbrirAsync(ct);
        var r = await PedirAsync(c.GetStream(), "ListDevices", "", ct);
        var lista = new List<Aparelho>();
        foreach (var d in Valor(r, "DeviceList")?.Elements("dict") ?? [])
        {
            if (Valor(d, "Properties") is not { } p || Valor(p, "ConnectionType")?.Value != "USB") continue;
            _ = int.TryParse(Valor(p, "ProductID")?.Value, out int produto);
            lista.Add(new(int.Parse(Valor(d, "DeviceID")!.Value), Valor(p, "SerialNumber")?.Value ?? "", produto));
        }
        return [.. lista.OrderByDescending(a => a.EhIpad)];
    }

    /// Devolve null quando o app do iPad nao esta aberto (porta recusada).
    public static async Task<TcpClient?> ConectarAsync(Aparelho a, ushort porta, CancellationToken ct)
    {
        var c = await AbrirAsync(ct);
        try
        {
            int invertida = ((porta & 0xFF) << 8) | (porta >> 8);
            var r = await PedirAsync(c.GetStream(), "Connect",
                $"<key>DeviceID</key><integer>{a.Id}</integer><key>PortNumber</key><integer>{invertida}</integer>", ct);
            if (Valor(r, "Number")?.Value == "0") return c;
            c.Dispose();
            return null;
        }
        catch { c.Dispose(); throw; }
    }
}
