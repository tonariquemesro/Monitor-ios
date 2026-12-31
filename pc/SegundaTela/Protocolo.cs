using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text.Json;

namespace SegundaTela;

/// Mensagem = [u32 tamanho LE][u8 tipo][dados]; o tamanho conta o tipo e os dados.
/// O mesmo formato esta em ipad/Fontes/Protocolo.swift.
static class Protocolo
{
    public const ushort Porta = 27500;

    // PC -> iPad
    public const byte Config = 1;     // u16 largura, u16 altura, u16 fps, hvcC
    public const byte Quadro = 2;     // u8 chave, u32 sequencia, NALs com prefixo de tamanho

    // iPad -> PC
    public const byte Ola = 0x10;          // JSON
    public const byte Confirmacao = 0x11;  // u32 sequencia do quadro ja decodificado
    public const byte Toque = 0x12;        // u8 n, n x 12 bytes
    public const byte PedirChave = 0x13;
    public const byte Saude = 0x14;        // uma vez por segundo: u16 quadros mostrados, u16 falhas, u16 recuperacoes

    public const int TamanhoMaximoRecebido = 64 * 1024;

    public static byte[] Montar(byte tipo, ReadOnlySpan<byte> cabecalho, ReadOnlySpan<byte> dados)
    {
        var m = new byte[5 + cabecalho.Length + dados.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(m, (uint)(m.Length - 4));
        m[4] = tipo;
        cabecalho.CopyTo(m.AsSpan(5));
        dados.CopyTo(m.AsSpan(5 + cabecalho.Length));
        return m;
    }

    public static async Task<(byte tipo, byte[] dados)> LerAsync(Stream s, CancellationToken ct)
    {
        var cab = new byte[5];
        await s.ReadExactlyAsync(cab, ct);
        uint n = BinaryPrimitives.ReadUInt32LittleEndian(cab);
        if (n is 0 or > TamanhoMaximoRecebido) throw new InvalidDataException($"Mensagem invalida ({n} bytes)");
        var dados = new byte[n - 1];
        await s.ReadExactlyAsync(dados, ct);
        return (cab[4], dados);
    }
}

record InfoIpad(string nome, int largura, int altura, int hz, string versao)
{
    public static InfoIpad Ler(byte[] json)
    {
        var i = JsonSerializer.Deserialize<InfoIpad>(json) ?? throw new InvalidDataException("Apresentacao vazia");
        if (i.largura is < 640 or > 8192 || i.altura is < 480 or > 8192 || i.hz is < 24 or > 240)
            throw new InvalidDataException("Apresentacao com valores fora do esperado");
        return i;
    }
}
