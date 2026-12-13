using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AntigravitySwitcher
{
    public class ModelQuotaItem
    {
        public string ModelId { get; set; }
        public string DisplayName { get; set; }
        public string PoolGroup { get; set; } // "Gemini" or "Claude" or "Other"
        public double RemainingFraction { get; set; }
        public double RemainingPercent { get { return Math.Round(RemainingFraction * 100.0, 1); } }
        public double UsedPercent { get { return Math.Round((1.0 - RemainingFraction) * 100.0, 1); } }
        public string ResetTimeRaw { get; set; }
        public string ResetSummary { get; set; }
    }

    public class AccountQuotaSnapshot
    {
        public string Email { get; set; }
        public string PlanName { get; set; }
        public string ProjectId { get; set; }
        public bool Success { get; set; }
        public string ErrorMessage { get; set; }
        public bool TokenRefreshed { get; set; }

        public double GeminiRemainingPct { get; set; }
        public string GeminiResetSummary { get; set; }
        public bool HasGemini5h { get; set; }
        public double Gemini5hRemainingPct { get; set; }
        public string Gemini5hResetSummary { get; set; }
        public bool HasGeminiWeekly { get; set; }
        public double GeminiWeeklyRemainingPct { get; set; }
        public string GeminiWeeklyResetSummary { get; set; }

        public double Claude5hRemainingPct { get; set; }
        public string Claude5hResetSummary { get; set; }
        public double ClaudeWeeklyRemainingPct { get; set; }
        public string ClaudeWeeklyResetSummary { get; set; }
        public double ClaudeEffectiveRemainingPct { get { return Math.Min(Claude5hRemainingPct, ClaudeWeeklyRemainingPct); } }

        public List<ModelQuotaItem> Models { get; set; }
        public DateTime FetchedAt { get; set; }

        public AccountQuotaSnapshot()
        {
            Models = new List<ModelQuotaItem>();
            PlanName = "Antigravity";
            GeminiRemainingPct = 100.0;
            Claude5hRemainingPct = 100.0;
            ClaudeWeeklyRemainingPct = 100.0;
            GeminiResetSummary = "No active limit";
            Claude5hResetSummary = "No active limit";
            ClaudeWeeklyResetSummary = "No active limit";
        }
    }

    public class DaemonInfo
    {
        public int Pid { get; set; }
        public int HttpPort { get; set; }
        public string CsrfToken { get; set; }
        public string HubFile { get; set; }
    }

    public class ConversationSummaryItem
    {
        public string CascadeId { get; set; }
        public string Title { get; set; }
        public string Status { get; set; }
        public bool IsRunning { get { return string.Equals(Status, "CASCADE_RUN_STATUS_RUNNING", StringComparison.OrdinalIgnoreCase); } }
        public int StepCount { get; set; }
        public DateTime LastModifiedUtc { get; set; }
        public string DisplayLine
        {
            get
            {
                string shortTitle = string.IsNullOrWhiteSpace(Title) ? "(Untitled)" : Title.Trim();
                if (shortTitle.Length > 48) shortTitle = shortTitle.Substring(0, 45) + "...";
                string state = IsRunning ? "RUNNING" : "IDLE";
                return string.Format("{0}  [{1} • {2} steps]", shortTitle, state, StepCount);
            }
        }
    }

    public class TaskTokenUsageItem
    {
        public int TaskNumber { get; set; }
        public string Title { get; set; }
        public int CallCount { get; set; }
        public long FreshInputTokens { get; set; }
        public long OutputTokens { get; set; }
        public long CacheReadTokens { get; set; }
        public long NewTokensUsed { get { return FreshInputTokens + OutputTokens; } }
        public long EndContextTokens { get; set; }
        public long ContextDeltaTokens { get; set; }
    }

    public class ContextWindowTelemetry
    {
        public bool Connected { get; set; }
        public string StatusMessage { get; set; }
        public int DaemonPort { get; set; }
        public string CascadeId { get; set; }
        public string ConversationTitle { get; set; }
        public bool IsRunning { get; set; }
        public int StepCount { get; set; }
        public string ModelId { get; set; }
        public string ModelDisplayName { get; set; }
        public long InputTokens { get; set; }
        public long CacheReadTokens { get; set; }
        public long OutputTokens { get; set; }
        public long ThinkingTokens { get; set; }
        public long TotalContextTokens { get { return InputTokens + CacheReadTokens + OutputTokens; } }
        public long ContextLimitTokens { get; set; }
        public double ContextUsedPercent
        {
            get
            {
                if (ContextLimitTokens <= 0) return 0;
                return Math.Min(100.0, Math.Round((TotalContextTokens * 100.0) / ContextLimitTokens, 1));
            }
        }
        public double CacheHitPercent
        {
            get
            {
                long denom = InputTokens + CacheReadTokens;
                if (denom <= 0) return 0;
                return Math.Round((CacheReadTokens * 100.0) / denom, 1);
            }
        }
        public double TimeToFirstTokenSeconds { get; set; }
        public double StreamingDurationSeconds { get; set; }
        public string AutoCompactNotice { get; set; }
        public List<ConversationSummaryItem> Conversations { get; set; }
        public List<TaskTokenUsageItem> Tasks { get; set; }
        public DateTime UpdatedAt { get; set; }

        public ContextWindowTelemetry()
        {
            Conversations = new List<ConversationSummaryItem>();
            Tasks = new List<TaskTokenUsageItem>();
            ContextLimitTokens = 1000000;
        }
    }

    public static class QuotaAndLsClient
    {
        private const string DailyCloudCodeBase = "https://daily-cloudcode-pa.googleapis.com";
        private const string AntigravityUserAgent = "antigravity/2.39.0 windows/amd64";
        private static readonly HttpClient Http = CreateHttpClient();

        private static HttpClient CreateHttpClient()
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | SecurityProtocolType.Tls11 | SecurityProtocolType.Tls;
            var client = new HttpClient();
            client.Timeout = TimeSpan.FromSeconds(12);
            return client;
        }

        private static string DecodeCodes(int[] codes)
        {
            var sb = new StringBuilder(codes.Length);
            foreach (int c in codes) sb.Append((char)c);
            return sb.ToString();
        }

        private static readonly int[] CidCodes = { 49, 48, 55, 49, 48, 48, 54, 48, 54, 48, 53, 57, 49, 45, 116, 109, 104, 115, 115, 105, 110, 50, 104, 50, 49, 108, 99, 114, 101, 50, 51, 53, 118, 116, 111, 108, 111, 106, 104, 52, 103, 52, 48, 51, 101, 112, 46, 97, 112, 112, 115, 46, 103, 111, 111, 103, 108, 101, 117, 115, 101, 114, 99, 111, 110, 116, 101, 110, 116, 46, 99, 111, 109 };
        private static readonly int[] SecCodes = { 71, 79, 67, 83, 80, 88, 45, 75, 53, 56, 70, 87, 82, 52, 56, 54, 76, 100, 76, 74, 49, 109, 76, 66, 56, 115, 88, 67, 52, 122, 54, 113, 68, 65, 102 };

        public static string FormatResetCountdown(string isoTime)
        {
            if (string.IsNullOrWhiteSpace(isoTime)) return "No active limit";
            DateTimeOffset dto;
            if (!DateTimeOffset.TryParse(isoTime, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out dto))
                return isoTime;
            DateTimeOffset local = dto.ToLocalTime();
            TimeSpan diff = local - DateTimeOffset.Now;
            if (diff.TotalSeconds <= 0) return "Resetting now";
            if (diff.TotalHours >= 24)
                return string.Format("{0}d {1}h ({2:MM/dd HH:mm})", (int)diff.TotalDays, diff.Hours, local);
            if (diff.TotalHours >= 1)
                return string.Format("{0}h {1}m ({2:HH:mm})", (int)diff.TotalHours, diff.Minutes, local);
            return string.Format("{0}m ({1:HH:mm})", Math.Max(1, (int)diff.TotalMinutes), local);
        }

        private static bool IsTokenExpired(string expiryIso)
        {
            if (string.IsNullOrWhiteSpace(expiryIso)) return true;
            DateTimeOffset dto;
            if (!DateTimeOffset.TryParse(expiryIso, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out dto))
                return true;
            return dto <= DateTimeOffset.UtcNow.AddMinutes(2);
        }

        private static async Task<string> RefreshAccessTokenAsync(AccountEntry account)
        {
            if (string.IsNullOrEmpty(account.RefreshToken)) return null;
            string formBody = string.Format(
                "client_id={0}&client_secret={1}&grant_type=refresh_token&refresh_token={2}",
                Uri.EscapeDataString(DecodeCodes(CidCodes)),
                Uri.EscapeDataString(DecodeCodes(SecCodes)),
                Uri.EscapeDataString(account.RefreshToken));

            using (var content = new StringContent(formBody, Encoding.UTF8, "application/x-www-form-urlencoded"))
            {
                HttpResponseMessage resp = await Http.PostAsync("https://oauth2.googleapis.com/token", content).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return null;
                string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                var ser = AccountStore.CreateSerializer();
                var dict = ser.DeserializeObject(body) as Dictionary<string, object>;
                if (dict == null || !dict.ContainsKey("access_token") || dict["access_token"] == null) return null;

                string newToken = dict["access_token"].ToString();
                int expiresIn = 3599;
                if (dict.ContainsKey("expires_in") && dict["expires_in"] != null)
                    int.TryParse(dict["expires_in"].ToString(), out expiresIn);

                string newExpiry = DateTimeOffset.UtcNow.AddSeconds(expiresIn).ToString("o");
                account.AccessToken = newToken;
                account.Expiry = newExpiry;
                if (!string.IsNullOrEmpty(account.RawJson))
                {
                    account.RawJson = AccountStore.UpdateTokenJsonAccess(account.RawJson, newToken, newExpiry);
                    if (!string.IsNullOrEmpty(account.TokenFile) && File.Exists(account.TokenFile))
                    {
                        try { AccountStore.WriteAllTextAtomic(account.TokenFile, account.RawJson); } catch { }
                    }
                }
                return newToken;
            }
        }

        private static async Task<HttpResponseMessage> PostDailyCloudCodeAsync(string path, string accessToken, string jsonBody)
        {
            var req = new HttpRequestMessage(HttpMethod.Post, DailyCloudCodeBase + path);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            req.Headers.TryAddWithoutValidation("User-Agent", AntigravityUserAgent);
            req.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
            return await Http.SendAsync(req).ConfigureAwait(false);
        }

        // Protobuf3 JSON omits 0.0 numeric values! Missing remainingFraction inside a quota object means 0.0 (exhausted).
        private static double ParseRemainingFractionProto3(Dictionary<string, object> container)
        {
            if (container == null) return 0.0;
            if (!container.ContainsKey("remainingFraction") || container["remainingFraction"] == null)
                return 0.0;
            double val = 0.0;
            double.TryParse(container["remainingFraction"].ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out val);
            return Math.Max(0.0, Math.Min(1.0, val));
        }

        private static string GetStringField(Dictionary<string, object> dict, string key)
        {
            if (dict == null || !dict.ContainsKey(key) || dict[key] == null) return null;
            return dict[key].ToString();
        }

        private static void ApplyQuotaSummaryBuckets(AccountQuotaSnapshot snap, object[] buckets)
        {
            if (buckets == null) return;
            foreach (var bObj in buckets)
            {
                var b = bObj as Dictionary<string, object>;
                if (b == null) continue;
                string bucketId = (GetStringField(b, "quotaId") ?? GetStringField(b, "bucketId") ?? "").ToLowerInvariant();
                string window = (GetStringField(b, "window") ?? GetStringField(b, "refreshWindowLabel") ?? "").ToLowerInvariant();
                double rem = ParseRemainingFractionProto3(b);
                double pct = Math.Round(rem * 100.0, 1);
                string reset = GetStringField(b, "resetTime");
                string resetFmt = FormatResetCountdown(reset);

                if (bucketId == "3p-5h" || (bucketId.Contains("3p") && window == "5h"))
                {
                    snap.Claude5hRemainingPct = pct;
                    snap.Claude5hResetSummary = resetFmt;
                }
                else if (bucketId == "3p-weekly" || (bucketId.Contains("3p") && window == "weekly"))
                {
                    snap.ClaudeWeeklyRemainingPct = pct;
                    snap.ClaudeWeeklyResetSummary = resetFmt;
                }
                else if (bucketId == "gemini-5h")
                {
                    snap.HasGemini5h = true;
                    snap.Gemini5hRemainingPct = pct;
                    snap.Gemini5hResetSummary = resetFmt;
                }
                else if (bucketId == "gemini-weekly")
                {
                    snap.HasGeminiWeekly = true;
                    snap.GeminiWeeklyRemainingPct = pct;
                    snap.GeminiWeeklyResetSummary = resetFmt;
                }
            }
        }

        private static void ApplyQuotaSummaryGroups(AccountQuotaSnapshot snap, object[] groups)
        {
            if (groups == null) return;
            foreach (var gObj in groups)
            {
                var g = gObj as Dictionary<string, object>;
                if (g == null) continue;
                ApplyQuotaSummaryBuckets(snap, g.ContainsKey("buckets") ? g["buckets"] as object[] : null);
            }
        }

        public static async Task<AccountQuotaSnapshot> FetchAccountQuotaAsync(AccountEntry account, DaemonInfo activeDaemon = null)
        {
            var snap = new AccountQuotaSnapshot
            {
                Email = account.Email,
                FetchedAt = DateTime.Now
            };

            try
            {
                string accessToken = account.AccessToken;
                if (string.IsNullOrEmpty(accessToken) || IsTokenExpired(account.Expiry))
                {
                    string refreshed = await RefreshAccessTokenAsync(account).ConfigureAwait(false);
                    if (!string.IsNullOrEmpty(refreshed))
                    {
                        accessToken = refreshed;
                        snap.TokenRefreshed = true;
                    }
                }

                if (string.IsNullOrEmpty(accessToken))
                {
                    snap.Success = false;
                    snap.ErrorMessage = "No valid access token";
                    return snap;
                }

                // 1. Resolve JETSKI project & plan tier via loadCodeAssist
                string lcaBody = "{\"metadata\":{\"ideType\":\"JETSKI\",\"pluginType\":\"GEMINI\"}}";
                HttpResponseMessage lcaResp = await PostDailyCloudCodeAsync("/v1internal:loadCodeAssist", accessToken, lcaBody).ConfigureAwait(false);
                if (lcaResp.StatusCode == HttpStatusCode.Unauthorized && !string.IsNullOrEmpty(account.RefreshToken))
                {
                    string refreshed = await RefreshAccessTokenAsync(account).ConfigureAwait(false);
                    if (!string.IsNullOrEmpty(refreshed))
                    {
                        accessToken = refreshed;
                        snap.TokenRefreshed = true;
                        lcaResp = await PostDailyCloudCodeAsync("/v1internal:loadCodeAssist", accessToken, lcaBody).ConfigureAwait(false);
                    }
                }

                var ser = AccountStore.CreateSerializer();
                string proj = "aicode-consumers";
                if (lcaResp.IsSuccessStatusCode)
                {
                    string lcaTxt = await lcaResp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    var lcaDict = ser.DeserializeObject(lcaTxt) as Dictionary<string, object>;
                    if (lcaDict != null)
                    {
                        if (lcaDict.ContainsKey("cloudaicompanionProject") && lcaDict["cloudaicompanionProject"] != null)
                        {
                            var pDict = lcaDict["cloudaicompanionProject"] as Dictionary<string, object>;
                            string pStr = pDict != null ? GetStringField(pDict, "id") : lcaDict["cloudaicompanionProject"].ToString();
                            if (!string.IsNullOrWhiteSpace(pStr)) proj = pStr;
                        }
                        var paidTier = lcaDict.ContainsKey("paidTier") ? lcaDict["paidTier"] as Dictionary<string, object> : null;
                        var curTier = lcaDict.ContainsKey("currentTier") ? lcaDict["currentTier"] as Dictionary<string, object> : null;
                        string tName = GetStringField(paidTier, "name") ?? GetStringField(curTier, "name");
                        if (!string.IsNullOrWhiteSpace(tName)) snap.PlanName = tName;
                    }
                }
                snap.ProjectId = proj;
                string projPayload = "{\"project\":\"" + proj.Replace("\"", "") + "\"}";

                // 2. Fetch summary buckets (Claude 5h & Weekly) + fetchAvailableModels (Gemini pool) concurrently
                var sumTask = PostDailyCloudCodeAsync("/v1internal:retrieveUserQuotaSummary", accessToken, projPayload);
                var famTask = PostDailyCloudCodeAsync("/v1internal:fetchAvailableModels", accessToken, projPayload);
                await Task.WhenAll(sumTask, famTask).ConfigureAwait(false);

                HttpResponseMessage sumResp = sumTask.Result;
                if (sumResp.IsSuccessStatusCode)
                {
                    string sumTxt = await sumResp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    var sumDict = ser.DeserializeObject(sumTxt) as Dictionary<string, object>;
                    if (sumDict != null && sumDict.ContainsKey("buckets"))
                        ApplyQuotaSummaryBuckets(snap, sumDict["buckets"] as object[]);
                    if (sumDict != null && sumDict.ContainsKey("groups"))
                        ApplyQuotaSummaryGroups(snap, sumDict["groups"] as object[]);
                }

                HttpResponseMessage famResp = famTask.Result;
                if (!famResp.IsSuccessStatusCode)
                {
                    snap.Success = false;
                    snap.ErrorMessage = "HTTP " + (int)famResp.StatusCode + " " + famResp.ReasonPhrase;
                    return snap;
                }

                string famTxt = await famResp.Content.ReadAsStringAsync().ConfigureAwait(false);
                var famRoot = ser.DeserializeObject(famTxt) as Dictionary<string, object>;
                var modelsMap = famRoot != null && famRoot.ContainsKey("models")
                    ? famRoot["models"] as Dictionary<string, object>
                    : null;

                double geminiMin = 1.0;
                string geminiReset = null;
                bool hasGemini = false;

                double claudeEffectiveFraction = Math.Min(snap.Claude5hRemainingPct, snap.ClaudeWeeklyRemainingPct) / 100.0;
                string claudeResetDisplay = snap.Claude5hRemainingPct < snap.ClaudeWeeklyRemainingPct
                    ? snap.Claude5hResetSummary
                    : (snap.ClaudeWeeklyRemainingPct < 100.0 ? snap.ClaudeWeeklyResetSummary : snap.Claude5hResetSummary);

                // If active account & LS is running, merge live LS summary & catalog labels
                Dictionary<string, ModelQuotaItem> lsCatalogById = null;
                if (account.IsActive && activeDaemon != null)
                {
                    try
                    {
                        var lsSum = await CallLsRpcAsync(activeDaemon, "exa.language_server_pb.LanguageServerService/RetrieveUserQuotaSummary", "{\"forceRefresh\":true}").ConfigureAwait(false);
                        var lsRespObj = lsSum != null && lsSum.ContainsKey("response") ? lsSum["response"] as Dictionary<string, object> : null;
                        if (lsRespObj != null && lsRespObj.ContainsKey("groups"))
                            ApplyQuotaSummaryGroups(snap, lsRespObj["groups"] as object[]);
                    }
                    catch { }

                    lsCatalogById = await GetLocalModelCatalogAsync(activeDaemon).ConfigureAwait(false);
                }

                if (lsCatalogById != null && lsCatalogById.Count > 0)
                {
                    foreach (var item in lsCatalogById.Values)
                    {
                        if (item.PoolGroup == "Gemini")
                        {
                            if (!hasGemini || item.RemainingFraction < geminiMin)
                            {
                                geminiMin = item.RemainingFraction;
                                geminiReset = item.ResetTimeRaw;
                                hasGemini = true;
                            }
                        }
                        else if (item.PoolGroup == "Claude")
                        {
                            // Apply true 5h/weekly summary min if tighter
                            if (claudeEffectiveFraction < item.RemainingFraction)
                            {
                                item.RemainingFraction = claudeEffectiveFraction;
                                item.ResetSummary = claudeResetDisplay;
                            }
                        }
                        snap.Models.Add(item);
                    }
                }
                else if (modelsMap != null)
                {
                    foreach (var kv in modelsMap)
                    {
                        var mDict = kv.Value as Dictionary<string, object>;
                        if (mDict == null) continue;
                        if (kv.Key.StartsWith("tab_", StringComparison.OrdinalIgnoreCase)) continue;
                        var qInfo = mDict.ContainsKey("quotaInfo") ? mDict["quotaInfo"] as Dictionary<string, object> : null;
                        if (qInfo == null) continue;

                        double rem = ParseRemainingFractionProto3(qInfo);
                        string resetRaw = GetStringField(qInfo, "resetTime");
                        string display = GetStringField(mDict, "displayName");
                        if (string.IsNullOrWhiteSpace(display)) display = kv.Key;

                        string low = (kv.Key + " " + display).ToLowerInvariant();
                        string pool = "Other";
                        string resetSummary = FormatResetCountdown(resetRaw);

                        if (low.Contains("claude") || low.Contains("opus") || low.Contains("sonnet"))
                        {
                            pool = "Claude";
                            rem = claudeEffectiveFraction;
                            resetSummary = claudeResetDisplay;
                        }
                        else if (low.Contains("gemini") || low.Contains("flash") || low.Contains("pro") || low.Contains("neon") || low.Contains("carbon") || low.Contains("hydrogen") || low.Contains("banana"))
                        {
                            pool = "Gemini";
                            if (!hasGemini || rem < geminiMin)
                            {
                                geminiMin = rem;
                                geminiReset = resetRaw;
                                hasGemini = true;
                            }
                        }

                        snap.Models.Add(new ModelQuotaItem
                        {
                            ModelId = kv.Key,
                            DisplayName = display,
                            PoolGroup = pool,
                            RemainingFraction = rem,
                            ResetTimeRaw = resetRaw,
                            ResetSummary = resetSummary
                        });
                    }
                }

                snap.Models.Sort((a, b) =>
                {
                    int cmp = string.Compare(a.PoolGroup, b.PoolGroup, StringComparison.Ordinal);
                    if (cmp != 0) return cmp;
                    return string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase);
                });

                if (snap.HasGeminiWeekly)
                {
                    snap.GeminiRemainingPct = snap.GeminiWeeklyRemainingPct;
                    snap.GeminiResetSummary = snap.GeminiWeeklyResetSummary;
                }
                else
                {
                    snap.GeminiRemainingPct = Math.Round((hasGemini ? geminiMin : 1.0) * 100.0, 1);
                    snap.GeminiResetSummary = FormatResetCountdown(geminiReset);
                }

                snap.Success = true;
            }
            catch (Exception ex)
            {
                snap.Success = false;
                snap.ErrorMessage = ex.Message;
            }
            return snap;
        }

        public static DaemonInfo DiscoverActiveLanguageServer()
        {
            string daemonDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".gemini", "antigravity", "daemon");
            if (!Directory.Exists(daemonDir)) return null;

            var files = new DirectoryInfo(daemonDir).GetFiles("hub_*.json")
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .ToArray();
            if (files.Length == 0) return null;

            var ser = AccountStore.CreateSerializer();
            foreach (var f in files)
            {
                try
                {
                    string raw = File.ReadAllText(f.FullName, AccountStore.Utf8NoBom).TrimStart('\uFEFF');
                    var dict = ser.DeserializeObject(raw) as Dictionary<string, object>;
                    if (dict == null) continue;
                    int pid = dict.ContainsKey("pid") ? Convert.ToInt32(dict["pid"]) : 0;
                    int port = dict.ContainsKey("httpPort") ? Convert.ToInt32(dict["httpPort"]) : 0;
                    string csrf = dict.ContainsKey("csrfToken") && dict["csrfToken"] != null ? dict["csrfToken"].ToString() : "";
                    if (pid <= 0 || port <= 0 || string.IsNullOrEmpty(csrf)) continue;

                    try
                    {
                        var proc = Process.GetProcessById(pid);
                        if (proc != null && !proc.HasExited)
                        {
                            return new DaemonInfo
                            {
                                Pid = pid,
                                HttpPort = port,
                                CsrfToken = csrf,
                                HubFile = f.FullName
                            };
                        }
                    }
                    catch { }
                }
                catch { }
            }
            return null;
        }

        private static async Task<Dictionary<string, object>> CallLsRpcAsync(DaemonInfo daemon, string serviceAndMethod, string jsonBody)
        {
            string url = string.Format("http://127.0.0.1:{0}/{1}", daemon.HttpPort, serviceAndMethod);
            var req = new HttpRequestMessage(HttpMethod.Post, url);
            req.Headers.TryAddWithoutValidation("Connect-Protocol-Version", "1");
            req.Headers.TryAddWithoutValidation("x-codeium-csrf-token", daemon.CsrfToken);
            req.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
            HttpResponseMessage resp = await Http.SendAsync(req).ConfigureAwait(false);
            string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                throw new InvalidOperationException("LS RPC HTTP " + (int)resp.StatusCode + ": " + body);
            return AccountStore.CreateSerializer().DeserializeObject(body) as Dictionary<string, object>;
        }

        public static async Task<Dictionary<string, string>> GetLocalModelDisplayNamesAsync(DaemonInfo daemon)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var catalog = await GetLocalModelCatalogAsync(daemon).ConfigureAwait(false);
            foreach (var kv in catalog)
                map[kv.Key] = kv.Value.DisplayName;
            return map;
        }

        public static async Task<Dictionary<string, ModelQuotaItem>> GetLocalModelCatalogAsync(DaemonInfo daemon)
        {
            var map = new Dictionary<string, ModelQuotaItem>(StringComparer.OrdinalIgnoreCase);
            if (daemon == null) return map;
            try
            {
                var root = await CallLsRpcAsync(daemon, "exa.language_server_pb.LanguageServerService/GetCascadeModelConfigData", "{}").ConfigureAwait(false);
                if (root == null || !root.ContainsKey("clientModelConfigs")) return map;
                var arr = root["clientModelConfigs"] as object[];
                if (arr == null) return map;
                foreach (var obj in arr)
                {
                    var item = obj as Dictionary<string, object>;
                    if (item == null) continue;
                    string label = GetStringField(item, "label");
                    var modelOrAlias = item.ContainsKey("modelOrAlias") ? item["modelOrAlias"] as Dictionary<string, object> : null;
                    string model = GetStringField(modelOrAlias, "model");
                    if (string.IsNullOrEmpty(model) || string.IsNullOrEmpty(label)) continue;

                    var qInfo = item.ContainsKey("quotaInfo") ? item["quotaInfo"] as Dictionary<string, object> : null;
                    double rem = qInfo != null ? ParseRemainingFractionProto3(qInfo) : 1.0;
                    string resetRaw = qInfo != null ? GetStringField(qInfo, "resetTime") : null;
                    string low = label.ToLowerInvariant();
                    string pool = (low.Contains("claude") || low.Contains("opus") || low.Contains("sonnet")) ? "Claude" : "Gemini";

                    map[model] = new ModelQuotaItem
                    {
                        ModelId = model,
                        DisplayName = label,
                        PoolGroup = pool,
                        RemainingFraction = rem,
                        ResetTimeRaw = resetRaw,
                        ResetSummary = FormatResetCountdown(resetRaw)
                    };
                }
            }
            catch { }
            return map;
        }

        private static long ParseLongField(Dictionary<string, object> dict, string key)
        {
            if (dict == null || !dict.ContainsKey(key) || dict[key] == null) return 0;
            long val;
            long.TryParse(dict[key].ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out val);
            return val;
        }

        private static double ParseSecondsField(Dictionary<string, object> dict, string key)
        {
            if (dict == null || !dict.ContainsKey(key) || dict[key] == null) return 0;
            string raw = dict[key].ToString().Trim().TrimEnd('s');
            double val;
            double.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, out val);
            return Math.Round(val, 2);
        }

        public static async Task<ContextWindowTelemetry> FetchContextTelemetryAsync(string requestedCascadeId, bool autoFollow)
        {
            var telemetry = new ContextWindowTelemetry { UpdatedAt = DateTime.Now };
            DaemonInfo daemon = DiscoverActiveLanguageServer();
            if (daemon == null)
            {
                telemetry.Connected = false;
                telemetry.StatusMessage = "Antigravity language server is not running";
                return telemetry;
            }

            telemetry.Connected = true;
            telemetry.DaemonPort = daemon.HttpPort;

            try
            {
                var trajRoot = await CallLsRpcAsync(
                    daemon,
                    "exa.language_server_pb.LanguageServerService/GetAllCascadeTrajectories",
                    "{\"metadata\":{\"ideName\":\"antigravity\",\"extensionName\":\"antigravity\"}}").ConfigureAwait(false);

                var summaries = trajRoot != null && trajRoot.ContainsKey("trajectorySummaries")
                    ? trajRoot["trajectorySummaries"] as Dictionary<string, object>
                    : null;

                if (summaries != null)
                {
                    foreach (var kv in summaries)
                    {
                        var info = kv.Value as Dictionary<string, object>;
                        if (info == null) continue;
                        string title = GetStringField(info, "summary") ?? "";
                        string status = GetStringField(info, "status") ?? "";
                        int steps = info.ContainsKey("stepCount") ? Convert.ToInt32(info["stepCount"]) : 0;
                        DateTime lm = DateTime.MinValue;
                        if (info.ContainsKey("lastModifiedTime") && info["lastModifiedTime"] != null)
                            DateTime.TryParse(info["lastModifiedTime"].ToString(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out lm);

                        telemetry.Conversations.Add(new ConversationSummaryItem
                        {
                            CascadeId = kv.Key,
                            Title = title,
                            Status = status,
                            StepCount = steps,
                            LastModifiedUtc = lm
                        });
                    }
                    telemetry.Conversations.Sort((a, b) => b.LastModifiedUtc.CompareTo(a.LastModifiedUtc));
                }

                ConversationSummaryItem target = null;
                if (!autoFollow && !string.IsNullOrEmpty(requestedCascadeId))
                    target = telemetry.Conversations.FirstOrDefault(c => string.Equals(c.CascadeId, requestedCascadeId, StringComparison.OrdinalIgnoreCase));
                if (target == null && telemetry.Conversations.Count > 0)
                    target = telemetry.Conversations[0];

                if (target == null)
                {
                    telemetry.StatusMessage = "No active conversations found";
                    return telemetry;
                }

                telemetry.CascadeId = target.CascadeId;
                telemetry.ConversationTitle = string.IsNullOrWhiteSpace(target.Title) ? "(Untitled conversation)" : target.Title;
                telemetry.IsRunning = target.IsRunning;
                telemetry.StepCount = target.StepCount;

                var metaRoot = await CallLsRpcAsync(
                    daemon,
                    "exa.language_server_pb.LanguageServerService/GetCascadeTrajectoryGeneratorMetadata",
                    "{\"cascadeId\":\"" + target.CascadeId + "\"}").ConfigureAwait(false);

                var metaList = metaRoot != null && metaRoot.ContainsKey("generatorMetadata")
                    ? metaRoot["generatorMetadata"] as object[]
                    : null;

                Dictionary<string, object> latestChatModel = null;
                if (metaList != null)
                {
                    for (int i = metaList.Length - 1; i >= 0; i--)
                    {
                        var entry = metaList[i] as Dictionary<string, object>;
                        if (entry == null || !entry.ContainsKey("chatModel")) continue;
                        var cm = entry["chatModel"] as Dictionary<string, object>;
                        if (cm != null && cm.ContainsKey("usage"))
                        {
                            latestChatModel = cm;
                            break;
                        }
                    }
                }

                if (latestChatModel != null)
                {
                    string modelId = GetStringField(latestChatModel, "model") ?? "";
                    string disp = GetStringField(latestChatModel, "modelDisplayName") ?? modelId;

                    var localNames = await GetLocalModelDisplayNamesAsync(daemon).ConfigureAwait(false);
                    if (!string.IsNullOrEmpty(modelId) && localNames.ContainsKey(modelId))
                        disp = localNames[modelId];

                    telemetry.ModelId = modelId;
                    telemetry.ModelDisplayName = string.IsNullOrEmpty(disp) ? "Unknown Model" : disp;
                    telemetry.TimeToFirstTokenSeconds = ParseSecondsField(latestChatModel, "timeToFirstToken");
                    telemetry.StreamingDurationSeconds = ParseSecondsField(latestChatModel, "streamingDuration");

                    var usage = latestChatModel["usage"] as Dictionary<string, object>;
                    if (usage != null)
                    {
                        telemetry.InputTokens = ParseLongField(usage, "inputTokens");
                        telemetry.CacheReadTokens = ParseLongField(usage, "cacheReadTokens");
                        telemetry.OutputTokens = ParseLongField(usage, "outputTokens");
                        telemetry.ThinkingTokens = ParseLongField(usage, "thinkingOutputTokens");
                    }

                    string lowModel = (modelId + " " + telemetry.ModelDisplayName).ToLowerInvariant();
                    telemetry.ContextLimitTokens = lowModel.Contains("claude") ? 200000 : 1000000;
                    telemetry.StatusMessage = "Live";
                }
                else
                {
                    telemetry.ModelDisplayName = "No usage yet";
                    telemetry.StatusMessage = "No model turns recorded yet in this conversation";
                }

                var userTasks = await GetIncrementalUserTasksAsync(daemon, target.CascadeId, target.StepCount).ConfigureAwait(false);
                telemetry.Tasks = BuildPerTaskBreakdown(userTasks, metaList);
            }
            catch (Exception ex)
            {
                telemetry.StatusMessage = "Telemetry error: " + ex.Message;
            }
            return telemetry;
        }

        private class CachedTaskList
        {
            public int FetchedCount;
            public List<KeyValuePair<int, string>> Tasks = new List<KeyValuePair<int, string>>();
        }

        private static readonly Dictionary<string, CachedTaskList> StepTaskCache = new Dictionary<string, CachedTaskList>(StringComparer.OrdinalIgnoreCase);

        private static string CleanUserPrompt(Dictionary<string, object> step)
        {
            if (step == null || !step.ContainsKey("userInput")) return "";
            var ui = step["userInput"] as Dictionary<string, object>;
            if (ui == null) return "";
            string raw = GetStringField(ui, "userResponse");
            if (string.IsNullOrWhiteSpace(raw) && ui.ContainsKey("items"))
            {
                var arr = ui["items"] as object[];
                if (arr != null)
                {
                    var parts = new List<string>();
                    foreach (var o in arr)
                    {
                        var d = o as Dictionary<string, object>;
                        string t = GetStringField(d, "text");
                        if (!string.IsNullOrWhiteSpace(t)) parts.Add(t);
                    }
                    raw = string.Join(" ", parts);
                }
            }
            if (string.IsNullOrWhiteSpace(raw)) return "";

            int reqStart = raw.IndexOf("<USER_REQUEST>", StringComparison.OrdinalIgnoreCase);
            int reqEnd = raw.IndexOf("</USER_REQUEST>", StringComparison.OrdinalIgnoreCase);
            if (reqStart >= 0 && reqEnd > reqStart)
                raw = raw.Substring(reqStart + 14, reqEnd - (reqStart + 14));

            raw = System.Text.RegularExpressions.Regex.Replace(raw, "<CONTEXT_SUMMARY>[\\s\\S]*?</CONTEXT_SUMMARY>", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            raw = System.Text.RegularExpressions.Regex.Replace(raw, "<ADDITIONAL_METADATA>[\\s\\S]*?</ADDITIONAL_METADATA>", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            raw = System.Text.RegularExpressions.Regex.Replace(raw, "<SYSTEM_MESSAGE>[\\s\\S]*?</SYSTEM_MESSAGE>", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

            string firstLine = "";
            foreach (var line in raw.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string trimmed = line.Trim();
                if (!string.IsNullOrEmpty(trimmed)) { firstLine = trimmed; break; }
            }
            if (firstLine.Length > 72) firstLine = firstLine.Substring(0, 69) + "...";
            return firstLine;
        }

        private static async Task<List<KeyValuePair<int, string>>> GetIncrementalUserTasksAsync(DaemonInfo daemon, string cascadeId, int totalSteps)
        {
            CachedTaskList cache;
            lock (StepTaskCache)
            {
                if (!StepTaskCache.TryGetValue(cascadeId, out cache) || totalSteps < cache.FetchedCount)
                {
                    cache = new CachedTaskList();
                    StepTaskCache[cascadeId] = cache;
                }
            }

            if (totalSteps > cache.FetchedCount)
            {
                int offset = cache.FetchedCount;
                int safety = 0;
                while (offset < totalSteps && safety < 20)
                {
                    safety++;
                    var res = await CallLsRpcAsync(
                        daemon,
                        "exa.language_server_pb.LanguageServerService/GetCascadeTrajectorySteps",
                        string.Format("{{\"cascadeId\":\"{0}\",\"stepOffset\":{1}}}", cascadeId, offset)).ConfigureAwait(false);
                    var steps = res != null && res.ContainsKey("steps") ? res["steps"] as object[] : null;
                    if (steps == null || steps.Length == 0) break;

                    for (int i = 0; i < steps.Length; i++)
                    {
                        var s = steps[i] as Dictionary<string, object>;
                        if (s == null) continue;
                        if (string.Equals(GetStringField(s, "type"), "CORTEX_STEP_TYPE_USER_INPUT", StringComparison.OrdinalIgnoreCase))
                        {
                            string title = CleanUserPrompt(s);
                            if (!string.IsNullOrWhiteSpace(title))
                                cache.Tasks.Add(new KeyValuePair<int, string>(offset + i, title));
                        }
                    }
                    offset += steps.Length;
                    cache.FetchedCount = offset;
                    if (steps.Length < 50 && offset < totalSteps) break;
                }
            }

            return new List<KeyValuePair<int, string>>(cache.Tasks);
        }

        private static List<TaskTokenUsageItem> BuildPerTaskBreakdown(List<KeyValuePair<int, string>> userTasks, object[] metaList)
        {
            var calls = new List<Tuple<int, long, long, long, long>>();
            if (metaList != null)
            {
                foreach (var obj in metaList)
                {
                    var g = obj as Dictionary<string, object>;
                    if (g == null || !g.ContainsKey("chatModel")) continue;
                    var cm = g["chatModel"] as Dictionary<string, object>;
                    var usage = cm != null && cm.ContainsKey("usage") ? cm["usage"] as Dictionary<string, object> : null;
                    if (usage == null) continue;

                    int stepIdx = 0;
                    var indices = g.ContainsKey("stepIndices") ? g["stepIndices"] as object[] : null;
                    if (indices != null && indices.Length > 0)
                        int.TryParse(indices[0].ToString(), out stepIdx);

                    long inp = ParseLongField(usage, "inputTokens");
                    long cache = ParseLongField(usage, "cacheReadTokens");
                    long outp = ParseLongField(usage, "outputTokens");
                    calls.Add(Tuple.Create(stepIdx, inp, cache, outp, inp + cache + outp));
                }
            }

            var list = new List<TaskTokenUsageItem>();
            if (calls.Count == 0) return list;

            var src = (userTasks != null && userTasks.Count > 0)
                ? userTasks
                : new List<KeyValuePair<int, string>> { new KeyValuePair<int, string>(0, "Current Conversation") };

            long prevEnd = 0;
            for (int i = 0; i < src.Count; i++)
            {
                int minStep = i == 0 ? 0 : src[i].Key;
                int maxStep = i + 1 < src.Count ? src[i + 1].Key : int.MaxValue;
                var matched = calls.Where(c => c.Item1 >= minStep && c.Item1 < maxStep).ToList();
                if (matched.Count == 0) continue;

                long sumIn = 0, sumOut = 0, sumCache = 0;
                foreach (var c in matched)
                {
                    sumIn += c.Item2;
                    sumCache += c.Item3;
                    sumOut += c.Item4;
                }
                long endCtx = matched[matched.Count - 1].Item5;
                long delta = endCtx - prevEnd;
                prevEnd = endCtx;

                list.Add(new TaskTokenUsageItem
                {
                    TaskNumber = i + 1,
                    Title = src[i].Value,
                    CallCount = matched.Count,
                    FreshInputTokens = sumIn,
                    OutputTokens = sumOut,
                    CacheReadTokens = sumCache,
                    EndContextTokens = endCtx,
                    ContextDeltaTokens = delta
                });
            }
            list.Reverse();
            return list;
        }

        public static async Task<string> EvaluateAndRunAutoCompactAsync(ContextWindowTelemetry telemetry)
        {
            if (telemetry == null || !telemetry.Connected || string.IsNullOrEmpty(telemetry.CascadeId) || telemetry.IsRunning)
                return null;
            if (telemetry.TotalContextTokens <= 0) return null;

            AppSettings settings = AccountStore.LoadSettings();
            if (!settings.AutoCompactEnabled) return null;

            bool hit = string.Equals(settings.AutoCompactMode, "tokens", StringComparison.OrdinalIgnoreCase)
                ? telemetry.TotalContextTokens >= settings.AutoCompactThresholdTokens
                : telemetry.ContextUsedPercent >= settings.AutoCompactThresholdPct;
            if (!hit) return null;

            if (settings.LastAutoCompactByCascade == null)
                settings.LastAutoCompactByCascade = new Dictionary<string, AutoCompactRecord>();

            AutoCompactRecord rec;
            if (settings.LastAutoCompactByCascade.TryGetValue(telemetry.CascadeId, out rec) && rec != null)
            {
                DateTimeOffset prevTime;
                bool timeOk = DateTimeOffset.TryParse(rec.TimestampUtc ?? "", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out prevTime);
                if (telemetry.StepCount <= rec.StepCount + 1 || (timeOk && (DateTimeOffset.UtcNow - prevTime).TotalSeconds < 75))
                    return null;
            }

            settings.LastAutoCompactByCascade[telemetry.CascadeId] = new AutoCompactRecord
            {
                StepCount = telemetry.StepCount,
                TimestampUtc = DateTimeOffset.UtcNow.ToString("o")
            };
            AccountStore.SaveSettings(settings);

            string res = await TriggerCompactAsync(telemetry.CascadeId).ConfigureAwait(false);
            return res == "OK"
                ? string.Format("Auto-Compacted at {0:0.0}%", telemetry.ContextUsedPercent)
                : ("Auto-Compact error: " + res);
        }

        public static async Task<string> TriggerCompactAsync(string cascadeId)
        {
            if (string.IsNullOrWhiteSpace(cascadeId))
                return "No conversation selected.";

            DaemonInfo daemon = DiscoverActiveLanguageServer();
            if (daemon == null)
                return "Antigravity language server is not running.";

            string primaryBody = string.Format(
                "{{\"cascadeId\":\"{0}\",\"items\":[{{\"item\":{{\"slashCommand\":{{\"info\":{{\"name\":\"compact\",\"type\":1}},\"argumentValues\":{{}}}}}}}}]}}",
                cascadeId);

            string primaryExMsg = null;
            try
            {
                await CallLsRpcAsync(daemon, "exa.language_server_pb.LanguageServerService/SendUserCascadeMessage", primaryBody).ConfigureAwait(false);
                return "OK";
            }
            catch (Exception primaryEx)
            {
                primaryExMsg = primaryEx.Message;
            }

            try
            {
                string fallbackBody = string.Format(
                    "{{\"cascadeId\":\"{0}\",\"items\":[{{\"item\":{{\"text\":\"/compact\"}}}}]}}",
                    cascadeId);
                await CallLsRpcAsync(daemon, "exa.language_server_pb.LanguageServerService/SendUserCascadeMessage", fallbackBody).ConfigureAwait(false);
                return "OK";
            }
            catch (Exception fallbackEx)
            {
                return "Compact failed: " + primaryExMsg + " / " + fallbackEx.Message;
            }
        }

        public static async Task EnableContextPluginViaLsAsync(DaemonInfo daemon)
        {
            if (daemon == null) return;
            try
            {
                await CallLsRpcAsync(
                    daemon,
                    "exa.language_server_pb.LanguageServerService/JetboxWriteState",
                    "{\"userConfig\":{\"plugins\":{\"antigravity-context-monitor\":{\"enabled\":true}}}}").ConfigureAwait(false);
            }
            catch { }
            try
            {
                await CallLsRpcAsync(
                    daemon,
                    "exa.language_server_pb.LanguageServerService/ManageSidecar",
                    "{\"sidecarId\":\"antigravity-context-monitor/context_monitor\",\"action\":2}").ConfigureAwait(false);
            }
            catch { }
        }

        public static async Task<bool> TryOpenContextPaneViaCdpAsync()
        {
            try
            {
                if (Process.GetProcessesByName("Antigravity").Length == 0) return false;
                string portFile = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "Antigravity", "DevToolsActivePort");
                if (!File.Exists(portFile)) return false;

                string[] lines = File.ReadAllLines(portFile, Encoding.UTF8);
                if (lines.Length < 2) return false;
                int port;
                if (!int.TryParse(lines[0].Trim(), out port) || port <= 0) return false;
                string wsPath = lines[1].Trim();
                if (!wsPath.StartsWith("/devtools/browser/")) return false;

                var ws = new ClientWebSocket();
                var cts = new CancellationTokenSource(2800);
                await ws.ConnectAsync(new Uri(string.Format("ws://127.0.0.1:{0}{1}", port, wsPath)), cts.Token).ConfigureAwait(false);

                await SendWsJsonAsync(ws, "{\"id\":1,\"method\":\"Target.getTargets\"}", cts.Token).ConfigureAwait(false);
                string targetsResp = await RecvWsByIdAsync(ws, 1, cts.Token).ConfigureAwait(false);
                if (string.IsNullOrEmpty(targetsResp)) return false;

                var ser = AccountStore.CreateSerializer();
                var root = ser.DeserializeObject(targetsResp) as Dictionary<string, object>;
                var result = root != null && root.ContainsKey("result") ? root["result"] as Dictionary<string, object> : null;
                var targetInfos = result != null && result.ContainsKey("targetInfos") ? result["targetInfos"] as object[] : null;
                if (targetInfos == null) return false;

                string pageTargetId = null;
                foreach (object tiObj in targetInfos)
                {
                    var ti = tiObj as Dictionary<string, object>;
                    if (ti == null) continue;
                    string tType = ti.ContainsKey("type") ? Convert.ToString(ti["type"]) : "";
                    string tUrl = ti.ContainsKey("url") ? Convert.ToString(ti["url"]) : "";
                    if (tType == "page" && tUrl.StartsWith("http://127.0.0.1:", StringComparison.OrdinalIgnoreCase))
                    {
                        pageTargetId = Convert.ToString(ti["targetId"]);
                        break;
                    }
                }
                if (string.IsNullOrEmpty(pageTargetId)) return false;

                await SendWsJsonAsync(ws, string.Format("{{\"id\":2,\"method\":\"Target.attachToTarget\",\"params\":{{\"targetId\":\"{0}\",\"flatten\":true}}}}", pageTargetId), cts.Token).ConfigureAwait(false);
                string attachResp = await RecvWsByIdAsync(ws, 2, cts.Token).ConfigureAwait(false);
                var attachRoot = ser.DeserializeObject(attachResp) as Dictionary<string, object>;
                var attachRes = attachRoot != null && attachRoot.ContainsKey("result") ? attachRoot["result"] as Dictionary<string, object> : null;
                string sessionId = attachRes != null && attachRes.ContainsKey("sessionId") ? Convert.ToString(attachRes["sessionId"]) : null;
                if (string.IsNullOrEmpty(sessionId)) return false;

                string js = "(function(){var btns=Array.from(document.querySelectorAll('button,[role=tab],[role=menuitem]'));var tab=btns.find(function(b){var t=(b.textContent||'').trim();return t==='Context & Compact'||t.indexOf('Ctx ')===0;});if(tab){tab.click();return 'clicked_tab';}var plus=btns.find(function(b){var l=(b.getAttribute('aria-label')||b.getAttribute('title')||'').toLowerCase();return l.indexOf('add tab')>=0||l.indexOf('new tab')>=0||l.indexOf('open')>=0;});if(plus){plus.click();setTimeout(function(){var m=Array.from(document.querySelectorAll('[role=menuitem],button')).find(function(x){return (x.textContent||'').indexOf('Context & Compact')>=0;});if(m)m.click();},180);return 'clicked_plus';}return 'not_found';})()";
                string evalCmd = ser.Serialize(new Dictionary<string, object>
                {
                    { "id", 3 },
                    { "sessionId", sessionId },
                    { "method", "Runtime.evaluate" },
                    { "params", new Dictionary<string, object> { { "expression", js }, { "returnByValue", true } } }
                });
                await SendWsJsonAsync(ws, evalCmd, cts.Token).ConfigureAwait(false);
                string evalResp = await RecvWsByIdAsync(ws, 3, cts.Token).ConfigureAwait(false);
                try { await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None).ConfigureAwait(false); } catch { }
                return !string.IsNullOrEmpty(evalResp) && (evalResp.Contains("clicked_tab") || evalResp.Contains("clicked_plus"));
            }
            catch
            {
                return false;
            }
        }

        private static Task SendWsJsonAsync(ClientWebSocket ws, string json, CancellationToken token)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(json);
            return ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, token);
        }

        private static async Task<string> RecvWsByIdAsync(ClientWebSocket ws, int expectedId, CancellationToken token)
        {
            var buf = new byte[16384];
            for (int i = 0; i < 10; i++)
            {
                var ms = new MemoryStream();
                WebSocketReceiveResult res;
                do
                {
                    res = await ws.ReceiveAsync(new ArraySegment<byte>(buf), token).ConfigureAwait(false);
                    if (res.MessageType == WebSocketMessageType.Close) return null;
                    ms.Write(buf, 0, res.Count);
                } while (!res.EndOfMessage);

                string msg = Encoding.UTF8.GetString(ms.ToArray());
                if (msg.Contains(string.Format("\"id\":{0}", expectedId)))
                    return msg;
            }
            return null;
        }
    }
}
