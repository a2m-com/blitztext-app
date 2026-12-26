import Foundation

enum TranscriptionError: LocalizedError {
    case noFile
    case notConfigured
    case networkError(String)
    case apiError(String)

    var errorDescription: String? {
        switch self {
        case .noFile:
            return "Keine Audio-Datei gefunden"
        case .notConfigured:
            return "OpenAI API Key fehlt. Bitte in den Einstellungen hinterlegen."
        case .networkError(let msg):
            return "Netzwerkfehler: \(msg)"
        case .apiError(let msg):
            return "OpenAI-Fehler: \(msg)"
        }
    }
}

private struct TranscriptionOpenAIErrorResponse: Decodable {
    struct APIError: Decodable {
        let message: String?
    }

    let error: APIError?
}

private struct TranscriptionResponse: Decodable {
    let text: String
}

enum TranscriptionService {
    private static let transcriptionsURL = URL(string: "https://api.openai.com/v1/audio/transcriptions")!

    private static let session: URLSession = {
        let configuration = URLSessionConfiguration.ephemeral
        configuration.waitsForConnectivity = false
        configuration.requestCachePolicy = .reloadIgnoringLocalCacheData
        configuration.timeoutIntervalForRequest = 60
        configuration.timeoutIntervalForResource = 60
        return URLSession(configuration: configuration)
    }()

    static func transcribe(
        audioURL: URL,
        customTerms: [String] = [],
        language: String? = nil
    ) async throws -> String {
        guard let apiKey = KeychainService.load(key: .openAIAPIKey) else {
            throw TranscriptionError.notConfigured
        }

        return try await Task.detached(priority: .userInitiated) {
            defer {
                try? FileManager.default.removeItem(at: audioURL)
            }

            let audioData = try Data(contentsOf: audioURL)
            let variants = requestVariants(customTerms: customTerms, language: language)
            var lastFailure = "Status unbekannt"

            for (index, fields) in variants.enumerated() {
                let boundary = UUID().uuidString
                var request = URLRequest(url: transcriptionsURL)
                request.httpMethod = "POST"
                request.setValue("Bearer \(apiKey)", forHTTPHeaderField: "Authorization")
                request.setValue("multipart/form-data; boundary=\(boundary)", forHTTPHeaderField: "Content-Type")
                request.setValue("application/json", forHTTPHeaderField: "Accept")
                request.httpBody = multipartBody(fields: fields, audioData: audioData, boundary: boundary)

                let data: Data
                let response: HTTPURLResponse
                do {
                    (data, response) = try await OpenAIRequestService.send(request, session: session)
                } catch let error as URLError where error.code != .cancelled {
                    throw TranscriptionError.networkError(error.localizedDescription)
                }

                guard response.statusCode == 200 else {
                    lastFailure = openAIErrorMessage(from: data) ?? "Status \(response.statusCode)"
                    let hasNext = index < variants.count - 1
                    if hasNext, OpenAIRequestService.shouldTryNextVariant(status: response.statusCode) {
                        continue
                    }
                    throw TranscriptionError.apiError(lastFailure)
                }

                OpenAIRequestService.logAnswer(model: fields.first { $0.name == "model" }?.value ?? "unbekannt")
                let text = (try JSONDecoder().decode(TranscriptionResponse.self, from: data)).text
                    .trimmingCharacters(in: .whitespacesAndNewlines)
                guard !text.isEmpty else {
                    throw TranscriptionError.apiError("Es wurde kein Text erkannt.")
                }
                return text
            }

            throw TranscriptionError.apiError(lastFailure)
        }.value
    }

    /// Reihenfolge der Versuche: aktuelles Modell, dasselbe ohne Begriffe, altes Modell.
    static func requestVariants(customTerms: [String], language: String?) -> [[(name: String, value: String)]] {
        let language = language?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
        // Diese Zeichen lehnt OpenAI in Begriffen ab und verwirft dann die ganze Anfrage.
        let terms = customTerms
            .map { $0.components(separatedBy: CharacterSet(charactersIn: "<>\r\n")).joined(separator: " ") }
            .map { $0.trimmingCharacters(in: .whitespaces) }
            .filter { !$0.isEmpty }

        var plain: [(name: String, value: String)] = [
            ("model", OpenAIModels.transcription),
            ("response_format", "json"),
        ]
        if !language.isEmpty { plain.append(("languages[]", language)) }

        var legacy: [(name: String, value: String)] = [
            ("model", OpenAIModels.legacyTranscription),
            ("response_format", "json"),
        ]
        if !language.isEmpty { legacy.append(("language", language)) }

        guard !terms.isEmpty else { return [plain, legacy] }
        legacy.append(("prompt", "Eigennamen und Begriffe: \(terms.joined(separator: ", "))"))
        return [plain + terms.map { ("keywords[]", $0) }, plain, legacy]
    }

    private static func multipartBody(
        fields: [(name: String, value: String)],
        audioData: Data,
        boundary: String
    ) -> Data {
        var body = Data()
        for field in fields {
            body.append("--\(boundary)\r\n")
            body.append("Content-Disposition: form-data; name=\"\(field.name)\"\r\n\r\n")
            body.append("\(field.value)\r\n")
        }
        body.append("--\(boundary)\r\n")
        body.append("Content-Disposition: form-data; name=\"file\"; filename=\"audio.m4a\"\r\n")
        body.append("Content-Type: audio/m4a\r\n\r\n")
        body.append(audioData)
        body.append("\r\n--\(boundary)--\r\n")
        return body
    }

    private static func openAIErrorMessage(from data: Data) -> String? {
        (try? JSONDecoder().decode(TranscriptionOpenAIErrorResponse.self, from: data))?.error?.message
    }
}

private extension Data {
    mutating func append(_ string: String) {
        if let data = string.data(using: .utf8) {
            append(data)
        }
    }
}
