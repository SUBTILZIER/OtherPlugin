namespace AutomationStudioWpf.Services;

public sealed record FrameSwatch(string Hex, int FillPercent);

/// <summary>Personal palette and desktop position, never part of a graph or its undo history.</summary>
public sealed class FramePickerSettings
{
    public const int SlotCount = 4;
    public FrameSwatch?[] Slots { get; set; } = new FrameSwatch?[SlotCount];
    public int? LeftPx { get; set; }
    public int? TopPx { get; set; }

    internal FramePickerSettings Clone() => new()
    {
        LeftPx = LeftPx, TopPx = TopPx,
        Slots = Slots is null ? new FrameSwatch?[SlotCount] : [.. Slots]
    };

    internal void Normalize()
    {
        if (Slots is not { Length: SlotCount })
        {
            var resized = new FrameSwatch?[SlotCount];
            if (Slots is not null) Array.Copy(Slots, resized, Math.Min(Slots.Length, SlotCount));
            Slots = resized;
        }
        for (int i = 0; i < Slots.Length; i++)
        {
            if (Slots[i] is not { } slot) continue;
            Slots[i] = FramePaint.TryRgb(slot.Hex, out var rgb)
                ? new FrameSwatch(AppThemeService.ToHex(rgb), Math.Clamp(slot.FillPercent, 0, 100))
                : null;
        }
        if (LeftPx is null || TopPx is null) LeftPx = TopPx = null;
    }
}
