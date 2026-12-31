import Foundation

/// Mensagem = [u32 tamanho LE][u8 tipo][dados]; o tamanho conta o tipo e os dados.
/// O mesmo formato esta em pc/SegundaTela/Protocolo.cs.
enum Tipo {
    static let config: UInt8 = 1
    static let quadro: UInt8 = 2
    static let ola: UInt8 = 0x10
    static let confirmacao: UInt8 = 0x11
    static let toque: UInt8 = 0x12
    static let pedirChave: UInt8 = 0x13
    static let saude: UInt8 = 0x14
}

let portaPadrao: UInt16 = 27500
let tamanhoMaximo = 32 * 1024 * 1024

extension Data {
    func u16(_ i: Int) -> Int {
        let b = startIndex + i
        return Int(self[b]) | Int(self[b + 1]) << 8
    }

    func u32(_ i: Int) -> UInt32 { UInt32(u16(i)) | UInt32(u16(i + 2)) << 16 }

    mutating func anexar(_ v: UInt16) {
        append(UInt8(v & 0xFF))
        append(UInt8(v >> 8))
    }

    mutating func anexar(_ v: UInt32) {
        anexar(UInt16(v & 0xFFFF))
        anexar(UInt16(v >> 16))
    }
}

func montar(_ tipo: UInt8, _ dados: Data = Data()) -> Data {
    var m = Data(capacity: 5 + dados.count)
    m.anexar(UInt32(dados.count + 1))
    m.append(tipo)
    m.append(dados)
    return m
}
