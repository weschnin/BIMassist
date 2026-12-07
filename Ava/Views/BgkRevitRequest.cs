namespace BIMassist.Ava.Views;

// Only scalar catalog data crosses from the modeless WPF surface into Revit.
internal sealed record BgkRevitType(string Key, string Description, string Number, string TypeDescription);

internal abstract record BgkRevitRequest
{
    internal sealed record Assign(BgkRevitType Type) : BgkRevitRequest;
    internal sealed record Clear : BgkRevitRequest;
    internal sealed record ChooseReference : BgkRevitRequest;
    internal sealed record ChooseTextSize(BgkRevitType Type) : BgkRevitRequest;
    internal sealed record GenerateText(BgkRevitType Type, string Height, string Depth) : BgkRevitRequest;
}
