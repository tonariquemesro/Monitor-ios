import AVFoundation
import UIKit

final class TelaPrincipal: UIViewController {
    private let servidor = Servidor()
    private let imagem = CamadaVideo()
    private lazy var video = Video(imagem.camada)
    private let titulo = UILabel()
    private let detalhe = UILabel()
    private let botaoHdmi = UIButton(configuration: .bordered())
    private lazy var espera = UIStackView(arrangedSubviews: [titulo, detalhe, botaoHdmi])
    private var ritmo: CADisplayLink?
    private var tamanhoVideo = CGSize.zero
    private var ids: [ObjectIdentifier: UInt8] = [:]
    private var ultimaSaude = 0.0

    override var prefersStatusBarHidden: Bool { true }
    override var prefersHomeIndicatorAutoHidden: Bool { transmitindo }
    override var preferredScreenEdgesDeferringSystemGestures: UIRectEdge { transmitindo ? .all : [] }

    private var transmitindo = false {
        didSet {
            espera.isHidden = transmitindo
            UIApplication.shared.isIdleTimerDisabled = transmitindo
            setNeedsUpdateOfHomeIndicatorAutoHidden()
            setNeedsUpdateOfScreenEdgesDeferringSystemGestures()
            ritmo?.isPaused = !transmitindo
        }
    }

    override func viewDidLoad() {
        super.viewDidLoad()
        view.backgroundColor = .black
        overrideUserInterfaceStyle = .dark
        imagem.isUserInteractionEnabled = false // os toques sao tratados aqui no controlador
        view.addSubview(imagem)
        view.isMultipleTouchEnabled = true

        titulo.text = "Pronto para conectar"
        titulo.font = .preferredFont(forTextStyle: .largeTitle)
        titulo.adjustsFontForContentSizeCategory = true
        detalhe.text = "Ligue o cabo ao PC e abra o SegundaTela no Windows. A imagem aparece sozinha."
        detalhe.font = .preferredFont(forTextStyle: .body)
        detalhe.adjustsFontForContentSizeCategory = true
        detalhe.textColor = .secondaryLabel
        for l in [titulo, detalhe] { l.textAlignment = .center; l.numberOfLines = 0 }
        botaoHdmi.configuration?.title = "Usar placa de captura HDMI"
        botaoHdmi.addAction(UIAction { [weak self] _ in self?.abrirHdmi() }, for: .touchUpInside)
        botaoHdmi.isHidden = UIDevice.current.userInterfaceIdiom != .pad // o iPhone nao aceita camera externa
        espera.axis = .vertical
        espera.alignment = .center
        espera.spacing = 12
        espera.setCustomSpacing(28, after: detalhe)
        espera.translatesAutoresizingMaskIntoConstraints = false
        view.addSubview(espera)
        NSLayoutConstraint.activate([
            espera.centerXAnchor.constraint(equalTo: view.centerXAnchor),
            espera.centerYAnchor.constraint(equalTo: view.centerYAnchor),
            espera.widthAnchor.constraint(lessThanOrEqualToConstant: 520),
            espera.leadingAnchor.constraint(greaterThanOrEqualTo: view.leadingAnchor, constant: 24),
        ])

        // Sem um pedido ativo de 120 Hz, o ProMotion baixa a taxa da tela para poupar bateria.
        let r = CADisplayLink(target: self, selector: #selector(marcarRitmo))
        r.preferredFrameRateRange = CAFrameRateRange(minimum: 80, maximum: 120, preferred: 120)
        r.isPaused = true
        r.add(to: .main, forMode: .common)
        ritmo = r

        ligarServidor()
    }

    @objc private func marcarRitmo() {
        video.mostrar()
        let agora = CACurrentMediaTime()
        guard agora - ultimaSaude >= 1 else { return }
        ultimaSaude = agora
        let s = video.consultarSaude()
        var d = Data()
        for v in [s.mostrados, s.falhas, s.recuperacoes] { d.anexar(UInt16(min(v, 65535))) }
        servidor.enviar(montar(Tipo.saude, d))
    }

    /// No iPhone, a camera e os cantos cobririam a barra lateral e as janelas do Windows, entao a imagem
    /// ocupa so a parte livre da largura. No iPad ela ocupa a tela inteira.
    private var areaUtil: CGRect {
        let margem = UIDevice.current.userInterfaceIdiom == .phone ? max(view.safeAreaInsets.left, view.safeAreaInsets.right) : 0
        return view.bounds.insetBy(dx: margem, dy: 0)
    }

    override func viewDidLayoutSubviews() {
        super.viewDidLayoutSubviews()
        imagem.frame = areaUtil
    }

    func iniciar() { servidor.iniciar() }
    func parar() { servidor.parar() }

    private func ligarServidor() {
        _ = video // cria na thread principal
        video.aoConfirmar = { [unowned self] seq in
            var d = Data()
            d.anexar(seq)
            servidor.enviar(montar(Tipo.confirmacao, d))
        }
        video.aoPrecisarDeChave = { [unowned self] in servidor.enviar(montar(Tipo.pedirChave)) }
        servidor.aoConectar = { [unowned self] in DispatchQueue.main.sync { self.apresentacao() } }
        servidor.aoReceber = { [unowned self] tipo, d in receber(tipo, d) }
        servidor.aoDesconectar = { [unowned self] in
            video.reiniciar()
            DispatchQueue.main.async {
                self.transmitindo = false
                self.ids.removeAll()
            }
        }
    }

    private func apresentacao() -> Data {
        let tela = view.window?.windowScene?.screen ?? UIScreen.main
        view.layoutIfNeeded()
        video.folga = tela.maximumFramesPerSecond > 60 ? 2 : 1 // a 60 Hz cada imagem na fila custaria 17 ms de atraso
        let n = tela.nativeBounds.size
        // Pontos da area livre convertidos para pixels reais, em multiplos de 4.
        let escala = max(n.width, n.height) / max(view.bounds.width, view.bounds.height, 1)
        let largura = max(n.width, n.height) - (view.bounds.width - areaUtil.width) * escala
        let info: [String: Any] = [
            "nome": UIDevice.current.name,
            "largura": Int(largura) / 4 * 4, "altura": Int(min(n.width, n.height)) / 4 * 4,
            "hz": tela.maximumFramesPerSecond,
            "versao": Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String ?? "?",
        ]
        return montar(Tipo.ola, (try? JSONSerialization.data(withJSONObject: info)) ?? Data())
    }

    /// Roda na thread de leitura do servidor.
    private func receber(_ tipo: UInt8, _ d: Data) {
        switch tipo {
        case Tipo.config where d.count > 6:
            let tamanho = CGSize(width: d.u16(0), height: d.u16(2))
            if video.configurar(d.subdata(in: 6..<d.count)) {
                DispatchQueue.main.async {
                    self.tamanhoVideo = tamanho
                    self.transmitindo = true
                }
            }
        case Tipo.quadro where d.count > 5:
            video.receber(d.subdata(in: 5..<d.count), chave: d[0] == 1, seq: d.u32(1))
        default: break
        }
    }

    // MARK: toque e Apple Pencil

    override func touchesBegan(_ t: Set<UITouch>, with e: UIEvent?) { mandar(t, fase: 0) }
    override func touchesMoved(_ t: Set<UITouch>, with e: UIEvent?) { mandar(t, fase: 1) }
    override func touchesEnded(_ t: Set<UITouch>, with e: UIEvent?) { mandar(t, fase: 2) }
    override func touchesCancelled(_ t: Set<UITouch>, with e: UIEvent?) { mandar(t, fase: 2) }

    private func mandar(_ toques: Set<UITouch>, fase: UInt8) {
        guard transmitindo, tamanhoVideo.width > 0 else { return }
        let area = AVMakeRect(aspectRatio: tamanhoVideo, insideRect: areaUtil)
        var corpo = Data()
        var n: UInt8 = 0
        for t in toques {
            let chave = ObjectIdentifier(t)
            if fase == 0 {
                guard let livre = (UInt8(0)..<32).first(where: { !ids.values.contains($0) }) else { continue }
                ids[chave] = livre
            }
            guard let id = ids[chave] else { continue }
            if fase == 2 { ids[chave] = nil }
            let caneta = t.type == .pencil
            let p = caneta ? t.preciseLocation(in: view) : t.location(in: view)
            let pressao = t.maximumPossibleForce > 0 ? t.force / t.maximumPossibleForce : 0.5
            corpo.append(contentsOf: [id, fase, caneta ? 1 : 0])
            corpo.anexar(UInt16(min(max((p.x - area.minX) / area.width, 0), 1) * 65535))
            corpo.anexar(UInt16(min(max((p.y - area.minY) / area.height, 0), 1) * 65535))
            corpo.anexar(UInt16(min(max(pressao, 0), 1) * 1024))
            let (ix, iy) = caneta ? inclinacao(t) : (0, 0)
            corpo.append(UInt8(bitPattern: ix))
            corpo.append(UInt8(bitPattern: iy))
            corpo.append(0)
            n += 1
        }
        if n > 0 { servidor.enviar(montar(Tipo.toque, Data([n]) + corpo)) }
    }

    /// O iPad informa altura e direcao da caneta; o Windows espera a inclinacao em graus em X e Y.
    private func inclinacao(_ t: UITouch) -> (Int8, Int8) {
        let altura = max(t.altitudeAngle, 0.01), direcao = t.azimuthAngle(in: view)
        let graus = { (v: CGFloat) in Int8(min(max(atan(v / tan(altura)) * 180 / .pi, -90), 90)) }
        return (graus(cos(direcao)), graus(sin(direcao)))
    }

    private func abrirHdmi() {
        let h = TelaHdmi()
        h.modalPresentationStyle = .fullScreen
        present(h, animated: true)
    }
}
