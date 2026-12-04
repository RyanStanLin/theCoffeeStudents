using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;
using PhotoViewer.Storage;
using ToolGood.Words;

namespace PhotoViewer.Services;

internal static class NameSearch
{
    public const int PinyinField = 2;

    public static async Task IndexAsync(SqliteConnection connection, SqliteTransaction transaction, long id, PersonData person, CancellationToken ct)
    {
        using var insert = Database.Command(connection, """
            INSERT INTO name_suffixes(person_id, field, position, suffix, display)
            VALUES ($id, $field, $position, $suffix, $display);
            """, transaction);

        insert.Parameters.AddWithValue("$id", id);
        var field = insert.Parameters.Add("$field", SqliteType.Integer);
        var position = insert.Parameters.Add("$position", SqliteType.Integer);
        var suffix = insert.Parameters.Add("$suffix", SqliteType.Blob);
        var display = insert.Parameters.Add("$display", SqliteType.Text);
        insert.Prepare();

        foreach (var (fieldIndex, name) in Fields(person))
        {
            field.Value = fieldIndex;
            display.Value = name;
            for (var offset = 0; offset < name.Length; offset += char.IsSurrogatePair(name, offset) ? 2 : 1)
            {
                position.Value = offset;
                suffix.Value = Key(name[offset..]);
                await insert.ExecuteNonQueryAsync(ct);
            }
        }
    }

    // A substring is a prefix of a suffix. A binary range keeps even one-character queries indexed.
    public static void BindQuery(SqliteCommand command, string query)
    {
        AddBounds(command, "name", query);
        AddBounds(command, "pinyin", NormalizePinyin(query));
    }

    public static string NormalizePinyin(string value)
    {
        var result = new StringBuilder(value.Length);
        foreach (var ch in value.ToLowerInvariant().Normalize(NormalizationForm.FormD))
        {
            if (ch == '\u0308' && result.Length > 0 && result[^1] == 'u')
                result[^1] = 'v';
            else if (char.IsAsciiLetterLower(ch) || char.IsAsciiDigit(ch))
                result.Append(ch);
            else if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark &&
                     !char.IsWhiteSpace(ch) && ch is not ('\'' or '’' or '-' or '·' or '・'))
                return "";
        }
        return result.ToString();
    }

    private static IEnumerable<(int Field, string Name)> Fields(PersonData person)
    {
        yield return (0, person.Name);
        if (person.EnglishName is not null)
            yield return (1, person.EnglishName);

        if (!person.Name.EnumerateRunes().Any(rune => rune.Value is >= 0x3400 and <= 0x9FFF or >= 0x20000 and <= 0x323AF))
            yield break;

        var pinyin = NormalizePinyin(WordsHelper.GetPinyinForName(WordsHelper.ToSimplifiedChinese(person.Name)));
        if (pinyin.Length > 0)
            yield return (PinyinField, pinyin);
    }

    private static void AddBounds(SqliteCommand command, string label, string query)
    {
        var from = Key(query);
        var to = (byte[])from.Clone();
        if (to.Length > 0)
            to[^1]++;

        command.Parameters.AddWithValue($"${label}From", from);
        command.Parameters.AddWithValue($"${label}To", to);
    }

    private static byte[] Key(string value) => Encoding.UTF8.GetBytes(value.ToUpperInvariant());
}
