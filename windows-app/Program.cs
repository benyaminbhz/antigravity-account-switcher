using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using System.Windows;

[assembly: AssemblyTitle("Gravity Hub")]
[assembly: AssemblyProduct("Gravity Hub")]
[assembly: AssemblyVersion("2.5.5.0")]
[assembly: AssemblyFileVersion("2.5.5.0")]

namespace AntigravitySwitcher
{
    public static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            if (args != null && args.Any(a => string.Equals(a, "--self-test", StringComparison.OrdinalIgnoreCase)))
            {
                string outFile = null;
                for (int i = 0; i < args.Length - 1; i++)
                {
                    if (string.Equals(args[i], "--out", StringComparison.OrdinalIgnoreCase))
                        outFile = args[i + 1];
                }
                return RunSelfTest(outFile);
            }

            var app = new Application();
            app.ShutdownMode = ShutdownMode.OnMainWindowClose;
            var win = new MainWindow();
            app.Run(win);
            return 0;
        }

        private static int RunSelfTest(string outFile)
        {
            var sb = new StringBuilder();
            int exitCode = 0;
            try
            {
                List<string> repairReport;
                int repaired = AccountStore.RepairAndReconcileAll(out repairReport);
                sb.AppendLine("REPAIRED_COUNT=" + repaired);
                foreach (string line in repairReport) sb.AppendLine("TOKEN_CHECK=" + line);

                var active = AccountStore.GetCurrentActiveAccountPreview();
                sb.AppendLine("ACTIVE_CRED=" + (active != null ? active.Email : "NONE"));

                var accounts = AccountStore.LoadSavedAccounts();
                sb.AppendLine("SAVED_ACCOUNTS=" + accounts.Count);

                var daemon = QuotaAndLsClient.DiscoverActiveLanguageServer();
                sb.AppendLine("LS_CONNECTED=" + (daemon != null) + (daemon != null ? " PORT=" + daemon.HttpPort : ""));

                var quotaTasks = accounts.Select(acc =>
                    QuotaAndLsClient.FetchAccountQuotaAsync(acc, acc.IsActive ? daemon : null)).ToArray();
                Task.WaitAll(quotaTasks);

                foreach (var snap in quotaTasks.Select(t => t.Result))
                {
                    sb.AppendLine(string.Format(
                        "QUOTA email={0} plan={1} ok={2} models={3} gemini={4:0.0}% gemini5h={5} claude5h={6:0.0}% claudeWeekly={7:0.0}% refreshed={8} err={9}",
                        snap.Email, snap.PlanName, snap.Success, snap.Models.Count,
                        snap.GeminiRemainingPct,
                        snap.HasGemini5h ? snap.Gemini5hRemainingPct.ToString("0.0") + "%" : "n/a",
                        snap.Claude5hRemainingPct, snap.ClaudeWeeklyRemainingPct,
                        snap.TokenRefreshed, snap.ErrorMessage ?? ""));
                    if (!snap.Success || snap.Models.Count == 0) exitCode = 2;
                }

                var telemetry = QuotaAndLsClient.FetchContextTelemetryAsync("", true).GetAwaiter().GetResult();
                sb.AppendLine(string.Format(
                    "CONTEXT connected={0} convs={1} active={2} model={3} total={4} limit={5} pct={6:0.0}% tasks={7}",
                    telemetry.Connected, telemetry.Conversations.Count, telemetry.CascadeId ?? "",
                    telemetry.ModelDisplayName ?? "", telemetry.TotalContextTokens,
                    telemetry.ContextLimitTokens, telemetry.ContextUsedPercent,
                    telemetry.Tasks != null ? telemetry.Tasks.Count : 0));
                if (!telemetry.Connected || telemetry.Tasks == null || telemetry.Tasks.Count == 0) exitCode = 3;
            }
            catch (Exception ex)
            {
                sb.AppendLine("FATAL=" + ex.Message);
                exitCode = 1;
            }

            string report = sb.ToString();
            if (!string.IsNullOrEmpty(outFile))
                File.WriteAllText(outFile, report, AccountStore.Utf8NoBom);
            Console.WriteLine(report);
            return exitCode;
        }
    }
}
