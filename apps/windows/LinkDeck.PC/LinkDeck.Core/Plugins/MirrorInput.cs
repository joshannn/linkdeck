using System.Drawing;

namespace LinkDeck.Core.Plugins;

// Windows has one system pointer, even with several paired viewers.
internal sealed class MirrorPointer(Action<int, int> move, Action down, Action up)
{
    private readonly object _gate = new();
    private object? _owner;
    private long _updated;

    internal void Apply(object session, string phase, Point point, long now, Func<bool> allowed)
    {
        lock (_gate)
        {
            if (!allowed() || phase == "cancel") { Release(session); return; }
            if (phase == "down")
            {
                if (_owner != null && _owner != session) return;
                Release(session);
                _owner = session;
                move(point.X, point.Y);
                down();
            }
            else if (_owner == session && phase is "move" or "up")
            {
                move(point.X, point.Y);
                if (phase == "up") Release(session);
            }
            else return;
            _updated = now;
        }
    }

    internal void Check(object session, long now, bool enabled)
    {
        lock (_gate)
            if (!enabled || now - _updated > 1500) Release(session);
    }

    internal void Release(object session)
    {
        lock (_gate)
        {
            if (_owner != session) return;
            _owner = null;
            up();
        }
    }
}

public static class MirrorGeometry
{
    public static PointF? Normalize(Size viewport, Size image, Point point, bool dragging)
    {
        if (viewport.Width <= 0 || viewport.Height <= 0 || image.Width <= 0 || image.Height <= 0) return null;
        float scale = Math.Min((float)viewport.Width / image.Width, (float)viewport.Height / image.Height);
        // PictureBox.Zoom truncates the scaled size, then centers the integer rectangle.
        int w = Math.Max(1, (int)(image.Width * scale)), h = Math.Max(1, (int)(image.Height * scale));
        int x = point.X - (viewport.Width - w) / 2, y = point.Y - (viewport.Height - h) / 2;
        if (!dragging && (x < 0 || y < 0 || x >= w || y >= h)) return null;
        static float Axis(int offset, int length) => length == 1 ? .5f :
            offset >= length - 1 ? 1f : Math.Max(0, offset) / (float)length;
        return new PointF(Axis(x, w), Axis(y, h));
    }

    internal static PointF[] Sample(PointF[] points) => points.Length <= 80 ? points :
        Enumerable.Range(0, 80).Select(i => points[(int)((long)i * (points.Length - 1) / 79)]).ToArray();
}
