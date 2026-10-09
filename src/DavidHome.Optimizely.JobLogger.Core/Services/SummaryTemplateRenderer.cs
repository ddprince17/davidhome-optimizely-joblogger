using System.Collections;
using System.Reflection;
using System.Text.RegularExpressions;

namespace DavidHome.Optimizely.JobLogger.Services;

public static partial class SummaryTemplateRenderer
{
    [GeneratedRegex(@"\{\{\s*([\w.]+)\s*\}\}", RegexOptions.CultureInvariant)]
    private static partial Regex PlaceholderRegex();
    /// <summary>Only property/field/dictionary lookup; never evaluates code or invokes arbitrary methods.</summary>
    public static string Render(string template, object? statistics)
    {
        ArgumentNullException.ThrowIfNull(template);
        return PlaceholderRegex().Replace(template, match =>
        {
            object? value = statistics;
            foreach (var segment in match.Groups[1].Value.Split('.'))
            {
                if (value is null)
                {
                    break;
                }

                if (value is IReadOnlyDictionary<string, object?> readOnly)
                {
                    value = readOnly.TryGetValue(segment, out var item) ? item : null;
                }
                else if (value is IDictionary dictionary)
                {
                    value = dictionary.Contains(segment) ? dictionary[segment] : null;
                }
                else
                {
                    var type = value.GetType();
                    var property = type.GetProperty(segment, BindingFlags.Public | BindingFlags.Instance);
                    value = property?.GetIndexParameters().Length == 0 ? property.GetValue(value) : type.GetField(segment, BindingFlags.Public | BindingFlags.Instance)?.GetValue(value);
                }
            }

            return value?.ToString() ?? string.Empty;
        });
    }
}
