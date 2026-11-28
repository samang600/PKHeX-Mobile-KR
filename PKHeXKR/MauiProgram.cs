using CommunityToolkit.Maui;
namespace PKHeXKR;
public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<App>().UseMauiCommunityToolkit();
        return builder.Build();
    }
}
public class App : Application
{
    public App()
    {
        CrashLog.Install();                                // 갑자기 꺼질 때 원인 기록 (crash/)
        UserAppTheme = (AppTheme)Preferences.Get("theme_mode", 0);   // 0 자동, 1 라이트, 2 다크
        try { Environment.CurrentDirectory = FileSystem.AppDataDirectory; } catch { }   // SysBot.Base 로그(logs/) 쓰기 위치
        Loc.Install();                                     // 화면 번역 (데이터 언어가 영어·일본어일 때)
        AppState.InitLanguage();
    }
    protected override Window CreateWindow(IActivationState activationState)
    {
        var w = new Window(new MainPage()) { Title = "PKHeX 모바일" };
        w.Stopped += (_, _) => { LastSession.Save(); BlankBox.Save(); };       // 백그라운드로 갈 때
        w.Destroying += (_, _) => { LastSession.Save(); BlankBox.Save(); };    // 꺼질 때
        return w;
    }
}
