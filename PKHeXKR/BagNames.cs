using PKHeX.Core;

namespace PKHeXKR;

/// <summary>
/// 도구 이름 뒤에 알아보기 쉬운 설명을 붙임: 기술머신·기술레코드·비전머신은 기술 이름, 다이맥스결정(★And15 등)은 나오는 포켓몬.
/// 게임 안 이름만으로는 번호뿐이라 무엇인지 알 수 없음 (GitHub #3).
/// </summary>
public static class BagNames
{
    /// <summary>기술머신이 가르치는 기술. 기술머신이 아니거나 모르면 0.</summary>
    public static ushort MachineMove(SaveFile sav, int item)
    {
        try
        {
            switch (sav)
            {
                case SAV8SWSH:
                    if (item is >= 1130 and <= 1229) return At(PersonalInfo8SWSH.MachineMovesRecord, item - 1130);
                    return At(PersonalInfo8SWSH.MachineMovesTechnical, item == 1230 ? 0 : Number(item));   // 기술머신00부터
                case SAV9SV:
                    return At(PersonalInfo9SV.MachineMoves, item == 1230 ? 0 : Number(item));
                case SAV9ZA:
                    var n = Number(item);
                    return n <= 0 ? (ushort)0 : At(PersonalInfo9ZA.MachineMoves, ItemConverter.GetTechnicalMachineIndex9a((ushort)n) - 1);   // Z-A는 번호가 섞여 있음
                case SAV8BS: return Ordered(ItemStorage8BDSP.Machine, PersonalInfo8BDSP.MachineMoves, item);
                case SAV7b: return Ordered(ItemStorage7GG.Machine, LearnSource7GG.MachineMoves, item);
                case SAV7: return Ordered(ItemStorage7SM.Machine, PersonalInfo7.MachineMoves, item);
                case SAV6AO: return Ordered(ItemStorage6AO.Machine, LearnSource6AO.MachineMoves, item);
                case SAV6XY: return Ordered(ItemStorage6XY.Machine, LearnSource6XY.MachineMoves, item);
                case SAV5: return Ordered(ItemStorage5.Machine, PersonalInfo5BW.MachineMoves, item);
                case SAV4:
                    if (item is >= 420 and <= 427) return At(sav is SAV4HGSS ? PersonalInfo4.MachineMovesHiddenHGSS : PersonalInfo4.MachineMovesHiddenDPPt, item - 420);
                    return At(PersonalInfo4.MachineMovesTechnical, Number(item) - 1);
                case SAV3 or SAV3Colosseum or SAV3XD:
                    if (item is >= 339 and <= 346) return At(PersonalInfo3.MachineMovesHidden, item - 339);
                    return item is >= 289 and <= 338 ? At(PersonalInfo3.MachineMovesTechnical, item - 289) : (ushort)0;
                case SAV2:
                    var i2 = ItemStorage2.Machine.IndexOf((ushort)item); return i2 < 0 ? (ushort)0 : PersonalInfo2.MachineMoves[i2];
                case SAV1:   // 비전머신 196~200, 기술머신 201~250
                    if (item is >= 196 and <= 200) return PersonalInfo1.MachineMoves[50 + item - 196];
                    return item is >= 201 and <= 250 ? PersonalInfo1.MachineMoves[item - 201] : (ushort)0;
            }
        }
        catch { }
        return 0;
    }

    /// <summary>4세대부터의 도구 번호 → 기술머신 번호 (01~). 아니면 -1.</summary>
    private static int Number(int item) => item switch
    {
        >= 328 and <= 419 => item - 328 + 1,
        >= 618 and <= 620 => item - 618 + 93,
        >= 690 and <= 693 => item - 690 + 96,
        >= 2160 and <= 2289 => item - 2160 + 100,
        _ => -1,
    };

    private static ushort At(ReadOnlySpan<ushort> moves, int i) => (uint)i < (uint)moves.Length ? moves[i] : (ushort)0;
    private static ushort Ordered(ReadOnlySpan<ushort> items, ReadOnlySpan<ushort> moves, int item) => At(moves, items.IndexOf((ushort)item));

    // ───── 소드·실드 다이맥스결정 (1279~1578, 배포된 것은 1290까지) ─────
    private static readonly (ushort Species, bool Giga)[] Crystals =
    [
        (782, false), (246, false), (823, true), (875, false), (874, false), (879, true),
        (851, true), (842, true), (844, true), (884, true), (25, true), (133, true),   // 1286(★Sgr6913)은 소드 단지래플·실드 애프룡
    ];
    public static bool IsCrystal(SaveFile sav, int item) => sav is SAV8SWSH && ItemStorage8SWSH.IsDynamaxCrystal((ushort)item);

    /// <summary>다이맥스결정에서 나오는 포켓몬 (배포되지 않은 결정은 0).</summary>
    public static (ushort Species, bool Giga) Crystal(SaveFile sav, int item)
    {
        if (!IsCrystal(sav, item) || item - 1279 >= Crystals.Length) return default;
        return item == 1286 && sav.Version == GameVersion.SH ? ((ushort)841, true) : Crystals[item - 1279];
    }

    /// <summary>도구 이름에 설명을 붙임: "기술레코드00 · 칼춤", "★And15 · 애버라스".</summary>
    public static string Describe(SaveFile sav, int item, string name)
    {
        var move = MachineMove(sav, item);
        if (move != 0 && move < GameInfo.Strings.movelist.Length) return $"{FullMachineName(name)} · {GameInfo.Strings.movelist[move]}";
        if (!IsCrystal(sav, item)) return name;
        var (sp, giga) = Crystal(sav, item);
        return sp == 0 ? $"{name} · 미배포" : $"{name} · {GameInfo.Strings.specieslist[sp]}{(giga ? " · 거다이맥스" : "")}";
    }

    /// <summary>PKHeX.Core는 브다샤펄·Z-A 기술머신 이름을 앞 두 글자로 만들어서 한국어·일본어·중국어면 "기술001"처럼 잘림 → "기술머신001".</summary>
    private static string FullMachineName(string name)
    {
        var full = GameInfo.Strings.itemlist[328]; int n = full.Length;
        while (n > 0 && char.IsDigit(full[n - 1])) n--;
        return n > 2 && name.Length > 2 && char.IsDigit(name[2]) && name.AsSpan(0, 2).SequenceEqual(full.AsSpan(0, 2)) ? full[..n] + name[2..] : name;
    }

    /// <summary>고르는 목록 차례: 보통 도구 → 배포된 다이맥스결정 → 배포되지 않은 다이맥스결정.</summary>
    public static int Order(SaveFile sav, int item) => !IsCrystal(sav, item) ? 0 : ItemStorage8SWSH.IsDynamaxCrystalAvailable((ushort)item) ? 1 : 2;
}

/// <summary>돈 말고 게임마다 따로 있는 재화 (소드·실드 와트·BP, 스칼렛·바이올렛 리그페이·블루베리 포인트).</summary>
public sealed record Currency(string Name, uint Max, Func<uint> Get, Action<uint> Set)
{
    public static List<Currency> Of(SaveFile sav) => sav switch
    {
        SAV8SWSH s =>
        [
            new("와트", MyStatus8.MaxWatt, () => s.MyStatus.Watt, v =>
            {
                s.MyStatus.Watt = v;
                if (s.GetRecord(Record8.WattTotal) < v) s.SetRecord(Record8.WattTotal, (int)v);   // 지금까지 모은 와트가 가진 것보다 적으면 맞지 않음 (PKHeX와 같은 처리)
            }),
            new("BP", 9999, () => (uint)s.Misc.BP, v => s.Misc.BP = (int)v),
        ],
        SAV9SV s =>
        [
            new("리그페이(LP)", 9_999_999, () => s.LeaguePoints, v => s.LeaguePoints = v),
            new("블루베리 포인트(BP)", 9_999_999, () => s.BlueberryPoints, v => s.BlueberryPoints = v),
        ],
        _ => [],
    };
}
