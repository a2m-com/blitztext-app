import Foundation
import OSLog

/// Modellnamen an einer Stelle.
///
/// OpenAI schaltet die früheren Modelle ab: gpt-4o und gpt-4o-mini am 14.01.2027,
/// whisper-1 am 26.02.2027. Sie bleiben nur als Rückfall, solange es sie gibt.
enum OpenAIModels {
    static let transcription = "gpt-transcribe"
    static let legacyTranscription = "whisper-1"
    static let rewrite = "gpt-6-luna"
    static let legacyRewrite = "gpt-4o-mini"
}

/// Schickt Anfragen ab und wiederholt sie bei kurzen Aussetzern, damit ein Diktat
/// nicht wegen eines WLAN-Wacklers verloren geht.
enum OpenAIRequestService {
    private static let logger = Logger(subsystem: "app.blitztext.mac", category: "OpenAI")

    /// Hält fest, welches Modell geantwortet hat. Nie Text oder Schlüssel.
    static func logAnswer(model: String) {
        logger.notice("Antwort von Modell \(model, privacy: .public)")
    }

    private static let retryDelays: [Double] = [0.6, 1.5]

    static func send(_ request: URLRequest, session: URLSession) async throws -> (Data, HTTPURLResponse) {
        var attempt = 0
        while true {
            do {
                let (data, response) = try await session.data(for: request)
                guard let http = response as? HTTPURLResponse else {
                    throw URLError(.badServerResponse)
                }
                if attempt < retryDelays.count, isTransient(status: http.statusCode, body: data) {
                    try await Task.sleep(for: .seconds(retryDelays[attempt]))
                    attempt += 1
                    continue
                }
                return (data, http)
            } catch let error as URLError where attempt < retryDelays.count && isTransient(error) {
                try await Task.sleep(for: .seconds(retryDelays[attempt]))
                attempt += 1
            }
        }
    }

    static func isTransient(status: Int, body: Data) -> Bool {
        switch status {
        case 408, 500, 502, 503, 504:
            return true
        case 429:
            // Leeres Guthaben wird durch Warten nicht besser.
            return !String(decoding: body, as: UTF8.self).contains("insufficient_quota")
        default:
            return false
        }
    }

    static func isTransient(_ error: URLError) -> Bool {
        switch error.code {
        case .networkConnectionLost, .cannotConnectToHost, .cannotFindHost,
             .dnsLookupFailed, .notConnectedToInternet:
            return true
        default:
            return false
        }
    }

    /// Antwort deutet darauf hin, dass Modell oder Parameter nicht angenommen werden.
    static func shouldTryNextVariant(status: Int) -> Bool {
        status == 400 || status == 403 || status == 404
    }
}
