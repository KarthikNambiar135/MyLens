using System.Text;
using System.Windows;
using MyLens.Models;

namespace MyLens.Services;

public static class OcrSelectionHelper
{
    public static int HitTestWordIndex(
        IReadOnlyList<OcrWordBox> words,
        Point dipPoint,
        double toleranceDip = 6.0)
    {
        if (words.Count == 0) return -1;

        for (int i = 0; i < words.Count; i++)
        {
            if (words[i].DipBoundsInMonitor.Contains(dipPoint))
                return i;
        }

        // Nearest word within tolerance (helps smooth drag across word gaps)
        int bestIdx = -1;
        double bestDistSq = toleranceDip * toleranceDip;
        for (int i = 0; i < words.Count; i++)
        {
            Rect r = words[i].DipBoundsInMonitor;
            double dx = Math.Max(0, Math.Max(r.Left - dipPoint.X, dipPoint.X - r.Right));
            double dy = Math.Max(0, Math.Max(r.Top - dipPoint.Y, dipPoint.Y - r.Bottom));
            double distSq = dx * dx + dy * dy;
            if (distSq <= bestDistSq)
            {
                bestDistSq = distSq;
                bestIdx = i;
            }
        }

        return bestIdx;
    }

    public static IReadOnlyList<int> ComputeSelectedWordIndices(
        IReadOnlyList<OcrWordBox> words,
        int anchorIndex,
        int activeIndex)
    {
        if (words.Count == 0 || anchorIndex < 0 || activeIndex < 0 ||
            anchorIndex >= words.Count || activeIndex >= words.Count)
        {
            return Array.Empty<int>();
        }

        int start = Math.Min(anchorIndex, activeIndex);
        int end = Math.Max(anchorIndex, activeIndex);
        int[] indices = new int[end - start + 1];
        for (int i = 0; i < indices.Length; i++)
        {
            indices[i] = start + i;
        }
        return indices;
    }

    public static string BuildSelectedText(
        IReadOnlyList<OcrWordBox> words,
        IReadOnlyList<int> selectedIndices)
    {
        if (words.Count == 0 || selectedIndices.Count == 0) return string.Empty;

        var sb = new StringBuilder();
        int prevLine = -1;
        foreach (int idx in selectedIndices)
        {
            if (idx < 0 || idx >= words.Count) continue;
            var word = words[idx];
            if (sb.Length > 0)
            {
                sb.Append(word.LineIndex != prevLine ? Environment.NewLine : " ");
            }
            sb.Append(word.Text);
            prevLine = word.LineIndex;
        }
        return sb.ToString();
    }
}
