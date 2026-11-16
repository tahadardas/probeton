using System.Globalization;

namespace Propeton.Domain;

/// <summary>OMRON memory areas as they appear in CX-Programmer symbol addresses.</summary>
public enum PlcArea { Cio, Dm, Aux, ConditionFlag }

/// <summary>
/// Address of a PLC symbol as exported from CX-Programmer, e.g. "59.02" (CIO bit), "D576" (DM word), "A502.00", "CF007".
/// This type only describes an address; it can neither read nor write anything.
/// </summary>
public readonly record struct PlcAddress(PlcArea Area, int Word, int Bit)
{
    public bool IsBit => Bit >= 0;

    public static bool TryParse(string? text, out PlcAddress address)
    {
        address = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        text = text.Trim();
        int i = 0;
        while (i < text.Length && char.IsLetter(text[i])) i++;
        string prefix = text[..i].ToUpperInvariant();
        string rest = text[i..];
        PlcArea area;
        switch (prefix)
        {
            case "": area = PlcArea.Cio; break;
            case "D": area = PlcArea.Dm; break;
            case "A": area = PlcArea.Aux; break;
            case "CF": area = PlcArea.ConditionFlag; break;
            default: return false;
        }
        int bit = -1;
        int dot = rest.IndexOf('.');
        string wordText = dot >= 0 ? rest[..dot] : rest;
        if (dot >= 0 && (!int.TryParse(rest[(dot + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out bit) || bit is < 0 or > 15))
            return false;
        if (!int.TryParse(wordText, NumberStyles.None, CultureInfo.InvariantCulture, out int word) || word < 0)
            return false;
        address = new PlcAddress(area, word, bit);
        return true;
    }

    public static PlcAddress Parse(string text) =>
        TryParse(text, out var a) ? a : throw new FormatException($"Not a valid PLC address: '{text}'");

    public override string ToString()
    {
        string prefix = Area switch { PlcArea.Dm => "D", PlcArea.Aux => "A", PlcArea.ConditionFlag => "CF", _ => "" };
        string word = Area == PlcArea.ConditionFlag ? Word.ToString("000", CultureInfo.InvariantCulture) : Word.ToString(CultureInfo.InvariantCulture);
        return IsBit ? $"{prefix}{word}.{Bit:00}" : prefix + word;
    }

    /// <summary>
    /// Legacy FoxPro CIO bit numbers count from the most significant bit (1..16). Observed on 258 tags that match
    /// the PLC symbol table; still UNVERIFIED against captured frames.
    /// </summary>
    public static PlcAddress FromLegacyCioBit(int word, int legacyBit)
    {
        if (legacyBit is < 1 or > 16) throw new ArgumentOutOfRangeException(nameof(legacyBit));
        return new PlcAddress(PlcArea.Cio, word, 16 - legacyBit);
    }
}
