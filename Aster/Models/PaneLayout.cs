namespace Aster;

// Leaves refer to the order of hosts in a workspace tab.
internal sealed record PaneLayout(int Index, bool Vertical = true, double Ratio = .5,
    PaneLayout? First = null, PaneLayout? Second = null)
{
    public double Ratio { get; set; } = Ratio;

    public PaneLayout Split(int focus, int next, bool vertical)
    {
        if (Index >= 0)
            return Index == focus ? new(-1, vertical, .5, this, new(next)) : this;
        return this with { First = First!.Split(focus, next, vertical), Second = Second!.Split(focus, next, vertical) };
    }

    public PaneLayout? Remove(int index)
    {
        if (Index >= 0)
            return Index == index ? null : Index > index ? this with { Index = Index - 1 } : this;
        var a = First!.Remove(index);
        var b = Second!.Remove(index);
        if (a == null || b == null)
            return a ?? b;
        return this with { First = a, Second = b };
    }

    public void Validate(int count)
    {
        var leaves = new HashSet<int>();
        bool Visit(PaneLayout node)
        {
            if (node.Index >= 0)
                return node.First == null && node.Second == null && node.Index < count && leaves.Add(node.Index);
            return node.Ratio is >= .05 and <= .95 && node.First != null && node.Second != null
                && Visit(node.First) && Visit(node.Second);
        }
        if (!Visit(this) || leaves.Count != count)
            throw new InvalidDataException("分屏配置无效。");
    }
}
