using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Mozhou.Core;
using ShapePath = Avalonia.Controls.Shapes.Path;

namespace Mozhou.Mac;

/// <summary>Directed edges and card coordinates use the same logical units as the Windows editor.</summary>
internal sealed class GraphCanvas : UserControl
{
    private const double CardWidth = 170, CardHeight = 90;
    private readonly Canvas _nodes = new() { Background = Brushes.Transparent };
    private readonly Canvas _edges = new();
    private readonly ScrollViewer _scroll;
    private readonly Dictionary<string, Point> _positions = new(StringComparer.Ordinal);
    private List<CharacterRelation> _relations = [];
    private Action? _endDrag;
    private bool Dark => ActualThemeVariant == ThemeVariant.Dark;
    private IBrush Surface => Dark ? Brush.Parse("#2E3439") : Brush.Parse("#FFFCF6");
    private IBrush Ink => Dark ? Brush.Parse("#FAF6F0") : Brush.Parse("#2C2824");
    private IBrush Muted => Dark ? Brush.Parse("#D6CAC0") : Brush.Parse("#716A61");
    private IBrush Rule => Dark ? Brush.Parse("#575B60") : Brush.Parse("#DCD5C8");
    private IBrush Accent => Dark ? Brush.Parse("#E49B84") : Brush.Parse("#9A4A3B");

    internal event Action? Changed;
    internal event Action<NovelEntry>? OpenPerson;
    internal event Action<CharacterRelation>? EditRelation;

    internal GraphCanvas()
    {
        _scroll = new ScrollViewer
        {
            Content = _nodes,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        Content = _scroll;
    }

    internal void ClearBook()
    {
        _endDrag?.Invoke();
        _relations.Clear();
        _positions.Clear();
        _edges.Children.Clear();
        _nodes.Children.Clear();
        _scroll.Offset = default;
    }

    internal void Draw(NovelProject project, string? focusId = null)
    {
        _endDrag?.Invoke();
        _nodes.Children.Clear();
        _positions.Clear();
        var people = project.Entries.Where(e => e.Kind == "character").DistinctBy(e => e.Id).ToList();
        if (focusId != null && people.Any(e => e.Id == focusId))
        {
            var visible = new HashSet<string>(StringComparer.Ordinal) { focusId };
            foreach (var edge in project.Relations)
            {
                if (edge.FromId == focusId) visible.Add(edge.ToId);
                if (edge.ToId == focusId) visible.Add(edge.FromId);
            }
            people.RemoveAll(p => !visible.Contains(p.Id));
        }

        _nodes.Children.Add(_edges);
        if (people.Count == 0)
        {
            var empty = new TextBlock
            {
                Text = "故事中的人物，将在这里相遇。\n请先创建两份人物档案，再选择「建立关系」。",
                FontSize = 16, LineHeight = 32, Foreground = Muted, TextAlignment = TextAlignment.Center
            };
            PlaceAt(empty, new Point(120, 150));
            _nodes.Children.Add(empty);
        }
        for (int i = 0; i < people.Count; i++)
        {
            var person = people[i];
            var position = new Point(Limit(person.X, 60 + i % 3 * 235), Limit(person.Y, 60 + i / 3 * 180));
            _positions[person.Id] = position;
            var card = CreateCard(person, person.Id == focusId);
            PlaceAt(card, position);
            _nodes.Children.Add(card);
        }
        _relations = project.Relations.Where(r => r.FromId != r.ToId &&
            _positions.ContainsKey(r.FromId) && _positions.ContainsKey(r.ToId)).ToList();
        DrawEdges();
        if (focusId != null && _positions.TryGetValue(focusId, out var focus))
            _scroll.Offset = new Vector(Math.Max(0, focus.X - 80), Math.Max(0, focus.Y - 80));
    }

    private Border CreateCard(NovelEntry entry, bool selected)
    {
        var card = new Border
        {
            Width = CardWidth, Height = CardHeight, ZIndex = 1,
            Background = selected ? Brush.Parse(Dark ? "#4C3C35" : "#F6E9DE") : Surface,
            BorderBrush = selected ? Accent : Rule, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6), Padding = new Thickness(15, 13),
            Cursor = new Cursor(StandardCursorType.Hand),
            Focusable = true,
            Child = new StackPanel
            {
                Spacing = 8, Children =
                {
                    new TextBlock { Text = entry.Title, Foreground = Ink, FontSize = 18, TextTrimming = TextTrimming.CharacterEllipsis },
                    new TextBlock { Text = string.IsNullOrWhiteSpace(entry.Group) ? "人物档案" : entry.Group, Foreground = Muted, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis }
                }
            }
        };
        ToolTip.SetTip(card, $"{entry.Title}\n{entry.Summary}\n拖动调整位置 · 双击打开人物档案");
        AutomationProperties.SetName(card, "人物 " + entry.Title);
        Point origin = default, anchor = default;
        IPointer? pointer = null;
        bool moved = false;
        void Finish()
        {
            if (pointer == null) return;
            var current = pointer;
            pointer = null;
            _endDrag = null;
            card.ZIndex = 1;
            if (current.Captured == card) current.Capture(null);
            if (!moved) return;
            entry.UpdatedAt = DateTimeOffset.Now;
            Changed?.Invoke();
        }
        card.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            OpenPerson?.Invoke(entry);
        };
        card.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(card).Properties.IsLeftButtonPressed) return;
            e.Handled = true;
            _endDrag?.Invoke();
            if (e.ClickCount == 2) { OpenPerson?.Invoke(entry); return; }
            anchor = e.GetPosition(_nodes);
            origin = _positions[entry.Id];
            moved = false;
            card.ZIndex = 2;
            _endDrag = Finish;
            pointer = e.Pointer;
            pointer.Capture(card);
        };
        card.PointerMoved += (_, e) =>
        {
            if (e.Pointer != pointer || !e.GetCurrentPoint(card).Properties.IsLeftButtonPressed) return;
            var p = e.GetPosition(_nodes);
            double dx = p.X - anchor.X, dy = p.Y - anchor.Y;
            if (!moved && Math.Abs(dx) < 4 && Math.Abs(dy) < 4) return;
            var target = new Point(Limit(origin.X + dx, origin.X), Limit(origin.Y + dy, origin.Y));
            if (target == _positions[entry.Id]) return;
            moved = true;
            _positions[entry.Id] = target;
            entry.X = target.X; entry.Y = target.Y;
            PlaceAt(card, target);
            DrawEdges();
            e.Handled = true;
        };
        card.PointerReleased += (_, e) => { if (e.Pointer == pointer) { Finish(); e.Handled = true; } };
        card.PointerCaptureLost += (_, _) => Finish();
        return card;
    }

    private void DrawEdges()
    {
        _edges.Children.Clear();
        var cards = _positions.Values.Select(p => new Rect(p, new Size(CardWidth, CardHeight))).ToArray();
        var labels = new List<Rect>();
        var controls = new List<Border>();
        // Both directions share one lane sequence so their arrows stay distinct.
        foreach (var group in _relations.GroupBy(r => string.CompareOrdinal(r.FromId, r.ToId) < 0
                     ? (r.FromId, r.ToId) : (r.ToId, r.FromId)))
        {
            var members = group.ToList();
            var normal = Normal(Unit(Delta(_positions[group.Key.Item2], _positions[group.Key.Item1])));
            for (int i = 0; i < members.Count; i++)
            {
                var edge = members[i];
                var from = Center(_positions[edge.FromId]);
                var to = Center(_positions[edge.ToId]);
                double lane = (i - (members.Count - 1) / 2d) * 72;
                var control = new Point((from.X + to.X) / 2, (from.Y + to.Y) / 2) + normal * lane;
                if (Delta(to, from).Length < 1)
                    control = from + new Vector(125 + Math.Abs(lane), -110 - Math.Abs(lane));
                var start = Boundary(from, Delta(control, from));
                var end = Boundary(to, Delta(control, to));
                var line = new StreamGeometry();
                using (var pen = line.Open())
                {
                    pen.BeginFigure(start, false);
                    pen.QuadraticBezierTo(control, end);
                    pen.EndFigure(false);
                }
                var color = Color.TryParse(edge.Color, out var value) ? new SolidColorBrush(value) : Rule;
                _edges.Children.Add(new ShapePath { Data = line, Stroke = color, StrokeThickness = 1.4, IsHitTestVisible = false });
                var tangent = Unit(Delta(end, control));
                var back = end - tangent * 11;
                var side = Normal(tangent) * 4.5;
                _edges.Children.Add(new Polygon { Points = new List<Point> { end, back + side, back - side }, Fill = color, IsHitTestVisible = false });

                var label = new Border
                {
                    Background = Surface, BorderBrush = Rule, BorderThickness = new Thickness(1),
                    Padding = new Thickness(8, 4), CornerRadius = new CornerRadius(3), MaxWidth = 160,
                    Cursor = new Cursor(StandardCursorType.Hand), Focusable = true,
                    Child = new TextBlock { Text = edge.Label, FontSize = 12, Foreground = Muted, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 }
                };
                AutomationProperties.SetName(label, "关系 " + edge.Label);
                ToolTip.SetTip(label, string.IsNullOrWhiteSpace(edge.Note) ? edge.Label + " · 点击编辑关系" : edge.Label + "\n" + edge.Note);
                label.Measure(new Size(160, double.PositiveInfinity));
                var placement = PlaceLabel(start, control, end, label.DesiredSize, labels, cards);
                labels.Add(placement.Bounds);
                PlaceAt(label, placement.Bounds.Position);
                if (placement.Displaced)
                {
                    _edges.Children.Add(new Line
                    {
                        StartPoint = placement.Anchor, EndPoint = placement.Bounds.Center, Stroke = color,
                        StrokeThickness = 1, StrokeDashArray = new Avalonia.Collections.AvaloniaList<double> { 3, 3 }, IsHitTestVisible = false
                    });
                }
                label.Tapped += (_, e) => { e.Handled = true; EditRelation?.Invoke(edge); };
                label.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; EditRelation?.Invoke(edge); } };
                controls.Add(label);
            }
        }
        foreach (var label in controls) _edges.Children.Add(label);
        _nodes.Width = _edges.Width = Math.Max(650, cards.Concat(labels).Select(r => r.Right + 100).DefaultIfEmpty().Max());
        _nodes.Height = _edges.Height = Math.Max(500, cards.Concat(labels).Select(r => r.Bottom + 100).DefaultIfEmpty().Max());
    }

    internal static (Rect Bounds, Point Anchor, bool Displaced) PlaceLabel(Point start, Point control, Point end,
        Size size, List<Rect> placed, Rect[] cards)
    {
        ReadOnlySpan<double> fractions = [.5, .35, .65, .25, .75, .15, .85];
        bool Free(Rect bounds)
        {
            var padded = bounds.Inflate(6);
            return !placed.Any(r => padded.Intersects(r)) && !cards.Any(r => padded.Intersects(r));
        }
        for (int ring = 0; ring <= 6; ring++)
        {
            foreach (double t in fractions)
            {
                var anchor = CurvePoint(start, control, end, t);
                var normal = Normal(Unit(Delta(control, start) * (1 - t) + Delta(end, control) * t));
                for (int direction = 1; direction >= (ring == 0 ? 1 : -1); direction -= 2)
                {
                    var center = anchor + normal * (direction * ring * (size.Height + 12));
                    var bounds = new Rect(Math.Max(4, center.X - size.Width / 2), Math.Max(4, center.Y - size.Height / 2), size.Width, size.Height);
                    if (Free(bounds)) return (bounds, anchor, ring != 0);
                }
            }
        }
        // Fall back to a callout below the graph if no nearby clickable label fits.
        var mid = CurvePoint(start, control, end, .5);
        double bottom = cards.Concat(placed).Select(r => r.Bottom).DefaultIfEmpty().Max();
        return (new Rect(Math.Max(4, mid.X - size.Width / 2), bottom + 24, size.Width, size.Height), mid, true);
    }

    private static Point CurvePoint(Point start, Point control, Point end, double t)
    {
        double a = (1 - t) * (1 - t), b = 2 * (1 - t) * t, c = t * t;
        return new Point(a * start.X + b * control.X + c * end.X, a * start.Y + b * control.Y + c * end.Y);
    }
    private static Vector Delta(Point a, Point b) => new(a.X - b.X, a.Y - b.Y);
    private static Vector Unit(Vector vector) => vector.Length < .001 ? new Vector(1, 0) : vector / vector.Length;
    private static Vector Normal(Vector vector) => new(-vector.Y, vector.X);
    private static void PlaceAt(Control item, Point at) { Canvas.SetLeft(item, at.X); Canvas.SetTop(item, at.Y); }
    private static double Limit(double value, double fallback) => Math.Clamp(double.IsFinite(value) ? value : fallback, 20, 12000);
    private static Point Center(Point position) => position + new Vector(CardWidth / 2, CardHeight / 2);
    private static Point Boundary(Point center, Vector toward)
    {
        var d = Unit(toward);
        double scale = Math.Min(CardWidth / 2 / Math.Max(.001, Math.Abs(d.X)), CardHeight / 2 / Math.Max(.001, Math.Abs(d.Y)));
        return center + d * scale;
    }
}
