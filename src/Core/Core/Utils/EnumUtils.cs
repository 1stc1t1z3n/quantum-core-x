namespace QuantumCore.Core.Utils;

public static class EnumUtils
{
    public static bool TryParseEnum<TEnum>(string value, out TEnum result) where TEnum : struct, Enum
    {
        ArgumentNullException.ThrowIfNull(value);
        // the name as written in the enum, or with other underscores (SELFONLY for SELF_ONLY, as the data files have it)
        if (Enum.TryParse(value, true, out result) && Enum.IsDefined(result)) return true;
        var bare = value.Replace("_", "", StringComparison.Ordinal);
        foreach (var name in Enum.GetNames<TEnum>())
        {
            if (!string.Equals(name.Replace("_", "", StringComparison.Ordinal), bare, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            result = Enum.Parse<TEnum>(name);
            return true;
        }

        // Check if the value is a single word
        if (!value.Contains('_'))
        {
            // Capitalize the first letter and lowercase the rest to match enum naming convention
            var formattedSingleWord = char.ToUpper(value[0]) + value[1..].ToLower();
            return Enum.TryParse(formattedSingleWord, true, out result);
        }

        // If the value contains underscores, split and format it
        var parts = value.ToLower().Split('_');
        for (var i = 0; i < parts.Length; i++)
        {
            parts[i] = char.ToUpper(parts[i][0]) + parts[i][1..];
        }

        var formattedValue = string.Join("", parts);

        // Try to parse the formatted string as the enum type
        return Enum.TryParse(formattedValue, true, out result);
    }
}