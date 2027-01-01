import Foundation
import Network

// A real HTTP origin lets WKWebView fetch ES modules and stream WebAssembly.
// Bind only the loopback interface and serve regular files inside the bundle.
final class LocalServer {
    private let listener: NWListener
    private let queue = DispatchQueue(label: "com.cuiguang.game.loopback", qos: .userInitiated)
    private let root: URL
    private var authority = ""

    init(root: URL) throws {
        self.root = root.standardizedFileURL.resolvingSymlinksInPath()
        let options = NWParameters.tcp
        options.requiredLocalEndpoint = .hostPort(host: "127.0.0.1", port: .any)
        listener = try NWListener(using: options)
    }

    deinit { listener.cancel() }

    func start(_ report: @escaping (Result<URL, Error>) -> Void) {
        listener.stateUpdateHandler = { [weak self] state in
            guard let self = self else { return }
            switch state {
            case .ready:
                guard let port = self.listener.port else { return }
                self.authority = "127.0.0.1:\(port.rawValue)"
                if let url = URL(string: "http://\(self.authority)/index.html") {
                    DispatchQueue.main.async { report(.success(url)) }
                }
            case let .failed(error):
                self.listener.cancel()
                DispatchQueue.main.async { report(.failure(error)) }
            default:
                break
            }
        }
        listener.newConnectionHandler = { [weak self] connection in
            guard let self = self else { connection.cancel(); return }
            connection.start(queue: self.queue)
            let deadline = DispatchWorkItem { [weak connection] in connection?.cancel() }
            self.queue.asyncAfter(deadline: .now() + 15, execute: deadline)
            self.receive(connection, Data(), deadline)
        }
        listener.start(queue: queue)
    }

    private func receive(_ connection: NWConnection, _ previous: Data, _ deadline: DispatchWorkItem) {
        connection.receive(minimumIncompleteLength: 1, maximumLength: 16384) {
            [weak self] data, _, finished, error in
            guard let self = self, error == nil, let data = data else {
                connection.cancel()
                return
            }
            var buffer = previous
            buffer.append(data)
            if buffer.count > 32768 {
                connection.cancel()
                return
            }
            guard let end = buffer.range(of: Data("\r\n\r\n".utf8)) else {
                if finished { connection.cancel() }
                else { self.receive(connection, buffer, deadline) }
                return
            }
            deadline.cancel()
            let header = String(decoding: buffer[..<end.lowerBound], as: UTF8.self)
            self.respond(connection, header)
        }
    }

    private func respond(_ connection: NWConnection, _ header: String) {
        let lines = header.components(separatedBy: "\r\n")
        let request = lines[0].split(separator: " ")
        let hosts = lines.dropFirst().filter { $0.lowercased().hasPrefix("host:") }
        guard request.count == 3, request[0] == "GET" || request[0] == "HEAD",
              hosts.count == 1, !authority.isEmpty,
              String(hosts[0].dropFirst(5)).trimmingCharacters(in: .whitespaces) == authority else {
            send(connection, status: "403 Forbidden")
            return
        }
        let raw = String(request[1].prefix(while: { $0 != "?" }))
        guard let path = raw.removingPercentEncoding, path.hasPrefix("/"),
              !path.contains("\\"), !path.contains("\0") else {
            send(connection, status: "400 Bad Request")
            return
        }
        let relative = path == "/" ? "index.html" : String(path.dropFirst())
        let segments = relative.split(separator: "/", omittingEmptySubsequences: false)
        guard !segments.contains(where: { $0.isEmpty || $0.hasPrefix(".") }) else {
            send(connection, status: "404 Not Found")
            return
        }
        let file = root.appendingPathComponent(relative).standardizedFileURL.resolvingSymlinksInPath()
        guard file.path.hasPrefix(root.path + "/"),
              let info = try? file.resourceValues(forKeys: [.isRegularFileKey, .fileSizeKey]),
              info.isRegularFile == true, let size = info.fileSize else {
            send(connection, status: "404 Not Found")
            return
        }
        let mime = Self.mime[file.pathExtension.lowercased()] ?? "application/octet-stream"
        if request[0] == "HEAD" {
            send(connection, status: "200 OK", mime: mime, length: size)
        } else if let body = try? Data(contentsOf: file, options: .mappedIfSafe) {
            send(connection, status: "200 OK", mime: mime, length: body.count, body: body)
        } else {
            send(connection, status: "500 Internal Server Error")
        }
    }

    private static let mime = [
        "html": "text/html; charset=utf-8", "js": "text/javascript", "mjs": "text/javascript",
        "wasm": "application/wasm", "css": "text/css", "json": "application/json",
        "cgdata": "application/octet-stream", "png": "image/png", "jpg": "image/jpeg",
        "jpeg": "image/jpeg", "svg": "image/svg+xml", "webp": "image/webp",
        "ico": "image/x-icon", "woff2": "font/woff2"
    ]

    private func send(_ connection: NWConnection, status: String,
                      mime: String = "text/plain", length: Int = 0, body: Data? = nil) {
        let headers = [
            "HTTP/1.1 \(status)", "Content-Type: \(mime)", "Content-Length: \(length)",
            "Connection: close", "Cache-Control: no-store", "X-Content-Type-Options: nosniff",
            "Cross-Origin-Resource-Policy: same-origin", "", ""
        ].joined(separator: "\r\n")
        connection.send(content: Data(headers.utf8), completion: .contentProcessed { error in
            guard error == nil, let body = body else { connection.cancel(); return }
            connection.send(content: body, completion: .contentProcessed { _ in connection.cancel() })
        })
    }
}
