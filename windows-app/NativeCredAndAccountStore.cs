using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace AntigravitySwitcher
{
    public class AccountEntry
    {
        public string Key { get; set; }
        public string Label { get; set; }
        public string Email { get; set; }
        public string TokenFile { get; set; }
        public string SavedAt { get; set; }
        public string RawJson { get; set; }
        public string AccessToken { get; set; }
        public string RefreshToken { get; set; }
        public string Expiry { get; set; }
        public bool IsActive { get; set; }
    }

    public class AutoCompactRecord
    {
        public int StepCount { get; set; }
        public string TimestampUtc { get; set; }
    }

    public class AppSettings
    {
        public bool ContextMonitorEnabled { get; set; }
        public bool FloatingHudVisible { get; set; }
        public double HudLeft { get; set; }
        public double HudTop { get; set; }
        public string SelectedCascadeId { get; set; }
        public bool AutoFollowConversation { get; set; }
        public bool InAppOverlayMode { get; set; }
        public bool AutoCompactEnabled { get; set; }
        public string AutoCompactMode { get; set; }
        public int AutoCompactThresholdPct { get; set; }
        public int AutoCompactThresholdTokens { get; set; }
        public string ThemeBase { get; set; }
        public Dictionary<string, AutoCompactRecord> LastAutoCompactByCascade { get; set; }

        public AppSettings()
        {
            ContextMonitorEnabled = true;
            FloatingHudVisible = false;
            HudLeft = -1;
            HudTop = -1;
            SelectedCascadeId = "";
            AutoFollowConversation = true;
            InAppOverlayMode = true;
            AutoCompactEnabled = false;
            AutoCompactMode = "pct";
            AutoCompactThresholdPct = 60;
            AutoCompactThresholdTokens = 250000;
            ThemeBase = "dark";
            LastAutoCompactByCascade = new Dictionary<string, AutoCompactRecord>();
        }
    }

    public static class NativeCred
    {
        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CredRead(string target, int type, int reservedFlag, out IntPtr credentialPtr);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CredWrite([In] ref CREDENTIAL userCredential, int flags);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CredDelete(string target, int type, int flags);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern void CredFree([In] IntPtr cred);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct CREDENTIAL
        {
            public int Flags;
            public int Type;
            public string TargetName;
            public string Comment;
            public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
            public int CredentialBlobSize;
            public IntPtr CredentialBlob;
            public int Persist;
            public int AttributeCount;
            public IntPtr Attributes;
            public string TargetAlias;
            public string UserName;
        }

        public static byte[] ReadRawBytes(string target)
        {
            IntPtr credPtr;
            if (!CredRead(target, 1, 0, out credPtr)) return null;
            try
            {
                CREDENTIAL cred = (CREDENTIAL)Marshal.PtrToStructure(credPtr, typeof(CREDENTIAL));
                if (cred.CredentialBlobSize <= 0 || cred.CredentialBlob == IntPtr.Zero) return new byte[0];
                byte[] bytes = new byte[cred.CredentialBlobSize];
                Marshal.Copy(cred.CredentialBlob, bytes, 0, cred.CredentialBlobSize);
                return bytes;
            }
            finally
            {
                CredFree(credPtr);
            }
        }

        public static string ReadUtf8(string target)
        {
            long ticks;
            return ReadUtf8WithTimestamp(target, out ticks);
        }

        public static string ReadUtf8WithTimestamp(string target, out long lastWrittenTicks)
        {
            lastWrittenTicks = 0;
            IntPtr credPtr;
            if (!CredRead(target, 1, 0, out credPtr)) return null;
            try
            {
                CREDENTIAL cred = (CREDENTIAL)Marshal.PtrToStructure(credPtr, typeof(CREDENTIAL));
                lastWrittenTicks = (((long)cred.LastWritten.dwHighDateTime) << 32) | (uint)cred.LastWritten.dwLowDateTime;
                if (cred.CredentialBlobSize <= 0 || cred.CredentialBlob == IntPtr.Zero) return null;
                byte[] bytes = new byte[cred.CredentialBlobSize];
                Marshal.Copy(cred.CredentialBlob, bytes, 0, cred.CredentialBlobSize);
                return Encoding.UTF8.GetString(bytes);
            }
            finally
            {
                CredFree(credPtr);
            }
        }

        public static bool WriteRawUtf8(string target, string username, string jsonSecret)
        {
            byte[] bytes = new UTF8Encoding(false).GetBytes(jsonSecret);
            IntPtr secretPtr = Marshal.AllocHGlobal(bytes.Length);
            try
            {
                Marshal.Copy(bytes, 0, secretPtr, bytes.Length);
                CREDENTIAL cred = new CREDENTIAL();
                cred.Type = 1;
                cred.TargetName = target;
                cred.UserName = username;
                cred.CredentialBlob = secretPtr;
                cred.CredentialBlobSize = bytes.Length;
                cred.Persist = 2;
                return CredWrite(ref cred, 0);
            }
            finally
            {
                Marshal.FreeHGlobal(secretPtr);
            }
        }

        public static bool Delete(string target)
        {
            return CredDelete(target, 1, 0);
        }
    }

    public static class AccountStore
    {
        public static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
        public static readonly string AccountsDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".gemini", "accounts");
        public static readonly string ManifestPath = Path.Combine(AccountsDir, "manifest.json");
        public static readonly string SettingsPath = Path.Combine(AccountsDir, "settings.json");

        public static JavaScriptSerializer CreateSerializer()
        {
            return new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        }

        public static void EnsureAccountsDir()
        {
            if (!Directory.Exists(AccountsDir))
                Directory.CreateDirectory(AccountsDir);
        }

        public static AppSettings LoadSettings()
        {
            EnsureAccountsDir();
            if (!File.Exists(SettingsPath)) return new AppSettings();
            try
            {
                string raw = File.ReadAllText(SettingsPath, Utf8NoBom);
                var s = CreateSerializer().Deserialize<AppSettings>(raw);
                if (s == null) return new AppSettings();
                if (!string.Equals(s.ThemeBase, "light", StringComparison.OrdinalIgnoreCase))
                    s.ThemeBase = "dark";
                else
                    s.ThemeBase = "light";
                return s;
            }
            catch
            {
                return new AppSettings();
            }
        }

        public static void SaveSettings(AppSettings settings)
        {
            EnsureAccountsDir();
            try
            {
                string json = CreateSerializer().Serialize(settings);
                WriteAllTextAtomic(SettingsPath, json);
            }
            catch { }
        }

        public static void WriteAllTextAtomic(string path, string content)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);
            string tmp = path + ".tmp." + Process.GetCurrentProcess().Id;
            File.WriteAllText(tmp, content, Utf8NoBom);
            if (File.Exists(path))
                File.Replace(tmp, path, null);
            else
                File.Move(tmp, path);
        }

        public static string NormalizeTokenPayload(string rawInput)
        {
            if (string.IsNullOrWhiteSpace(rawInput)) return null;
            string s = rawInput.TrimStart('\uFEFF').Trim();

            if (s.StartsWith("go-keyring-base64:", StringComparison.Ordinal))
            {
                try
                {
                    string b64 = s.Substring("go-keyring-base64:".Length).Trim();
                    byte[] decoded = Convert.FromBase64String(b64);
                    string inner = Encoding.UTF8.GetString(decoded).TrimStart('\uFEFF').Trim();
                    if (IsValidAccountJson(inner)) return inner;
                }
                catch { }
            }

            if (IsValidAccountJson(s)) return s;

            // Recover UTF-16LE mojibake written by legacy switcher_windows.ps1
            try
            {
                string cleaned = s.TrimEnd('\r', '\n', '\uFFFD');
                byte[] origBytes = Encoding.Unicode.GetBytes(cleaned);
                string recovered = Encoding.UTF8.GetString(origBytes).TrimStart('\uFEFF').Trim();
                if (recovered.StartsWith("{", StringComparison.Ordinal) && !recovered.EndsWith("}", StringComparison.Ordinal))
                {
                    recovered = recovered + "}";
                }
                if (IsValidAccountJson(recovered)) return recovered;
            }
            catch { }

            return null;
        }

        public static bool IsValidAccountJson(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return false;
            try
            {
                var dict = CreateSerializer().DeserializeObject(json) as Dictionary<string, object>;
                if (dict == null) return false;
                if (!dict.ContainsKey("token")) return false;
                var tok = dict["token"] as Dictionary<string, object>;
                if (tok == null) return false;
                return tok.ContainsKey("refresh_token") || tok.ContainsKey("access_token");
            }
            catch
            {
                return false;
            }
        }

        public static bool TryExtractTokenFields(string validJson, out string email, out string accessToken, out string refreshToken, out string expiry)
        {
            email = null;
            accessToken = null;
            refreshToken = null;
            expiry = null;
            try
            {
                var dict = CreateSerializer().DeserializeObject(validJson) as Dictionary<string, object>;
                if (dict == null) return false;
                if (dict.ContainsKey("id_token_email") && dict["id_token_email"] != null)
                    email = dict["id_token_email"].ToString();
                var tok = dict.ContainsKey("token") ? dict["token"] as Dictionary<string, object> : null;
                if (tok != null)
                {
                    if (tok.ContainsKey("access_token") && tok["access_token"] != null) accessToken = tok["access_token"].ToString();
                    if (tok.ContainsKey("refresh_token") && tok["refresh_token"] != null) refreshToken = tok["refresh_token"].ToString();
                    if (tok.ContainsKey("expiry") && tok["expiry"] != null) expiry = tok["expiry"].ToString();
                }
                return !string.IsNullOrEmpty(refreshToken) || !string.IsNullOrEmpty(accessToken);
            }
            catch
            {
                return false;
            }
        }

        public static string UpdateTokenJsonAccess(string validJson, string newAccessToken, string newExpiryIso)
        {
            var ser = CreateSerializer();
            var dict = ser.DeserializeObject(validJson) as Dictionary<string, object>;
            if (dict == null) return validJson;
            var tok = dict.ContainsKey("token") ? dict["token"] as Dictionary<string, object> : null;
            if (tok == null) return validJson;
            tok["access_token"] = newAccessToken;
            if (!string.IsNullOrEmpty(newExpiryIso))
                tok["expiry"] = newExpiryIso;
            return ser.Serialize(dict);
        }

        public static string EnsureUnifiedFlag(string validJson)
        {
            try
            {
                var ser = CreateSerializer();
                var dict = ser.DeserializeObject(validJson) as Dictionary<string, object>;
                if (dict == null) return validJson;
                if (!dict.ContainsKey("unified") || dict["unified"] == null)
                {
                    dict["unified"] = true;
                    return ser.Serialize(dict);
                }
            }
            catch { }
            return validJson;
        }

        public static string GetCurrentActiveRawJson()
        {
            string[] targets = new[] { "gemini:antigravity-unified", "gemini:antigravity", "gemini" };
            string bestJson = null;
            long bestTicks = -1;
            foreach (string t in targets)
            {
                long ticks;
                string raw = NativeCred.ReadUtf8WithTimestamp(t, out ticks);
                if (string.IsNullOrEmpty(raw)) continue;
                string norm = NormalizeTokenPayload(raw);
                if (!string.IsNullOrEmpty(norm) && ticks >= bestTicks)
                {
                    bestTicks = ticks;
                    bestJson = norm;
                }
            }
            return bestJson;
        }

        public static AccountEntry GetCurrentActiveAccountPreview()
        {
            string json = GetCurrentActiveRawJson();
            if (string.IsNullOrEmpty(json)) return null;
            string email, acc, refTok, exp;
            if (!TryExtractTokenFields(json, out email, out acc, out refTok, out exp)) return null;
            return new AccountEntry
            {
                Key = email ?? "active-session",
                Label = email ?? "Active Session",
                Email = email ?? "",
                RawJson = json,
                AccessToken = acc,
                RefreshToken = refTok,
                Expiry = exp,
                IsActive = true
            };
        }

        public static int RepairAndReconcileAll(out List<string> reportLines)
        {
            EnsureAccountsDir();
            reportLines = new List<string>();
            int repairedCount = 0;

            var ser = CreateSerializer();
            Dictionary<string, object> manifest = null;
            if (File.Exists(ManifestPath))
            {
                try
                {
                    string mRaw = File.ReadAllText(ManifestPath, Utf8NoBom).TrimStart('\uFEFF');
                    manifest = ser.DeserializeObject(mRaw) as Dictionary<string, object>;
                }
                catch { }
            }
            if (manifest == null) manifest = new Dictionary<string, object>();

            string[] tokenFiles = Directory.GetFiles(AccountsDir, "*.token");
            foreach (string tf in tokenFiles)
            {
                try
                {
                    byte[] rawBytes = File.ReadAllBytes(tf);
                    bool hasBom = rawBytes.Length >= 3 && rawBytes[0] == 0xEF && rawBytes[1] == 0xBB && rawBytes[2] == 0xBF;
                    string rawText = Encoding.UTF8.GetString(rawBytes);
                    string normalized = NormalizeTokenPayload(rawText);
                    if (string.IsNullOrEmpty(normalized))
                    {
                        reportLines.Add("FAILED_PARSE: " + Path.GetFileName(tf));
                        continue;
                    }

                    bool needsRewrite = hasBom || !string.Equals(rawText.Trim(), normalized.Trim(), StringComparison.Ordinal);
                    if (needsRewrite)
                    {
                        WriteAllTextAtomic(tf, normalized);
                        repairedCount++;
                        reportLines.Add("REPAIRED: " + Path.GetFileName(tf));
                    }
                    else
                    {
                        reportLines.Add("OK: " + Path.GetFileName(tf));
                    }

                    string email, acc, refTok, exp;
                    TryExtractTokenFields(normalized, out email, out acc, out refTok, out exp);
                    if (!string.IsNullOrEmpty(email))
                    {
                        Dictionary<string, object> entry = null;
                        if (manifest.ContainsKey(email))
                            entry = manifest[email] as Dictionary<string, object>;
                        if (entry == null)
                            entry = new Dictionary<string, object>();
                        if (!entry.ContainsKey("label") || entry["label"] == null || string.IsNullOrWhiteSpace(entry["label"].ToString()))
                            entry["label"] = email;
                        entry["email"] = email;
                        entry["token_file"] = tf;
                        if (!entry.ContainsKey("saved_at") || entry["saved_at"] == null)
                            entry["saved_at"] = File.GetLastWriteTime(tf).ToString("yyyy-MM-dd HH:mm:ss");
                        manifest[email] = entry;
                    }
                }
                catch (Exception ex)
                {
                    reportLines.Add("ERROR(" + Path.GetFileName(tf) + "): " + ex.Message);
                }
            }

            try
            {
                WriteAllTextAtomic(ManifestPath, ser.Serialize(manifest));
            }
            catch { }

            return repairedCount;
        }

        public static List<AccountEntry> LoadSavedAccounts()
        {
            List<string> _;
            RepairAndReconcileAll(out _);

            var list = new List<AccountEntry>();
            var ser = CreateSerializer();
            Dictionary<string, object> manifest = null;
            if (File.Exists(ManifestPath))
            {
                try
                {
                    string mRaw = File.ReadAllText(ManifestPath, Utf8NoBom).TrimStart('\uFEFF');
                    manifest = ser.DeserializeObject(mRaw) as Dictionary<string, object>;
                }
                catch { }
            }
            if (manifest == null) return list;

            string activeEmail = null;
            string activeRefresh = null;
            var activePreview = GetCurrentActiveAccountPreview();
            if (activePreview != null)
            {
                activeEmail = activePreview.Email;
                activeRefresh = activePreview.RefreshToken;
            }

            foreach (var kv in manifest)
            {
                var info = kv.Value as Dictionary<string, object>;
                if (info == null) continue;
                string tf = info.ContainsKey("token_file") && info["token_file"] != null ? info["token_file"].ToString() : "";
                if (string.IsNullOrEmpty(tf) || !File.Exists(tf)) continue;
                string rawJson = NormalizeTokenPayload(File.ReadAllText(tf, Utf8NoBom));
                if (string.IsNullOrEmpty(rawJson)) continue;

                string email, acc, refTok, exp;
                TryExtractTokenFields(rawJson, out email, out acc, out refTok, out exp);
                string resolvedEmail = !string.IsNullOrEmpty(email) ? email :
                    (info.ContainsKey("email") && info["email"] != null ? info["email"].ToString() : kv.Key);
                string label = info.ContainsKey("label") && info["label"] != null ? info["label"].ToString() : resolvedEmail;
                string savedAt = info.ContainsKey("saved_at") && info["saved_at"] != null ? info["saved_at"].ToString() : "";

                bool isActive = false;
                if (!string.IsNullOrEmpty(activeEmail) && string.Equals(activeEmail, resolvedEmail, StringComparison.OrdinalIgnoreCase))
                    isActive = true;
                else if (!string.IsNullOrEmpty(activeRefresh) && string.Equals(activeRefresh, refTok, StringComparison.Ordinal))
                    isActive = true;

                list.Add(new AccountEntry
                {
                    Key = kv.Key,
                    Label = label,
                    Email = resolvedEmail,
                    TokenFile = tf,
                    SavedAt = savedAt,
                    RawJson = rawJson,
                    AccessToken = acc,
                    RefreshToken = refTok,
                    Expiry = exp,
                    IsActive = isActive
                });
            }

            list.Sort((a, b) =>
            {
                if (a.IsActive != b.IsActive) return a.IsActive ? -1 : 1;
                return string.Compare(a.Email, b.Email, StringComparison.OrdinalIgnoreCase);
            });
            return list;
        }

        public static string SaveCurrentSessionToDisk(string customLabel = null)
        {
            string rawJson = GetCurrentActiveRawJson();
            if (string.IsNullOrEmpty(rawJson))
                throw new InvalidOperationException("No active Antigravity session found in Windows Credential Manager.");

            string email, acc, refTok, exp;
            if (!TryExtractTokenFields(rawJson, out email, out acc, out refTok, out exp))
                throw new InvalidOperationException("Active session data could not be parsed.");

            if (string.IsNullOrWhiteSpace(email))
                email = "account_" + DateTime.Now.ToString("yyyyMMdd_HHmmss");

            string safeName = email;
            foreach (char c in Path.GetInvalidFileNameChars())
                safeName = safeName.Replace(c, '_');
            string tf = Path.Combine(AccountsDir, safeName + ".token");
            WriteAllTextAtomic(tf, rawJson);

            var ser = CreateSerializer();
            Dictionary<string, object> manifest = null;
            if (File.Exists(ManifestPath))
            {
                try { manifest = ser.DeserializeObject(File.ReadAllText(ManifestPath, Utf8NoBom)) as Dictionary<string, object>; }
                catch { }
            }
            if (manifest == null) manifest = new Dictionary<string, object>();

            var entry = new Dictionary<string, object>
            {
                { "label", string.IsNullOrWhiteSpace(customLabel) ? email : customLabel.Trim() },
                { "email", email },
                { "token_file", tf },
                { "saved_at", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") }
            };
            manifest[email] = entry;
            WriteAllTextAtomic(ManifestPath, ser.Serialize(manifest));
            return email;
        }

        public static void RenameAccountLabel(string key, string newLabel)
        {
            if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(newLabel)) return;
            var ser = CreateSerializer();
            if (!File.Exists(ManifestPath)) return;
            var manifest = ser.DeserializeObject(File.ReadAllText(ManifestPath, Utf8NoBom)) as Dictionary<string, object>;
            if (manifest == null || !manifest.ContainsKey(key)) return;
            var entry = manifest[key] as Dictionary<string, object>;
            if (entry == null) return;
            entry["label"] = newLabel.Trim();
            WriteAllTextAtomic(ManifestPath, ser.Serialize(manifest));
        }

        public static void DeleteSavedAccount(string key)
        {
            if (string.IsNullOrWhiteSpace(key) || !File.Exists(ManifestPath)) return;
            var ser = CreateSerializer();
            var manifest = ser.DeserializeObject(File.ReadAllText(ManifestPath, Utf8NoBom)) as Dictionary<string, object>;
            if (manifest == null || !manifest.ContainsKey(key)) return;
            var entry = manifest[key] as Dictionary<string, object>;
            if (entry != null && entry.ContainsKey("token_file") && entry["token_file"] != null)
            {
                string tf = entry["token_file"].ToString();
                if (File.Exists(tf))
                    File.Delete(tf);
            }
            manifest.Remove(key);
            WriteAllTextAtomic(ManifestPath, ser.Serialize(manifest));
        }

        public static string FindAntigravityExe()
        {
            string[] candidates = new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "antigravity", "Antigravity.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Antigravity", "Antigravity.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Antigravity", "Antigravity.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Antigravity", "Antigravity.exe")
            };
            foreach (string c in candidates)
            {
                if (File.Exists(c)) return c;
            }
            return null;
        }

        public static void StopAntigravityAndLanguageServerCleanly()
        {
            foreach (var p in Process.GetProcessesByName("Antigravity"))
            {
                try { p.Kill(); } catch { }
            }

            // Wait up to 3s for language_server.exe to wind down cleanly; force-kill if still alive
            DateTime deadline = DateTime.UtcNow.AddSeconds(3);
            while (DateTime.UtcNow < deadline)
            {
                var lsProcs = Process.GetProcessesByName("language_server");
                if (lsProcs.Length == 0) break;
                Thread.Sleep(250);
            }

            foreach (var ls in Process.GetProcessesByName("language_server"))
            {
                try { ls.Kill(); ls.WaitForExit(1500); } catch { }
            }
            Thread.Sleep(350);
        }

        public static void UpdateAppStorageUsername(string email)
        {
            if (string.IsNullOrWhiteSpace(email)) return;
            try
            {
                string appStoragePath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "Antigravity", "app_storage.json");
                if (!File.Exists(appStoragePath)) return;
                string raw = File.ReadAllText(appStoragePath, Utf8NoBom).TrimStart('\uFEFF');
                var ser = CreateSerializer();
                var dict = ser.DeserializeObject(raw) as Dictionary<string, object>;
                if (dict == null) return;
                dict["agy.onboarding.lastLoginUsername"] = email;
                WriteAllTextAtomic(appStoragePath, ser.Serialize(dict));
            }
            catch { }
        }

        public static void SwitchToAccount(AccountEntry account, bool inAppOverlayMode = true)
        {
            if (account == null || string.IsNullOrEmpty(account.RawJson))
                throw new ArgumentException("Invalid account data.");

            string normalized = NormalizeTokenPayload(account.RawJson);
            if (string.IsNullOrEmpty(normalized))
                throw new InvalidOperationException("Token JSON is invalid and cannot be switched.");

            StopAntigravityAndLanguageServerCleanly();

            bool okLegacy = NativeCred.WriteRawUtf8("gemini:antigravity", "antigravity", normalized);
            bool okUnified = NativeCred.WriteRawUtf8("gemini:antigravity-unified", "antigravity-unified", EnsureUnifiedFlag(normalized));
            if (!okLegacy && !okUnified)
                throw new InvalidOperationException("Failed to write credential to Windows Credential Manager.");

            UpdateAppStorageUsername(account.Email);
            PreSeedContextPanelInAppStorage(null);

            string exe = FindAntigravityExe();
            if (!string.IsNullOrEmpty(exe))
            {
                var psi = new ProcessStartInfo
                {
                    FileName = exe,
                    UseShellExecute = true
                };
                if (inAppOverlayMode)
                    psi.Arguments = "--remote-debugging-port=0";
                Process.Start(psi);
            }
        }

        public static void LogoutAndLaunchForNewSignIn(bool inAppOverlayMode = true)
        {
            StopAntigravityAndLanguageServerCleanly();
            NativeCred.Delete("gemini:antigravity-unified");
            NativeCred.Delete("gemini:antigravity");
            NativeCred.Delete("gemini");
            string exe = FindAntigravityExe();
            if (!string.IsNullOrEmpty(exe))
            {
                var psi = new ProcessStartInfo
                {
                    FileName = exe,
                    UseShellExecute = true
                };
                if (inAppOverlayMode)
                    psi.Arguments = "--remote-debugging-port=0";
                Process.Start(psi);
            }
        }

        public static bool IsSidecarHeartbeatFresh(int maxAgeMs = 8500)
        {
            try
            {
                string hbPath = Path.Combine(AccountsDir, "sidecar-heartbeat.json");
                if (!File.Exists(hbPath)) return false;
                string raw = File.ReadAllText(hbPath, Utf8NoBom).TrimStart('\uFEFF');
                var dict = CreateSerializer().DeserializeObject(raw) as Dictionary<string, object>;
                if (dict == null || !dict.ContainsKey("lastPollMs") || dict["lastPollMs"] == null) return false;
                double lastMs = Convert.ToDouble(dict["lastPollMs"]);
                double nowMs = (DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
                return (nowMs - lastMs) >= -2000 && (nowMs - lastMs) <= maxAgeMs;
            }
            catch
            {
                return false;
            }
        }

        public static void EnsureContextPluginInstalled()
        {
            try
            {
                string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                string targetDir = Path.Combine(userProfile, ".gemini", "config", "plugins", "antigravity-context-monitor");
                string targetMain = Path.Combine(targetDir, "sidecars", "context_monitor", "main.mjs");
                if (File.Exists(targetMain)) return;

                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                string[] candidates = new[]
                {
                    Path.Combine(baseDir, "antigravity-context-plugin"),
                    Path.GetFullPath(Path.Combine(baseDir, "..\\src\\antigravity-context-plugin")),
                    Path.GetFullPath(Path.Combine(baseDir, "..\\antigravity-context-plugin"))
                };
                foreach (string srcDir in candidates)
                {
                    if (Directory.Exists(srcDir) && File.Exists(Path.Combine(srcDir, "plugin.json")))
                    {
                        CopyDirectoryRecursive(srcDir, targetDir);
                        return;
                    }
                }
            }
            catch { }
        }

        private static void CopyDirectoryRecursive(string srcDir, string dstDir)
        {
            if (!Directory.Exists(dstDir)) Directory.CreateDirectory(dstDir);
            foreach (string file in Directory.GetFiles(srcDir))
            {
                File.Copy(file, Path.Combine(dstDir, Path.GetFileName(file)), true);
            }
            foreach (string sub in Directory.GetDirectories(srcDir))
            {
                CopyDirectoryRecursive(sub, Path.Combine(dstDir, Path.GetFileName(sub)));
            }
        }

        public static void PreSeedContextPanelInAppStorage(string cascadeId)
        {
            try
            {
                string appStoragePath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "Antigravity", "app_storage.json");
                if (!File.Exists(appStoragePath)) return;

                string raw = File.ReadAllText(appStoragePath, Utf8NoBom).TrimStart('\uFEFF');
                var ser = CreateSerializer();
                var outer = ser.DeserializeObject(raw) as Dictionary<string, object>;
                if (outer == null) return;

                Dictionary<string, object> auxObj = null;
                if (outer.ContainsKey("aux-pane-v2-session") && outer["aux-pane-v2-session"] is string)
                {
                    string auxStr = (string)outer["aux-pane-v2-session"];
                    if (!string.IsNullOrWhiteSpace(auxStr))
                        auxObj = ser.DeserializeObject(auxStr) as Dictionary<string, object>;
                }
                if (auxObj == null)
                    auxObj = new Dictionary<string, object>();

                auxObj["version"] = 1;
                var convPanes = auxObj.ContainsKey("conversationPanes")
                    ? auxObj["conversationPanes"] as Dictionary<string, object>
                    : null;
                if (convPanes == null)
                {
                    convPanes = new Dictionary<string, object>();
                    auxObj["conversationPanes"] = convPanes;
                }

                if (!string.IsNullOrWhiteSpace(cascadeId))
                {
                    var pane = convPanes.ContainsKey(cascadeId) ? convPanes[cascadeId] as Dictionary<string, object> : null;
                    if (pane == null)
                    {
                        pane = new Dictionary<string, object>();
                        convPanes[cascadeId] = pane;
                    }
                    EnsureSidecarTabInPane(pane);
                }

                var homePane = auxObj.ContainsKey("homePane") ? auxObj["homePane"] as Dictionary<string, object> : null;
                if (homePane == null)
                {
                    homePane = new Dictionary<string, object>();
                    auxObj["homePane"] = homePane;
                }
                EnsureSidecarTabInPane(homePane);

                outer["aux-pane-v2-session"] = ser.Serialize(auxObj);
                WriteAllTextAtomic(appStoragePath, ser.Serialize(outer));
            }
            catch { }
        }

        private static void EnsureSidecarTabInPane(Dictionary<string, object> pane)
        {
            const string tabId = "sidecar__antigravity-context-monitor/context_monitor__/";
            object[] existing = pane.ContainsKey("tabs") ? pane["tabs"] as object[] : null;
            var list = new List<object>();
            bool found = false;
            if (existing != null)
            {
                foreach (object item in existing)
                {
                    var d = item as Dictionary<string, object>;
                    if (d != null && d.ContainsKey("id") && string.Equals(Convert.ToString(d["id"]), tabId, StringComparison.Ordinal))
                        found = true;
                    list.Add(item);
                }
            }
            if (!found)
            {
                var sidecarView = new Dictionary<string, object>
                {
                    { "sidecarId", "antigravity-context-monitor/context_monitor" },
                    { "path", "/" },
                    { "title", "Context & Compact" },
                    { "queryParams", new Dictionary<string, object>() }
                };
                var content = new Dictionary<string, object>
                {
                    { "type", "sidecarView" },
                    { "sidecarView", sidecarView }
                };
                var tab = new Dictionary<string, object>
                {
                    { "id", tabId },
                    { "content", content }
                };
                list.Add(tab);
            }
            pane["tabs"] = list.ToArray();
            pane["activeTabId"] = tabId;
        }

        public static void FocusOrLaunchAntigravity(bool launchIfClosed, bool inAppOverlayMode)
        {
            bool running = Process.GetProcessesByName("Antigravity").Length > 0;
            if (running)
            {
                try
                {
                    Process.Start(new ProcessStartInfo { FileName = "antigravity://open", UseShellExecute = true });
                }
                catch { }
                return;
            }
            if (!launchIfClosed) return;
            string exe = FindAntigravityExe();
            if (!string.IsNullOrEmpty(exe))
            {
                var psi = new ProcessStartInfo { FileName = exe, UseShellExecute = true };
                if (inAppOverlayMode) psi.Arguments = "--remote-debugging-port=0";
                Process.Start(psi);
            }
        }
    }
}
