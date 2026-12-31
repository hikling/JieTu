using KittyTools.Core;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KittyTools.Tests;

[TestClass]
public sealed class CaptureInputTests
{
    [TestMethod]
    public void PenKeepsSamplesAndFreezesAnIndependentUndoSnapshot()
    {
        var start = new Annotation { Kind = AnnotationKind.Pen, Points = new[] { new PointD(0, 0) } };
        var draft = PenStroke.Append(start, new PointD(2, 0), 2);
        Assert.AreSame(start, draft);
        for (var i = 1; i <= 2000; i++)
        {
            draft = PenStroke.Append(draft, new PointD(i * 3, 0), 2);
        }

        Assert.AreEqual(1, start.Points.Count);
        var snapshot = PenStroke.Finish(draft);
        Assert.AreEqual(2001, snapshot.Points.Count);
        Assert.AreEqual(new PointD(6000, 0), snapshot.Points[^1]);
        var continued = PenStroke.Append(draft, new PointD(6004, 0), 2);
        Assert.AreEqual(2002, continued.Points.Count);
        Assert.AreEqual(2001, snapshot.Points.Count);
        Assert.AreSame(snapshot, PenStroke.Finish(snapshot));
    }

    [TestMethod]
    public void OptionalSnappingKeepsFirstTieAndOnlyDrawsGuidesOnRealEdges()
    {
        var edges = RegionMath.SnapEdges(1920, 1080, new[] { (96d, 50d, 104d, 220d) });
        var hit = RegionMath.SnapPointWithEdges(100, 54, edges, 6);
        Assert.AreEqual((96d, 50d), (hit.X, hit.Y));
        Assert.AreEqual(((double?)96, (double?)null), RegionMath.Guides(hit.EdgeX, hit.EdgeY, new RectD(96, 10, 100, 100)));
        Assert.AreEqual((100d, (double?)null), RegionMath.Snap(100, edges.X, 3));
        Assert.AreEqual((100d, (double?)null), RegionMath.Snap(100, Array.Empty<double>()));
    }
}
