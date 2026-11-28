using System.Text.Json;
using System.Text.Json.Nodes;
using PKHeX.Core;

namespace PKHeXKR;

/// <summary>
/// PokeLDN(휴대폰 속 파이썬)이 교환 중에 PKHeX 일을 묻는 곳: 'ask' 폴더의 &lt;id&gt;.req(json)를 읽고 &lt;id&gt;.res로 답함.
/// PokeLDN 0.69의 '받는 사람 어버이로'(--receiver-owns)는 데스크톱에서 PKHeX 도우미가 하는 일(trainer 편집·owner 읽기)이라
/// 휴대폰에서는 앱의 PKHeX.Core가 대신 함 (kr_trade.receiver_owns_patch).
/// 정책: PID·암호화 상수는 절대 바꾸지 않음 → 이로치 여부가 달라지면 거절 (그 포켓몬은 원래 어버이로 감).
/// </summary>
public static class LdnAsk
{
    private static CancellationTokenSource cts;

    /// <summary>교환 중 0.1초마다 폴더를 확인. running이 false가 되면 멈춤.</summary>
    public static void Start(string dir, Func<bool> running)
    {
        Stop();
        try { Directory.CreateDirectory(dir); foreach (var f in Directory.GetFiles(dir)) File.Delete(f); } catch { }
        var c = cts = new CancellationTokenSource();
        Task.Run(async () =>
        {
            while (!c.IsCancellationRequested && running())
            {
                try { Serve(dir); } catch (Exception ex) { CrashLog.Write(ex, "PokeLDN 질문 처리"); }
                try { await Task.Delay(100, c.Token); } catch { break; }
            }
        });
    }

    public static void Stop() { try { cts?.Cancel(); } catch { } cts = null; }

    private static void Serve(string dir)
    {
        foreach (var req in Directory.GetFiles(dir, "*.req"))
        {
            string text;
            try { text = File.ReadAllText(req); File.Delete(req); } catch { continue; }
            var reply = Handle(text);
            var res = Path.ChangeExtension(req, ".res"); var tmp = res + ".tmp";
            File.WriteAllText(tmp, reply);
            File.Move(tmp, res, true);
        }
    }

    /// <summary>요청 하나 → 답 json. {"cmd": "retrain"|"owner", "game", "data"(base64), "trainer"{ot,tid,sid,gender}}</summary>
    public static string Handle(string json)
    {
        JsonObject reply;
        try
        {
            var r = JsonNode.Parse(json)!.AsObject();
            var game = (string)r["game"]!;
            var data = Convert.FromBase64String((string)r["data"]!);
            reply = (string)r["cmd"]! switch
            {
                "owner" => Owner(game, data),
                "retrain" => Retrain(game, data, r["trainer"]!.AsObject()),
                var other => throw new ArgumentException($"알 수 없는 요청 {other}"),
            };
            reply["ok"] = true;
        }
        catch (Exception e) { reply = new JsonObject { ["ok"] = false, ["error"] = e.Message }; }
        return reply.ToJsonString();
    }

    private static EntityContext Context(string game) => game switch
    {
        "frlg" => EntityContext.Gen3, "lgpe" => EntityContext.Gen7b, "swsh" => EntityContext.Gen8, "bdsp" => EntityContext.Gen8b,
        "pla" => EntityContext.Gen8a, "sv" => EntityContext.Gen9, "za" => EntityContext.Gen9a,
        _ => throw new ArgumentException($"모르는 게임 {game}"),
    };

    /// <summary>들어온 형식 그대로 돌려주려고: 암호화 여부(앞쪽 저장 부분 비교)와 길이.</summary>
    private sealed record Form(bool Encrypted, int Length);

    private static (PKM Pk, Form Form) Parse(string game, byte[] data)
    {
        var ctx = Context(game);
        // 사본으로 읽음: PKHeX가 넘긴 배열을 그 자리에서 복호화하므로 원본은 형식 판단에 남겨 둠
        byte[] input = ctx == EntityContext.Gen7b && data.Length < 0x104 ? [.. data, .. new byte[0x104 - data.Length]] : [.. data];
        var pk = EntityFormat.GetFromBytes(input, ctx) ?? throw new InvalidDataException($"{data.Length}바이트는 이 게임의 포켓몬이 아닙니다");
        if (pk is PB7 pb7 && data.Length < 0x104) { pb7.ResetPartyStats(); pb7.ResetCalculatedValues(); pb7.RefreshChecksum(); }   // 상자 레코드: 파티 값은 받는 콘솔이 계산
        var dec = new byte[pk.SIZE_STORED]; pk.WriteDecryptedDataStored(dec);
        int n = Math.Min(pk.SIZE_STORED, data.Length);
        bool encrypted = !data.AsSpan(0, n).SequenceEqual(dec.AsSpan(0, n));
        return (pk, new Form(encrypted, data.Length));
    }

    private static byte[] Write(PKM pk, Form f)
    {
        bool party = f.Length > pk.SIZE_STORED;
        var buf = new byte[party ? pk.SIZE_PARTY : pk.SIZE_STORED];
        if (f.Encrypted) { if (party) pk.WriteEncryptedDataParty(buf); else pk.WriteEncryptedDataStored(buf); }
        else { if (party) pk.WriteDecryptedDataParty(buf); else pk.WriteDecryptedDataStored(buf); }
        if (buf.Length == f.Length) return buf;
        var o = new byte[f.Length]; buf.AsSpan(0, Math.Min(buf.Length, f.Length)).CopyTo(o); return o;
    }

    private static JsonObject Owner(string game, byte[] data)
    {
        var (pk, _) = Parse(game, data);
        if (!pk.ChecksumValid) throw new InvalidDataException("포켓몬 체크섬이 맞지 않습니다");
        return new JsonObject
        {
            ["species"] = pk.Species, ["shiny"] = pk.IsShiny, ["egg"] = pk.IsEgg,
            ["ot"] = pk.OriginalTrainerName, ["tid"] = pk.TID16, ["sid"] = pk.SID16,
            ["gender"] = pk.OriginalTrainerGender, ["language"] = pk.Language, ["handler"] = pk.CurrentHandler,
            ["ht_name"] = pk.HandlingTrainerName, ["ht_gender"] = pk.HandlingTrainerGender,
            ["ht_language"] = pk is IHandlerLanguage h ? h.HandlingTrainerLanguage : 0,
            ["version"] = (int)pk.Version,
        };
    }

    /// <summary>콘솔 트레이너를 어버이로 (PokeLDN services/pkhex Retrain과 같되 PID는 그대로): 이름·ID·성별만 바꿈 (언어는 포켓몬 것 유지).
    /// 거절: 알·이로치 여부가 바뀜·원래 합법이었는데 바꾸면 불법·맡은 트레이너가 있어야만 합법.</summary>
    private static JsonObject Retrain(string game, byte[] data, JsonObject trainer)
    {
        var (pk, form) = Parse(game, data);
        if (pk.IsEgg) throw new ArgumentException("알은 어버이를 바꾸지 않습니다");
        bool legal = new LegalityAnalysis(pk).Valid;
        var t = pk.Clone();
        bool shiny = t.IsShiny;
        try { t.OriginalTrainerTrash.Clear(); } catch { }
        t.OriginalTrainerName = (string)trainer["ot"]!;
        t.TID16 = checked((ushort)(int)trainer["tid"]!);
        t.SID16 = checked((ushort)(int)trainer["sid"]!);
        t.OriginalTrainerGender = (byte)(int)trainer["gender"]!;
        if (t.IsShiny != shiny)
            throw new ArgumentException(shiny ? "새 ID로는 이로치가 풀립니다 (PID는 바꾸지 않음)" : "새 ID로는 이로치가 됩니다 (PID는 바꾸지 않음)");
        t.RefreshChecksum();
        if (legal)
        {
            if (!new LegalityAnalysis(t).Valid) throw new ArgumentException("어버이를 바꾸면 불법이 됩니다 (배포·고정 개체 등)");
            if (t.CurrentHandler != 0)
            {
                var received = t.Clone(); received.CurrentHandler = 0; received.RefreshChecksum();
                if (new LegalityAnalysis(received).Results.Any(x => x.Result == LegalityCheckResultCode.TransferHandlerFlagRequired))
                    throw new ArgumentException("맡은 트레이너가 있어야만 합법인 개체입니다");
            }
        }
        return new JsonObject { ["data"] = Convert.ToBase64String(Write(t, form)) };
    }
}
