import UIKit
import WebKit

@main
final class AppDelegate: UIResponder, UIApplicationDelegate {
    func application(_ application: UIApplication,
                     configurationForConnecting session: UISceneSession,
                     options: UIScene.ConnectionOptions) -> UISceneConfiguration {
        let config = UISceneConfiguration(name: "Game", sessionRole: session.role)
        config.delegateClass = SceneDelegate.self
        return config
    }
}

final class SceneDelegate: UIResponder, UIWindowSceneDelegate {
    var window: UIWindow?

    func scene(_ scene: UIScene, willConnectTo session: UISceneSession,
               options connectionOptions: UIScene.ConnectionOptions) {
        guard let screen = scene as? UIWindowScene else { return }
        let window = UIWindow(windowScene: screen)
        window.rootViewController = GameViewController()
        self.window = window
        window.makeKeyAndVisible()
    }
}

// WKWebView gets a different loopback port on every launch. Keep the slot map in
// Application Support, scoped to this app, with no caller-supplied filesystem path.
private final class SaveBridge: NSObject, WKScriptMessageHandlerWithReply {
    var origin: URL?
    private let queue = DispatchQueue(label: "com.cuiguang.game.saves", qos: .utility)
    private let limit = 64 * 1024 * 1024

    func userContentController(_ userContentController: WKUserContentController,
                               didReceive message: WKScriptMessage,
                               replyHandler: @escaping (Any?, String?) -> Void) {
        guard message.frameInfo.isMainFrame, let url = message.frameInfo.request.url, let base = origin,
              url.scheme == base.scheme, url.host == base.host, url.port == base.port,
              let payload = message.body as? String, payload.utf8.count <= limit else {
            replyHandler(nil, "Invalid save request")
            return
        }
        queue.async {
            do {
                let manager = FileManager.default
                let folder = try manager.url(for: .applicationSupportDirectory, in: .userDomainMask,
                                             appropriateFor: nil, create: true)
                let file = folder.appendingPathComponent("CuiGuangSlots.json")
                var result = "[]"
                if payload.isEmpty {
                    if manager.fileExists(atPath: file.path) {
                        result = try String(contentsOf: file, encoding: .utf8)
                    }
                } else {
                    try Data(payload.utf8).write(to: file, options: .atomic)
                }
                let reply = result
                DispatchQueue.main.async { replyHandler(reply, nil) }
            } catch {
                DispatchQueue.main.async { replyHandler(nil, error.localizedDescription) }
            }
        }
    }
}

final class GameViewController: UIViewController, WKNavigationDelegate {
    private var server: LocalServer?
    private var player: WKWebView!
    private var entryPoint: URL?
    private let status = UILabel()
    private let saves = SaveBridge()

    override var prefersStatusBarHidden: Bool { true }
    override var prefersHomeIndicatorAutoHidden: Bool { true }

    override func viewDidLoad() {
        super.viewDidLoad()
        view.backgroundColor = .black
        let config = WKWebViewConfiguration()
        config.userContentController.addScriptMessageHandler(saves, contentWorld: .page, name: "cuiguangSlots")
        config.allowsInlineMediaPlayback = true
        config.mediaTypesRequiringUserActionForPlayback = []
        config.defaultWebpagePreferences.allowsContentJavaScript = true
        player = WKWebView(frame: view.bounds, configuration: config)
        player.autoresizingMask = [.flexibleWidth, .flexibleHeight]
        player.scrollView.isScrollEnabled = false
        player.scrollView.bounces = false
        player.scrollView.contentInsetAdjustmentBehavior = .never
        player.navigationDelegate = self
        player.isOpaque = false
        player.backgroundColor = .black
        view.addSubview(player)

        status.frame = view.bounds.insetBy(dx: 24, dy: 24)
        status.autoresizingMask = [.flexibleWidth, .flexibleHeight]
        status.numberOfLines = 0
        status.textColor = .white
        status.textAlignment = .center
        status.text = "正在启动游戏…"
        view.addSubview(status)
        guard let root = Bundle.main.resourceURL?.appendingPathComponent("wwwroot"),
              let modules = try? FileManager.default.contentsOfDirectory(atPath: root.appendingPathComponent("_framework").path),
              modules.contains(where: { $0.hasPrefix("dotnet.native") && $0.hasSuffix(".wasm") }),
              ["index.html", "game-data.js", "game.cgdata", "_framework/dotnet.js"]
                .allSatisfy({ FileManager.default.fileExists(atPath: root.appendingPathComponent($0).path) }) else {
            status.text = "缺少网页或游戏文件。请检查导出的 wwwroot 目录。"
            return
        }
        do {
            let server = try LocalServer(root: root)
            self.server = server
            server.start { [weak self] result in
                guard let self = self else { return }
                switch result {
                case let .success(url):
                    self.entryPoint = url
                    self.saves.origin = url
                    self.player.load(URLRequest(url: url))
                case let .failure(error):
                    self.show(error)
                }
            }
        } catch { show(error) }
    }

    private func show(_ error: Error) {
        status.text = "游戏加载失败\n\(error.localizedDescription)"
        status.isHidden = false
    }

    func webView(_ webView: WKWebView, decidePolicyFor action: WKNavigationAction,
                 decisionHandler: @escaping (WKNavigationActionPolicy) -> Void) {
        guard let url = action.request.url, let base = entryPoint,
              url.scheme == base.scheme, url.host == base.host, url.port == base.port else {
            decisionHandler(.cancel)
            return
        }
        decisionHandler(.allow)
    }

    func webView(_ webView: WKWebView, didFinish navigation: WKNavigation!) {
        status.isHidden = true
    }

    func webView(_ webView: WKWebView, didFailProvisionalNavigation navigation: WKNavigation!,
                 withError error: Error) { show(error) }

    func webView(_ webView: WKWebView, didFail navigation: WKNavigation!,
                 withError error: Error) { show(error) }

    func webViewWebContentProcessDidTerminate(_ webView: WKWebView) {
        if let url = entryPoint { webView.load(URLRequest(url: url)) }
    }
}
