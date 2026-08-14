using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NexusFolio.Models;

namespace NexusFolio;

/// <summary>
/// Draws the performance line chart onto a Canvas.
///
/// WPF ships no chart control, and the allocation bar in this app is hand-built
/// too, so this keeps the dependency count at zero and the look consistent.
/// </summary>
public static class PerformanceChart
{
    private const double LeftGutter = 62;   // room for the price labels
    private const double BottomGutter = 22; // room for the date labels
    private const double TopPadding = 10;

    /// <summary>
    /// Renders value and cost lines. Returns false when there is nothing to draw,
    /// so the caller can show an explanation instead of an empty box.
    /// </summary>
    public static bool Draw(Canvas canvas, IReadOnlyList<HistoryPoint> points, double width, double height)
    {
        canvas.Children.Clear();

        if (points.Count < 2 || width <= LeftGutter + 20 || height <= BottomGutter + 20) return false;

        var plotWidth = width - LeftGutter;
        var plotHeight = height - BottomGutter - TopPadding;

        // Both lines share one scale, otherwise the gap between value and cost —
        // which is the whole point of the chart — would be visually meaningless.
        var values = points.Select(p => p.Value).Concat(points.Select(p => p.Cost)).ToList();
        var min = values.Min();
        var max = values.Max();

        // A flat series would divide by zero; give it a band so the line sits mid-height.
        if (max - min < 0.01m)
        {
            var pad = max == 0 ? 1m : Math.Abs(max) * 0.05m;
            min -= pad;
            max += pad;
        }

        double X(int index) => LeftGutter + plotWidth * index / (points.Count - 1);
        double Y(decimal value) => TopPadding + plotHeight * (double)(max - value) / (double)(max - min);

        DrawGrid(canvas, min, max, width, plotHeight);

        // Invested first so the value line sits on top of it.
        AddLine(canvas, points.Select((p, i) => new Point(X(i), Y(p.Cost))), "#64748B", 1.5, dashed: true);
        AddLine(canvas, points.Select((p, i) => new Point(X(i), Y(p.Value))), "#3B82F6", 2.4);

        DrawDateLabels(canvas, points, X, height);

        return true;
    }

    private static void DrawGrid(Canvas canvas, decimal min, decimal max, double width, double plotHeight)
    {
        const int lines = 4;

        for (var i = 0; i <= lines; i++)
        {
            var y = TopPadding + plotHeight * i / lines;
            var value = max - (max - min) * i / lines;

            canvas.Children.Add(new System.Windows.Shapes.Line
            {
                X1 = LeftGutter,
                X2 = width,
                Y1 = y,
                Y2 = y,
                Stroke = Brush("#1E293B"),
                StrokeThickness = 1
            });

            var label = new TextBlock
            {
                Text = $"$ {PriceFormat.Money(value)}",
                Foreground = Brush("#64748B"),
                FontSize = 10
            };

            Canvas.SetLeft(label, 0);
            Canvas.SetTop(label, y - 7);
            canvas.Children.Add(label);
        }
    }

    private static void DrawDateLabels(Canvas canvas, IReadOnlyList<HistoryPoint> points, Func<int, double> x, double height)
    {
        // Only the ends and the middle: more than that turns to mush at this width.
        foreach (var index in new[] { 0, points.Count / 2, points.Count - 1 })
        {
            var label = new TextBlock
            {
                Text = points[index].Date.ToString("MMM d"),
                Foreground = Brush("#64748B"),
                FontSize = 10
            };

            var left = x(index);
            if (index == points.Count - 1) left -= 38;   // keep the last one inside the plot
            else if (index > 0) left -= 18;

            Canvas.SetLeft(label, left);
            Canvas.SetTop(label, height - BottomGutter + 4);
            canvas.Children.Add(label);
        }
    }

    private static void AddLine(Canvas canvas, IEnumerable<Point> points, string color, double thickness, bool dashed = false)
    {
        var polyline = new System.Windows.Shapes.Polyline
        {
            Stroke = Brush(color),
            StrokeThickness = thickness,
            StrokeLineJoin = PenLineJoin.Round,
            Points = new PointCollection(points)
        };

        if (dashed) polyline.StrokeDashArray = new DoubleCollection { 4, 3 };

        canvas.Children.Add(polyline);
    }

    private static SolidColorBrush Brush(string hex) =>
        new((Color)ColorConverter.ConvertFromString(hex));
}
