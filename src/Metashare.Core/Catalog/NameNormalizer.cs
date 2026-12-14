using System.Collections.Frozen;
using System.Text;

namespace Metashare.Core.Catalog;

/// <summary>
/// The single place that turns names and titles into comparison keys for search and, later, duplicate checks:
/// trimmed, inner whitespace collapsed, case folded, and Latin accents removed. Display values keep their spelling.
/// The server runs with invariant globalization, where Unicode normalization is unavailable, so accent removal uses
/// an explicit table generated from the Unicode decompositions of the Latin blocks.
/// </summary>
public static class NameNormalizer
{
    private const string Accented =
        "ÀÁÂÃÄÅÇÈÉÊËÌÍÎÏÑÒÓÔÕÖÙÚÛÜÝàáâãäåçèéêëìíîïñòóôõöùúûüýÿĀāĂăĄąĆćĈĉĊċČčĎďĒēĔĕĖėĘęĚěĜĝĞğĠġĢģĤĥĨĩĪīĬĭĮįİĴĵĶķĹĺĻļĽľŃńŅņŇňŌōŎŏŐőŔŕŖŗŘřŚśŜŝŞşŠšŢţŤťŨũŪūŬŭŮůŰűŲųŴŵŶŷŸŹźŻżŽžƠơƯưǍǎǏǐǑǒǓǔǕǖǗǘǙǚǛǜǞǟǠǡǦǧǨǩǪǫǬǭǰǴǵǸǹǺǻȀȁȂȃȄȅȆȇȈȉȊȋȌȍȎȏȐȑȒȓȔȕȖȗȘșȚțȞȟȦȧȨȩȪȫȬȭȮȯȰȱȲȳḀḁḂḃḄḅḆḇḈḉḊḋḌḍḎḏḐḑḒḓḔḕḖḗḘḙḚḛḜḝḞḟḠḡḢḣḤḥḦḧḨḩḪḫḬḭḮḯḰḱḲḳḴḵḶḷḸḹḺḻḼḽḾḿṀṁṂṃṄṅṆṇṈṉṊṋṌṍṎṏṐṑṒṓṔṕṖṗṘṙṚṛṜṝṞṟṠṡṢṣṤṥṦṧṨṩṪṫṬṭṮṯṰṱṲṳṴṵṶṷṸṹṺṻṼṽṾṿẀẁẂẃẄẅẆẇẈẉẊẋẌẍẎẏẐẑẒẓẔẕẖẗẘẙẠạẢảẤấẦầẨẩẪẫẬậẮắẰằẲẳẴẵẶặẸẹẺẻẼẽẾếỀềỂểỄễỆệỈỉỊịỌọỎỏỐốỒồỔổỖỗỘộỚớỜờỞởỠỡỢợỤụỦủỨứỪừỬửỮữỰựỲỳỴỵỶỷỸỹ";

    private const string Plain =
        "aaaaaaceeeeiiiinooooouuuuyaaaaaaceeeeiiiinooooouuuuyyaaaaaaccccccccddeeeeeeeeeegggggggghhiiiiiiiiijjkkllllllnnnnnnoooooorrrrrrssssssssttttuuuuuuuuuuuuwwyyyzzzzzzoouuaaiioouuuuuuuuuuaaaaggkkoooojggnnaaaaaaeeeeiiiioooorrrruuuusstthhaaeeooooooooyyaabbbbbbccddddddddddeeeeeeeeeeffgghhhhhhhhhhiiiikkkkkkllllllllmmmmmmnnnnnnnnoooooooopppprrrrrrrrssssssssssttttttttuuuuuuuuuuvvvvwwwwwwwwwwxxxxyyzzzzzzhtwyaaaaaaaaaaaaaaaaaaaaaaaaeeeeeeeeeeeeeeeeiiiioooooooooooooooooooooooouuuuuuuuuuuuuuyyyyyyyy";

    private static readonly FrozenDictionary<char, string> Folds = BuildFolds();

    /// <summary>The comparison key of a name or title. Two names with the same key are considered the same spelling.</summary>
    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "";
        }
        var builder = new StringBuilder(value.Length);
        var pendingSpace = false;
        foreach (var c in value.Trim())
        {
            if (char.IsWhiteSpace(c) || char.IsControl(c))
            {
                pendingSpace = builder.Length > 0;
                continue;
            }
            if (c is >= '̀' and <= 'ͯ')
            {
                // A combining mark of already decomposed input.
                continue;
            }
            if (pendingSpace)
            {
                builder.Append(' ');
                pendingSpace = false;
            }
            if (Folds.TryGetValue(c, out var folded))
            {
                builder.Append(folded);
            }
            else
            {
                builder.Append(char.ToLowerInvariant(c));
            }
        }
        return builder.ToString();
    }

    /// <summary>
    /// The matching key for duplicate checks and search: <see cref="Normalize"/> plus the common German umlaut
    /// spellings, so <c>Müller</c>, <c>Mueller</c>, and <c>Muller</c> share the key <c>muller</c>. Folding happens
    /// first, so <c>ü</c> and <c>ue</c> both become <c>u</c>.
    /// </summary>
    public static string MatchKey(string? value) => FoldUmlautSpellings(Normalize(value));

    /// <summary>The umlaut step of <see cref="MatchKey"/> on an already normalized key, also expressible in SQL.</summary>
    public static string FoldUmlautSpellings(string normalized) =>
        normalized.Replace("ae", "a", StringComparison.Ordinal).Replace("oe", "o", StringComparison.Ordinal).Replace("ue", "u", StringComparison.Ordinal);

    /// <summary>The key for uniqueness rules that ignore case but keep accents, such as studio names.</summary>
    public static string CaseKey(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "";
        }
        var builder = new StringBuilder(value.Length);
        var pendingSpace = false;
        foreach (var c in value.Trim())
        {
            if (char.IsWhiteSpace(c))
            {
                pendingSpace = builder.Length > 0;
                continue;
            }
            if (pendingSpace)
            {
                builder.Append(' ');
                pendingSpace = false;
            }
            builder.Append(c == 'ß' ? "ss" : char.ToLowerInvariant(c).ToString());
        }
        return builder.ToString();
    }

    private static FrozenDictionary<char, string> BuildFolds()
    {
        var folds = new Dictionary<char, string>();
        for (var i = 0; i < Accented.Length; i++)
        {
            folds[Accented[i]] = Plain[i].ToString();
        }
        foreach (var (from, to) in new (char, string)[]
        {
            ('ß', "ss"), ('ẞ', "ss"), ('Æ', "ae"), ('æ', "ae"), ('Œ', "oe"), ('œ', "oe"), ('Ø', "o"), ('ø', "o"),
            ('Đ', "d"), ('đ', "d"), ('Ð', "d"), ('ð', "d"), ('Ł', "l"), ('ł', "l"), ('Ħ', "h"), ('ħ', "h"),
            ('ı', "i"), ('Þ', "th"), ('þ', "th"),
        })
        {
            folds[from] = to;
        }
        return folds.ToFrozenDictionary();
    }
}
