using PKHeX.Core;
using PKHeX.Core.Injection;
using PKHeX.Core.AutoMod;
namespace PKHeXKR;

/// <summary>앱 전역 상태: 세이브, 편집 중인 개체, 박스 위치, 라이브헥스 연결.</summary>
public static class AppState
{
    public static SaveFile Sav { get; private set; }
    public static PKM Pk { get; private set; }
    public static bool Dirty { get; private set; }
    public static int Box;
    public static bool PartyMode;
    public static (bool Party, int Box, int Index)? Source;   // 편집 중인 개체를 불러온 칸
    public static FilteredGameDataSource Src { get; private set; }
    /// <summary>
    /// 볼 목록. PKHeX는 소드실드 볼을 비스트볼(26)까지만 보여 주지만, GO 와일드 에어리어 출신(사파리볼 → HOME에서 스트레인지볼)은
    /// 소드실드로 옮겨도 스트레인지볼 값이 유지되고(게임 화면에선 몬스터볼로 보임) PKHeX 합법성 검사도 통과 → 소드실드에서도 스트레인지볼을 고를 수 있게 더함.
    /// </summary>
    public static IReadOnlyList<ComboItem> Balls
    {
        get
        {
            var b = Src.Balls;
            if (Sav is SAV8SWSH && !b.Any(x => x.Value == (int)Ball.Strange))
            {
                var st = GameInfo.Sources.BallDataSource.FirstOrDefault(x => x.Value == (int)Ball.Strange);
                if (st != null) return b.Append(st).ToList();
            }
            return b;
        }
    }
    public static PokeSysBotMini Remote;
    public static bool LiveConnected => Remote?.Connected == true && LiveSav == Sav;

    /// <summary>세이브(박스 등)를 바꾼 뒤 아직 내보내지 않았는지. 세이브를 열거나 내보내기·FTP 덮어쓰기에 성공하면 지움.</summary>
    public static bool SavDirty { get => savDirty || Sav?.State.Edited == true; private set { savDirty = value; if (!value && Sav != null) Sav.State.Edited = false; } }
    private static bool savDirty;
    public static void MarkSavDirty() => savDirty = true;
    public static void ClearSavDirty() => SavDirty = false;
    /// <summary>내보내지 않은 변경이 있는 세이브 수 (모든 인스턴스).</summary>
    public static int UnsavedCount()
    {
        if (Instances.Count == 0) return SavDirty ? 1 : 0;
        int n = 0;
        for (int i = 0; i < Instances.Count; i++)
            if (i == Active ? SavDirty : Instances[i].SavDirty || Instances[i].Sav.State.Edited) n++;
        return n;
    }

    public static event Action PkLoaded;
    public static event Action HistoryChanged;
    public abstract record Act;
    public sealed record PkAct(PKM Pk, bool Dirty, (bool, int, int)? Src) : Act;
    public sealed record SlotAct(bool Party, int Box, int Index, PKM Before, PKM After) : Act;
    public sealed record SwapAct(int BoxA, int IndexA, int BoxB, int IndexB) : Act;
    private static readonly Stack<Act> undo = new(), redo = new();
    private static DateTime lastEdit;
    public static bool CanUndo => undo.Count > 0;
    public static bool CanRedo => redo.Count > 0;
    private static void Push(Act a) { undo.Push(a); redo.Clear(); if (undo.Count > 100) { var keep = undo.Take(100).Reverse().ToList(); undo.Clear(); foreach (var k in keep) undo.Push(k); } HistoryChanged?.Invoke(); }
    /// <summary>편집 직전 상태 기록 (연속 입력은 1.5초 단위로 묶음).</summary>
    public static void Checkpoint(bool force = false)
    {
        if (!force && (DateTime.Now - lastEdit).TotalSeconds < 1.5 && undo.TryPeek(out var top) && top is PkAct) { lastEdit = DateTime.Now; return; }
        lastEdit = DateTime.Now;
        Push(new PkAct(Pk.Clone(), Dirty, Source));
    }
    public static void Undo() => Step(undo, redo);
    public static void Redo() => Step(redo, undo);
    private static void Step(Stack<Act> from, Stack<Act> to)
    {
        if (from.Count == 0) return;
        var a = from.Pop();
        if (a is PkAct p) { to.Push(new PkAct(Pk.Clone(), Dirty, Source)); Pk = p.Pk; Dirty = p.Dirty; Source = p.Src; lastEdit = default; PkLoaded?.Invoke(); }
        else if (a is SlotAct sa) { SetSlotRaw(sa.Party, sa.Box, sa.Index, from == undo ? sa.Before : sa.After, insert: sa.Party && from == undo && sa.After.Species == 0); to.Push(sa); MarkSavDirty(); BoxChanged?.Invoke(); }
        else if (a is SwapAct sw) { SwapRaw(sw.BoxA, sw.IndexA, sw.BoxB, sw.IndexB); to.Push(sw); MarkSavDirty(); BoxChanged?.Invoke(); }
        HistoryChanged?.Invoke();
    }
    private static PKM GetSlot(bool party, int box, int index) => party ? (index < Sav.PartyCount ? Sav.GetPartySlotAtIndex(index) : Sav.BlankPKM) : Sav.GetBoxSlotAtIndex(box, index);
    private static void SetSlotRaw(bool party, int box, int index, PKM p, bool insert = false)
    {
        if (ForSave(p) is not { } fit) return;
        p = fit;
        if (!party) { Sav.SetBoxSlotAtIndex(p, box, index); LiveSync(box, index); return; }
        if (p.Species == 0) { if (index < Sav.PartyCount) Sav.DeletePartySlot(index); return; }
        // 파티 '삭제'를 되돌릴 때: DeletePartySlot은 뒤 칸을 앞으로 당기므로, 되돌리기는 덮어쓰기가 아니라 '끼워 넣기'여야 함 (뒤 포켓몬이 지워지지 않게)
        int n = Sav.PartyCount; index = Math.Min(index, n);
        if (insert && index < n && n < 6 && Sav.GetPartySlotAtIndex(index).Species != 0)
        {
            for (int i = n; i > index; i--) Sav.SetPartySlotAtIndex(Sav.GetPartySlotAtIndex(i - 1), i);
        }
        Sav.SetPartySlotAtIndex(p, index);
    }    // 편집기 전체 다시 채우기
    public static event Action PkEdited;    // 요약·합법성 갱신
    public static event Action BoxChanged;  // 박스 다시 그리기
    public static event Action SaveChanged; // 세이브 교체

    public static readonly (string Code, string Name)[] Languages = [("ko", "한국어"), ("ja", "日本語"), ("en", "English"), ("zh-Hans", "简体中文")];
    public static string LangCode => Preferences.Get("data_lang", DeviceLang);
    /// <summary>언어를 고른 적이 없으면 기기 언어: 한국어·일본어는 그대로, 나머지는 영어.</summary>
    public static string DeviceLang
    {
        get
        {
            try
            {
                var c = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
                return c switch { "ko" => "ko", "ja" => "ja", "zh" => "zh-Hans", _ => "en" };
            }
            catch { return "ko"; }
        }
    }

    public static void InitLanguage()
    {
        GameInfo.CurrentLanguage = LangCode;
        GameInfo.Strings = GameInfo.GetStrings(LangCode);
        Lexicon.Language = LangCode;                  // 빠른 생성 사전(한·영·일)
        Loc.SetLanguage(LangCode);                    // 화면 번역
        EventData.LoadLocal();   // 자동 업데이트로 받아 둔 배포 데이터 등록
        GenHost.IsLegal = IsLegal;                    // 공통 생성 엔진: 앱 설정을 반영한 합법 판정
        GenHost.ExtraWindow = g => EventData.NewWindow(g);
        EncCond.Unlimited = Preferences.Get("enc_unlimited", false);
        SetSave(NewBlankSave(), notify: false);
        _ = LoadCardWindowsAsync();
    }

    // ===== 기본 트레이너(어버이)와 게임 =====
    public static string DefOT { get => Preferences.Get("def_ot", "PKHeX"); set => Preferences.Set("def_ot", value); }
    public static byte DefGender { get => (byte)Preferences.Get("def_gender", 0); set => Preferences.Set("def_gender", (int)value); }
    public static int DefTID { get => Preferences.Get("def_tid", 123456); set => Preferences.Set("def_tid", value); }
    public static int DefSID { get => Preferences.Get("def_sid", 1234); set => Preferences.Set("def_sid", value); }
    public static int DefLang { get => Preferences.Get("def_lang", DeviceLang switch { "ja" => (int)LanguageID.Japanese, "en" => (int)LanguageID.English, "zh-Hans" => (int)LanguageID.ChineseS, _ => (int)LanguageID.Korean }); set => Preferences.Set("def_lang", value); }
    public static GameVersion DefGame { get => (GameVersion)Preferences.Get("def_game", (int)GameVersion.ZA); set => Preferences.Set("def_game", (int)value); }

    public static readonly GameVersion[] Games = [GameVersion.ZA, GameVersion.SL, GameVersion.VL, GameVersion.PLA, GameVersion.BD, GameVersion.SP, GameVersion.SW, GameVersion.SH,
        GameVersion.GP, GameVersion.GE, GameVersion.US, GameVersion.UM, GameVersion.SN, GameVersion.MN, GameVersion.OR, GameVersion.AS, GameVersion.X, GameVersion.Y,
        GameVersion.B2, GameVersion.W2, GameVersion.B, GameVersion.W, GameVersion.HG, GameVersion.SS, GameVersion.Pt, GameVersion.D, GameVersion.P,
        GameVersion.E, GameVersion.FR, GameVersion.LG, GameVersion.R, GameVersion.S, GameVersion.C, GameVersion.GD, GameVersion.SI, GameVersion.YW, GameVersion.RD, GameVersion.BU];
    public static string GameName(GameVersion v) { var g = GameInfo.Strings.gamelist; return (int)v < g.Length && !string.IsNullOrEmpty(g[(int)v]) ? g[(int)v] : v.ToString(); }

    // 게임별 트레이너 저장 (없으면 공통 기본값)
    private static string K(string n, GameVersion v) => $"{n}_{v}";
    public static string OTFor(GameVersion v) => Preferences.Get(K("def_ot", v), DefOT);
    public static byte GenderFor(GameVersion v) => (byte)Preferences.Get(K("def_gender", v), (int)DefGender);
    public static int TIDFor(GameVersion v) => Preferences.Get(K("def_tid", v), DefTID);
    public static int SIDFor(GameVersion v) => Preferences.Get(K("def_sid", v), DefSID);
    public static int LangFor(GameVersion v) => Preferences.Get(K("def_lang", v), DefaultLang(v));
    /// <summary>게임에 실제로 있는 언어 중 기본값: 한국어판이 없으면 일본 전용판은 일본어, 나머지는 영어.</summary>
    public static int DefaultLang(GameVersion v)
    {
        bool noKorean = v is GameVersion.RD or GameVersion.GN or GameVersion.BU or GameVersion.YW or GameVersion.C
            or GameVersion.R or GameVersion.S or GameVersion.E or GameVersion.FR or GameVersion.LG or GameVersion.CXD;
        if (!noKorean) return DefLang;
        if (v is GameVersion.GN or GameVersion.BU) return (int)LanguageID.Japanese;   // 그린·블루는 일본판만
        return DefLang == (int)LanguageID.Korean ? (int)LanguageID.English : DefLang;
    }
    /// <summary>저장된 언어가 그 게임에 없는 언어면 바로잡음.</summary>
    private static int SafeLang(GameVersion v) { var l = LangFor(v); return l == (int)LanguageID.Korean && DefaultLang(v) != DefLang ? DefaultLang(v) : l; }
    public static void SetTrainerFor(GameVersion v, string ot, byte gender, int tid, int sid, int lang)
    {
        Preferences.Set(K("def_ot", v), ot); Preferences.Set(K("def_gender", v), (int)gender);
        Preferences.Set(K("def_tid", v), tid); Preferences.Set(K("def_sid", v), sid); Preferences.Set(K("def_lang", v), lang);
    }

    /// <summary>
    /// ALM(자동 합법화·리빙덱스 등)이 쓸 게임별 어버이 등록.
    /// ALM은 만드는 개체의 출신 게임에 등록된 트레이너가 없으면 "ALM"·영어로 만듦 → 모든 게임에 앱의 트레이너를 등록.
    /// 우선순위: 지금 세이브(같은 게임) → 게임별 트레이너 설정 → 같은 세대 세이브의 트레이너(예: 파이어레드 세이브에서 리프그린 출신) → 기본 트레이너 설정.
    /// </summary>
    public static void RegisterTrainers(SaveFile s) => GenTrainers.Register(s,
        v => Preferences.ContainsKey(K("def_ot", v)) ? new TrainerPref(OTFor(v), GenderFor(v), TIDFor(v), SIDFor(v), LangFor(v)) : null,
        v => new TrainerPref(OTFor(v), GenderFor(v), TIDFor(v), SIDFor(v), LangFor(v)),
        (v, l) => SafeLangFor(v, l));
    /// <summary>그 게임에 있는 언어로 (한국판이 없는 게임은 기본 언어 규칙).</summary>
    private static int SafeLangFor(GameVersion v, int l) => l == (int)LanguageID.Korean && DefaultLang(v) != DefLang ? DefaultLang(v) : l <= 0 ? DefaultLang(v) : l;

    /// <summary>
    /// 게임 세이브 파일로 내보낼 수 없는 빈 세이브인지. 소드실드·아르세우스·SV·Z-A의 빈 세이브는 PKHeX가 데이터 덩어리 형식 없이
    /// 만든 '편집용 임시 세이브'라, 파일로 쓰면 게임도 PKHeX도 읽지 못하는 파일이 됨 (10-31 사례: '지원하지 않는 파일').
    /// </summary>
    public static bool IsUnwritableBlank(SaveFile s) => s is ISCBlockArray a && a.AllBlocks.Count > 0 && a.AllBlocks.Any(b => b.Type == SCTypeCode.None);

    public static SaveFile NewBlankSave() => NewBlankSave(DefGame);
    public static SaveFile NewBlankSave(GameVersion v)
    {
        var s = BlankSaveFile.Get(v, OTFor(v), (LanguageID)SafeLang(v));
        ApplyTrainer(s);
        return s;
    }

    /// <summary>기본 트레이너 정보를 세이브에 적용 (7세대 이상은 6자리 TID/4자리 SID 표시 기준).</summary>
    public static void ApplyTrainer(SaveFile s)
    {
        var v = s.Version;
        // 게임마다 없는 항목이 있음 (1세대는 성별·SID 없음 등) → 항목별로 따로 시도해 하나가 실패해도 계속
        try { s.OT = OTFor(v); } catch { }
        if (s.Generation >= 2) try { s.Gender = GenderFor(v); } catch { }
        try { s.Language = SafeLang(v); } catch { }
        try
        {
            if (s.Generation >= 7) s.ID32 = (uint)(SIDFor(v) * 1_000_000L + TIDFor(v));
            else { s.TID16 = (ushort)Math.Min(TIDFor(v), 65535); if (s.Generation >= 3) s.SID16 = (ushort)Math.Min(SIDFor(v), 65535); }
        }
        catch { }
        if (s is IRegionOrigin r) { r.ConsoleRegion = 5; r.Country = 136; r.Region = 1; }   // 3DS: 한국 본체
    }

    public static void SetSave(SaveFile s, bool notify = true, bool keepLive = false)
    {
        Sav = s;
        Src = new FilteredGameDataSource(s, GameInfo.Sources, HaX);
        ParseSettings.InitFromSaveFileData(s); SwitchFrlg.Apply(s);
        // 홈 트래커 없음: 소드실드에서만 검사 생략(주의 수준), 그 외 게임은 불법
        ParseSettings.Settings.HOMETransfer.HOMETransferTrackerNotPresent = TrackerSeverity(s);
        if (!HandlerCheck) ParseSettings.ClearActiveTrainer();
        ClearLegalCache();
        // ALM(자동 합법화) 설정: 세이브 트레이너 기준, 실패 시 장난 개체(이스터에그) 끔
        APILegality.AllowTrainerOverride = true; APILegality.SetMatchingBalls = true; APILegality.ForceSpecifiedBall = true;
        APILegality.SetAllLegalRibbons = false; APILegality.Timeout = 45; Legalizer.EnableEasterEggs = false;
        RegisterTrainers(s);
        Box = Math.Clamp(s.CurrentBox, 0, Math.Max(0, s.BoxCount - 1));
        PartyMode = false;
        Pk = string.IsNullOrEmpty(s.Metadata.FileName) ? Placeholder(s) : s.BlankPKM; Dirty = false; Source = null; undo.Clear(); redo.Clear(); HistoryChanged?.Invoke();
        // 세이브를 바꾸면 연결 해제 (백그라운드). 새 인스턴스를 추가할 때는 연결된 인스턴스가 그대로 남으므로 끊지 않음
        if (Remote != null && !keepLive) { var r = Remote; Remote = null; LiveSav = null; _ = Task.Run(() => { try { r.com.Disconnect(); } catch { } }); }
        ClearSavDirty();
        if (notify) { SaveChanged?.Invoke(); PkLoaded?.Invoke(); BoxChanged?.Invoke(); }
    }

    /// <summary>편집기로 불러오기. 지금 세이브 형식으로 바꿀 수 없는 포켓몬(예: 스칼렛·바이올렛 세이브에 아르세우스에만 있는 종)은
    /// 불러오지 않음 — 형식이 다른 데이터가 박스에 들어가면 저장·박스 그리기가 멈췄음.</summary>
    public static bool Load(PKM p, (bool, int, int)? source = null)
    {
        var conv = p.GetType() == Sav.PKMType ? p : EntityConverter.ConvertToType(p, Sav.PKMType, out _);
        if (conv == null) { Note.Show($"{ContextName(p.Context)} 포켓몬은 지금 세이브({ContextName(Sav.Context)})로 바꿀 수 없어 불러오지 않았습니다"); return false; }
        if (Pk != null && Pk.Species != 0) Checkpoint(force: true);
        Source = source;
        Pk = conv.Clone();
        Dirty = false;
        PkLoaded?.Invoke();
        return true;
    }

    /// <summary>게임(형식) 이름</summary>
    public static string ContextName(EntityContext c) => c switch
    {
        EntityContext.Gen1 => "1세대", EntityContext.Gen2 => "2세대", EntityContext.Gen3 => "3세대", EntityContext.Gen4 => "4세대",
        EntityContext.Gen5 => "5세대", EntityContext.Gen6 => "6세대", EntityContext.Gen7 => "7세대(썬문·울트라썬문)", EntityContext.Gen7b => "레츠고",
        EntityContext.Gen8 => "소드·실드", EntityContext.Gen8a => "레전드 아르세우스", EntityContext.Gen8b => "BDSP",
        EntityContext.Gen9 => "스칼렛·바이올렛", EntityContext.Gen9a => "레전드 Z-A", _ => c.ToString(),
    };

    /// <summary>세이브 형식에 맞춘 사본, 못 바꾸면 null (형식이 다른 데이터를 세이브에 쓰지 않게)</summary>
    public static PKM ForSave(PKM p) => p.GetType() == Sav.PKMType ? p : EntityConverter.ConvertToType(p, Sav.PKMType, out _);

    /// <summary>세이브의 이름은 그대로 두고 ALM 트레이너·합법성 기준만 갱신.</summary>
    public static void ReapplyTrainerKeepOT()
    {
        ClearLegalCache();
        ParseSettings.InitFromSaveFileData(Sav); SwitchFrlg.Apply(Sav);
        if (!HandlerCheck) ParseSettings.ClearActiveTrainer();
        RegisterTrainers(Sav);
        SaveChanged?.Invoke();
    }
    public static void ReapplyTrainer()
    {
        ClearLegalCache();
        ApplyTrainer(Sav);
        ParseSettings.InitFromSaveFileData(Sav); SwitchFrlg.Apply(Sav);
        if (!HandlerCheck) ParseSettings.ClearActiveTrainer();
        RegisterTrainers(Sav);
        SaveChanged?.Invoke();
    }

    /// <summary>박스 칸끼리 옮기기: 대상 칸에 포켓몬이 있으면 서로 자리 바꿈.</summary>
    public static void MoveSlot(int boxA, int indexA, int boxB, int indexB)
    {
        if (boxA == boxB && indexA == indexB) return;
        SwapRaw(boxA, indexA, boxB, indexB);
        Push(new SwapAct(boxA, indexA, boxB, indexB)); MarkSavDirty();
        if (Source is { Party: false } src)
        {
            if (src.Box == boxA && src.Index == indexA) Source = (false, boxB, indexB);
            else if (src.Box == boxB && src.Index == indexB) Source = (false, boxA, indexA);
        }
        BoxChanged?.Invoke();
    }
    private static void SwapRaw(int boxA, int indexA, int boxB, int indexB)
    {
        var a = Sav.GetBoxSlotAtIndex(boxA, indexA); var b = Sav.GetBoxSlotAtIndex(boxB, indexB);
        Sav.SetBoxSlotAtIndex(b, boxA, indexA); Sav.SetBoxSlotAtIndex(a, boxB, indexB);
        LiveSync(boxA, indexA); LiveSync(boxB, indexB);   // 화면에 없는 박스도 (안 쓰면 그 박스를 열 때 게임 쪽 값으로 다시 읽혀 옮긴 것이 사라짐)
    }
    /// <summary>요약 카드 등에서 바꾼 값을 편집 탭에도 반영.</summary>
    public static void ReloadEditors() => PkLoaded?.Invoke();

    // ===== 여러 인스턴스 (세이브 여러 개를 동시에 열어 오가며 편집) =====
    public sealed class Instance
    {
        public SaveFile Sav; public FilteredGameDataSource Src; public PKM Pk; public bool Dirty; public int Box; public bool PartyMode; public bool SavDirty;
        public (bool, int, int)? Source; public Act[] Undo = []; public Act[] Redo = [];
        public string Title => $"{GameName(Sav.Version)} · {Sav.OT}" + (string.IsNullOrEmpty(Sav.Metadata.FileName) ? "" : $" · {Sav.Metadata.FileName}");
    }
    public static readonly List<Instance> Instances = [];
    public static int Active;
    public static SaveFile LiveSav;              // 라이브헥스는 한 번에 한 인스턴스(세이브)만
    public static PKM Clipboard;                 // 인스턴스 간 복사·붙여넣기

    private static Instance Snapshot() => new() { Sav = Sav, Src = Src, Pk = Pk, Dirty = Dirty, Box = Box, PartyMode = PartyMode, SavDirty = savDirty, Source = Source, Undo = undo.Reverse().ToArray(), Redo = redo.Reverse().ToArray() };
    private static void Restore(Instance i)
    {
        Sav = i.Sav; Src = new FilteredGameDataSource(i.Sav, GameInfo.Sources, HaX); Pk = i.Pk; Dirty = i.Dirty; Box = i.Box; PartyMode = i.PartyMode; Source = i.Source; savDirty = i.SavDirty;   // PKHaX·언어가 바뀌었을 수 있어 목록은 새로
        undo.Clear(); foreach (var a in i.Undo) undo.Push(a); redo.Clear(); foreach (var a in i.Redo) redo.Push(a);
        ApplyParse();   // 세이브 주인 대조·핸들러 검사 끔 등 합법성 옵션을 이 세이브에도 적용 (예전엔 빠져서 불러오면 어버이 관련 불법이 뜸)
        RegisterTrainers(Sav);
        SaveChanged?.Invoke(); PkLoaded?.Invoke(); BoxChanged?.Invoke(); HistoryChanged?.Invoke();
    }
    public static void SaveActive() { if (Instances.Count == 0) Instances.Add(Snapshot()); else Instances[Active] = Snapshot(); }
    public static void SwitchTo(int index)
    {
        if (index < 0 || index >= Instances.Count || index == Active) return;
        SaveActive(); Active = index; Restore(Instances[index]);
    }
    /// <summary>새 인스턴스를 만들고 그 인스턴스로 전환.</summary>
    public static void AddInstance(SaveFile s)
    {
        SaveActive();
        Instances.Add(null); Active = Instances.Count - 1;
        SetSave(s, keepLive: true);
        Instances[Active] = Snapshot();
    }
    public static void CloseInstance(int index)
    {
        if (Instances.Count <= 1) return;
        SaveActive();
        if (Instances[index].Sav == LiveSav) MarkLiveLost();   // 연결도 정리 (Remote가 남아 다른 인스턴스에서 연결된 것처럼 보이지 않게)
        Instances.RemoveAt(index);
        Active = Math.Min(Active > index ? Active - 1 : Active, Instances.Count - 1);
        Restore(Instances[Active]);
    }
    /// <summary>다른 인스턴스의 편집기로 보내기 (대상 게임 형식으로 변환).</summary>
    public static bool SendTo(int index, PKM p)
    {
        if (index < 0 || index >= Instances.Count || index == Active) return false;
        SaveActive();
        var t = Instances[index];
        var conv = p.GetType() == t.Sav.PKMType ? p.Clone() : EntityConverter.ConvertToType(p, t.Sav.PKMType, out _);
        if (conv == null) return false;
        t.Undo = [.. t.Undo, new PkAct(t.Pk.Clone(), t.Dirty, t.Source)]; t.Redo = [];
        t.Pk = conv; t.Dirty = true; t.Source = null;
        return true;
    }

    /// <summary>저장된 정보가 없을 때 편집기에 넣는 빈 피카츄 (PKHeX 기본 템플릿 + 세이브 트레이너).</summary>
    public static PKM Placeholder(SaveFile s)
    {
        var p = s.BlankPKM;
        try
        {
            EntityTemplates.TemplateFields(p, s);
            // 이름·언어는 데이터 언어로 (한국어판이 없는 게임은 그 게임의 기본 언어)
            var dl = LangCode switch { "ja" => (int)LanguageID.Japanese, "en" => (int)LanguageID.English, "fr" => (int)LanguageID.French, "it" => (int)LanguageID.Italian,
                "de" => (int)LanguageID.German, "es" => (int)LanguageID.Spanish, "zh-Hans" => (int)LanguageID.ChineseS, "zh-Hant" => (int)LanguageID.ChineseT, _ => (int)LanguageID.Korean };
            try { p.Language = (byte)SafeLangFor(s.Version, dl); } catch { }
            if (s.Personal.IsSpeciesInGame((ushort)PKHeX.Core.Species.Pikachu)) p.Species = (ushort)PKHeX.Core.Species.Pikachu;
            p.Form = 0; p.SetGender(p.GetSaneGender());
            if (p.Format >= 3) p.RefreshAbility(0);
            p.Nickname = PKHeX.Core.SpeciesName.GetSpeciesNameGeneration(p.Species, p.Language, p.Format); p.IsNicknamed = false;
            p.RefreshChecksum();
        }
        catch { }
        placeholder = p;
        return p;
    }
    private static PKM placeholder;
    /// <summary>편집기에 손대지 않은 기본 피카츄만 있는지</summary>
    public static bool PkIsUntouchedPlaceholder => ReferenceEquals(Pk, placeholder) && !Dirty;

    // ===== 배포 기간: 공통 엔진(GenHost)으로 =====
    public static async Task LoadCardWindowsAsync()
    {
        try { await using var st = await FileSystem.OpenAppPackageFileAsync("card_windows.json"); GenHost.LoadCardWindows(st); } catch { }
    }
    public static void FixEventDate(PKM p) => GenHost.FixEventDate(p);
    public static DateOnly? DistributionDate(MysteryGift g, int lang) => GenHost.DistributionDate(g, lang);

    // ===== 교환 상대 정보 (SysBot.NET 포인터 기준) =====
    public record Partner(string OT, uint ID32, bool SixDigit, byte Gender, int Lang);
    public static Partner LastPartner;
    private static string Ptr(params long[] p)   // SysBot 포인터 목록 → Injection 포인터 문자열
    {
        var str = $"main+{p[0]:X}";
        for (int i = 1; i < p.Length; i++) str = $"[{str}]+{p[i]:X}";
        return str;
    }
    public static Partner ReadTradePartner()
    {
        if (!LiveConnected || Remote.com is not ICommunicatorNX nx) return null;
        byte[] Read(string ptr, int len) { var ofs = nx.GetPointerAddress(ptr); return ofs == 0 ? null : Remote.com.ReadBytes(ofs, len).ToArray(); }
        try
        {
            switch (Sav)
            {
                case SAV9SV:
                {
                    Partner Parse(byte[] d) => d == null ? null : new Partner(StringConverter8.GetString(d.AsSpan(8, 24)), BitConverter.ToUInt32(d, 0), true, d[5], d[6]);
                    var a = Parse(Read(Ptr(0x473A110, 0x48, 0xB0, 0x0), 0x30));
                    if (a != null && !(a.OT == Sav.OT && a.ID32 == Sav.ID32) && a.OT.Length > 0) return LastPartner = a;
                    var b = Parse(Read(Ptr(0x473A110, 0x48, 0xE0, 0x0), 0x30));
                    return b != null && b.OT.Length > 0 ? LastPartner = b : null;
                }
                case SAV9ZA:
                {
                    var baseOfs = nx.GetPointerAddress(Ptr(0x40FC3D8, 0x1D8, 0x30, 0xA0, 0x0));
                    if (baseOfs == 0) return null;
                    foreach (var shift in new ulong[] { 0x74, 0x74 + 0x598 })
                    {
                        var d = Remote.com.ReadBytes(baseOfs + shift, 34).ToArray();
                        var name = StringConverter8.GetString(d.AsSpan(8, 26));
                        if (name.Length > 0) return LastPartner = new Partner(name, BitConverter.ToUInt32(d, 0), true, Sav.Gender, Sav.Language);
                    }
                    return null;
                }
                case SAV8SWSH:
                {
                    var name = StringConverter8.GetString(Remote.com.ReadBytes(0xAF28384C, 0x1A).ToArray());
                    var id = BitConverter.ToUInt32(Remote.com.ReadBytes(0xAF28384C - 0x8, 4).ToArray(), 0);
                    return name.Length > 0 ? LastPartner = new Partner(name, id, false, Sav.Gender, Sav.Language) : null;
                }
            }
        }
        catch { }
        return null;
    }

    public static void Edited() { Dirty = true; PkEdited?.Invoke(); }
    public static void RefreshSummary() => PkEdited?.Invoke();
    public static void NotifyBox() => BoxChanged?.Invoke();

    public static PKM[] CurrentSlots()
        => PartyMode ? Enumerable.Range(0, 6).Select(i => i < Sav.PartyCount ? Sav.GetPartySlotAtIndex(i) : Sav.BlankPKM).ToArray()
                     : Sav.GetBoxData(Box);

    public static void WriteSlot(int index, PKM p)
    {
        if (ForSave(p) is not { } fit) { Note.Show($"{ContextName(p.Context)} 포켓몬은 이 세이브에 넣을 수 없습니다"); return; }
        p = fit;
        if (PartyMode) index = Math.Min(index, Sav.PartyCount);   // 빈 칸을 건너뛰어 넣으면 실제로 들어가는 칸(맨 뒤)을 기록 (되돌리기·'원래 자리' 기준)
        Push(new SlotAct(PartyMode, Box, index, GetSlot(PartyMode, Box, index).Clone(), p.Clone()));
        if (PartyMode) Sav.SetPartySlotAtIndex(p, index);
        else
        {
            Sav.SetBoxSlotAtIndex(p, Box, index);
            LiveSync(Box, index);   // 라이브헥스: 게임에도 바로 기록
        }
        Dirty = false; Source = (PartyMode, Box, index); MarkSavDirty();
        BoxChanged?.Invoke();
    }

    /// <summary>박스 빈 칸에 넣기 (HOME·즐겨찾기·배포 카드·쇼다운 팀 등): 되돌리기 기록 + 라이브헥스 + 박스 갱신.</summary>
    public static bool PutSlot(int box, int index, PKM p, bool notify = true)
    {
        if (ForSave(p) is not { } fit) { Note.Show($"{ContextName(p.Context)} 포켓몬은 이 세이브에 넣을 수 없습니다"); return false; }
        Push(new SlotAct(false, box, index, Sav.GetBoxSlotAtIndex(box, index).Clone(), fit.Clone()));
        Sav.SetBoxSlotAtIndex(fit, box, index);
        LiveSync(box, index);
        MarkSavDirty();
        if (notify) BoxChanged?.Invoke();
        return true;
    }

    public static void DeleteSlot(int index)
    {
        Push(new SlotAct(PartyMode, Box, index, GetSlot(PartyMode, Box, index).Clone(), Sav.BlankPKM));
        if (PartyMode) { if (index < Sav.PartyCount) Sav.DeletePartySlot(index); }
        else { Sav.SetBoxSlotAtIndex(Sav.BlankPKM, Box, index); LiveSync(Box, index); }
        MarkSavDirty();
        BoxChanged?.Invoke();
    }

    /// <summary>
    /// 라이브헥스: 세이브의 박스 칸을 게임 메모리에 그대로 기록.
    /// 게임마다 메모리의 칸 크기가 다름 → 박스 형식(3DS·PLA·3세대: 보관 크기) / 파티 형식(스위치 대부분)을 ALM 라이브헥스와 같은 규칙으로 고름.
    /// (이전: 항상 파티 크기로 써서, 칸이 더 작은 게임(스위치판 FRLG 80바이트, 3DS 232바이트 등)은 다음 칸 앞부분을 덮어써 불량알이 생김)
    /// </summary>
    public static byte[] LiveSlotBytes(PKM p)
    {
        var v = Remote.Version;
        var q = p.Clone();
        try { Sav.AdaptToSaveFile(q); } catch { }
        bool za = v >= PKHeX.Core.Injection.LiveHeXVersion.ZA_v101 && v <= PKHeX.Core.Injection.LiveHeXVersion.ZA_v202;
        byte[] data;
        if (PKHeX.Core.Injection.RamOffsets.WriteBoxData(v)) { data = new byte[Sav.SIZE_STORED]; q.WriteEncryptedDataStored(data); }
        else
        {
            q.ResetPartyStats();
            data = new byte[za ? 345 : Sav.SIZE_PARTY];
            q.WriteEncryptedDataParty(data);
            if (za && q.Species != 0) data[344] = 1;
        }
        return data;
    }
    /// <summary>
    /// 여러 칸을 한꺼번에 바꾼 뒤(옮기기·삭제·채우기·비우기·정렬·박스 데이터 넣기): 되돌리기 기록은 더 이상 맞지 않으므로 비우고,
    /// 라이브헥스가 연결돼 있으면 바뀐 칸을 게임에도 씀 (안 쓰면 박스를 넘길 때 게임 쪽 값으로 다시 읽혀 바뀐 것이 사라짐).
    /// boxes: 통째로 다시 쓸 박스 (null이면 slots만). 게임에 쓰는 동안 화면이 멈추지 않게 통신은 백그라운드에서.
    /// </summary>
    public static async Task AfterBulk(IEnumerable<(int Box, int Index)> slots = null, IEnumerable<int> boxes = null)
    {
        undo.Clear(); redo.Clear(); HistoryChanged?.Invoke();
        MarkSavDirty();
        if (!LiveConnected) return;
        var slotList = slots?.ToList() ?? []; var boxList = boxes?.ToList() ?? [];
        if (slotList.Count == 0 && boxList.Count == 0) return;
        using var bg = BgTask.Begin("라이브헥스 쓰기");
        if (boxList.Count > 1 || slotList.Count > 8) Note.Show("게임에 쓰는 중…");
        await Task.Run(() =>
        {
            var set = new HashSet<(int, int)>(slotList);
            for (int k = 0; k < boxList.Count && LiveConnected; k++)
            {
                var b = boxList[k]; bg.Report($"{k + 1}/{boxList.Count}", k + 1, boxList.Count);
                if (LiveSyncBox(b)) continue; for (int i = 0; i < Sav.BoxSlotCount; i++) set.Add((b, i));
            }
            // 한 박스의 칸이 많이 바뀌었으면 박스를 통째로 (명령 1번), 아니면 칸마다
            foreach (var g in set.GroupBy(x => x.Item1).ToList())
                if (g.Count() >= 8 && LiveSyncBox(g.Key)) foreach (var x in g) set.Remove(x);
            foreach (var (b, i) in set) { LiveSync(b, i); if (!LiveConnected) break; }
        });
    }

    /// <summary>
    /// 라이브헥스: 박스 하나를 통째로 게임에 씀 (sys-botbase 명령 1번 — 칸마다 쓰면 30번). 메모리 칸 사이에 빈틈이 있거나(gap) 칸 크기가
    /// 메모리와 다른 게임(Z-A 등)·레츠고는 칸 단위로. 반환: 통째로 썼는지.
    /// </summary>
    public static bool LiveSyncBox(int box)
    {
        if (!LiveConnected) return false;
        try
        {
            var v = Remote.Version;
            if (Remote.Injector is PKHeX.Core.Injection.LPLGPE) return false;
            bool za = v >= PKHeX.Core.Injection.LiveHeXVersion.ZA_v101 && v <= PKHeX.Core.Injection.LiveHeXVersion.ZA_v202;
            int slot = PKHeX.Core.Injection.RamOffsets.GetSlotSize(v), gap = PKHeX.Core.Injection.RamOffsets.GetGapSize(v);
            if (za || gap != 0) return false;
            var data = new byte[slot * Sav.BoxSlotCount];
            for (int i = 0; i < Sav.BoxSlotCount; i++)
            {
                var d = LiveSlotBytes(Sav.GetBoxSlotAtIndex(box, i));
                if (d.Length != slot) return false;   // 칸 크기가 메모리와 다르면 칸 단위로
                d.CopyTo(data, i * slot);
            }
            lock (LiveLock) Remote.SendBox(data, box);
            return true;
        }
        catch { MarkLiveLost(); return false; }
    }
    public static void LiveSync(int box, int index)
    {
        if (!LiveConnected) return;
        try
        {
            var data = LiveSlotBytes(Sav.GetBoxSlotAtIndex(box, index));
            var expect = PKHeX.Core.Injection.RamOffsets.GetSlotSize(Remote.Version);
            if (data.Length > expect && !(Remote.Version >= PKHeX.Core.Injection.LiveHeXVersion.ZA_v101 && Remote.Version <= PKHeX.Core.Injection.LiveHeXVersion.ZA_v202)) data = data[..expect];   // 칸 크기를 넘겨 다음 칸을 덮어쓰지 않게
            if (Remote.Injector is PKHeX.Core.Injection.LPLGPE)
            {
                // 레츠고: 게임이 박스를 여러 사본으로 관리하고 일부 사본은 실행마다 위치가 바뀌어, 메모리에 써도 게임에 반영되지 않음 → 쓰지 않고 안내
                LiveWriteWarn?.Invoke("레츠고는 라이브헥스로 쓴 내용이 게임에 반영되지 않습니다 · 앱 세이브에만 저장했으니 세이브 파일로 편집해 주세요");
                return;
            }
            lock (LiveLock) Remote.SendSlot(data, box, index);
        }
        catch { MarkLiveLost(); }
    }

    /// <summary>
    /// 불량알(손상된 개체): 데이터는 있는데 체크섬이 맞지 않거나 게임이 불량알로 표시한 칸.
    /// PKHeX는 종 번호 0(빈 칸)처럼 읽는 경우가 많아 앱에서 보이지 않았음.
    /// </summary>
    public static bool IsBadEgg(PKM p)
    {
        try
        {
            if (p is PK3 { FlagIsBadEgg: true }) return true;
            if (p.Format is < 3 or > 5 || p.ChecksumValid) return false;   // 빈 칸이 0으로 채워지는 3~5세대만 (다른 세대는 빈 칸 형식이 달라 오판 방지)
            var b = new byte[p.SIZE_STORED]; p.WriteDecryptedDataStored(b);
            return b.AsSpan().ContainsAnyExcept((byte)0);
        }
        catch { return false; }
    }

    public static string BoxName(int b)
    {
        try
        {
            if (Sav is IBoxDetailName n)
            {
                var s = n.GetBoxName(b);
                // 빈 세이브·4세대 일부는 박스 이름이 초기화되지 않아(0xFFFF 등) 깨진 글자로 보임 → 기본 이름
                bool broken = s.Any(c => c is '\uFFFF' or '\uFFFD' || char.IsControl(c) || char.IsSurrogate(c) || c is >= '\uE000' and <= '\uF8FF');
                if (!string.IsNullOrWhiteSpace(s) && !broken) return s;
            }
        }
        catch { }
        return $"박스 {b + 1}";
    }

    // ===== 스프라이트 =====
    public static string Sprite(ushort species, byte form, bool shiny)
    {
        if (species == 0) return null;
        var s = shiny ? "s" : "";
        var withForm = $"b_{species}_{form}{s}";
        if (SpriteIndex.Names.Contains($"b_{species}_{form}_0{s}")) withForm = $"b_{species}_{form}_0{s}";   // 마휘핑: 크림_장식 (장식 정보가 없으면 첫 장식)
        if (SpriteIndex.Names.Contains(withForm)) return withForm + ".png";
        if (form > 0 && SpriteIndex.Names.Contains(withForm)) return withForm + ".png";
        var baseName = $"b_{species}{s}";
        if (SpriteIndex.Names.Contains(baseName)) return baseName + ".png";
        // 9세대 등 박스 스프라이트가 없는 종은 SV 아이콘(a_)으로 (이로치 색 없음 → 별 표시로 구분)
        var a = $"a_{species}_{form}";
        if (form > 0 && SpriteIndex.Names.Contains(a)) return a + ".png";
        if (SpriteIndex.Names.Contains($"a_{species}")) return $"a_{species}.png";
        return shiny ? Sprite(species, form, false) : null;
    }
    public static string Sprite(PKM p)
    {
        if (p.Species == 0) return null;
        if (p.IsEgg) return "a_egg.png";   // b_0은 빈 그림이라 알이 안 보였음
        if (p.Species == (ushort)PKHeX.Core.Species.Alcremie && p is IFormArgument fa)   // 마휘핑: 크림(폼)과 장식(폼 인수)별 아이콘
        {
            var n = $"b_869_{p.Form}_{Math.Min(fa.FormArgument, 6u)}{(p.IsShiny ? "s" : "")}";
            if (SpriteIndex.Names.Contains(n)) return n + ".png";
        }
        return Sprite(p.Species, p.Form, p.IsShiny);
    }
    public static string ItemSprite(int item)
    {
        if (item <= 0) return null;
        bool art = Sav is SAV9SV or SAV9ZA;   // SV·Z-A는 아트워크 도구 이미지(새 도구 포함), 그 외는 기존 도구 이미지 우선
        string a = $"aitem_{item}", b = $"bitem_{item}";
        if (art && SpriteIndex.Names.Contains(a)) return a + ".png";
        if (SpriteIndex.Names.Contains(b)) return b + ".png";
        if (SpriteIndex.Names.Contains(a)) return a + ".png";
        if (Sav.Generation >= 4)   // 기술머신·기술레코드는 PKHeX처럼 그림 하나를 같이 씀
            switch (HeldItemLumpUtil.GetIsLump(item, Sav.Context))
            {
                case HeldItemLumpImage.TechnicalMachine: return art ? "aitem_tm.png" : "bitem_tm.png";
                case HeldItemLumpImage.TechnicalRecord: return "bitem_tr.png";
            }
        return null;
    }
    public static string BallSprite(int ball) => ball > 0 ? $"ball{ball}.png" : null;

    /// <summary>PKHaX 모드: 기술·특성·도구 등을 제한 없이 고르고, 합법성 검사를 하지 않음.</summary>
    public static bool HaX { get; private set; } = Preferences.Get("hax", false);
    public static void SetHaX(bool on)
    {
        HaX = on; Preferences.Set("hax", on); ClearLegalCache();
        Src = new FilteredGameDataSource(Sav, GameInfo.Sources, on);
        PkLoaded?.Invoke(); BoxChanged?.Invoke(); SaveChanged?.Invoke();
    }
    // 합법성 캐시: 개체 데이터(해시)가 같으면 재검사하지 않음. 세이브·트레이너·게임·PKHaX·HOME 설정이 바뀌면 비움.
    private static readonly Dictionary<ulong, bool> legalCache = new();
    private static readonly object legalLock = new();
    /// <summary>켜면 교환받은 개체의 현재 트레이너 이름·성별을 세이브 주인과 대조. 기본 꺼짐.</summary>
    public static bool HandlerCheck { get => Preferences.Get("handler_check", false); set { Preferences.Set("handler_check", value); ApplyParse(); } }
    /// <summary>홈 트래커 없음 검사: 소드실드 / 다른 게임 따로.</summary>
    public static bool TrackerCheckSWSH { get => Preferences.Get("trk_swsh", false); set { Preferences.Set("trk_swsh", value); ApplyParse(); } }
    public static bool TrackerCheckOther { get => Preferences.Get("trk_other", true); set { Preferences.Set("trk_other", value); ApplyParse(); } }
    public static Severity TrackerSeverity(SaveFile s) => (s is SAV8SWSH ? TrackerCheckSWSH : TrackerCheckOther) ? Severity.Invalid : Severity.Fishy;
    /// <summary>"현재 트레이너는 어버이가 될 수 없습니다"(전송 개체의 현재 트레이너 표시) 검사. 기본 꺼짐.</summary>
    public static bool HTFlagCheck { get => Preferences.Get("htflag_check", false); set { Preferences.Set("htflag_check", value); ClearLegalCache(); } }
    /// <summary>끈 검사 항목만 불법 사유이면 합법으로 봄.</summary>
    public static bool EffectiveValid(LegalityAnalysis la)
    {
        if (la.Valid) return true;
        // 기술·떠올리기 기술 판정은 la.Results가 아니라 la.Info.Moves/Relearn에 따로 있음 → 하나라도 불법이면 꺼 둔 검사와 무관하게 불법
        if (!MovesOk(la)) return false;
        var bad = la.Results.Where(r => r.Judgement == Severity.Invalid).ToList();
        if (!HTFlagCheck) bad = bad.Where(r => r.Result != LegalityCheckResultCode.TransferHandlerFlagRequired).ToList();
        // 어버이(현재 트레이너) 검사를 끈 경우: 현재 트레이너 이름 흔적(쓰레기 바이트) 판정도 무시 (교환으로 받은 알 등)
        if (!HandlerCheck) bad = bad.Where(r => !(r.Identifier == CheckIdentifier.Handler && r.Result is LegalityCheckResultCode.TrashBytesExpected or LegalityCheckResultCode.TrashBytesShouldBeEmpty)).ToList();
        if (bad.Count == 0) return true;
        // 리본만 문제: 진화 전 포켓몬이 받을 수 있는 리본이면 허용 (예: BDSP 리본을 단 이브이 → BDSP에 없는 님피아로 진화)
        if (bad.All(r => r.Identifier == CheckIdentifier.Ribbon) && RibbonOkViaPreEvo(la)) return true;
        // 배포 기간 밖: 자동 업데이트로 받은 새 배포 카드는 앱의 PKHeX.Core에 기간 정보가 없음 → 받아 둔 최신 기간표로 판단
        if (bad.All(r => r.Result == LegalityCheckResultCode.DateOutsideDistributionWindow) && la.EncounterMatch is MysteryGift g && EntityOf(la) is { } ent && EventData.DateOkByNewWindow(g, ent)) return true;
        return false;
    }
    public static bool MovesOk(LegalityAnalysis la)
    {
        try { return MoveResult.AllValid(la.Info.Moves) && MoveResult.AllValid(la.Info.Relearn); } catch { return false; }
    }
    private static PKM EntityOf(LegalityAnalysis la)
    {
        try { return typeof(LegalityAnalysis).GetField("Entity", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)?.GetValue(la) as PKM; } catch { return null; }
    }
    private static bool RibbonOkViaPreEvo(LegalityAnalysis la)
    {
        try
        {
            var pk = typeof(LegalityAnalysis).GetField("Entity", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)?.GetValue(la) as PKM;
            if (pk == null) return false;
            foreach (var s in Family(pk.Species).Where(x => x != pk.Species && x < pk.Species + 0x7FFF))
            {
                var c = pk.Clone(); c.Species = s; c.Form = 0; c.RefreshChecksum();
                var lc = Analyze(c, out _);
                if (!lc.Results.Any(r => r.Judgement == Severity.Invalid && r.Identifier == CheckIdentifier.Ribbon)) return true;
            }
        }
        catch { }
        return false;
    }

    /// <summary>같은 진화 계열 (알에서 나오는 종이 같은 포켓몬).</summary>
    public static HashSet<ushort> Family(ushort species)
    {
        var set = new HashSet<ushort> { species };
        try
        {
            ushort Hatch(ushort s) { var pi = Sav.Personal.GetFormEntry(s, 0); var v = pi.GetType().GetProperty("HatchSpecies")?.GetValue(pi); return v is ushort u && u != 0 ? u : s; }
            var root = Hatch(species);
            for (ushort s = 1; s <= Sav.MaxSpeciesID; s++) if (Hatch(s) == root) set.Add(s);
        }
        catch { }
        return set;
    }

    /// <summary>쓰레기 바이트 지우기 (이름은 그대로).</summary>
    /// <summary>
    /// Z-A: 레벨이 바뀌면 그 레벨까지 배우는 기술의 기술플러스를 맞춤.
    /// 레벨이 오르면 기존에 켜 둔 것(기술머신 등)은 유지하고 새로 배운 것만 추가, 내려가면 그 레벨 기준으로 다시 맞춤.
    /// </summary>
    public static void SyncPlusForLevel(PKM p, int oldLevel)
    {
        try
        {
            if (p is not PA9 || p is not IPlusRecord pr || p.PersonalInfo is not IPermitPlus pp || p.Species == 0) return;
            var old = Enumerable.Range(0, pp.PlusCountTotal).Select(pr.GetMovePlusFlag).ToArray();
            pr.SetPlusFlags(p, pp, PlusRecordApplicatorOption.LegalCurrent);
            if (p.CurrentLevel >= oldLevel)
                for (int i = 0; i < old.Length; i++) if (old[i]) pr.SetMovePlusFlag(i, true);
            p.RefreshChecksum();
        }
        catch { }
    }

    public static void ClearNickTrash(PKM p) => GenHost.ClearNickTrash(p);
    public static void ClearOTTrash(PKM p) => GenHost.ClearOTTrash(p);

    public static void ApplyParse()
    {
        if (Sav == null) return;
        ParseSettings.InitFromSaveFileData(Sav); SwitchFrlg.Apply(Sav);
        ParseSettings.Settings.HOMETransfer.HOMETransferTrackerNotPresent = TrackerSeverity(Sav);
        if (!HandlerCheck) ParseSettings.ClearActiveTrainer();   // "현재 트레이너 이름이 예상치와 일치하지 않습니다" 검사 생략
        ClearLegalCache();
    }
    public static readonly object LiveLock = new();
    public static event Action LiveLost;
    /// <summary>라이브헥스 통신이 실패했을 때: 연결을 정리하고 버튼 표시를 되돌림 (주기적 감시 대신 실패 시점에만).</summary>
    public static void MarkLiveLost()
    {
        var r = Remote; if (r == null) return;
        Remote = null; LiveSav = null;
        _ = Task.Run(() => { try { r.com.Disconnect(); } catch { } });
        LiveLost?.Invoke();
    }   // 라이브헥스 통신은 한 번에 하나씩

    /// <summary>성격 목록 (능력치 상승·하락 표시).</summary>
    public static List<ComboItem> NatureItems()
    {
        string[] st = ["공격", "방어", "스피드", "특공", "특방"];
        return Src.Natures.Select(c =>
        {
            int up = c.Value / 5, dn = c.Value % 5;
            var mod = c.Value is < 0 or > 24 ? "" : up == dn ? "  (보정 없음)" : $"  ({st[up]}↑ {st[dn]}↓)";
            return new ComboItem(c.Text + mod, c.Value);
        }).ToList();
    }

    /// <summary>민트(능력 성격) 목록: 보정 없는 민트는 성실뿐이라 노력·온순·수줍음·변덕은 빼고, 원래 성격(민트 안 씀)과 지금 값은 남김.</summary>
    public static List<ComboItem> MintItems(PKM pk)
    {
        int orig = (int)pk.Nature, cur = (int)pk.StatAlignment;
        return NatureItems().Where(c => c.Value is < 0 or > 24 || c.Value % 6 != 0 || c.Value == (int)Nature.Serious || c.Value == orig || c.Value == cur)
            .Select(c => c.Value == orig ? new ComboItem(c.Text + "  · 원래 성격", c.Value) : c).ToList();
    }

    /// <summary>데이터 언어를 바로 적용 (재시작 없이).</summary>
    public static void ReloadLanguage()
    {
        GameInfo.CurrentLanguage = LangCode;
        GameInfo.Strings = GameInfo.GetStrings(LangCode);
        Lexicon.Language = LangCode;
        Loc.SetLanguage(LangCode);
        Src = new FilteredGameDataSource(Sav, GameInfo.Sources, HaX);
        if (Pk != null && ReferenceEquals(Pk, placeholder) && !Dirty) Pk = Placeholder(Sav);   // 손대지 않은 빈 피카츄는 새 언어 이름으로
        ClearLegalCache();
        SaveChanged?.Invoke(); PkLoaded?.Invoke(); BoxChanged?.Invoke();
        Loc.Refresh();                                // 열려 있는 화면 글자도 새 언어로
    }

    public static void ClearLegalCache() { lock (legalLock) legalCache.Clear(); }
    private static ulong Hash(PKM p)
    {
        var b = new byte[p.SIZE_STORED]; p.WriteDecryptedDataStored(b);
        ulong h = 14695981039346656037UL; foreach (var x in b) { h ^= x; h *= 1099511628211UL; }
        return h ^ ((ulong)p.Format << 56);
    }
    /// <summary>캐시에 있는 합법성만 (없으면 null) — 화면 그리기에서 검사를 기다리지 않게.</summary>
    public static bool? CachedLegal(PKM p)
    {
        if (HaX) return true;
        if (p.Species == 0) return false;
        try { var key = Hash(p); lock (legalLock) return legalCache.TryGetValue(key, out var v) ? v : null; }
        catch { return false; }
    }
    public static bool IsLegal(PKM p)
    {
        if (HaX) return true;
        if (p.Species == 0) return false;
        try
        {
            var key = Hash(p);
            lock (legalLock) if (legalCache.TryGetValue(key, out var v)) return v;
            var r = EffectiveValid(Analyze(p, out _));
            lock (legalLock) { if (legalCache.Count > 5000) legalCache.Clear(); legalCache[key] = r; }
            return r;
        }
        catch { return false; }
    }

    /// <summary>
    /// 합법성 검사. 원래 게임에서 나온 개체(전송 이력 없음)가 다른 게임 리본 때문에 홈 트래커를 요구받는 경우만 추적 ID 없음을 허용.
    /// 증표 중복, 세대에 맞지 않는 리본 등 다른 불법 사유는 그대로 불법.
    /// </summary>
    /// <summary>가능한 리본 전부: 원래 게임 출신이면 홈 트래커가 필요한 리본까지 (Analyze와 같은 기준).</summary>
    // PKHeX 합법성 설정(HOME 트래커 검사)은 전역이라, 잠깐 느슨하게 바꾸는 동안 다른 스레드(시드 찾기 등)의 검사가 그 설정을 보면 안 됨
    // → 보통 검사는 읽기 잠금(동시에 여러 개), 설정을 바꾸는 검사는 쓰기 잠금(혼자)
    private static readonly ReaderWriterLockSlim settingLock = new(LockRecursionPolicy.SupportsRecursion);
    public static void SetAllRibbons(PKM p)
    {
        var set = ParseSettings.Settings.HOMETransfer;
        bool native; try { native = p.Context == p.Version.Context; } catch { native = false; }
        settingLock.EnterWriteLock();
        try
        {
            var old = set.HOMETransferTrackerNotPresent;
            try { if (native) set.HOMETransferTrackerNotPresent = Severity.Fishy; RibbonApplicator.SetAllValidRibbons(p); }
            finally { set.HOMETransferTrackerNotPresent = old; }
        }
        finally { settingLock.ExitWriteLock(); }
    }

    /// <summary>
    /// HOME에 올렸다 받은 것처럼 크기 맞추기: HOME은 배율(Scale)을 키(HeightScalar)에 복사함 (Z-A 출신은 몸무게까지).
    /// 홈 트래커가 있으면 PKHeX는 키 = 배율을 요구 → 트래커를 직접 넣었거나 배율을 바꾼 경우 자동으로 맞춤.
    /// </summary>
    public static bool SyncHomeScale(PKM p)
    {
        if (p is not IHomeTrack { HasTracker: true } || p is not IScaledSize3 s3 || p is not IScaledSize s2) return false;
        bool za = false; try { za = p.Version == GameVersion.ZA; } catch { }
        bool changed = false;
        if (s2.HeightScalar != s3.Scale) { s2.HeightScalar = s3.Scale; changed = true; }
        if (za && s2.WeightScalar != s3.Scale) { s2.WeightScalar = s3.Scale; changed = true; }
        if (changed) { try { if (p is PA8 a) { a.ResetHeight(); a.ResetWeight(); } } catch { } p.RefreshChecksum(); }
        return changed;
    }

    public static LegalityAnalysis Analyze(PKM p, out bool trackerWaived)
    {
        trackerWaived = false;
        LegalityAnalysis la;
        settingLock.EnterReadLock();
        try { la = new LegalityAnalysis(p); }
        finally { settingLock.ExitReadLock(); }
        if (la.Valid || p.Species == 0) return la;
        var set = ParseSettings.Settings.HOMETransfer;
        if (set.HOMETransferTrackerNotPresent != Severity.Invalid) return la;
        bool native;
        try { native = p.Context == p.Version.Context; } catch { native = false; }
        if (!native) return la;   // 실제로 전송된 개체는 추적 ID 필요 (소드실드 제외 규칙 유지)
        var rib = RibbonInfo.GetRibbonInfo(p).Any(r => r.HasRibbon || r.RibbonCount > 0);
        if (!rib) return la;
        settingLock.EnterWriteLock();
        try
        {
            try
            {
                set.HOMETransferTrackerNotPresent = Severity.Fishy;
                var la2 = new LegalityAnalysis(p);
                if (la2.Valid) { trackerWaived = true; return la2; }   // 추적 ID만 문제였음
            }
            finally { set.HOMETransferTrackerNotPresent = Severity.Invalid; }
        }
        finally { settingLock.ExitWriteLock(); }
        return la;
    }
    public static string LangName(int lang) => (LanguageID)lang switch
    {
        LanguageID.Japanese => "일본어", LanguageID.English => "영어", LanguageID.French => "프랑스어", LanguageID.Italian => "이탈리아어", LanguageID.German => "독일어",
        LanguageID.Spanish => "스페인어", LanguageID.Korean => "한국어", LanguageID.ChineseS => "중국어(간체)", LanguageID.ChineseT => "중국어(번체)", LanguageID.SpanishL => "스페인어(중남미)", _ => "",
    };
    /// <summary>개체 언어 기준의 종 이름.</summary>
    public static string SpeciesName(PKM p) { try { return PKHeX.Core.SpeciesName.GetSpeciesNameGeneration(p.Species, p.Language > 0 ? p.Language : 8, p.Format); } catch { return GameInfo.Strings.Species[p.Species]; } }

    /// <summary>라이브헥스로 게임 속 트레이너(이름·ID·성별)를 읽어 세이브·게임별 트레이너에 반영.</summary>
    /// <summary>라이브헥스 쓰기를 하지 않을 때 안내 (레츠고)</summary>
    public static event Action<string> LiveWriteWarn;

    public static bool ReadLiveTrainer()
    {
        if (!LiveConnected) return false;
        foreach (var name in new[] { "Trainer Data", "MyStatus" })
        {
            try
            {
                bool okRead;
                if (Sav is SAV7b s7b && Remote.Injector is PKHeX.Core.Injection.LPLGPE)
                {
                    // 레츠고: 블록 이름으로 읽는 기능이 없음 → 트레이너 블록(MyStatus, 0x168)을 위치로 직접 읽음
                    byte[] raw; lock (LiveLock) raw = PKHeX.Core.Injection.LPLGPE.GetTrainerData(Remote);
                    okRead = raw != null && raw.Length == s7b.Blocks.Status.Data.Length && raw.Any(b => b != 0);
                    if (okRead) raw.CopyTo(s7b.Blocks.Status.Data);
                }
                else lock (LiveLock) okRead = Remote.Injector.ReadBlockFromString(Remote, Sav, name, out _);
                if (!okRead) continue;
                var v = Sav.Version;
                int tid = Sav.Generation >= 7 ? (int)(Sav.ID32 % 1_000_000) : Sav.TID16, sid = Sav.Generation >= 7 ? (int)(Sav.ID32 / 1_000_000) : Sav.SID16;
                SetTrainerFor(v, Sav.OT, Sav.Gender, tid, sid, Sav.Language);
                ApplyParse();
                RegisterTrainers(Sav);
                SaveChanged?.Invoke();
                return true;
            }
            catch { }
        }
        return false;
    }

    /// <summary>자동 어버이작: 편집 중인 개체의 어버이를 게임 트레이너로. 이로치였다면 모양(별·네모)을 유지해 다시 이로치로.</summary>
    public static void AutoOT(PKM p, Partner t) => GenHost.AutoOT(p, t.OT, t.ID32, t.Gender, t.Lang);
}


/// <summary>PKHeX 한국어 번역 교정 (합법성 보고서 표시용). 원본 번역 파일은 라이브러리 안에 있어 표시할 때 바꿔 보여줌.</summary>
public static class KoFix
{
    private static readonly (string From, string To)[] Map =
    [
        ("적법한!", "합법!"),
        ("현재 어버이 값이 유효하지 않습니다. 저장 데이터의 트레이너 정보와 일치하지 않습니다.", "현재 소유자 값이 세이브의 트레이너 정보와 맞지 않습니다."),
        ("모든 리본이 채워졌습니다.", "모든 리본이 확인되었습니다(문제 없음)."),
        ("인카운터 유형 PID가 일치하지 않습니다.", "PID·개체값 생성 방식이 이 조우 유형과 맞지 않습니다."),
        ("동떨어진(Outsider) ", "교환해 온 "),
        ("정규화된", "가려진(치환된)"),
        ("Pokémon HOME 트래커 데이터가 누락되었습니다.", "홈 트래커가 없습니다."),
        ("Pokémon HOME 트래커 수치는 0이어야 합니다.", "홈 트래커는 0이어야 합니다."),
        ("Pokémon HOME 트래커", "홈 트래커"),
        ("이전 트레이너", "현재 트레이너"),
        ("원래 트레이너", "어버이"),
        ("TextVar", "대상 변수"), ("Feeling", "감정"),
        ("TID16", "TID"), ("SID16", "SID"),
        ("이상한소포", "이상한 소포"), ("클래식리본", "클래식 리본"), ("세이브게임", "세이브"),
    ];
    public static string Fix(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        foreach (var (a, b) in Map) text = text.Replace(a, b);
        // 형용사로 끝나는 직역: "유효한." / 줄 머리 "유효한:" 
        text = System.Text.RegularExpressions.Regex.Replace(text, @"(^|\n)유효한\.", "$1유효함.");
        text = System.Text.RegularExpressions.Regex.Replace(text, @"(^|\n)유효한:", "$1유효:");
        return text;
    }
}
