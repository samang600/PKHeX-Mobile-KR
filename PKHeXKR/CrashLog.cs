using System.Text;

namespace PKHeXKR;

/// <summary>
/// 앱이 갑자기 꺼질 때 원인을 남김 (앱 전용 폴더 crash/).
/// - 처리되지 않은 C# 예외: 그 자리에서 기록
/// - 파이썬·네이티브 쪽에서 죽은 경우: PokeLDN 작업 중 표시(ldn/running.txt)가 남아 있으면 다음 실행 때 안드로이드 로그(logcat)를 떠 둠
/// 다음 실행 때 기록이 있으면 보내기(공유)를 권함.
/// </summary>
public static class CrashLog
{
    public static string Dir { get { var d = Path.Combine(FileSystem.AppDataDirectory, "crash"); Directory.CreateDirectory(d); return d; } }
    private static string RunningMark => Path.Combine(LdnTrade.Home, "running.txt");
    private static string Pending => Path.Combine(Dir, "pending.txt");   // 아직 사용자에게 알리지 않은 기록 파일 이름

    public static void Install()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Write(e.ExceptionObject as Exception, "처리되지 않은 예외");
        TaskScheduler.UnobservedTaskException += (_, e) => { Write(e.Exception, "관찰되지 않은 작업 예외"); e.SetObserved(); };
#if ANDROID
        Android.Runtime.AndroidEnvironment.UnhandledExceptionRaiser += (_, e) => Write(e.Exception, "안드로이드 예외");
#endif
    }

    /// <summary>예외와 PokeLDN 상태를 파일로. 반환: 파일 경로 (실패하면 null).</summary>
    public static string Write(Exception ex, string where, string extra = null)
    {
        try
        {
            var sb = new StringBuilder();
            sb.AppendLine($"PKHeX 모바일 {AppInfo.Current.VersionString} ({AppInfo.Current.BuildString}) · {DeviceInfo.Current.Platform} {DeviceInfo.Current.VersionString} · {DeviceInfo.Current.Manufacturer} {DeviceInfo.Current.Model}");
            sb.AppendLine($"{DateTime.Now:yyyy-MM-dd HH:mm:ss} · {where}");
            if (extra != null) sb.AppendLine(extra);
            sb.AppendLine(State());
            if (ex != null) sb.AppendLine().AppendLine(ex.ToString());
            sb.AppendLine().AppendLine("── PokeLDN 로그 (마지막 300줄) ──").AppendLine(LogTail(300));
            var f = Path.Combine(Dir, $"crash-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
            File.WriteAllText(f, sb.ToString());
            File.WriteAllText(Pending, Path.GetFileName(f));
            return f;
        }
        catch { return null; }
    }

    private static string State()
    {
        try
        {
            var sav = AppState.Sav;
            return $"PokeLDN: {(LdnTrade.Running ? "진행 중" : "멈춤")} {LdnTrade.RunMode} {LdnTrade.RunGame} · 보낼 목록 {LdnTrade.Offers.Count}마리 · 세이브 {sav?.GetType().Name} {sav?.Metadata.FileName} · 메모리 {GC.GetTotalMemory(false) / 1048576}MB";
        }
        catch (Exception e) { return "상태 읽기 실패: " + e.Message; }
    }

    private static string LogTail(int lines)
    {
        try
        {
            var s = LdnTrade.FullLog.ToString();
            var parts = s.Split('\n');
            return string.Join('\n', parts.Skip(Math.Max(0, parts.Length - lines)));
        }
        catch { return ""; }
    }

    // ── PokeLDN 작업 중 표시: 정상으로 끝나면 지움. 남아 있으면 지난번 작업 중에 앱이 죽은 것 ──
    public static void MarkRunning(string what) { try { File.WriteAllText(RunningMark, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {what}"); } catch { } }
    public static void ClearRunning() { try { File.Delete(RunningMark); } catch { } }

    /// <summary>앱을 켤 때: 지난번에 PokeLDN 작업 중 꺼졌으면 안드로이드 로그를 기록. 알릴 기록이 있으면 보내기를 권함.</summary>
    public static async Task CheckStartup(Page page)
    {
        try
        {
            if (File.Exists(RunningMark) && !LdnTrade.Running)
            {
                var what = File.ReadAllText(RunningMark);
                ClearRunning();
                Write(null, "지난번 PokeLDN 작업 중 앱이 꺼짐", what + "\n\n── 안드로이드 로그 ──\n" + Logcat());
            }
            if (!File.Exists(Pending)) return;
            var file = Path.Combine(Dir, File.ReadAllText(Pending).Trim());
            File.Delete(Pending);
            if (!File.Exists(file)) return;
            if (await page.DisplayAlertTr("앱이 오류로 꺼졌어요", "지난번에 앱이 갑자기 꺼졌어요. 원인을 찾을 수 있게 오류 기록을 보내 주시겠어요?\n\n받은 포켓몬은 PokeLDN 교환 화면의 '받은 포켓몬'에서 다시 넣을 수 있어요.", "기록 보내기", "닫기"))
                await Share.Default.RequestAsync(new ShareFileRequest { Title = "PKHeX 모바일 오류 기록", File = new ShareFile(file) });
        }
        catch { }
    }

    private static string Logcat()
    {
#if ANDROID
        try
        {
            // 자기 앱(같은 UID) 로그만 읽힘 — 죽기 직전 파이썬·네이티브 오류(Chaquopy, DEBUG, AndroidRuntime)가 여기 남음
            var p = Java.Lang.Runtime.GetRuntime().Exec(new[] { "logcat", "-d", "-t", "3000", "-v", "time" });
            using var r = new StreamReader(p.InputStream);
            var text = r.ReadToEnd();
            return text.Length > 400_000 ? text[^400_000..] : text;
        }
        catch (Exception e) { return "로그를 읽지 못함: " + e.Message; }
#else
        return "(안드로이드가 아니라 로그 없음)";
#endif
    }
}
