import Foundation

/// Espera o PC em 127.0.0.1. O cabo USB entrega a conexao por esse endereco, e nada vindo
/// do Wi-Fi consegue chegar nele: a transmissao so funciona pelo cabo.
final class Servidor {
    var aoConectar: (() -> Data)?
    var aoReceber: ((UInt8, Data) -> Void)?
    var aoDesconectar: (() -> Void)?

    private let trava = NSLock()
    private let filaEnvio = DispatchQueue(label: "envio", qos: .userInteractive)
    private var escuta: Int32 = -1
    private var cliente: Int32 = -1

    func iniciar() {
        trava.lock()
        defer { trava.unlock() }
        guard escuta < 0 else { return }

        let s = socket(AF_INET, SOCK_STREAM, 0)
        guard s >= 0 else { return }
        var sim: Int32 = 1
        setsockopt(s, SOL_SOCKET, SO_REUSEADDR, &sim, socklen_t(MemoryLayout<Int32>.size))
        var e = sockaddr_in()
        e.sin_len = UInt8(MemoryLayout<sockaddr_in>.size)
        e.sin_family = sa_family_t(AF_INET)
        e.sin_port = portaPadrao.bigEndian
        e.sin_addr.s_addr = UInt32(0x7F00_0001).bigEndian // 127.0.0.1
        let ok = withUnsafePointer(to: &e) {
            $0.withMemoryRebound(to: sockaddr.self, capacity: 1) { bind(s, $0, socklen_t(MemoryLayout<sockaddr_in>.size)) }
        }
        guard ok == 0, listen(s, 1) == 0 else {
            NSLog("SegundaTela: nao abriu a porta (erro %d)", errno)
            close(s)
            return
        }
        escuta = s
        let t = Thread { [weak self] in self?.aceitar(s) }
        t.qualityOfService = .userInteractive
        t.start()
    }

    func parar() {
        trava.lock()
        let (e, c) = (escuta, cliente)
        escuta = -1
        if e >= 0 { shutdown(e, SHUT_RDWR); close(e) }
        if c >= 0 { shutdown(c, SHUT_RDWR) } // quem fecha e a thread que esta lendo
        trava.unlock()
    }

    func enviar(_ m: Data) {
        filaEnvio.async { [self] in
            trava.lock()
            let c = cliente
            trava.unlock()
            guard c >= 0 else { return }
            m.withUnsafeBytes { b in
                var feito = 0
                while feito < b.count {
                    let n = send(c, b.baseAddress! + feito, b.count - feito, 0)
                    if n <= 0 { return }
                    feito += n
                }
            }
        }
    }

    private func aceitar(_ s: Int32) {
        while true {
            let c = accept(s, nil, nil)
            if c < 0 {
                if errno == EINTR || errno == ECONNABORTED { continue }
                return
            }
            var sim: Int32 = 1
            var folga: Int32 = 1024 * 1024
            setsockopt(c, IPPROTO_TCP, TCP_NODELAY, &sim, socklen_t(MemoryLayout<Int32>.size))
            setsockopt(c, SOL_SOCKET, SO_NOSIGPIPE, &sim, socklen_t(MemoryLayout<Int32>.size))
            setsockopt(c, SOL_SOCKET, SO_RCVBUF, &folga, socklen_t(MemoryLayout<Int32>.size))
            trava.lock()
            let ativo = escuta == s
            if ativo { cliente = c }
            trava.unlock()
            guard ativo else { close(c); return }

            if let ola = aoConectar?() { enviar(ola) }
            ler(c)
            trava.lock()
            cliente = -1
            trava.unlock()
            filaEnvio.sync {} // nenhum envio pode usar o numero do socket depois do close
            close(c)
            aoDesconectar?()
        }
    }

    private func ler(_ c: Int32) {
        while let cab = lerExato(c, 5) {
            let n = Int(cab.u32(0))
            guard n >= 1, n <= tamanhoMaximo, let d = lerExato(c, n - 1) else { return }
            autoreleasepool { aoReceber?(cab[4], d) }
        }
    }

    private func lerExato(_ c: Int32, _ n: Int) -> Data? {
        if n == 0 { return Data() }
        var d = Data(count: n)
        let ok = d.withUnsafeMutableBytes { b -> Bool in
            var feito = 0
            while feito < n {
                let r = recv(c, b.baseAddress! + feito, n - feito, 0)
                if r <= 0 { return false }
                feito += r
            }
            return true
        }
        return ok ? d : nil
    }
}
