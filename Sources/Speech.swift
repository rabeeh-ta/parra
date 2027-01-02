import Foundation

struct VoiceFailure: LocalizedError {
    let message: String
    init(_ message: String) { self.message = message }
    var errorDescription: String? { message }
}

/// The speech model inside the app: Telegram's English TinyASR, run on this Mac.
/// It loads when a recording starts and is freed after a few idle minutes, so Parra stays small in
/// memory between dictations. Everything here runs on `queue`.
private enum SpeechModel {
    static let queue = DispatchQueue(label: "parra.speech", qos: .userInitiated)
    private static let idleLimit: TimeInterval = 5 * 60
    private static var loaded: OpaquePointer?
    private static var users = 0
    private static var unload: DispatchWorkItem?

    /// Keeps the model in memory until the matching `release()`.
    static func acquire() throws -> OpaquePointer {
        let model = try loaded ?? load()
        loaded = model
        users += 1
        unload?.cancel()
        unload = nil
        return model
    }

    static func release() {
        users -= 1
        guard users == 0 else { return }
        let task = DispatchWorkItem {
            guard users == 0, let model = loaded else { return }
            tinyasr_free(model)
            loaded = nil
        }
        unload = task
        queue.asyncAfter(deadline: .now() + idleLimit, execute: task)
    }

    private static func load() throws -> OpaquePointer {
        do {
            let speech = try unpack("en.tzf")
            let voiceDetector = try unpack("silero_vad.onnx")
            var reason = [CChar](repeating: 0, count: 512)
            let model = speech.withUnsafeBytes { speech in
                voiceDetector.withUnsafeBytes { detector in
                    tinyasr_load(speech.bindMemory(to: UInt8.self).baseAddress, speech.count,
                                 detector.bindMemory(to: UInt8.self).baseAddress, detector.count,
                                 &reason, reason.count)
                }
            }
            guard let model else { throw VoiceFailure(String(cString: reason)) }
            tinyasr_set_threads(model, fastCores)
            return model
        } catch {
            NSLog("Parra: the speech model didn't load: %@", error.localizedDescription)
            throw VoiceFailure("Speech model didn’t load. Reinstall Parra.")
        }
    }

    /// The models ship gzipped to keep the app small. Foundation inflates the data inside the gzip wrapper.
    private static func unpack(_ name: String) throws -> Data {
        guard let url = Bundle.main.url(forResource: name, withExtension: "gz") else {
            throw VoiceFailure(name + " is missing")
        }
        let file = try Data(contentsOf: url, options: .mappedIfSafe)
        let nameFlag: UInt8 = 8
        guard file.count > 18, file[0] == 0x1f, file[1] == 0x8b, file[3] & ~nameFlag == 0 else {
            throw VoiceFailure(name + " is damaged")
        }
        var start = 10
        if file[3] & nameFlag != 0 {
            guard let end = file[start...].firstIndex(of: 0) else { throw VoiceFailure(name + " is damaged") }
            start = end + 1
        }
        // The wrapper ends with a checksum and a length, four bytes each.
        guard start < file.count - 8 else { throw VoiceFailure(name + " is damaged") }
        return try (file.subdata(in: start..<file.count - 8) as NSData).decompressed(using: .zlib) as Data
    }

    /// The performance cores; slower ones would hold them back.
    private static var fastCores: UInt32 {
        for name in ["hw.perflevel0.physicalcpu", "hw.physicalcpu"] {
            var count: Int32 = 0
            var size = MemoryLayout<Int32>.size
            if sysctlbyname(name, &count, &size, nil, 0) == 0, count > 0 { return UInt32(min(count, 4)) }
        }
        return 1
    }
}

/// One dictation. It transcribes while the person talks, so letting go leaves only the last words to do.
final class SpeechDictation {
    private struct Word: Decodable {
        let text: String
        /// Attaches to the word before it, without a space.
        let join: Bool?
    }

    private var model: OpaquePointer?
    private var recognizer: OpaquePointer?
    private var text = ""
    private var failure: Error?
    private var closed = false

    init() {
        SpeechModel.queue.async { self.open() }
    }

    /// Adds 16 kHz mono PCM16 from the microphone.
    func append(_ chunk: Data) {
        SpeechModel.queue.async {
            guard let recognizer = self.recognizer else { return }
            let samples = chunk.withUnsafeBytes { $0.bindMemory(to: Int16.self).map { Float($0) / 32_768 } }
            tinyasr_file_push(recognizer, samples, samples.count)
            self.collect()
        }
    }

    /// Recording is over: transcribes what's left and delivers the text, on a background queue.
    func finish(_ completion: @escaping (Result<String, Error>) -> Void) {
        SpeechModel.queue.async {
            if let recognizer = self.recognizer {
                tinyasr_file_finish(recognizer)
                self.collect()
            }
            self.close()
            if let failure = self.failure { return completion(.failure(failure)) }
            completion(.success(self.text.trimmingCharacters(in: .whitespacesAndNewlines)))
        }
    }

    /// Drops a recording that won't be transcribed.
    func cancel() {
        SpeechModel.queue.async { self.close() }
    }

    private func open() {
        do {
            let model = try SpeechModel.acquire()
            self.model = model
            var reason = [CChar](repeating: 0, count: 512)
            recognizer = tinyasr_file_new(model, Self.dialect(), 0, &reason, reason.count)
            if recognizer == nil { throw VoiceFailure(String(cString: reason)) }
        } catch {
            failure = error
        }
    }

    private func collect() {
        while let json = tinyasr_file_next(recognizer) {
            guard let words = try? JSONDecoder().decode([Word].self, from: Data(String(cString: json).utf8)) else {
                failure = VoiceFailure("Couldn’t read the transcript")
                return
            }
            for word in words {
                if !text.isEmpty, word.join != true { text += " " }
                text += word.text
            }
        }
    }

    private func close() {
        guard !closed else { return }
        closed = true
        tinyasr_file_free(recognizer)
        recognizer = nil
        if model != nil { SpeechModel.release() }
        model = nil
    }

    /// Spelling follows the Mac's English: "color" in the US, "colour" in the UK, India and most other places.
    static func dialect(languages: [String] = Locale.preferredLanguages) -> String {
        let english = languages.first { $0.hasPrefix("en-") }
        switch english.flatMap({ Locale(identifier: $0).regionCode }) {
        case nil, "US": return "en-US"
        case "CA": return "en-CA"
        case "AU", "NZ": return "en-AU"
        default: return "en-GB"
        }
    }
}
