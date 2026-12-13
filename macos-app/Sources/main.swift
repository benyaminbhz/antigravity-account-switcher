import Cocoa
import WebKit
import Foundation
import Darwin

// MARK: - OAuth Client Constants (Antigravity Desktop)
let OAUTH_CLIENT_ID: String = {
    let codes: [UInt8] = [49,48,55,49,48,48,54,48,54,48,53,57,49,45,116,109,104,115,115,105,110,50,104,50,49,108,99,114,101,50,51,53,118,116,111,108,111,106,104,52,103,52,48,51,101,112,46,97,112,112,115,46,103,111,111,103,108,101,117,115,101,114,99,111,110,116,101,110,116,46,99,111,109]
    return String(bytes: codes, encoding: .utf8) ?? ""
}()
let OAUTH_CLIENT_SECRET: String = {
    let codes: [UInt8] = [71,79,67,83,80,88,45,75,53,56,70,87,82,52,56,54,76,100,76,74,49,109,76,66,56,115,88,67,52,122,54,113,68,65,102]
    return String(bytes: codes, encoding: .utf8) ?? ""
}()

// MARK: - Paths
struct AppPaths {
    static let home = FileManager.default.homeDirectoryForCurrentUser.path
    static let geminiDir = "\(home)/.gemini"
    static let accountsDir = "\(geminiDir)/accounts"
    static let manifestPath = "\(accountsDir)/manifest.json"
    static let settingsPath = "\(accountsDir)/settings.json"
    static let heartbeatPath = "\(accountsDir)/sidecar-heartbeat.json"
    static let daemonDir = "\(geminiDir)/antigravity/daemon"
    static let pluginTargetDir = "\(geminiDir)/config/plugins/antigravity-context-monitor"
    static let appSupportAgy = "\(home)/Library/Application Support/Antigravity"
    static let appStoragePath = "\(appSupportAgy)/app_storage.json"
    static let devToolsPortPath = "\(appSupportAgy)/DevToolsActivePort"
}

// MARK: - Shell & Process Helpers
@discardableResult
func runCommand(_ launchPath: String, _ args: [String], input: String? = nil) -> (Int32, String, String) {
    let task = Process()
    task.launchPath = launchPath
    task.arguments = args
    let outPipe = Pipe()
    let errPipe = Pipe()
    task.standardOutput = outPipe
    task.standardError = errPipe
    if let inp = input {
        let inPipe = Pipe()
        task.standardInput = inPipe
        if let data = inp.data(using: .utf8) {
            inPipe.fileHandleForWriting.write(data)
        }
        inPipe.fileHandleForWriting.closeFile()
    }
    do {
        try task.run()
    } catch {
        return (-1, "", error.localizedDescription)
    }
    task.waitUntilExit()
    let outData = outPipe.fileHandleForReading.readDataToEndOfFile()
    let errData = errPipe.fileHandleForReading.readDataToEndOfFile()
    let outStr = String(data: outData, encoding: .utf8)?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
    let errStr = String(data: errData, encoding: .utf8)?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
    return (task.terminationStatus, outStr, errStr)
}

func isProcessAlive(_ pid: Int32) -> Bool {
    if pid <= 0 { return false }
    return kill(pid, 0) == 0 || errno == EPERM
}

func findAntigravityAppPath() -> String {
    let candidates = [
        "/Applications/Antigravity.app",
        "/Applications/Antigravity IDE.app",
        "\(AppPaths.home)/Applications/Antigravity.app",
        "\(AppPaths.home)/Applications/Antigravity IDE.app"
    ]
    for p in candidates {
        if FileManager.default.fileExists(atPath: p) { return p }
    }
    return "/Applications/Antigravity.app"
}

func isAntigravityRunning() -> Bool {
    let (code, _, _) = runCommand("/usr/bin/pgrep", ["-f", "Antigravity.*Contents/MacOS"])
    return code == 0
}

func stopAntigravityCleanly() {
    _ = runCommand("/usr/bin/pkill", ["-TERM", "-f", "Antigravity.*Contents/MacOS"])
    for _ in 0..<14 {
        if !isAntigravityRunning() { break }
        Thread.sleep(forTimeInterval: 0.25)
    }
    _ = runCommand("/usr/bin/pkill", ["-9", "-f", "Antigravity.*Contents/MacOS"])
    _ = runCommand("/usr/bin/pkill", ["-9", "-f", "language_server"])
    Thread.sleep(forTimeInterval: 0.35)
}

// MARK: - Settings & Account Store
final class MacAccountStore {
    static let shared = MacAccountStore()

    func ensureDir(_ dir: String) {
        try? FileManager.default.createDirectory(atPath: dir, withIntermediateDirectories: true)
    }

    func writeAtomic(_ path: String, text: String) {
        ensureDir((path as NSString).deletingLastPathComponent)
        let tmp = "\(path).tmp.\(getpid())"
        try? text.write(toFile: tmp, atomically: false, encoding: .utf8)
        let fm = FileManager.default
        if fm.fileExists(atPath: path) {
            try? fm.removeItem(atPath: path)
        }
        try? fm.moveItem(atPath: tmp, toPath: path)
    }

    func loadSettings() -> [String: Any] {
        var defaults: [String: Any] = [
            "ContextMonitorEnabled": true,
            "SelectedCascadeId": "",
            "AutoFollowConversation": true,
            "InAppOverlayMode": true,
            "AutoCompactEnabled": false,
            "AutoCompactMode": "pct",
            "AutoCompactThresholdPct": 60,
            "AutoCompactThresholdTokens": 250000,
            "ThemeBase": "dark",
            "LastAutoCompactByCascade": [String: Any]()
        ]
        guard let data = try? Data(contentsOf: URL(fileURLWithPath: AppPaths.settingsPath)),
              let parsed = try? JSONSerialization.jsonObject(with: data) as? [String: Any] else {
            return defaults
        }
        for (k, v) in parsed { defaults[k] = v }
        if (defaults["ThemeBase"] as? String)?.lowercased() != "light" {
            defaults["ThemeBase"] = "dark"
        }
        return defaults
    }

    func saveSettings(_ settings: [String: Any]) {
        guard let data = try? JSONSerialization.data(withJSONObject: settings, options: [.prettyPrinted]),
              let txt = String(data: data, encoding: .utf8) else { return }
        writeAtomic(AppPaths.settingsPath, text: txt)
    }

    func decodeTokenPayload(_ raw: String) -> [String: Any]? {
        let trimmed = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        var jsonStr = trimmed
        if trimmed.hasPrefix("go-keyring-base64:") {
            let b64 = String(trimmed.dropFirst("go-keyring-base64:".count))
            guard let decoded = Data(base64Encoded: b64),
                  let s = String(data: decoded, encoding: .utf8) else { return nil }
            jsonStr = s
        }
        guard let data = jsonStr.data(using: .utf8),
              let obj = try? JSONSerialization.jsonObject(with: data) as? [String: Any] else { return nil }
        return obj
    }

    func normalizeToRawJson(_ raw: String) -> String? {
        guard let obj = decodeTokenPayload(raw),
              let data = try? JSONSerialization.data(withJSONObject: obj, options: []),
              let str = String(data: data, encoding: .utf8) else { return nil }
        return str
    }

    func encodeGoKeyring(_ rawJson: String) -> String {
        let b64 = Data(rawJson.utf8).base64EncodedString()
        return "go-keyring-base64:\(b64)"
    }

    func extractTokenFields(_ rawJson: String) -> (accessToken: String, refreshToken: String, email: String) {
        guard let obj = decodeTokenPayload(rawJson) else { return ("", "", "") }
        let tokenObj = (obj["token"] as? [String: Any]) ?? obj
        let at = (tokenObj["access_token"] as? String) ?? ""
        let rt = (tokenObj["refresh_token"] as? String) ?? ""
        let em = (obj["email"] as? String) ?? ""
        return (at, rt, em)
    }

    // Antigravity >= 2.40 keeps the login under account "antigravity-unified"; older builds used "antigravity".
    static let keychainAccounts = ["antigravity-unified", "antigravity"]

    func getCurrentKeychainRawJson() -> String? {
        for acct in MacAccountStore.keychainAccounts {
            let (code, out, _) = runCommand("/usr/bin/security", ["find-generic-password", "-s", "gemini", "-a", acct, "-w"])
            if code == 0, !out.isEmpty, let norm = normalizeToRawJson(out) { return norm }
        }
        return nil
    }

    func setKeychainToken(_ rawJson: String) -> Bool {
        var ok = false
        for acct in MacAccountStore.keychainAccounts {
            var json = rawJson
            // The unified store marks its payload; tokens saved from older builds lack the flag.
            if acct == "antigravity-unified", var obj = decodeTokenPayload(rawJson), obj["unified"] == nil {
                obj["unified"] = true
                if let d = try? JSONSerialization.data(withJSONObject: obj, options: []), let s = String(data: d, encoding: .utf8) { json = s }
            }
            let payload = encodeGoKeyring(json)
            let (code, _, _) = runCommand("/usr/bin/security", ["add-generic-password", "-U", "-s", "gemini", "-a", acct, "-w", payload])
            if code == 0 { ok = true }
        }
        return ok
    }

    func deleteKeychainToken() {
        for acct in MacAccountStore.keychainAccounts {
            _ = runCommand("/usr/bin/security", ["delete-generic-password", "-s", "gemini", "-a", acct])
        }
    }

    func loadManifest() -> [String: [String: Any]] {
        ensureDir(AppPaths.accountsDir)
        guard let data = try? Data(contentsOf: URL(fileURLWithPath: AppPaths.manifestPath)),
              let obj = try? JSONSerialization.jsonObject(with: data) as? [String: [String: Any]] else {
            return [:]
        }
        return obj
    }

    func saveManifest(_ manifest: [String: [String: Any]]) {
        guard let data = try? JSONSerialization.data(withJSONObject: manifest, options: [.prettyPrinted]),
              let txt = String(data: data, encoding: .utf8) else { return }
        writeAtomic(AppPaths.manifestPath, text: txt)
    }

    func loadSavedAccounts() -> [[String: Any]] {
        var manifest = loadManifest()
        let activeJson = getCurrentKeychainRawJson()
        let activeFields = activeJson.map { extractTokenFields($0) }
        var activeEmail = activeFields?.email ?? ""
        if activeEmail.isEmpty, let at = activeFields?.accessToken, !at.isEmpty {
            activeEmail = fetchGoogleUserEmail(at) ?? ""
        }

        var result: [[String: Any]] = []
        var changed = false
        for key in manifest.keys.sorted() {
            var meta = manifest[key] ?? [:]
            let tf = (meta["token_file"] as? String) ?? "\(AppPaths.accountsDir)/\(key).token"
            guard let rawFile = try? String(contentsOfFile: tf, encoding: .utf8),
                  let norm = normalizeToRawJson(rawFile) else { continue }
            if rawFile.trimmingCharacters(in: .whitespacesAndNewlines) != norm {
                writeAtomic(tf, text: norm)
            }
            let fields = extractTokenFields(norm)
            let email = (meta["email"] as? String).flatMap { $0.isEmpty ? nil : $0 } ?? (!fields.email.isEmpty ? fields.email : key)
            let label = (meta["label"] as? String) ?? key
            let isActive = (activeJson != nil) && (
                (!activeEmail.isEmpty && activeEmail.lowercased() == email.lowercased()) ||
                (!activeFields!.refreshToken.isEmpty && activeFields!.refreshToken == fields.refreshToken) ||
                (!activeFields!.accessToken.isEmpty && activeFields!.accessToken == fields.accessToken)
            )
            if meta["email"] as? String != email {
                meta["email"] = email
                manifest[key] = meta
                changed = true
            }
            result.append([
                "key": key,
                "label": label,
                "email": email,
                "tokenFile": tf,
                "savedAt": (meta["saved_at"] as? String) ?? "",
                "rawJson": norm,
                "accessToken": fields.accessToken,
                "refreshToken": fields.refreshToken,
                "isActive": isActive
            ])
        }
        if changed { saveManifest(manifest) }
        return result
    }

    func saveCurrentSession() -> (Bool, String) {
        guard let rawJson = getCurrentKeychainRawJson() else {
            return (false, "No active Antigravity session in macOS Keychain.")
        }
        let fields = extractTokenFields(rawJson)
        var email = fields.email
        if email.isEmpty && !fields.accessToken.isEmpty {
            email = fetchGoogleUserEmail(fields.accessToken) ?? ""
        }
        if email.isEmpty {
            return (false, "Could not resolve account email from current session.")
        }
        let safeKey = email.replacingOccurrences(of: "/", with: "_")
        let tf = "\(AppPaths.accountsDir)/\(safeKey).token"
        writeAtomic(tf, text: rawJson)
        var manifest = loadManifest()
        let existingLabel = (manifest[safeKey]?["label"] as? String) ?? email
        let df = DateFormatter()
        df.dateFormat = "yyyy-MM-dd HH:mm:ss"
        manifest[safeKey] = [
            "label": existingLabel,
            "email": email,
            "token_file": tf,
            "saved_at": df.string(from: Date())
        ]
        saveManifest(manifest)
        return (true, email)
    }

    func switchToAccount(key: String, overlayMode: Bool) -> (Bool, String) {
        let accounts = loadSavedAccounts()
        guard let acc = accounts.first(where: { ($0["key"] as? String) == key }),
              let rawJson = acc["rawJson"] as? String else {
            return (false, "Account not found.")
        }
        let email = (acc["email"] as? String) ?? key
        stopAntigravityCleanly()
        guard setKeychainToken(rawJson) else {
            return (false, "Failed to update macOS Keychain.")
        }
        updateAppStorage(email: email, preSeedCascadeId: nil)
        launchAntigravity(overlayMode: overlayMode)
        return (true, email)
    }

    func logoutAndLaunchNew(overlayMode: Bool) {
        stopAntigravityCleanly()
        deleteKeychainToken()
        launchAntigravity(overlayMode: overlayMode)
    }

    func deleteAccount(key: String) {
        var manifest = loadManifest()
        if let tf = manifest[key]?["token_file"] as? String {
            try? FileManager.default.removeItem(atPath: tf)
        }
        manifest.removeValue(forKey: key)
        saveManifest(manifest)
    }

    func renameAccount(key: String, newLabel: String) {
        var manifest = loadManifest()
        if var entry = manifest[key] {
            entry["label"] = newLabel
            manifest[key] = entry
            saveManifest(manifest)
        }
    }

    func launchAntigravity(overlayMode: Bool) {
        let appPath = findAntigravityAppPath()
        var args = ["-a", appPath]
        if overlayMode {
            args.append(contentsOf: ["--args", "--remote-debugging-port=0"])
        }
        _ = runCommand("/usr/bin/open", args)
    }

    func focusOrLaunchAntigravity(launchIfClosed: Bool, overlayMode: Bool) {
        if isAntigravityRunning() {
            _ = runCommand("/usr/bin/open", ["antigravity://open"])
            return
        }
        if launchIfClosed {
            launchAntigravity(overlayMode: overlayMode)
        }
    }

    func isSidecarHeartbeatFresh(maxAgeMs: Double = 8500) -> Bool {
        guard let data = try? Data(contentsOf: URL(fileURLWithPath: AppPaths.heartbeatPath)),
              let dict = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
              let lastMs = dict["lastPollMs"] as? Double else { return false }
        let nowMs = Date().timeIntervalSince1970 * 1000.0
        return (nowMs - lastMs) >= -2000 && (nowMs - lastMs) <= maxAgeMs
    }

    func ensureContextPluginInstalled() {
        let targetMain = "\(AppPaths.pluginTargetDir)/sidecars/context_monitor/main.mjs"
        if FileManager.default.fileExists(atPath: targetMain) { return }
        guard let resPath = Bundle.main.resourcePath else { return }
        let srcDir = "\(resPath)/antigravity-context-plugin"
        if FileManager.default.fileExists(atPath: "\(srcDir)/plugin.json") {
            let fm = FileManager.default
            ensureDir((AppPaths.pluginTargetDir as NSString).deletingLastPathComponent)
            try? fm.removeItem(atPath: AppPaths.pluginTargetDir)
            try? fm.copyItem(atPath: srcDir, toPath: AppPaths.pluginTargetDir)
        }
    }

    func updateAppStorage(email: String?, preSeedCascadeId: String?) {
        guard let data = try? Data(contentsOf: URL(fileURLWithPath: AppPaths.appStoragePath)),
              var outer = try? JSONSerialization.jsonObject(with: data) as? [String: Any] else { return }

        if let em = email, !em.isEmpty {
            outer["agy.onboarding.lastLoginUsername"] = em
        }

        var auxObj: [String: Any] = [:]
        if let auxStr = outer["aux-pane-v2-session"] as? String,
           let auxData = auxStr.data(using: .utf8),
           let parsed = try? JSONSerialization.jsonObject(with: auxData) as? [String: Any] {
            auxObj = parsed
        }
        auxObj["version"] = 1
        var convPanes = (auxObj["conversationPanes"] as? [String: Any]) ?? [:]
        if let cid = preSeedCascadeId, !cid.isEmpty {
            var pane = (convPanes[cid] as? [String: Any]) ?? [:]
            pane = ensureSidecarTab(in: pane)
            convPanes[cid] = pane
        }
        auxObj["conversationPanes"] = convPanes
        var homePane = (auxObj["homePane"] as? [String: Any]) ?? [:]
        homePane = ensureSidecarTab(in: homePane)
        auxObj["homePane"] = homePane

        if let innerData = try? JSONSerialization.data(withJSONObject: auxObj, options: []),
           let innerStr = String(data: innerData, encoding: .utf8) {
            outer["aux-pane-v2-session"] = innerStr
        }

        if let outData = try? JSONSerialization.data(withJSONObject: outer, options: []),
           let outStr = String(data: outData, encoding: .utf8) {
            writeAtomic(AppPaths.appStoragePath, text: outStr)
        }
    }

    private func ensureSidecarTab(in pane: [String: Any]) -> [String: Any] {
        var next = pane
        let tabId = "sidecar__antigravity-context-monitor/context_monitor__/"
        var tabs = (next["tabs"] as? [[String: Any]]) ?? []
        if !tabs.contains(where: { ($0["id"] as? String) == tabId }) {
            let tab: [String: Any] = [
                "id": tabId,
                "content": [
                    "type": "sidecarView",
                    "sidecarView": [
                        "sidecarId": "antigravity-context-monitor/context_monitor",
                        "path": "/",
                        "title": "Context & Compact",
                        "queryParams": [String: Any]()
                    ]
                ]
            ]
            tabs.append(tab)
        }
        next["tabs"] = tabs
        next["activeTabId"] = tabId
        return next
    }

    func fetchGoogleUserEmail(_ accessToken: String) -> String? {
        guard let url = URL(string: "https://www.googleapis.com/oauth2/v3/userinfo") else { return nil }
        var req = URLRequest(url: url, timeoutInterval: 4.0)
        req.setValue("Bearer \(accessToken)", forHTTPHeaderField: "Authorization")
        let sem = DispatchSemaphore(value: 0)
        var email: String? = nil
        URLSession.shared.dataTask(with: req) { data, _, _ in
            defer { sem.signal() }
            guard let data = data,
                  let obj = try? JSONSerialization.jsonObject(with: data) as? [String: Any] else { return }
            email = obj["email"] as? String
        }.resume()
        _ = sem.wait(timeout: .now() + 4.5)
        return email
    }
}

// MARK: - Quota & Language Server Client
final class MacQuotaAndLsClient {
    static let shared = MacQuotaAndLsClient()
    private let cloudCodeBase = "https://daily-cloudcode-pa.googleapis.com"
    private var stepCache: [String: (fetchedCount: Int, userTasks: [(stepIndex: Int, title: String)])] = [:]

    private func httpJson(_ urlStr: String, method: String = "POST", headers: [String: String] = [:], body: Any? = nil, timeout: TimeInterval = 8.0) -> (Int, [String: Any]?) {
        guard let url = URL(string: urlStr) else { return (0, nil) }
        var req = URLRequest(url: url, timeoutInterval: timeout)
        req.httpMethod = method
        for (k, v) in headers { req.setValue(v, forHTTPHeaderField: k) }
        if let b = body {
            req.httpBody = try? JSONSerialization.data(withJSONObject: b, options: [])
        }
        let sem = DispatchSemaphore(value: 0)
        var statusCode = 0
        var parsed: [String: Any]? = nil
        URLSession.shared.dataTask(with: req) { data, resp, _ in
            defer { sem.signal() }
            statusCode = (resp as? HTTPURLResponse)?.statusCode ?? 0
            if let data = data, !data.isEmpty {
                parsed = try? JSONSerialization.jsonObject(with: data) as? [String: Any]
            }
        }.resume()
        _ = sem.wait(timeout: .now() + timeout + 0.5)
        return (statusCode, parsed)
    }

    private func refreshAccessToken(_ refreshToken: String) -> String? {
        guard !refreshToken.isEmpty, let url = URL(string: "https://oauth2.googleapis.com/token") else { return nil }
        var req = URLRequest(url: url, timeoutInterval: 6.0)
        req.httpMethod = "POST"
        req.setValue("application/x-www-form-urlencoded", forHTTPHeaderField: "Content-Type")
        let comps = [
            "client_id=\(OAUTH_CLIENT_ID.addingPercentEncoding(withAllowedCharacters: .urlQueryAllowed) ?? "")",
            "client_secret=\(OAUTH_CLIENT_SECRET.addingPercentEncoding(withAllowedCharacters: .urlQueryAllowed) ?? "")",
            "grant_type=refresh_token",
            "refresh_token=\(refreshToken.addingPercentEncoding(withAllowedCharacters: .urlQueryAllowed) ?? "")"
        ].joined(separator: "&")
        req.httpBody = comps.data(using: .utf8)
        let sem = DispatchSemaphore(value: 0)
        var newTok: String? = nil
        URLSession.shared.dataTask(with: req) { data, resp, _ in
            defer { sem.signal() }
            guard (resp as? HTTPURLResponse)?.statusCode == 200,
                  let data = data,
                  let obj = try? JSONSerialization.jsonObject(with: data) as? [String: Any] else { return }
            newTok = obj["access_token"] as? String
        }.resume()
        _ = sem.wait(timeout: .now() + 6.5)
        return newTok
    }

    func fetchAccountQuota(_ acc: [String: Any]) -> [String: Any] {
        let email = (acc["email"] as? String) ?? ""
        var at = (acc["accessToken"] as? String) ?? ""
        let rt = (acc["refreshToken"] as? String) ?? ""
        if at.isEmpty, let refreshed = refreshAccessToken(rt) { at = refreshed }
        if at.isEmpty {
            return ["email": email, "success": false, "error": "Missing access token"]
        }

        var headers = [
            "Authorization": "Bearer \(at)",
            "Content-Type": "application/json",
            "User-Agent": "antigravity/2.39.0"
        ]
        var (code, lca) = httpJson("\(cloudCodeBase)/v1internal:loadCodeAssist", headers: headers, body: ["metadata": ["ideType": "JETSKI", "pluginType": "GEMINI"]])
        if code == 401, let refreshed = refreshAccessToken(rt) {
            at = refreshed
            headers["Authorization"] = "Bearer \(at)"
            (code, lca) = httpJson("\(cloudCodeBase)/v1internal:loadCodeAssist", headers: headers, body: ["metadata": ["ideType": "JETSKI", "pluginType": "GEMINI"]])
        }
        let projectId = (lca?["cloudaicompanionProject"] as? String) ?? "aicode-consumers"
        let paidTier = (lca?["paidTier"] as? [String: Any])?["name"] as? String
        let currTier = (lca?["currentTier"] as? [String: Any])?["name"] as? String
        let planName = paidTier ?? currTier ?? "Antigravity"

        let (_, summary) = httpJson("\(cloudCodeBase)/v1internal:retrieveUserQuotaSummary", headers: headers, body: ["project": projectId])
        let (mCode, modelsRes) = httpJson("\(cloudCodeBase)/v1internal:fetchAvailableModels", headers: headers, body: ["project": projectId])
        if mCode < 200 || mCode >= 300 || modelsRes == nil {
            return ["email": email, "success": false, "error": "Quota API HTTP \(mCode)"]
        }

        var claude5h = 100.0
        var claude5hReset = "No active limit"
        var claude5hISO = ""
        var claudeWk = 100.0
        var claudeWkReset = "No active limit"
        var claudeWkISO = ""
        // Current API nests buckets under groups[]; older responses had them at the top level.
        var buckets = (summary?["buckets"] as? [[String: Any]]) ?? []
        for g in (summary?["groups"] as? [[String: Any]]) ?? [] { buckets += (g["buckets"] as? [[String: Any]]) ?? [] }
        for b in buckets {
            let bid = ((b["quotaId"] as? String) ?? (b["bucketId"] as? String) ?? "").lowercased()
            let rem = (b["remainingFraction"] as? Double) ?? 0.0 // Protobuf3 omits 0.0
            let iso = (b["resetTime"] as? String) ?? ""
            let rst = formatReset(iso)
            if bid.contains("3p-5h") {
                claude5h = min(claude5h, rem * 100.0)
                claude5hReset = rst
                claude5hISO = iso
            } else if bid.contains("3p-weekly") {
                claudeWk = min(claudeWk, rem * 100.0)
                claudeWkReset = rst
                claudeWkISO = iso
            }
        }

        var modelsList: [[String: Any]] = []
        var geminiRem = 100.0
        var geminiReset = "No active limit"
        var geminiISO = ""
        if let modelsDict = modelsRes?["models"] as? [String: [String: Any]] {
            for (mId, mInfo) in modelsDict {
                if (mInfo["isInternal"] as? Bool) == true { continue }
                guard let qi = mInfo["quotaInfo"] as? [String: Any] else { continue }
                let remFrac = (qi["remainingFraction"] as? Double) ?? 0.0 // Protobuf3 omits 0.0
                let remPct = (remFrac * 1000.0).rounded() / 10.0
                let disp = (mInfo["displayName"] as? String) ?? mId
                let rstRaw = (qi["resetTime"] as? String) ?? ""
                let rstSum = formatReset(rstRaw)
                let lowId = (mId + " " + disp).lowercased()
                let isClaude = lowId.contains("claude") || lowId.contains("gpt")
                if !isClaude {
                    if (lowId.contains("preview") || lowId.contains("tab_")) && remFrac >= 0.999 && rstRaw.isEmpty { continue }
                    if remPct < geminiRem {
                        geminiRem = remPct
                        geminiReset = rstSum
                        geminiISO = rstRaw
                    }
                }
                modelsList.append([
                    "id": mId,
                    "displayName": disp,
                    "remainingPercent": remPct,
                    "resetSummary": rstSum
                ])
            }
        }
        modelsList.sort { ($0["displayName"] as? String ?? "") < ($1["displayName"] as? String ?? "") }

        return [
            "email": email,
            "planName": planName,
            "success": true,
            "geminiRemainingPct": (geminiRem * 10).rounded() / 10,
            "geminiResetSummary": geminiReset,
            "claude5hRemainingPct": (claude5h * 10).rounded() / 10,
            "claude5hResetSummary": claude5hReset,
            "claudeWeeklyRemainingPct": (claudeWk * 10).rounded() / 10,
            "claudeWeeklyResetSummary": claudeWkReset,
            "geminiResetISO": geminiISO,
            "claude5hResetISO": claude5hISO,
            "claudeWeeklyResetISO": claudeWkISO,
            "models": modelsList
        ]
    }

    func formatReset(_ iso: String) -> String {
        if iso.isEmpty { return "No active limit" }
        let f = ISO8601DateFormatter()
        f.formatOptions = [.withInternetDateTime, .withFractionalSeconds]
        var dt = f.date(from: iso)
        if dt == nil {
            f.formatOptions = [.withInternetDateTime]
            dt = f.date(from: iso)
        }
        guard let d = dt else { return iso }
        let secs = Int(d.timeIntervalSinceNow)
        if secs <= 0 { return "Ready to reset" }
        let days = secs / 86400
        let hrs = (secs % 86400) / 3600
        let mins = (secs % 3600) / 60
        if days > 0 { return "\(days)d \(hrs)h" }
        if hrs > 0 { return "\(hrs)h \(mins)m" }
        return "\(max(1, mins))m"
    }

    func discoverLs() -> (pid: Int32, port: Int, csrf: String)? {
        guard let files = try? FileManager.default.contentsOfDirectory(atPath: AppPaths.daemonDir) else { return nil }
        let hubs = files.filter { $0.lowercased().hasPrefix("hub_") && $0.lowercased().hasSuffix(".json") }
            .map { path -> (String, Date) in
                let full = "\(AppPaths.daemonDir)/\(path)"
                let mtime = (try? FileManager.default.attributesOfItem(atPath: full)[.modificationDate] as? Date) ?? Date.distantPast
                return (full, mtime)
            }
            .sorted { $0.1 > $1.1 }

        for (full, _) in hubs {
            guard let data = try? Data(contentsOf: URL(fileURLWithPath: full)),
                  let d = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
                  let port = d["httpPort"] as? Int,
                  let csrf = d["csrfToken"] as? String,
                  let pid = d["pid"] as? Int32,
                  isProcessAlive(pid) else { continue }
            return (pid, port, csrf)
        }
        return nil
    }

    private func lsRpc(_ ls: (pid: Int32, port: Int, csrf: String), method: String, body: [String: Any]) -> [String: Any]? {
        let headers = [
            "Content-Type": "application/json",
            "Connect-Protocol-Version": "1",
            "x-codeium-csrf-token": ls.csrf
        ]
        let (code, res) = httpJson("http://127.0.0.1:\(ls.port)/exa.language_server_pb.LanguageServerService/\(method)", headers: headers, body: body, timeout: 6.0)
        return (code >= 200 && code < 300) ? res : nil
    }

    func enableContextPluginViaLs(_ ls: (pid: Int32, port: Int, csrf: String)) {
        _ = lsRpc(ls, method: "JetboxWriteState", body: ["userConfig": ["plugins": ["antigravity-context-monitor": ["enabled": true]]]])
        _ = lsRpc(ls, method: "ManageSidecar", body: ["sidecarId": "antigravity-context-monitor/context_monitor", "action": 2])
    }

    func triggerCompact(cascadeId: String) -> (Bool, String) {
        guard let ls = discoverLs() else { return (false, "Language server offline.") }
        if lsRpc(ls, method: "SendUserCascadeMessage", body: [
            "cascadeId": cascadeId,
            "items": [["item": ["slashCommand": ["info": ["name": "compact", "type": 1], "argumentValues": [String: Any]()]]]]
        ]) != nil {
            return (true, "Compaction triggered!")
        }
        if lsRpc(ls, method: "SendUserCascadeMessage", body: [
            "cascadeId": cascadeId,
            "items": [["item": ["text": "/compact"]]]
        ]) != nil {
            return (true, "Compaction triggered!")
        }
        return (false, "Failed to send /compact.")
    }

    func tryOpenContextPaneViaCdp() -> Bool {
        guard isAntigravityRunning(),
              let raw = try? String(contentsOfFile: AppPaths.devToolsPortPath, encoding: .utf8) else { return false }
        let lines = raw.components(separatedBy: .newlines).map { $0.trimmingCharacters(in: .whitespacesAndNewlines) }.filter { !$0.isEmpty }
        guard lines.count >= 2, let port = Int(lines[0]), port > 0, lines[1].hasPrefix("/devtools/browser/") else { return false }
        guard let wsUrl = URL(string: "ws://127.0.0.1:\(port)\(lines[1])") else { return false }

        let task = URLSession.shared.webSocketTask(with: wsUrl)
        task.resume()
        defer { task.cancel(with: .normalClosure, reason: nil) }

        func sendJson(_ obj: [String: Any]) -> Bool {
            guard let d = try? JSONSerialization.data(withJSONObject: obj),
                  let s = String(data: d, encoding: .utf8) else { return false }
            let sem = DispatchSemaphore(value: 0)
            var ok = false
            task.send(.string(s)) { err in ok = (err == nil); sem.signal() }
            _ = sem.wait(timeout: .now() + 2.0)
            return ok
        }
        func recvById(_ expectedId: Int) -> [String: Any]? {
            for _ in 0..<8 {
                let sem = DispatchSemaphore(value: 0)
                var out: [String: Any]? = nil
                task.receive { res in
                    if case .success(.string(let txt)) = res,
                       let d = txt.data(using: .utf8),
                       let obj = try? JSONSerialization.jsonObject(with: d) as? [String: Any] {
                        out = obj
                    }
                    sem.signal()
                }
                _ = sem.wait(timeout: .now() + 2.0)
                if let o = out, (o["id"] as? Int) == expectedId { return o }
            }
            return nil
        }

        guard sendJson(["id": 1, "method": "Target.getTargets"]),
              let tResp = recvById(1),
              let tRes = tResp["result"] as? [String: Any],
              let infos = tRes["targetInfos"] as? [[String: Any]],
              let page = infos.first(where: { ($0["type"] as? String) == "page" && (($0["url"] as? String) ?? "").hasPrefix("http://127.0.0.1:") }),
              let targetId = page["targetId"] as? String else { return false }

        guard sendJson(["id": 2, "method": "Target.attachToTarget", "params": ["targetId": targetId, "flatten": true]]),
              let aResp = recvById(2),
              let aRes = aResp["result"] as? [String: Any],
              let sessionId = aRes["sessionId"] as? String else { return false }

        let js = "(function(){var btns=Array.from(document.querySelectorAll('button,[role=tab],[role=menuitem]'));var tab=btns.find(function(b){var t=(b.textContent||'').trim();return t==='Context & Compact'||t.indexOf('Ctx ')===0;});if(tab){tab.click();return 'clicked_tab';}var plus=btns.find(function(b){var l=(b.getAttribute('aria-label')||b.getAttribute('title')||'').toLowerCase();return l.indexOf('add tab')>=0||l.indexOf('new tab')>=0||l.indexOf('open')>=0;});if(plus){plus.click();setTimeout(function(){var m=Array.from(document.querySelectorAll('[role=menuitem],button')).find(function(x){return (x.textContent||'').indexOf('Context & Compact')>=0;});if(m)m.click();},180);return 'clicked_plus';}return 'not_found';})()"
        guard sendJson(["id": 3, "sessionId": sessionId, "method": "Runtime.evaluate", "params": ["expression": js, "returnByValue": true]]),
              let eResp = recvById(3),
              let eRes = eResp["result"] as? [String: Any],
              let inner = eRes["result"] as? [String: Any],
              let val = inner["value"] as? String else { return false }
        return val == "clicked_tab" || val == "clicked_plus"
    }

    func fetchContextTelemetry() -> [String: Any] {
        var settings = MacAccountStore.shared.loadSettings()
        guard let ls = discoverLs() else {
            return ["connected": false, "error": "Language server offline", "settings": settings, "conversations": [], "tasks": []]
        }
        let trajRes = lsRpc(ls, method: "GetAllCascadeTrajectories", body: ["metadata": ["ideName": "antigravity", "extensionName": "antigravity"]]) ?? [:]
        let cfgRes = lsRpc(ls, method: "GetCascadeModelConfigData", body: [:]) ?? [:]
        var modelLabels: [String: String] = [:]
        for c in (cfgRes["clientModelConfigs"] as? [[String: Any]]) ?? [] {
            if let m = (c["modelOrAlias"] as? [String: Any])?["model"] as? String,
               let lbl = c["label"] as? String {
                modelLabels[m] = lbl
            }
        }

        let summaries = (trajRes["trajectorySummaries"] as? [String: [String: Any]]) ?? [:]
        let isoFmt = ISO8601DateFormatter()
        var convs: [[String: Any]] = []
        for (cid, info) in summaries {
            let lmStr = (info["lastModifiedTime"] as? String) ?? ""
            let lmMs = (isoFmt.date(from: lmStr)?.timeIntervalSince1970 ?? 0) * 1000.0
            let status = (info["status"] as? String) ?? ""
            convs.append([
                "cascadeId": cid,
                "title": ((info["summary"] as? String) ?? "(Untitled)").trimmingCharacters(in: .whitespacesAndNewlines),
                "status": status,
                "isRunning": status == "CASCADE_RUN_STATUS_RUNNING",
                "stepCount": (info["stepCount"] as? Int) ?? 0,
                "lastModifiedMs": lmMs
            ])
        }
        convs.sort { ($0["lastModifiedMs"] as? Double ?? 0) > ($1["lastModifiedMs"] as? Double ?? 0) }

        let autoFollow = (settings["AutoFollowConversation"] as? Bool) ?? true
        let selectedCid = (settings["SelectedCascadeId"] as? String) ?? ""
        var target = (!autoFollow && !selectedCid.isEmpty) ? convs.first(where: { ($0["cascadeId"] as? String) == selectedCid }) : nil
        if target == nil { target = convs.first }
        guard let tgt = target, let cid = tgt["cascadeId"] as? String else {
            return ["connected": true, "port": ls.port, "settings": settings, "conversations": convs, "tasks": [], "error": "No active conversations"]
        }

        let gmRes = lsRpc(ls, method: "GetCascadeTrajectoryGeneratorMetadata", body: ["cascadeId": cid]) ?? [:]
        let gmList = (gmRes["generatorMetadata"] as? [[String: Any]]) ?? []
        var latestCm: [String: Any]? = nil
        for item in gmList.reversed() {
            if let cm = item["chatModel"] as? [String: Any], cm["usage"] != nil {
                latestCm = cm
                break
            }
        }

        let usage = (latestCm?["usage"] as? [String: Any]) ?? [:]
        let inp = (usage["inputTokens"] as? Int) ?? Int((usage["inputTokens"] as? String) ?? "0") ?? 0
        let cache = (usage["cacheReadTokens"] as? Int) ?? Int((usage["cacheReadTokens"] as? String) ?? "0") ?? 0
        let out = (usage["outputTokens"] as? Int) ?? Int((usage["outputTokens"] as? String) ?? "0") ?? 0
        let total = inp + cache + out
        let modelId = (latestCm?["model"] as? String) ?? ""
        let modelDisp = modelLabels[modelId] ?? (latestCm?["modelDisplayName"] as? String) ?? (modelId.isEmpty ? "Unknown" : modelId)
        let limit = (modelId + " " + modelDisp).lowercased().contains("claude") ? 200000 : 1000000
        let pct = min(100.0, (Double(total) * 1000.0 / Double(limit)).rounded() / 10.0)
        let cacheHit = (inp + cache) > 0 ? (Double(cache) * 1000.0 / Double(inp + cache)).rounded() / 10.0 : 0.0

        let stepCount = (tgt["stepCount"] as? Int) ?? 0
        let userTasks = getIncrementalUserTasks(ls: ls, cascadeId: cid, totalSteps: stepCount)
        let tasks = buildPerTaskBreakdown(userTasks: userTasks, gmList: gmList)

        var autoNotice = ""
        let isRunning = (tgt["isRunning"] as? Bool) ?? false
        if (settings["AutoCompactEnabled"] as? Bool) == true && !isRunning && total > 0 {
            let mode = (settings["AutoCompactMode"] as? String) ?? "pct"
            let thPct = (settings["AutoCompactThresholdPct"] as? Int) ?? 60
            let thTok = (settings["AutoCompactThresholdTokens"] as? Int) ?? 250000
            let hit = (mode == "tokens") ? (total >= thTok) : (pct >= Double(thPct))
            if hit {
                var byCascade = (settings["LastAutoCompactByCascade"] as? [String: [String: Any]]) ?? [:]
                let last = byCascade[cid]
                let lastSteps = (last?["stepCount"] as? Int) ?? 0
                let lastDate = (last?["timestampUtc"] as? String).flatMap { isoFmt.date(from: $0) } ?? Date.distantPast
                if stepCount > lastSteps + 1 && Date().timeIntervalSince(lastDate) >= 75.0 {
                    byCascade[cid] = ["stepCount": stepCount, "timestampUtc": isoFmt.string(from: Date())]
                    settings["LastAutoCompactByCascade"] = byCascade
                    MacAccountStore.shared.saveSettings(settings)
                    let (ok, msg) = triggerCompact(cascadeId: cid)
                    autoNotice = ok ? "Auto-Compacted at \(pct)%" : msg
                }
            }
        }

        return [
            "connected": true,
            "port": ls.port,
            "cascadeId": cid,
            "conversationTitle": (tgt["title"] as? String) ?? "",
            "isRunning": isRunning,
            "stepCount": stepCount,
            "modelDisplayName": modelDisp,
            "inputTokens": inp,
            "cacheReadTokens": cache,
            "outputTokens": out,
            "totalContextTokens": total,
            "contextLimitTokens": limit,
            "contextUsedPercent": pct,
            "cacheHitPercent": cacheHit,
            "conversations": convs,
            "tasks": tasks,
            "settings": settings,
            "autoCompactNotice": autoNotice
        ]
    }

    private func cleanPromptText(_ step: [String: Any]) -> String {
        guard let ui = step["userInput"] as? [String: Any] else { return "" }
        var raw = (ui["userResponse"] as? String) ?? ""
        if raw.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty,
           let items = ui["items"] as? [[String: Any]] {
            raw = items.compactMap { $0["text"] as? String }.joined(separator: " ")
        }
        if raw.isEmpty { return "" }
        if let r1 = raw.range(of: "<USER_REQUEST>"), let r2 = raw.range(of: "</USER_REQUEST>", range: r1.upperBound..<raw.endIndex) {
            raw = String(raw[r1.upperBound..<r2.lowerBound])
        }
        let line = raw.components(separatedBy: .newlines).map { $0.trimmingCharacters(in: .whitespacesAndNewlines) }.first(where: { !$0.isEmpty && !$0.hasPrefix("<") }) ?? ""
        return line.count > 72 ? String(line.prefix(69)) + "..." : line
    }

    private func getIncrementalUserTasks(ls: (pid: Int32, port: Int, csrf: String), cascadeId: String, totalSteps: Int) -> [(stepIndex: Int, title: String)] {
        var entry = stepCache[cascadeId] ?? (0, [])
        if totalSteps < entry.fetchedCount {
            entry = (0, [])
        }
        var offset = entry.fetchedCount
        var safety = 0
        while offset < totalSteps && safety < 20 {
            safety += 1
            guard let res = lsRpc(ls, method: "GetCascadeTrajectorySteps", body: ["cascadeId": cascadeId, "stepOffset": offset]),
                  let steps = res["steps"] as? [[String: Any]], !steps.isEmpty else { break }
            for (i, s) in steps.enumerated() {
                if (s["type"] as? String) == "CORTEX_STEP_TYPE_USER_INPUT" {
                    let title = cleanPromptText(s)
                    if !title.isEmpty { entry.userTasks.append((offset + i, title)) }
                }
            }
            offset += steps.count
            entry.fetchedCount = offset
            if steps.count < 50 && offset < totalSteps { break }
        }
        stepCache[cascadeId] = entry
        return entry.userTasks
    }

    private func buildPerTaskBreakdown(userTasks: [(stepIndex: Int, title: String)], gmList: [[String: Any]]) -> [[String: Any]] {
        var calls: [(stepIdx: Int, inp: Int, cache: Int, out: Int, total: Int)] = []
        for g in gmList {
            guard let cm = g["chatModel"] as? [String: Any], let u = cm["usage"] as? [String: Any] else { continue }
            let idx = (g["stepIndices"] as? [Int])?.first ?? 0
            let inp = (u["inputTokens"] as? Int) ?? Int((u["inputTokens"] as? String) ?? "0") ?? 0
            let cache = (u["cacheReadTokens"] as? Int) ?? Int((u["cacheReadTokens"] as? String) ?? "0") ?? 0
            let out = (u["outputTokens"] as? Int) ?? Int((u["outputTokens"] as? String) ?? "0") ?? 0
            calls.append((idx, inp, cache, out, inp + cache + out))
        }
        if calls.isEmpty { return [] }
        let src = userTasks.isEmpty ? [(0, "Current Conversation")] : userTasks
        var res: [[String: Any]] = []
        var prevEnd = 0
        for (i, t) in src.enumerated() {
            let minS = i == 0 ? 0 : t.stepIndex
            let maxS = (i + 1 < src.count) ? src[i + 1].stepIndex : Int.max
            let matched = calls.filter { $0.stepIdx >= minS && $0.stepIdx < maxS }
            if matched.isEmpty { continue }
            var sIn = 0, sOut = 0, sCache = 0
            for c in matched { sIn += c.inp; sOut += c.out; sCache += c.cache }
            let endCtx = matched.last!.total
            let delta = endCtx - prevEnd
            prevEnd = endCtx
            res.append([
                "taskNumber": i + 1,
                "title": t.title,
                "callCount": matched.count,
                "freshInputTokens": sIn,
                "outputTokens": sOut,
                "cacheReadTokens": sCache,
                "newTokensUsed": sIn + sOut,
                "contextDeltaTokens": delta
            ])
        }
        return res.reversed()
    }
}

// MARK: - Embedded Web UI (Personal Design System v1.1)
let EMBEDDED_UI_HTML = """
<!doctype html>
<html lang="en" data-pds-theme="dark">
<head>
<meta charset="utf-8" />
<meta name="viewport" content="width=device-width,initial-scale=1" />
<style>
  html[data-pds-theme="dark"], :root {
    --pds-bg: #0D0D0F; --pds-card: rgba(21,21,24,0.92); --pds-sub: #1C1C20; --pds-elevated: #28282E;
    --pds-border: #303036; --pds-border-strong: #4A4A52;
    --pds-ink: #F5F5F4; --pds-ink-2: #B8B5AD; --pds-ink-3: #8E8B84; --pds-bar: #ECECE9;
    --pds-red: #E51937; --pds-red-top: #F22442; --pds-red-bot: #C8102B; --pds-red-glow: rgba(229,25,55,0.16);
    --pds-dot: rgba(245,245,244,0.055); --pds-aura-neu: rgba(245,245,244,0.035);
  }
  html[data-pds-theme="light"] {
    --pds-bg: #F3F1EC; --pds-card: rgba(252,251,248,0.94); --pds-sub: #EAE6DF; --pds-elevated: #FFFFFF;
    --pds-border: #CFCAC0; --pds-border-strong: #9E988E;
    --pds-ink: #161616; --pds-ink-2: #4F4C46; --pds-ink-3: #6E6A63; --pds-bar: #222224;
    --pds-red: #D91430; --pds-red-top: #E51937; --pds-red-bot: #B80E26; --pds-red-glow: rgba(229,25,55,0.10);
    --pds-dot: rgba(23,23,23,0.06); --pds-aura-neu: rgba(23,23,23,0.035);
  }
  * { box-sizing: border-box; user-select: none; }
  html, body { margin: 0; padding: 0; background: var(--pds-bg); color: var(--pds-ink); font-family: -apple-system, BlinkMacSystemFont, "SF Pro Text", sans-serif; font-size: 13px; min-height: 100vh; }
  .pds-ambient { position: fixed; inset: 0; pointer-events: none; z-index: 0; overflow: hidden; }
  .pds-aura-r { position: absolute; width: 480px; height: 480px; top: -150px; right: -120px; border-radius: 50%; background: radial-gradient(circle, var(--pds-red-glow) 0%, transparent 70%); animation: pdsDrift 22s ease-in-out infinite alternate; }
  .pds-aura-n { position: absolute; width: 420px; height: 420px; bottom: -140px; left: -110px; border-radius: 50%; background: radial-gradient(circle, var(--pds-aura-neu) 0%, transparent 72%); animation: pdsDrift 28s ease-in-out infinite alternate-reverse; }
  .pds-texture { position: fixed; inset: 0; pointer-events: none; z-index: 1; background-image: radial-gradient(var(--pds-dot) 1px, transparent 1px), url("data:image/svg+xml,%3Csvg xmlns='http://www.w3.org/2000/svg' width='160' height='160'%3E%3Cfilter id='n'%3E%3CfeTurbulence type='fractalNoise' baseFrequency='0.85' numOctaves='2' stitchTiles='stitch'/%3E%3C/filter%3E%3Crect width='100%25' height='100%25' filter='url(%23n)' opacity='0.045'/%3E%3C/svg%3E"); background-size: 18px 18px, 160px 160px; }
  @keyframes pdsDrift { 0%{transform:translate3d(0,0,0)} 50%{transform:translate3d(-40px,30px,0)} 100%{transform:translate3d(24px,-20px,0)} }
  .pds-shell { position: relative; z-index: 2; padding: 18px 20px 28px; }
  .pds-card { background: var(--pds-card); border: 1px solid var(--pds-border); border-radius: 12px; padding: 14px 16px; margin-bottom: 12px; }
  .pds-row { display: flex; align-items: center; justify-content: space-between; gap: 10px; }
  .pds-brand { display: flex; align-items: center; gap: 10px; }
  .pds-mark { width: 7px; height: 22px; border-radius: 3px; background: var(--pds-red); }
  .pds-title { font-size: 15px; font-weight: 700; color: var(--pds-ink); }
  .pds-sub { font-size: 11.5px; color: var(--pds-ink-2); }
  .pds-tabs { display: flex; align-items: center; gap: 6px; }
  .pds-tab { display: inline-flex; align-items: center; gap: 6px; padding: 7px 14px; border-radius: 8px; font-size: 12.5px; font-weight: 600; background: var(--pds-sub); color: var(--pds-ink-2); border: 1px solid var(--pds-border); cursor: pointer; }
  .pds-tab.active { background: var(--pds-elevated); color: var(--pds-ink); border-color: var(--pds-border-strong); font-weight: 700; }
  .pds-tab.active::before, .pds-pill.active::before { content: ""; width: 6px; height: 6px; border-radius: 50%; background: var(--pds-red); }
  .pds-btn-primary { background: linear-gradient(180deg, var(--pds-red-top) 0%, var(--pds-red-bot) 100%); color: #fff; border: 1px solid var(--pds-red); border-radius: 8px; padding: 8px 15px; font-size: 12.5px; font-weight: 600; box-shadow: inset 0 1px 0 rgba(255,255,255,0.22), 0 4px 12px rgba(229,25,55,0.22); cursor: pointer; }
  .pds-btn-primary:disabled { background: var(--pds-sub); border-color: var(--pds-border); color: var(--pds-ink-2); box-shadow: none; cursor: not-allowed; }
  .pds-btn-sec, .pds-pill { display: inline-flex; align-items: center; gap: 6px; background: var(--pds-sub); color: var(--pds-ink); border: 1px solid var(--pds-border); border-radius: 8px; padding: 7px 12px; font-size: 12px; font-weight: 600; cursor: pointer; }
  .pds-pill.active { background: var(--pds-elevated); border-color: var(--pds-border-strong); font-weight: 700; }
  .pds-bar-wrap { height: 8px; background: var(--pds-bg); border: 1px solid var(--pds-border); border-radius: 99px; overflow: hidden; margin: 8px 0 6px; }
  .pds-bar-fill { height: 100%; background: var(--pds-bar); border-radius: 99px; transition: width .25s ease; }
  .pds-bar-fill.critical { background: var(--pds-red); }
  .pds-grid-2 { display: grid; grid-template-columns: 1fr 1fr; gap: 12px; margin-top: 12px; }
  .pds-subbox { background: var(--pds-sub); border: 1px solid var(--pds-border); border-radius: 9px; padding: 10px 12px; }
  select { width: 100%; background: var(--pds-sub); color: var(--pds-ink); border: 1px solid var(--pds-border); border-radius: 7px; padding: 6px 8px; font-size: 12px; }
  input[type=number] { width: 68px; background: var(--pds-sub); color: var(--pds-ink); border: 1px solid var(--pds-border); border-radius: 7px; padding: 5px 8px; font-size: 12px; }
  .hidden { display: none; }
</style>
</head>
<body>
<div class="pds-ambient"><div class="pds-aura-r"></div><div class="pds-aura-n"></div></div>
<div class="pds-texture"></div>
<div class="pds-shell">
  <div class="pds-card pds-row">
    <div class="pds-brand">
      <div class="pds-mark"></div>
      <div>
        <div class="pds-title">Gravity Hub</div>
        <div class="pds-sub" id="hdrStatus">Checking active account...</div>
      </div>
    </div>
    <div class="pds-tabs">
      <button class="pds-pill active" onclick="bridgeCall('openInAntigravity')">Open in Antigravity &#8599;</button>
      <button class="pds-tab active" id="tab0" onclick="switchTab(0)">Accounts</button>
      <button class="pds-tab" id="tab1" onclick="switchTab(1)">Context</button>
      <button class="pds-tab" id="tab2" onclick="switchTab(2)">Settings</button>
    </div>
  </div>

  <div id="view0">
    <div class="pds-row" style="margin-bottom:10px;">
      <div class="pds-sub" id="accCount">Loading saved accounts...</div>
      <div style="display:flex;gap:8px;">
        <button class="pds-btn-sec" onclick="bridgeCall('saveCurrent')">Save Active</button>
        <button class="pds-btn-sec" onclick="bridgeCall('logoutNew')">+ Add Account</button>
        <button class="pds-btn-primary" onclick="bridgeCall('refreshAll')">Refresh Quotas</button>
      </div>
    </div>
    <div id="accountsList"></div>
  </div>

  <div id="view1" class="hidden">
    <div class="pds-card pds-row">
      <select id="convSel" onchange="bridgeCall('selectConv', {cascadeId: this.value})"></select>
      <button class="pds-pill" id="afBtn" onclick="bridgeCall('toggleAutoFollow')">Auto-follow</button>
      <button class="pds-btn-sec" onclick="bridgeCall('openInAntigravity')">Open in Antigravity &#8599;</button>
    </div>
    <div class="pds-card">
      <div class="pds-row">
        <div>
          <div class="pds-title" id="ctxModel">Context Window</div>
          <div class="pds-sub" id="ctxTokens">Waiting for Antigravity...</div>
        </div>
        <div style="font-size:24px;font-weight:800;" id="ctxPct">--%</div>
      </div>
      <div class="pds-bar-wrap"><div class="pds-bar-fill" id="ctxBar" style="width:0%"></div></div>
      <div class="pds-row" style="margin-top:8px;">
        <button class="pds-btn-primary" id="compactBtn" onclick="bridgeCall('compactNow')">Compact Now (/compact)</button>
        <div class="pds-sub" id="ctxMsg">Summarizes older turns to free context space.</div>
      </div>
    </div>
    <div class="pds-card">
      <div class="pds-row">
        <div><div class="pds-title" style="font-size:13.5px;">Auto-Compact</div><div class="pds-sub" id="acDesc">Off</div></div>
        <button class="pds-pill" id="acToggle" onclick="bridgeCall('toggleAutoCompact')">OFF</button>
      </div>
      <div class="pds-row" style="margin-top:10px;">
        <div style="display:flex;gap:6px;">
          <button class="pds-pill" id="acPctMode" onclick="bridgeCall('setAcMode',{mode:'pct'})">% Percent</button>
          <button class="pds-pill" id="acTokMode" onclick="bridgeCall('setAcMode',{mode:'tokens'})">k Tokens</button>
        </div>
        <div id="acPresets" style="display:flex;gap:5px;"></div>
        <div style="display:flex;gap:5px;">
          <input type="number" id="acInput" />
          <button class="pds-btn-sec" onclick="bridgeCall('setAcCustom',{val:Number(document.getElementById('acInput').value)})">Set</button>
        </div>
      </div>
    </div>
    <div class="pds-card">
      <div class="pds-row"><div class="pds-title" style="font-size:13.5px;">Per-Task Token Usage</div><div class="pds-sub" id="taskCnt">0 tasks</div></div>
      <div id="tasksList" style="margin-top:8px;"></div>
    </div>
  </div>

  <div id="view2" class="hidden">
    <div class="pds-card pds-row">
      <div><div class="pds-title" style="font-size:14px;">Surface Base Theme</div><div class="pds-sub">Syncs Warm Carbon Dark / Warm Stone Light with the Antigravity Sidecar.</div></div>
      <div style="display:flex;gap:8px;">
        <button class="pds-pill" id="thDark" onclick="bridgeCall('setTheme',{theme:'dark'})">Warm Carbon (Dark)</button>
        <button class="pds-pill" id="thLight" onclick="bridgeCall('setTheme',{theme:'light'})">Warm Stone (Light)</button>
      </div>
    </div>
    <div class="pds-card pds-row">
      <div><div class="pds-title" style="font-size:14px;">Antigravity In-App Overlay (--remote-debugging-port=0)</div><div class="pds-sub">Enables instant 1-click opening of Context &amp; Compact inside Antigravity.</div></div>
      <button class="pds-pill" id="ovBtn" onclick="bridgeCall('toggleOverlay')">Overlay</button>
    </div>
  </div>
</div>
<script>
function bridgeCall(action, payload) {
  window.webkit.messageHandlers.bridge.postMessage(Object.assign({action: action}, payload || {}));
}
function switchTab(i) {
  [0,1,2].forEach(idx => {
    document.getElementById('view'+idx).classList.toggle('hidden', idx !== i);
    document.getElementById('tab'+idx).classList.toggle('active', idx === i);
  });
}
function fmtK(n) {
  n = Number(n) || 0;
  if (Math.abs(n) >= 1000000) return (n/1000000).toFixed(2)+'M';
  if (Math.abs(n) >= 1000) return (n/1000).toFixed(1)+'k';
  return String(Math.round(n));
}
window.renderApp = function(data) {
  const s = data.settings || {};
  const theme = s.ThemeBase === 'light' ? 'light' : 'dark';
  document.documentElement.setAttribute('data-pds-theme', theme);
  document.getElementById('thDark').classList.toggle('active', theme === 'dark');
  document.getElementById('thLight').classList.toggle('active', theme === 'light');
  document.getElementById('ovBtn').classList.toggle('active', s.InAppOverlayMode !== false);
  document.getElementById('ovBtn').textContent = (s.InAppOverlayMode !== false) ? 'Overlay: ON' : 'Overlay: OFF';

  const accs = data.accounts || [];
  const activeAcc = accs.find(a => a.isActive);
  const ctx = data.context || {};
  document.getElementById('hdrStatus').textContent = 'Active: ' + (activeAcc ? activeAcc.email : 'Not Signed In') + '  •  ' + (ctx.connected ? ('LS Port ' + ctx.port) : 'LS Offline');
  document.getElementById('accCount').textContent = accs.length + ' saved account(s)';

  const accRoot = document.getElementById('accountsList');
  accRoot.innerHTML = accs.length ? '' : '<div class="pds-card pds-sub">No saved accounts yet. Sign in to Antigravity and click Save Active.</div>';
  for (const a of accs) {
    const q = a.quota || {};
    const gRem = q.geminiRemainingPct ?? 100;
    const c5 = q.claude5hRemainingPct ?? 100;
    const cw = q.claudeWeeklyRemainingPct ?? 100;
    const card = document.createElement('div');
    card.className = 'pds-card';
    if (a.isActive) card.style.borderColor = 'var(--pds-border-strong)';
    card.innerHTML = `
      <div class="pds-row">
        <div>
          <div style="display:flex;align-items:center;gap:8px;">
            <span class="pds-title">${a.email}</span>
            ${a.isActive ? '<span class="pds-pill active" style="padding:2px 8px;font-size:10.5px;">ACTIVE</span>' : ''}
            ${q.planName ? `<span class="pds-sub" style="background:var(--pds-sub);padding:2px 7px;border-radius:5px;">${q.planName}</span>` : ''}
          </div>
          <div class="pds-sub" style="margin-top:2px;">Saved: ${a.savedAt || 'Unknown'}</div>
        </div>
        <div style="display:flex;gap:6px;">
          ${!a.isActive ? `<button class="pds-pill active" onclick="bridgeCall('switchAcc',{key:'${a.key}'})">Switch</button>` : ''}
          <button class="pds-btn-sec" onclick="bridgeCall('deleteAcc',{key:'${a.key}'})">Delete</button>
        </div>
      </div>
      ${q.success ? `
      <div class="pds-grid-2" style="grid-template-columns:repeat(3,1fr);">
        ${[['Gemini Models', gRem, q.geminiResetSummary], ['Claude &amp; GPT · Weekly', cw, q.claudeWeeklyResetSummary], ['Claude &amp; GPT · 5h', c5, q.claude5hResetSummary]].map(([label, pct, reset]) => `
        <div class="pds-subbox">
          <div class="pds-row"><span style="font-weight:600;font-size:12px;">${label}</span><span style="font-weight:700;color:${pct<=15?'var(--pds-red)':'var(--pds-ink)'}">${pct.toFixed(1)}%</span></div>
          <div class="pds-bar-wrap"><div class="pds-bar-fill ${pct<=15?'critical':''}" style="width:${pct}%"></div></div>
          <div class="pds-sub">Reset: ${reset || 'N/A'}</div>
        </div>`).join('')}
      </div>` : `<div class="pds-sub" style="margin-top:8px;">${q.error || 'Fetching quotas...'}</div>`}
    `;
    accRoot.appendChild(card);
  }

  // Context View
  const sel = document.getElementById('convSel');
  sel.innerHTML = '';
  for (const c of (ctx.conversations || [])) {
    const o = document.createElement('option');
    o.value = c.cascadeId; o.textContent = (c.isRunning ? '● ' : '') + c.title + ' (' + c.stepCount + ' steps)';
    if (c.cascadeId === ctx.cascadeId) o.selected = true;
    sel.appendChild(o);
  }
  document.getElementById('afBtn').classList.toggle('active', s.AutoFollowConversation !== false);
  const pct = ctx.contextUsedPercent || 0;
  document.getElementById('ctxModel').textContent = ctx.connected ? ((ctx.conversationTitle || '') + ' • ' + (ctx.modelDisplayName || '')) : 'Antigravity Offline';
  document.getElementById('ctxTokens').textContent = ctx.connected ? (fmtK(ctx.totalContextTokens)+' / '+fmtK(ctx.contextLimitTokens)+' • Cache '+(ctx.cacheHitPercent||0).toFixed(0)+'%') : (ctx.error || 'Offline');
  const pctEl = document.getElementById('ctxPct');
  pctEl.textContent = ctx.connected ? pct.toFixed(1)+'%' : '--%';
  pctEl.style.color = pct >= 80 ? 'var(--pds-red)' : 'var(--pds-ink)';
  const bar = document.getElementById('ctxBar');
  bar.style.width = Math.min(100, pct)+'%';
  bar.classList.toggle('critical', pct >= 80);
  const cBtn = document.getElementById('compactBtn');
  cBtn.disabled = !ctx.connected || !ctx.cascadeId || ctx.isRunning;
  if (ctx.autoCompactNotice) document.getElementById('ctxMsg').textContent = ctx.autoCompactNotice;

  const isTok = s.AutoCompactMode === 'tokens';
  document.getElementById('acToggle').classList.toggle('active', !!s.AutoCompactEnabled);
  document.getElementById('acToggle').textContent = s.AutoCompactEnabled ? 'ON' : 'OFF';
  document.getElementById('acPctMode').classList.toggle('active', !isTok);
  document.getElementById('acTokMode').classList.toggle('active', isTok);
  document.getElementById('acDesc').textContent = s.AutoCompactEnabled ? (isTok ? 'Auto-compacts at '+fmtK(s.AutoCompactThresholdTokens) : 'Auto-compacts at '+s.AutoCompactThresholdPct+'%') : 'Disabled (manual compact only)';
  const pr = document.getElementById('acPresets'); pr.innerHTML = '';
  (isTok ? [100,150,200,300,500] : [30,45,60,75,85]).forEach(v => {
    const b = document.createElement('button');
    const act = isTok ? Math.round((s.AutoCompactThresholdTokens||250000)/1000)===v : (s.AutoCompactThresholdPct||60)===v;
    b.className = 'pds-pill' + (act ? ' active' : '');
    b.textContent = isTok ? v+'k' : v+'%';
    b.onclick = () => bridgeCall('setAcPreset', {val: v});
    pr.appendChild(b);
  });
  document.getElementById('acInput').value = isTok ? Math.round((s.AutoCompactThresholdTokens||250000)/1000) : (s.AutoCompactThresholdPct||60);

  const tasks = ctx.tasks || [];
  document.getElementById('taskCnt').textContent = tasks.length + ' task(s)';
  const tEl = document.getElementById('tasksList');
  tEl.innerHTML = '';
  for (const t of tasks) {
    const d = document.createElement('div');
    d.className = 'pds-subbox'; d.style.marginTop = '7px';
    const isNeg = t.contextDeltaTokens < 0;
    d.innerHTML = `<div class="pds-row"><span style="font-weight:600;">#${t.taskNumber} ${t.title}</span><span class="pds-pill ${isNeg?'active':''}" style="padding:2px 7px;font-size:10.5px;">${isNeg?fmtK(t.contextDeltaTokens)+' saved':'+'+fmtK(t.contextDeltaTokens)+' ctx'}</span></div><div class="pds-sub" style="margin-top:3px;">New: ${fmtK(t.newTokensUsed)} • Cache: ${fmtK(t.cacheReadTokens)} • ${t.callCount} call(s)</div>`;
    tEl.appendChild(d);
  }
};
</script>
</body>
</html>
"""

// MARK: - AppDelegate (Main Window + Menu Bar + WKScriptMessageHandler)
final class AppDelegate: NSObject, NSApplicationDelegate, WKScriptMessageHandler, NSMenuDelegate {
    var window: NSWindow!
    var webView: WKWebView!
    var statusItem: NSStatusItem!
    var pollTimer: Timer?
    var cachedAccounts: [[String: Any]] = []
    var latestContext: [String: Any] = [:]

    func applicationDidFinishLaunching(_ notification: Notification) {
        let cfg = WKWebViewConfiguration()
        cfg.userContentController.add(self, name: "bridge")

        window = NSWindow(
            contentRect: NSRect(x: 0, y: 0, width: 980, height: 720),
            styleMask: [.titled, .closable, .miniaturizable, .resizable],
            backing: .buffered,
            defer: false
        )
        window.title = "Gravity Hub"
        window.center()
        window.minSize = NSSize(width: 820, height: 580)
        window.isReleasedWhenClosed = false

        webView = WKWebView(frame: window.contentView!.bounds, configuration: cfg)
        webView.autoresizingMask = [.width, .height]
        window.contentView?.addSubview(webView)
        webView.loadHTMLString(EMBEDDED_UI_HTML, baseURL: nil)
        window.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps: true)

        setupStatusBar()
        refreshAllData(fetchQuotas: true)
        pollTimer = Timer.scheduledTimer(withTimeInterval: 3.5, repeats: true) { [weak self] _ in
            self?.refreshContextOnly()
        }
    }

    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool { false }

    func setupStatusBar() {
        statusItem = NSStatusBar.system.statusItem(withLength: NSStatusItem.variableLength)
        if let btn = statusItem.button {
            btn.image = NSImage(systemSymbolName: "bolt.circle.fill", accessibilityDescription: "Gravity Hub")
            btn.toolTip = "Gravity Hub"
        }
        let menu = NSMenu()
        menu.delegate = self
        statusItem.menu = menu
    }

    func menuNeedsUpdate(_ menu: NSMenu) {
        menu.removeAllItems()
        let showItem = NSMenuItem(title: "Open Gravity Hub", action: #selector(onShowWindow), keyEquivalent: "")
        showItem.target = self
        menu.addItem(showItem)
        let openCtx = NSMenuItem(title: "Open Context in Antigravity ↗", action: #selector(onOpenContextInAgy), keyEquivalent: "")
        openCtx.target = self
        menu.addItem(openCtx)
        menu.addItem(.separator())
        for acc in cachedAccounts {
            let email = (acc["email"] as? String) ?? ""
            let key = (acc["key"] as? String) ?? ""
            let active = (acc["isActive"] as? Bool) ?? false
            let mi = NSMenuItem(title: (active ? "● " : "  ") + email + quotaSuffix(acc["quota"] as? [String: Any]), action: active ? nil : #selector(onMenuSwitch(_:)), keyEquivalent: "")
            mi.target = self
            mi.representedObject = key
            menu.addItem(mi)
        }
        menu.addItem(.separator())
        let quit = NSMenuItem(title: "Quit", action: #selector(NSApplication.terminate(_:)), keyEquivalent: "q")
        menu.addItem(quit)
    }

    // "  ·  Gemini 58% ↻4h 6m  ·  Wk 88% ↻13h 11m  ·  5h 100%"; the countdown is recomputed from the reset time on every open.
    func quotaSuffix(_ q: [String: Any]?) -> String {
        guard let q = q, (q["success"] as? Bool) == true else { return "" }
        func part(_ label: String, _ pct: String, _ iso: String) -> String {
            let p = (q[pct] as? Double) ?? 100
            let at = (q[iso] as? String) ?? ""
            return "\(label) \(Int(p.rounded()))%" + (at.isEmpty ? "" : " ↻" + MacQuotaAndLsClient.shared.formatReset(at))
        }
        return "  ·  " + [part("Gemini", "geminiRemainingPct", "geminiResetISO"),
                          part("Wk", "claudeWeeklyRemainingPct", "claudeWeeklyResetISO"),
                          part("5h", "claude5hRemainingPct", "claude5hResetISO")].joined(separator: "  ·  ")
    }

    @objc func onShowWindow() {
        window.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps: true)
    }

    @objc func onOpenContextInAgy() {
        handleOpenInAntigravity()
    }

    @objc func onMenuSwitch(_ sender: NSMenuItem) {
        guard let key = sender.representedObject as? String else { return }
        let overlay = (MacAccountStore.shared.loadSettings()["InAppOverlayMode"] as? Bool) ?? true
        _ = MacAccountStore.shared.switchToAccount(key: key, overlayMode: overlay)
        refreshAllData(fetchQuotas: true)
    }

    func refreshContextOnly() {
        DispatchQueue.global(qos: .utility).async {
            self.latestContext = MacQuotaAndLsClient.shared.fetchContextTelemetry()
            self.pushUiState()
        }
    }

    func refreshAllData(fetchQuotas: Bool) {
        DispatchQueue.global(qos: .userInitiated).async {
            var accs = MacAccountStore.shared.loadSavedAccounts()
            if fetchQuotas {
                for i in 0..<accs.count {
                    accs[i]["quota"] = MacQuotaAndLsClient.shared.fetchAccountQuota(accs[i])
                }
            }
            self.cachedAccounts = accs
            self.latestContext = MacQuotaAndLsClient.shared.fetchContextTelemetry()
            self.pushUiState()
        }
    }

    func pushUiState() {
        let settings = MacAccountStore.shared.loadSettings()
        let payload: [String: Any] = [
            "accounts": cachedAccounts,
            "context": latestContext,
            "settings": settings
        ]
        guard let data = try? JSONSerialization.data(withJSONObject: payload, options: []),
              let json = String(data: data, encoding: .utf8) else { return }
        DispatchQueue.main.async {
            let theme = (settings["ThemeBase"] as? String) ?? "dark"
            self.window.appearance = NSAppearance(named: theme == "light" ? .aqua : .darkAqua)
            self.webView.evaluateJavaScript("window.renderApp(\(json));", completionHandler: nil)
        }
    }

    func handleOpenInAntigravity() {
        DispatchQueue.global(qos: .userInitiated).async {
            MacAccountStore.shared.ensureContextPluginInstalled()
            let cid = self.latestContext["cascadeId"] as? String
            if let ls = MacQuotaAndLsClient.shared.discoverLs() {
                MacQuotaAndLsClient.shared.enableContextPluginViaLs(ls)
            }
            MacAccountStore.shared.updateAppStorage(email: nil, preSeedCascadeId: cid)

            if !isAntigravityRunning() {
                MacAccountStore.shared.focusOrLaunchAntigravity(launchIfClosed: true, overlayMode: true)
                return
            }
            if MacAccountStore.shared.isSidecarHeartbeatFresh() || MacQuotaAndLsClient.shared.tryOpenContextPaneViaCdp() {
                MacAccountStore.shared.focusOrLaunchAntigravity(launchIfClosed: false, overlayMode: true)
                return
            }
            MacAccountStore.shared.focusOrLaunchAntigravity(launchIfClosed: false, overlayMode: true)
            DispatchQueue.main.async {
                let alert = NSAlert()
                alert.messageText = "Open Context & Compact in Antigravity"
                alert.informativeText = "The Context & Compact plugin is enabled! Relaunch Antigravity once with remote debugging enabled so it opens automatically?"
                alert.addButton(withTitle: "Relaunch & Open")
                alert.addButton(withTitle: "Cancel")
                if alert.runModal() == .alertFirstButtonReturn {
                    DispatchQueue.global(qos: .userInitiated).async {
                        stopAntigravityCleanly()
                        MacAccountStore.shared.updateAppStorage(email: nil, preSeedCascadeId: cid)
                        MacAccountStore.shared.focusOrLaunchAntigravity(launchIfClosed: true, overlayMode: true)
                    }
                }
            }
        }
    }

    func userContentController(_ userContentController: WKUserContentController, didReceive message: WKScriptMessage) {
        guard let body = message.body as? [String: Any], let action = body["action"] as? String else { return }
        var settings = MacAccountStore.shared.loadSettings()
        switch action {
        case "refreshAll":
            refreshAllData(fetchQuotas: true)
        case "saveCurrent":
            _ = MacAccountStore.shared.saveCurrentSession()
            refreshAllData(fetchQuotas: true)
        case "logoutNew":
            MacAccountStore.shared.logoutAndLaunchNew(overlayMode: (settings["InAppOverlayMode"] as? Bool) ?? true)
            refreshAllData(fetchQuotas: false)
        case "switchAcc":
            if let key = body["key"] as? String {
                _ = MacAccountStore.shared.switchToAccount(key: key, overlayMode: (settings["InAppOverlayMode"] as? Bool) ?? true)
                refreshAllData(fetchQuotas: true)
            }
        case "deleteAcc":
            if let key = body["key"] as? String {
                MacAccountStore.shared.deleteAccount(key: key)
                refreshAllData(fetchQuotas: false)
            }
        case "openInAntigravity":
            handleOpenInAntigravity()
        case "compactNow":
            if let cid = latestContext["cascadeId"] as? String {
                DispatchQueue.global(qos: .userInitiated).async {
                    _ = MacQuotaAndLsClient.shared.triggerCompact(cascadeId: cid)
                    Thread.sleep(forTimeInterval: 1.0)
                    self.refreshContextOnly()
                }
            }
        case "selectConv":
            if let cid = body["cascadeId"] as? String {
                settings["SelectedCascadeId"] = cid
                settings["AutoFollowConversation"] = false
                MacAccountStore.shared.saveSettings(settings)
                refreshContextOnly()
            }
        case "toggleAutoFollow":
            settings["AutoFollowConversation"] = !((settings["AutoFollowConversation"] as? Bool) ?? true)
            MacAccountStore.shared.saveSettings(settings)
            refreshContextOnly()
        case "toggleAutoCompact":
            settings["AutoCompactEnabled"] = !((settings["AutoCompactEnabled"] as? Bool) ?? false)
            MacAccountStore.shared.saveSettings(settings)
            pushUiState()
        case "setAcMode":
            if let m = body["mode"] as? String {
                settings["AutoCompactMode"] = m
                MacAccountStore.shared.saveSettings(settings)
                pushUiState()
            }
        case "setAcPreset", "setAcCustom":
            if let val = body["val"] as? Int {
                settings["AutoCompactEnabled"] = true
                if (settings["AutoCompactMode"] as? String) == "tokens" {
                    settings["AutoCompactThresholdTokens"] = max(25000, min(950000, val * 1000))
                } else {
                    settings["AutoCompactThresholdPct"] = max(15, min(95, val))
                }
                MacAccountStore.shared.saveSettings(settings)
                pushUiState()
            }
        case "setTheme":
            if let t = body["theme"] as? String {
                settings["ThemeBase"] = (t == "light") ? "light" : "dark"
                MacAccountStore.shared.saveSettings(settings)
                pushUiState()
            }
        case "toggleOverlay":
            settings["InAppOverlayMode"] = !((settings["InAppOverlayMode"] as? Bool) ?? true)
            MacAccountStore.shared.saveSettings(settings)
            pushUiState()
        default:
            break
        }
    }
}

// MARK: - Entry Point
if CommandLine.arguments.contains("--self-test") {
    let store = MacAccountStore.shared
    _ = store.loadSettings()
    let sample = "{\"token\":{\"access_token\":\"abc\",\"refresh_token\":\"def\"},\"email\":\"test@example.com\"}"
    let gk = store.encodeGoKeyring(sample)
    let norm = store.normalizeToRawJson(gk)
    assert(norm != nil && norm!.contains("test@example.com"))
    print("MACOS_SELF_TEST=OK")
    print("ARCH=\(ProcessInfo.processInfo.machineHardwareName)")
    print("ACCOUNTS_DIR=\(AppPaths.accountsDir)")
    exit(0)
}

extension ProcessInfo {
    var machineHardwareName: String {
        var sysinfo = utsname()
        uname(&sysinfo)
        return withUnsafePointer(to: &sysinfo.machine) {
            $0.withMemoryRebound(to: CChar.self, capacity: 1) { String(cString: $0) }
        }
    }
}

let app = NSApplication.shared
app.setActivationPolicy(.regular)
let delegate = AppDelegate()
app.delegate = delegate
app.run()
