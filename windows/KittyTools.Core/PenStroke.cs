namespace KittyTools.Core;

/// <summary>画笔拖动期间独占可追加的点集。提交前固定为数组，撤销记录、已保存的标注都不会被后续笔画改写。</summary>
public static class PenStroke
{
    private sealed class DraftPoints(IEnumerable<PointD> initial) : List<PointD>(initial) { }

    public static Annotation Append(Annotation draft, PointD point, double scale)
    {
        var last = draft.Points[^1];
        var dx = point.X - last.X;
        var dy = point.Y - last.Y;
        var minimum = 1.5 * scale;
        if (dx * dx + dy * dy < minimum * minimum)
        {
            return draft;
        }

        if (draft.Points is not DraftPoints points)
        {
            points = new DraftPoints(draft.Points);
            draft = draft with { Points = points };
        }

        points.Add(point);
        return draft;
    }

    public static Annotation Finish(Annotation draft)
        => draft.Points is DraftPoints points ? draft with { Points = points.ToArray() } : draft;
}
