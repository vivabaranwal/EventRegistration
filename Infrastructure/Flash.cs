using Microsoft.AspNetCore.Mvc.ViewFeatures;

namespace EventRegistration.Infrastructure;

public enum FlashKind
{
    Success,
    Info,
    Warning,
    Danger
}

/// <summary>
/// One-shot status messages ("Event saved.", "Message sent.") carried across a redirect in
/// TempData and shown once by Views/Shared/_Flash.cshtml in the layout.
/// </summary>
public static class Flash
{
    private const string KindKey = "Flash.Kind";
    private const string TextKey = "Flash.Text";

    public static void Set(this ITempDataDictionary tempData, FlashKind kind, string text)
    {
        tempData[KindKey] = kind.ToString();
        tempData[TextKey] = text;
    }

    /// <summary>Reads and removes the pending message, if any.</summary>
    public static (FlashKind Kind, string Text)? Take(this ITempDataDictionary tempData)
    {
        if (tempData[TextKey] is not string text || string.IsNullOrWhiteSpace(text)) return null;
        var kind = Enum.TryParse<FlashKind>(tempData[KindKey] as string, out var parsed) ? parsed : FlashKind.Info;
        return (kind, text);
    }

    public static string CssClass(FlashKind kind) => kind switch
    {
        FlashKind.Success => "alert-success",
        FlashKind.Warning => "alert-warning",
        FlashKind.Danger => "alert-danger",
        _ => "alert-info",
    };
}
