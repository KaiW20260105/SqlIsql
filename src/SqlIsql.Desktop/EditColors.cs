using System.Windows;
using System.Windows.Media;

namespace SqlIsql.Desktop;

/// <summary>Colours and font weight used to mark edited and new rows in result grids. Grids reference them as dynamic resources, so changes apply immediately.</summary>
internal static class EditColors
{
    public const string ModifiedRowKey = "EditModifiedRowBrush";
    public const string ModifiedFieldKey = "EditModifiedFieldBrush";
    public const string ModifiedWeightKey = "EditModifiedFieldWeight";
    public const string NewRowKey = "EditNewRowBrush";
    public const string ParameterKey = "CompletionParameterBrush";
    public const string DefaultParameter = "#FF0000";

    public const string DefaultModifiedRow = "#FFEBF0";
    public const string DefaultModifiedField = "#0000FF";
    public const string DefaultNewRow = "#E9F9E9";

    public static bool TryParse(string? text, out Color color)
    {
        color = default;
        try
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            if (ColorConverter.ConvertFromString(text.Trim()) is Color c) { color = Color.FromRgb(c.R, c.G, c.B); return true; }
        }
        catch (FormatException)
        {
        }

        return false;
    }

    public static void Apply(UserSettings s)
    {
        if (Application.Current is not { } app) return;
        Brush Pick(string? text, string fallback) => new SolidColorBrush(TryParse(text, out var c) ? c : TryParse(fallback, out var d) ? d : Colors.Black);
        app.Resources[ModifiedRowKey] = Pick(s.ModifiedRowColor, DefaultModifiedRow);
        app.Resources[ModifiedFieldKey] = Pick(s.ModifiedFieldColor, DefaultModifiedField);
        app.Resources[NewRowKey] = Pick(s.NewRowColor, DefaultNewRow);
        app.Resources[ParameterKey] = Pick(s.ParameterColor, DefaultParameter);
        app.Resources[ModifiedWeightKey] = s.ModifiedFieldBold ? FontWeights.Bold : FontWeights.Normal;
    }
}
