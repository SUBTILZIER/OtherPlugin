namespace AutomationStudioWpf.Services;

/// <summary>The two slots contain distinct live panels. Split and None are layouts, not panels.</summary>
public readonly record struct DrawerPair(Drawer Left, Drawer Right)
{
    public static DrawerPair Default => new(Drawer.Assets, Drawer.Log);

    public static bool IsPanel(Drawer value) => value is Drawer.Assets or Drawer.Issues or Drawer.Trace or Drawer.Log;
    public bool Contains(Drawer panel) => Left == panel || Right == panel;
    public DrawerPair Normalize() => IsPanel(Left) && IsPanel(Right) && Left != Right ? this : Default;
    public DrawerPair Swap() => new(Right, Left);

    public DrawerPair Place(Drawer panel, bool right)
    {
        if (!IsPanel(panel)) return this;
        if ((right ? Left : Right) == panel) return Swap();
        return right ? this with { Right = panel } : this with { Left = panel };
    }

    public DrawerPair Drop(Drawer current, Drawer panel, bool right)
    {
        if (!IsPanel(panel)) return this;
        if (IsPanel(current) && current != panel)
            return right ? new(current, panel) : new(panel, current);
        return Place(panel, right);
    }
}
