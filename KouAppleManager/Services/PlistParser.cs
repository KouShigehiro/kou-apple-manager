using System.Globalization;
using System.IO;
using System.Xml;
using System.Xml.Linq;

namespace KouAppleManager.Services;

public static class PlistParser
{
    public static object? Parse(string xml)
    {
        if (string.IsNullOrWhiteSpace(xml)) throw new InvalidDataException("设备返回了空的 plist。");
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null };
        using var stringReader = new StringReader(xml);
        using var reader = XmlReader.Create(stringReader, settings);
        var document = XDocument.Load(reader);
        var root = document.Root?.Elements().FirstOrDefault();
        return root is null ? null : ParseElement(root);
    }

    public static IReadOnlyDictionary<string, object?> AsDictionary(object? value) =>
        value as IReadOnlyDictionary<string, object?> ?? new Dictionary<string, object?>();

    public static string GetString(IReadOnlyDictionary<string, object?> dictionary, string key)
    {
        if (!dictionary.TryGetValue(key, out var value) || value is null) return string.Empty;
        return value switch
        {
            string text => text.Trim(),
            bool boolean => boolean ? "true" : "false",
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? string.Empty
        };
    }

    public static long GetInt64(IReadOnlyDictionary<string, object?> dictionary, string key) =>
        long.TryParse(GetString(dictionary, key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : 0;

    public static bool GetBoolean(IReadOnlyDictionary<string, object?> dictionary, string key)
    {
        if (!dictionary.TryGetValue(key, out var value)) return false;
        return value is bool boolean ? boolean : GetString(dictionary, key) is "1" or "true";
    }

    public static object? FindValue(object? node, string key)
    {
        if (node is IReadOnlyDictionary<string, object?> dictionary)
        {
            if (dictionary.TryGetValue(key, out var direct)) return direct;
            foreach (var child in dictionary.Values)
            {
                var result = FindValue(child, key);
                if (result is not null) return result;
            }
        }
        else if (node is IEnumerable<object?> list)
        {
            foreach (var child in list)
            {
                var result = FindValue(child, key);
                if (result is not null) return result;
            }
        }
        return null;
    }

    public static IReadOnlyDictionary<string, object?>? FindDictionary(object? node, params string[] requiredKeys)
    {
        if (node is IReadOnlyDictionary<string, object?> dictionary)
        {
            if (requiredKeys.All(dictionary.ContainsKey)) return dictionary;
            foreach (var child in dictionary.Values)
            {
                var result = FindDictionary(child, requiredKeys);
                if (result is not null) return result;
            }
        }
        else if (node is IEnumerable<object?> list)
        {
            foreach (var child in list)
            {
                var result = FindDictionary(child, requiredKeys);
                if (result is not null) return result;
            }
        }
        return null;
    }

    private static object? ParseElement(XElement element)
    {
        switch (element.Name.LocalName)
        {
            case "dict":
            {
                var result = new Dictionary<string, object?>(StringComparer.Ordinal);
                string? key = null;
                foreach (var child in element.Elements())
                {
                    if (child.Name.LocalName == "key")
                    {
                        key = child.Value;
                        continue;
                    }
                    if (key is null) continue;
                    result[key] = ParseElement(child);
                    key = null;
                }
                return result;
            }
            case "array":
                return element.Elements().Select(ParseElement).ToList();
            case "string":
            case "key":
                return element.Value;
            case "integer":
                return long.TryParse(element.Value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var integer)
                    ? integer
                    : 0L;
            case "real":
                return double.TryParse(element.Value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var real)
                    ? real
                    : 0d;
            case "true":
                return true;
            case "false":
                return false;
            case "date":
                return DateTimeOffset.TryParse(element.Value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var date)
                    ? date
                    : null;
            case "data":
                try { return Convert.FromBase64String(element.Value); }
                catch (FormatException) { return Array.Empty<byte>(); }
            default:
                return element.Value;
        }
    }
}
