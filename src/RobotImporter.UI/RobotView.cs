using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;

namespace RobotImporter.UI;

/// <summary>Shows a robot in 3D. Drag to turn, right-drag to move, wheel to zoom, double-click to see it all again.</summary>
public sealed class RobotView : Control
{
    static readonly Vector3 PickUp = new(0.30f, 0.85f, 0.45f), Shoot = new(1.00f, 0.45f, 0.30f), Pollen = new(0.98f, 0.82f, 0.20f), Nectar = new(0.95f, 0.50f, 0.15f);
    static readonly Vector3 Grid = new(0.36f, 0.40f, 0.47f), Front = new(0.55f, 0.78f, 1.00f);
    static readonly IBrush Behind = new SolidColorBrush(0xB0161A20).ToImmutable();
    static readonly Vector3[] Ball = MakeBall();

    readonly Camera camera = new();
    readonly Renderer renderer = new();
    readonly DispatcherTimer sharpen;
    WriteableBitmap? picture;
    bool smooth = true;
    Avalonia.Point last;

    public Robot? Robot { get; private set; }
    public bool ShowWheels = true, ShowBoxes = true, ShowPieces = true;

    public RobotView()
    {
        ClipToBounds = true;
        // quick while it moves, smooth edges when it stands still
        sharpen = new DispatcherTimer(TimeSpan.FromMilliseconds(180), DispatcherPriority.Background, (_, _) => { sharpen!.Stop(); smooth = true; InvalidateVisual(); });
        sharpen.Stop();
    }

    /// <summary>Shows another robot. The same robot in another state is seen from the same place.</summary>
    public void Show(Robot? robot, bool sameRobot = false)
    {
        bool stay = sameRobot && Robot != null;
        Robot = robot;
        if (stay) Changed(); else Look(145, 25);
    }

    /// <summary>Makes everything fit in the view again, from the same side.</summary>
    public void Fit() => Look(camera.Yaw, camera.Pitch);

    /// <summary>Looks from another side, with the whole robot in view.</summary>
    public void Look(float yaw, float pitch)
    {
        (camera.Yaw, camera.Pitch) = (yaw, pitch);
        if (Robot != null)
        {
            // with room for the boxes, the shooting line and the arrow to the front
            Vector3 low = Robot.Low with { Z = Robot.Low.Z - 200 }, high = Robot.High;
            foreach (var box in Robot.Boxes.Where(_ => ShowBoxes))
                foreach (var p in new[] { box.Centre - box.Size / 2, box.Centre + box.Size / 2, box.Centre + box.Direction * (box.Shoots ? 260 : 0) }) { low = Vector3.Min(low, p); high = Vector3.Max(high, p); }
            camera.Fit(low, high);
        }
        Changed();
    }

    /// <summary>Draws it again, for example after a part has moved.</summary>
    public void Changed()
    {
        smooth = false;
        sharpen.Stop(); sharpen.Start();
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        last = e.GetPosition(this);
        if (e.ClickCount == 2) Look(145, 25);
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var p = e.GetCurrentPoint(this);
        var (dx, dy) = ((float)(p.Position.X - last.X), (float)(p.Position.Y - last.Y));
        last = p.Position;
        if (Robot == null || !(p.Properties.IsLeftButtonPressed || p.Properties.IsRightButtonPressed || p.Properties.IsMiddleButtonPressed)) return;
        if (p.Properties.IsLeftButtonPressed && !e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            camera.Yaw -= dx * 0.4f;
            camera.Pitch = Math.Clamp(camera.Pitch + dy * 0.4f, -89, 90);
        }
        else
        {
            Matrix4x4.Invert(camera.View, out var world);
            float mm = 2 * camera.Distance / Camera.Lens / (float)Math.Max(1, Bounds.Height);
            camera.Target += Vector3.TransformNormal(new Vector3(-dx * mm, dy * mm, 0), world);
        }
        Changed();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        camera.Distance = Math.Clamp(camera.Distance * MathF.Pow(0.88f, (float)e.Delta.Y), 60, 20000);
        Changed();
        e.Handled = true;
    }

    public override void Render(DrawingContext context)
    {
        var area = new Rect(Bounds.Size);
        double pixels = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        int w = Math.Clamp((int)(area.Width * pixels), 1, 8000), h = Math.Clamp((int)(area.Height * pixels), 1, 8000);
        int fine = smooth && (long)w * h < 6_000_000 ? 2 : 1;
        Draw(w * fine, h * fine, fine * (float)pixels);

        if (picture == null || picture.PixelSize != new PixelSize(w, h))
        {
            picture?.Dispose();
            picture = new WriteableBitmap(new PixelSize(w, h), new Avalonia.Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        }
        using (var buffer = picture.Lock())
        {
            var rows = renderer.Pixels;
            if (fine == 2) { rows = halved.Length == w * h ? halved : halved = new uint[w * h]; Renderer.Halve(renderer.Pixels, w, h, rows); }
            var bytes = MemoryMarshal.AsBytes(rows.AsSpan());
            row = row.Length == w * 4 ? row : new byte[w * 4];
            for (int y = 0; y < h; y++)
            {
                bytes.Slice(y * w * 4, w * 4).CopyTo(row);
                Marshal.Copy(row, 0, buffer.Address + y * buffer.RowBytes, w * 4);
            }
        }
        context.DrawImage(picture, new Rect(0, 0, w, h), area);
        if (Robot != null) Labels(context, fine * pixels);
    }

    uint[] halved = Array.Empty<uint>();
    byte[] row = Array.Empty<byte>();

    void Draw(int w, int h, float line)
    {
        renderer.Begin(w, h, camera, 0xFF2B313B, 0xFF1A1E25);
        if (Robot is not { } robot) return;
        foreach (var part in robot.Parts)
            if ((!part.IsWheel || ShowWheels) && (smooth || !part.Detail)) renderer.Triangles(part.Points, part.Place, part.Colour);
        if (ShowPieces)
            foreach (var piece in robot.Pieces)
                renderer.Triangles(Ball, Matrix4x4.CreateScale(piece.Radius) * Matrix4x4.CreateTranslation(piece.At), piece.Nectar ? Nectar : Pollen);

        // the floor: 10 cm squares, and an arrow to the front
        const float Half = 600, Step = 100;
        for (float at = -Half; at <= Half; at += Step)
        {
            renderer.Line(new(at, 0, -Half), new(at, 0, Half), Grid, line, 0.5f);
            renderer.Line(new(-Half, 0, at), new(Half, 0, at), Grid, line, 0.5f);
        }
        float tip = robot.Low.Z - 190;
        var arrow = new[] { new Vector3(0, 1, robot.Low.Z - 60), new(0, 1, tip), new(-35, 1, tip + 45), new(0, 1, tip), new(35, 1, tip + 45), new(0, 1, tip) };
        for (int i = 0; i < arrow.Length; i += 2) renderer.Line(arrow[i], arrow[i + 1], Front, line * 3, 1);

        if (!ShowBoxes) return;
        foreach (var box in robot.Boxes)
        {
            var colour = box.Shoots ? Shoot : PickUp;
            renderer.Box(box.Centre, box.Size, colour, line * 1.5f);
            if (box.Shoots) renderer.Line(box.Centre, box.Centre + box.Direction * 220, colour, line * 3, 1);
        }
    }

    void Labels(DrawingContext context, double pixels)
    {
        void Label(string text, Vector3 at, Vector3 colour)
        {
            var p = renderer.Project(at);
            if (p.Z <= 0) return;
            var c = Renderer.Pack(colour);
            var t = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 12, new SolidColorBrush(c));
            var corner = new Avalonia.Point(p.X / pixels - t.Width / 2, p.Y / pixels - t.Height / 2);
            context.DrawRectangle(Behind, null, new Rect(corner, new Size(t.Width, t.Height)).Inflate(new Thickness(5, 2)), 4, 4);
            context.DrawText(t, corner);
        }
        Label("FRONT", new(0, 0, Robot!.Low.Z - 235), Front);
        if (!ShowBoxes) return;
        // a dual shooter has two pick-up boxes in the same place
        foreach (var same in Robot.Boxes.GroupBy(b => (b.Centre, b.Direction, b.Shoots)))
        {
            var (box, names) = (same.First(), string.Join(" + ", same.Select(b => b.Name)));
            if (box.Shoots) Label(names, box.Centre + box.Direction * 255, Shoot);
            else Label(names, box.Centre + new Vector3(0, box.Size.Y / 2, 0), PickUp);
        }
    }

    static Vector3[] MakeBall()
    {
        const int Rows = 10, Columns = 18;
        static Vector3 At(int row, int column)
        {
            float a = MathF.PI * row / Rows, b = MathF.Tau * column / Columns;
            return new(MathF.Sin(a) * MathF.Cos(b), MathF.Cos(a), MathF.Sin(a) * MathF.Sin(b));
        }
        var l = new List<Vector3>();
        for (int r = 0; r < Rows; r++)
            for (int c = 0; c < Columns; c++)
                l.AddRange(new[] { At(r, c), At(r + 1, c), At(r + 1, c + 1), At(r, c), At(r + 1, c + 1), At(r, c + 1) });
        return l.ToArray();
    }
}
