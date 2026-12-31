import AVFoundation
import UIKit
import VideoToolbox

/// Camada que mostra os quadros ja decodificados.
final class CamadaVideo: UIView {
    override class var layerClass: AnyClass { AVSampleBufferDisplayLayer.self }
    var camada: AVSampleBufferDisplayLayer { layer as! AVSampleBufferDisplayLayer }

    override init(frame: CGRect) {
        super.init(frame: frame)
        backgroundColor = .black
        camada.videoGravity = .resizeAspect
        isMultipleTouchEnabled = true
    }

    required init?(coder: NSCoder) { fatalError("sem storyboard") }
}

/// Decodifica HEVC no chip do aparelho e entrega uma imagem a cada atualizacao da tela.
///
/// A confirmacao ao PC sai depois de decodificar: se o chip nao acompanha, o PC manda menos em vez de formar fila.
/// Se o chip der erro ou parar de responder, a decodificacao recomeca do zero com um quadro completo.
final class Video {
    /// O que aconteceu desde a ultima consulta; vai para o registro do PC.
    struct Saude { var mostrados = 0, falhas = 0, recuperacoes = 0 }

    var aoConfirmar: ((UInt32) -> Void)?
    var aoPrecisarDeChave: (() -> Void)?
    /// Imagens que podem esperar a vez. Os quadros chegam em ritmo irregular: sem folga, dois na mesma atualizacao
    /// da tela viram um quadro perdido e, logo depois, uma atualizacao sem nada novo, que se ve como engasgo.
    var folga = 2

    private let saida: AVSampleBufferVideoRenderer // so na thread principal
    private var formatoImagem: CMVideoFormatDescription? // so na thread principal
    private let descarte = DispatchQueue(label: "descarte")

    private let trava = NSLock() // protege tudo abaixo
    private var formato: CMVideoFormatDescription?
    private var sessao: VTDecompressionSession?
    private var geracao = 0 // respostas de uma sessao descartada sao ignoradas
    private var esperandoChave = true
    private var pendentes: Set<UInt32> = []
    private var ultimaResposta = 0.0, ultimoPedido = 0.0
    private var prontas: [CVPixelBuffer] = []
    private var saude = Saude()

    init(_ camada: AVSampleBufferDisplayLayer) { saida = camada.sampleBufferRenderer }

    /// O PC saiu: esquece tudo.
    func reiniciar() {
        trava.lock()
        formato = nil
        prontas = []
        _ = descartarSessao()
        trava.unlock()
    }

    func consultarSaude() -> Saude {
        trava.lock()
        defer { saude = Saude(); trava.unlock() }
        return saude
    }

    /// Le o hvcC (ISO 14496-15): VPS, SPS e PPS, mais o tamanho do prefixo de cada NAL.
    func configurar(_ hvcC: Data) -> Bool {
        let h = Data(hvcC)
        guard h.count > 23 else { return false }
        let prefixo = Int32(h[21] & 3) + 1
        var conjuntos: [Data] = []
        var i = 23
        for _ in 0..<Int(h[22]) {
            guard i + 3 <= h.count else { return false }
            let n = Int(h[i + 1]) << 8 | Int(h[i + 2])
            i += 3
            for _ in 0..<n {
                guard i + 2 <= h.count else { return false }
                let t = Int(h[i]) << 8 | Int(h[i + 1])
                i += 2
                guard t > 0, i + t <= h.count else { return false }
                let nal = h.subdata(in: i..<(i + t))
                if [32, 33, 34].contains((nal[0] >> 1) & 0x3F) { conjuntos.append(nal) }
                i += t
            }
        }
        guard conjuntos.count >= 3 else { return false }

        let areas = conjuntos.map { d -> UnsafeMutablePointer<UInt8> in
            let p = UnsafeMutablePointer<UInt8>.allocate(capacity: d.count)
            d.copyBytes(to: p, count: d.count)
            return p
        }
        defer { areas.forEach { $0.deallocate() } }
        var f: CMFormatDescription?
        let r = CMVideoFormatDescriptionCreateFromHEVCParameterSets(
            allocator: nil, parameterSetCount: areas.count,
            parameterSetPointers: areas.map { UnsafePointer($0) },
            parameterSetSizes: conjuntos.map(\.count),
            nalUnitHeaderLength: prefixo, extensions: nil, formatDescriptionOut: &f)
        guard r == noErr, let f else {
            NSLog("SegundaTela: formato de video recusado (%d)", r)
            return false
        }
        trava.lock()
        let soltos = descartarSessao()
        formato = f
        trava.unlock()
        soltos.forEach { aoConfirmar?($0) }
        return true
    }

    /// Chamado na thread de leitura, um quadro por vez.
    func receber(_ dados: Data, chave: Bool, seq: UInt32) {
        trava.lock()
        guard let formato, !esperandoChave || chave else {
            trava.unlock()
            aoConfirmar?(seq)
            pedirChave()
            return
        }
        if sessao == nil { sessao = criarSessao(formato) }
        let s = sessao, g = geracao
        if pendentes.isEmpty { ultimaResposta = CACurrentMediaTime() }
        pendentes.insert(seq)
        esperandoChave = false
        trava.unlock()

        guard let s, let amostra = montarAmostra(dados, formato) else { return responder(seq, g, kVTVideoDecoderMalfunctionErr, nil) }
        let r = VTDecompressionSessionDecodeFrame(
            s, sampleBuffer: amostra, flags: [._EnableAsynchronousDecompression], infoFlagsOut: nil
        ) { [weak self] status, _, imagem, _, _ in self?.responder(seq, g, status, imagem) }
        if r != noErr { responder(seq, g, r, nil) }
    }

    private func responder(_ seq: UInt32, _ g: Int, _ status: OSStatus, _ imagem: CVPixelBuffer?) {
        trava.lock()
        guard g == geracao, pendentes.remove(seq) != nil else { trava.unlock(); return }
        ultimaResposta = CACurrentMediaTime()
        var soltos: Set<UInt32> = []
        if status == noErr {
            if let imagem { prontas.append(imagem) }
            if prontas.count > folga { prontas.removeFirst() }
        } else {
            NSLog("SegundaTela: quadro recusado (%d)", status)
            saude.falhas += 1
            soltos = descartarSessao()
        }
        trava.unlock()
        aoConfirmar?(seq)
        soltos.forEach { aoConfirmar?($0) }
        if status != noErr { pedirChave() }
    }

    /// Com a trava fechada. Devolve os quadros que ficaram sem resposta, que ainda precisam ser confirmados.
    private func descartarSessao() -> Set<UInt32> {
        if let velha = sessao {
            // Fora daqui, porque encerrar espera o chip e isto pode rodar dentro de uma resposta dele.
            descarte.async { VTDecompressionSessionInvalidate(velha) }
        }
        let soltos = pendentes
        sessao = nil
        pendentes = []
        geracao += 1
        esperandoChave = true
        return soltos
    }

    /// O PC leva perto de um segundo para mandar um quadro completo; enquanto ele nao chega, repete o pedido.
    private func pedirChave() {
        let agora = CACurrentMediaTime()
        trava.lock()
        let pode = formato != nil && agora - ultimoPedido > 2
        if pode { ultimoPedido = agora }
        trava.unlock()
        if pode { aoPrecisarDeChave?() }
    }

    /// Chamado na thread principal a cada atualizacao da tela.
    func mostrar() {
        trava.lock()
        let imagem = prontas.isEmpty ? nil : prontas.removeFirst()
        var soltos: Set<UInt32> = []
        let travou = !pendentes.isEmpty && CACurrentMediaTime() - ultimaResposta > 1
        if travou {
            NSLog("SegundaTela: o decodificador parou de responder")
            saude.recuperacoes += 1
            soltos = descartarSessao()
        }
        trava.unlock()
        soltos.forEach { aoConfirmar?($0) }
        if travou { pedirChave() }
        guard let imagem else { return }

        // Cada imagem ja esta completa, entao esvaziar a fila da tela nunca estraga a seguinte.
        if saida.status == .failed || saida.requiresFlushToResumeDecoding || !saida.isReadyForMoreMediaData { saida.flush() }
        if formatoImagem.map({ !CMVideoFormatDescriptionMatchesImageBuffer($0, imageBuffer: imagem) }) ?? true {
            formatoImagem = nil
            CMVideoFormatDescriptionCreateForImageBuffer(allocator: nil, imageBuffer: imagem, formatDescriptionOut: &formatoImagem)
        }
        guard let formatoImagem else { return }
        var tempo = CMSampleTimingInfo(duration: .invalid, presentationTimeStamp: CMClockGetTime(CMClockGetHostTimeClock()),
                                       decodeTimeStamp: .invalid)
        var amostra: CMSampleBuffer?
        guard CMSampleBufferCreateReadyWithImageBuffer(
            allocator: nil, imageBuffer: imagem, formatDescription: formatoImagem, sampleTiming: &tempo, sampleBufferOut: &amostra) == noErr,
            let amostra else { return }
        if let lista = CMSampleBufferGetSampleAttachmentsArray(amostra, createIfNecessary: true) as? [NSMutableDictionary], let a = lista.first {
            a[kCMSampleAttachmentKey_DisplayImmediately] = true
        }
        saida.enqueue(amostra)
        trava.lock()
        saude.mostrados += 1
        trava.unlock()
    }

    private func criarSessao(_ f: CMVideoFormatDescription) -> VTDecompressionSession? {
        let imagem: [CFString: Any] = [
            kCVPixelBufferPixelFormatTypeKey: [kCVPixelFormatType_420YpCbCr8BiPlanarVideoRange, kCVPixelFormatType_420YpCbCr8BiPlanarFullRange],
            kCVPixelBufferIOSurfacePropertiesKey: [CFString: Any](),
        ]
        var s: VTDecompressionSession?
        let r = VTDecompressionSessionCreate(
            allocator: nil, formatDescription: f, decoderSpecification: nil, imageBufferAttributes: imagem as CFDictionary,
            outputCallback: nil, decompressionSessionOut: &s)
        guard r == noErr, let s else {
            NSLog("SegundaTela: decodificador nao abriu (%d)", r)
            return nil
        }
        VTSessionSetProperty(s, key: kVTDecompressionPropertyKey_RealTime, value: kCFBooleanTrue)
        return s
    }

    private func montarAmostra(_ dados: Data, _ formato: CMVideoFormatDescription) -> CMSampleBuffer? {
        var bloco: CMBlockBuffer?
        guard CMBlockBufferCreateWithMemoryBlock(
            allocator: nil, memoryBlock: nil, blockLength: dados.count, blockAllocator: nil, customBlockSource: nil,
            offsetToData: 0, dataLength: dados.count, flags: kCMBlockBufferAssureMemoryNowFlag, blockBufferOut: &bloco) == noErr,
            let bloco else { return nil }
        let copia = dados.withUnsafeBytes {
            CMBlockBufferReplaceDataBytes(with: $0.baseAddress!, blockBuffer: bloco, offsetIntoDestination: 0, dataLength: dados.count)
        }
        guard copia == noErr else { return nil }
        var tamanho = dados.count
        var amostra: CMSampleBuffer?
        guard CMSampleBufferCreateReady(
            allocator: nil, dataBuffer: bloco, formatDescription: formato, sampleCount: 1, sampleTimingEntryCount: 0,
            sampleTimingArray: nil, sampleSizeEntryCount: 1, sampleSizeArray: &tamanho, sampleBufferOut: &amostra) == noErr else { return nil }
        return amostra
    }
}
