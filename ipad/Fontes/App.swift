import UIKit

@main
final class Aplicativo: UIResponder, UIApplicationDelegate {}

final class Cena: UIResponder, UIWindowSceneDelegate {
    var window: UIWindow?
    private let tela = TelaPrincipal()

    func scene(_ scene: UIScene, willConnectTo session: UISceneSession, options: UIScene.ConnectionOptions) {
        guard let cena = scene as? UIWindowScene else { return }
        let w = UIWindow(windowScene: cena)
        w.rootViewController = tela
        w.makeKeyAndVisible()
        window = w
    }

    // O iPadOS congela o app em segundo plano, entao a porta e aberta de novo a cada volta.
    func sceneDidBecomeActive(_ scene: UIScene) { tela.iniciar() }
    func sceneDidEnterBackground(_ scene: UIScene) { tela.parar() }
}
