import AVFoundation
import UIKit

/// O iPad nao tem entrada HDMI. Uma placa de captura USB-C (padrao UVC) aparece para ele como
/// camera externa, e esta tela mostra essa imagem na maior taxa que a placa oferecer.
final class TelaHdmi: UIViewController {
    private let sessao = AVCaptureSession()
    private let fila = DispatchQueue(label: "hdmi")
    private let aviso = UILabel()
    private let fechar = UIButton(configuration: .filled())
    private lazy var previa = AVCaptureVideoPreviewLayer(session: sessao)

    override var prefersStatusBarHidden: Bool { true }
    override var prefersHomeIndicatorAutoHidden: Bool { true }

    override func viewDidLoad() {
        super.viewDidLoad()
        view.backgroundColor = .black
        overrideUserInterfaceStyle = .dark
        previa.videoGravity = .resizeAspect
        view.layer.addSublayer(previa)

        aviso.text = "Procurando a placa de captura"
        aviso.textColor = .white
        aviso.numberOfLines = 0
        aviso.textAlignment = .center
        aviso.font = .preferredFont(forTextStyle: .title3)
        fechar.configuration?.title = "Voltar"
        fechar.addAction(UIAction { [weak self] _ in self?.dismiss(animated: true) }, for: .touchUpInside)
        for v in [aviso, fechar] as [UIView] { v.translatesAutoresizingMaskIntoConstraints = false; view.addSubview(v) }
        NSLayoutConstraint.activate([
            aviso.centerXAnchor.constraint(equalTo: view.centerXAnchor),
            aviso.centerYAnchor.constraint(equalTo: view.centerYAnchor),
            aviso.widthAnchor.constraint(lessThanOrEqualToConstant: 520),
            fechar.topAnchor.constraint(equalTo: view.safeAreaLayoutGuide.topAnchor, constant: 16),
            fechar.leadingAnchor.constraint(equalTo: view.safeAreaLayoutGuide.leadingAnchor, constant: 16),
        ])
        view.addGestureRecognizer(UITapGestureRecognizer(target: self, action: #selector(alternarBotao)))
        for nome in [AVCaptureDevice.wasConnectedNotification, AVCaptureDevice.wasDisconnectedNotification] {
            NotificationCenter.default.addObserver(self, selector: #selector(ligar), name: nome, object: nil)
        }
        AVCaptureDevice.requestAccess(for: .video) { ok in
            DispatchQueue.main.async {
                if ok { self.ligar() } else { self.aviso.text = "Libere a câmera para o SegundaTela em Ajustes. O iPad trata a placa HDMI como câmera." }
            }
        }
    }

    override func viewDidLayoutSubviews() {
        super.viewDidLayoutSubviews()
        previa.frame = view.bounds
    }

    override func viewWillAppear(_ a: Bool) { super.viewWillAppear(a); UIApplication.shared.isIdleTimerDisabled = true }

    override func viewDidDisappear(_ a: Bool) {
        super.viewDidDisappear(a)
        UIApplication.shared.isIdleTimerDisabled = false
        fila.async { [sessao] in sessao.stopRunning() }
    }

    @objc private func alternarBotao() { if aviso.isHidden { fechar.isHidden.toggle() } }

    @objc private func ligar() {
        fila.async { [self] in
            let placa = AVCaptureDevice.DiscoverySession(deviceTypes: [.external], mediaType: .video, position: .unspecified).devices.first
            sessao.beginConfiguration()
            sessao.inputs.forEach { sessao.removeInput($0) }
            var texto: String? = "Ligue o HDMI do PC na placa de captura e a placa na porta USB-C do iPad."
            if let placa, let entrada = try? AVCaptureDeviceInput(device: placa), sessao.canAddInput(entrada) {
                sessao.sessionPreset = .inputPriority
                sessao.addInput(entrada)
                escolherFormato(placa)
                texto = nil
            }
            sessao.commitConfiguration()
            if texto == nil, !sessao.isRunning { sessao.startRunning() }
            DispatchQueue.main.async {
                self.aviso.text = texto
                self.aviso.isHidden = texto == nil
                self.fechar.isHidden = texto == nil
                if let c = self.previa.connection, c.isVideoRotationAngleSupported(0) { c.videoRotationAngle = 0 }
            }
        }
    }

    /// Prioriza a taxa de quadros e, entre as iguais, a maior resolucao.
    private func escolherFormato(_ d: AVCaptureDevice) {
        func taxa(_ f: AVCaptureDevice.Format) -> Double { f.videoSupportedFrameRateRanges.map(\.maxFrameRate).max() ?? 0 }
        func pontos(_ f: AVCaptureDevice.Format) -> Int {
            let t = CMVideoFormatDescriptionGetDimensions(f.formatDescription)
            return Int(t.width) * Int(t.height)
        }
        let bons = d.formats.filter { pontos($0) >= 1280 * 720 }
        guard let f = (bons.isEmpty ? d.formats : bons).max(by: { (taxa($0).rounded(), pontos($0)) < (taxa($1).rounded(), pontos($1)) }),
              (try? d.lockForConfiguration()) != nil else { return }
        d.activeFormat = f
        if let r = f.videoSupportedFrameRateRanges.max(by: { $0.maxFrameRate < $1.maxFrameRate }) {
            d.activeVideoMinFrameDuration = r.minFrameDuration
        }
        d.unlockForConfiguration()
    }
}
