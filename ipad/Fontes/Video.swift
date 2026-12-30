import AVFoundation
import UIKit

/// Camada que decodifica HEVC no chip do iPad e mostra cada quadro assim que ele chega.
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

final class Video {
    private let saida: AVSampleBufferVideoRenderer
    private var formato: CMVideoFormatDescription?
    private var esperandoChave = true

    init(_ camada: AVSampleBufferDisplayLayer) { saida = camada.sampleBufferRenderer }

    func reiniciar() {
        formato = nil
        esperandoChave = true
        saida.flush()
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
        formato = f
        esperandoChave = true
        saida.flush()
        return true
    }

    enum Resultado { case mostrado, ignorado, precisaDeChave }

    func mostrar(_ dados: Data, chave: Bool) -> Resultado {
        if saida.status == .failed || saida.requiresFlushToResumeDecoding {
            NSLog("SegundaTela: decodificador parou: %@", String(describing: saida.error))
            saida.flush()
            esperandoChave = true
            if !chave { return .precisaDeChave }
        }
        guard let formato else { return .ignorado }
        if esperandoChave && !chave { return .ignorado }
        esperandoChave = false

        var bloco: CMBlockBuffer?
        guard CMBlockBufferCreateWithMemoryBlock(
            allocator: nil, memoryBlock: nil, blockLength: dados.count, blockAllocator: nil, customBlockSource: nil,
            offsetToData: 0, dataLength: dados.count, flags: kCMBlockBufferAssureMemoryNowFlag, blockBufferOut: &bloco) == noErr,
            let bloco else { return .ignorado }
        let copia = dados.withUnsafeBytes {
            CMBlockBufferReplaceDataBytes(with: $0.baseAddress!, blockBuffer: bloco, offsetIntoDestination: 0, dataLength: dados.count)
        }
        guard copia == noErr else { return .ignorado }

        var tempo = CMSampleTimingInfo(duration: .invalid, presentationTimeStamp: CMClockGetTime(CMClockGetHostTimeClock()),
                                       decodeTimeStamp: .invalid)
        var tamanho = dados.count
        var amostra: CMSampleBuffer?
        guard CMSampleBufferCreateReady(
            allocator: nil, dataBuffer: bloco, formatDescription: formato, sampleCount: 1, sampleTimingEntryCount: 1,
            sampleTimingArray: &tempo, sampleSizeEntryCount: 1, sampleSizeArray: &tamanho, sampleBufferOut: &amostra) == noErr,
            let amostra else { return .ignorado }
        if let lista = CMSampleBufferGetSampleAttachmentsArray(amostra, createIfNecessary: true) as? [NSMutableDictionary], let a = lista.first {
            a[kCMSampleAttachmentKey_DisplayImmediately] = true
            a[kCMSampleAttachmentKey_NotSync] = !chave
        }
        saida.enqueue(amostra)
        return .mostrado
    }
}
