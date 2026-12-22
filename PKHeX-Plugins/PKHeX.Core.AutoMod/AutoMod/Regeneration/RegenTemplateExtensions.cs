using System;
using System.Collections.Generic;
using System.Linq;

namespace PKHeX.Core.AutoMod;

public static class RegenTemplateExtensions
{
    public static void SanitizeForm(this RegenTemplate set, byte gen)
    {
        // [KR] Z-A에서 잡는 지가르데는 스웜체인지 폼(2·3)뿐 → 50%/10%를 붙여 넣으면 그 폼으로 (업스트림 81ddbdd는 이 줄도 뺐지만 그러면 만들 수 없음)
        if (set.Species == (ushort)Species.Zygarde && set.Context == EntityContext.Gen9a)
            set.Form = set.Form == 0 ? (byte)3 : set.Form == 1 ? (byte)2 : set.Form;
        // [KR] 분이벌레는 야생(화원의 모양)뿐 → 이름만 적으면 그 폼으로
        if (set.Species == (ushort)Species.Scatterbug && set.Context == EntityContext.Gen9a && set.Form is not 4)
            set.Form = 6;

        if (!FormInfo.IsBattleOnlyForm(set.Species, set.Form, gen))
            return;

        set.Form = FormInfo.GetOutOfBattleForm(set.Species, set.Form, gen);
    }

    /// <summary>
    /// Showdown quirks lets you have battle only moves in battle only forms. Transform back to base move.
    /// </summary>
    public static void SanitizeBattleMoves(this IBattleTemplate set)
    {
        switch (set.Species)
        {
            case (ushort)Species.Zacian:
            case (ushort)Species.Zamazenta:
                {
                    // Behemoth Blade and Behemoth Bash -> Iron Head
                    // Duplicate moves aren't worth considering, so just replace once for each.
                    var moves = set.Moves.AsSpan();
                    var indexBlade = moves.IndexOf<ushort>(781);
                    if (indexBlade != -1)
                        moves[indexBlade] = 442;
                    var indexBash = moves.IndexOf<ushort>(782);
                    if (indexBash != -1)
                        moves[indexBash] = 442;
                    break;
                }
        }
    }

    /// <summary>
    /// TeraType restrictions being fixed before the set is even generated
    /// </summary>
    public static void SanitizeTeraTypes(this RegenTemplate set)
    {
        if (set.Species == (int)Species.Ogerpon && !TeraTypeUtil.IsValidOgerpon((byte)set.TeraType, set.Form))
            set.TeraType = ShowdownEdits.GetValidOpergonTeraType(set.Form);
    }

    /// <summary>
    /// General method to preprocess sets excluding invalid forms. (handled in a future method)
    /// </summary>
    /// <param name="set">Showdown set passed to the function</param>
    /// <param name="personal">Personal data for the desired form</param>
    public static void FixGender(this RegenTemplate set, PersonalInfo personal)
    {
        if (personal.OnlyFemale && set.Gender != 1)
            set.Gender = 1;
        else if (personal.OnlyMale && set.Gender != 0)
            set.Gender = 0;
        else if (personal.Genderless && set.Gender != 2)
            set.Gender = 2;
    }

    public static string GetRegenText(this PKM pk) => pk.Species == 0 ? string.Empty : new RegenTemplate(pk).Text;

    public static IEnumerable<string> GetRegenSets(this Span<PKM> data) => data.ToArray().Where(p => p.Species != 0).Select(GetRegenText);

    public static string GetRegenSets(this Span<PKM> data, string separator) => string.Join(separator, data.GetRegenSets());
}
